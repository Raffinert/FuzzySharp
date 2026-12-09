using System;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.Utils;

/// <summary>
/// PatternMatchVector specialized for char with RapidFuzz-style fast path:
/// - ASCII/extended-ASCII chars (0..255) stored in a dense array (no hashing)
/// - Other chars stored in a pooled open-addressed index table + pooled dense buffer
///
/// Each char maps to a mask of length <see cref="Blocks"/> ulongs.
/// Bit position indicates where that char occurs in the pattern.
/// </summary>
internal sealed partial class PatternMatchVectorChar : IPatternMatchVectorImpl<char>
{
    private readonly ArrayPool<ulong> _pool;
    // Non-Latin-1 keys off the indexed page, allocated lazily: an open-addressed table with
    // linear probing. A slot holds (index << 16) | key with a 1-based mask
    // index, so 0 is the empty sentinel. Load stays at most one half.
    private uint[] _slots;
    private int _slotMask;
    // The 256-symbol page of the first non-Latin-1 key (one script, such as
    // Cyrillic or Greek) is indexed directly: _pageIndex maps the low byte to
    // the 1-based mask index, so its keys need no probing. Keys from other
    // pages go to the slots, which stay unallocated until one arrives, so a
    // single-script pattern finds a foreign key absent at once. -1: no key yet.
    private ushort[] _pageIndex;
    private int _page;
    // A reused one-off vector (RentOneOff) owns its page index across uses;
    // other vectors rent it, so a cached scorer allocates nothing for it.
    private bool _ownsPageIndex;
    private const int InitialSlotCount = 64;

    private ulong[] _fixedData; // Single table: [asciiMasks (256*blocks) | asciiPresence (4) | zeroMask (blocks)]
    // Offsets are derived rather than stored, keeping the object at 80 bytes.
    private const int _asciiMasksOffset = 0;
    private int _asciiPresenceOffset;
    private int _zeroMaskOffset => _asciiPresenceOffset + 4;

    private ulong[] _buffer;     // capacity * blocks for non-ASCII (rented lazily, can grow)

    private int _blocks;
    private int _capacity;
    private int _next;

    private bool _disposed;
    private bool _threadCached;

    // Fixed tables for patterns up to 4,096 units are kept per thread. They are
    // returned all-zero by clearing only the entries a pattern populated, so a
    // new vector needs no 256*blocks clear. Two slots cover the forward and
    // reversed vectors that partial ratio can hold at the same time.
    private const int MaxThreadCachedBlocks = 64;
    [ThreadStatic] private static ulong[] t_fixedData0;
    [ThreadStatic] private static ulong[] t_fixedData1;

    public int Length { get; private set; }
    public int Blocks => _blocks;

    public PatternMatchVectorChar(int length, int estimatedNonAsciiCharCount, int blocks, ArrayPool<ulong> pool = null)
    {
        if (blocks < 0) throw new ArgumentOutOfRangeException(nameof(blocks));
        if (estimatedNonAsciiCharCount < 0) throw new ArgumentOutOfRangeException(nameof(estimatedNonAsciiCharCount));

        _pool = pool ?? ArrayPool<ulong>.Shared;
        Initialize(length, estimatedNonAsciiCharCount, blocks, threadCacheAllowed: pool == null);
    }

    // Also re-initializes a disposed vector for reuse (see OneOffLevenshteinDistance).
    private void Initialize(int length, int estimatedNonAsciiCharCount, int blocks, bool threadCacheAllowed)
    {
        Length = length;
        _blocks = blocks;

        // Single table for all fixed-size data:
        // Layout: [asciiMasks (256*blocks) | asciiPresence (4) | zeroMask (blocks)]
        int totalFixedSize = FixedDataSize(_blocks);
        _asciiPresenceOffset = 256 * _blocks;

        _threadCached = threadCacheAllowed && blocks <= MaxThreadCachedBlocks;
        if (_threadCached)
        {
            _fixedData = TakeCleanFixedData(totalFixedSize);
        }
        else
        {
            _fixedData = _pool.Rent(totalFixedSize);
            Array.Clear(_fixedData, 0, totalFixedSize);
        }

        // Non-ASCII state is allocated on first use so ASCII-only patterns avoid
        // an extra object allocation and three pool operations.
        _slots = null;
        _slotMask = 0;
        _buffer = null;
        _page = -1;
        _capacity = Math.Max(2, estimatedNonAsciiCharCount);
        _next = 0;
        _disposed = false;
    }

    // Reusable vectors for one-call static APIs. Two cover the forward and
    // reversed vectors that partial ratio holds at the same time; a vector is
    // taken out of its slot while in use, so a further one is simply built.
    [ThreadStatic] private static PatternMatchVectorChar t_oneOff0;
    [ThreadStatic] private static PatternMatchVectorChar t_oneOff1;

    /// <summary>An empty vector for <paramref name="length"/> symbols, reused when one is free.</summary>
    internal static PatternMatchVectorChar RentOneOff(int length)
    {
        int blocks = (length + 63) >> 6;
        PatternMatchVectorChar vector = t_oneOff0;
        if (vector != null)
        {
            t_oneOff0 = null;
        }
        else
        {
            vector = t_oneOff1;
            t_oneOff1 = null;
        }

        if (vector == null)
            vector = new PatternMatchVectorChar(length, EstimatedNonLatinSymbols(length), blocks);
        else
            vector.Initialize(length, EstimatedNonLatinSymbols(length), blocks, threadCacheAllowed: true);
        vector._ownsPageIndex = true;
        return vector;
    }

    /// <summary>
    /// Room for the distinct non-Latin-1 symbols of a pattern, so that a script
    /// such as Cyrillic (about 33 letters per case) does not grow the buffer.
    /// </summary>
    internal static int EstimatedNonLatinSymbols(int length) => Math.Min(length, 64);

    /// <summary>Disposes a rented vector and keeps it for reuse; a second return is ignored.</summary>
    internal static void ReturnOneOff(PatternMatchVectorChar vector)
    {
        if (vector._disposed) return;
        vector.Dispose();
        if (t_oneOff0 == null) t_oneOff0 = vector;
        else if (t_oneOff1 == null) t_oneOff1 = vector;
    }

    public void Populate(ReadOnlySpan<char> source)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));

        if (_blocks == 1)
        {
            PopulateSingleBlock(source);
            return;
        }

        var presence = new LatinPresence();
        ulong[] data = _fixedData;
        int blocks = _blocks;
        for (var block = 0; block < blocks; block++)
        {
            var blockStart = block << 6;
            var row = source.Slice(blockStart, Math.Min(64, source.Length - blockStart));

            for (var offset = 0; offset < row.Length; offset++)
            {
                var key = row[offset];
                var bit = 1UL << offset;

                if (key <= 255u)
                {
                    data[_asciiMasksOffset + (key * blocks) + block] |= bit;
                    presence.Add(key);
                }
                else
                {
                    AddNonAscii(key, block, bit);
                }
            }
        }
        presence.StoreTo(_fixedData, _asciiPresenceOffset);
    }

    // Presence bits are gathered in registers and stored once: updating the
    // table word per symbol chained every iteration through a store and reload.
    private struct LatinPresence
    {
        private ulong _w0, _w1, _w2, _w3;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(char key)
        {
            ulong bit = 1UL << (key & 63);
            // Two selects for ASCII; the Latin-1 upper half is rare and branches.
            if (key < 128)
            {
                _w0 |= key < 64 ? bit : 0;
                _w1 |= key < 64 ? 0 : bit;
            }
            else if (key < 192) _w2 |= bit;
            else _w3 |= bit;
        }

        public readonly void StoreTo(ulong[] data, int offset)
        {
            data[offset] |= _w0;
            data[offset + 1] |= _w1;
            data[offset + 2] |= _w2;
            data[offset + 3] |= _w3;
        }
    }

    public void PopulateReversed(ReadOnlySpan<char> source)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));

        var presence = new LatinPresence();
        for (var block = 0; block < _blocks; block++)
        {
            var blockStart = block << 6;
            var blockLength = Math.Min(64, source.Length - blockStart);
            for (var offset = 0; offset < blockLength; offset++)
            {
                var key = source[source.Length - blockStart - offset - 1];
                var bit = 1UL << offset;
                if (key <= 255u)
                {
                    _fixedData[_asciiMasksOffset + (key * _blocks) + block] |= bit;
                    presence.Add(key);
                }
                else
                {
                    AddNonAscii(key, block, bit);
                }
            }
        }
        presence.StoreTo(_fixedData, _asciiPresenceOffset);
    }

    public void ReverseSingleWord()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));

        for (int word = 0; word < 4; word++)
        {
            ulong presence = _fixedData[_asciiPresenceOffset + word];
            while (presence != 0)
            {
                ulong lowest = presence & unchecked(0UL - presence);
                int key = (word << 6) + Polyfill.PopCount(lowest - 1);
                _fixedData[key] = Polyfill.ReverseBits(_fixedData[key]) >> (64 - Length);
                presence &= presence - 1;
            }
        }

        for (int i = 0; i < _next; i++)
            _buffer[i] = Polyfill.ReverseBits(_buffer[i]) >> (64 - Length);
    }

    private void PopulateSingleBlock(ReadOnlySpan<char> source)
    {
        var presence = new LatinPresence();
        ulong[] data = _fixedData;
        for (var position = 0; position < source.Length; position++)
        {
            var key = source[position];
            var bit = 1UL << position;

            if (key <= 255u)
            {
                data[_asciiMasksOffset + key] |= bit;
                presence.Add(key);
            }
            else
            {
                AddNonAscii(key, 0, bit);
            }
        }
        presence.StoreTo(_fixedData, _asciiPresenceOffset);
    }

    // Keys on the page of the first non-Latin-1 key live in the page index;
    // only keys from other pages go to the hash table.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddNonAscii(char key, int block, ulong bit)
    {
        if (key >> 8 == _page)
        {
            int index = _pageIndex[key & 255];
            if (index == 0) index = AddPageKey(key);
            _buffer[(index - 1) * _blocks + block] |= bit;
            return;
        }
        AddNonAsciiBit(key, block, bit);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int AddPageKey(char key)
    {
        int index = NewKeyIndex();
        _pageIndex[key & 255] = (ushort)index;
        return index;
    }

    // A fresh 1-based mask index with its slice cleared.
    private int NewKeyIndex()
    {
        if (_next >= _capacity)
            GrowBuffer();
        int index = ++_next;
        // Intentionally do not clear the entire buffer. Each new key slice is cleared once.
        Array.Clear(_buffer, (index - 1) * _blocks, _blocks);
        return index;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddNonAsciiBit(char key, int block, ulong bit)
    {
        if (_page == -1)
        {
            // First non-Latin-1 key: its page becomes the single page.
            InitializeNonAsciiStorage();
            _page = key >> 8;
            int first = AddPageKey(key);
            _buffer[(first - 1) * _blocks + block] |= bit;
            return;
        }

        if (_slots == null)
        {
            _slots = ArrayPool<uint>.Shared.Rent(InitialSlotCount);
            Array.Clear(_slots, 0, InitialSlotCount);
            _slotMask = InitialSlotCount - 1;
        }

        int slot = Slot(key, _slotMask);
        int index;
        while (true)
        {
            uint entry = _slots[slot];
            if (entry == 0)
            {
                index = NewKeyIndex();
                _slots[slot] = ((uint)index << 16) | key;
                if (2 * _next > _slotMask + 1)
                    GrowSlots();
                break;
            }
            if ((char)entry == key)
            {
                index = (int)(entry >> 16);
                break;
            }
            slot = (slot + 1) & _slotMask;
        }

        _buffer[(index - 1) * _blocks + block] |= bit;
    }

    private void InitializeNonAsciiStorage()
    {
        _buffer = _pool.Rent(_capacity * _blocks);
        // A reused one-off vector keeps its own: renting it per call cost more
        // than clearing it.
        if (_pageIndex == null)
            _pageIndex = _ownsPageIndex ? new ushort[256] : ArrayPool<ushort>.Shared.Rent(256);
        Array.Clear(_pageIndex, 0, 256);
    }

    private void GrowSlots()
    {
        int count = 2 * (_slotMask + 1);
        uint[] old = _slots;
        int oldCount = _slotMask + 1;
        uint[] slots = ArrayPool<uint>.Shared.Rent(count);
        Array.Clear(slots, 0, count);
        int mask = count - 1;
        for (int i = 0; i < oldCount; i++)
        {
            uint entry = old[i];
            if (entry == 0) continue;
            int slot = Slot((char)entry, mask);
            while (slots[slot] != 0) slot = (slot + 1) & mask;
            slots[slot] = entry;
        }
        ArrayPool<uint>.Shared.Return(old);
        _slots = slots;
        _slotMask = mask;
    }

    // Fibonacci hashing spreads consecutive code points (one script) apart.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Slot(char key, int mask) => (int)((key * 0x9E3779B9u) >> 15) & mask;

    /// <summary>1-based mask index of a non-Latin-1 key, or 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FindNonAscii(char key)
    {
        if (key >> 8 == _page) return _pageIndex[key & 255];
        uint[] slots = _slots;
        if (slots == null) return 0;
        int mask = _slotMask;
        int slot = Slot(key, mask);
        while (true)
        {
            uint entry = slots[slot];
            if (entry == 0) return 0;
            if ((char)entry == key) return (int)(entry >> 16);
            slot = (slot + 1) & mask;
        }
    }


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetMask(char key, out ReadOnlySpan<ulong> mask)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));

        if (key <= 255u)
        {
            // Check presence bitmap instead of scanning the mask
            int presenceIndex = key >> 6;
            int presenceOffset = key & 63;

            if ((_fixedData[_asciiPresenceOffset + presenceIndex] & (1UL << presenceOffset)) != 0)
            {
                mask = new ReadOnlySpan<ulong>(_fixedData, _asciiMasksOffset + (key * _blocks), _blocks);
                return true;
            }

            mask = default;
            return false;
        }

        int index = FindNonAscii(key);
        if (index != 0)
        {
            mask = new ReadOnlySpan<ulong>(_buffer, (index - 1) * _blocks, _blocks);
            return true;
        }

        mask = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<ulong> GetOrZero(char key)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));

        // Dense ASCII masks are already zero for absent characters, so the
        // presence-bitmap lookup performed by TryGetMask is unnecessary here.
        if (key <= 255u)
        {
            return new ReadOnlySpan<ulong>(_fixedData, _asciiMasksOffset + (key * _blocks), _blocks);
        }

        int index = FindNonAscii(key);
        if (index != 0)
        {
            return new ReadOnlySpan<ulong>(_buffer, (index - 1) * _blocks, _blocks);
        }

        return new ReadOnlySpan<ulong>(_fixedData, _zeroMaskOffset, _blocks);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<ulong> GetOrDefault(char key, ReadOnlySpan<ulong> fallback)
    {
        return TryGetMask(key, out var mask) ? mask : fallback;
    }

    /// <summary>
    /// Useful helper if you want to check "known key".
    /// For ASCII we check the presence bitmap.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(char key)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));

        if (key <= 255u)
        {
            int presenceIndex = key >> 6;
            int presenceOffset = key & 63;
            return (_fixedData[_asciiPresenceOffset + presenceIndex] & (1UL << presenceOffset)) != 0;
        }

        return FindNonAscii(key) != 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowBuffer()
    {
        int newCapacity = _capacity * 2;
        ulong[] newBuffer = _pool.Rent(newCapacity * _blocks);

        // Copy existing non-ASCII masks
        Array.Copy(_buffer, 0, newBuffer, 0, _capacity * _blocks);

        _pool.Return(_buffer);

        _buffer = newBuffer;
        _capacity = newCapacity;
    }

    /// <summary>
    /// LCS length of the pattern and <paramref name="text"/>, with direct mask
    /// access instead of a per-symbol interface call. T must be char.
    /// </summary>
    internal int Similarity<T>(ReadOnlySpan<T> text)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));
        if (Length == 0) return 0;
#if NET8_0_OR_GREATER
        if (UseLaneGroupLcs(text.Length)) return BlockedSimilarity(text);
#endif

        ulong[] data = _fixedData;
        int blocks = _blocks;
        int tail = Length & 63;
        ulong lastMask = tail == 0 ? ulong.MaxValue : (1UL << tail) - 1;

        if (blocks == 1)
        {
            ulong s = lastMask;
            for (int i = 0; i < text.Length; i++)
            {
                char key = At(text, i);
                ulong matches;
                if (key <= 255u) matches = data[key];
                else if (!TryGetNonAsciiOffset(key, out int offset)) continue;
                else matches = _buffer[offset];
                ulong u = s & matches;
                s = unchecked((s + u) | (s - u));
            }
            return Polyfill.PopCount(~s & lastMask);
        }

        if (blocks == 2)
        {
            ulong s0 = ulong.MaxValue, s1 = lastMask;
            for (int i = 0; i < text.Length; i++)
            {
                char key = At(text, i);
                ulong m0, m1;
                if (key <= 255u)
                {
                    m0 = data[2 * key];
                    m1 = data[2 * key + 1];
                }
                else if (!TryGetNonAsciiOffset(key, out int offset)) continue;
                else
                {
                    m0 = _buffer[offset];
                    m1 = _buffer[offset + 1];
                }

                // Same update as LongestCommonSubsequence.AdvanceMultiWordRow.
                ulong u0 = s0 & m0;
                ulong t0 = unchecked(s0 + u0);
                ulong carry = LongestCommonSubsequence.AddCarry(s0, u0, t0);
                s0 = t0 | (s0 & ~u0);

                ulong u1 = s1 & m1;
                s1 = unchecked(s1 + u1 + carry) | (s1 & ~u1);
            }
            return Polyfill.PopCount(~s0) + Polyfill.PopCount(~s1 & lastMask);
        }


        ulong[] rented = blocks > 64 ? ArrayPool<ulong>.Shared.Rent(blocks) : null;
        Span<ulong> state = rented == null ? stackalloc ulong[blocks] : rented.AsSpan(0, blocks);
        try
        {
            state.Fill(ulong.MaxValue);
            state[blocks - 1] = lastMask;
            for (int i = 0; i < text.Length; i++)
            {
                char key = At(text, i);
                ReadOnlySpan<ulong> matches;
                if (key <= 255u)
                {
                    // An absent symbol leaves the row unchanged.
                    if ((data[_asciiPresenceOffset + (key >> 6)] & (1UL << (key & 63))) == 0) continue;
                    matches = new ReadOnlySpan<ulong>(data, key * blocks, blocks);
                }
                else if (!TryGetNonAsciiOffset(key, out int offset)) continue;
                else matches = new ReadOnlySpan<ulong>(_buffer, offset, blocks);

                LongestCommonSubsequence.AdvanceMultiWordRow(state, matches);
            }
            return LongestCommonSubsequence.CountZeroBits(state, Length);
        }
        finally
        {
            if (rented != null)
                ArrayPool<ulong>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// LCS length when it is at least <paramref name="scoreCutoff"/>; otherwise
    /// some value below it. Patterns of three or more words update only the
    /// words inside the Ukkonen band of each row (see
    /// <see cref="LongestCommonSubsequence.FirstBandWord"/>). T must be char.
    /// </summary>
    internal int Similarity<T>(ReadOnlySpan<T> text, int scoreCutoff)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));
        if (scoreCutoff > Length || scoreCutoff > text.Length) return 0;
        if (!LongestCommonSubsequence.IsBandNarrower(Length, text.Length, scoreCutoff))
            return Similarity(text);
#if NET8_0_OR_GREATER
        // A band over more than about three fifths of the words costs more
        // than the full recurrence in lane groups, which is exact.
        if (UseLaneGroupLcs(text.Length))
        {
            long bandWords = ((long)(Length - scoreCutoff) + 1 + (text.Length - scoreCutoff)) / 64 + 2;
            if (5 * bandWords > 3L * _blocks) return BlockedSimilarity(text);
        }
#endif

        ulong[] data = _fixedData;
        int blocks = _blocks;
        int bandLeft = Length - scoreCutoff;
        int bandRight = text.Length - scoreCutoff;
        int tail = Length & 63;

        ulong[] rented = blocks > 64 ? ArrayPool<ulong>.Shared.Rent(blocks) : null;
        Span<ulong> state = rented == null ? stackalloc ulong[blocks] : rented.AsSpan(0, blocks);
        try
        {
            state.Fill(ulong.MaxValue);
            if (tail != 0) state[blocks - 1] = (1UL << tail) - 1;
            for (int i = 0; i < text.Length; i++)
            {
                char key = At(text, i);
                int offset;
                ulong[] source;
                if (key <= 255u)
                {
                    if ((data[_asciiPresenceOffset + (key >> 6)] & (1UL << (key & 63))) == 0) continue;
                    source = data;
                    offset = key * blocks;
                }
                else if (!TryGetNonAsciiOffset(key, out offset)) continue;
                else source = _buffer;

                int first = LongestCommonSubsequence.FirstBandWord(i, bandRight);
                int last = LongestCommonSubsequence.LastBandWord(i, bandLeft, blocks);
                LongestCommonSubsequence.AdvanceMultiWordRow(
                    state.Slice(first, last - first),
                    new ReadOnlySpan<ulong>(source, offset + first, last - first));
            }
            return LongestCommonSubsequence.CountZeroBits(state, Length);
        }
        finally
        {
            if (rented != null)
                ArrayPool<ulong>.Shared.Return(rented);
        }
    }

    // Reinterprets a char element of a generic span. Every caller tests
    // T == char first; the check below keeps a future caller that forgets
    // from reading memory as the wrong type, and the JIT removes it for char.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static char At<T>(ReadOnlySpan<T> text, int index)
    {
        if (typeof(T) != typeof(char))
            ThrowNotChar(typeof(T));
#if NETSTANDARD2_1
        // No Unsafe in this surface; .NET Core JITs elide this box for T == char.
        return (char)(object)text[index];
#else
        return Unsafe.As<T, char>(ref Unsafe.AsRef(in text[index]));
#endif
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNotChar(Type type) =>
        throw new InvalidOperationException($"PatternMatchVectorChar.At requires char elements, not {type}.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetNonAsciiOffset(char key, out int offset)
    {
        int index = FindNonAscii(key);
        offset = (index - 1) * _blocks;
        return index != 0;
    }

    /// <summary>
    /// Fixed table size for <paramref name="blocks"/> words: 256 Latin-1 rows, the
    /// presence words, the zero row, and a tail pad that lets a partly filled
    /// SIMD lane group read past the last row.
    /// </summary>
    internal static int FixedDataSize(int blocks) => (256 * blocks) + 4 + blocks + LaneGroupPad;

    private static ulong[] TakeCleanFixedData(int size)
    {
        ulong[] data = t_fixedData0;
        if (data != null && data.Length >= size)
        {
            t_fixedData0 = null;
            return data;
        }
        data = t_fixedData1;
        if (data != null && data.Length >= size)
        {
            t_fixedData1 = null;
            return data;
        }

        // Round the block count up to a power of two so growing pattern sizes
        // allocate at most a few tables per thread. The size includes the tail
        // pad, so a power-of-two block count keeps its own table size.
        int blocks = 1;
        while (FixedDataSize(blocks) < size) blocks <<= 1;
        return new ulong[FixedDataSize(blocks)];
    }

    private void ReturnCleanFixedData()
    {
        ulong[] data = _fixedData;
        // Only populated Latin-1 entries were written; the zero mask never is.
        for (int word = 0; word < 4; word++)
        {
            ref ulong presenceWord = ref data[_asciiPresenceOffset + word];
            ulong presence = presenceWord;
            while (presence != 0)
            {
                int key = (word << 6) + Polyfill.PopCount((presence & unchecked(0UL - presence)) - 1);
                int start = _asciiMasksOffset + key * _blocks;
                // A call per symbol costs more than clearing a few words inline.
                if (_blocks <= 8)
                    for (int b = 0; b < _blocks; b++) data[start + b] = 0;
                else
                    Array.Clear(data, start, _blocks);
                presence &= presence - 1;
            }
            presenceWord = 0;
        }

        // Keep the two largest tables: replacing only slot 0 left slot 1 with a
        // small table for good, so two large vectors at once (forward and
        // reversed partial ratio) allocated a new table on every call.
        if (t_fixedData0 == null) t_fixedData0 = data;
        else if (t_fixedData1 == null) t_fixedData1 = data;
        else if (t_fixedData0.Length <= t_fixedData1.Length)
        {
            if (t_fixedData0.Length < data.Length) t_fixedData0 = data;
        }
        else if (t_fixedData1.Length < data.Length) t_fixedData1 = data;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_threadCached) ReturnCleanFixedData();
        else _pool.Return(_fixedData);

        if (_slots != null) ArrayPool<uint>.Shared.Return(_slots);
        if (_buffer != null) _pool.Return(_buffer);
        if (_pageIndex != null && !_ownsPageIndex)
        {
            ArrayPool<ushort>.Shared.Return(_pageIndex);
            _pageIndex = null;
        }

        // A disposed vector may stay cached for reuse (RentOneOff); holding the
        // returned arrays would keep a large pooled table alive after the pool
        // drops it, bypassing the per-thread cache limit.
        _fixedData = null;
        _buffer = null;
        _slots = null;
        _page = -1;
    }
}

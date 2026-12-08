using System;
using System.Buffers;
using System.Runtime.CompilerServices;
#if NET8_0_OR_GREATER
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

namespace Raffinert.FuzzySharp.Utils;

/// <summary>
/// PatternMatchVector specialized for char with RapidFuzz-style fast path:
/// - ASCII/extended-ASCII chars (0..255) stored in a dense array (no hashing)
/// - Other chars stored in a pooled open-addressed index table + pooled dense buffer
///
/// Each char maps to a mask of length <see cref="Blocks"/> ulongs.
/// Bit position indicates where that char occurs in the pattern.
/// </summary>
internal sealed class PatternMatchVectorChar : IPatternMatchVectorImpl<char>
{
    private readonly ArrayPool<ulong> _pool;
    // Non-Latin-1 keys only, allocated lazily: an open-addressed table with
    // linear probing. A slot holds (index << 16) | key with a 1-based mask
    // index, so 0 is the empty sentinel. Load stays at most one half.
    private uint[] _slots;
    private int _slotMask;
    // When every non-Latin-1 key shares one 256-symbol page (one script, such
    // as Cyrillic or Greek), _page is that page and _pageIndex maps the low
    // byte to the 1-based mask index, so a lookup needs no probing and a key
    // from another page is absent at once. -1: no key yet; -2: several pages.
    private ushort[] _pageIndex;
    private int _page;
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
        // The tail pad lets a partly filled SIMD lane group read past the last row.
        int totalFixedSize = (256 * _blocks) + 4 + _blocks + LaneGroupPad;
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
        _pageIndex = null;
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
            return new PatternMatchVectorChar(length, EstimatedNonLatinSymbols(length), blocks);
        vector.Initialize(length, EstimatedNonLatinSymbols(length), blocks, threadCacheAllowed: true);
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

    // A key already seen on the single page is set without probing.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddNonAscii(char key, int block, ulong bit)
    {
        if (_page >= 0 && key >> 8 == _page)
        {
            int index = _pageIndex[key & 255];
            if (index != 0)
            {
                _buffer[(index - 1) * _blocks + block] |= bit;
                return;
            }
        }
        AddNonAsciiBit(key, block, bit);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddNonAsciiBit(char key, int block, ulong bit)
    {
        if (_slots == null)
        {
            InitializeNonAsciiStorage();
        }

        int slot = Slot(key, _slotMask);
        int index;
        while (true)
        {
            uint entry = _slots[slot];
            if (entry == 0)
            {
                if (_next >= _capacity)
                    GrowBuffer();

                index = ++_next;
                _slots[slot] = ((uint)index << 16) | key;
                if (_page == -1) _page = key >> 8;
                if (_page == key >> 8) _pageIndex[key & 255] = (ushort)index;
                else _page = -2;

                // Clear this character's slice once
                Array.Clear(_buffer, (index - 1) * _blocks, _blocks);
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
        // Intentionally do not clear the entire buffer. Each new key slice is cleared once.
        _slots = ArrayPool<uint>.Shared.Rent(InitialSlotCount);
        Array.Clear(_slots, 0, InitialSlotCount);
        _slotMask = InitialSlotCount - 1;
        _pageIndex = ArrayPool<ushort>.Shared.Rent(256);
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
        int page = _page;
        if (page >= 0)
            return key >> 8 == page ? _pageIndex[key & 255] : 0;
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
        if (scoreCutoff > Length || scoreCutoff > text.Length) return 0;
        if (!LongestCommonSubsequence.IsBandNarrower(Length, text.Length, scoreCutoff))
            return Similarity(text);
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));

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

    /// <summary>
    /// Uniform-cost Levenshtein distance from this pattern to <paramref name="text"/>
    /// (Myers/Hyyrö), reading masks straight from the table. One and two words
    /// keep their state in registers; longer patterns try narrow bands first
    /// and then run the blocked recurrence. The distance is read from the last
    /// column, so no score is updated per text element.
    /// </summary>
    internal int LevenshteinDistance<T>(ReadOnlySpan<T> text)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));
        int m = Length;
        if (m == 0) return text.Length;

        ulong[] data = _fixedData;
        int blocks = _blocks;

        if (blocks == 1)
        {
            var word = new MyersWord(m);
            for (int i = 0; i < text.Length; i++)
            {
                char key = At(text, i);
                ulong pm;
                if (key <= 255u) pm = data[key];
                else pm = TryGetNonAsciiOffset(key, out int offset) ? _buffer[offset] : 0UL;
                word.Step(pm);
            }
            return word.Distance(m, text.Length);
        }

        if (blocks == 2)
        {
            var words = new MyersTwoWords(m);
            for (int i = 0; i < text.Length; i++)
            {
                char key = At(text, i);
                ulong pm0 = 0, pm1 = 0;
                if (key <= 255u)
                {
                    pm0 = data[2 * key];
                    pm1 = data[2 * key + 1];
                }
                else if (TryGetNonAsciiOffset(key, out int offset))
                {
                    pm0 = _buffer[offset];
                    pm1 = _buffer[offset + 1];
                }
                words.Step(pm0, pm1);
            }
            return words.Distance(text.Length);
        }

        int banded = BandedFirstDistance(text);
        if (banded >= 0) return banded;
        // Three words: a row-wise pass with every word in registers outruns a
        // lane group with an idle lane, whose skewed vector chain is longer.
        if (blocks == 3) return Levenshtein3Words(text);
        return BlockedLevenshteinDistance(text);
    }

    /// <summary>Myers' recurrence for a pattern of exactly 3 words, all in registers, row by row.</summary>
    private int Levenshtein3Words<T>(ReadOnlySpan<T> text)
    {
        ulong[] data = _fixedData;
        int zeroOffset = _zeroMaskOffset;
        ulong vp0 = ulong.MaxValue, vn0 = 0;
        ulong vp1 = ulong.MaxValue, vn1 = 0;
        ulong vp2 = ulong.MaxValue, vn2 = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char key = At(text, i);
            ulong[] source = data;
            int offset;
            if (key <= 255u) offset = key * 3;
            else if (TryGetNonAsciiOffset(key, out offset)) source = _buffer;
            else offset = zeroOffset;
            var pms = new ReadOnlySpan<ulong>(source, offset, 3);
            ulong hp = 1, hn = 0, xv, eq, xh, ph, mh, hpOut;
            ulong pm0 = pms[0];
            xv = pm0 | vn0;
            eq = pm0 | hn;
            xh = (((eq & vp0) + vp0) ^ vp0) | eq;
            ph = vn0 | ~(xh | vp0);
            mh = vp0 & xh;
            hpOut = ph >> 63;
            ph = (ph << 1) | hp;
            ulong hnOut0 = mh >> 63;
            mh = (mh << 1) | hn;
            vp0 = mh | ~(xv | ph);
            vn0 = ph & xv;
            hp = hpOut;
            hn = hnOut0;
            ulong pm1 = pms[1];
            xv = pm1 | vn1;
            eq = pm1 | hn;
            xh = (((eq & vp1) + vp1) ^ vp1) | eq;
            ph = vn1 | ~(xh | vp1);
            mh = vp1 & xh;
            hpOut = ph >> 63;
            ph = (ph << 1) | hp;
            ulong hnOut1 = mh >> 63;
            mh = (mh << 1) | hn;
            vp1 = mh | ~(xv | ph);
            vn1 = ph & xv;
            hp = hpOut;
            hn = hnOut1;
            ulong pm2 = pms[2];
            xv = pm2 | vn2;
            eq = pm2 | hn;
            xh = (((eq & vp2) + vp2) ^ vp2) | eq;
            ph = vn2 | ~(xh | vp2);
            mh = vp2 & xh;
            hpOut = ph >> 63;
            ph = (ph << 1) | hp;
            ulong hnOut2 = mh >> 63;
            mh = (mh << 1) | hn;
            vp2 = mh | ~(xv | ph);
            vn2 = ph & xv;
            hp = hpOut;
            hn = hnOut2;
        }
        int m = Length;
        return text.Length + VerticalDelta(vp0, vn0, m, 0) + VerticalDelta(vp1, vn1, m, 1) + VerticalDelta(vp2, vn2, m, 2);
    }

    // Distance tried first by the single-word small band; exact up to it.
    private const int ProbeDistance = 31;
    // Words past the last row of a mask table, read by idle lanes of a lane group.
    private const int LaneGroupPad = 16;
    // Rows after which a probe whose score grew fast gives up.
    private const int ProbeRows = 24;

    /// <summary>
    /// The distance of a similar pair through narrow bands, or -1 when the full
    /// recurrence should run. A single-word band of <see cref="ProbeDistance"/>
    /// goes first: exact when the distance fits, and on a dissimilar pair it
    /// stops after a few rows, once its diagonal score leaves the band. The row
    /// where it stopped extrapolates the score over the whole text; when a band
    /// of that width (Ukkonen, see <see cref="Levenshtein.LevenshteinBand"/>)
    /// covers well under half of the pattern's words it runs, exact when the
    /// distance is within it, widening while it stays that narrow.
    /// </summary>
    private int BandedFirstDistance<T>(ReadOnlySpan<T> text)
    {
        int m = Length, n = text.Length;
        if (Math.Abs(m - n) > ProbeDistance || m <= ProbeDistance)
            return -1;

        ulong[] data = _fixedData;
        int blocks = _blocks;
        int zeroOffset = _zeroMaskOffset;
        var probe = new Levenshtein.SmallBand(m, n, ProbeDistance);
        int rows = 0;
        while (rows < n)
        {
            char key = At(text, rows);
            ulong[] source = data;
            int offset;
            if (key <= 255u) offset = key * blocks;
            else if (TryGetNonAsciiOffset(key, out offset)) source = _buffer;
            else offset = zeroOffset;
            rows++;
            if (!probe.Step(new ReadOnlySpan<ulong>(source, offset, blocks))) break;
            // The tracked score starts at k and grows by at most one per row.
            // Growing by more than half a step per row over the first rows
            // marks a dissimilar pair: stop probing and run the full kernel.
            if (rows == ProbeRows && probe.Distance - ProbeDistance > ProbeRows / 2)
                return -1;
        }
        if (probe.Distance <= ProbeDistance)
            return probe.Distance;

        // The diagonal score passed 2k + n - m >= 2k after `rows` rows.
        long estimate = (2L * ProbeDistance + 2) * n / rows;
        for (long k = Math.Max(estimate, 2L * ProbeDistance + 1); IsBandCheap(k, blocks); k *= 2)
        {
            int distance = LevenshteinDistance(text, (int)k);
            if (distance <= k)
                return distance;
        }
        return -1;
    }

    /// <summary>
    /// True when a band of <paramref name="maxDistance"/> updates at most about
    /// a third of the words per row, so it beats the full vectorized recurrence.
    /// </summary>
    private static bool IsBandCheap(long maxDistance, int blocks) =>
        3 * ((maxDistance + 1) / 64 + 2) <= blocks;

    // Text lengths whose per-position scratch (an offset and a carry byte) stays on the stack.
    private const int StackScratchLength = 1024;
    // Zero-row entries on both sides of the offsets, read by idle SIMD lanes:
    // the widest group (16 words) reads up to 15 positions outside the text.
    private const int OffsetPad = 16;

    /// <summary>
    /// Myers' blocked recurrence for patterns of three or more words, advanced
    /// column-wise: a group of adjacent words runs over the whole text with its
    /// vectors in registers, and the horizontal delta leaving the group at every
    /// text position (two bits: +1, -1) is kept for the next group. As in Myers
    /// (1999), a -1 entering a word sets the lowest bit of its match mask, so no
    /// addition carry crosses words. D[0][n] = n, so the distance is n plus the
    /// vertical deltas of the last column.
    /// </summary>
    [SkipLocalsInit]
    private int BlockedLevenshteinDistance<T>(ReadOnlySpan<T> text)
    {
        int n = text.Length;
        int m = Length;
        int blocks = _blocks;
        byte[] rentedCarries = null;
        int[] rentedOffsets = null;
        ulong[] rentedTable = null;
        Span<byte> carries = n <= StackScratchLength
            ? stackalloc byte[StackScratchLength]
            : (rentedCarries = ArrayPool<byte>.Shared.Rent(n));
        Span<int> offsets = n <= StackScratchLength
            ? stackalloc int[StackScratchLength + 2 * OffsetPad]
            : (rentedOffsets = ArrayPool<int>.Shared.Rent(n + 2 * OffsetPad));
        carries = carries.Slice(0, n);
        offsets = offsets.Slice(0, n + 2 * OffsetPad);
        try
        {
            // Mask row offsets into one table, in reverse text order: position j
            // is at OffsetPad + n - 1 - j, so the positions t, t - 1, ... that
            // the lanes of a skewed group read lie at increasing addresses. A
            // Latin-1 pattern reads its own table, whose zero row serves absent
            // symbols; a pattern with other symbols gets a compact copy of its
            // rows, so every lane loads from a single array.
            ulong[] table = _fixedData;
            int zeroOffset = _zeroMaskOffset;
            Span<int> reversed = offsets.Slice(OffsetPad, n);
            if (_buffer != null)
            {
                rentedTable = BuildCompactTable(text, reversed);
                table = rentedTable;
                zeroOffset = 0;
            }
            else
            {
                for (int j = 0; j < n; j++)
                {
                    char key = At(text, j);
                    Item(reversed, n - 1 - j) = key <= 255u ? key * blocks : zeroOffset;
                }
            }
            offsets.Slice(0, OffsetPad).Fill(zeroOffset);
            offsets.Slice(n + OffsetPad).Fill(zeroOffset);
            // Row 0 grows by one per text element: +1 enters the first word everywhere.
            carries.Fill(1);

            int sum = n;
            int b = 0;
#if NET8_0_OR_GREATER
            if (Avx512F.IsSupported && Avx2.IsSupported && Vector512.IsHardwareAccelerated)
            {
                for (; b + 16 <= blocks; b += 16)
                    sum += LaneGroup16(table, offsets, carries, b, m);
                // Twelve or more words left: one group with idle top lanes
                // beats an eight-word group and a four-word one in turn.
                if (blocks - b >= 12)
                {
                    sum += LaneGroup16(table, offsets, carries, b, m);
                    b = blocks;
                }
            }
            if (Avx2.IsSupported)
            {
                for (; b + 8 <= blocks; b += 8)
                    sum += LaneGroup8(table, offsets, carries, b, m);
                // The last group may leave its top lanes idle: their words lie
                // past the pattern, read the table's tail pad, add no delta,
                // and only the next group, of which there is none, would read
                // their carries.
                if (blocks - b >= 5)
                {
                    sum += LaneGroup8(table, offsets, carries, b, m);
                    b = blocks;
                }
                else if (blocks - b >= 3)
                {
                    sum += LaneGroup4(table, offsets, carries, b, m);
                    b = blocks;
                }
            }
#endif
            int last = OffsetPad + n - 1;
            for (; b + 1 < blocks; b += 2)
            {
                ulong vp0 = ulong.MaxValue, vn0 = 0, vp1 = ulong.MaxValue, vn1 = 0;
                for (int j = 0; j < carries.Length; j++)
                {
                    int index = Item(offsets, last - j) + b;
                    ulong pm0 = Item(table, index), pm1 = Item(table, index + 1);
                    uint carry = Item(carries, j);
                    ulong hpIn = carry & 1, hnIn = carry >> 1;

                    ulong xv = pm0 | vn0;
                    ulong eq = pm0 | hnIn;
                    ulong xh = (((eq & vp0) + vp0) ^ vp0) | eq;
                    ulong ph = vn0 | ~(xh | vp0);
                    ulong mh = vp0 & xh;
                    ulong hpMid = ph >> 63, hnMid = mh >> 63;
                    ph = (ph << 1) | hpIn;
                    mh = (mh << 1) | hnIn;
                    vp0 = mh | ~(xv | ph);
                    vn0 = ph & xv;

                    xv = pm1 | vn1;
                    eq = pm1 | hnMid;
                    xh = (((eq & vp1) + vp1) ^ vp1) | eq;
                    ph = vn1 | ~(xh | vp1);
                    mh = vp1 & xh;
                    Item(carries, j) = (byte)((ph >> 63) | ((mh >> 63) << 1));
                    ph = (ph << 1) | hpMid;
                    mh = (mh << 1) | hnMid;
                    vp1 = mh | ~(xv | ph);
                    vn1 = ph & xv;
                }
                sum += VerticalDelta(vp0, vn0, m, b) + VerticalDelta(vp1, vn1, m, b + 1);
            }

            if (b < blocks)
            {
                ulong vp = ulong.MaxValue, vn = 0;
                for (int j = 0; j < carries.Length; j++)
                {
                    ulong pm = Item(table, Item(offsets, last - j) + b);
                    uint carry = Item(carries, j);
                    ulong hpIn = carry & 1, hnIn = carry >> 1;
                    ulong xv = pm | vn;
                    ulong eq = pm | hnIn;
                    ulong xh = (((eq & vp) + vp) ^ vp) | eq;
                    ulong ph = vn | ~(xh | vp);
                    ulong mh = vp & xh;
                    ph = (ph << 1) | hpIn;
                    mh = (mh << 1) | hnIn;
                    vp = mh | ~(xv | ph);
                    vn = ph & xv;
                }
                sum += VerticalDelta(vp, vn, m, b);
            }
            return sum;
        }
        finally
        {
            if (rentedCarries != null) ArrayPool<byte>.Shared.Return(rentedCarries);
            if (rentedOffsets != null) ArrayPool<int>.Shared.Return(rentedOffsets);
            if (rentedTable != null) ArrayPool<ulong>.Shared.Return(rentedTable);
        }
    }

    /// <summary>
    /// Copies the rows of the symbols this pattern holds into a rented table
    /// (row 0 all zero, then the Latin-1 symbols, then the others) and writes
    /// the row offset of text element j into <paramref name="reversed"/> at n - 1 - j.
    /// </summary>
    [SkipLocalsInit]
    private ulong[] BuildCompactTable<T>(ReadOnlySpan<T> text, Span<int> reversed)
    {
        int blocks = _blocks;
        ulong[] data = _fixedData;
        Span<int> latinRow = stackalloc int[256];
        latinRow.Clear();
        int rows = 1;
        for (int word = 0; word < 4; word++)
        {
            ulong presence = data[_asciiPresenceOffset + word];
            while (presence != 0)
            {
                int key = (word << 6) + Polyfill.TrailingZeroCount(presence);
                latinRow[key] = rows++;
                presence &= presence - 1;
            }
        }
        int otherStart = rows;
        rows += _next;

        ulong[] table = ArrayPool<ulong>.Shared.Rent(rows * blocks + LaneGroupPad);
        Array.Clear(table, 0, blocks);
        for (int key = 0; key < 256; key++)
        {
            int row = latinRow[key];
            if (row != 0) Array.Copy(data, key * blocks, table, row * blocks, blocks);
        }
        Array.Copy(_buffer, 0, table, otherStart * blocks, _next * blocks);

        int n = reversed.Length;
        for (int j = 0; j < n; j++)
        {
            char key = At(text, j);
            int offset;
            if (key <= 255u) offset = latinRow[key] * blocks;
            else if (TryGetNonAsciiOffset(key, out offset)) offset += otherStart * blocks;
            else offset = 0;
            reversed[n - 1 - j] = offset;
        }
        return table;
    }

#if NET8_0_OR_GREATER
    // Skewed lane groups. Lane k of a group holds word b + k and at step t
    // advances it over text position t - k, so the horizontal delta it needs
    // left lane k - 1 one step earlier: deltas move up one lane per step, lane
    // 0 reads the delta entering the group and the top lane writes the one
    // leaving it. Two vectors run per step, the second one vector's width of
    // positions behind the first and fed by its top lane, so their dependency
    // chains overlap. Masks are gathered: the lanes' row offsets are adjacent
    // in the reversed offsets. Lanes outside the text keep their state.

    /// <summary>Words [b, b + 16) in two eight-lane vectors.</summary>
    private static unsafe int LaneGroup16(ulong[] table, Span<int> offsets, Span<byte> carries, int b, int m)
    {
        int n = carries.Length;
        var vpA = Vector512<ulong>.AllBitsSet;
        var vnA = Vector512<ulong>.Zero;
        var hA = Vector512<ulong>.Zero;
        var vpB = Vector512<ulong>.AllBitsSet;
        var vnB = Vector512<ulong>.Zero;
        var hB = Vector512<ulong>.Zero;
        var wordsA = Vector256.Create(b, b + 1, b + 2, b + 3, b + 4, b + 5, b + 6, b + 7);
        var wordsB = wordsA + Vector256.Create(8);
        var lane = Vector512.Create(0L, 1L, 2L, 3L, 4L, 5L, 6L, 7L);
        var limit = Vector512.Create((long)n);

        fixed (ulong* rows = table)
        fixed (int* offset = offsets)
        fixed (byte* carry = carries)
        {
            int top = OffsetPad + n - 1;
            int steps = n + 15;
            for (int t = 0; t < steps; t++)
            {
                int* at = offset + (top - t);
                // .NET exposes no 512-bit gather: two 256-bit halves each.
                var indexA = Avx.LoadVector256(at) + wordsA;
                var indexB = Avx.LoadVector256(at + 8) + wordsB;
                var pmA = Vector512.Create(
                    Avx2.GatherVector256(rows, indexA.GetLower(), 8),
                    Avx2.GatherVector256(rows, indexA.GetUpper(), 8));
                var pmB = Vector512.Create(
                    Avx2.GatherVector256(rows, indexB.GetLower(), 8),
                    Avx2.GatherVector256(rows, indexB.GetUpper(), 8));

                var carryIn = Vector512.Create(t < n ? (ulong)carry[t] : 0UL);
                var hinA = Avx512F.AlignRight64(hA, carryIn, 7);
                var hinB = Avx512F.AlignRight64(hB, hA, 7);
                var nvpAhp = hinA & Vector512.Create(1UL);
                var nvpAhn = Vector512.ShiftRightLogical(hinA, 1);
                var nvpAxv = pmA | vnA;
                var nvpAeq = pmA | nvpAhn;
                var nvpAxh = (((nvpAeq & vpA) + vpA) ^ vpA) | nvpAeq;
                var nvpAph = vnA | ~(nvpAxh | vpA);
                var nvpAmh = vpA & nvpAxh;
                hA = Vector512.ShiftRightLogical(nvpAph, 63) | (Vector512.ShiftRightLogical(nvpAmh, 62) & Vector512.Create(2UL));
                nvpAph = Vector512.ShiftLeft(nvpAph, 1) | nvpAhp;
                nvpAmh = Vector512.ShiftLeft(nvpAmh, 1) | nvpAhn;
                var nvnA = nvpAph & nvpAxv;
                var nvpA = nvpAmh | ~(nvpAxv | nvpAph);
                var nvpBhp = hinB & Vector512.Create(1UL);
                var nvpBhn = Vector512.ShiftRightLogical(hinB, 1);
                var nvpBxv = pmB | vnB;
                var nvpBeq = pmB | nvpBhn;
                var nvpBxh = (((nvpBeq & vpB) + vpB) ^ vpB) | nvpBeq;
                var nvpBph = vnB | ~(nvpBxh | vpB);
                var nvpBmh = vpB & nvpBxh;
                hB = Vector512.ShiftRightLogical(nvpBph, 63) | (Vector512.ShiftRightLogical(nvpBmh, 62) & Vector512.Create(2UL));
                nvpBph = Vector512.ShiftLeft(nvpBph, 1) | nvpBhp;
                nvpBmh = Vector512.ShiftLeft(nvpBmh, 1) | nvpBhn;
                var nvnB = nvpBph & nvpBxv;
                var nvpB = nvpBmh | ~(nvpBxv | nvpBph);

                if (t >= 15 && t < n)
                {
                    vpA = nvpA; vnA = nvnA;
                    vpB = nvpB; vnB = nvnB;
                }
                else
                {
                    var posA = Vector512.Create((long)t) - lane;
                    var posB = posA - Vector512.Create(8L);
                    var activeA = (Vector512.GreaterThanOrEqual(posA, Vector512<long>.Zero) & Vector512.LessThan(posA, limit)).AsUInt64();
                    var activeB = (Vector512.GreaterThanOrEqual(posB, Vector512<long>.Zero) & Vector512.LessThan(posB, limit)).AsUInt64();
                    vpA = Vector512.ConditionalSelect(activeA, nvpA, vpA);
                    vnA = Vector512.ConditionalSelect(activeA, nvnA, vnA);
                    vpB = Vector512.ConditionalSelect(activeB, nvpB, vpB);
                    vnB = Vector512.ConditionalSelect(activeB, nvnB, vnB);
                }

                if (t >= 15 && t - 15 < n)
                    carry[t - 15] = (byte)hB.GetElement(7);
            }
        }

        int sum = 0;
        for (int k = 0; k < 8; k++)
        {
            sum += VerticalDelta(vpA.GetElement(k), vnA.GetElement(k), m, b + k);
            sum += VerticalDelta(vpB.GetElement(k), vnB.GetElement(k), m, b + 8 + k);
        }
        return sum;
    }

    /// <summary>Words [b, b + 8) in two four-lane vectors.</summary>
    private static unsafe int LaneGroup8(ulong[] table, Span<int> offsets, Span<byte> carries, int b, int m)
    {
        int n = carries.Length;
        var vpA = Vector256<ulong>.AllBitsSet;
        var vnA = Vector256<ulong>.Zero;
        var hA = Vector256<ulong>.Zero;
        var vpB = Vector256<ulong>.AllBitsSet;
        var vnB = Vector256<ulong>.Zero;
        var hB = Vector256<ulong>.Zero;
        var wordsA = Vector128.Create(b, b + 1, b + 2, b + 3);
        var wordsB = wordsA + Vector128.Create(4);
        var lane = Vector256.Create(0L, 1L, 2L, 3L);
        var limit = Vector256.Create((long)n);

        fixed (ulong* rows = table)
        fixed (int* offset = offsets)
        fixed (byte* carry = carries)
        {
            int top = OffsetPad + n - 1;
            int steps = n + 7;
            for (int t = 0; t < steps; t++)
            {
                int* at = offset + (top - t);
                var pmA = Avx2.GatherVector256(rows, Sse2.LoadVector128(at) + wordsA, 8);
                var pmB = Avx2.GatherVector256(rows, Sse2.LoadVector128(at + 4) + wordsB, 8);

                var carryIn = Vector256.Create(t < n ? (ulong)carry[t] : 0UL);
                var hinA = ShiftLanesUp(hA, carryIn);
                var hinB = ShiftLanesUp(hB, hA);
                var nvpAhp = hinA & Vector256.Create(1UL);
                var nvpAhn = Vector256.ShiftRightLogical(hinA, 1);
                var nvpAxv = pmA | vnA;
                var nvpAeq = pmA | nvpAhn;
                var nvpAxh = (((nvpAeq & vpA) + vpA) ^ vpA) | nvpAeq;
                var nvpAph = vnA | ~(nvpAxh | vpA);
                var nvpAmh = vpA & nvpAxh;
                hA = Vector256.ShiftRightLogical(nvpAph, 63) | (Vector256.ShiftRightLogical(nvpAmh, 62) & Vector256.Create(2UL));
                nvpAph = Vector256.ShiftLeft(nvpAph, 1) | nvpAhp;
                nvpAmh = Vector256.ShiftLeft(nvpAmh, 1) | nvpAhn;
                var nvnA = nvpAph & nvpAxv;
                var nvpA = nvpAmh | ~(nvpAxv | nvpAph);
                var nvpBhp = hinB & Vector256.Create(1UL);
                var nvpBhn = Vector256.ShiftRightLogical(hinB, 1);
                var nvpBxv = pmB | vnB;
                var nvpBeq = pmB | nvpBhn;
                var nvpBxh = (((nvpBeq & vpB) + vpB) ^ vpB) | nvpBeq;
                var nvpBph = vnB | ~(nvpBxh | vpB);
                var nvpBmh = vpB & nvpBxh;
                hB = Vector256.ShiftRightLogical(nvpBph, 63) | (Vector256.ShiftRightLogical(nvpBmh, 62) & Vector256.Create(2UL));
                nvpBph = Vector256.ShiftLeft(nvpBph, 1) | nvpBhp;
                nvpBmh = Vector256.ShiftLeft(nvpBmh, 1) | nvpBhn;
                var nvnB = nvpBph & nvpBxv;
                var nvpB = nvpBmh | ~(nvpBxv | nvpBph);

                if (t >= 7 && t < n)
                {
                    vpA = nvpA; vnA = nvnA;
                    vpB = nvpB; vnB = nvnB;
                }
                else
                {
                    var posA = Vector256.Create((long)t) - lane;
                    var posB = posA - Vector256.Create(4L);
                    var activeA = (Vector256.GreaterThanOrEqual(posA, Vector256<long>.Zero) & Vector256.LessThan(posA, limit)).AsUInt64();
                    var activeB = (Vector256.GreaterThanOrEqual(posB, Vector256<long>.Zero) & Vector256.LessThan(posB, limit)).AsUInt64();
                    vpA = Vector256.ConditionalSelect(activeA, nvpA, vpA);
                    vnA = Vector256.ConditionalSelect(activeA, nvnA, vnA);
                    vpB = Vector256.ConditionalSelect(activeB, nvpB, vpB);
                    vnB = Vector256.ConditionalSelect(activeB, nvnB, vnB);
                }

                if (t >= 7 && t - 7 < n)
                    carry[t - 7] = (byte)hB.GetElement(3);
            }
        }

        int sum = 0;
        for (int k = 0; k < 4; k++)
        {
            sum += VerticalDelta(vpA.GetElement(k), vnA.GetElement(k), m, b + k);
            sum += VerticalDelta(vpB.GetElement(k), vnB.GetElement(k), m, b + 4 + k);
        }
        return sum;
    }

    /// <summary>Words [b, b + 4) in one four-lane vector.</summary>
    private static unsafe int LaneGroup4(ulong[] table, Span<int> offsets, Span<byte> carries, int b, int m)
    {
        int n = carries.Length;
        var vp = Vector256<ulong>.AllBitsSet;
        var vn = Vector256<ulong>.Zero;
        var h = Vector256<ulong>.Zero;
        var words = Vector128.Create(b, b + 1, b + 2, b + 3);
        var lane = Vector256.Create(0L, 1L, 2L, 3L);
        var limit = Vector256.Create((long)n);

        fixed (ulong* rows = table)
        fixed (int* offset = offsets)
        fixed (byte* carry = carries)
        {
            int top = OffsetPad + n - 1;
            int steps = n + 3;
            for (int t = 0; t < steps; t++)
            {
                var pm = Avx2.GatherVector256(rows, Sse2.LoadVector128(offset + (top - t)) + words, 8);
                var carryIn = Vector256.Create(t < n ? (ulong)carry[t] : 0UL);
                var hin = ShiftLanesUp(h, carryIn);
                var nvphp = hin & Vector256.Create(1UL);
                var nvphn = Vector256.ShiftRightLogical(hin, 1);
                var nvpxv = pm | vn;
                var nvpeq = pm | nvphn;
                var nvpxh = (((nvpeq & vp) + vp) ^ vp) | nvpeq;
                var nvpph = vn | ~(nvpxh | vp);
                var nvpmh = vp & nvpxh;
                h = Vector256.ShiftRightLogical(nvpph, 63) | (Vector256.ShiftRightLogical(nvpmh, 62) & Vector256.Create(2UL));
                nvpph = Vector256.ShiftLeft(nvpph, 1) | nvphp;
                nvpmh = Vector256.ShiftLeft(nvpmh, 1) | nvphn;
                var nvn = nvpph & nvpxv;
                var nvp = nvpmh | ~(nvpxv | nvpph);

                if (t >= 3 && t < n)
                {
                    vp = nvp;
                    vn = nvn;
                }
                else
                {
                    var pos = Vector256.Create((long)t) - lane;
                    var active = (Vector256.GreaterThanOrEqual(pos, Vector256<long>.Zero) & Vector256.LessThan(pos, limit)).AsUInt64();
                    vp = Vector256.ConditionalSelect(active, nvp, vp);
                    vn = Vector256.ConditionalSelect(active, nvn, vn);
                }

                if (t >= 3 && t - 3 < n)
                    carry[t - 3] = (byte)h.GetElement(3);
            }
        }

        int sum = 0;
        for (int k = 0; k < 4; k++)
            sum += VerticalDelta(vp.GetElement(k), vn.GetElement(k), m, b + k);
        return sum;
    }

    /// <summary>Lanes moved up by one: lane 0 takes lane 3 of <paramref name="below"/>, lane k lane k - 1 of <paramref name="h"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ulong> ShiftLanesUp(Vector256<ulong> h, Vector256<ulong> below)
    {
        // [below.hi128, h.lo128], then per 128-bit half (h : x) >> 8 bytes.
        var x = Avx2.Permute2x128(below, h, 0x21);
        return Avx2.AlignRight(h.AsByte(), x.AsByte(), 8).AsUInt64();
    }
#endif

    // Unchecked element access for the word-pair kernel, whose indices are
    // valid by construction; older targets keep the bounds checks.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref T Item<T>(Span<T> span, int index)
    {
#if NET8_0_OR_GREATER
        return ref Unsafe.Add(ref MemoryMarshal.GetReference(span), (nint)(uint)index);
#else
        return ref span[index];
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Item(ulong[] array, int index)
    {
#if NET8_0_OR_GREATER
        return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), (nint)(uint)index);
#else
        return array[index];
#endif
    }

    /// <summary>Sum of the vertical deltas of word <paramref name="block"/> over the pattern's bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int VerticalDelta(ulong vp, ulong vn, int m, int block)
    {
        int bits = m - (block << 6);
        if (bits <= 0) return 0; // an idle lane past the pattern
        ulong mask = bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
        return Polyfill.PopCount(vp & mask) - Polyfill.PopCount(vn & mask);
    }

    /// <summary>
    /// Uniform Levenshtein distance when it is at most <paramref name="maxDistance"/>;
    /// otherwise some value above it. Patterns of three or more words update only
    /// the words inside the Ukkonen band (see <see cref="Levenshtein.LevenshteinBand"/>).
    /// T must be char.
    /// </summary>
    internal int LevenshteinDistance<T>(ReadOnlySpan<T> text, int maxDistance)
    {
        if (Levenshtein.UseSmallBand(Length, text.Length, maxDistance))
            return SmallBandLevenshteinDistance(text, maxDistance);
        if (!Levenshtein.IsBandNarrower(Length, text.Length, maxDistance))
            return LevenshteinDistance(text);
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));

        ulong[] data = _fixedData;
        int blocks = _blocks;
        ulong[] masks = ArrayPool<ulong>.Shared.Rent(2 * blocks);
        int[] scores = ArrayPool<int>.Shared.Rent(blocks);
        try
        {
            var band = new Levenshtein.LevenshteinBand(masks.AsSpan(0, blocks), masks.AsSpan(blocks, blocks),
                scores.AsSpan(0, blocks), Length, text.Length, maxDistance);
            int zeroOffset = _zeroMaskOffset;
            for (int i = 0; i < text.Length; i++)
            {
                char key = At(text, i);
                ulong[] source = data;
                int offset;
                if (key <= 255u) offset = key * blocks;
                else if (TryGetNonAsciiOffset(key, out offset)) source = _buffer;
                else offset = zeroOffset;
                band.Range(i, out int first, out int last);
                band.Advance(new ReadOnlySpan<ulong>(source, offset, blocks), first, last);
            }
            return band.Distance;
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(masks);
            ArrayPool<int>.Shared.Return(scores);
        }
    }

    private int SmallBandLevenshteinDistance<T>(ReadOnlySpan<T> text, int maxDistance)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVectorChar));
        ulong[] data = _fixedData;
        int blocks = _blocks;
        int zeroOffset = _zeroMaskOffset;
        var band = new Levenshtein.SmallBand(Length, text.Length, maxDistance);
        for (int i = 0; i < text.Length; i++)
        {
            char key = At(text, i);
            ulong[] source = data;
            int offset;
            if (key <= 255u) offset = key * blocks;
            else if (TryGetNonAsciiOffset(key, out offset)) source = _buffer;
            else offset = zeroOffset;
            if (!band.Step(new ReadOnlySpan<ulong>(source, offset, blocks))) break;
        }
        return band.Distance;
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
        // allocate at most a few tables per thread.
        int blocks = 1;
        while (256 * blocks + 4 + blocks < size) blocks <<= 1;
        return new ulong[256 * blocks + 4 + blocks];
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

        if (_slots != null)
        {
            ArrayPool<uint>.Shared.Return(_slots);
            ArrayPool<ushort>.Shared.Return(_pageIndex);
            _pool.Return(_buffer);
        }

        // A disposed vector may stay cached for reuse (RentOneOff); holding the
        // returned arrays would keep a large pooled table alive after the pool
        // drops it, bypassing the per-thread cache limit.
        _fixedData = null;
        _buffer = null;
        _slots = null;
        _pageIndex = null;
        _page = -1;
    }
}

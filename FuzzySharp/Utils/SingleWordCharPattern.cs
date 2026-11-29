using System;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.Utils;

// Caller-owned storage. Latin-1 uses direct indexing; other UTF-16 units use a
// half-full open-addressed table. A zero mask is the empty-slot sentinel, so NUL
// itself is a valid key. No object or interface dispatch is needed in the row loop.
internal readonly ref struct SingleWordCharPattern
{
    private readonly Span<ulong> _masks;
    private readonly Span<char> _keys;
    private readonly bool _latin;
    private readonly bool _ascii;
    internal readonly int Length;
    internal bool IsAscii => _ascii;
    internal ReadOnlySpan<ulong> Masks => _masks;

    internal SingleWordCharPattern(ReadOnlySpan<char> source, Span<ulong> masks, Span<char> keys, bool reverse = false)
    {
        Length = source.Length;
        _latin = true;
        _ascii = true;
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] > 127) _ascii = false;
            if (source[i] > 255) { _latin = false; break; }
        }
        _masks = masks.Slice(0, _latin && !_ascii ? 256 : 128);
        _keys = keys;
        _masks.Clear();
        for (int i = 0; i < source.Length; i++)
        {
            char key = source[reverse ? source.Length - i - 1 : i];
            int slot = _latin ? key : Hash(key);
            if (!_latin)
            {
                while (_masks[slot] != 0 && _keys[slot] != key)
                    slot = (slot + 1) & 127;
                _keys[slot] = key;
            }
            _masks[slot] |= 1UL << i;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Hash(char key) => (int)(unchecked((uint)key * 0x9E3779B9u) >> 25);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ulong Mask(char key)
    {
        if (_latin) return key < _masks.Length ? _masks[key] : 0;
        int slot = Hash(key);
        while (_masks[slot] != 0)
        {
            if (_keys[slot] == key) return _masks[slot];
            slot = (slot + 1) & 127;
        }
        return 0;
    }

    internal bool ContainsAny(ReadOnlySpan<char> text)
    {
        foreach (char symbol in text)
            if (Mask(symbol) != 0) return true;
        return false;
    }

    internal int Lcs(ReadOnlySpan<char> text)
    {
        ulong state = ulong.MaxValue;
        if (_ascii)
        {
            var masks = _masks.Slice(0, 128);
            foreach (char symbol in text)
                state = Advance(state, symbol < 128 ? masks[symbol] : 0);
        }
        else if (_latin)
        {
            var masks = _masks.Slice(0, 256);
            foreach (char symbol in text)
                state = Advance(state, symbol < 256 ? masks[symbol] : 0);
        }
        else
            foreach (char symbol in text)
                state = Advance(state, Mask(symbol));
        return Count(state);
    }

    internal static int Similarity(ReadOnlySpan<char> source, ReadOnlySpan<char> text)
    {
        for (int i = 0; i < source.Length; i++)
            if (source[i] >= 128) return SimilarityUnicode(source, text);
        return SimilarityAscii(source, text);
    }

    // The table relies on localsinit zeroing the stackalloc (one native memzero);
    // an explicit Clear would zero it again with AVX code. That pair measured
    // 66-74 us per 1,000-candidate extraction, varying with the process, and
    // about 59 us with the single runtime zeroing.
    private static int SimilarityAscii(ReadOnlySpan<char> source, ReadOnlySpan<char> text)
    {
        Span<ulong> masks = stackalloc ulong[128];
        for (int i = 0; i < source.Length; i++) masks[source[i]] |= 1UL << i;
        ulong state = ulong.MaxValue;
        foreach (char symbol in text)
            state = Advance(state, symbol < 128 ? masks[symbol] : 0);
        return Polyfill.PopCount(~state);
    }

    // Masks are cleared before use and keys are read only for non-zero masks,
    // so the stack buffers need no runtime zero-fill. With it, the native
    // memzero followed by the inlined 256-bit key clear measured 129 ns for 16
    // Cyrillic units (39 ns with AVX disabled) against 32 ns here.
    [SkipLocalsInit]
    private static int SimilarityUnicode(ReadOnlySpan<char> source, ReadOnlySpan<char> text)
    {
        Span<ulong> masks = stackalloc ulong[128];
        Span<char> keys = stackalloc char[128];
        masks.Clear();
        for (int i = 0; i < source.Length; i++)
        {
            int slot = Hash(source[i]);
            while (masks[slot] != 0 && keys[slot] != source[i]) slot = (slot + 1) & 127;
            keys[slot] = source[i];
            masks[slot] |= 1UL << i;
        }
        ulong state = ulong.MaxValue;
        foreach (char symbol in text)
        {
            int slot = Hash(symbol);
            while (masks[slot] != 0 && keys[slot] != symbol) slot = (slot + 1) & 127;
            state = Advance(state, masks[slot]);
        }
        return Polyfill.PopCount(~state);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Advance(ulong state, ulong mask)
    {
        ulong u = state & mask;
        return unchecked(state + u) | (state & ~u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    // Unused bits start at one and remain one: their match bits are always zero,
    // so the (state & ~u) term restores them even when addition carries through.
    internal int Count(ulong state) => Polyfill.PopCount(~state);
}

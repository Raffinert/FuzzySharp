using System;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.Utils;

/// <summary>
/// Myers/Hyyrö state for a pattern of 1–64 symbols. The exact score is
/// recovered from the final vertical differences, without a score accumulator.
/// </summary>
internal struct MyersWord
{
    private ulong _vp, _vn;
    private readonly ulong _tailMask;

    public MyersWord(int length)
    {
        _vp = length == 64 ? ulong.MaxValue : (1UL << length) - 1;
        _vn = 0;
        _tailMask = _vp;
    }

    /// <summary>Advances one text symbol with its match mask.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Step(ulong pm)
    {
        ulong vp = _vp, vn = _vn;
        ulong x = pm | vn;
        ulong d0 = (((x & vp) + vp) ^ vp) | x;
        ulong hp = vn | ~(d0 | vp);
        ulong hn = d0 & vp;
        hp = (hp << 1) | 1;
        hn <<= 1;
        _vp = hn | ~(d0 | hp);
        _vn = hp & d0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetDistance(int textLength) => textLength +
        (Polyfill.PopCount(_vp & _tailMask) - Polyfill.PopCount(_vn & _tailMask));
}

/// <summary>Myers/Hyyrö state for a pattern of 65–128 symbols, both words in registers.</summary>
internal struct MyersTwoWords
{
    private ulong _vp0, _vn0, _vp1, _vn1;
    private readonly ulong _tailMask;

    public MyersTwoWords(int length)
    {
        _vp0 = ulong.MaxValue;
        _vn0 = 0;
        _vp1 = length == 128 ? ulong.MaxValue : (1UL << (length - 64)) - 1;
        _vn1 = 0;
        _tailMask = _vp1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Step(ulong pm0, ulong pm1)
    {
        ulong vp0 = _vp0, vn0 = _vn0, vp1 = _vp1, vn1 = _vn1;

        ulong x0 = pm0 | vn0;
        ulong u0 = x0 & vp0;
        ulong sum0 = unchecked(vp0 + u0);
        ulong carry = LongestCommonSubsequence.AddCarry(vp0, u0, sum0);
        ulong d00 = (sum0 ^ vp0) | x0;
        ulong hp0 = vn0 | ~(d00 | vp0);
        ulong hn0 = d00 & vp0;

        ulong x1 = pm1 | vn1;
        ulong u1 = x1 & vp1;
        ulong sum1 = unchecked(vp1 + u1 + carry);
        ulong d01 = (sum1 ^ vp1) | x1;
        ulong hp1 = vn1 | ~(d01 | vp1);
        ulong hn1 = d01 & vp1;

        // Word 0's outgoing bits shift into word 1.
        ulong hp1In = (hp1 << 1) | (hp0 >> 63);
        ulong hn1In = (hn1 << 1) | (hn0 >> 63);
        hp0 = (hp0 << 1) | 1;
        hn0 <<= 1;
        _vp0 = hn0 | ~(d00 | hp0);
        _vn0 = hp0 & d00;
        _vp1 = hn1In | ~(d01 | hp1In);
        _vn1 = hp1In & d01;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetDistance(int textLength) => textLength +
        (Polyfill.PopCount(_vp0) - Polyfill.PopCount(_vn0) +
         Polyfill.PopCount(_vp1 & _tailMask) - Polyfill.PopCount(_vn1 & _tailMask));
}

/// <summary>
/// One-off uniform-cost Levenshtein distance for a char pattern of at most 128
/// units with its masks on the stack, so the static API builds no pattern vector.
/// Elements must be char; see <see cref="PatternMatchVectorChar.At{T}"/>.
/// </summary>
internal static class ShortCharLevenshtein
{
    internal const int MaxLength = 128;

    /// <summary>False for a non-ASCII pattern above 64 units, which keeps the vector path.</summary>
    internal static bool TryDistance<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> text, out int distance)
    {
        if (source.Length == 0)
        {
            distance = text.Length;
            return true;
        }

        bool ascii = true;
        for (int i = 0; i < source.Length; i++)
        {
            if (PatternMatchVectorChar.At(source, i) >= 128)
            {
                ascii = false;
                break;
            }
        }

        if (source.Length <= 64)
        {
            distance = ascii ? OneWordAscii(source, text) : OneWordUnicode(source, text);
            return true;
        }

        if (ascii && source.Length <= MaxLength)
        {
            distance = TwoWordsAscii(source, text);
            return true;
        }

        distance = 0;
        return false;
    }

    // The tables rely on localsinit zeroing the stackalloc (one native memzero),
    // as SingleWordCharPattern.SimilarityAscii does.
    private static int OneWordAscii<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> text)
    {
        Span<ulong> masks = stackalloc ulong[128];
        for (int i = 0; i < source.Length; i++) masks[PatternMatchVectorChar.At(source, i)] |= 1UL << i;

        var state = new MyersWord(source.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char symbol = PatternMatchVectorChar.At(text, i);
            state.Step(symbol < 128 ? masks[symbol] : 0);
        }
        return state.GetDistance(text.Length);
    }

    // Masks are cleared once and keys are read only for non-zero masks, as in
    // SingleWordCharPattern.SimilarityUnicode.
    [SkipLocalsInit]
    private static int OneWordUnicode<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> text)
    {
        Span<ulong> masks = stackalloc ulong[128];
        Span<char> keys = stackalloc char[128];
        masks.Clear();
        for (int i = 0; i < source.Length; i++)
        {
            char key = PatternMatchVectorChar.At(source, i);
            int slot = SingleWordCharPattern.Hash(key);
            while (masks[slot] != 0 && keys[slot] != key) slot = (slot + 1) & 127;
            keys[slot] = key;
            masks[slot] |= 1UL << i;
        }

        var state = new MyersWord(source.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char symbol = PatternMatchVectorChar.At(text, i);
            int slot = SingleWordCharPattern.Hash(symbol);
            while (masks[slot] != 0 && keys[slot] != symbol) slot = (slot + 1) & 127;
            state.Step(masks[slot]);
        }
        return state.GetDistance(text.Length);
    }

    // masks[2 * key + word]
    private static int TwoWordsAscii<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> text)
    {
        Span<ulong> masks = stackalloc ulong[2 * 128];
        for (int i = 0; i < source.Length; i++)
            masks[2 * PatternMatchVectorChar.At(source, i) + (i >> 6)] |= 1UL << (i & 63);

        var state = new MyersTwoWords(source.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char symbol = PatternMatchVectorChar.At(text, i);
            if (symbol < 128)
                state.Step(masks[2 * symbol], masks[2 * symbol + 1]);
            else
                state.Step(0, 0);
        }
        return state.GetDistance(text.Length);
    }
}

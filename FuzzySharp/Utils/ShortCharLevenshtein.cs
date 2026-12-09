using System;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.Utils;

/// <summary>
/// Myers/Hyyrö state for a pattern of 1–64 symbols. The loop keeps no score:
/// the last column gives D[m][n] = n + (sum of VP) - (sum of VN). VP is kept
/// as its two terms, VP = hnS | ~t: the loop is bound by the dependency chain
/// from D0 to the next D0, and splitting PM &amp; VP over the terms and
/// ~(D0 | VP) into ~D0 &amp; ~VP shortens it from eleven operations to nine.
/// </summary>
internal struct MyersWord
{
    // Three fields, so the JIT keeps the state in registers.
    private ulong _hnS, _t, _vn;

    public MyersWord(int length)
    {
        _hnS = Live(length);
        _t = ~_hnS;
        _vn = 0;
    }

    private static ulong Live(int length) => length == 64 ? ulong.MaxValue : (1UL << length) - 1;

    /// <summary>Advances one text symbol with its match mask.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Step(ulong pm)
    {
        ulong hnS = _hnS, t = _t, vn = _vn;
        ulong vp = hnS | ~t;
        ulong u = (pm & hnS) | (pm & ~t);
        ulong d0 = ((u + vp) ^ vp) | pm | vn;
        ulong hp = vn | (t & ~hnS & ~d0);
        _hnS = (d0 & vp) << 1;
        hp = (hp << 1) + 1;
        _t = d0 | hp;
        _vn = hp & d0;
    }

    /// <summary>The distance after <paramref name="textLength"/> steps for a pattern of <paramref name="length"/> symbols.</summary>
    public readonly int Distance(int length, int textLength) =>
        textLength + Polyfill.PopCount((_hnS | ~_t) & Live(length)) - Polyfill.PopCount(_vn & Live(length));
}

/// <summary>
/// Myers' state for a pattern of 65–128 symbols, both words in registers. As
/// in Myers (1999), the horizontal delta leaving word 0 enters word 1: a -1
/// sets the lowest bit of its match mask, so no addition carry crosses. The
/// distance is read from the last column, as in <see cref="MyersWord"/>.
/// </summary>
internal struct MyersTwoWords
{
    private ulong _vp0, _vn0, _vp1, _vn1;
    private readonly ulong _live1;

    public MyersTwoWords(int length)
    {
        _vp0 = ulong.MaxValue;
        _vn0 = 0;
        _live1 = length == 128 ? ulong.MaxValue : (1UL << (length - 64)) - 1;
        _vp1 = ulong.MaxValue;
        _vn1 = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Step(ulong pm0, ulong pm1)
    {
        ulong vp0 = _vp0, vn0 = _vn0, vp1 = _vp1, vn1 = _vn1;

        ulong xv = pm0 | vn0;
        ulong xh = (((pm0 & vp0) + vp0) ^ vp0) | pm0;
        ulong ph = vn0 | ~(xh | vp0);
        ulong mh = vp0 & xh;
        ulong hpMid = ph >> 63, hnMid = mh >> 63;
        ph = (ph << 1) + 1;
        mh <<= 1;
        _vp0 = mh | ~(xv | ph);
        _vn0 = ph & xv;

        xv = pm1 | vn1;
        ulong eq = pm1 | hnMid;
        xh = (((eq & vp1) + vp1) ^ vp1) | eq;
        ph = vn1 | ~(xh | vp1);
        mh = vp1 & xh;
        ph = (ph << 1) | hpMid;
        mh = (mh << 1) | hnMid;
        _vp1 = mh | ~(xv | ph);
        _vn1 = ph & xv;
    }

    public readonly int Distance(int textLength) =>
        textLength + Polyfill.PopCount(_vp0) - Polyfill.PopCount(_vn0)
                   + Polyfill.PopCount(_vp1 & _live1) - Polyfill.PopCount(_vn1 & _live1);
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
    // The ASCII kernels check the pattern while they build its table and give -1 for any other symbol.
    internal static bool TryDistance<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> text, out int distance)
    {
        if (source.Length == 0)
        {
            distance = text.Length;
            return true;
        }

        // A pattern that starts outside ASCII skips the ASCII kernel, whose
        // table is cleared on entry.
        bool maybeAscii = PatternMatchVectorChar.At(source, 0) < 128;
        if (source.Length <= 64)
        {
            distance = maybeAscii ? OneWordAscii(source, text) : -1;
            if (distance < 0) distance = OneWordUnicode(source, text);
            return true;
        }

        if (maybeAscii && source.Length <= MaxLength)
        {
            distance = TwoWordsAscii(source, text);
            if (distance >= 0) return true;
        }

        distance = 0;
        return false;
    }

    // The distance is read from the last column at the end:
    // D[m][n] = n + (sum of VP) - (sum of VN), so the loop keeps no score.
    // The table relies on localsinit zeroing the stackalloc (one inline clear
    // in the prolog), as SingleWordCharPattern.SimilarityAscii does.
    private static int OneWordAscii<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> text)
    {
        Span<ulong> masks = stackalloc ulong[129];
        for (int i = 0; i < source.Length; i++)
        {
            char key = PatternMatchVectorChar.At(source, i);
            if (key >= 128) return -1;
            masks[key] |= 1UL << i;
        }

        var state = new MyersWord(source.Length);
        for (int i = 0; i < text.Length; i++)
            state.Step(masks[Math.Min(PatternMatchVectorChar.At(text, i), (char)128)]);
        return state.Distance(source.Length, text.Length);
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
        return state.Distance(source.Length, text.Length);
    }

    // masks[2 * key + word]
    private static int TwoWordsAscii<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> text)
    {
        Span<ulong> masks = stackalloc ulong[2 * 128];
        for (int i = 0; i < source.Length; i++)
        {
            char key = PatternMatchVectorChar.At(source, i);
            if (key >= 128) return -1;
            masks[2 * key + (i >> 6)] |= 1UL << (i & 63);
        }

        var state = new MyersTwoWords(source.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char symbol = PatternMatchVectorChar.At(text, i);
            if (symbol < 128)
                state.Step(masks[2 * symbol], masks[2 * symbol + 1]);
            else
                state.Step(0, 0);
        }
        return state.Distance(text.Length);
    }
}

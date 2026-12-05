using Raffinert.FuzzySharp.Utils;
using System;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Optimal string alignment distance (as in RapidFuzz): the Levenshtein distance where swapping two adjacent elements also costs 1, and no substring is edited more than once.
/// </summary>
public static class OSA
{
    /// <summary>Minimum number of insertions, deletions, substitutions and adjacent transpositions, with no substring edited twice.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as <c>scoreCutoff + 1</c>.</param>
    public static int Distance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, int? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.Distance(DistanceImpl(s1, s2), scoreCutoff);
    }

    /// <inheritdoc cref="Distance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, int?)"/>
    public static int Distance(string s1, string s2, int? scoreCutoff = null) =>
        Distance(s1.AsSpan(), s2.AsSpan(), null, scoreCutoff);

    /// <summary>max(len1, len2) minus the OSA distance.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional minimum similarity. A similarity below it is returned as 0.</param>
    public static int Similarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, int? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.Similarity(SimilarityImpl(s1, s2), scoreCutoff);
    }

    /// <inheritdoc cref="Similarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, int?)"/>
    public static int Similarity(string s1, string s2, int? scoreCutoff = null) =>
        Similarity(s1.AsSpan(), s2.AsSpan(), null, scoreCutoff);

    /// <summary>Distance divided by its maximum, max(len1, len2), in [0, 1]; 0 for two empty sequences.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional maximum normalized distance. A distance above it is returned as 1.</param>
    public static double NormalizedDistance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.NormalizedDistance(NormalizedDistanceImpl(s1, s2), scoreCutoff);
    }

    /// <inheritdoc cref="NormalizedDistance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double?)"/>
    public static double NormalizedDistance(string s1, string s2, double? scoreCutoff = null) =>
        NormalizedDistance(s1.AsSpan(), s2.AsSpan(), null, scoreCutoff);

    /// <summary>1 - normalized distance, in [0, 1]; 1 for two empty sequences.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional minimum normalized similarity. A similarity below it is returned as 0.</param>
    public static double NormalizedSimilarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.NormalizedSimilarity(1 - NormalizedDistanceImpl(s1, s2), scoreCutoff);
    }

    /// <inheritdoc cref="NormalizedSimilarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double?)"/>
    public static double NormalizedSimilarity(string s1, string s2, double? scoreCutoff = null) =>
        NormalizedSimilarity(s1.AsSpan(), s2.AsSpan(), null, scoreCutoff);

    private static void ApplyProcessor<T>(ref ReadOnlySpan<T> s1, ref ReadOnlySpan<T> s2, Processor<T> processor)
        where T : IEquatable<T>
    {
        if (processor == null) return;
        processor(ref s1);
        processor(ref s2);
    }

    private static int DistanceImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T> =>
        Math.Max(s1.Length, s2.Length) - SimilarityImpl(s1, s2);

    private static double NormalizedDistanceImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        int maximum = Math.Max(s1.Length, s2.Length);
        return maximum == 0 ? 0 : DistanceImpl(s1, s2) / (double)maximum;
    }

    private static int SimilarityImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T> =>
        Math.Max(s1.Length, s2.Length) - DistanceCore(s1, s2);

    // Hyyrö's bit-parallel OSA: the Myers/Hyyrö Levenshtein step plus a
    // transposition vector TR built from the previous text element's masks.
    internal static int DistanceCore<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        if (s2.Length < s1.Length)
        {
            var swap = s1;
            s1 = s2;
            s2 = swap;
        }

        TrimCommonAffix(ref s1, ref s2);
        if (s1.IsEmpty)
            return s2.Length;

        using var oneOff = PatternMatchVector.CreateOneOff(s1);
        return s1.Length <= 64 ? Word(oneOff.Vector, s1.Length, s2) : Blocks(oneOff.Vector, s1.Length, s2);
    }

    private static void TrimCommonAffix<T>(ref ReadOnlySpan<T> s1, ref ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        int prefix = SequenceUtils.CommonPrefix(s1, s2);
        s1 = s1.Slice(prefix);
        s2 = s2.Slice(prefix);
        int suffix = SequenceUtils.CommonSuffix(s1, s2);
        s1 = s1.Slice(0, s1.Length - suffix);
        s2 = s2.Slice(0, s2.Length - suffix);
    }

    private static int Word<T>(IPatternMatchVector<T> pm, int m, ReadOnlySpan<T> text) where T : IEquatable<T>
    {
        ulong vp = ulong.MaxValue, vn = 0, d0 = 0, pmOld = 0;
        ulong last = 1UL << (m - 1);
        int dist = m;
        for (int i = 0; i < text.Length; i++)
        {
            ulong pmj = pm.GetOrZero(text[i])[0];
            ulong tr = ((~d0 & pmj) << 1) & pmOld;
            d0 = unchecked(((pmj & vp) + vp) ^ vp) | pmj | vn | tr;
            ulong hp = vn | ~(d0 | vp);
            ulong hn = d0 & vp;
            dist += (int)((hp & last) != 0 ? 1 : 0) - (int)((hn & last) != 0 ? 1 : 0);
            hp = (hp << 1) | 1;
            hn <<= 1;
            vp = hn | ~(d0 | hp);
            vn = hp & d0;
            pmOld = pmj;
        }
        return dist;
    }

    // Words are linked by the horizontal carries and by the top bit of the
    // previous word's transposition term.
    private static int Blocks<T>(IPatternMatchVector<T> pm, int m, ReadOnlySpan<T> text) where T : IEquatable<T>
    {
        int words = (m + 63) >> 6;
        ulong last = 1UL << ((m - 1) & 63);
        int dist = m;
        // Rows: [VP, VN, D0, PM] for words + 1 entries (entry 0 is a zero sentinel), old and new.
        int stride = 4 * (words + 1);
        ulong[] rented = System.Buffers.ArrayPool<ulong>.Shared.Rent(2 * stride);
        try
        {
            Span<ulong> oldRow = rented.AsSpan(0, stride);
            Span<ulong> newRow = rented.AsSpan(stride, stride);
            for (int w = 0; w <= words; w++)
            {
                oldRow[4 * w] = newRow[4 * w] = ulong.MaxValue;
                oldRow[4 * w + 1] = newRow[4 * w + 1] = 0;
                oldRow[4 * w + 2] = newRow[4 * w + 2] = 0;
                oldRow[4 * w + 3] = newRow[4 * w + 3] = 0;
            }

            for (int i = 0; i < text.Length; i++)
            {
                var masks = pm.GetOrZero(text[i]);
                ulong hpCarry = 1, hnCarry = 0;
                for (int w = 0; w < words; w++)
                {
                    int o = 4 * (w + 1);
                    ulong vp = oldRow[o], vn = oldRow[o + 1], d0 = oldRow[o + 2], pmOld = oldRow[o + 3];
                    ulong d0Last = oldRow[o - 4 + 2];
                    ulong pmLast = newRow[o - 4 + 3];
                    ulong x = masks[w];
                    ulong tr = (((~d0 & x) << 1) | ((~d0Last & pmLast) >> 63)) & pmOld;
                    newRow[o + 3] = x;
                    x |= hnCarry;
                    d0 = unchecked(((x & vp) + vp) ^ vp) | x | vn | tr;
                    ulong hp = vn | ~(d0 | vp);
                    ulong hn = d0 & vp;
                    if (w == words - 1)
                        dist += ((hp & last) != 0 ? 1 : 0) - ((hn & last) != 0 ? 1 : 0);
                    ulong hpOut = hp >> 63, hnOut = hn >> 63;
                    hp = (hp << 1) | hpCarry;
                    hn = (hn << 1) | hnCarry;
                    hpCarry = hpOut;
                    hnCarry = hnOut;
                    newRow[o] = hn | ~(d0 | hp);
                    newRow[o + 1] = hp & d0;
                    newRow[o + 2] = d0;
                }
                var swap = oldRow;
                oldRow = newRow;
                newRow = swap;
            }
            return dist;
        }
        finally
        {
            System.Buffers.ArrayPool<ulong>.Shared.Return(rented);
        }
    }
}

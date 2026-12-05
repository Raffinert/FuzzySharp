using Raffinert.FuzzySharp.Utils;
using System;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Damerau-Levenshtein distance (as in RapidFuzz): the Levenshtein distance where swapping two adjacent elements also costs 1, with no restriction on editing a substring more than once (unlike <see cref="OSA"/>). It takes O(len1 * len2) time.
/// </summary>
public static class DamerauLevenshtein
{
    /// <summary>Minimum number of insertions, deletions, substitutions and transpositions of adjacent elements.</summary>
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

    /// <summary>max(len1, len2) minus the Damerau-Levenshtein distance.</summary>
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

    // Zhao and Sahni, "Linear space string correction algorithm using the
    // Damerau-Levenshtein distance", as in RapidFuzz. Symbols are first mapped
    // to dense ids so the last-row table is an array.
    internal static int DistanceCore<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        int prefix = SequenceUtils.CommonPrefix(s1, s2);
        s1 = s1.Slice(prefix);
        s2 = s2.Slice(prefix);
        int suffix = SequenceUtils.CommonSuffix(s1, s2);
        s1 = s1.Slice(0, s1.Length - suffix);
        s2 = s2.Slice(0, s2.Length - suffix);
        if (s1.IsEmpty || s2.IsEmpty)
            return s1.Length + s2.Length;

        int len1 = s1.Length, len2 = s2.Length;
        var ids = new System.Collections.Generic.Dictionary<T, int>();
        int[] a = new int[len1], b = new int[len2];
        for (int i = 0; i < len1; i++) a[i] = Id(ids, s1[i]);
        for (int j = 0; j < len2; j++) b[j] = Id(ids, s2[j]);

        int maxVal = Math.Max(len1, len2) + 1;
        int[] lastRowId = new int[ids.Count];
        lastRowId.AsSpan().Fill(-1);
        // Index 0 of each row is column -1, so column j lives at j + 1.
        int[] frArr = new int[len2 + 2], r1Arr = new int[len2 + 2], rArr = new int[len2 + 2];
        frArr.AsSpan().Fill(maxVal);
        r1Arr.AsSpan().Fill(maxVal);
        rArr[0] = maxVal;
        for (int j = 1; j < rArr.Length; j++) rArr[j] = j - 1;
        int[] r = rArr, r1 = r1Arr, fr = frArr;

        for (int i = 1; i <= len1; i++)
        {
            var swap = r;
            r = r1;
            r1 = swap;
            int lastColId = -1;
            int lastI2L1 = r[1];
            r[1] = i;
            int t = maxVal;
            int ai = a[i - 1];
            for (int j = 1; j <= len2; j++)
            {
                int bj = b[j - 1];
                int diag = r1[j] + (ai != bj ? 1 : 0);
                int left = r[j] + 1;
                int up = r1[j + 1] + 1;
                int temp = Math.Min(diag, Math.Min(left, up));
                if (ai == bj)
                {
                    lastColId = j;
                    fr[j + 1] = r1[j - 1];
                    t = lastI2L1;
                }
                else
                {
                    int k = lastRowId[bj];
                    int l = lastColId;
                    if (j - l == 1)
                        temp = Math.Min(temp, fr[j + 1] + (i - k));
                    else if (i - k == 1)
                        temp = Math.Min(temp, t + (j - l));
                }
                lastI2L1 = r[j + 1];
                r[j + 1] = temp;
            }
            lastRowId[ai] = i;
        }
        return r[len2 + 1];
    }

    private static int Id<T>(System.Collections.Generic.Dictionary<T, int> ids, T value) where T : IEquatable<T>
    {
        if (!ids.TryGetValue(value, out int id))
        {
            id = ids.Count;
            ids.Add(value, id);
        }
        return id;
    }
}

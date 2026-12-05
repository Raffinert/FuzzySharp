using Raffinert.FuzzySharp.Utils;
using System;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Hamming distance: the number of positions at which two sequences differ (as in RapidFuzz). With padding, sequences of different lengths are compared over the shorter length and the rest counts as mismatches.
/// </summary>
public static class Hamming
{
    /// <summary>Number of differing positions, plus the length difference when padding.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="pad">When false, sequences of different lengths throw <see cref="ArgumentException"/>; when true (default), the extra elements of the longer one count as mismatches.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as <c>scoreCutoff + 1</c>.</param>
    public static int Distance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, bool pad = true, int? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.Distance(DistanceImpl(s1, s2, pad), scoreCutoff);
    }

    /// <inheritdoc cref="Distance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, bool, int?)"/>
    public static int Distance(string s1, string s2, bool pad = true, int? scoreCutoff = null) =>
        Distance(s1.AsSpan(), s2.AsSpan(), null, pad, scoreCutoff);

    /// <summary>max(len1, len2) minus the Hamming distance: the number of equal positions.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="pad">When false, sequences of different lengths throw <see cref="ArgumentException"/>; when true (default), the extra elements of the longer one count as mismatches.</param>
    /// <param name="scoreCutoff">Optional minimum similarity. A similarity below it is returned as 0.</param>
    public static int Similarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, bool pad = true, int? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.Similarity(SimilarityImpl(s1, s2, pad), scoreCutoff);
    }

    /// <inheritdoc cref="Similarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, bool, int?)"/>
    public static int Similarity(string s1, string s2, bool pad = true, int? scoreCutoff = null) =>
        Similarity(s1.AsSpan(), s2.AsSpan(), null, pad, scoreCutoff);

    /// <summary>Distance divided by its maximum, max(len1, len2), in [0, 1]; 0 for two empty sequences.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="pad">When false, sequences of different lengths throw <see cref="ArgumentException"/>; when true (default), the extra elements of the longer one count as mismatches.</param>
    /// <param name="scoreCutoff">Optional maximum normalized distance. A distance above it is returned as 1.</param>
    public static double NormalizedDistance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, bool pad = true, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.NormalizedDistance(NormalizedDistanceImpl(s1, s2, pad), scoreCutoff);
    }

    /// <inheritdoc cref="NormalizedDistance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, bool, double?)"/>
    public static double NormalizedDistance(string s1, string s2, bool pad = true, double? scoreCutoff = null) =>
        NormalizedDistance(s1.AsSpan(), s2.AsSpan(), null, pad, scoreCutoff);

    /// <summary>1 - normalized distance, in [0, 1]; 1 for two empty sequences.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="pad">When false, sequences of different lengths throw <see cref="ArgumentException"/>; when true (default), the extra elements of the longer one count as mismatches.</param>
    /// <param name="scoreCutoff">Optional minimum normalized similarity. A similarity below it is returned as 0.</param>
    public static double NormalizedSimilarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, bool pad = true, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.NormalizedSimilarity(1 - NormalizedDistanceImpl(s1, s2, pad), scoreCutoff);
    }

    /// <inheritdoc cref="NormalizedSimilarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, bool, double?)"/>
    public static double NormalizedSimilarity(string s1, string s2, bool pad = true, double? scoreCutoff = null) =>
        NormalizedSimilarity(s1.AsSpan(), s2.AsSpan(), null, pad, scoreCutoff);

    private static void ApplyProcessor<T>(ref ReadOnlySpan<T> s1, ref ReadOnlySpan<T> s2, Processor<T> processor)
        where T : IEquatable<T>
    {
        if (processor == null) return;
        processor(ref s1);
        processor(ref s2);
    }

    private static int DistanceImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, bool pad) where T : IEquatable<T> =>
        Math.Max(s1.Length, s2.Length) - SimilarityImpl(s1, s2, pad);

    private static double NormalizedDistanceImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, bool pad) where T : IEquatable<T>
    {
        int maximum = Math.Max(s1.Length, s2.Length);
        return maximum == 0 ? 0 : DistanceImpl(s1, s2, pad) / (double)maximum;
    }

    private static int SimilarityImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, bool pad) where T : IEquatable<T>
    {
        if (!pad && s1.Length != s2.Length)
            throw new ArgumentException("Sequences must have the same length when pad is false.");

        int length = Math.Min(s1.Length, s2.Length);
        int equal = 0;
        for (int i = 0; i < length; i++)
            if (s1[i].Equals(s2[i]))
                equal++;
        return equal;
    }
}

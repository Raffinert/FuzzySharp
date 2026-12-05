using Raffinert.FuzzySharp.Utils;
using System;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Postfix similarity: the length of the common suffix of two sequences (as in RapidFuzz). The distance is max(len1, len2) minus it.
/// </summary>
public static class Postfix
{
    /// <summary>max(len1, len2) minus the length of the common suffix.</summary>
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

    /// <summary>Length of the common suffix.</summary>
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
        SequenceUtils.CommonSuffix(s1, s2);
}

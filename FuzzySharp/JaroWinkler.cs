using Raffinert.FuzzySharp.Utils;
using System;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Jaro-Winkler similarity (as in RapidFuzz): a Jaro similarity above 0.7 is
/// raised by <c>prefix * prefixWeight * (1 - jaro)</c>, where prefix is the
/// common prefix length up to 4. The distance is 1 - similarity.
/// </summary>
public static class JaroWinkler
{
    /// <summary>Jaro-Winkler similarity in [0, 1]; 1 for two empty sequences.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="prefixWeight">Weight of the common prefix, between 0 and 0.25. Default 0.1.</param>
    /// <param name="scoreCutoff">Optional minimum similarity. A similarity below it is returned as 0.</param>
    public static double Similarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double prefixWeight = 0.1, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ValidatePrefixWeight(prefixWeight);
        Jaro.ApplyProcessor(ref s1, ref s2, processor);
        return SimilarityCore(s1, s2, prefixWeight, scoreCutoff ?? 0);
    }

    /// <inheritdoc cref="Similarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double, double?)"/>
    public static double Similarity(string s1, string s2, double prefixWeight = 0.1, double? scoreCutoff = null) =>
        Similarity(s1.AsSpan(), s2.AsSpan(), null, prefixWeight, scoreCutoff);

    /// <summary>1 - Jaro-Winkler similarity.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="prefixWeight">Weight of the common prefix, between 0 and 0.25. Default 0.1.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as 1.</param>
    public static double Distance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double prefixWeight = 0.1, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ValidatePrefixWeight(prefixWeight);
        Jaro.ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.NormalizedDistance(1 - SimilarityCore(s1, s2, prefixWeight, 0), scoreCutoff);
    }

    /// <inheritdoc cref="Distance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double, double?)"/>
    public static double Distance(string s1, string s2, double prefixWeight = 0.1, double? scoreCutoff = null) =>
        Distance(s1.AsSpan(), s2.AsSpan(), null, prefixWeight, scoreCutoff);

    /// <summary>Same as <see cref="Similarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double, double?)"/>; the score is already normalized.</summary>
    public static double NormalizedSimilarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double prefixWeight = 0.1, double? scoreCutoff = null) where T : IEquatable<T> =>
        Similarity(s1, s2, processor, prefixWeight, scoreCutoff);

    /// <inheritdoc cref="NormalizedSimilarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double, double?)"/>
    public static double NormalizedSimilarity(string s1, string s2, double prefixWeight = 0.1, double? scoreCutoff = null) =>
        Similarity(s1.AsSpan(), s2.AsSpan(), null, prefixWeight, scoreCutoff);

    /// <summary>Same as <see cref="Distance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double, double?)"/>; the score is already normalized.</summary>
    public static double NormalizedDistance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double prefixWeight = 0.1, double? scoreCutoff = null) where T : IEquatable<T> =>
        Distance(s1, s2, processor, prefixWeight, scoreCutoff);

    /// <inheritdoc cref="NormalizedDistance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double, double?)"/>
    public static double NormalizedDistance(string s1, string s2, double prefixWeight = 0.1, double? scoreCutoff = null) =>
        Distance(s1.AsSpan(), s2.AsSpan(), null, prefixWeight, scoreCutoff);

    private static void ValidatePrefixWeight(double prefixWeight)
    {
        if (!(prefixWeight >= 0 && prefixWeight <= 0.25))
            throw new ArgumentOutOfRangeException(nameof(prefixWeight), prefixWeight, "Must be between 0 and 0.25.");
    }

    internal static double SimilarityCore<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, double prefixWeight,
        double scoreCutoff) where T : IEquatable<T>
    {
        int maxPrefix = Math.Min(Math.Min(s1.Length, s2.Length), 4);
        int prefix = 0;
        while (prefix < maxPrefix && s1[prefix].Equals(s2[prefix])) prefix++;

        // The boost is increasing in the Jaro score, so a Jaro cutoff can be
        // derived; it is only a filter, and the final check below is exact.
        double jaroCutoff = scoreCutoff;
        if (jaroCutoff > 0.7)
        {
            double prefixSim = prefix * prefixWeight;
            jaroCutoff = prefixSim >= 1.0 ? 0.7 : Math.Max(0.7, (prefixSim - jaroCutoff) / (prefixSim - 1.0));
            // Rounding in the inversion must not filter a pair that reaches the cutoff.
            jaroCutoff = Math.Max(0.7, jaroCutoff - 1e-12);
        }

        double sim = Jaro.SimilarityCore(s1, s2, jaroCutoff);
        if (sim > 0.7)
        {
            sim += prefix * prefixWeight * (1.0 - sim);
            sim = Math.Min(sim, 1.0);
        }
        return sim >= scoreCutoff ? sim : 0;
    }
}

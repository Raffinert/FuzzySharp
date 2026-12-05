using Raffinert.FuzzySharp.Utils;
using System;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Provides static methods for calculating the Indel (insertion-deletion) distance and similarity between sequences.
/// Implements algorithms inspired by RapidFuzz's Indel distance implementation.
/// </summary>
public sealed partial class Indel
{
    /// <summary>
    /// Computes normalized Indel similarity for character spans using the
    /// character-specialized common-affix trimming path.
    /// </summary>
    internal static double NormalizedSimilarityChar(
        ReadOnlySpan<char> s1,
        ReadOnlySpan<char> s2)
    {
        var maximum = s1.Length + s2.Length;
        SequenceUtils.TrimCommonAffix(ref s1, ref s2);
        SequenceUtils.SwapIfSourceIsLonger(ref s1, ref s2);

        int distance;
        if (s1.Length == 0)
            distance = s2.Length;
        else if (s1.Length <= 64)
            distance = s1.Length + s2.Length - 2 * SingleWordCharPattern.Similarity(s1, s2);
        else
            distance = DistanceImpl(s1, s2);
        var normalizedDistance = maximum == 0 ? 0 : distance / (double)maximum;
        var normalizedSimilarity = 1 - normalizedDistance;

        return normalizedSimilarity;
    }

    /// <summary>
    /// Computes the Indel distance using precomputed block data for the first sequence.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1Vector">Precomputed per-symbol bitmasks for s1.</param>
    /// <param name="s2">Second sequence.</param>
    /// <returns>The Indel distance between the two sequences.</returns>
    public static int BlockDistance<T>(IPatternMatchVector<T> s1Vector,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var maximum = s1Vector.Length + s2.Length;
        var lcsSim = LongestCommonSubsequence.BlockSimilarity(s1Vector, s2);
        var dist = maximum - 2 * lcsSim;
        return dist;
    }

    /// <summary>
    /// Computes the normalized Indel distance using precomputed block data for the first sequence.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1Vector"></param>
    /// <param name="s2">Second sequence.</param>
    /// <returns>The normalized Indel distance between the two sequences.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double BlockNormalizedDistance<T>(IPatternMatchVector<T> s1Vector,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var maximum = s1Vector.Length + s2.Length;
        var dist = BlockDistance(s1Vector, s2);
        var normDist = maximum == 0 ? 0 : dist / (double)maximum;
        return normDist;
    }

    /// <summary>
    /// Computes the normalized Indel similarity using precomputed block data for the first sequence.
    /// This is defined as 1 - BlockNormalizedDistance(block, s1, s2).
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1Vector"></param>
    /// <param name="s2">Second sequence.</param>
    /// <returns>The normalized Indel similarity between the two sequences.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double BlockNormalizedSimilarity<T>(IPatternMatchVector<T> s1Vector,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var normDist = BlockNormalizedDistance(s1Vector, s2);
        var normSim = 1.0 - normDist;
        return normSim;
    }

    /// <summary>
    /// Computes the Indel distance (minimum number of insertions and deletions) between two sequences.
    /// This is defined as len(s1) + len(s2) - 2 * LCS(s1, s2).
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as <c>scoreCutoff + 1</c>.</param>
    /// <returns>The Indel distance between the two sequences.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Distance<T>(ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2,
        Processor<T> processor = null,
        int? scoreCutoff = null) where T : IEquatable<T>
    {
        if (processor != null)
        {
            processor(ref s1);
            processor(ref s2);
        }

        // Unmatched elements of the longer sequence are deleted or inserted.
        if (DistanceCutoff.Exceeds(Math.Abs(s1.Length - s2.Length), scoreCutoff))
            return scoreCutoff.Value + 1;

        SequenceUtils.TrimCommonAffixAndSwapIfNeeded(ref s1, ref s2);

        return DistanceCutoff.Distance(DistanceImpl(s1, s2), scoreCutoff);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DistanceImpl<T>(ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        using var oneOff = PatternMatchVector.CreateOneOff(s1);
        return DistanceImpl(oneOff.Vector, s2);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int DistanceImpl<T>(IPatternMatchVector<T> s1Vector,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var maximum = s1Vector.Length + s2.Length;
        var lcsSim = LongestCommonSubsequence.SimilarityImpl(s1Vector, s2);
        var dist = maximum - 2 * lcsSim;
        return dist;
    }

    /// <summary>
    /// Computes the normalized Indel distance between two sequences, in the range [0, 1].
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional maximum normalized distance. A distance above it is returned as 1.</param>
    /// <returns>The normalized Indel distance between the two sequences.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double NormalizedDistance<T>(ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2,
        Processor<T> processor = null,
        double? scoreCutoff = null) where T : IEquatable<T>
    {
        if (processor != null)
        {
            processor(ref s1);
            processor(ref s2);
        }

        SequenceUtils.TrimCommonAffixAndSwapIfNeeded(ref s1, ref s2);

        return DistanceCutoff.NormalizedDistance(NormalizedDistanceImpl(s1, s2), scoreCutoff);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double NormalizedDistanceImpl<T>(IPatternMatchVector<T> s1Vector,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var dist = DistanceImpl(s1Vector, s2);
        return NormalizedDistanceImpl(s1Vector.Length, s2.Length, dist);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double NormalizedDistanceImpl<T>(ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var dist = Distance(s1, s2);
        return NormalizedDistanceImpl(s1.Length, s2.Length, dist);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double NormalizedDistanceImpl(int s1Length, int s2Length, int distance)
    {
        var maximum = s1Length + s2Length;
        var normDist = maximum == 0 ? 0 : distance / (double)maximum;
        return normDist;
    }
    /// <summary>
    /// Computes the normalized Indel similarity between two sequences, in the range [0, 1].
    /// This is defined as 1 - NormalizedDistance(s1, s2).
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional minimum normalized similarity. A similarity below it is returned as 0.</param>
    /// <returns>The normalized Indel similarity between the two sequences.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double NormalizedSimilarity<T>(ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2,
        Processor<T> processor = null,
        double? scoreCutoff = null) where T : IEquatable<T>
    {
        if (processor != null)
        {
            processor(ref s1);
            processor(ref s2);
        }

        return DistanceCutoff.NormalizedSimilarity(NormalizedSimilarityImpl(s1, s2), scoreCutoff);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double NormalizedSimilarityImpl<T>(IPatternMatchVector<T> s1Vector,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var normDist = NormalizedDistanceImpl(s1Vector, s2);
        var normSim = 1 - normDist;
        return normSim;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double NormalizedSimilarityImpl<T>(ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var normDist = NormalizedDistanceImpl(s1, s2);
        var normSim = 1 - normDist;
        return normSim;
    }
}

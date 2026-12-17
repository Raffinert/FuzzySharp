using System;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer;

/// <summary>
/// Helpers for score cutoffs. Public scorers take an inclusive cutoff (scores
/// below it become 0). Extraction thinks in exclusive bounds (a candidate must
/// beat a score), and <c>exact &gt; bound</c> holds exactly when
/// <c>exact &gt;= NextUp(bound)</c>.
/// </summary>
internal static class ScoreCutoff
{
    /// <summary>Returns <paramref name="score"/>, or 0 when it is below <paramref name="scoreCutoff"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Filter(double score, double scoreCutoff) => score >= scoreCutoff ? score : 0;

    /// <summary>
    /// Bound for an inclusive cutoff: exact >= cutoff exactly when exact > NextDown(cutoff).
    /// </summary>
    internal static double InclusiveBound(double cutoff) => NextDown(cutoff);

    internal static double NextDown(double value)
    {
#if NETCOREAPP3_0_OR_GREATER
        return Math.BitDecrement(value);
#else
        if (double.IsNaN(value) || double.IsNegativeInfinity(value))
            return value;
        if (value == 0)
            return -double.Epsilon;
        long bits = BitConverter.DoubleToInt64Bits(value);
        return BitConverter.Int64BitsToDouble(value > 0 ? bits - 1 : bits + 1);
#endif
    }

    internal static double NextUp(double value)
    {
#if NETCOREAPP3_0_OR_GREATER
        return Math.BitIncrement(value);
#else
        if (double.IsNaN(value) || double.IsPositiveInfinity(value))
            return value;
        if (value == 0)
            return double.Epsilon;
        long bits = BitConverter.DoubleToInt64Bits(value);
        return BitConverter.Int64BitsToDouble(value > 0 ? bits + 1 : bits - 1);
#endif
    }

    /// <summary>
    /// Scores so that any score above <paramref name="scoreBound"/> is exact;
    /// other pairs may return any value not above the bound.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Score(IRatioScorer scorer, string input1, string input2, double scoreBound) =>
        scorer.Score(input1, input2, NextUp(scoreBound));

    /// <inheritdoc cref="Score(IRatioScorer, string, string, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Score(ICachedRatioScorer scorer, string input2, double scoreBound) =>
        scorer.Score(input2, NextUp(scoreBound));

    /// <summary>
    /// Upper bound of the Indel ratio for the given lengths, computed with the
    /// same floating-point steps as the exact ratio so rounding cannot exceed it.
    /// </summary>
    internal static double IndelRatioUpperBound(int len1, int len2)
    {
        int maximum = len1 + len2;
        int minimumDistance = Math.Abs(len1 - len2);
        return 100 * (1 - minimumDistance / (double)maximum);
    }

    /// <summary>
    /// Whether a minimum LCS can narrow the banded LCS of a pattern of
    /// <paramref name="patternLength"/> units: only patterns of three or more
    /// words are banded (see <c>LongestCommonSubsequence.IsBandNarrower</c>).
    /// </summary>
    internal static bool MinLcsCanNarrowBand(int patternLength) => patternLength > 128;
    /// <summary>
    /// Smallest LCS length whose Indel ratio for strings of total length
    /// <paramref name="maximum"/> reaches <paramref name="scoreCutoff"/>,
    /// or <c>maximum / 2 + 1</c> when none does. The estimate is corrected with
    /// the exact floating-point steps of the ratio, so rounding cannot move a
    /// pair across the cutoff.
    /// </summary>
    internal static int MinIndelRatioLcs(int maximum, double scoreCutoff)
    {
        if (!(scoreCutoff > 0) || maximum <= 0)
            return 0;
        int limit = maximum / 2 + 1;
        if (scoreCutoff > 100)
            return limit;

        double maxDistance = (1 - scoreCutoff / 100) * maximum;
        long lcs = (long)Math.Ceiling((maximum - maxDistance) / 2);
        if (lcs < 0) lcs = 0;
        if (lcs > limit) lcs = limit;
        while (lcs > 0 && IndelRatioFromLcs(maximum, lcs - 1) >= scoreCutoff)
            lcs--;
        while (lcs < limit && IndelRatioFromLcs(maximum, lcs) < scoreCutoff)
            lcs++;
        return (int)lcs;
    }

    // Same steps as DefaultRatioStrategy and Indel.NormalizedSimilarity.
    private static double IndelRatioFromLcs(int maximum, long lcs) =>
        100 * (1 - (int)(maximum - 2 * lcs) / (double)maximum);
}

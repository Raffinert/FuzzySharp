using System;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer;

/// <summary>
/// A scorer that may skip work for a pair whose score cannot exceed a bound.
/// If the exact score is greater than <c>scoreBound</c>, the exact score is
/// returned. Otherwise any value not greater than <c>scoreBound</c> may be
/// returned. Extraction passes the score a candidate must beat.
/// </summary>
internal interface IScoreCutoffScorer
{
    double Score(string input1, string input2, double scoreBound);
}

/// <inheritdoc cref="IScoreCutoffScorer"/>
internal interface ICachedScoreCutoffScorer
{
    double Score(string input2, double scoreBound);
}

internal static class ScoreCutoff
{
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Score(IRatioScorer scorer, string input1, string input2, double scoreBound) =>
        scorer is IScoreCutoffScorer cutoffScorer
            ? cutoffScorer.Score(input1, input2, scoreBound)
            : scorer.Score(input1, input2);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Score(ICachedRatioScorer scorer, string input2, double scoreBound) =>
        scorer is ICachedScoreCutoffScorer cutoffScorer
            ? cutoffScorer.Score(input2, scoreBound)
            : scorer.Score(input2);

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
}

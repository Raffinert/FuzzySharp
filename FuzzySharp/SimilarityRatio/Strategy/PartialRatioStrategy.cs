using System;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Strategy.Generic;

namespace Raffinert.FuzzySharp.SimilarityRatio.Strategy;

internal static class PartialRatioStrategy
{
    /// <summary>
    /// Searches for the optimal alignment of the shorter span in the longer span
    /// and returns the partial fuzz.ratio for that alignment, as a value in [0…100].
    /// </summary>
    public static double Calculate(string input1, string input2)
    {
        var first = input1.AsSpan();
        var second = input2.AsSpan();
        // A score of 100 means some window equals the shorter input exactly, so
        // an ordinal substring match settles it before masks or rentals. A miss
        // costs a vectorized scan: ~2% of the search on 8-128 unit patterns.
        var shorter = first.Length <= second.Length ? first : second;
        if (!shorter.IsEmpty && (first.Length <= second.Length ? second : first).IndexOf(shorter) >= 0)
            return 100;
        int length = Math.Min(first.Length, second.Length);
        // Tiny unequal inputs keep their lower-overhead direct edge scan.
        if (length <= 64 && (length > 8 || first.Length == second.Length))
            return SingleWordCharPartialRatio.Calculate(first, second);
        return PartialRatioStrategy<char>.Calculate(first, second);
    }

    /// <summary>
    /// As <see cref="Calculate(string, string)"/>, returning 0 below <paramref name="scoreCutoff"/>.
    /// On short inputs the window search starts from the cutoff, so windows that
    /// cannot reach it are skipped.
    /// </summary>
    public static double Calculate(string input1, string input2, double scoreCutoff)
    {
        if (scoreCutoff <= 0)
            return Calculate(input1, input2);
        if (scoreCutoff > 100)
            return 0;
        var first = input1.AsSpan();
        var second = input2.AsSpan();
        var shorter = first.Length <= second.Length ? first : second;
        if (!shorter.IsEmpty && (first.Length <= second.Length ? second : first).IndexOf(shorter) >= 0)
            return 100;
        int length = Math.Min(first.Length, second.Length);
        if (length <= 64 && (length > 8 || first.Length == second.Length))
        {
            // Start just below the cutoff: the margin absorbs the rounding of
            // the 0-100 scaling and only lets more windows through. Scores of
            // patterns up to 64 units differ by far more than the margin.
            double initialBest = Math.Max(0, scoreCutoff / 100 - 1e-9);
            return ScoreCutoff.Filter(SingleWordCharPartialRatio.Calculate(first, second, initialBest), scoreCutoff);
        }
        return ScoreCutoff.Filter(PartialRatioStrategy<char>.Calculate(first, second), scoreCutoff);
    }
}

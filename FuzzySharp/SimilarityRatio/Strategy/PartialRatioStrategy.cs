using System;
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
}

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
        int length = Math.Min(first.Length, second.Length);
        // Tiny unequal inputs keep their lower-overhead direct edge scan.
        if (length <= 64 && (length > 8 || first.Length == second.Length))
            return SingleWordCharPartialRatio.Calculate(first, second);
        return PartialRatioStrategy<char>.Calculate(first, second);
    }
}

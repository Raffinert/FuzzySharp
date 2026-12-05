using System;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;

namespace Raffinert.FuzzySharp.SimilarityRatio.Strategy;

internal static class DefaultRatioStrategy
{
    public static double Calculate(string input1, string input2)
    {
        if (input1.Length == 0 || input2.Length == 0)
        {
            return 0;
        }

        var input1Span = input1.AsSpan();
        var input2Span = input2.AsSpan();

        return 100 * Indel.NormalizedSimilarityChar(input1Span, input2Span);
    }

    /// <summary>
    /// Ratio that may return any value below <paramref name="scoreCutoff"/>
    /// (0 here) for pairs that cannot reach it, and the exact ratio otherwise.
    /// </summary>
    public static double Calculate(string input1, string input2, double scoreCutoff)
    {
        if (input1.Length == 0 || input2.Length == 0)
        {
            return 0;
        }

        int minLcs = ScoreCutoff.MinIndelRatioLcs(input1.Length + input2.Length, scoreCutoff);
        if (minLcs > Math.Min(input1.Length, input2.Length))
        {
            return 0;
        }

        return 100 * Indel.NormalizedSimilarityChar(input1.AsSpan(), input2.AsSpan(), minLcs);
    }
}

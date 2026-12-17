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

        // The ratio with LCS = the shorter length is the most the pair can
        // score: the same test as minLcs > min(lengths), with one division.
        if (ScoreCutoff.IndelRatioUpperBound(input1.Length, input2.Length) < scoreCutoff)
        {
            return 0;
        }

        // The exact minimum LCS takes several divisions; it only pays where it
        // narrows the band, for patterns of three or more words.
        if (!ScoreCutoff.MinLcsCanNarrowBand(Math.Min(input1.Length, input2.Length)))
        {
            return Calculate(input1, input2);
        }

        int minLcs = ScoreCutoff.MinIndelRatioLcs(input1.Length + input2.Length, scoreCutoff);
        return 100 * Indel.NormalizedSimilarityChar(input1.AsSpan(), input2.AsSpan(), minLcs);
    }
}

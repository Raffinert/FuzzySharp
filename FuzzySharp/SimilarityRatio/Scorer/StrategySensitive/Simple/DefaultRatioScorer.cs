using Raffinert.FuzzySharp.SimilarityRatio.Strategy;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

public sealed class DefaultRatioScorer : SimpleRatioScorerBase, IScoreCutoffScorer
{
    protected override FuzzySharp.Scorer Scorer => DefaultRatioStrategy.Calculate;

    // The length difference bounds the Indel distance from below, so a pair
    // whose length bound cannot exceed scoreBound needs no LCS computation.
    double IScoreCutoffScorer.Score(string input1, string input2, double scoreBound)
    {
        if (input1.Length == 0 || input2.Length == 0)
            return 0;
        double upperBound = ScoreCutoff.IndelRatioUpperBound(input1.Length, input2.Length);
        return upperBound <= scoreBound ? upperBound : DefaultRatioStrategy.Calculate(input1, input2);
    }
}

using Raffinert.FuzzySharp.SimilarityRatio.Strategy;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

public sealed class PartialRatioScorer : SimpleRatioScorerBase
{
    protected override FuzzySharp.Scorer Scorer => PartialRatioStrategy.Calculate;

    /// <inheritdoc/>
    public override double Score(string input1, string input2, double scoreCutoff) =>
        PartialRatioStrategy.Calculate(input1, input2, scoreCutoff);
}
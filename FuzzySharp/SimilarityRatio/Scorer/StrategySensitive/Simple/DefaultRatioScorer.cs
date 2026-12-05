using Raffinert.FuzzySharp.SimilarityRatio.Strategy;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

public sealed class DefaultRatioScorer : SimpleRatioScorerBase
{
    protected override FuzzySharp.Scorer Scorer => DefaultRatioStrategy.Calculate;

    // The length difference bounds the Indel distance from below, so a pair
    // whose length bound is below the cutoff needs no LCS computation. The
    // cutoff also gives a minimum LCS, which limits long patterns to the
    // Ukkonen band of the bit-parallel LCS.
    /// <inheritdoc/>
    public override double Score(string input1, string input2, double scoreCutoff)
    {
        if (input1.Length == 0 || input2.Length == 0)
            return 0;
        if (ScoreCutoff.IndelRatioUpperBound(input1.Length, input2.Length) < scoreCutoff)
            return 0;
        return ScoreCutoff.Filter(DefaultRatioStrategy.Calculate(input1, input2, scoreCutoff), scoreCutoff);
    }
}

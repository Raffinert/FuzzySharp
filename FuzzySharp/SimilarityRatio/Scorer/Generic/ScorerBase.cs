using System;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.Generic;

public abstract class ScorerBase<T> : IRatioScorer<T> where T : IEquatable<T>
{
    public abstract double Score(T[] input1, T[] input2);

    /// <inheritdoc/>
    public virtual double Score(T[] input1, T[] input2, double scoreCutoff) =>
        ScoreCutoff.Filter(Score(input1, input2), scoreCutoff);
}

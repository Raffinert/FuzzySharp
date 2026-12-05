using System;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.Generic;

public abstract class CachedScorerBase<T> : ICachedRatioScorer<T> where T : IEquatable<T>
{
    public abstract double Score(T[] input2);

    /// <inheritdoc/>
    public virtual double Score(T[] input2, double scoreCutoff) =>
        ScoreCutoff.Filter(Score(input2), scoreCutoff);
}

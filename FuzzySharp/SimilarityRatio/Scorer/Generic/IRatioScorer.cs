using System;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.Generic;

public interface IRatioScorer<in T> where T : IEquatable<T>
{
    double Score(T[] input1, T[] input2);
    /// <summary>
    /// Scores the pair, returning 0 when the score is below <paramref name="scoreCutoff"/>.
    /// A score at or above the cutoff is exact. Built-in scorers use the cutoff
    /// to skip work for pairs that cannot reach it.
    /// </summary>
    double Score(T[] input1, T[] input2, double scoreCutoff);
}

public interface ICachedRatioScorer<in T> where T : IEquatable<T>
{
    double Score(T[] input2);
    /// <summary>
    /// Scores the input against the cached query, returning 0 when the score is
    /// below <paramref name="scoreCutoff"/>. A score at or above the cutoff is exact.
    /// </summary>
    double Score(T[] input2, double scoreCutoff);
}

using System;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer;

public interface ICachedRatioScorer: IDisposable
{
    double Score(string input2);
    /// <summary>
    /// Scores the input against the cached query, returning 0 when the score is
    /// below <paramref name="scoreCutoff"/>. A score at or above the cutoff is exact.
    /// </summary>
    double Score(string input2, double scoreCutoff);
}

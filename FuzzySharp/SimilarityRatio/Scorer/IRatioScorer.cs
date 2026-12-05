using System;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer;

public interface IRatioScorer
{
    double Score(string input1, string input2);
    double Score(string input1, string input2, Func<string, string> preprocessor);
    /// <summary>
    /// Scores the pair, returning 0 when the score is below <paramref name="scoreCutoff"/>.
    /// A score at or above the cutoff is exact. Built-in scorers use the cutoff
    /// to skip work for pairs that cannot reach it.
    /// </summary>
    double Score(string input1, string input2, double scoreCutoff);
}

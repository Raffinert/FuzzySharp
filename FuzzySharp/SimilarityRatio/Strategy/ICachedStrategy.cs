using System;

namespace Raffinert.FuzzySharp.SimilarityRatio.Strategy;

public interface ICachedStrategy : IDisposable
{
    double Calculate(string input2);

    /// <summary>
    /// <see cref="Calculate(string)"/> with a score cutoff: returns the exact
    /// score when it is at least <paramref name="scoreCutoff"/>, and 0 otherwise.
    /// </summary>
    double Calculate(string input2, double scoreCutoff);
}

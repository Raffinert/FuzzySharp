using System;
using System.Collections.Generic;
using Raffinert.FuzzySharp.Extensions;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

public abstract class CachedTokenSetScorerBase(string input1) : ICachedRatioScorer
{
    private readonly HashSet<string> _tokens1 = new(input1.SplitByAnySpace());
    protected abstract FuzzySharp.Scorer Scorer { get; }

    public double Score(string input2)
    {
        // An empty query scores 0 against any candidate (null included, which
        // splits into no tokens), so skip splitting the candidate.
        if (_tokens1.Count == 0)
            return 0;

        if (UsesBuiltInIndelRatio && _tokens1.Count == 1 &&
            TokenSetScorerHelpers.TrySingleToken(input2.AsSpan(), out var singleToken))
        {
            if (singleToken.IsEmpty) return 0;
            foreach (string first in _tokens1)
                return 100 * Indel.NormalizedSimilarityChar(first.AsSpan(), singleToken);
        }
        var tokens2 = new HashSet<string>(input2.SplitByAnySpace());

        if (tokens2.Count == 0)
        {
            return 0;
        }

        var intersection = new List<string>(Math.Min(_tokens1.Count, tokens2.Count));
        var difference1 = new List<string>();
        foreach (var token in _tokens1)
        {
            if (tokens2.Remove(token))
                intersection.Add(token);
            else
                difference1.Add(token);
        }

        return TokenSetScorerHelpers.Score(Scorer, UsesBuiltInIndelRatio, intersection, difference1, tokens2);
    }

    /// <inheritdoc/>
    public double Score(string input2, double scoreCutoff) =>
        ScoreCutoff.Filter(Score(input2), scoreCutoff);


    /// <summary>
    /// True only when the scorer strategy is the built-in Indel ratio,
    /// which lets token-set scoring use exact length-based shortcuts.
    /// Custom and partial scorers keep calling their own strategy.
    /// </summary>
    internal virtual bool UsesBuiltInIndelRatio => false;

    public void Dispose()
    {
    }
}

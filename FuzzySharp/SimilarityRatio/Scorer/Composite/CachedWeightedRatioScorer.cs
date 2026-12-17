using System;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using Raffinert.FuzzySharp.SimilarityRatio.Strategy;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;

public sealed class CachedWeightedRatioScorer : ICachedRatioScorer
{
    private const double UnbaseScale = .95;
    private const double PartialScale = .90;
    private const double MaxScaledScore = UnbaseScale * 100;

    private readonly ICachedStrategy _strategy;
    private readonly CachedDefaultRatioScorer _baseRatioScorer;
    private readonly string _input1;
    // Built on first use: with the prepared query below, only inputs the span
    // path declines (many tokens, long text, culture-equal distinct tokens) need them.
    private CachedTokenSortScorer _tokenSortScorer;
    private CachedTokenSetScorer _tokenSetScorer;
    // A query without whitespace is one token. Against a one-token candidate,
    // token sort and token set both reduce to the base ratio, which their 0.95
    // (and partial) scaling cannot exceed, as in WeightedRatioScorer.
    private readonly bool _input1IsSingleToken;
#if NET6_0_OR_GREATER
    // The query's tokens, split and sorted once; candidates then take the same
    // single-pass token scoring as WeightedRatioScorer.
    private readonly SpanTokenSet.PreparedQuery _preparedQuery;
#endif
    private bool _disposed;

    public CachedWeightedRatioScorer(string input1)
    {
        _input1 = input1;
        _input1IsSingleToken = TokenSetScorerHelpers.IsRawSingleToken(input1);
        _strategy = new CachedDefaultRatioStrategy(input1);
        _baseRatioScorer = new CachedDefaultRatioScorer(_strategy);
#if NET6_0_OR_GREATER
        _preparedQuery = new SpanTokenSet.PreparedQuery(input1);
#endif
    }

    private CachedTokenSortScorer TokenSortScorer => _tokenSortScorer ??= new CachedTokenSortScorer(_input1);

    private CachedTokenSetScorer TokenSetScorer => _tokenSetScorer ??= new CachedTokenSetScorer(_input1);

    public double Score(string input2)
    {
        return ScoreCore(input2, double.NegativeInfinity);
    }

    /// <inheritdoc/>
    public double Score(string input2, double scoreCutoff) =>
        ScoreCutoff.Filter(ScoreCore(input2, ScoreCutoff.InclusiveBound(scoreCutoff)), scoreCutoff);

    // Mirrors WeightedRatioScorer: a component is skipped only when its scaled
    // maximum cannot exceed both scoreBound and the best score so far.
    private double ScoreCore(string input2, double scoreBound)
    {
        int len1 = _input1.Length;
        int len2 = input2.Length;

        if (len1 == 0 || len2 == 0)
        {
            return 0;
        }

        double lenRatio = (double)Math.Max(len1, len2) / Math.Min(len1, len2);
        double partialScale = lenRatio > 8 ? .6 : PartialScale;
        bool prune = scoreBound > double.NegativeInfinity;

        if (prune)
        {
            double upperBound = Math.Max(ScoreCutoff.IndelRatioUpperBound(len1, len2),
                lenRatio >= 1.5 ? 100 * partialScale : MaxScaledScore);
            if (upperBound <= scoreBound)
                return upperBound;
        }

        // As in WeightedRatioScorer, a base ratio not above scoreBound may be 0.
        double baseRatio = prune
            ? _baseRatioScorer.Score(input2, ScoreCutoff.NextUp(scoreBound))
            : _baseRatioScorer.Score(input2);
        if (baseRatio >= MaxScaledScore)
            return baseRatio;

        if (lenRatio >= 1.5)
        {
            if (prune && 100 * partialScale <= Math.Max(baseRatio, scoreBound))
                return baseRatio;
            double partial = Fuzz.PartialRatio(_input1, input2) * partialScale;
            if (partial >= Math.Max(baseRatio, 100 * UnbaseScale * partialScale))
                return partial;
            if (_input1IsSingleToken && TokenSetScorerHelpers.IsRawSingleToken(input2))
                return Math.Max(baseRatio, partial);
            if (prune && 100 * UnbaseScale * partialScale <= Math.Max(Math.Max(baseRatio, partial), scoreBound))
                return Math.Max(baseRatio, partial);
#if NET6_0_OR_GREATER
            if (_preparedQuery.TryWeighted(input2.AsSpan(), baseRatio, partial, partialScale, out double weighted))
                return weighted;
#endif
            double partialSor = TokenSortScorer.Score(input2) * UnbaseScale * partialScale;
            if (partialSor >= Math.Max(baseRatio, Math.Max(partial, 100 * UnbaseScale * partialScale)))
                return partialSor;
            double partialSet = TokenSetScorer.Score(input2) * UnbaseScale * partialScale;

            return Math.Max(baseRatio, Math.Max(partial, Math.Max(partialSor, partialSet)));
        }

        if (_input1IsSingleToken && TokenSetScorerHelpers.IsRawSingleToken(input2))
            return baseRatio;
        if (prune && MaxScaledScore <= Math.Max(baseRatio, scoreBound))
            return baseRatio;
#if NET6_0_OR_GREATER
        if (_preparedQuery.TryWeighted(input2.AsSpan(), baseRatio, 0, 1, out double preparedScore))
            return preparedScore;
#endif
        double tokenSort = TokenSortScorer.Score(input2) * UnbaseScale;
        if (tokenSort >= MaxScaledScore)
            return tokenSort;
        double tokenSet = TokenSetScorer.Score(input2) * UnbaseScale;
        return Math.Max(baseRatio, Math.Max(tokenSort, tokenSet));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _strategy.Dispose();
        _tokenSortScorer?.Dispose();
    }
}

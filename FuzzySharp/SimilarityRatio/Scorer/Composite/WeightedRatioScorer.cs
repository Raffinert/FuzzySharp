using System;

using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;

public sealed class WeightedRatioScorer : ScorerBase
{
    private const double UnbaseScale = .95;
    private const double PartialScale = .90;
    private const double MaxScaledScore = UnbaseScale * 100;

    public override double Score(string input1, string input2)
    {
        return ScoreCore(input1, input2, double.NegativeInfinity);
    }

    /// <inheritdoc/>
    public override double Score(string input1, string input2, double scoreCutoff) =>
        ScoreCutoff.Filter(ScoreCore(input1, input2, ScoreCutoff.InclusiveBound(scoreCutoff)), scoreCutoff);

    // The result is the maximum of the base ratio and of component scores that
    // cannot exceed their scaled maxima (100 * scale). A component is skipped
    // only when its maximum is not above both scoreBound and the best score
    // found so far, so any score above scoreBound is exact.
    private static double ScoreCore(string input1, string input2, double scoreBound)
    {
        int len1 = input1.Length;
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

        // A base ratio not above scoreBound may come back as 0: it then cannot
        // be the result, and every check below compares it with
        // max(baseRatio, scoreBound) or with a component that beats it.
        double baseRatio = prune
            ? Fuzz.Ratio(input1, input2, ScoreCutoff.NextUp(scoreBound))
            : Fuzz.Ratio(input1, input2);
        if (baseRatio >= MaxScaledScore)
            return baseRatio;

        if (lenRatio >= 1.5)
        {
            if (prune && 100 * partialScale <= Math.Max(baseRatio, scoreBound))
                return baseRatio;
            double partial = Fuzz.PartialRatio(input1, input2) * partialScale;
            if (partial >= Math.Max(baseRatio, 100 * UnbaseScale * partialScale))
                return partial;
            if (TokenSetScorerHelpers.IsRawSingleToken(input1) && TokenSetScorerHelpers.IsRawSingleToken(input2))
                return Math.Max(baseRatio, partial);
            if (prune && 100 * UnbaseScale * partialScale <= Math.Max(Math.Max(baseRatio, partial), scoreBound))
                return Math.Max(baseRatio, partial);
#if NET6_0_OR_GREATER
            if (SpanTokenSet.TryWeighted(input1.AsSpan(), input2.AsSpan(), baseRatio, partial, partialScale, out double weighted))
                return weighted;
#endif
            var tokens = new TokenizedPair(input1, input2);
            // Keep the legacy full TokenSort/TokenSet partial branch for compatibility.
            double partialSor = tokens.SortScore() * UnbaseScale * partialScale;
            if (partialSor >= Math.Max(baseRatio, Math.Max(partial, 100 * UnbaseScale * partialScale)))
                return partialSor;
            double partialSet = tokens.SetScore() * UnbaseScale * partialScale;

            return Math.Max(baseRatio, Math.Max(partial, Math.Max(partialSor, partialSet)));
        }

        if (TokenSetScorerHelpers.IsRawSingleToken(input1) && TokenSetScorerHelpers.IsRawSingleToken(input2))
            return baseRatio;
        if (prune && MaxScaledScore <= Math.Max(baseRatio, scoreBound))
            return baseRatio;
#if NET6_0_OR_GREATER
        if (SpanTokenSet.TryWeighted(input1.AsSpan(), input2.AsSpan(), baseRatio, 0, 1, out double preparedScore))
            return preparedScore;
#endif
        var prepared = new TokenizedPair(input1, input2);
        double tokenSort = prepared.SortScore() * UnbaseScale;
        if (tokenSort >= MaxScaledScore)
            return tokenSort;
        double tokenSet = prepared.SetScore() * UnbaseScale;
        return Math.Max(baseRatio, Math.Max(tokenSort, tokenSet));
    }
}

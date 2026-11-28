using System;

using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;

public class WeightedRatioScorer : ScorerBase
{
    private const double UnbaseScale = .95;
    private const double PartialScale = .90;
    private const double MaxScaledScore = UnbaseScale * 100;

    public override double Score(string input1, string input2)
    {
        int len1 = input1.Length;
        int len2 = input2.Length;

        if (len1 == 0 || len2 == 0)
        {
            return 0;
        }

        double baseRatio = Fuzz.Ratio(input1, input2);
        if (baseRatio >= MaxScaledScore)
            return baseRatio;

        double lenRatio = (double)Math.Max(len1, len2) / Math.Min(len1, len2);
        double partialScale = lenRatio > 8 ? .6 : PartialScale;

        if (lenRatio >= 1.5)
        {
            double partial = Fuzz.PartialRatio(input1, input2) * partialScale;
            if (partial >= Math.Max(baseRatio, 100 * UnbaseScale * partialScale))
                return partial;
            if (TokenSetScorerHelpers.IsRawSingleToken(input1) && TokenSetScorerHelpers.IsRawSingleToken(input2))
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

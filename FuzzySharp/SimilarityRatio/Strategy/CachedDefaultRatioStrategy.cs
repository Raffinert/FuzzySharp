using System;
using Raffinert.FuzzySharp.PreProcess;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;

namespace Raffinert.FuzzySharp.SimilarityRatio.Strategy;

internal class CachedDefaultRatioStrategy : ICachedStrategy
{
    private readonly Indel _indel;
    private readonly Func<string, string> _preprocessor;

    public CachedDefaultRatioStrategy(string input1, Func<string, string> preprocessor = null)
    {
        preprocessor ??= StringPreprocessor.None;
        // The identity is not called per candidate: a delegate call per choice
        // is a visible share of a held short query.
        _preprocessor = ReferenceEquals(preprocessor, StringPreprocessor.None) ? null : preprocessor;
        _indel = new Indel(preprocessor(input1));
    }

    private string Preprocess(string input) => _preprocessor == null ? input : _preprocessor(input);

    public double Calculate(string input2)
    {
        var processedInput2 = Preprocess(input2);
        if (processedInput2.Length == 0)
        {
            return 0;
        }

        return 100 * _indel.NormalizedSimilarityWith(processedInput2);
    }

    public double Calculate(string input2, double scoreCutoff)
    {
        var processedInput2 = Preprocess(input2);
        int len1 = _indel.SourceLength;
        int len2 = processedInput2.Length;
        // An empty side scores 0, as in Calculate(string).
        if (len2 == 0 || len1 == 0)
        {
            return 0;
        }

        // As in DefaultRatioStrategy: the length bound first, and the exact
        // minimum LCS only where it can narrow the band of a long query.
        if (ScoreCutoff.IndelRatioUpperBound(len1, len2) < scoreCutoff)
        {
            return 0;
        }

        int minLcs = ScoreCutoff.MinLcsCanNarrowBand(len1)
            ? ScoreCutoff.MinIndelRatioLcs(len1 + len2, scoreCutoff)
            : 0;
        return ScoreCutoff.Filter(100 * _indel.NormalizedSimilarityWith(processedInput2, minLcs), scoreCutoff);
    }

    public void Dispose()
    {
        _indel.Dispose();
    }
}

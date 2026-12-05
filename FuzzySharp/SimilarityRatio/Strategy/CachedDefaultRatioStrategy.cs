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
        _preprocessor = preprocessor;
        _indel = new Indel(_preprocessor(input1));
    }

    public double Calculate(string input2)
    {
        var  processedInput2 = _preprocessor(input2);
        if (processedInput2.Length == 0)
        {
            return 0;
        }

        return 100 * _indel.NormalizedSimilarityWith(processedInput2);
    }

    public double Calculate(string input2, double scoreCutoff)
    {
        var processedInput2 = _preprocessor(input2);
        int len1 = _indel.SourceLength;
        int len2 = processedInput2.Length;
        // An empty side scores 0, as in Calculate(string).
        if (len2 == 0 || len1 == 0)
        {
            return 0;
        }

        int minLcs = ScoreCutoff.MinIndelRatioLcs(len1 + len2, scoreCutoff);
        if (minLcs > Math.Min(len1, len2))
        {
            return 0;
        }

        return ScoreCutoff.Filter(100 * _indel.NormalizedSimilarityWith(processedInput2, minLcs), scoreCutoff);
    }

    public void Dispose()
    {
        _indel.Dispose();
    }
}

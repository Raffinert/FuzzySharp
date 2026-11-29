using System;
using System.Buffers;
using Raffinert.FuzzySharp.Extensions;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using Raffinert.FuzzySharp.SimilarityRatio.Strategy;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer;

// Retain original insertion order for ordinal HashSets. Sorting pooled copies
// uses the original culture-sensitive string comparer and input order.
internal readonly struct TokenizedPair
{
    private readonly string[] _first;
    private readonly string[] _second;
    private readonly string _sortedFirst;
    private readonly string _sortedSecond;

    internal TokenizedPair(string first, string second)
    {
        _first = first.SplitByAnySpace();
        _second = second.SplitByAnySpace();
        _sortedFirst = SortedJoin(_first);
        _sortedSecond = SortedJoin(_second);
    }

    internal double SortScore() => DefaultRatioStrategy.Calculate(_sortedFirst, _sortedSecond);
    internal double SetScore() => TokenSetScorerHelpers.ScoreTokens(DefaultRatioStrategy.Calculate, _first, _second);

    private static string SortedJoin(string[] words)
    {
        if (words.Length == 0) return string.Empty;
        if (words.Length == 1) return words[0];
        string[] sorted = ArrayPool<string>.Shared.Rent(words.Length);
        try
        {
            Array.Copy(words, sorted, words.Length);
            Array.Sort(sorted, 0, words.Length);
            return string.Join(" ", sorted, 0, words.Length);
        }
        finally { ArrayPool<string>.Shared.Return(sorted, clearArray: true); }
    }
}

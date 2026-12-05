using Raffinert.FuzzySharp.Extractor;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

public class ScoreCutoffTests
{
    private static readonly string[] Words =
    [
        "acme", "global", "systems", "holdings", "group", "bank", "trust", "capital", "north", "river",
        "valley", "blue", "red", "golden", "star", "city", "medical", "health", "foods", "market",
        "coffee", "motors", "auto", "parts", "energy", "power", "water", "data", "cloud", "network",
        "a", "co", "inc", "new", "york", "mets", "chicago", "cubs", "ny", "zx"
    ];

    private static readonly double[] Cutoffs = [0, 40, 60, 75, 85.5, 90, 95, 100];
    private static readonly Func<string, string> Identity = value => value;

    private static string Phrase(Random random)
    {
        int kind = random.Next(10);
        if (kind == 0)
            return new string(Enumerable.Range(0, random.Next(1, 90)).Select(_ => (char)('a' + random.Next(6))).ToArray());
        if (kind == 1)
            return Words[random.Next(Words.Length)];
        int count = random.Next(2, kind < 4 ? 12 : 6);
        var tokens = Enumerable.Range(0, count).Select(_ => Words[random.Next(Words.Length)]);
        string phrase = string.Join(" ", tokens);
        if (random.Next(3) == 0 && phrase.Length > 2)
        {
            var chars = phrase.ToList();
            chars.RemoveAt(random.Next(chars.Count));
            chars.Insert(random.Next(chars.Count), (char)('a' + random.Next(26)));
            phrase = new string(chars.ToArray());
        }
        return phrase;
    }

    private static (string[] Queries, string[] Choices) Data(int seed, int queries, int choices)
    {
        var random = new Random(seed);
        var choiceList = Enumerable.Range(0, choices).Select(_ => Phrase(random)).ToArray();
        // Duplicate some choices so ties between indices occur.
        for (int i = 0; i < choices / 10; i++)
            choiceList[random.Next(choices)] = choiceList[random.Next(choices)];
        var queryList = Enumerable.Range(0, queries)
            .Select(i => i % 3 == 0 ? choiceList[random.Next(choices)] : Phrase(random))
            .ToArray();
        return (queryList, choiceList);
    }

    private static readonly double[] PublicCutoffs = [double.NegativeInfinity, -1, 0, 1e-300, 30, 50, 54, 60, 70, 85.5, 90, 94.9, 95, 99, 100, 101];

    // Public contract: the exact score when it reaches the cutoff, otherwise 0.
    private static void AssertCutoff(double exact, double actual, double cutoff)
    {
        if (exact >= cutoff)
            Assert.Equal(exact, actual);
        else
            Assert.Equal(0, actual);
    }

    public static IEnumerable<object[]> AllScorers() =>
    [
        [new WeightedRatioScorer()],
        [new DefaultRatioScorer()],
        [new PartialRatioScorer()],
        [new TokenSortScorer()],
        [new TokenSetScorer()],
        [new PartialTokenSetScorer()],
        [new TokenDifferenceScorer()],
    ];

    [Theory]
    [MemberData(nameof(AllScorers))]
    public void Scorer_CutoffContract_HoldsForRandomPairs(IRatioScorer scorer)
    {
        var (queries, choices) = Data(11, 30, 120);
        foreach (var query in queries.Concat(new[] { "" }))
            foreach (var choice in choices.Concat(new[] { "" }))
            {
                double exact = scorer.Score(query, choice);
                foreach (double cutoff in PublicCutoffs)
                    AssertCutoff(exact, scorer.Score(query, choice, cutoff), cutoff);
            }
    }

    [Fact]
    public void CachedWeightedRatio_CutoffContract_HoldsForRandomPairs()
    {
        var (queries, choices) = Data(12, 30, 120);
        foreach (var query in queries)
        {
            using var cached = new CachedWeightedRatioScorer(query);
            using var cachedSort = new CachedTokenSortScorer(query);
            foreach (var choice in choices)
            {
                double exact = cached.Score(choice);
                double exactSort = cachedSort.Score(choice);
                foreach (double cutoff in PublicCutoffs)
                {
                    AssertCutoff(exact, cached.Score(choice, cutoff), cutoff);
                    AssertCutoff(exactSort, cachedSort.Score(choice, cutoff), cutoff);
                }
            }
        }
    }

    [Fact]
    public void PartialRatio_Cutoff_MatchesFullSearch_ForShortAndLongPatterns()
    {
        var random = new Random(21);
        foreach (string alphabet in new[] { "abcd", "abcdefghij", "абвгдеж", "a b" })
            for (int i = 0; i < 400; i++)
            {
                string a = new string(Enumerable.Range(0, random.Next(1, 80)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
                string b = new string(Enumerable.Range(0, random.Next(1, 160)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
                double exact = Fuzz.PartialRatio(a, b);
                // Cutoffs at, just above and just below the exact score are the edge cases.
                foreach (double cutoff in PublicCutoffs.Concat(new[] { exact, ScoreCutoff.NextUp(exact), ScoreCutoff.NextDown(exact) }))
                    AssertCutoff(exact, Fuzz.PartialRatio(a, b, cutoff), cutoff);
            }
    }

    [Fact]
    public void FuzzOverloads_ApplyCutoff()
    {
        var (queries, choices) = Data(16, 10, 60);
        var pairs = new (Func<string, string, double> Plain, Func<string, string, double, double> Cut)[]
        {
            (Fuzz.Ratio, Fuzz.Ratio), (Fuzz.PartialRatio, Fuzz.PartialRatio),
            (Fuzz.TokenSortRatio, Fuzz.TokenSortRatio), (Fuzz.PartialTokenSortRatio, Fuzz.PartialTokenSortRatio),
            (Fuzz.TokenSetRatio, Fuzz.TokenSetRatio), (Fuzz.PartialTokenSetRatio, Fuzz.PartialTokenSetRatio),
            (Fuzz.TokenDifferenceRatio, Fuzz.TokenDifferenceRatio), (Fuzz.PartialTokenDifferenceRatio, Fuzz.PartialTokenDifferenceRatio),
            (Fuzz.TokenInitialismRatio, Fuzz.TokenInitialismRatio), (Fuzz.PartialTokenInitialismRatio, Fuzz.PartialTokenInitialismRatio),
            (Fuzz.TokenAbbreviationRatio, Fuzz.TokenAbbreviationRatio), (Fuzz.PartialTokenAbbreviationRatio, Fuzz.PartialTokenAbbreviationRatio),
            (Fuzz.WeightedRatio, Fuzz.WeightedRatio),
        };
        foreach (var (plain, cut) in pairs)
            foreach (var query in queries)
                foreach (var choice in choices)
                {
                    double exact = plain(query, choice);
                    foreach (double cutoff in new[] { 0, 50, 75, 90, exact })
                        AssertCutoff(exact, cut(query, choice, cutoff), cutoff);
                }
    }

    [Fact]
    public void DistanceApis_ApplyCutoff()
    {
        var random = new Random(31);
        for (int i = 0; i < 400; i++)
        {
            string a = new string(Enumerable.Range(0, random.Next(0, 150)).Select(_ => (char)('a' + random.Next(5))).ToArray());
            string b = new string(Enumerable.Range(0, random.Next(0, 150)).Select(_ => (char)('a' + random.Next(5))).ToArray());
            foreach (var (ins, del, rep) in new[] { (1, 1, 1), (1, 1, 2), (2, 3, 4) })
            {
                int dist = Levenshtein.Distance(a, b, ins, del, rep);
                int sim = Levenshtein.Similarity(a, b, ins, del, rep);
                double nd = Levenshtein.NormalizedDistance(a, b, ins, del, rep);
                double ns = Levenshtein.NormalizedSimilarity(a, b, ins, del, rep);
                foreach (int cutoff in new[] { -1, 0, 1, 5, 20, dist - 1, dist, dist + 1, sim - 1, sim, sim + 1 })
                {
                    Assert.Equal(dist > cutoff ? cutoff + 1 : dist, Levenshtein.Distance(a, b, ins, del, rep, cutoff));
                    Assert.Equal(dist > cutoff ? cutoff + 1 : dist, Levenshtein.Distance(a.AsSpan(), b.AsSpan(), ins, del, rep, cutoff));
                    Assert.Equal(sim < cutoff ? 0 : sim, Levenshtein.Similarity(a, b, ins, del, rep, cutoff));
                }
                foreach (double cutoff in new[] { 0, 0.25, 0.5, 0.9, nd, ns })
                {
                    Assert.Equal(nd > cutoff ? 1 : nd, Levenshtein.NormalizedDistance(a, b, ins, del, rep, cutoff));
                    Assert.Equal(ns < cutoff ? 0 : ns, Levenshtein.NormalizedSimilarity(a, b, ins, del, rep, cutoff));
                }
            }

            ReadOnlySpan<char> sa = a.AsSpan(), sb = b.AsSpan();
            int indel = Indel.Distance(sa, sb);
            double indelNd = Indel.NormalizedDistance(sa, sb), indelNs = Indel.NormalizedSimilarity(sa, sb);
            int lcsDist = LongestCommonSubsequence.Distance(sa, sb), lcsSim = LongestCommonSubsequence.Similarity(sa, sb);
            double lcsNd = LongestCommonSubsequence.NormalizedDistance(sa, sb), lcsNs = LongestCommonSubsequence.NormalizedSimilarity(sa, sb);
            foreach (int cutoff in new[] { -1, 0, 3, indel - 1, indel, indel + 1, lcsDist, lcsDist - 1, lcsSim, lcsSim + 1 })
            {
                Assert.Equal(indel > cutoff ? cutoff + 1 : indel, Indel.Distance(sa, sb, scoreCutoff: cutoff));
                Assert.Equal(lcsDist > cutoff ? cutoff + 1 : lcsDist, LongestCommonSubsequence.Distance(sa, sb, scoreCutoff: cutoff));
                Assert.Equal(lcsSim < cutoff ? 0 : lcsSim, LongestCommonSubsequence.Similarity(sa, sb, scoreCutoff: cutoff));
            }
            foreach (double cutoff in new[] { 0, 0.3, 0.7, indelNd, indelNs, lcsNd, lcsNs })
            {
                Assert.Equal(indelNd > cutoff ? 1 : indelNd, Indel.NormalizedDistance(sa, sb, scoreCutoff: cutoff));
                Assert.Equal(indelNs < cutoff ? 0 : indelNs, Indel.NormalizedSimilarity(sa, sb, scoreCutoff: cutoff));
                Assert.Equal(lcsNd > cutoff ? 1 : lcsNd, LongestCommonSubsequence.NormalizedDistance(sa, sb, scoreCutoff: cutoff));
                Assert.Equal(lcsNs < cutoff ? 0 : lcsNs, LongestCommonSubsequence.NormalizedSimilarity(sa, sb, scoreCutoff: cutoff));
            }
        }
    }

    public static IEnumerable<object[]> Scorers() =>
    [
        [new WeightedRatioScorer()],
        [new DefaultRatioScorer()]
    ];

    [Theory]
    [MemberData(nameof(Scorers))]
    public void Extraction_WithCutoffScorer_MatchesUnprunedScorer(IRatioScorer scorer)
    {
        var (queries, choices) = Data(13, 25, 300);
        var reference = new PlainScorer(scorer);
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        foreach (var query in queries)
            foreach (double cutoff in Cutoffs)
            {
                AssertSame(ResultExtractor.ExtractOne(query, choices, Identity, reference, cutoff),
                    ResultExtractor.ExtractOne(query, choices, Identity, scorer, cutoff));
                AssertSame(ResultExtractor.ExtractOne(query, choices, Identity, reference, cutoff),
                    ResultExtractor.Parallel.ExtractOne(query, choices, Identity, scorer, cutoff, parallelOptions));
                foreach (int limit in new[] { 1, 5, 40 })
                {
                    AssertSame(ResultExtractor.ExtractTop(query, choices, Identity, reference, limit, cutoff),
                        ResultExtractor.ExtractTop(query, choices, Identity, scorer, limit, cutoff));
                    AssertSame(ResultExtractor.ExtractTop(query, choices, Identity, reference, limit, cutoff),
                        ResultExtractor.Parallel.ExtractTop(query, choices, Identity, scorer, limit, cutoff, parallelOptions));
                }
                AssertSame(ResultExtractor.ExtractWithoutOrder(query, choices, Identity, reference, cutoff),
                    ResultExtractor.ExtractWithoutOrder(query, choices, Identity, scorer, cutoff));
                AssertSame(ResultExtractor.ExtractWithoutOrder(query, choices, Identity, reference, cutoff),
                    ResultExtractor.Parallel.ExtractWithoutOrder(query, choices, Identity, scorer, cutoff, parallelOptions));
            }
    }

    [Fact]
    public void CachedExtraction_WithCutoffScorer_MatchesUnprunedScorer()
    {
        var (queries, choices) = Data(14, 25, 300);
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        foreach (var query in queries)
        {
            using var scorer = new CachedWeightedRatioScorer(query);
            var reference = new PlainCachedScorer(scorer);
            foreach (double cutoff in Cutoffs)
            {
                AssertSame(ResultExtractor.Cached.ExtractOne(choices, Identity, reference, cutoff),
                    ResultExtractor.Cached.ExtractOne(choices, Identity, scorer, cutoff));
                AssertSame(ResultExtractor.Cached.ExtractOne(choices, Identity, reference, cutoff),
                    ResultExtractor.Parallel.Cached.ExtractOne(choices, Identity, scorer, cutoff, parallelOptions));
                foreach (int limit in new[] { 1, 5, 40 })
                {
                    AssertSame(ResultExtractor.Cached.ExtractTop(choices, Identity, reference, limit, cutoff),
                        ResultExtractor.Cached.ExtractTop(choices, Identity, scorer, limit, cutoff));
                    AssertSame(ResultExtractor.Cached.ExtractTop(choices, Identity, reference, limit, cutoff),
                        ResultExtractor.Parallel.Cached.ExtractTop(choices, Identity, scorer, limit, cutoff, parallelOptions));
                }
                AssertSame(ResultExtractor.Cached.ExtractWithoutOrder(choices, Identity, reference, cutoff),
                    ResultExtractor.Cached.ExtractWithoutOrder(choices, Identity, scorer, cutoff));
            }
        }
    }

    [Fact]
    public void ProcessExtractOne_DefaultScorer_MatchesUnprunedScorer()
    {
        var (queries, choices) = Data(15, 30, 400);
        var reference = new PlainScorer(new WeightedRatioScorer());
        foreach (var query in queries)
        {
            AssertSame(Process.ExtractOne(query, choices, scorer: reference), Process.ExtractOne(query, choices));
            AssertSame(Process.ExtractTop(query, choices, scorer: reference, limit: 7), Process.ExtractTop(query, choices, limit: 7));
        }
    }

    private static void AssertSame(ExtractedResult<string> expected, ExtractedResult<string> actual)
    {
        if (expected == null)
        {
            Assert.Null(actual);
            return;
        }
        Assert.NotNull(actual);
        Assert.Equal(expected.Value, actual.Value);
        Assert.Equal(expected.Score, actual.Score);
        Assert.Equal(expected.Index, actual.Index);
    }

    private static void AssertSame(IEnumerable<ExtractedResult<string>> expected, IEnumerable<ExtractedResult<string>> actual)
    {
        var e = expected.ToList();
        var a = actual.ToList();
        Assert.Equal(e.Count, a.Count);
        for (int i = 0; i < e.Count; i++)
            AssertSame(e[i], a[i]);
    }

    // Scores every pair in full and filters, so extraction gets no pruning.
    // RegressionTests instantiates every IRatioScorer through a parameterless constructor.
    public sealed class PlainScorer(IRatioScorer inner) : IRatioScorer
    {
        public PlainScorer() : this(new WeightedRatioScorer()) { }

        public double Score(string input1, string input2) => inner.Score(input1, input2);
        public double Score(string input1, string input2, Func<string, string> preprocessor) => inner.Score(input1, input2, preprocessor);
        public double Score(string input1, string input2, double scoreCutoff)
        {
            double score = inner.Score(input1, input2);
            return score >= scoreCutoff ? score : 0;
        }
    }

    private sealed class PlainCachedScorer(ICachedRatioScorer inner) : ICachedRatioScorer
    {
        public double Score(string input2) => inner.Score(input2);
        public double Score(string input2, double scoreCutoff)
        {
            double score = inner.Score(input2);
            return score >= scoreCutoff ? score : 0;
        }
        public void Dispose() { }
    }
}

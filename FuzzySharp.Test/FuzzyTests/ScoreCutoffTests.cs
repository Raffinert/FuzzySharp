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

    private static readonly double[] Bounds = [double.NegativeInfinity, -1e-300, 0, 30, 50, 54, 60, 70, 85.5, 90, 94.9, 95, 99, 100];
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

    private static void AssertContract(double exact, double pruned, double bound)
    {
        if (exact > bound)
            Assert.Equal(exact, pruned);
        else
            Assert.True(pruned <= bound, $"pruned {pruned} above bound {bound} (exact {exact})");
    }

    [Fact]
    public void WeightedRatio_CutoffContract_HoldsForRandomPairs()
    {
        var (queries, choices) = Data(11, 40, 150);
        var scorer = new WeightedRatioScorer();
        var cutoffScorer = (IScoreCutoffScorer)scorer;
        foreach (var query in queries)
        {
            using var cached = new CachedWeightedRatioScorer(query);
            var cachedCutoff = (ICachedScoreCutoffScorer)cached;
            foreach (var choice in choices)
            {
                double exact = scorer.Score(query, choice);
                double exactCached = cached.Score(choice);
                foreach (double bound in Bounds)
                {
                    AssertContract(exact, cutoffScorer.Score(query, choice, bound), bound);
                    AssertContract(exactCached, cachedCutoff.Score(choice, bound), bound);
                }
            }
        }
    }

    [Fact]
    public void Ratio_CutoffContract_HoldsForRandomPairs()
    {
        var (queries, choices) = Data(12, 40, 150);
        var scorer = new DefaultRatioScorer();
        var cutoffScorer = (IScoreCutoffScorer)scorer;
        foreach (var query in queries.Concat(new[] { "" }))
            foreach (var choice in choices.Concat(new[] { "" }))
            {
                double exact = scorer.Score(query, choice);
                foreach (double bound in Bounds)
                    AssertContract(exact, cutoffScorer.Score(query, choice, bound), bound);
            }
    }

    [Fact]
    public void DerivedWeightedRatioScorer_KeepsItsOverride()
    {
        var scorer = new ConstantWeightedRatioScorer();
        var result = ResultExtractor.ExtractOne("query", ["a", "completely different"], Identity, scorer, cutoff: 0);

        Assert.Equal(42, result.Score);
        Assert.Equal(0, result.Index);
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

    // Delegates without exposing the cutoff interface, so extraction scores every pair.
    // RegressionTests instantiates every IRatioScorer through a parameterless constructor.
    public sealed class PlainScorer(IRatioScorer inner) : IRatioScorer
    {
        public PlainScorer() : this(new WeightedRatioScorer()) { }

        public double Score(string input1, string input2) => inner.Score(input1, input2);
        public double Score(string input1, string input2, Func<string, string> preprocessor) => inner.Score(input1, input2, preprocessor);
    }

    private sealed class PlainCachedScorer(ICachedRatioScorer inner) : ICachedRatioScorer
    {
        public double Score(string input2) => inner.Score(input2);
        public void Dispose() { }
    }

    private sealed class ConstantWeightedRatioScorer : WeightedRatioScorer
    {
        public override double Score(string input1, string input2) => 42;
    }
}

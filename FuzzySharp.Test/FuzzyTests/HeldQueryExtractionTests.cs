using Raffinert.FuzzySharp.PreProcess;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

// Extraction with a built-in stateless scorer holds the query in a cached
// scorer. Every result must still be what scoring each pair with the stateless
// scorer gives: the same choices, scores (bit for bit), indices and tie order.
public class HeldQueryExtractionTests
{
    private static readonly string[] Words =
    {
        "new", "york", "mets", "braves", "red", "sox", "a", "é", "é", "I", "ı", "я", "漢", "ß", "ss", "co-op", "coop", "x1"
    };

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string culture in new[] { "en-US", "tr-TR", "uk-UA" })
        {
            data.Add(culture, nameof(DefaultRatioScorer));
            data.Add(culture, nameof(WeightedRatioScorer));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ExtractionMatchesPairwiseStatelessScores(string culture, string scorerName)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            IRatioScorer scorer = scorerName == nameof(DefaultRatioScorer) ? new DefaultRatioScorer() : new WeightedRatioScorer();
            var random = new Random(culture.GetHashCode() ^ scorerName.Length);
            string Phrase(int max) => string.Join(" ", Enumerable.Range(0, random.Next(max + 1)).Select(_ => Words[random.Next(Words.Length)]));

            for (int round = 0; round < 40; round++)
            {
                string query = Phrase(5);
                // Duplicates make ties, whose order must keep the first index.
                var distinct = Enumerable.Range(0, 30).Select(_ => Phrase(7)).ToArray();
                string[] choices = distinct.Concat(distinct.Take(5)).ToArray();
                double cutoff = round % 3 == 0 ? 0 : random.Next(101);

                var expected = choices
                    .Select((choice, index) => (choice, score: scorer.Score(query, choice), index))
                    .Where(r => r.score >= cutoff)
                    .ToList();

                var all = Process.ExtractAll(query, choices, StringPreprocessor.None, scorer, cutoff).ToList();
                Assert.Equal(expected.Select(r => (r.choice, r.score, r.index)), all.Select(r => (r.Value, r.Score, r.Index)));

                var best = Process.ExtractOne(query, choices, StringPreprocessor.None, scorer, cutoff);
                if (expected.Count == 0)
                {
                    Assert.Null(best);
                }
                else
                {
                    var top = expected.OrderByDescending(r => r.score).ThenBy(r => r.index).First();
                    Assert.Equal((top.choice, top.score, top.index), (best.Value, best.Score, best.Index));
                }

                // Ties in a top-k heap have no defined order, so the held path is
                // compared with the same call through a wrapper the extractor does
                // not recognise, which scores every pair with the stateless scorer.
                var wrapped = new Unrecognised(scorer);
                var topFive = Process.ExtractTop(query, choices, StringPreprocessor.None, scorer, 5, cutoff).ToList();
                var unheldTop = Process.ExtractTop(query, choices, StringPreprocessor.None, wrapped, 5, cutoff).ToList();
                Assert.Equal(unheldTop.Select(r => (r.Value, r.Score, r.Index)), topFive.Select(r => (r.Value, r.Score, r.Index)));
                var sorted = Process.ExtractSorted(query, choices, StringPreprocessor.None, scorer, cutoff).ToList();
                var unheldSorted = Process.ExtractSorted(query, choices, StringPreprocessor.None, wrapped, cutoff).ToList();
                Assert.Equal(unheldSorted.Select(r => (r.Value, r.Score, r.Index)), sorted.Select(r => (r.Value, r.Score, r.Index)));

                // The generic overloads take the same path through an extractor.
                var boxed = choices.Select(c => new Box(c)).ToArray();
                var bestBoxed = Process.ExtractOneBy(query, boxed, b => b.Text, StringPreprocessor.None, scorer, cutoff);
                Assert.Equal(best?.Score, bestBoxed?.Score);
                Assert.Equal(best?.Index, bestBoxed?.Index);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    private sealed class Box(string text)
    {
        public string Text { get; } = text;
    }

    // Public parameterless constructor: RegressionTests creates every scorer type it finds.
    private sealed class Unrecognised : IRatioScorer
    {
        private readonly IRatioScorer _inner;

        public Unrecognised() : this(new DefaultRatioScorer()) { }

        public Unrecognised(IRatioScorer inner) => _inner = inner;

        public double Score(string input1, string input2) => _inner.Score(input1, input2);
        public double Score(string input1, string input2, Func<string, string> preprocessor) => _inner.Score(input1, input2, preprocessor);
        public double Score(string input1, string input2, double scoreCutoff) => _inner.Score(input1, input2, scoreCutoff);
    }

    // A lazily produced sequence has no count, and is enumerated once.
    [Fact]
    public void LazyChoicesAreEnumeratedOnce()
    {
        int enumerations = 0;
        IEnumerable<string> Choices()
        {
            enumerations++;
            yield return "new york mets";
            yield return "new york yankees";
            yield return "boston red sox";
        }

        var best = Process.ExtractOne("new york", Choices(), StringPreprocessor.None, new WeightedRatioScorer());
        Assert.Equal(1, enumerations);
        Assert.Equal(Fuzz.WeightedRatio("new york", best.Value), best.Score);
    }
}

using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using System;
using System.Linq;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

public class ParallelTopTests
{
    [Fact]
    public void ParallelExtractTop_MatchesSequential_WithManyTies()
    {
        var random = new Random(79);
        string[] words = ["acme", "bank", "trust", "city", "blue", "red", "star", "group"];
        foreach (IRatioScorer scorer in new IRatioScorer[] { new DefaultRatioScorer(), new WeightedRatioScorer() })
        {
            for (int round = 0; round < 30; round++)
            {
                // Few distinct names, many duplicates: equal scores everywhere.
                var choices = Enumerable.Range(0, 3000)
                    .Select(_ => string.Join(" ", Enumerable.Range(0, random.Next(1, 3)).Select(_ => words[random.Next(words.Length)])))
                    .ToArray();
                string query = words[random.Next(words.Length)] + " " + words[random.Next(words.Length)];
                foreach (int limit in new[] { 1, 5, 40 })
                foreach (double cutoff in new[] { 0, 60 })
                {
                    var sequential = Process.ExtractTop(query, choices, s => s, scorer, limit, cutoff)
                        .Select(r => (r.Index, r.Score)).ToList();
                    var parallel = Process.Configure().WithScorer(scorer).Parallel().Build()
                        .ExtractTop(query, choices, s => s, limit, cutoff)
                        .Select(r => (r.Index, r.Score)).ToList();
                    Assert.Equal(sequential, parallel);
                }
            }
        }
    }
}

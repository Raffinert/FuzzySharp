using Raffinert.FuzzySharp.Extractor;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using Raffinert.FuzzySharp.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

/// <summary>
/// The Ukkonen band must return the full LCS whenever it reaches the cutoff,
/// and never more than the full LCS.
/// </summary>
public class BandedLcsTests
{
    // Lengths around word boundaries, small alphabets (many matches, long
    // carry chains) and related pairs (high LCS, the band actually matters).
    internal static IEnumerable<(string, string)> Pairs(int seed, int count)
    {
        var random = new Random(seed);
        int[] lengths = [129, 150, 191, 192, 193, 255, 256, 257, 320, 400, 513, 700, 1100];
        for (int i = 0; i < count; i++)
        {
            int alphabet = new[] { 2, 3, 4, 8, 26 }[random.Next(5)];
            int len1 = lengths[random.Next(lengths.Length)] + random.Next(-2, 3);
            string a = RandomString(random, len1, alphabet);
            string b = random.Next(3) switch
            {
                0 => RandomString(random, lengths[random.Next(lengths.Length)], alphabet),
                1 => Mutate(random, a, random.Next(1, 30), alphabet),
                _ => Mutate(random, a, random.Next(1, len1 / 3), alphabet),
            };
            if (random.Next(4) == 0)
                b = Mutate(random, a, 3, alphabet) + RandomString(random, random.Next(1, 300), alphabet);
            if (random.Next(5) == 0)
                b = (char)('{' + random.Next(3)) + b + "ЀЁ";
            yield return random.Next(2) == 0 ? (a, b) : (b, a);
        }
    }

    private static string RandomString(Random random, int length, int alphabet) =>
        new(Enumerable.Range(0, length).Select(_ => (char)('a' + random.Next(alphabet))).ToArray());

    private static string Mutate(Random random, string value, int edits, int alphabet)
    {
        var chars = value.ToList();
        for (int i = 0; i < edits && chars.Count > 1; i++)
        {
            int at = random.Next(chars.Count);
            switch (random.Next(3))
            {
                case 0: chars.RemoveAt(at); break;
                case 1: chars.Insert(at, (char)('a' + random.Next(alphabet))); break;
                default: chars[at] = (char)('a' + random.Next(alphabet)); break;
            }
        }
        return new string(chars.ToArray());
    }

    private static IEnumerable<int> CutoffsAround(int lcs, int maximum)
    {
        foreach (int delta in new[] { -40, -3, -1, 0, 1, 2, 17 })
        {
            int cutoff = lcs + delta;
            if (cutoff > 0 && cutoff <= maximum)
                yield return cutoff;
        }
    }

    [Fact]
    public void BandedKernels_MatchFullLcs_AtAndAroundTheCutoff()
    {
        int banded = 0;
        foreach (var (a, b) in Pairs(17, 400))
        {
            using var chars = PatternMatchVector.CreateOneOff(a.AsSpan());
            var generic = PatternMatchVector.Create<int>(a.Select(c => (int)c).ToArray());
            int[] text = b.Select(c => (int)c).ToArray();
            int full = LongestCommonSubsequence.SimilarityImpl(chars.Vector, b.AsSpan());
            Assert.Equal(full, LongestCommonSubsequence.SimilarityImpl<int>(generic, text.AsSpan()));

            foreach (int cutoff in CutoffsAround(full, Math.Min(a.Length, b.Length)))
            {
                if (LongestCommonSubsequence.IsBandNarrower(a.Length, b.Length, cutoff))
                    banded++;
                int charResult = LongestCommonSubsequence.SimilarityImpl(chars.Vector, b.AsSpan(), cutoff);
                int genericResult = LongestCommonSubsequence.SimilarityImpl<int>(generic, text.AsSpan(), cutoff);
                foreach (int result in new[] { charResult, genericResult })
                {
                    Assert.True(result <= full, $"banded {result} > full {full} (cutoff {cutoff}, {a.Length}x{b.Length})");
                    if (full >= cutoff)
                        Assert.Equal(full, result);
                    else
                        Assert.True(result < cutoff);
                }
            }
        }

        Assert.True(banded > 300, $"only {banded} cases ran the band");
    }

    [Fact]
    public void LcsAndIndelDistance_WithCutoff_MatchFullResult()
    {
        foreach (var (a, b) in Pairs(23, 200))
        {
            int lcs = LongestCommonSubsequence.Similarity(a.AsSpan(), b.AsSpan());
            int distance = Indel.Distance(a.AsSpan(), b.AsSpan());
            foreach (int cutoff in CutoffsAround(lcs, Math.Min(a.Length, b.Length)))
                Assert.Equal(lcs >= cutoff ? lcs : 0,
                    LongestCommonSubsequence.Similarity(a.AsSpan(), b.AsSpan(), scoreCutoff: cutoff));
            foreach (int maxDistance in new[] { distance - 5, distance - 1, distance, distance + 1, distance + 30 })
            {
                if (maxDistance < 0) continue;
                Assert.Equal(distance <= maxDistance ? distance : maxDistance + 1,
                    Indel.Distance(a.AsSpan(), b.AsSpan(), scoreCutoff: maxDistance));
            }
        }
    }

    [Fact]
    public void Ratio_WithCutoff_IsExactAtTheBoundary()
    {
        foreach (var (a, b) in Pairs(29, 250))
        {
            double ratio = Fuzz.Ratio(a, b);
            using var cached = new CachedDefaultRatioScorer(a);
            using var cachedSort = new CachedTokenSortScorer(a);
            double sorted = cachedSort.Score(b);
            foreach (double cutoff in new[] { ratio - 5, ScoreCutoff.NextDown(ratio), ratio, ScoreCutoff.NextUp(ratio), ratio + 0.5, 50, 99.9 })
            {
                double expected = ratio >= cutoff ? ratio : 0;
                Assert.Equal(expected, Fuzz.Ratio(a, b, cutoff));
                Assert.Equal(expected, cached.Score(b, cutoff));
                Assert.Equal(sorted >= cutoff ? sorted : 0, cachedSort.Score(b, cutoff));
            }
        }
    }

    [Fact]
    public void MinIndelRatioLcs_IsTheSmallestLcsReachingTheCutoff()
    {
        var random = new Random(31);
        for (int i = 0; i < 20000; i++)
        {
            int maximum = random.Next(1, 3000);
            double cutoff = random.Next(4) == 0
                ? 100 * (1 - (maximum - 2 * random.Next(maximum / 2 + 1)) / (double)maximum)
                : random.NextDouble() * 101;
            if (random.Next(3) == 0) cutoff = ScoreCutoff.NextUp(cutoff);
            int min = ScoreCutoff.MinIndelRatioLcs(maximum, cutoff);
            Func<int, double> ratio = lcs => 100 * (1 - (maximum - 2 * lcs) / (double)maximum);
            if (min <= maximum / 2)
                Assert.True(ratio(min) >= cutoff);
            if (min > 0)
                Assert.True(ratio(min - 1) < cutoff);
        }
    }

    [Fact]
    public void WRatioAndExtraction_OnLongStrings_MatchUnprunedScores()
    {
        var pairs = Pairs(37, 120).ToList();
        string query = pairs[0].Item1;
        var choices = pairs.Select(p => p.Item2).Concat(pairs.Select(p => p.Item1)).ToList();

        foreach (var (a, b) in pairs)
        {
            double w = Fuzz.WeightedRatio(a, b);
            foreach (double cutoff in new[] { ScoreCutoff.NextDown(w), w, ScoreCutoff.NextUp(w), 60 })
                Assert.Equal(w >= cutoff ? w : 0, Fuzz.WeightedRatio(a, b, cutoff));
        }

        foreach (IRatioScorer scorer in new IRatioScorer[] { new DefaultRatioScorer(), new WeightedRatioScorer() })
        {
            var scores = choices.Select(c => scorer.Score(query, c)).ToList();
            double best = scores.Max();
            var one = Process.ExtractOne(query, choices, s => s, scorer);
            Assert.Equal(best, one.Score);
            Assert.Equal(scores.IndexOf(best), one.Index);

            var top = Process.ExtractTop(query, choices, s => s, scorer, limit: 7).Select(r => (r.Index, r.Score)).ToList();
            var expected = scores.Select((s, i) => (Index: i, Score: s))
                .OrderByDescending(x => x.Score).ThenBy(x => x.Index).Take(7).ToList();
            Assert.Equal(expected.Select(x => x.Score), top.Select(x => x.Score));
        }
    }
}

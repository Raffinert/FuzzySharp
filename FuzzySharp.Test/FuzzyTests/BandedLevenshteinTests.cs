using System.Collections.Generic;
using Raffinert.FuzzySharp.Utils;
using System;
using System.Linq;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

/// <summary>
/// The banded Levenshtein must return the full distance whenever it is within
/// the maximum, and never less than the full distance.
/// </summary>
public class BandedLevenshteinTests
{
    private static int[] MaxDistancesAround(int distance) =>
        new[] { distance - 40, distance - 3, distance - 1, distance, distance + 1, distance + 2, distance + 70 }
            .Where(k => k >= 0).ToArray();

    [Fact]
    public void BandedKernels_MatchFullDistance_AtAndAroundTheMaximum()
    {
        int banded = 0;
        foreach (var (x, y) in BandedLcsTests.Pairs(41, 400))
        {
            // The kernels take the shorter input as the pattern.
            var (a, b) = x.Length <= y.Length ? (x, y) : (y, x);
            using var chars = PatternMatchVector.CreateOneOff(a.AsSpan());
            var generic = PatternMatchVector.Create<int>(a.Select(c => (int)c).ToArray());
            int[] text = b.Select(c => (int)c).ToArray();
            int full = Levenshtein.Distance(a, b);

            foreach (int k in MaxDistancesAround(full))
            {
                if (Levenshtein.IsBandNarrower(a.Length, b.Length, k))
                    banded++;
                int charResult = Levenshtein.Distance(chars.Vector, b.AsSpan(), k);
                int genericResult = Levenshtein.Distance<int>(generic, text.AsSpan(), k);
                foreach (int result in new[] { charResult, genericResult })
                {
                    // The small band stops early and returns k + 1, which may be below the distance.
                    if (!Levenshtein.UseSmallBand(a.Length, b.Length, k))
                        Assert.True(result >= full, $"banded {result} < full {full} (max {k}, {a.Length}x{b.Length})");
                    if (full <= k)
                        Assert.Equal(full, result);
                    else
                        Assert.True(result > k);
                }
            }
        }

        Assert.True(banded > 300, $"only {banded} cases ran the band");
    }

    private static string Edited(Random random, string value, int edits, int alphabet)
    {
        var chars = value.ToList();
        for (int e = 0; e < edits; e++)
        {
            char c = random.Next(8) == 0 ? (char)(0x430 + random.Next(alphabet)) : (char)('a' + random.Next(alphabet));
            int op = random.Next(3);
            if (op == 0 || chars.Count == 0) chars.Insert(random.Next(chars.Count + 1), c);
            else if (op == 1) chars.RemoveAt(random.Next(chars.Count));
            else chars[random.Next(chars.Count)] = c;
        }
        return new string(chars.ToArray());
    }

    [Fact]
    public void SmallBand_MatchesFullDistance_InBothPatternRoles()
    {
        var random = new Random(97);
        int smallBand = 0;
        for (int i = 0; i < 4000; i++)
        {
            int alphabet = new[] { 2, 4, 26 }[random.Next(3)];
            int length = 65 + random.Next(new[] { 20, 100, 400 }[random.Next(3)]);
            string a = new(Enumerable.Range(0, length).Select(_ => (char)('a' + random.Next(alphabet))).ToArray());
            string b = Edited(random, a, random.Next(40), alphabet);
            int full = Levenshtein.Distance(a, b);

            foreach (var (p, t) in new[] { (a, b), (b, a) })
            {
                using var chars = PatternMatchVector.CreateOneOff(p.AsSpan());
                var generic = PatternMatchVector.Create<int>(p.Select(c => (int)c).ToArray());
                int[] text = t.Select(c => (int)c).ToArray();
                foreach (int k in new[] { 0, 1, full - 1, full, full + 1, 31 }.Where(k => k >= 0 && k <= 31).Distinct())
                {
                    if (Levenshtein.UseSmallBand(p.Length, t.Length, k)) smallBand++;
                    int charResult = Levenshtein.Distance(chars.Vector, t.AsSpan(), k);
                    int genericResult = Levenshtein.Distance<int>(generic, text.AsSpan(), k);
                    foreach (int result in new[] { charResult, genericResult })
                    {
                        if (full <= k)
                            Assert.Equal(full, result);
                        else
                            Assert.True(result > k, $"{result} <= {k} for full {full} ({p.Length}x{t.Length})");
                    }
                    Assert.Equal(full <= k ? full : k + 1, Levenshtein.Distance(a, b, scoreCutoff: k));
                }
            }
        }

        Assert.True(smallBand > 20000, $"only {smallBand} cases ran the small band");
    }

    [Fact]
    public void MbLeven_MatchesFullDistance_ForCutoffsUpTo3()
    {
        // Every pair of strings over {a, b, c} up to 6 long, plus random longer pairs.
        var words = new List<string> { "" };
        for (int length = 1; length <= 6; length++)
            words.AddRange(words.Where(w => w.Length == length - 1).SelectMany(w => new[] { w + "a", w + "b", w + "c" }).ToList());
        var random = new Random(101);
        var pairs = Enumerable.Range(0, 200000).Select(_ => (words[random.Next(words.Count)], words[random.Next(words.Count)])).ToList();
        for (int i = 0; i < 5000; i++)
        {
            string a = new(Enumerable.Range(0, random.Next(1, 300)).Select(_ => (char)('a' + random.Next(26))).ToArray());
            pairs.Add((a, Edited(random, a, random.Next(6), 26)));
        }

        foreach (var (a, b) in pairs)
        {
            int full = Levenshtein.Distance(a, b);
            for (int k = 0; k <= 3; k++)
            {
                int expected = full <= k ? full : k + 1;
                Assert.Equal(expected, Levenshtein.Distance(a, b, scoreCutoff: k));
                Assert.Equal(expected, Levenshtein.Distance<int>(a.Select(c => (int)c).ToArray(), b.Select(c => (int)c).ToArray(), scoreCutoff: k));
            }
        }
    }

    [Fact]
    public void PublicApis_WithCutoff_MatchFullResult()
    {
        foreach (var (a, b) in BandedLcsTests.Pairs(43, 200))
        {
            foreach (int replaceCost in new[] { 1, 2 })
            {
                int distance = Levenshtein.Distance(a, b, replaceCost: replaceCost);
                int[] arrayA = a.Select(c => (int)c).ToArray(), arrayB = b.Select(c => (int)c).ToArray();
                foreach (int k in MaxDistancesAround(distance))
                {
                    int expected = distance <= k ? distance : k + 1;
                    Assert.Equal(expected, Levenshtein.Distance(a, b, replaceCost: replaceCost, scoreCutoff: k));
                    Assert.Equal(expected, Levenshtein.Distance<int>(arrayA, arrayB, replaceCost: replaceCost, scoreCutoff: k));
                }

                int maximum = Levenshtein.LevenshteinMaximum(a.Length, b.Length, 1, 1, replaceCost);
                int similarity = Levenshtein.Similarity(a, b, replaceCost: replaceCost);
                foreach (int cutoff in new[] { similarity - 2, similarity, similarity + 1, maximum + 1 })
                    Assert.Equal(similarity >= cutoff ? similarity : 0,
                        Levenshtein.Similarity(a, b, replaceCost: replaceCost, scoreCutoff: cutoff));

                double nd = Levenshtein.NormalizedDistance(a, b, replaceCost: replaceCost);
                double ns = Levenshtein.NormalizedSimilarity(a, b, replaceCost: replaceCost);
                foreach (double delta in new[] { -0.05, 0, 0.01 })
                {
                    foreach (double c in new[] { nd + delta, BitPrev(nd), nd, BitNext(nd) })
                        Assert.Equal(nd <= c ? nd : 1, Levenshtein.NormalizedDistance(a, b, replaceCost: replaceCost, scoreCutoff: c));
                    foreach (double c in new[] { ns + delta, BitPrev(ns), ns, BitNext(ns) })
                        Assert.Equal(ns >= c ? ns : 0, Levenshtein.NormalizedSimilarity(a, b, replaceCost: replaceCost, scoreCutoff: c));
                }
            }
        }
    }

    [Fact]
    public void MaxDistanceForNormalizedCutoff_IsTheLargestDistanceMeetingTheCutoff()
    {
        var random = new Random(47);
        for (int i = 0; i < 20000; i++)
        {
            int maximum = random.Next(1, 5000);
            double cutoff = random.Next(3) == 0 ? random.Next(maximum + 1) / (double)maximum : random.NextDouble() * 1.2 - 0.1;
            if (random.Next(3) == 0) cutoff = BitNext(cutoff);
            foreach (bool similarity in new[] { false, true })
            {
                Func<int, bool> meets = d => similarity ? 1.0 - d / (double)maximum >= cutoff : d / (double)maximum <= cutoff;
                int k = Levenshtein.MaxDistanceForNormalizedCutoff(maximum, cutoff, similarity);
                if (k >= 0) Assert.True(meets(k));
                if (k < maximum) Assert.False(meets(k + 1));
            }
        }
    }

    private static double BitNext(double value) => SimilarityRatio.Scorer.ScoreCutoff.NextUp(value);
    private static double BitPrev(double value) => SimilarityRatio.Scorer.ScoreCutoff.NextDown(value);
}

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

using System;
using System.Linq;
using Xunit;
using static Raffinert.FuzzySharp.SimilarityRatio.Scorer.ScoreCutoff;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

public class RapidFuzzMetricsTests
{
    [Theory]
    [InlineData("MARTHA", "MARHTA", 0.944444, 0.961111)]
    [InlineData("DWAYNE", "DUANE", 0.822222, 0.84)]
    [InlineData("DIXON", "DICKSONX", 0.766667, 0.813333)]
    [InlineData("abc", "xyz", 0, 0)]
    [InlineData("", "", 1, 1)]
    [InlineData("a", "", 0, 0)]
    [InlineData("a", "a", 1, 1)]
    public void Jaro_And_JaroWinkler_KnownValues(string a, string b, double jaro, double jaroWinkler)
    {
        Assert.Equal(jaro, Jaro.Similarity(a, b), 5);
        Assert.Equal(jaroWinkler, JaroWinkler.Similarity(a, b), 5);
        Assert.Equal(1 - jaro, Jaro.Distance(a, b), 5);
        Assert.Equal(Jaro.Similarity(a, b), Jaro.Similarity(b, a));
    }

    // Textbook Jaro: greedy matching inside the window, then half the out-of-order matches.
    private static double ReferenceJaro(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0) return 1;
        if (a.Length == 0 || b.Length == 0) return 0;
        int window = Math.Max(0, Math.Max(a.Length, b.Length) / 2 - 1);
        var aFlags = new bool[a.Length];
        var bFlags = new bool[b.Length];
        int matches = 0;
        for (int i = 0; i < b.Length; i++)
            for (int j = Math.Max(0, i - window); j <= Math.Min(a.Length - 1, i + window); j++)
                if (!aFlags[j] && a[j] == b[i]) { aFlags[j] = bFlags[i] = true; matches++; break; }
        if (matches == 0) return 0;
        int k = 0, outOfOrder = 0;
        for (int i = 0; i < b.Length; i++)
        {
            if (!bFlags[i]) continue;
            while (!aFlags[k]) k++;
            if (a[k] != b[i]) outOfOrder++;
            k++;
        }
        int t = outOfOrder / 2;
        return (matches / (double)a.Length + matches / (double)b.Length + (matches - (double)t) / matches) / 3.0;
    }

    private static string RandomString(Random random, int maxLength, int alphabet) =>
        new(Enumerable.Range(0, random.Next(maxLength + 1))
            .Select(_ => random.Next(10) == 0 ? (char)(0x400 + random.Next(alphabet)) : (char)('a' + random.Next(alphabet))).ToArray());

    [Fact]
    public void Jaro_MatchesReference_ForWordAndScanPaths_AndHonoursCutoffs()
    {
        var random = new Random(53);
        for (int i = 0; i < 6000; i++)
        {
            int alphabet = new[] { 2, 4, 8, 26 }[random.Next(4)];
            int max = new[] { 6, 40, 70, 200, 1500 }[random.Next(5)];
            string a = RandomString(random, max, alphabet);
            string b = random.Next(2) == 0 ? RandomString(random, max, alphabet) : Mutate(random, a);
            double expected = ReferenceJaro(a, b);
            double word = Jaro.SimilarityCore(a.AsSpan(), b.AsSpan(), 0);
            double scan = Jaro.SimilarityCore(a.AsSpan(), b.AsSpan(), 0, forceScan: true);
            Assert.Equal(expected, word, 12);
            Assert.Equal(word, scan);
            Assert.Equal(word, Jaro.Similarity<int>(a.Select(c => (int)c).ToArray(), b.Select(c => (int)c).ToArray()));

            double jw = JaroWinkler.Similarity(a, b);
            foreach (double c in new[] { NextDown(word), word, NextUp(word), 0.5, 0.9 })
            {
                Assert.Equal(word >= c ? word : 0, Jaro.Similarity(a, b, c));
                Assert.Equal(1 - word <= c ? 1 - word : 1, Jaro.Distance(a, b, c));
            }
            foreach (double c in new[] { NextDown(jw), jw, NextUp(jw), 0.75, 0.95 })
                Assert.Equal(jw >= c ? jw : 0, JaroWinkler.Similarity(a, b, scoreCutoff: c));
        }
    }

    [Fact]
    public void CachedJaro_And_JaroWinkler_EqualStatic_AcrossManyValues()
    {
        var random = new Random(61);
        for (int q = 0; q < 300; q++)
        {
            int alphabet = new[] { 2, 4, 8, 26 }[random.Next(4)];
            int max = new[] { 6, 40, 64, 70, 200, 1500 }[random.Next(6)];
            string source = RandomString(random, max, alphabet);
            double weight = new[] { 0.0, 0.1, 0.25 }[random.Next(3)];
            using var jaro = new Jaro(source);
            using var jaroWinkler = new JaroWinkler(source, weight);
            // One instance against many values: every match must start from fresh heads.
            for (int v = 0; v < 20; v++)
            {
                string value = random.Next(2) == 0
                    ? RandomString(random, new[] { 6, 64, 70, max }[random.Next(4)], alphabet)
                    : Mutate(random, source);
                double word = Jaro.Similarity(source, value);
                double jw = JaroWinkler.Similarity(source, value, weight);
                Assert.Equal(word, jaro.SimilarityWith(value));
                Assert.Equal(jw, jaroWinkler.SimilarityWith(value));
                Assert.Equal(Jaro.Distance(source, value), jaro.DistanceFrom(value));
                Assert.Equal(JaroWinkler.Distance(source, value, weight), jaroWinkler.DistanceFrom(value));
                foreach (double c in new[] { NextDown(word), word, NextUp(word), 0.5, 0.9 })
                {
                    Assert.Equal(Jaro.Similarity(source, value, c), jaro.SimilarityWith(value, c));
                    Assert.Equal(Jaro.Distance(source, value, c), jaro.DistanceFrom(value, c));
                }
                foreach (double c in new[] { NextDown(jw), jw, NextUp(jw), 0.75, 0.95 })
                    Assert.Equal(JaroWinkler.Similarity(source, value, weight, c), jaroWinkler.SimilarityWith(value, c));
            }
        }
    }

    [Fact]
    public void Jaro_ShortPatternLongText_UsesOneWord_AndMatchesReference()
    {
        var random = new Random(67);
        for (int i = 0; i < 3000; i++)
        {
            int alphabet = new[] { 2, 4, 26 }[random.Next(3)];
            string a = RandomString(random, 64, alphabet);
            string b = RandomString(random, 400, alphabet);
            if (random.Next(2) == 0) b = a + b;
            double expected = ReferenceJaro(a, b);
            Assert.Equal(expected, Jaro.Similarity(a, b), 12);
            Assert.Equal(Jaro.SimilarityCore(a.AsSpan(), b.AsSpan(), 0, forceScan: true), Jaro.Similarity(a, b));
            using var cached = new Jaro(a);
            Assert.Equal(Jaro.Similarity(a, b), cached.SimilarityWith(b));
        }
    }

    [Fact]
    public void Jaro_IsSymmetric_AgainstTheUnswappedScan()
    {
        // Greedy window matching gives the same score in both argument orders,
        // on every path. Small alphabets give many repeated characters.
        var random = new Random(71);
        for (int i = 0; i < 20000; i++)
        {
            int alphabet = new[] { 1, 2, 3, 4, 26 }[random.Next(5)];
            int maxA = new[] { 8, 64, 70, 300 }[random.Next(4)];
            int maxB = new[] { 8, 64, 70, 300 }[random.Next(4)];
            string a = new(Enumerable.Range(0, random.Next(maxA + 1)).Select(_ => (char)('a' + random.Next(alphabet))).ToArray());
            string b = random.Next(3) == 0 && a.Length > 0
                ? Mutate(random, a + a)
                : new(Enumerable.Range(0, random.Next(maxB + 1)).Select(_ => (char)('a' + random.Next(alphabet))).ToArray());
            double ab = Jaro.SimilarityCore(a.AsSpan(), b.AsSpan(), 0, forceScan: true);
            double ba = Jaro.SimilarityCore(b.AsSpan(), a.AsSpan(), 0, forceScan: true);
            Assert.Equal(ab, ba);
            Assert.Equal(ab, Jaro.Similarity(a, b));
            Assert.Equal(ab, Jaro.Similarity(b, a));
            Assert.Equal(JaroWinkler.Similarity(a, b), JaroWinkler.Similarity(b, a));
            using var cached = new Jaro(a);
            Assert.Equal(ab, cached.SimilarityWith(b));
        }
    }

    [Fact]
    public void CommonPrefixAndSuffix_MatchScalarLoops_AcrossVectorWidths()
    {
        var random = new Random(103);
        for (int i = 0; i < 20000; i++)
        {
            string core = new(Enumerable.Range(0, random.Next(0, 150)).Select(_ => (char)('a' + random.Next(3))).ToArray());
            string a = RandomString(random, 40, 3) + core;
            string b = RandomString(random, 40, 3) + core;
            if (random.Next(2) == 0) { a = core + RandomString(random, 40, 3); b = core + RandomString(random, 40, 3); }
            int prefix = 0;
            while (prefix < Math.Min(a.Length, b.Length) && a[prefix] == b[prefix]) prefix++;
            int suffix = 0;
            while (suffix < Math.Min(a.Length, b.Length) && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix]) suffix++;
            Assert.Equal(prefix, Prefix.Similarity(a, b));
            Assert.Equal(suffix, Postfix.Similarity(a, b));
            Assert.Equal(suffix, Postfix.Similarity<int>(a.Select(c => (int)c).ToArray(), b.Select(c => (int)c).ToArray()));
            var x = a.AsSpan();
            var y = b.AsSpan();
            var (p, q) = Raffinert.FuzzySharp.Utils.SequenceUtils.TrimCommonAffix(ref x, ref y);
            Assert.Equal(prefix, p);
            int innerSuffix = 0;
            while (innerSuffix < Math.Min(a.Length, b.Length) - prefix && a[a.Length - 1 - innerSuffix] == b[b.Length - 1 - innerSuffix]) innerSuffix++;
            Assert.Equal(innerSuffix, q);
            Assert.Equal(a.Length - prefix - innerSuffix, x.Length);
        }
    }

    [Fact]
    public void Jaro_EarlyExits_KeepEveryScoreAtOrAboveTheCutoff()
    {
        // Positional filter and transposition limit: for cutoffs at, just below
        // and just above the score, and a grid, the result must equal the score
        // without a cutoff whenever it reaches the cutoff, and 0 otherwise.
        var random = new Random(107);
        var cutoffs = Enumerable.Range(1, 39).Select(k => k / 40.0).ToArray();
        for (int i = 0; i < 4000; i++)
        {
            int alphabet = new[] { 2, 4, 26 }[random.Next(3)];
            int max = new[] { 10, 64, 70, 300 }[random.Next(4)];
            string a = RandomString(random, max, alphabet);
            string b = random.Next(3) == 0 ? RandomString(random, max, alphabet) : Mutate(random, Mutate(random, a));
            double jaro = Jaro.Similarity(a, b);
            double weight = new[] { 0.1, 0.2, 0.25 }[random.Next(3)];
            double jw = JaroWinkler.Similarity(a, b, weight);
            using var cached = new Jaro(a);
            using var cachedJw = new JaroWinkler(a, weight);
            foreach (double c in cutoffs.Concat(new[] { NextDown(jaro), jaro, NextUp(jaro) }))
            {
                double expected = jaro >= c ? jaro : 0;
                Assert.Equal(expected, Jaro.Similarity(a, b, c));
                Assert.Equal(expected, cached.SimilarityWith(b, c));
            }
            foreach (double c in cutoffs.Concat(new[] { NextDown(jw), jw, NextUp(jw) }))
            {
                double expected = jw >= c ? jw : 0;
                Assert.Equal(expected, JaroWinkler.Similarity(a, b, weight, c));
                Assert.Equal(expected, cachedJw.SimilarityWith(b, c));
            }
        }
    }

    [Fact]
    public void JaroWinkler_FullBoost_AtCutoffOne_IsExactAndFinite()
    {
        // Prefix weight 0.25 with 4 common prefix elements gives a boost of 1;
        // the Jaro estimate for cutoff 1 used to be 0 / 0.
        Assert.Equal(1.0, Jaro.JaroLimits.EstimateJaroCutoff(1.0, 0.25 * 4) + 0.3, 12);
        var random = new Random(109);
        for (int i = 0; i < 2000; i++)
        {
            string tail = RandomString(random, 200, new[] { 2, 26 }[random.Next(2)]);
            string a = "abcd" + tail;
            string b = "abcd" + (random.Next(2) == 0 ? Mutate(random, tail) : RandomString(random, 200, 26));
            double jw = JaroWinkler.Similarity(a, b, 0.25);
            using var cached = new JaroWinkler(a, 0.25);
            foreach (double c in new[] { 1.0, NextDown(1.0), jw, NextUp(jw) })
            {
                Assert.Equal(jw >= c ? jw : 0, JaroWinkler.Similarity(a, b, 0.25, c));
                Assert.Equal(jw >= c ? jw : 0, cached.SimilarityWith(b, c));
            }
        }
    }

    [Fact]
    public void JaroDistances_WithCutoff_MatchTheUncutDistance()
    {
        var random = new Random(113);
        var grid = Enumerable.Range(-1, 43).Select(k => k / 40.0).ToArray();
        for (int i = 0; i < 3000; i++)
        {
            int alphabet = new[] { 2, 4, 26 }[random.Next(3)];
            int max = new[] { 10, 64, 70, 300 }[random.Next(4)];
            string a = RandomString(random, max, alphabet);
            string b = random.Next(3) == 0 ? RandomString(random, max, alphabet) : Mutate(random, a);
            double weight = new[] { 0.1, 0.25 }[random.Next(2)];
            double d = Jaro.Distance(a, b);
            double dw = JaroWinkler.Distance(a, b, weight);
            using var cached = new Jaro(a);
            using var cachedW = new JaroWinkler(a, weight);
            foreach (double c in grid.Concat(new[] { NextDown(d), d, NextUp(d) }))
            {
                double expected = d <= c ? d : 1;
                Assert.Equal(expected, Jaro.Distance(a, b, c));
                Assert.Equal(expected, cached.DistanceFrom(b, c));
            }
            foreach (double c in grid.Concat(new[] { NextDown(dw), dw, NextUp(dw) }))
            {
                double expected = dw <= c ? dw : 1;
                Assert.Equal(expected, JaroWinkler.Distance(a, b, weight, c));
                Assert.Equal(expected, cachedW.DistanceFrom(b, c));
            }
        }
    }

    [Fact]
    public void CachedJaroWinkler_ValidatesPrefixWeight()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JaroWinkler("a", 0.3));
        Assert.Throws<ArgumentNullException>(() => new Jaro(null));
    }

    private static string Mutate(Random random, string value)
    {
        var chars = value.ToList();
        for (int e = random.Next(4); e > 0 && chars.Count > 1; e--)
        {
            int at = random.Next(chars.Count);
            if (random.Next(2) == 0) { (chars[at], chars[(at + 1) % chars.Count]) = (chars[(at + 1) % chars.Count], chars[at]); }
            else chars[at] = (char)('a' + random.Next(26));
        }
        return new string(chars.ToArray());
    }

    [Fact]
    public void JaroWinkler_ExactCutoff_MustPreserveScore()
    {
        // Inverting the boost near prefix weight 1 used to overshoot the Jaro score.
        const double weight = 0.249999;
        var score = JaroWinkler.Similarity("abcde", "abcdf", weight);
        Assert.Equal(score, JaroWinkler.Similarity("abcde", "abcdf", weight, score));
    }

    [Fact]
    public void JaroWinkler_CutoffAtTheScore_KeepsIt_ForAllPrefixWeights()
    {
        var random = new Random(57);
        double[] weights = [0, 0.05, 0.1, 0.2, 0.24, 0.249999, 0.25];
        for (int i = 0; i < 6000; i++)
        {
            string a = RandomString(random, new[] { 6, 12, 40, 90 }[random.Next(4)], new[] { 2, 4, 26 }[random.Next(3)]);
            string b = random.Next(2) == 0 ? Mutate(random, a) : RandomString(random, 20, 4);
            double w = weights[random.Next(weights.Length)];
            double jw = JaroWinkler.Similarity(a, b, w);
            foreach (double c in new[] { NextDown(jw), jw, NextUp(jw) })
                Assert.Equal(jw >= c ? jw : 0, JaroWinkler.Similarity(a, b, w, c));
        }
    }

    [Fact]
    public void JaroWinkler_ValidatesPrefixWeight()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => JaroWinkler.Similarity("a", "b", prefixWeight: 0.3));
        Assert.Throws<ArgumentOutOfRangeException>(() => JaroWinkler.Similarity("a", "b", prefixWeight: -0.1));
        Assert.Equal(Jaro.Similarity("MARTHA", "MARHTA"), JaroWinkler.Similarity("MARTHA", "MARHTA", prefixWeight: 0));
    }

    [Fact]
    public void Hamming_Prefix_Postfix()
    {
        Assert.Equal(3, Hamming.Distance("karolin", "kathrin"));
        Assert.Equal(4, Hamming.Similarity("karolin", "kathrin"));
        Assert.Equal(3 / 7.0, Hamming.NormalizedDistance("karolin", "kathrin"));
        Assert.Equal(1 - 3 / 7.0, Hamming.NormalizedSimilarity("karolin", "kathrin"));
        Assert.Equal(2, Hamming.Distance("abc", "a"));
        Assert.Throws<ArgumentException>(() => Hamming.Distance("abc", "a", pad: false));
        Assert.Equal(0, Hamming.NormalizedDistance("", ""));
        Assert.Equal(3, Hamming.Distance("karolin", "kathrin", scoreCutoff: 2)); // above the cutoff: cutoff + 1
        Assert.Equal(3, Hamming.Distance("karolin", "kathrin", scoreCutoff: 3));
        Assert.Equal(0, Hamming.Similarity("karolin", "kathrin", scoreCutoff: 5));

        Assert.Equal(3, Prefix.Similarity("prefix", "prelude"));
        Assert.Equal(4, Prefix.Distance("prefix", "prelude"));
        Assert.Equal(4 / 7.0, Prefix.NormalizedDistance("prefix", "prelude"));
        Assert.Equal(6, Postfix.Similarity("walking", "talking"));
        Assert.Equal(1, Postfix.Distance("walking", "talking"));
        Assert.Equal(1.0, Postfix.NormalizedSimilarity("", ""));
        Assert.Equal(1, Prefix.NormalizedDistance("abc", "xbc", scoreCutoff: 0.5));
        Assert.Equal(2, Prefix.Similarity<int>(new[] { 1, 2, 3 }, new[] { 1, 2, 4 }));
    }

    [Fact]
    public void Hamming_VectorPaths_MatchNaiveCount()
    {
        var random = new Random(83);
        for (int n = 0; n < 4000; n++)
        {
            int len1 = random.Next(0, 140), len2 = random.Next(3) == 0 ? random.Next(0, 140) : len1;
            int alphabet = new[] { 2, 3, 26 }[random.Next(3)];
            string a = RandomString(random, len1, alphabet, exact: true);
            string b = random.Next(2) == 0 && len1 == len2 ? Mutate(random, a) : RandomString(random, len2, alphabet, exact: true);
            int naive = Math.Abs(a.Length - b.Length);
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) naive++;

            Assert.Equal(naive, Hamming.Distance(a, b));
            Assert.Equal(naive, Hamming.Distance<int>(a.Select(c => (int)c).ToArray(), b.Select(c => (int)c).ToArray()));
            Assert.Equal(Math.Max(a.Length, b.Length) - naive, Hamming.Similarity(a, b));
            foreach (int k in new[] { 0, naive - 1, naive, naive + 1, 1000 })
            {
                if (k < 0) continue;
                Assert.Equal(naive <= k ? naive : k + 1, Hamming.Distance(a, b, scoreCutoff: k));
            }
        }
    }

    private static string RandomString(Random random, int length, int alphabet, bool exact) =>
        new(Enumerable.Range(0, length)
            .Select(_ => random.Next(12) == 0 ? (char)(0x400 + random.Next(alphabet)) : (char)('a' + random.Next(alphabet))).ToArray());
}

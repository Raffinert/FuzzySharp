using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

public class TranspositionDistanceTests
{
    private static int ReferenceOsa(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    // Lowrance-Wagner (unrestricted Damerau-Levenshtein).
    private static int ReferenceDamerau(string a, string b)
    {
        int inf = a.Length + b.Length;
        var da = new Dictionary<char, int>();
        var d = new int[a.Length + 2, b.Length + 2];
        d[0, 0] = inf;
        for (int i = 0; i <= a.Length; i++) { d[i + 1, 0] = inf; d[i + 1, 1] = i; }
        for (int j = 0; j <= b.Length; j++) { d[0, j + 1] = inf; d[1, j + 1] = j; }
        for (int i = 1; i <= a.Length; i++)
        {
            int db = 0;
            for (int j = 1; j <= b.Length; j++)
            {
                int i1 = da.TryGetValue(b[j - 1], out int v) ? v : 0;
                int j1 = db;
                int cost = 1;
                if (a[i - 1] == b[j - 1]) { cost = 0; db = j; }
                d[i + 1, j + 1] = Math.Min(Math.Min(d[i, j] + cost, d[i + 1, j] + 1),
                    Math.Min(d[i, j + 1] + 1, d[i1, j1] + (i - i1 - 1) + 1 + (j - j1 - 1)));
            }
            da[a[i - 1]] = i;
        }
        return d[a.Length + 1, b.Length + 1];
    }

    private static string RandomString(Random random, int maxLength, int alphabet) =>
        new(Enumerable.Range(0, random.Next(maxLength + 1))
            .Select(_ => random.Next(12) == 0 ? (char)(0x400 + random.Next(alphabet)) : (char)('a' + random.Next(alphabet))).ToArray());

    private static string Mutate(Random random, string value)
    {
        var chars = value.ToList();
        for (int e = random.Next(1, 8); e > 0 && chars.Count > 2; e--)
        {
            int at = random.Next(chars.Count - 1);
            switch (random.Next(4))
            {
                case 0: (chars[at], chars[at + 1]) = (chars[at + 1], chars[at]); break;
                case 1: chars.RemoveAt(at); break;
                case 2: chars.Insert(at, (char)('a' + random.Next(5))); break;
                default: chars[at] = (char)('a' + random.Next(5)); break;
            }
        }
        return new string(chars.ToArray());
    }

    [Fact]
    public void Osa_And_Damerau_MatchReferences()
    {
        var random = new Random(59);
        for (int n = 0; n < 2500; n++)
        {
            int max = new[] { 5, 30, 64, 66, 140, 300 }[random.Next(6)];
            int alphabet = new[] { 2, 3, 5, 26 }[random.Next(4)];
            string a = RandomString(random, max, alphabet);
            string b = random.Next(2) == 0 ? Mutate(random, a) : RandomString(random, max, alphabet);

            int osa = ReferenceOsa(a, b);
            Assert.Equal(osa, OSA.Distance(a, b));
            Assert.Equal(osa, OSA.Distance(b, a));
            Assert.Equal(osa, OSA.Distance<int>(a.Select(c => (int)c).ToArray(), b.Select(c => (int)c).ToArray()));

            int dl = ReferenceDamerau(a, b);
            Assert.Equal(dl, DamerauLevenshtein.Distance(a, b));
            Assert.Equal(dl, DamerauLevenshtein.Distance(b, a));
            Assert.True(dl <= osa);

            int maximum = Math.Max(a.Length, b.Length);
            Assert.Equal(maximum - osa, OSA.Similarity(a, b));
            Assert.Equal(osa <= 3 ? osa : 4, OSA.Distance(a, b, scoreCutoff: 3));
            Assert.Equal(maximum == 0 ? 0 : dl / (double)maximum, DamerauLevenshtein.NormalizedDistance(a, b));
        }
    }

    [Theory]
    [InlineData("CA", "ABC", 3, 2)]
    [InlineData("ab", "ba", 1, 1)]
    [InlineData("", "abc", 3, 3)]
    [InlineData("kitten", "sitting", 3, 3)]
    public void KnownValues(string a, string b, int osa, int damerau)
    {
        Assert.Equal(osa, OSA.Distance(a, b));
        Assert.Equal(damerau, DamerauLevenshtein.Distance(a, b));
    }
}

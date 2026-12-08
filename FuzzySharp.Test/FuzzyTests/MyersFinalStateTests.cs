using System;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

public class MyersFinalStateTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(191)]
    [InlineData(192)]
    [InlineData(193)]
    [InlineData(257)]
    [InlineData(1025)]
    public void ExactDistanceMatchesIndependentDp(int length)
    {
        var random = new Random(7127 + length);
        foreach (string alphabet in new[] { "a", "ab", "abcdefghijklmnop", "\0aé漢я😀" })
        {
            string a = Generate(random, alphabet, length);
            using var cached = new Levenshtein(a);
            foreach (int n in new[] { 0, Math.Max(1, length / 2), length, length + 17 })
            {
                string b = Generate(random, alphabet + "$", n);
                int expected = Reference(a, b);
                Assert.Equal(expected, cached.DistanceFrom(b));
                Assert.Equal(expected, Levenshtein.Distance(a, b));
                Assert.Equal(expected, Levenshtein.Distance(b, a));
                Assert.Equal(expected, Levenshtein.Distance<int>(
                    Array.ConvertAll(a.ToCharArray(), c => (int)c),
                    Array.ConvertAll(b.ToCharArray(), c => (int)c)));
                foreach (int k in new[] { 0, 3, 31, Math.Max(0, expected - 1), expected, expected + 1 })
                    Assert.Equal(expected <= k ? expected : k + 1, Levenshtein.Distance(a, b, scoreCutoff: k));
            }
        }
    }

    private static string Generate(Random random, string alphabet, int length)
    {
        var chars = new char[length];
        for (int i = 0; i < chars.Length; i++) chars[i] = alphabet[random.Next(alphabet.Length)];
        return new string(chars);
    }

    private static int Reference(string a, string b)
    {
        var row = new int[a.Length + 1];
        for (int i = 0; i < row.Length; i++) row[i] = i;
        for (int j = 1; j <= b.Length; j++)
        {
            int diagonal = row[0];
            row[0] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int old = row[i];
                row[i] = Math.Min(diagonal + (a[i - 1] == b[j - 1] ? 0 : 1),
                    1 + Math.Min(row[i - 1], old));
                diagonal = old;
            }
        }
        return row[a.Length];
    }
}

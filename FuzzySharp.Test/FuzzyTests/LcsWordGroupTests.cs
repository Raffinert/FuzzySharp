using System;
using System.Linq;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

// Patterns of six or more words run the LCS in skewed SIMD lane groups of 4,
// 8 and 16 words, the last group possibly with idle lanes. Every word count up
// to 20 and the one-page (Cyrillic) and several-page non-Latin-1 tables are
// compared with the dynamic program, for similar and unrelated pairs.
public class LcsWordGroupTests
{
    private static readonly string[] Alphabets =
    {
        "abcdefghijklmnopqrstuvwxyz",
        "абвгґдеєжзиіїйклмнопрстуфхцчшщьюя", // one 256-symbol page
        "abґє漢字éΩ"                           // Latin-1 and two other pages
    };

    public static TheoryData<int> WordCounts()
    {
        var data = new TheoryData<int>();
        for (int words = 1; words <= 20; words++) data.Add(words);
        data.Add(63);
        data.Add(64);
        return data;
    }

    [Theory]
    [MemberData(nameof(WordCounts))]
    public void SimilarityMatchesDynamicProgramming(int words)
    {
        var random = new Random(6601 + words);
        foreach (string alphabet in Alphabets)
        foreach (int length in new[] { 64 * words - 63, 64 * words - 1, 64 * words })
        {
            if (length < 1) continue;
            string pattern = RandomText(random, alphabet, length);
            foreach (string text in new[]
                     {
                         RandomText(random, alphabet, length),
                         RandomText(random, alphabet + "zZ!", length + random.Next(0, 40)),
                         Edit(random, pattern, alphabet, edits: 1 + length / 50),
                         Edit(random, pattern, alphabet, edits: 1 + length / 10),
                         pattern
                     })
            {
                int expected = ReferenceLcs(pattern, text);
                Assert.Equal(expected, LongestCommonSubsequence.Similarity(pattern.AsSpan(), text.AsSpan()));
                Assert.Equal(expected, LongestCommonSubsequence.Similarity(text.AsSpan(), pattern.AsSpan()));
                Assert.Equal(expected, LongestCommonSubsequence.Similarity(pattern.AsSpan(), text.AsSpan(), scoreCutoff: expected));
                Assert.Equal(0, LongestCommonSubsequence.Similarity(pattern.AsSpan(), text.AsSpan(), scoreCutoff: expected + 1));
                Assert.Equal(pattern.Length + text.Length - 2 * expected, Indel.Distance(pattern.AsSpan(), text.AsSpan()));
                using var indel = new Indel(pattern);
                Assert.Equal(pattern.Length + text.Length - 2 * expected, indel.DistanceFrom(text));
                using var lcs = new LongestCommonSubsequence(pattern);
                Assert.Equal(Math.Max(pattern.Length, text.Length) - expected, lcs.DistanceFrom(text));
            }
        }
    }

    // Short texts against long patterns, on both sides of the length from
    // which lane groups run: their idle lanes at both ends of the text cover
    // more than the text itself.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(47)]
    [InlineData(48)]
    [InlineData(127)]
    [InlineData(128)]
    public void ShortTextsAgainstLongPatterns(int textLength)
    {
        var random = new Random(88 + textLength);
        foreach (string alphabet in Alphabets)
        foreach (int length in new[] { 200, 300, 520, 1030 })
        {
            string pattern = RandomText(random, alphabet, length);
            string text = RandomText(random, alphabet, textLength);
            int expected = ReferenceLcs(pattern, text);
            using var indel = new Indel(pattern);
            Assert.Equal(pattern.Length + text.Length - 2 * expected, indel.DistanceFrom(text));
            Assert.Equal(expected, LongestCommonSubsequence.Similarity(pattern.AsSpan(), text.AsSpan()));
        }
    }

    private static string Edit(Random random, string source, string alphabet, int edits)
    {
        var chars = source.ToList();
        for (int e = 0; e < edits && chars.Count > 0; e++)
        {
            int at = random.Next(chars.Count);
            switch (random.Next(3))
            {
                case 0: chars[at] = alphabet[random.Next(alphabet.Length)]; break;
                case 1: chars.RemoveAt(at); break;
                default: chars.Insert(at, alphabet[random.Next(alphabet.Length)]); break;
            }
        }
        return new string(chars.ToArray());
    }

    private static string RandomText(Random random, string alphabet, int length) =>
        new string(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());

    private static int ReferenceLcs(string a, string b)
    {
        var row = new int[b.Length + 1];
        foreach (char x in a)
        {
            int diagonal = 0;
            for (int j = 0; j < b.Length; j++)
            {
                int above = row[j + 1];
                row[j + 1] = x == b[j] ? diagonal + 1 : Math.Max(above, row[j]);
                diagonal = above;
            }
        }
        return row[b.Length];
    }
}

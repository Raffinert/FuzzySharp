using System;
using System.Linq;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

// Patterns of three or more words run either narrow bands first (similar
// pairs), a three-word register kernel, or skewed SIMD lane groups of 4, 8 and
// 16 words, the last group possibly with idle lanes. Every word count up to 20
// and the one-page (Cyrillic) and several-page non-Latin-1 tables are compared
// with the dynamic program, for similar and unrelated pairs.
public class LevenshteinWordGroupTests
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
    public void DistanceMatchesDynamicProgramming(int words)
    {
        var random = new Random(5501 + words);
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
                         Edit(random, pattern, alphabet, edits: 20)
                     })
            {
                int expected = ReferenceLevenshtein(pattern, text);
                Assert.Equal(expected, Levenshtein.Distance(pattern, text));
                Assert.Equal(expected, Levenshtein.Distance(text, pattern));
                using var instance = new Levenshtein(pattern);
                Assert.Equal(expected, instance.DistanceFrom(text));
            }
        }
    }

    // Short texts against long patterns and the reverse: the lane groups' idle
    // lanes at both ends of the text cover more than the text itself.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(15)]
    [InlineData(17)]
    public void ShortTextsAgainstLongPatterns(int textLength)
    {
        var random = new Random(77 + textLength);
        foreach (string alphabet in Alphabets)
        foreach (int length in new[] { 200, 300, 520, 1030 })
        {
            string pattern = RandomText(random, alphabet, length);
            string text = RandomText(random, alphabet, textLength);
            int expected = ReferenceLevenshtein(pattern, text);
            using var instance = new Levenshtein(pattern);
            Assert.Equal(expected, instance.DistanceFrom(text));
            Assert.Equal(expected, Levenshtein.Distance(pattern, text));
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

    private static int ReferenceLevenshtein(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        foreach (char x in a)
        {
            int diagonal = row[0]++;
            for (int j = 0; j < b.Length; j++)
            {
                int above = row[j + 1];
                row[j + 1] = Math.Min(Math.Min(above, row[j]) + 1, diagonal + (x == b[j] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }
}

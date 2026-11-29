using System;
using System.Linq;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using Raffinert.FuzzySharp.SimilarityRatio.Strategy.Generic;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

// Shortcuts that return before the full computation must give its exact result.
public class ShortcutTests
{
    private static readonly string[] Alphabets = { "abcd", "\0aÿ", "абвґ", "a漢Ω🙂" };

    // PartialRatio is 100 exactly when the shorter input occurs in the longer
    // one; the string entry point checks that ordinally before searching. The
    // generic span implementation has no such check and is the reference.
    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(200)]
    public void SubstringShortcutMatchesFullPartialRatio(int length)
    {
        var random = new Random(9100 + length);
        foreach (string alphabet in Alphabets)
        for (int sample = 0; sample < 40; sample++)
        {
            string Text(int count) => new string(Enumerable.Range(0, count)
                .Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            string a = Text(length);
            string padding = Text(random.Next(0, 3 * length + 2));
            int split = random.Next(padding.Length + 1);
            string b = (sample % 4) switch
            {
                0 => padding.Substring(0, split) + a + padding.Substring(split), // contained
                1 => a + padding,                                               // prefix
                2 => a,                                                         // equal
                _ => Text(length + padding.Length)                              // usually not contained
            };
            double expected = PartialRatioStrategy<char>.Calculate(a.AsSpan(), b.AsSpan());
            Assert.Equal(expected, Fuzz.PartialRatio(a, b));
            Assert.Equal(expected, Fuzz.PartialRatio(b, a));
            if (b.IndexOf(a, StringComparison.Ordinal) >= 0)
                Assert.Equal(100, expected);
        }
    }

    [Theory]
    [InlineData(null, null, 100)]
    [InlineData("", "", 100)]
    [InlineData("", "abc", 0)]
    [InlineData(null, "abc", 0)]
    [InlineData("abc", "", 0)]
    [InlineData("\0", "a\0b", 100)]
    public void SubstringShortcutKeepsEdgeSemantics(string a, string b, double expected)
    {
        Assert.Equal(expected, Fuzz.PartialRatio(a, b));
        Assert.Equal(expected, PartialRatioStrategy<char>.Calculate(a.AsSpan(), b.AsSpan()));
    }

    // Built in code: attribute metadata cannot carry a lone surrogate.
    [Fact]
    public void SubstringShortcutComparesUtf16UnitsOrdinally()
    {
        string high = ((char)0xD83D).ToString(), smiley = "🙂";
        Assert.Equal(100, Fuzz.PartialRatio(high, smiley));
        Assert.Equal(100, PartialRatioStrategy<char>.Calculate(high.AsSpan(), smiley.AsSpan()));
        string low = ((char)0xDE42).ToString();
        Assert.Equal(100, Fuzz.PartialRatio(low, "x" + smiley));
        Assert.Equal(PartialRatioStrategy<char>.Calculate("🙃".AsSpan(), ("ab" + smiley).AsSpan()),
            Fuzz.PartialRatio("🙃", "ab" + smiley));
    }

    // Cached weighted scoring skips token sort/set for two one-token inputs;
    // the stateless scorer computes the same score.
    [Theory]
    [InlineData(5, 5)]
    [InlineData(6, 9)]
    [InlineData(6, 13)]
    [InlineData(4, 40)]
    public void CachedWeightedSingleTokenShortcutMatchesStateless(int queryLength, int choiceLength)
    {
        var random = new Random(queryLength * 101 + choiceLength);
        string[] separators = { " ", "\t", " ", " " };
        foreach (string alphabet in Alphabets)
        for (int sample = 0; sample < 40; sample++)
        {
            string Text(int count) => new string(Enumerable.Range(0, count)
                .Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            string Words(int count) => random.Next(3) == 0
                ? Text(count / 2) + separators[random.Next(separators.Length)] + Text(count - count / 2)
                : Text(count);
            string query = Words(queryLength), choice = Words(choiceLength);
            using var cached = new CachedWeightedRatioScorer(query);
            Assert.Equal(Fuzz.WeightedRatio(query, choice), cached.Score(choice));
            using var reversed = new CachedWeightedRatioScorer(choice);
            Assert.Equal(Fuzz.WeightedRatio(choice, query), reversed.Score(query));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" \t")]
    public void CachedTokenSetEmptyQueryScoresZero(string query)
    {
        var scorer = new CachedTokenSetScorer(query);
        foreach (string choice in new[] { null, "", " ", "abc", "a b c" })
            Assert.Equal(0, scorer.Score(choice));
        Assert.Equal(new TokenSetScorer().Score(query, "abc"), scorer.Score("abc"));
    }
}

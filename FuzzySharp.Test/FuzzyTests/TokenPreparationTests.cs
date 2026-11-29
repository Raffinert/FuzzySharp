using System;
using System.Globalization;
using System.Linq;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

public class TokenPreparationTests
{
    [Theory]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(1024)]
    public void CombinedLengthBoundaryRetainsOriginalScores(int combinedLength)
    {
        string first = "alpha " + new string('x', 120);
        string second = "beta " + new string('y', combinedLength - first.Length - 5);
        var reference = new ReferenceTokenSet();
        Assert.Equal(reference.Score(first, second), Fuzz.TokenSetRatio(first, second));
        Assert.Equal(ReferenceWeighted(first, second, reference), Fuzz.WeightedRatio(first, second));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("uk-UA")]
    [InlineData("ja-JP")]
    public void PreparationPreservesWhitespaceCultureAndWeightedSemantics(string culture)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var random = new Random(314159);
            string[] words = { "a", "é", "e\u0301", "I", "ı", "я", "漢", "a\0b", "ab", "ß", "ss" };
            string[] spaces = { " ", "\t", "\u00a0", "\u2003", "\r\n" };
            string Text() => spaces[random.Next(spaces.Length)] + string.Join(spaces[random.Next(spaces.Length)],
                Enumerable.Range(0, random.Next(21)).Select(_ => words[random.Next(words.Length)])) + "  ";
            var reference = new ReferenceTokenSet();
            for (int i = 0; i < 200; i++)
            {
                string first = Text(), second = Text();
                Assert.Equal(reference.Score(first, second), Fuzz.TokenSetRatio(first, second));
                using var cachedSet = new CachedTokenSetScorer(first);
                Assert.Equal(reference.Score(first, second), cachedSet.Score(second));
                double weighted = ReferenceWeighted(first, second, reference);
                Assert.Equal(weighted, Fuzz.WeightedRatio(first, second));
                using var cachedWeighted = new CachedWeightedRatioScorer(first);
                Assert.Equal(weighted, cachedWeighted.Score(second));
            }
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    private static double ReferenceWeighted(string first, string second, ReferenceTokenSet tokenSet)
    {
        if (first.Length == 0 || second.Length == 0) return 0;
        double ratio = Fuzz.Ratio(first, second);
        double lengthRatio = (double)Math.Max(first.Length, second.Length) / Math.Min(first.Length, second.Length);
        if (lengthRatio < 1.5)
            return Math.Max(ratio, Math.Max(Fuzz.TokenSortRatio(first, second) * .95, tokenSet.Score(first, second) * .95));
        double scale = lengthRatio > 8 ? .6 : .9;
        return Math.Max(ratio, Math.Max(Fuzz.PartialRatio(first, second) * scale,
            Math.Max(Fuzz.TokenSortRatio(first, second) * .95 * scale, tokenSet.Score(first, second) * .95 * scale)));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("cs-CZ")]
    [InlineData("tr-TR")]
    public void ReorderedMultisetsPreserveCultureAndDuplicateSemantics(string culture)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var reference = new ReferenceTokenSet();
            foreach (string first in new[] { "red blue blue green red", "ch c d č ch", "ab a\0b I ı I", "é e\u0301 é" })
            {
                string second = string.Join("\t", first.Split(' ').Reverse());
                Assert.Equal(ReferenceWeighted(first, second, reference), Fuzz.WeightedRatio(first, second));
            }
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    private sealed class ReferenceTokenSet : TokenSetScorerBase
    {
        protected override Scorer Scorer => Fuzz.Ratio;
    }
}

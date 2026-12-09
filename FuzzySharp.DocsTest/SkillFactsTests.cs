using Raffinert.FuzzySharp.PreProcess;
using Raffinert.FuzzySharp.SimilarityRatio;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using Xunit;

namespace Raffinert.FuzzySharp.DocsTest;

/// <summary>Values and behaviour that SKILL.md and llms.txt state in prose or comments.</summary>
public class SkillFactsTests
{
    private static readonly string[] Teams = { "Atlanta Falcons", "New York Jets", "New York Giants", "Dallas Cowboys" };

    [Fact]
    public void ExtractOneDefaults()
    {
        var best = Process.ExtractOne("cowboys", Teams);
        Assert.Equal("Dallas Cowboys", best.Value);
        Assert.Equal(90, best.Score);
        Assert.Equal(3, best.Index);
    }

    [Fact]
    public void ExtractOneReturnsNullBelowCutoff() =>
        Assert.Null(Process.ExtractOne("zzzz", Teams, cutoff: 99));

    [Fact]
    public void FuzzComparesAsGivenProcessPreprocesses()
    {
        Assert.True(Fuzz.Ratio("new york mets", "NEW YORK METS") < 100);
        Assert.Equal(100, Fuzz.Ratio("new york mets", "NEW YORK METS", StringPreprocessor.Full));
        Assert.Equal(100, Process.ExtractOne("NEW YORK METS", new[] { "new york mets" }).Score);
        Assert.True(Process.ExtractOne("NEW YORK METS", new[] { "new york mets" }, StringPreprocessor.None).Score < 100);
    }

    [Theory]
    [InlineData("ABC-DEF", "abc def")]
    [InlineData("ABC---DEF", "abc   def")]
    [InlineData("  ABC  ", "abc")]
    [InlineData("   ", "")]
    public void FullPreprocessor(string input, string expected) =>
        Assert.Equal(expected, StringPreprocessor.Full(input));

    [Fact]
    public void ScoreCutoffReturnsZero() =>
        Assert.Equal(0, Fuzz.WeightedRatio("new york mets", "atlanta braves", scoreCutoff: 80));

    [Fact]
    public void CdistDefaultsHaveNoPreprocessing()
    {
        string[] queries = { "new york mets" };
        string[] choices = { "New York Mets" };
        Assert.True(Process.Cdist(queries, choices)[0, 0] < 100);
        Assert.Equal(100, Process.Cdist(queries, choices, processor: StringPreprocessor.Full)[0, 0]);
        Assert.Equal(
            Fuzz.Ratio("new york mets", "New York Mets"),
            Process.Cdist(queries, choices, scorer: ScorerCache.Get<DefaultRatioScorer>())[0, 0]);
    }

    [Fact]
    public void DistanceCutoffResults()
    {
        Assert.Equal(3, Levenshtein.Distance("kitten", "sitting"));
        Assert.Equal(2, Levenshtein.Distance("kitten", "sitting", scoreCutoff: 1)); // cutoff + 1, not the exact 3
        Assert.Equal(1, Jaro.Distance("a", "b", scoreCutoff: 0.2));
        Assert.Equal(0, Levenshtein.NormalizedSimilarity("kitten", "sitting", scoreCutoff: 0.9));
    }
}

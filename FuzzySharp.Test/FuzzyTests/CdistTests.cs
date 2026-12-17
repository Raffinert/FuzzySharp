using Raffinert.FuzzySharp.PreProcess;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using System;
using System.Linq;
using System.Threading;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

public class CdistTests
{
    private static string Text(Random random, int length)
    {
        var chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            int kind = random.Next(20);
            chars[i] = kind == 0 ? ' ' : kind == 1 ? (char)(0x430 + random.Next(4)) : kind == 2 ? (char)(0xE0 + random.Next(4)) : (char)('a' + random.Next(8));
        }
        return new string(chars);
    }

    private static (string[] Queries, string[] Choices) Data(int seed, int queries, int choices)
    {
        var random = new Random(seed);
        int[] lengths = [0, 1, 3, 15, 16, 17, 31, 32, 33, 63, 64, 65, 120];
        var q = Enumerable.Range(0, queries).Select(_ => Text(random, lengths[random.Next(lengths.Length)])).ToArray();
        var c = Enumerable.Range(0, choices).Select(_ => random.Next(3) == 0 && q.Length > 0
            ? q[random.Next(q.Length)] + Text(random, random.Next(3))
            : Text(random, random.Next(0, 90))).ToArray();
        return (q, c);
    }

    public static TheoryData<IRatioScorer> Scorers => new()
    {
        new DefaultRatioScorer(), new WeightedRatioScorer(), new PartialRatioScorer(), new TokenSetScorer()
    };

    [Theory]
    [MemberData(nameof(Scorers))]
    public void EveryCell_EqualsTheScorer(IRatioScorer scorer)
    {
        var (q, c) = Data(61, 45, 300);
        Func<string, string> identity = s => s;
        foreach (double cutoff in new[] { 0, 55.5 })
        foreach (int workers in new[] { 1, -1 })
        {
            var matrix = Process.Cdist(q, c, identity, scorer, cutoff, workers);
            Assert.Equal(q.Length, matrix.GetLength(0));
            Assert.Equal(c.Length, matrix.GetLength(1));
            for (int i = 0; i < q.Length; i++)
                for (int j = 0; j < c.Length; j++)
                    Assert.True(scorer.Score(q[i], c[j], cutoff) == matrix[i, j],
                        $"{scorer.GetType().Name} [{i},{j}] '{q[i]}' vs '{c[j]}': {matrix[i, j]} != {scorer.Score(q[i], c[j], cutoff)}");
        }
    }

    // Each width class packs two registers of queries per group: 64 one-byte,
    // 32 two-byte, 16 four-byte or 8 eight-byte lanes. Counts that fill both
    // registers, spill into a second group, or leave a lone query (scored as a
    // held row) must all give the scorer's cells.
    [Theory]
    [InlineData(5, 64)]
    [InlineData(5, 65)]
    [InlineData(12, 33)]
    [InlineData(12, 1)]
    [InlineData(25, 17)]
    [InlineData(50, 9)]
    [InlineData(64, 8)]
    public void WidthClassGroups_EqualTheScorer(int queryLength, int queryCount)
    {
        var random = new Random(queryLength * 1000 + queryCount);
        var q = Enumerable.Range(0, queryCount).Select(_ => Text(random, queryLength)).ToArray();
        // 4 * k + 3 choices leave a tail after the vector conversion.
        var c = Enumerable.Range(0, 259).Select(_ => Text(random, random.Next(0, 80))).ToArray();
        var scorer = new DefaultRatioScorer();
        foreach (double cutoff in new[] { 0, 40 })
        {
            var matrix = Process.Cdist(q, c, s => s, scorer, cutoff, 1);
            for (int i = 0; i < q.Length; i++)
                for (int j = 0; j < c.Length; j++)
                    Assert.True(scorer.Score(q[i], c[j], cutoff) == matrix[i, j],
                        $"[{i},{j}] '{q[i]}' vs '{c[j]}': {matrix[i, j]} != {scorer.Score(q[i], c[j], cutoff)}");
        }
    }

    [Fact]
    public void Defaults_AreRatioWithoutPreprocessing_AsInRapidFuzz()
    {
        var (q, c) = Data(67, 6, 40);
        q[0] = "New York Mets";
        c[0] = "new york mets";
        var matrix = Process.Cdist(q, c);
        for (int i = 0; i < q.Length; i++)
            for (int j = 0; j < c.Length; j++)
                Assert.Equal(Fuzz.Ratio(q[i], c[j]), matrix[i, j]);
        Assert.True(matrix[0, 0] < 100);
        Assert.Equal(100, Process.Cdist(q, c, StringPreprocessor.Full)[0, 0]);
    }

    [Fact]
    public void LargeParallelRun_MatchesSequential_AndValidatesArguments()
    {
        var (q, c) = Data(71, 40, 3000);
        var scorer = new DefaultRatioScorer();
        var sequential = Process.Cdist(q, c, StringPreprocessor.None, scorer);
        var parallel = Process.Cdist(q, c, StringPreprocessor.None, scorer, maxDegreeOfParallelism: -1);
        Assert.Equal(sequential.Cast<double>(), parallel.Cast<double>());

        Assert.Throws<ArgumentOutOfRangeException>(() => Process.Cdist(q, c, maxDegreeOfParallelism: 0));
        Assert.Throws<ArgumentNullException>(() => Process.Cdist(null, c));
        Assert.Empty(Process.Cdist(Array.Empty<string>(), c));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Process.Cdist(q, c, scorer: new WeightedRatioScorer(), maxDegreeOfParallelism: -1, cancellationToken: cts.Token));
    }

    private sealed class CancellingScorer(CancellationTokenSource source, int after) : ScorerBase
    {
        private int _calls;
        // RegressionTests creates every IRatioScorer through a parameterless constructor.
        public CancellingScorer() : this(new CancellationTokenSource(), int.MaxValue) { }
        public override double Score(string input1, string input2)
        {
            if (Interlocked.Increment(ref _calls) == after) source.Cancel();
            return 0;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Cancellation_StopsInsideTheChoiceLoop(int workers)
    {
        // One query against many choices: the token must be checked per choice, not per query.
        var choices = Enumerable.Range(0, 200_000).Select(i => "choice " + i).ToArray();
        using var cts = new CancellationTokenSource();
        var scorer = new CancellingScorer(cts, after: 1000);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            Process.Cdist(new[] { "query" }, choices, scorer: scorer, maxDegreeOfParallelism: workers, cancellationToken: cts.Token));
    }

    [Fact]
    public void Cancellation_InTheSimdPath()
    {
        var (q, _) = Data(73, 64, 0);
        var choices = Enumerable.Range(0, 300_000).Select(i => "choice " + i).ToArray();
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(20);
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            for (int i = 0; i < 50; i++)
                Process.Cdist(q, choices, cancellationToken: cts.Token);
        });
    }
}

#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Long strings with a score cutoff, where the minimum LCS or maximum
/// Levenshtein distance implied by the cutoff limits the bit-parallel kernel
/// to the Ukkonen band. Each invocation
/// runs ten queries; each query is a choice with a few word-level edits.
/// Run with -p:FuzzySharpPerformanceBaseline=... (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class BandedLcsBenchmarks
{
    private const int QueryCount = 10;
    private const int ChoiceCount = 100;

    private static readonly string[] Words = ("the quick brown fox jumps over lazy dog report summary contract invoice payment " +
        "customer account balance transfer order shipment delivery address street city country service support " +
        "request issue ticket priority status update review approve reject pending complete").Split(' ');

    [Params(300, 1000, 3000)]
    public int Length { get; set; }

    [Params("Ratio90", "ExtractOneRatio", "IndelDistance5Pct", "LevenshteinDistance5Pct", "LevenshteinNormSim90")]
    public string Operation { get; set; } = "";

    private string[] _choices = null!;
    private string[] _queries = null!;
    private readonly DefaultRatioScorer _ratio = new();
#if FUZZYSHARP_PERFORMANCE_BASELINE
    private readonly Baseline.SimilarityRatio.Scorer.StrategySensitive.DefaultRatioScorer _beforeRatio = new();
#endif

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(Length);
        _choices = Enumerable.Range(0, ChoiceCount).Select(_ => Text(random, Length)).ToArray();
        _queries = Enumerable.Range(0, QueryCount).Select(_ => Edit(random, _choices[random.Next(ChoiceCount)])).ToArray();
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Run() != RunBefore())
            throw new InvalidOperationException($"{Operation}: results differ from Before.");
#endif
    }

    [Benchmark(OperationsPerInvoke = QueryCount)]
    public string Latest() => Run();

    private string Run()
    {
        long sum = 0;
        string winners = "";
        foreach (var query in _queries)
        {
            switch (Operation)
            {
                case "Ratio90":
                    // The query against every choice: one close pair, the rest below the cutoff.
                    foreach (var choice in _choices)
                        sum += (long)(Fuzz.Ratio(query, choice, 90) * 1000);
                    break;
                case "ExtractOneRatio":
                    var best = Process.ExtractOne(query, _choices, s => s, _ratio);
                    winners += best.Index + ":" + best.Score + ",";
                    break;
                case "IndelDistance5Pct":
                    foreach (var choice in _choices)
                        sum += Indel.Distance(query.AsSpan(), choice.AsSpan(), scoreCutoff: query.Length / 20);
                    break;
                case "LevenshteinDistance5Pct":
                    foreach (var choice in _choices)
                        sum += Levenshtein.Distance(query, choice, scoreCutoff: query.Length / 20);
                    break;
                case "LevenshteinNormSim90":
                    foreach (var choice in _choices)
                        sum += (long)(Levenshtein.NormalizedSimilarity(query, choice, scoreCutoff: 0.9) * 1_000_000);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(Operation));
            }
        }
        return sum + "|" + winners;
    }

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true, OperationsPerInvoke = QueryCount)]
    public string Before() => RunBefore();

    private string RunBefore()
    {
        long sum = 0;
        string winners = "";
        foreach (var query in _queries)
        {
            switch (Operation)
            {
                case "Ratio90":
                    foreach (var choice in _choices)
                        sum += (long)(Baseline.Fuzz.Ratio(query, choice, 90) * 1000);
                    break;
                case "ExtractOneRatio":
                    var best = Baseline.Process.ExtractOne(query, _choices, s => s, _beforeRatio);
                    winners += best.Index + ":" + best.Score + ",";
                    break;
                case "IndelDistance5Pct":
                    foreach (var choice in _choices)
                        sum += Baseline.Indel.Distance(query.AsSpan(), choice.AsSpan(), scoreCutoff: query.Length / 20);
                    break;
                case "LevenshteinDistance5Pct":
                    foreach (var choice in _choices)
                        sum += Baseline.Levenshtein.Distance(query, choice, scoreCutoff: query.Length / 20);
                    break;
                case "LevenshteinNormSim90":
                    foreach (var choice in _choices)
                        sum += (long)(Baseline.Levenshtein.NormalizedSimilarity(query, choice, scoreCutoff: 0.9) * 1_000_000);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(Operation));
            }
        }
        return sum + "|" + winners;
    }
#endif

    private static string Text(Random random, int length)
    {
        var builder = new System.Text.StringBuilder(length + 16);
        while (builder.Length < length)
        {
            if (builder.Length > 0) builder.Append(' ');
            builder.Append(Words[random.Next(Words.Length)]);
        }
        return builder.ToString(0, length);
    }

    // Replaces, inserts or deletes about 2% of the words.
    private static string Edit(Random random, string text)
    {
        var words = text.Split(' ').ToList();
        int edits = Math.Max(1, words.Count / 50);
        for (int i = 0; i < edits; i++)
        {
            int at = random.Next(words.Count);
            switch (random.Next(3))
            {
                case 0: words[at] = Words[random.Next(Words.Length)]; break;
                case 1: words.Insert(at, Words[random.Next(Words.Length)]); break;
                default: if (words.Count > 1) words.RemoveAt(at); break;
            }
        }
        return string.Join(" ", words);
    }
}

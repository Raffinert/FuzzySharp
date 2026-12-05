#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Jaro-Winkler with a cutoff, as in a search: one query against 1,000
/// choices of the same length. A tenth of the choices are the query with a
/// few edits (above the cutoff), the rest are unrelated texts, which the
/// positional filter and the transposition limit can drop early. Run with
/// -p:FuzzySharpPerformanceBaseline=... (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class JaroCutoffBenchmarks
{
    private const int Choices = 1000;

    [Params(10, 40, 300)]
    public int Length { get; set; }

    [Params(0.8, 0.9)]
    public double Cutoff { get; set; }

    [Params("Static", "Cached")]
    public string Mode { get; set; } = "";

    private string _query = "";
    private string[] _choices = null!;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(Length);
        _query = Text(random, Length);
        _choices = new string[Choices];
        for (int i = 0; i < Choices; i++)
            _choices[i] = i % 10 == 0 ? Edit(random, _query) : Text(random, Length);
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Latest() != Before())
            throw new InvalidOperationException("Results differ from Before.");
#endif
    }

    private static string Text(Random random, int length) =>
        new(Enumerable.Range(0, length).Select(_ => random.Next(6) == 0 ? ' ' : (char)('a' + random.Next(26))).ToArray());

    private static string Edit(Random random, string text)
    {
        var chars = text.ToCharArray();
        for (int e = 0; e < Math.Max(1, text.Length / 20); e++)
            chars[random.Next(chars.Length)] = (char)('a' + random.Next(26));
        return new string(chars);
    }

    [Benchmark(OperationsPerInvoke = Choices)]
    public double Latest()
    {
        double sum = 0;
        if (Mode == "Static")
            foreach (var choice in _choices) sum += JaroWinkler.Similarity(_query, choice, scoreCutoff: Cutoff);
        else
        {
            using var scorer = new JaroWinkler(_query);
            foreach (var choice in _choices) sum += scorer.SimilarityWith(choice, Cutoff);
        }
        return sum;
    }

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true, OperationsPerInvoke = Choices)]
    public double Before()
    {
        double sum = 0;
        if (Mode == "Static")
            foreach (var choice in _choices) sum += Baseline.JaroWinkler.Similarity(_query, choice, scoreCutoff: Cutoff);
        else
        {
            using var scorer = new Baseline.JaroWinkler(_query);
            foreach (var choice in _choices) sum += scorer.SimilarityWith(choice, Cutoff);
        }
        return sum;
    }
#endif
}

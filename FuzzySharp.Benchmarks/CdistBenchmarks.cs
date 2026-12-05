#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;
using Raffinert.FuzzySharp.PreProcess;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// All-pairs scoring of 100 queries against 10,000 choices (multi-word names
/// of 5 to 40 characters). Latest is Process.Cdist on one thread; Before is
/// the fastest loop the previous build allows, one cached scorer per query.
/// Run with -p:FuzzySharpPerformanceBaseline=... (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class CdistBenchmarks
{
    private static readonly string[] Words = ("acme global systems group bank trust capital north south east west river " +
        "blue red green star city medical health foods market coffee motors auto parts energy power water data cloud").Split(' ');

    [Params("Ratio", "WRatio")]
    public string Scorer { get; set; } = "";

    private string[] _queries = null!;
    private string[] _choices = null!;
    private IRatioScorer _scorer = null!;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(7);
        _choices = Enumerable.Range(0, 10_000).Select(_ => Name(random)).ToArray();
        _queries = Enumerable.Range(0, 100).Select(_ => Name(random)).ToArray();
        _scorer = Scorer == "Ratio" ? new DefaultRatioScorer() : new WeightedRatioScorer();
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Checksum(Latest()) != Checksum(Before()))
            throw new InvalidOperationException($"{Scorer}: results differ from Before.");
#endif
    }

    private static string Name(Random random)
    {
        string name;
        do name = string.Join(" ", Enumerable.Range(0, random.Next(1, 5)).Select(_ => Words[random.Next(Words.Length)]));
        while (name.Length < 5 || name.Length > 40);
        return name;
    }

    private static double Checksum(double[,] matrix) => matrix.Cast<double>().Sum();

    [Benchmark]
    public double[,] Latest() => Process.Cdist(_queries, _choices, StringPreprocessor.None, _scorer);

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true)]
    public double[,] Before()
    {
        var result = new double[_queries.Length, _choices.Length];
        for (int i = 0; i < _queries.Length; i++)
        {
            using Baseline.SimilarityRatio.Scorer.ICachedRatioScorer cached = Scorer == "Ratio"
                ? new Baseline.SimilarityRatio.Scorer.StrategySensitive.CachedDefaultRatioScorer(_queries[i])
                : new Baseline.SimilarityRatio.Scorer.Composite.CachedWeightedRatioScorer(_queries[i]);
            for (int j = 0; j < _choices.Length; j++)
                result[i, j] = cached.Score(_choices[j]);
        }
        return result;
    }
#endif
}

#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Jaro and Jaro-Winkler on inputs longer than one 64-bit word, where 7.0
/// matches characters through a position index in O(m + n). Each invocation
/// scores 20 pairs: half are a text and a copy with 2% character edits, half
/// are two unrelated texts. Run with -p:FuzzySharpPerformanceBaseline=...
/// (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class JaroBenchmarks
{
    private const int Pairs = 20;

    [Params(100, 1000, 10000)]
    public int Length { get; set; }

    [Params("Jaro", "JaroWinkler")]
    public string Metric { get; set; } = "";

    private string[] _left = null!;
    private string[] _right = null!;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(Length);
        _left = new string[Pairs];
        _right = new string[Pairs];
        for (int i = 0; i < Pairs; i++)
        {
            _left[i] = Text(random, Length);
            _right[i] = i % 2 == 0 ? Edit(random, _left[i]) : Text(random, Length);
        }
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Latest() != Before())
            throw new InvalidOperationException($"{Metric}: results differ from Before.");
#endif
    }

    /// <summary>
    /// Writes the pairs of each length to dir/jaro_pairs_{length}.txt (two lines
    /// per pair) with the FuzzySharp sums, for RapidFuzzComparison/jaro_bench.cpp.
    /// </summary>
    public static void DumpPairs(string dir)
    {
        foreach (int length in new[] { 100, 1000, 10000 })
        {
            var benchmark = new JaroBenchmarks { Length = length, Metric = "Jaro" };
            benchmark.Setup();
            using var writer = new StreamWriter(Path.Combine(dir, $"jaro_pairs_{length}.txt"));
            double jaro = 0, jaroWinkler = 0;
            for (int i = 0; i < Pairs; i++)
            {
                writer.WriteLine(benchmark._left[i]);
                writer.WriteLine(benchmark._right[i]);
                jaro += Jaro.Similarity(benchmark._left[i], benchmark._right[i]);
                jaroWinkler += JaroWinkler.Similarity(benchmark._left[i], benchmark._right[i]);
            }
            Console.WriteLine($"{length} jaroSum={jaro:R} jwSum={jaroWinkler:R}");
        }
    }

    private static string Text(Random random, int length) =>
        new(Enumerable.Range(0, length).Select(_ => random.Next(6) == 0 ? ' ' : (char)('a' + random.Next(26))).ToArray());

    private static string Edit(Random random, string text)
    {
        var chars = text.ToCharArray();
        for (int e = 0; e < Math.Max(1, text.Length / 50); e++)
            chars[random.Next(chars.Length)] = (char)('a' + random.Next(26));
        return new string(chars);
    }

    [Benchmark(OperationsPerInvoke = Pairs)]
    public double Latest()
    {
        double sum = 0;
        for (int i = 0; i < Pairs; i++)
            sum += Metric == "Jaro" ? Jaro.Similarity(_left[i], _right[i]) : JaroWinkler.Similarity(_left[i], _right[i]);
        return sum;
    }

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true, OperationsPerInvoke = Pairs)]
    public double Before()
    {
        double sum = 0;
        for (int i = 0; i < Pairs; i++)
            sum += Metric == "Jaro" ? Baseline.Jaro.Similarity(_left[i], _right[i]) : Baseline.JaroWinkler.Similarity(_left[i], _right[i]);
        return sum;
    }
#endif
}

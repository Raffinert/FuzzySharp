#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Common prefix and suffix, which 7.0 compares 8 to 32 chars at a time on
/// .NET 8+. "Prefix" and "Postfix" are the metrics on pairs that differ in
/// one position in the middle (so the affix is half the length); "Ratio" is
/// Fuzz.Ratio on the same pairs, whose affix trimming uses the same helpers,
/// and "RatioShort" is Fuzz.Ratio on unrelated 10-char words, where the
/// pairs differ at both ends. Each invocation scores 20 pairs. Run with
/// -p:FuzzySharpPerformanceBaseline=... (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class AffixBenchmarks
{
    private const int Pairs = 20;

    [Params(16, 100, 1000)]
    public int Length { get; set; }

    [Params("Prefix", "Postfix", "Ratio", "RatioShort")]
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
            if (Metric == "RatioShort")
            {
                _left[i] = Text(random, 10);
                _right[i] = Text(random, 10);
                continue;
            }
            _left[i] = Text(random, Length);
            var chars = _left[i].ToCharArray();
            chars[Length / 2] = chars[Length / 2] == 'x' ? 'y' : 'x';
            _right[i] = new string(chars);
        }
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Latest() != Before())
            throw new InvalidOperationException("Results differ from Before.");
#endif
    }

    private static string Text(Random random, int length) =>
        new(Enumerable.Range(0, length).Select(_ => random.Next(6) == 0 ? ' ' : (char)('a' + random.Next(26))).ToArray());

    [Benchmark(OperationsPerInvoke = Pairs)]
    public double Latest()
    {
        double sum = 0;
        for (int i = 0; i < Pairs; i++)
            sum += Metric switch
            {
                "Prefix" => Prefix.Similarity(_left[i], _right[i]),
                "Postfix" => Postfix.Similarity(_left[i], _right[i]),
                _ => Fuzz.Ratio(_left[i], _right[i]),
            };
        return sum;
    }

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true, OperationsPerInvoke = Pairs)]
    public double Before()
    {
        double sum = 0;
        for (int i = 0; i < Pairs; i++)
            sum += Metric switch
            {
                "Prefix" => Baseline.Prefix.Similarity(_left[i], _right[i]),
                "Postfix" => Baseline.Postfix.Similarity(_left[i], _right[i]),
                _ => Baseline.Fuzz.Ratio(_left[i], _right[i]),
            };
        return sum;
    }
#endif
}

#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Hamming distance on equal-length texts with about 10% differing positions,
/// where 7.0 compares 32, 16 or 8 chars per step. Each invocation scores 20
/// pairs, without and with a cutoff of 1% of the length (which stops early).
/// Run with -p:FuzzySharpPerformanceBaseline=... (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class HammingBenchmarks
{
    private const int Pairs = 20;

    [Params(16, 100, 1000, 10000)]
    public int Length { get; set; }

    [Params(false, true)]
    public bool WithCutoff { get; set; }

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
            var chars = Enumerable.Range(0, Length).Select(_ => (char)('a' + random.Next(26))).ToArray();
            _left[i] = new string(chars);
            for (int j = 0; j < chars.Length; j++)
                if (random.Next(10) == 0) chars[j] = (char)('a' + random.Next(26));
            _right[i] = new string(chars);
        }
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Latest() != Before())
            throw new InvalidOperationException("Results differ from Before.");
#endif
    }

    [Benchmark(OperationsPerInvoke = Pairs)]
    public long Latest()
    {
        long sum = 0;
        int? cutoff = WithCutoff ? Length / 100 : null;
        for (int i = 0; i < Pairs; i++) sum += Hamming.Distance(_left[i], _right[i], scoreCutoff: cutoff);
        return sum;
    }

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true, OperationsPerInvoke = Pairs)]
    public long Before()
    {
        long sum = 0;
        int? cutoff = WithCutoff ? Length / 100 : null;
        for (int i = 0; i < Pairs; i++) sum += Baseline.Hamming.Distance(_left[i], _right[i], scoreCutoff: cutoff);
        return sum;
    }
#endif
}

#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Levenshtein distance with a small cutoff: k up to 3 runs mbleven (every
/// edit script within k), k up to 31 on texts longer than one word runs the
/// small band (2k + 1 cells in one 64-bit word). Each
/// invocation scores 20 pairs: half a text and a copy with about k/2 edits,
/// half two unrelated texts of equal length. Run with
/// -p:FuzzySharpPerformanceBaseline=... (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class LevenshteinCutoffBenchmarks
{
    private const int Pairs = 20;

    [Params(10, 100, 500, 3000)]
    public int Length { get; set; }

    [Params(1, 3, 5, 20)]
    public int Cutoff { get; set; }

    private string[] _left = null!;
    private string[] _right = null!;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(Length * 31 + Cutoff);
        _left = new string[Pairs];
        _right = new string[Pairs];
        for (int i = 0; i < Pairs; i++)
        {
            _left[i] = Text(random, Length);
            _right[i] = i % 2 == 0 ? Edit(random, _left[i], Math.Max(1, Cutoff / 2)) : Text(random, Length);
        }
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Latest() != Before())
            throw new InvalidOperationException("Results differ from Before.");
#endif
    }

    private static string Text(Random random, int length) =>
        new(Enumerable.Range(0, length).Select(_ => random.Next(6) == 0 ? ' ' : (char)('a' + random.Next(26))).ToArray());

    private static string Edit(Random random, string text, int edits)
    {
        var chars = text.ToList();
        for (int e = 0; e < edits; e++)
        {
            char c = (char)('a' + random.Next(26));
            switch (random.Next(3))
            {
                case 0: chars.Insert(random.Next(chars.Count + 1), c); break;
                case 1: chars.RemoveAt(random.Next(chars.Count)); break;
                default: chars[random.Next(chars.Count)] = c; break;
            }
        }
        return new string(chars.ToArray());
    }

    [Benchmark(OperationsPerInvoke = Pairs)]
    public long Latest()
    {
        long sum = 0;
        for (int i = 0; i < Pairs; i++)
            sum += Levenshtein.Distance(_left[i], _right[i], scoreCutoff: Cutoff);
        return sum;
    }

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true, OperationsPerInvoke = Pairs)]
    public long Before()
    {
        long sum = 0;
        for (int i = 0; i < Pairs; i++)
            sum += Baseline.Levenshtein.Distance(_left[i], _right[i], scoreCutoff: Cutoff);
        return sum;
    }
#endif
}

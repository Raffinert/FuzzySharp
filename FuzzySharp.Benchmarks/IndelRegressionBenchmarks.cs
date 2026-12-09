#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Indel-based scorers (Ratio, PartialRatio, Indel.Distance, WeightedRatio)
/// against the 7.0.0 alias build, because they share the mask table that the
/// Levenshtein work changed (non-Latin-1 storage, page index, table sizes).
/// "Mixed" draws from Latin, Cyrillic, Greek and CJK, so the non-Latin-1 keys
/// span several pages and the hashed lookup runs.
/// </summary>
[MemoryDiagnoser]
public class IndelRegressionBenchmarks
{
    [Params(16, 64, 100, 512, 4000)]
    public int Length { get; set; }

    [Params("ASCII", "Cyrillic", "Mixed")]
    public string Alphabet { get; set; } = "ASCII";

    private string _a = "", _b = "", _needle = "";

    [GlobalSetup]
    public void Setup()
    {
        string letters = Alphabet switch
        {
            "ASCII" => "abcdefghijklmnopqrstuvwxyz",
            "Cyrillic" => "абвгґдеєжзиіїйклмнопрстуфхцчшщьюя",
            _ => "abcdefghжзиклмнαβγδεζηθ你好世界中文字符",
        };
        var random = new Random(7000 + Length);
        char Letter() => letters[random.Next(letters.Length)];
        _a = new string(Enumerable.Range(0, Length).Select(_ => Letter()).ToArray());
        var b = new System.Text.StringBuilder(Length + 8);
        for (int i = 0; i < Length; i++)
        {
            if (random.Next(10) != 0) { b.Append(_a[i]); continue; }
            switch (random.Next(3))
            {
                case 0: b.Append(Letter()); break;
                case 1: break;
                default: b.Append(Letter()).Append(_a[i]); break;
            }
        }
        _b = b.ToString();
        _needle = _a.Substring(Length / 4, Length / 2);
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Ratio() != RatioBefore() || PartialRatio() != PartialRatioBefore()
            || Indel() != IndelBefore() || WeightedRatio() != WeightedRatioBefore())
            throw new InvalidOperationException("Score mismatch with the baseline");
#endif
    }

    [Benchmark] public double Ratio() => Fuzz.Ratio(_a, _b);
    [Benchmark] public double PartialRatio() => Fuzz.PartialRatio(_needle, _b);
    [Benchmark] public int Indel() => FuzzySharp.Indel.Distance(_a.AsSpan(), _b.AsSpan());
    [Benchmark] public double WeightedRatio() => Fuzz.WeightedRatio(_a, _b);
#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark] public double RatioBefore() => Baseline.Fuzz.Ratio(_a, _b);
    [Benchmark] public double PartialRatioBefore() => Baseline.Fuzz.PartialRatio(_needle, _b);
    [Benchmark] public int IndelBefore() => Baseline.Indel.Distance(_a.AsSpan(), _b.AsSpan());
    [Benchmark] public double WeightedRatioBefore() => Baseline.Fuzz.WeightedRatio(_a, _b);
#endif
}

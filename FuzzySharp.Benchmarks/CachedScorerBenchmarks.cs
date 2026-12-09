#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Cached scorers and instances built from one pattern, against 7.0.0:
/// "Create" builds a scorer, scores one choice and disposes it (allocation of
/// the pattern tables, page index and symbol buffer included); "Reuse" scores
/// with a scorer built once. "Mixed" spans several non-Latin-1 pages.
/// </summary>
[MemoryDiagnoser]
public class CachedScorerBenchmarks
{
    [Params(16, 100, 512)]
    public int Length { get; set; }

    [Params("ASCII", "Cyrillic", "Mixed")]
    public string Alphabet { get; set; } = "ASCII";

    private string _pattern = "", _choice = "";
    private CachedDefaultRatioScorer _ratio = null!;
    private Indel _indel = null!;
#if FUZZYSHARP_PERFORMANCE_BASELINE
    private Baseline.SimilarityRatio.Scorer.StrategySensitive.CachedDefaultRatioScorer _ratioBefore = null!;
    private Baseline.Indel _indelBefore = null!;
#endif

    [GlobalSetup]
    public void Setup()
    {
        string letters = Alphabet switch
        {
            "ASCII" => "abcdefghijklmnopqrstuvwxyz",
            "Cyrillic" => "абвгґдеєжзиіїйклмнопрстуфхцчшщьюя",
            _ => "abcdefghжзиклмнαβγδεζηθ你好世界中文字符",
        };
        var random = new Random(9100 + Length);
        char Letter() => letters[random.Next(letters.Length)];
        _pattern = new string(Enumerable.Range(0, Length).Select(_ => Letter()).ToArray());
        var choice = _pattern.ToCharArray();
        for (int i = 0; i < choice.Length; i += 10) choice[i] = Letter();
        _choice = new string(choice);
        _ratio = new CachedDefaultRatioScorer(_pattern);
        _indel = new Indel(_pattern);
#if FUZZYSHARP_PERFORMANCE_BASELINE
        _ratioBefore = new Baseline.SimilarityRatio.Scorer.StrategySensitive.CachedDefaultRatioScorer(_pattern);
        _indelBefore = new Baseline.Indel(_pattern);
        if (RatioReuse() != RatioReuseBefore() || IndelReuse() != IndelReuseBefore())
            throw new InvalidOperationException("Score mismatch with the baseline");
#endif
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _ratio.Dispose();
        _indel.Dispose();
#if FUZZYSHARP_PERFORMANCE_BASELINE
        _ratioBefore.Dispose();
        _indelBefore.Dispose();
#endif
    }

    [Benchmark]
    public double RatioCreate()
    {
        using var scorer = new CachedDefaultRatioScorer(_pattern);
        return scorer.Score(_choice);
    }

    [Benchmark] public double RatioReuse() => _ratio.Score(_choice);

    [Benchmark]
    public int IndelCreate()
    {
        using var indel = new Indel(_pattern);
        return indel.DistanceFrom(_choice);
    }

    [Benchmark] public int IndelReuse() => _indel.DistanceFrom(_choice);

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark]
    public double RatioCreateBefore()
    {
        using var scorer = new Baseline.SimilarityRatio.Scorer.StrategySensitive.CachedDefaultRatioScorer(_pattern);
        return scorer.Score(_choice);
    }

    [Benchmark] public double RatioReuseBefore() => _ratioBefore.Score(_choice);

    [Benchmark]
    public int IndelCreateBefore()
    {
        using var indel = new Baseline.Indel(_pattern);
        return indel.DistanceFrom(_choice);
    }

    [Benchmark] public int IndelReuseBefore() => _indelBefore.DistanceFrom(_choice);
#endif
}

#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using BeforeLibrary = baseline::Raffinert.FuzzySharp;
using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

// Multi-token inputs complement the mostly single-token synthetic Lodestar
// matrix. Before is the same pinned library assembly used by the A/B/C suite.
[MemoryDiagnoser]
public class TokenPreparationBenchmarks
{
    [Params("Overlap", "Subset", "Duplicates", "Fallback")]
    public string Scenario { get; set; } = "Overlap";

    [Params(false, true)] public bool Weighted { get; set; }
    private string _a = "", _b = "";

    [GlobalSetup]
    public void Setup()
    {
        (_a, _b) = Scenario switch
        {
            "Overlap" => ("new york mets home baseball game tickets", "new york yankees away baseball match tickets"),
            "Subset" => ("квитки на вечірній потяг київ львів", "потяг київ львів"),
            "Duplicates" => ("red blue blue green red yellow", "blue red green green purple"),
            _ => (string.Join(" ", Enumerable.Range(0, 24).Select(i => $"token{i}")),
                string.Join(" ", Enumerable.Range(8, 24).Select(i => $"token{i}")))
        };
        if (Raffinert() != Before()) throw new InvalidOperationException("Token preparation score changed");
    }

    [Benchmark]
    public double Raffinert() => Weighted ? Fuzz.WeightedRatio(_a, _b) : Fuzz.TokenSetRatio(_a, _b);

    [Benchmark(Baseline = true)]
    public double Before() => Weighted ? BeforeLibrary.Fuzz.WeightedRatio(_a, _b) : BeforeLibrary.Fuzz.TokenSetRatio(_a, _b);
}

[MemoryDiagnoser]
public class DistantWindowBenchmarks
{
    [Params(64, 65)] public int Length { get; set; }
    [Params(false, true)] public bool Unicode { get; set; }
    private string _needle = "", _text = "";

    [GlobalSetup]
    public void Setup()
    {
        _needle = new string(Enumerable.Range(Unicode ? 1024 : 33, Length).Select(i => (char)i).ToArray());
        string near = _needle[..(Length / 2)] + "\uffff" + _needle[(Length / 2 + 1)..];
        _text = new string('\0', 5000) + near + new string('\0', 5000);
        if (Raffinert() != Before()) throw new InvalidOperationException("Distant window score changed");
    }

    [Benchmark] public double Raffinert() => Fuzz.PartialRatio(_needle, _text);
    [Benchmark(Baseline = true)] public double Before() => BeforeLibrary.Fuzz.PartialRatio(_needle, _text);
}
#endif

#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Previous = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;
using LodestarLevenshtein = Lodestar.Text.Distances.Levenshtein;

namespace Raffinert.FuzzySharp.Benchmarks;

[MemoryDiagnoser]
public class LevenshteinKernelRegressionBenchmarks
{
    [Params(8, 16, 63, 64, 65, 128, 129, 257, 512, 1025)]
    public int Length { get; set; }

    [Params("ASCII", "Unicode", "Similar")]
    public string Scenario { get; set; } = "";

    [Params(false, true)]
    public bool Cached { get; set; }

    private string _first = "", _second = "";
    private Levenshtein _current = null!;
#if FUZZYSHARP_PERFORMANCE_BASELINE
    private Previous.Levenshtein _previous = null!;
#endif

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(1237 + Length);
        string alphabet = Scenario == "Unicode" ? "абвгґдеє漢字éΩ" : "abcdefghijklmnop";
        char[] a = new char[Length], b = new char[Length + 3];
        for (int i = 0; i < a.Length; i++) a[i] = alphabet[random.Next(alphabet.Length)];
        for (int i = 0; i < b.Length; i++)
            b[i] = Scenario == "Similar" && i < a.Length && i % 17 != 0
                ? a[i] : alphabet[random.Next(alphabet.Length)];

        // Avoid trimming away the intended pattern size.
        a[0] = a[a.Length - 1] = '#';
        b[0] = b[b.Length - 1] = '$';
        _first = new string(a);
        _second = new string(b);
        _current = new Levenshtein(_first);
#if FUZZYSHARP_PERFORMANCE_BASELINE
        _previous = new Previous.Levenshtein(_first);
#endif
        int expected = LodestarLevenshtein.Distance(_first, _second);
        if (Latest() != expected || Levenshtein.Distance(_second, _first) != expected)
            throw new InvalidOperationException("Candidate distance mismatch.");
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Before() != expected) throw new InvalidOperationException("Baseline distance mismatch.");
#endif
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _current.Dispose();
#if FUZZYSHARP_PERFORMANCE_BASELINE
        _previous.Dispose();
#endif
    }

    [Benchmark]
    public int Latest() => Cached ? _current.DistanceFrom(_second) : Levenshtein.Distance(_first, _second);

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true)]
    public int Before() => Cached ? _previous.DistanceFrom(_second) : Previous.Levenshtein.Distance(_first, _second);
#endif
}

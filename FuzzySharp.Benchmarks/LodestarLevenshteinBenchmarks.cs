#if LODESTAR_COMPARISON
#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using BeforeLevenshtein = baseline::Raffinert.FuzzySharp.Levenshtein;
#endif
using BenchmarkDotNet.Attributes;
using RivalLevenshtein = Lodestar.Text.Distances.Levenshtein;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Single-pair Levenshtein distance against Lodestar.Text's static API, by
/// length, alphabet and similarity. "Near" changes about one symbol in twenty
/// at spread-out positions, so trimming the common affix removes little;
/// "Random" pairs two independent strings of the same length.
/// </summary>
[MemoryDiagnoser]
public class LodestarLevenshteinBenchmarks
{
    [Params(16, 64, 100, 256, 1000, 4000)]
    public int Length { get; set; }

    [Params("ASCII", "Cyrillic")]
    public string Alphabet { get; set; } = "ASCII";

    [Params("Near", "Random")]
    public string Kind { get; set; } = "Near";

    private string _a = "", _b = "";

    public static (string First, string Second) Inputs(int length, string alphabet, string kind)
    {
        string letters = alphabet == "ASCII"
            ? "abcdefghijklmnopqrstuvwxyz"
            : "абвгґдеєжзиіїйклмнопрстуфхцчшщьюя";
        var random = new Random(4242 + length);
        char Letter() => letters[random.Next(letters.Length)];
        string first = new(Enumerable.Range(0, length).Select(_ => Letter()).ToArray());
        if (kind == "Random")
            return (first, new string(Enumerable.Range(0, length).Select(_ => Letter()).ToArray()));

        var second = new System.Text.StringBuilder(length + 8);
        for (int i = 0; i < length; i++)
        {
            // Keep both ends so the affix trim cannot shortcut the pair.
            if (i == 0 || i == length - 1 || random.Next(20) != 0) { second.Append(first[i]); continue; }
            switch (random.Next(3))
            {
                case 0: second.Append(Letter()); break;              // substitution
                case 1: break;                                        // deletion
                default: second.Append(Letter()).Append(first[i]); break; // insertion
            }
        }
        // A different first and last symbol, so no affix is common.
        second[0] = first[0] == letters[0] ? letters[1] : letters[0];
        return (first, second.ToString());
    }

    [GlobalSetup]
    public void Setup()
    {
        (_a, _b) = Inputs(Length, Alphabet, Kind);
        int ours = Latest(), theirs = Lodestar();
        if (ours != theirs)
            throw new InvalidOperationException($"Distance mismatch: {ours} vs {theirs}");
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (ours != Before())
            throw new InvalidOperationException("Baseline distance mismatch");
#endif
    }

    [Benchmark] public int Latest() => Levenshtein.Distance(_a, _b);
    [Benchmark(Baseline = true)] public int Lodestar() => RivalLevenshtein.Distance(_a, _b);
#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark] public int Before() => BeforeLevenshtein.Distance(_a, _b);
#endif
}
#endif

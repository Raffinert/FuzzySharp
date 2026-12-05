#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Jaro with a query of up to 64 chars against 1,000 choices, static and
/// cached. Text "same" has choices as long as the query; "x10" has choices ten
/// times longer, which 7.0 now also matches with the single-word kernel.
/// "StaticReversed" passes the choice first. Making the shorter input the
/// pattern in that order (Jaro is symmetric) was measured and not kept: it
/// won 20% with a 10-char query and lost 5-15% with 40 and 64 chars. Half
/// the choices contain an edited copy of the query. Run with
/// -p:FuzzySharpPerformanceBaseline=... (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class ShortJaroBenchmarks
{
    private const int Choices = 1000;

    [Params(10, 40, 64)]
    public int Query { get; set; }

    [Params("same", "x10")]
    public string Text { get; set; } = "";

    [Params("Static", "Cached", "StaticReversed")]
    public string Mode { get; set; } = "";

    private string _query = "";
    private string[] _choices = null!;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(Query);
        _query = RandomText(random, Query);
        int length = Text == "same" ? Query : Query * 10;
        _choices = new string[Choices];
        for (int i = 0; i < Choices; i++)
        {
            string tail = RandomText(random, length);
            _choices[i] = i % 2 == 0 ? (Edit(random, _query) + tail).Substring(0, length) : tail;
        }
#if FUZZYSHARP_PERFORMANCE_BASELINE
        if (Latest() != Before())
            throw new InvalidOperationException("Results differ from Before.");
#endif
    }

    private static string RandomText(Random random, int length) =>
        new(Enumerable.Range(0, length).Select(_ => random.Next(6) == 0 ? ' ' : (char)('a' + random.Next(26))).ToArray());

    private static string Edit(Random random, string text)
    {
        var chars = text.ToCharArray();
        chars[random.Next(chars.Length)] = (char)('a' + random.Next(26));
        return new string(chars);
    }

    [Benchmark(OperationsPerInvoke = Choices)]
    public double Latest()
    {
        double sum = 0;
        if (Mode == "Static")
            foreach (var choice in _choices) sum += Jaro.Similarity(_query, choice);
        else if (Mode == "StaticReversed")
            foreach (var choice in _choices) sum += Jaro.Similarity(choice, _query);
        else
        {
            using var jaro = new Jaro(_query);
            foreach (var choice in _choices) sum += jaro.SimilarityWith(choice);
        }
        return sum;
    }

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true, OperationsPerInvoke = Choices)]
    public double Before()
    {
        double sum = 0;
        if (Mode == "Static")
            foreach (var choice in _choices) sum += Baseline.Jaro.Similarity(_query, choice);
        else if (Mode == "StaticReversed")
            foreach (var choice in _choices) sum += Baseline.Jaro.Similarity(choice, _query);
        else
        {
            using var jaro = new Baseline.Jaro(_query);
            foreach (var choice in _choices) sum += jaro.SimilarityWith(choice);
        }
        return sum;
    }
#endif
}

using BenchmarkDotNet.Attributes;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// One query against 10,000 choices: the static Jaro / Jaro-Winkler, which
/// index the query for every pair, against the cached instances, which index
/// it once (masks up to 64 chars, positions above). Half the choices are the
/// query with 2% character edits, half are unrelated texts. Both return the
/// same sums; the setup checks it.
/// </summary>
[MemoryDiagnoser]
public class CachedJaroBenchmarks
{
    private const int Choices = 10000;

    [Params(10, 40, 100, 1000)]
    public int Length { get; set; }

    [Params("Jaro", "JaroWinkler")]
    public string Metric { get; set; } = "";

    private string _query = "";
    private string[] _choices = null!;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(Length);
        _query = Text(random, Length);
        _choices = new string[Choices];
        for (int i = 0; i < Choices; i++)
            _choices[i] = i % 2 == 0 ? Edit(random, _query) : Text(random, Length);
        if (Static() != Cached())
            throw new InvalidOperationException($"{Metric}: cached results differ from static.");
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

    [Benchmark(Baseline = true)]
    public double Static()
    {
        double sum = 0;
        if (Metric == "Jaro")
            foreach (var choice in _choices) sum += Jaro.Similarity(_query, choice);
        else
            foreach (var choice in _choices) sum += JaroWinkler.Similarity(_query, choice);
        return sum;
    }

    [Benchmark]
    public double Cached()
    {
        double sum = 0;
        if (Metric == "Jaro")
        {
            using var jaro = new Jaro(_query);
            foreach (var choice in _choices) sum += jaro.SimilarityWith(choice);
        }
        else
        {
            using var jaroWinkler = new JaroWinkler(_query);
            foreach (var choice in _choices) sum += jaroWinkler.SimilarityWith(choice);
        }
        return sum;
    }
}

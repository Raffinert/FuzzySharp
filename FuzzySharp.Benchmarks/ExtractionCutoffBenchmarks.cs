#if FUZZYSHARP_PERFORMANCE_BASELINE
extern alias baseline;
using Baseline = baseline::Raffinert.FuzzySharp;
#endif
using BenchmarkDotNet.Attributes;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

namespace Raffinert.FuzzySharp.Benchmarks;

/// <summary>
/// Extraction over multi-word names, where the score bound (cutoff, current
/// best or lowest kept top-N score) lets the built-in scorers skip candidates.
/// Each invocation runs ten queries: odd ones are new names, even ones are
/// copies of a choice with two random single-character edits.
/// Run with -p:FuzzySharpPerformanceBaseline=... (see README) to add Before.
/// </summary>
[MemoryDiagnoser]
public class ExtractionCutoffBenchmarks
{
    private const int QueryCount = 10;

    private static readonly string[] Words = ("acme global systems solutions holdings group international bank trust capital partners " +
        "north south east west river valley mountain ocean blue red green golden silver star sun moon city county " +
        "medical health care dental pharmacy foods market grocery coffee tea bakery motors auto parts service repair " +
        "energy oil gas power electric water supply logistics transport freight air express digital software labs data " +
        "cloud network security consulting advisors legal law office insurance realty homes construction builders steel").Split(' ');

    [Params(1000, 20000)]
    public int Choices { get; set; }

    [Params("ExtractOne", "CachedExtractOne", "ExtractTop5", "ExtractAll80", "ExtractOneRatio")]
    public string Operation { get; set; } = "";

    private string[] _choices = null!;
    private string[] _queries = null!;
    private ProcessPipeline _cached;
    private readonly DefaultRatioScorer _ratio = new();
#if FUZZYSHARP_PERFORMANCE_BASELINE
    private Baseline.ProcessPipeline _beforeCached;
    private readonly Baseline.SimilarityRatio.Scorer.StrategySensitive.DefaultRatioScorer _beforeRatio = new();
#endif

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(Choices);
        _choices = Enumerable.Range(0, Choices).Select(_ => Name(random)).ToArray();
        _queries = Enumerable.Range(0, QueryCount)
            .Select(i => i % 2 == 0 ? Noise(random, _choices[random.Next(Choices)]) : Name(random))
            .ToArray();
        _cached = Process.Configure().Cached().Build();
#if FUZZYSHARP_PERFORMANCE_BASELINE
        _beforeCached = Baseline.Process.Configure().Cached().Build();
        if (Run() != RunBefore())
            throw new InvalidOperationException($"{Operation}: results differ from Before.");
#endif
    }

    [Benchmark(OperationsPerInvoke = QueryCount)]
    public string Latest() => Run();

    private string Run()
    {
        var parts = new List<string>(QueryCount);
        foreach (var query in _queries)
        {
            parts.Add(Operation switch
            {
                "ExtractOne" => Format(Process.ExtractOne(query, _choices)),
                "CachedExtractOne" => Format(_cached.ExtractOne(query, _choices)),
                "ExtractTop5" => string.Join(",", Process.ExtractTop(query, _choices, limit: 5).Select(Format)),
                "ExtractAll80" => Process.ExtractAll(query, _choices, cutoff: 80).Count().ToString(),
                "ExtractOneRatio" => Format(Process.ExtractOne(query, _choices, scorer: _ratio)),
                _ => throw new ArgumentOutOfRangeException(nameof(Operation))
            });
        }
        return string.Join("|", parts);
    }

    private static string Format(Extractor.ExtractedResult<string>? result) =>
        result == null ? "-" : $"{result.Index}:{result.Score:R}";

#if FUZZYSHARP_PERFORMANCE_BASELINE
    [Benchmark(Baseline = true, OperationsPerInvoke = QueryCount)]
    public string Before() => RunBefore();

    private string RunBefore()
    {
        var parts = new List<string>(QueryCount);
        foreach (var query in _queries)
        {
            parts.Add(Operation switch
            {
                "ExtractOne" => FormatBefore(Baseline.Process.ExtractOne(query, _choices)),
                "CachedExtractOne" => FormatBefore(_beforeCached.ExtractOne(query, _choices)),
                "ExtractTop5" => string.Join(",", Baseline.Process.ExtractTop(query, _choices, limit: 5).Select(FormatBefore)),
                "ExtractAll80" => Baseline.Process.ExtractAll(query, _choices, cutoff: 80).Count().ToString(),
                "ExtractOneRatio" => FormatBefore(Baseline.Process.ExtractOne(query, _choices, scorer: _beforeRatio)),
                _ => throw new ArgumentOutOfRangeException(nameof(Operation))
            });
        }
        return string.Join("|", parts);
    }

    private static string FormatBefore(Baseline.Extractor.ExtractedResult<string>? result) =>
        result == null ? "-" : $"{result.Index}:{result.Score:R}";
#endif

    private static string Name(Random random) =>
        string.Join(" ", Enumerable.Range(0, random.Next(2, 6)).Select(_ => Words[random.Next(Words.Length)]));

    private static string Noise(Random random, string value)
    {
        var chars = value.ToList();
        for (int edit = 0; edit < 2; edit++)
        {
            int position = random.Next(chars.Count);
            if (random.Next(2) == 0) chars.RemoveAt(position);
            else chars.Insert(position, (char)('a' + random.Next(26)));
        }
        return new string(chars.ToArray());
    }
}

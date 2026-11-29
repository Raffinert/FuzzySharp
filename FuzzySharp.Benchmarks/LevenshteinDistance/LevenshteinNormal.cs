using BenchmarkDotNet.Attributes;
using Raffinert.FuzzySharp.Benchmarks.Utils;
using FastLevenshtein = Fastenshtein.Levenshtein;
using FuzzLevenshtein = Raffinert.FuzzySharp.Levenshtein;
using FuzzLevenshteinClassic = FuzzySharp.Levenshtein;
using LodestarLevenshtein = Lodestar.Text.Distances.Levenshtein;
using QuickLevenshtein = Quickenshtein.Levenshtein;


namespace Raffinert.FuzzySharp.Benchmarks.LevenshteinDistance;

[MemoryDiagnoser]
public class LevenshteinNormal
{
    private string[] _words = null!;

    [GlobalSetup]
    public void SetUp()
    {
        _words = RandomWords.Create(20, 128);
        // Every compared library must agree on every pair before it is timed.
        foreach (string a in _words)
        foreach (string b in _words)
            if (LodestarLevenshtein.Distance(a, b) != FuzzLevenshtein.Distance(a, b))
                throw new InvalidOperationException("Lodestar Levenshtein distance differs");
    }

    [Benchmark(Baseline = true)]
    public void NaiveDp()
    {
        for (var i = 0; i < _words.Length; i++)
        {
            for (int j = 0; j < _words.Length; j++)
            {
                LevenshteinBaseline.GetDistance(_words[i], _words[j]);
            }
        }
    }

    [Benchmark]
    public void FuzzySharp()
    {
        for (var i = 0; i < _words.Length; i++)
        {
            for (int j = 0; j < _words.Length; j++)
            {
                FuzzLevenshteinClassic.EditDistance(_words[i], _words[j]);
            }
        }
    }

    [Benchmark]
    public void Fastenshtein()
    {
        for (var i = 0; i < _words.Length; i++)
        {
            var levenshtein = new FastLevenshtein(_words[i]);
            for (int j = 0; j < _words.Length; j++)
            {
                levenshtein.DistanceFrom(_words[j]);
            }
        }
    }

    [Benchmark]
    public void Quickenshtein()
    {
        for (var i = 0; i < _words.Length; i++)
        {
            for (int j = 0; j < _words.Length; j++)
            {
                QuickLevenshtein.GetDistance(_words[i], _words[j]);
            }
        }
    }

    // Lodestar.Text has no per-pattern instance API; each pair calls its static Distance.
    [Benchmark(Description = "Lodestar.Text")]
    public void Lodestar()
    {
        for (var i = 0; i < _words.Length; i++)
        {
            for (int j = 0; j < _words.Length; j++)
            {
                LodestarLevenshtein.Distance(_words[i], _words[j]);
            }
        }
    }

    // The static API, comparable with Lodestar.Text's static call per pair.
    [Benchmark(Description = "Raffinert.FuzzySharp (static)")]
    public void ThisLibraryStatic()
    {
        for (var i = 0; i < _words.Length; i++)
        {
            for (int j = 0; j < _words.Length; j++)
            {
                FuzzLevenshtein.Distance(_words[i], _words[j]);
            }
        }
    }
    [Benchmark(Description = "Raffinert.FuzzySharp")]
    public void ThisLibrary()
    {
        for (var i = 0; i < _words.Length; i++)
        {
            using var lev = new FuzzLevenshtein(_words[i]);
            for (int j = 0; j < _words.Length; j++)
            {
                lev.DistanceFrom(_words[j]);
            }
        }
    }
}
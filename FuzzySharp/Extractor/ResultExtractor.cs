using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
using Raffinert.FuzzySharp.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Raffinert.FuzzySharp.Extractor;

public static partial class ResultExtractor
{
    internal static void ValidateLimit(int limit)
    {
        if (limit < 0)
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit must be non-negative.");
    }

    // Fewer choices than this do not pay for building a cached scorer.
    private const int HoldQueryFrom = 3;

    /// <summary>
    /// A cached scorer for <paramref name="processedQuery"/> when
    /// <paramref name="scorer"/> is one of the built-in scorers that has one,
    /// so an extraction builds the query's pattern table (and, for weighted
    /// ratio, its sorted tokens) once instead of once per choice. Cached and
    /// stateless built-in scorers return the same scores. Null otherwise, or
    /// when the choices are known to be too few to pay for it.
    /// </summary>
    private static ICachedRatioScorer HoldQuery<T>(IRatioScorer scorer, string processedQuery, IEnumerable<T> choices)
    {
        if (choices is IReadOnlyCollection<T> { Count: < HoldQueryFrom } ||
            choices is ICollection<T> { Count: < HoldQueryFrom })
            return null;

        return scorer switch
        {
            DefaultRatioScorer => new CachedDefaultRatioScorer(processedQuery),
            WeightedRatioScorer => new CachedWeightedRatioScorer(processedQuery),
            _ => null
        };
    }

    private static ExtractedResult<T> ExtractOneCore<T>(
        IEnumerable<T> choices,
        Func<T, double, double> scoreSelector,
        double cutoff)
    {
        // A candidate must reach cutoff and beat the current best, so the
        // scorer may skip work for anything that cannot (see IRatioScorer.Score with a cutoff).
        var cutoffBound = ScoreCutoff.InclusiveBound(cutoff);
        var index = 0;
        var bestIndex = 0;
        var bestScore = 0.0;
        T bestValue = default;
        var hasBest = false;

        foreach (var choice in choices)
        {
            var score = scoreSelector(choice, hasBest ? bestScore : cutoffBound);
            if (score >= cutoff && (!hasBest || score > bestScore))
            {
                bestValue = choice;
                bestScore = score;
                bestIndex = index;
                hasBest = true;
            }

            index++;
        }

        if (!hasBest)
        {
            return null;
        }

        return new ExtractedResult<T>(bestValue, bestScore, bestIndex);
    }

    private static IEnumerable<ExtractedResult<T>> ExtractTopCore<T>(
        IEnumerable<T> choices,
        Func<T, double, double> scoreSelector,
        int limit,
        double cutoff)
    {
        ValidateLimit(limit);
        if (limit == 0)
            yield break;

        var cutoffBound = ScoreCutoff.InclusiveBound(cutoff);

        var comparer = ScoredCandidateComparer<T>.Instance;
        var heap = new MinHeap<ScoredCandidate<T>>(comparer);
        var index = 0;

        foreach (var choice in choices)
        {
            // A full heap admits only scores above its minimum.
            var bound = heap.Count < limit ? cutoffBound : Math.Max(heap.GetMin().Score, cutoffBound);
            var score = scoreSelector(choice, bound);
            if (score >= cutoff)
            {
                AddTopCandidate(heap, comparer, new ScoredCandidate<T>(choice, score, index), limit);
            }

            index++;
        }

        foreach (var result in CreateTopResults(heap))
        {
            yield return result;
        }
    }

    private static void AddTopCandidate<T>(
        MinHeap<ScoredCandidate<T>> heap,
        Comparer<ScoredCandidate<T>> comparer,
        ScoredCandidate<T> candidate,
        int limit)
    {
        if (heap.Count < limit)
        {
            heap.Add(candidate);
        }
        else if (comparer.Compare(candidate, heap.GetMin()) > 0)
        {
            heap.ExtractDominating();
            heap.Add(candidate);
        }
    }

    private static IEnumerable<ExtractedResult<T>> CreateTopResults<T>(MinHeap<ScoredCandidate<T>> heap)
    {
        var results = new ExtractedResult<T>[heap.Count];

        for (var i = results.Length - 1; i >= 0; i--)
        {
            var candidate = heap.ExtractDominating();
            results[i] = new ExtractedResult<T>(candidate.Value, candidate.Score, candidate.Index);
        }

        return results;
    }

    public static IEnumerable<ExtractedResult<T>> ExtractWithoutOrder<T>(string query, IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        int index = 0;
        processor ??= Process.DefaultStringProcessor;
        var processedQuery = processor(query);
        var cutoffBound = ScoreCutoff.InclusiveBound(cutoff);

        using var held = HoldQuery(scorer, processedQuery, choices);
        foreach (var choice in choices)
        {
            var processed = processor(extractor(choice));
            double score = held != null
                ? ScoreCutoff.Score(held, processed, cutoffBound)
                : ScoreCutoff.Score(scorer, processedQuery, processed, cutoffBound);
            if (score >= cutoff)
            {
                yield return new ExtractedResult<T>(choice, score, index);
            }
            index++;
        }
    }

    public static IEnumerable<ExtractedResult<string>> ExtractWithoutOrder(string query, IEnumerable<string> choices, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        int index = 0;
        processor ??= Process.DefaultStringProcessor;
        var processedQuery = processor(query);
        var cutoffBound = ScoreCutoff.InclusiveBound(cutoff);

        using var held = HoldQuery(scorer, processedQuery, choices);
        foreach (var choice in choices)
        {
            var processed = processor(choice);
            double score = held != null
                ? ScoreCutoff.Score(held, processed, cutoffBound)
                : ScoreCutoff.Score(scorer, processedQuery, processed, cutoffBound);
            if (score >= cutoff)
            {
                yield return new ExtractedResult<string>(choice, score, index);
            }
            index++;
        }
    }

    public static IEnumerable<ExtractedResult<T>> ExtractWithoutOrder<T>(T query, IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        var extracted = extractor(query);
        return ExtractWithoutOrder(extracted, choices, extractor, processor, scorer, cutoff);
    }

    public static ExtractedResult<T> ExtractOne<T>(T query, IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        processor ??= Process.DefaultStringProcessor;
        var processedQuery = processor(extractor(query));
        using var held = HoldQuery(scorer, processedQuery, choices);
        if (held != null)
            return ExtractOneCore(choices, (choice, bound) => ScoreCutoff.Score(held, processor(extractor(choice)), bound), cutoff);
        return ExtractOneCore(choices, (choice, bound) => ScoreCutoff.Score(scorer, processedQuery, processor(extractor(choice)), bound), cutoff);
    }

    public static ExtractedResult<string> ExtractOne(string query, IEnumerable<string> choices, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        processor ??= Process.DefaultStringProcessor;
        var processedQuery = processor(query);
        using var held = HoldQuery(scorer, processedQuery, choices);
        if (held != null)
            return ExtractOneCore(choices, (choice, bound) => ScoreCutoff.Score(held, processor(choice), bound), cutoff);
        return ExtractOneCore(choices, (choice, bound) => ScoreCutoff.Score(scorer, processedQuery, processor(choice), bound), cutoff);
    }

    public static ExtractedResult<T> ExtractOne<T>(string query, IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        processor ??= Process.DefaultStringProcessor;
        var processedQuery = processor(query);
        using var held = HoldQuery(scorer, processedQuery, choices);
        if (held != null)
            return ExtractOneCore(choices, (choice, bound) => ScoreCutoff.Score(held, processor(extractor(choice)), bound), cutoff);
        return ExtractOneCore(choices, (choice, bound) => ScoreCutoff.Score(scorer, processedQuery, processor(extractor(choice)), bound), cutoff);
    }

    public static IEnumerable<ExtractedResult<T>> ExtractSorted<T>(T query, IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        return ExtractWithoutOrder(query, choices, extractor, processor, scorer, cutoff).OrderByDescending(r => r.Score);
    }

    public static IEnumerable<ExtractedResult<string>> ExtractSorted(string query, IEnumerable<string> choices, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        return ExtractWithoutOrder(query, choices, processor, scorer, cutoff).OrderByDescending(r => r.Score);
    }

    public static IEnumerable<ExtractedResult<T>> ExtractSorted<T>(string query, IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, IRatioScorer scorer, double cutoff = 0)
    {
        return ExtractWithoutOrder(query, choices, extractor, processor, scorer, cutoff).OrderByDescending(r => r.Score);
    }

    public static IEnumerable<ExtractedResult<T>> ExtractTop<T>(T query, IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, IRatioScorer scorer, int limit, double cutoff = 0)
    {
        ValidateLimit(limit);
        if (limit == 0)
            return Enumerable.Empty<ExtractedResult<T>>();

        var extracted = extractor(query);
        return ExtractTop(extracted, choices, extractor, processor, scorer, limit, cutoff);
    }

    public static IEnumerable<ExtractedResult<string>> ExtractTop(string query, IEnumerable<string> choices, Func<string, string> processor, IRatioScorer scorer, int limit, double cutoff = 0)
    {
        ValidateLimit(limit);
        if (limit == 0)
            return Enumerable.Empty<ExtractedResult<string>>();

        processor ??= Process.DefaultStringProcessor;
        return ExtractTopIterator();

        IEnumerable<ExtractedResult<string>> ExtractTopIterator()
        {
            var processedQuery = processor(query);
            using var held = HoldQuery(scorer, processedQuery, choices);
            Func<string, double, double> score = held != null
                ? (choice, bound) => ScoreCutoff.Score(held, processor(choice), bound)
                : (choice, bound) => ScoreCutoff.Score(scorer, processedQuery, processor(choice), bound);
            foreach (var result in ExtractTopCore(choices, score, limit, cutoff))
            {
                yield return result;
            }
        }
    }

    public static IEnumerable<ExtractedResult<T>> ExtractTop<T>(string query, IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, IRatioScorer scorer, int limit, double cutoff = 0)
    {
        ValidateLimit(limit);
        if (limit == 0)
            return Enumerable.Empty<ExtractedResult<T>>();

        processor ??= Process.DefaultStringProcessor;
        return ExtractTopIterator();

        IEnumerable<ExtractedResult<T>> ExtractTopIterator()
        {
            var processedQuery = processor(query);
            using var held = HoldQuery(scorer, processedQuery, choices);
            Func<T, double, double> score = held != null
                ? (choice, bound) => ScoreCutoff.Score(held, processor(extractor(choice)), bound)
                : (choice, bound) => ScoreCutoff.Score(scorer, processedQuery, processor(extractor(choice)), bound);
            foreach (var result in ExtractTopCore(choices, score, limit, cutoff))
            {
                yield return result;
            }
        }
    }
}

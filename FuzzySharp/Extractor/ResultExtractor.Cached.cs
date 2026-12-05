using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Raffinert.FuzzySharp.Extractor;

public static partial class ResultExtractor
{
    public static class Cached
    {
        public static IEnumerable<ExtractedResult<T>> ExtractWithoutOrder<T>(IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, ICachedRatioScorer scorer, double cutoff = 0)
        {
            int index = 0;
            var cutoffBound = ScoreCutoff.InclusiveBound(cutoff);

            foreach (var choice in choices)
            {
                double score = ScoreCutoff.Score(scorer, processor(extractor(choice)), cutoffBound);
                if (score >= cutoff)
                {
                    yield return new ExtractedResult<T>(choice, score, index);
                }
                index++;
            }
        }

        public static IEnumerable<ExtractedResult<string>> ExtractWithoutOrder(IEnumerable<string> choices, Func<string, string> processor, ICachedRatioScorer scorer, double cutoff = 0)
        {
            int index = 0;
            var cutoffBound = ScoreCutoff.InclusiveBound(cutoff);

            foreach (var choice in choices)
            {
                double score = ScoreCutoff.Score(scorer, processor(choice), cutoffBound);
                if (score >= cutoff)
                {
                    yield return new ExtractedResult<string>(choice, score, index);
                }
                index++;
            }
        }

        public static ExtractedResult<T> ExtractOne<T>(IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, ICachedRatioScorer scorer, double cutoff = 0)
        {
            return ExtractOneCore(choices, (choice, bound) => ScoreCutoff.Score(scorer, processor(extractor(choice)), bound), cutoff);
        }

        public static ExtractedResult<string> ExtractOne(IEnumerable<string> choices, Func<string, string> processor, ICachedRatioScorer scorer, double cutoff = 0)
        {
            return ExtractOneCore(choices, (choice, bound) => ScoreCutoff.Score(scorer, processor(choice), bound), cutoff);
        }

        public static IEnumerable<ExtractedResult<T>> ExtractSorted<T>(IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, ICachedRatioScorer scorer, double cutoff = 0)
        {
            return ExtractWithoutOrder(choices, extractor, processor, scorer, cutoff).OrderByDescending(r => r.Score);
        }

        public static IEnumerable<ExtractedResult<string>> ExtractSorted(IEnumerable<string> choices, Func<string, string> processor, ICachedRatioScorer scorer, double cutoff = 0)
        {
            return ExtractWithoutOrder(choices, processor, scorer, cutoff).OrderByDescending(r => r.Score);
        }

        public static IEnumerable<ExtractedResult<T>> ExtractTop<T>(IEnumerable<T> choices, Func<T, string> extractor, Func<string, string> processor, ICachedRatioScorer scorer, int limit, double cutoff = 0)
        {
            ValidateLimit(limit);
            if (limit == 0)
                return Enumerable.Empty<ExtractedResult<T>>();

            return ExtractTopCore(choices, (choice, bound) => ScoreCutoff.Score(scorer, processor(extractor(choice)), bound), limit, cutoff);
        }

        public static IEnumerable<ExtractedResult<string>> ExtractTop(IEnumerable<string> choices, Func<string, string> processor, ICachedRatioScorer scorer, int limit, double cutoff = 0)
        {
            ValidateLimit(limit);
            if (limit == 0)
                return Enumerable.Empty<ExtractedResult<string>>();

            return ExtractTopCore(choices, (choice, bound) => ScoreCutoff.Score(scorer, processor(choice), bound), limit, cutoff);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
#if NET8_0_OR_GREATER
using System.Numerics;
using System.Runtime.Intrinsics;
#endif

namespace Raffinert.FuzzySharp.Extractor;

/// <summary>
/// All-pairs scoring of queries against choices. <c>Ratio</c> packs up to 16
/// short queries into the lanes of one SIMD register and runs the
/// bit-parallel LCS for all of them per choice character; <c>WeightedRatio</c>
/// and <c>Ratio</c> on longer queries reuse a cached scorer per query; other
/// scorers score every pair. Every cell equals <c>scorer.Score(query, choice, cutoff)</c>
/// on the processed strings.
/// </summary>
internal static class CdistExecutor
{
    internal static double[,] Run(IReadOnlyList<string> queries, IReadOnlyList<string> choices,
        Func<string, string> processor, IRatioScorer scorer, double cutoff, int maxDegreeOfParallelism,
        CancellationToken cancellationToken)
    {
        if (queries == null) throw new ArgumentNullException(nameof(queries));
        if (choices == null) throw new ArgumentNullException(nameof(choices));
        if (maxDegreeOfParallelism == 0 || maxDegreeOfParallelism < -1)
            throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism), maxDegreeOfParallelism,
                "Use -1 for all cores or a positive number of workers.");

        cancellationToken.ThrowIfCancellationRequested();
        var q = Preprocess(queries, processor, nameof(queries), cancellationToken);
        var c = Preprocess(choices, processor, nameof(choices), cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        var result = new double[q.Length, c.Length];
        if (q.Length == 0 || c.Length == 0) return result;

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            CancellationToken = cancellationToken
        };
        bool parallel = maxDegreeOfParallelism != 1;

        if (scorer is DefaultRatioScorer)
        {
            var remaining = new List<int>();
#if NET8_0_OR_GREATER
            if (Vector256.IsHardwareAccelerated)
                RatioSimd(q, c, cutoff, result, remaining, parallel, options);
            else
#endif
                for (int i = 0; i < q.Length; i++) remaining.Add(i);

            ForEachQuery(remaining, parallel, options, i =>
            {
                using var cached = new CachedDefaultRatioScorer(q[i]);
                for (int j = 0; j < c.Length; j++)
                {
                    if ((j & CheckMask) == 0) cancellationToken.ThrowIfCancellationRequested();
                    result[i, j] = cached.Score(c[j], cutoff);
                }
            });
            return result;
        }

        if (scorer is WeightedRatioScorer)
        {
            ForEachQuery(Indices(q.Length), parallel, options, i =>
            {
                using var cached = new CachedWeightedRatioScorer(q[i]);
                for (int j = 0; j < c.Length; j++)
                {
                    if ((j & CheckMask) == 0) cancellationToken.ThrowIfCancellationRequested();
                    result[i, j] = cached.Score(c[j], cutoff);
                }
            });
            return result;
        }

        ForEachQuery(Indices(q.Length), parallel, options, i =>
        {
            for (int j = 0; j < c.Length; j++)
            {
                if ((j & CheckMask) == 0) cancellationToken.ThrowIfCancellationRequested();
                result[i, j] = scorer.Score(q[i], c[j], cutoff);
            }
        });
        return result;
    }

    // The token is checked every 256 choices (and before each allocation).
    private const int CheckMask = 255;

    private static string[] Preprocess(IReadOnlyList<string> values, Func<string, string> processor, string name,
        CancellationToken cancellationToken)
    {
        var result = new string[values.Count];
        for (int i = 0; i < result.Length; i++)
        {
            if ((i & CheckMask) == 0) cancellationToken.ThrowIfCancellationRequested();
            result[i] = processor(values[i] ?? throw new ArgumentException("The list must not contain null.", name));
        }
        return result;
    }

    private static List<int> Indices(int count)
    {
        var list = new List<int>(count);
        for (int i = 0; i < count; i++) list.Add(i);
        return list;
    }

    private static void ForEachQuery(List<int> rows, bool parallel, ParallelOptions options, Action<int> body)
    {
        if (!parallel || rows.Count < 2)
        {
            foreach (int row in rows)
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                body(row);
            }
            return;
        }
        Parallel.ForEach(rows, options, body);
    }

#if NET8_0_OR_GREATER
    // Queries of up to 16, 32 or 64 characters go into 16-, 32- or 64-bit
    // lanes of a 256-bit vector; longer and empty queries go to "remaining"
    // (an empty query scores 0, which the result already holds).
    private static void RatioSimd(string[] q, string[] c, double cutoff, double[,] result,
        List<int> remaining, bool parallel, ParallelOptions options)
    {
        var by16 = new List<int>();
        var by32 = new List<int>();
        var by64 = new List<int>();
        for (int i = 0; i < q.Length; i++)
        {
            int len = q[i].Length;
            if (len == 0) continue;
            if (len <= 16) by16.Add(i);
            else if (len <= 32) by32.Add(i);
            else if (len <= 64) by64.Add(i);
            else remaining.Add(i);
        }

        // Groups are built a batch at a time, so mask tables (8 KB or more
        // each) for many queries are never all alive at once.
        var factories = new List<Func<ILaneGroup>>();
        AddGroups<ushort>(by16, q, factories);
        AddGroups<uint>(by32, q, factories);
        AddGroups<ulong>(by64, q, factories);

        var token = options.CancellationToken;
        for (int start = 0; start < factories.Count; start += GroupsPerBatch)
        {
            token.ThrowIfCancellationRequested();
            var batch = new ILaneGroup[Math.Min(GroupsPerBatch, factories.Count - start)];
            for (int g = 0; g < batch.Length; g++) batch[g] = factories[start + g]();

            // Ranges of choices; each range runs every group of the batch, so a
            // group's mask table stays in cache across its choices.
            if (!parallel || c.Length < 256)
            {
                foreach (var group in batch) group.Score(c, 0, c.Length, cutoff, result, token);
                continue;
            }

            Parallel.ForEach(Partitioner.Create(0, c.Length, Math.Max(64, c.Length / (4 * Environment.ProcessorCount))),
                options, range =>
                {
                    foreach (var group in batch) group.Score(c, range.Item1, range.Item2, cutoff, result, token);
                });
        }
    }

    private const int GroupsPerBatch = 64;

    private interface ILaneGroup
    {
        void Score(string[] choices, int from, int to, double cutoff, double[,] result, CancellationToken token);
    }

    private static void AddGroups<T>(List<int> rows, string[] q, List<Func<ILaneGroup>> factories)
        where T : unmanaged, IBinaryInteger<T>
    {
        int lanes = Vector256<T>.Count;
        for (int start = 0; start < rows.Count; start += lanes)
        {
            var groupRows = rows.GetRange(start, Math.Min(lanes, rows.Count - start));
            factories.Add(() => new LaneGroup<T>(q, groupRows));
        }
    }

    private sealed class LaneGroup<T> : ILaneGroup where T : unmanaged, IBinaryInteger<T>
    {
        private readonly int[] _rows;
        private readonly int[] _lengths;
        private readonly T[] _lengthMasks;
        // Latin-1 rows (256 * lanes), then one row per other character.
        private readonly T[] _masks;
        private readonly Dictionary<char, int> _otherRows;
        private readonly int _lanes = Vector256<T>.Count;

        internal LaneGroup(string[] q, List<int> rows)
        {
            _rows = rows.ToArray();
            _lengths = new int[_rows.Length];
            _lengthMasks = new T[_lanes];
            _otherRows = new Dictionary<char, int>();
            int bits = Vector256<T>.Count == 16 ? 16 : Vector256<T>.Count == 8 ? 32 : 64;
            // Characters above Latin-1 get rows after the 256 dense ones.
            for (int k = 0; k < _rows.Length; k++)
                foreach (char ch in q[_rows[k]])
                    if (ch > 255 && !_otherRows.ContainsKey(ch))
                        _otherRows.Add(ch, 256 + _otherRows.Count);
            var masks = new T[(256 + _otherRows.Count) * _lanes];
            for (int k = 0; k < _rows.Length; k++)
            {
                string query = q[_rows[k]];
                _lengths[k] = query.Length;
                _lengthMasks[k] = query.Length == bits ? T.AllBitsSet : (T.One << query.Length) - T.One;
                for (int i = 0; i < query.Length; i++)
                {
                    char ch = query[i];
                    int row = ch <= 255 ? ch : _otherRows[ch];
                    masks[row * _lanes + k] |= T.One << i;
                }
            }
            _masks = masks;
        }

        public void Score(string[] choices, int from, int to, double cutoff, double[,] result, CancellationToken token)
        {
            Span<T> lcsBits = stackalloc T[_lanes];
            T[] masks = _masks;
            for (int j = from; j < to; j++)
            {
                if ((j & CheckMask) == 0) token.ThrowIfCancellationRequested();
                string text = choices[j];
                if (text.Length == 0) continue;
                var s = Vector256<T>.AllBitsSet;
                foreach (char ch in text)
                {
                    int row;
                    if (ch <= 255) row = ch;
                    else if (!_otherRows.TryGetValue(ch, out row)) continue;
                    var m = Vector256.Create<T>(new ReadOnlySpan<T>(masks, row * _lanes, _lanes));
                    var u = s & m;
                    s = (s + u) | Vector256.AndNot(s, u);
                }
                (~s).CopyTo(lcsBits);
                for (int k = 0; k < _rows.Length; k++)
                {
                    int lcs = int.CreateTruncating(T.PopCount(lcsBits[k] & _lengthMasks[k]));
                    int maximum = _lengths[k] + text.Length;
                    // Same steps as DefaultRatioStrategy, so scores are bit-identical.
                    int distance = maximum - 2 * lcs;
                    double score = 100 * (1 - distance / (double)maximum);
                    result[_rows[k], j] = score >= cutoff ? score : 0;
                }
            }
        }
    }
#endif
}

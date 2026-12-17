using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;
#if NET8_0_OR_GREATER
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
#endif

namespace Raffinert.FuzzySharp.Extractor;

/// <summary>
/// All-pairs scoring of queries against choices. <c>Ratio</c> packs short
/// queries into the lanes of two SIMD registers and runs the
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
    // Queries of up to 8, 16, 32 or 64 characters go into 8-, 16-, 32- or
    // 64-bit lanes; longer and empty queries go to "remaining" (an empty query
    // scores 0, which the result already holds).
    private static void RatioSimd(string[] q, string[] c, double cutoff, double[,] result,
        List<int> remaining, bool parallel, ParallelOptions options)
    {
        var by8 = new List<int>();
        var by16 = new List<int>();
        var by32 = new List<int>();
        var by64 = new List<int>();
        for (int i = 0; i < q.Length; i++)
        {
            int len = q[i].Length;
            if (len == 0) continue;
            if (len <= 8) by8.Add(i);
            else if (len <= 16) by16.Add(i);
            else if (len <= 32) by32.Add(i);
            else if (len <= 64) by64.Add(i);
            else remaining.Add(i);
        }

        // Choice lengths as doubles, for turning a row of LCS counts into
        // ratios a vector at a time.
        var lengths = new double[c.Length];
        for (int j = 0; j < c.Length; j++) lengths[j] = c[j].Length;

        // Groups are built a batch at a time, so mask tables (16 KB each) for
        // many queries are never all alive at once.
        var factories = new List<Func<ILaneGroup>>();
        AddGroups<byte>(by8, q, factories, remaining);
        AddGroups<ushort>(by16, q, factories, remaining);
        AddGroups<uint>(by32, q, factories, remaining);
        AddGroups<ulong>(by64, q, factories, remaining);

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
                foreach (var group in batch) group.Score(c, lengths, 0, c.Length, cutoff, result, token);
                continue;
            }

            Parallel.ForEach(Partitioner.Create(0, c.Length, Math.Max(64, c.Length / (4 * Environment.ProcessorCount))),
                options, range =>
                {
                    foreach (var group in batch) group.Score(c, lengths, range.Item1, range.Item2, cutoff, result, token);
                });
        }
    }

    private const int GroupsPerBatch = 64;

    private interface ILaneGroup
    {
        void Score(string[] choices, double[] lengths, int from, int to, double cutoff, double[,] result,
            CancellationToken token);
    }

    // A lone query costs more packed than held, so a group of one is scored as
    // a held row instead.
    private static void AddGroups<T>(List<int> rows, string[] q, List<Func<ILaneGroup>> factories, List<int> remaining)
        where T : unmanaged, IBinaryInteger<T>
    {
        int width = 2 * Vector256<T>.Count;
        for (int start = 0; start < rows.Count; start += width)
        {
            var groupRows = rows.GetRange(start, Math.Min(width, rows.Count - start));
            if (groupRows.Count == 1)
            {
                remaining.Add(groupRows[0]);
                continue;
            }
            factories.Add(() => new LaneGroup<T>(q, groupRows));
        }
    }

    // Two registers of queries per pass: each step of the recurrence waits on
    // the one before, and a second, independent register fills that wait.
    private sealed class LaneGroup<T> : ILaneGroup where T : unmanaged, IBinaryInteger<T>
    {
        private static readonly int Lanes = Vector256<T>.Count;
        private readonly int[] _rows;
        private readonly int[] _lengths;
        private readonly T[] _lengthMasks;
        // Per character row, the masks of both registers side by side: Latin-1
        // rows (256), then one row per other character of these queries.
        private readonly T[] _masks;
        private readonly Dictionary<char, int> _otherRows;

        internal LaneGroup(string[] q, List<int> rows)
        {
            int width = 2 * Lanes;
            _rows = rows.ToArray();
            _lengths = new int[_rows.Length];
            _lengthMasks = new T[width];
            _otherRows = new Dictionary<char, int>();
            int bits = Unsafe.SizeOf<T>() * 8;
            for (int k = 0; k < _rows.Length; k++)
                foreach (char ch in q[_rows[k]])
                    if (ch > 255 && !_otherRows.ContainsKey(ch))
                        _otherRows.Add(ch, 256 + _otherRows.Count);
            var masks = new T[(256 + _otherRows.Count) * width];
            for (int k = 0; k < _rows.Length; k++)
            {
                string query = q[_rows[k]];
                _lengths[k] = query.Length;
                _lengthMasks[k] = query.Length == bits ? T.AllBitsSet : (T.One << query.Length) - T.One;
                for (int i = 0; i < query.Length; i++)
                {
                    char ch = query[i];
                    int row = ch <= 255 ? ch : _otherRows[ch];
                    masks[row * width + k] |= T.One << i;
                }
            }
            _masks = masks;
        }

        // LCS counts of a block of choices are gathered per lane in a buffer
        // that stays in cache, then each lane's row of the block is written to
        // the result contiguously; writing every lane's cell per choice strode
        // across the whole matrix.
        private const int Block = 64;

        public void Score(string[] choices, double[] lengths, int from, int to, double cutoff, double[,] result,
            CancellationToken token)
        {
            int width = 2 * Lanes;
            double[] buffer = ArrayPool<double>.Shared.Rent(width * Block);
            try
            {
                for (int start = from; start < to; start += Block)
                {
                    int end = Math.Min(to, start + Block);
                    ScanBlock(choices, start, end, buffer, token);
                    for (int k = 0; k < _rows.Length; k++)
                        Finish(new ReadOnlySpan<double>(buffer, k * Block, end - start),
                            MemoryMarshal.CreateSpan(ref result[_rows[k], start], end - start), _lengths[k],
                            lengths.AsSpan(start, end - start), cutoff);
                }
            }
            finally
            {
                ArrayPool<double>.Shared.Return(buffer);
            }
        }

        private void ScanBlock(string[] choices, int from, int to, double[] buffer, CancellationToken token)
        {
            int width = 2 * Lanes;
            Span<T> state = stackalloc T[width];
            // A row index is a Latin-1 unit or a row this group added, so the
            // table is read without a bounds check on every step.
            ref T table = ref MemoryMarshal.GetArrayDataReference(_masks);
            Dictionary<char, int> otherRows = _otherRows;
            bool hasOther = otherRows.Count != 0;
            for (int j = from; j < to; j++)
            {
                if ((j & CheckMask) == 0) token.ThrowIfCancellationRequested();
                string text = choices[j];
                if (text.Length == 0)
                {
                    for (int k = 0; k < _rows.Length; k++) buffer[k * Block + (j - from)] = 0;
                    continue;
                }
                var low = Vector256<T>.AllBitsSet;
                var high = Vector256<T>.AllBitsSet;
                foreach (char ch in text)
                {
                    int row;
                    if (ch <= 255) row = ch;
                    else if (!hasOther || !otherRows.TryGetValue(ch, out row)) continue;
                    ref T entry = ref Unsafe.Add(ref table, row * width);
                    var u0 = low & Vector256.LoadUnsafe(ref entry);
                    var u1 = high & Vector256.LoadUnsafe(ref entry, (nuint)Lanes);
                    low = (low + u0) | Vector256.AndNot(low, u0);
                    high = (high + u1) | Vector256.AndNot(high, u1);
                }
                low.CopyTo(state);
                high.CopyTo(state.Slice(Lanes));
                // The LCS alone; Finish turns each lane's counts into ratios.
                for (int k = 0; k < _rows.Length; k++)
                    buffer[k * Block + (j - from)] = int.CreateTruncating(T.PopCount(~state[k] & _lengthMasks[k]));
            }
        }
    }

    // Same steps as DefaultRatioStrategy, so scores are bit-identical: with m
    // and n exact in a double, total - 2 * lcs is the integer distance, and a
    // division in a vector lane rounds as it does alone. An empty choice keeps
    // lcs 0 and scores 100 * (1 - m / m) = 0.
    private static void Finish(ReadOnlySpan<double> lcsCounts, Span<double> row, int m, ReadOnlySpan<double> lengths, double cutoff)
    {
        var pattern = Vector256.Create((double)m);
        var two = Vector256.Create(2.0);
        var hundred = Vector256.Create(100.0);
        var threshold = Vector256.Create(cutoff);
        int width = Vector256<double>.Count;
        int i = 0;
        for (; i + width <= row.Length; i += width)
        {
            var total = pattern + Vector256.Create(lengths.Slice(i, width));
            var lcs = Vector256.Create(lcsCounts.Slice(i, width));
            var score = hundred * (Vector256<double>.One - (total - two * lcs) / total);
            Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(score, threshold), score, Vector256<double>.Zero)
                .CopyTo(row.Slice(i, width));
        }

        for (; i < row.Length; i++)
        {
            int maximum = m + (int)lengths[i];
            int distance = maximum - 2 * (int)lcsCounts[i];
            double score = 100 * (1 - distance / (double)maximum);
            row[i] = score >= cutoff ? score : 0;
        }
    }
#endif
}

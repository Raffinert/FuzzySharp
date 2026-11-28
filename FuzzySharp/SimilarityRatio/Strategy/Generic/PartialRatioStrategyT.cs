using Raffinert.FuzzySharp.Utils;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.SimilarityRatio.Strategy.Generic;

internal static class PartialRatioStrategy<T> where T : IEquatable<T>
{
    // For tiny patterns, a few direct comparisons cost less than another vector.
    private const int DirectEdgeScanMaxLength = 8;

    /// <summary>
    /// Searches for the optimal alignment of the shorter span in the longer span
    /// and returns the partial fuzz.ratio for that alignment, as a value in [0…100].
    /// </summary>
    public static double Calculate(ReadOnlySpan<T> input1, ReadOnlySpan<T> input2)
    {
        if (input1.IsEmpty || input2.IsEmpty)
            return input1.IsEmpty && input2.IsEmpty ? 100.0 : 0.0;

        var alignment = PartialRatioAlignment(input1, input2);

        return alignment.Score;
    }

    /// <summary>
    /// Searches for the optimal alignment of the shorter span in the longer span
    /// and returns a ScoreAlignment with a score in [0…100].
    /// </summary>
    internal static ScoreAlignment PartialRatioAlignment(
        ReadOnlySpan<T> shorter,
        ReadOnlySpan<T> longer,
        Processor<T> processor = null
    )
    {
        // 1) Optional preprocessing
        if (processor != null)
        {
            processor(ref shorter);
            processor(ref longer);
        }

        // 2) Handle both empty → perfect match
        if (shorter.IsEmpty && longer.IsEmpty)
        {
            return new ScoreAlignment(100.0, 0, 0, 0, 0);
        }

        // 3) Determine shorter/longer
        var swapped = SequenceUtils.SwapIfSourceIsLonger(ref shorter, ref longer);

        // 4) Call the core PartialRatioImpl
        var res = PartialRatioImpl(shorter, longer);

        // 5) If same-length inputs and not perfect, try the other direction
        if (res.Score < 100.0 && shorter.Length == longer.Length)
        {
            var res2 = PartialRatioImpl(longer, shorter, res.Score / 100.0);
            if (res2.Score > res.Score)
            {
                // swap src/dest
                res = new ScoreAlignment(
                    res2.Score,
                    SrcStart: res2.DestStart,
                    SrcEnd: res2.DestEnd,
                    DestStart: res2.SrcStart,
                    DestEnd: res2.SrcEnd
                );
            }
        }

        // 6) If we swapped at step 3, swap back the src/dest in the result
        if (swapped)
        {
            res = new ScoreAlignment(
                res.Score,
                SrcStart: res.DestStart,
                SrcEnd: res.DestEnd,
                DestStart: res.SrcStart,
                DestEnd: res.SrcEnd
            );
        }

        return res;
    }

    /// <summary>
    /// C# equivalent of rapidfuzz.distance._partial_ratio_impl
    /// Assumes s1.Length <= s2.Length.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ScoreAlignment PartialRatioImpl(
        ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2,
        double cutoff = 0.0
    )
    {
        int len1 = s1.Length, len2 = s2.Length;
        if (len1 > len2)
            throw new ArgumentException("Requires s1.Length <= s2.Length");

        using var patternMatchVector = PatternMatchVector.Create(s1);
        return PartialRatioImpl(patternMatchVector, s1, s2, cutoff);
    }

    /// <summary>
    /// C# equivalent of rapidfuzz.distance._partial_ratio_impl
    /// Assumes s1.Length <= s2.Length.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ScoreAlignment PartialRatioImpl(IPatternMatchVector<T> s1Vector,
        ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2,
        double cutoff = 0.0)
    {
        int len1 = s1Vector.Length, len2 = s2.Length;
        if (len1 > len2)
            throw new ArgumentException("Requires s1.Length <= s2.Length");

        // Initial best covers s2[0..len1)
        var res = new ScoreAlignment(0, 0, len1, 0, len1);

        if (len1 == 0 || len2 == 0)
            return res;

        // A full alphabet prepass is worthwhile for comparable lengths. On a
        // much longer text with a distant match it can cost more than pruning
        // the windows, so retain the original search for those inputs.
        if (len2 <= 8L * len1 && !ContainsAnyMatch(s1Vector, s2))
            return res;

        // Upper bounds for the LCS of any edge, derived from exact window
        // scores: every prefix of s2 shorter than len1 lies inside window 0,
        // and every suffix, without its last symbol, lies inside the last window.
        int prefixLcsBound = len1;
        int suffixLcsBound = len1;

        if (len2 > len1)
        {
            int maximum = len1 + len1;
            int windowCount = len2 - len1;
            int cutoffDist = (int)Math.Ceiling(maximum * (1.0 - cutoff));
            int bestDist = int.MaxValue;
            // Two breadth-first window levels of (first, second) pairs share one
            // queue. Windows of a level have disjoint interiors and width >= 1, so
            // a level holds fewer than windowCount pairs. Few windows: the queue
            // follows the scores in their rental (at most ~5 KB, one rent). Many
            // windows: a separate queue grows with the windows actually queued,
            // so a long text whose first windows settle the search stays small.
            // Locals are kept to a minimum here: one more and the JIT stops
            // inlining this method, losing the vector's exact type (~30 ns on
            // 8-unit patterns).
            int[] scores = ArrayPool<int>.Shared.Rent(
                windowCount <= SharedQueueMaxWindows ? 5 * windowCount : windowCount);
            int[] queueRental = null;

            Polyfill.ArrayFill(scores, int.MaxValue, 0, windowCount);

            try
            {
                Span<int> windows, newWindows;
                if (windowCount <= SharedQueueMaxWindows)
                {
                    windows = scores.AsSpan(windowCount, 2 * windowCount);
                    newWindows = scores.AsSpan(3 * windowCount, 2 * windowCount);
                }
                else
                {
                    queueRental = ArrayPool<int>.Shared.Rent(4 * InitialWindowPairs);
                    windows = queueRental.AsSpan(0, 2 * InitialWindowPairs);
                    newWindows = queueRental.AsSpan(2 * InitialWindowPairs, 2 * InitialWindowPairs);
                }
                windows[0] = 0;
                windows[1] = windowCount - 1;
                int windowsCount = 1;

                while (windowsCount > 0)
                {
                    // Each window splits into at most two, and a level holds
                    // fewer than windowCount pairs, so the next level fits in
                    // min(2 * windowsCount, windowCount) pairs. A shared queue
                    // already has windowCount pairs per level and never grows.
                    if (Math.Min(4 * windowsCount, 2 * windowCount) > newWindows.Length)
                    {
                        queueRental = GrowWindowQueue(windows.Slice(0, 2 * windowsCount),
                            newWindows.Length, windowCount, queueRental);
                        windows = queueRental.AsSpan(0, queueRental.Length / 4 * 2);
                        newWindows = queueRental.AsSpan(queueRental.Length / 4 * 2, queueRental.Length / 4 * 2);
                    }

                    int newWindowsCount = 0;
                    for (int w = 0; w < windowsCount; w++)
                    {
                        int first = windows[2 * w];
                        int second = windows[2 * w + 1];

                        if (scores[first] == int.MaxValue)
                        {
                            int dist = Indel.DistanceImpl(s1Vector, s2.Slice(first, len1));
                            scores[first] = dist;
                            if (dist < cutoffDist)
                            {
                                cutoffDist = bestDist = dist;
                                res.DestStart = first;
                                res.DestEnd = first + len1;
                                if (bestDist == 0)
                                {
                                    res.Score = 100.0;
                                    return res;
                                }
                            }
                        }

                        if (scores[second] == int.MaxValue)
                        {
                            int dist = Indel.DistanceImpl(s1Vector, s2.Slice(second, len1));
                            scores[second] = dist;
                            if (dist < cutoffDist)
                            {
                                cutoffDist = bestDist = dist;
                                res.DestStart = second;
                                res.DestEnd = second + len1;
                                if (bestDist == 0)
                                {
                                    res.Score = 100.0;
                                    return res;
                                }
                            }
                        }

                        int cellDiff = second - first;
                        if (cellDiff == 1)
                            continue;

                        int knownEdits = Math.Abs(scores[first] - scores[second]);
                        int maxScoreImprovement = ((cellDiff - knownEdits / 2) / 2) * 2;
                        int minScore = Math.Min(scores[first], scores[second]) - maxScoreImprovement;
                        if (minScore < cutoffDist)
                        {
                            int center = cellDiff / 2;
                            newWindows[2 * newWindowsCount] = first;
                            newWindows[2 * newWindowsCount + 1] = first + center;
                            newWindows[2 * newWindowsCount + 2] = first + center;
                            newWindows[2 * newWindowsCount + 3] = second;
                            newWindowsCount += 2;
                        }
                    }

                    if (newWindowsCount == 0)
                        break;

                    var swap = windows;
                    windows = newWindows;
                    newWindows = swap;
                    windowsCount = newWindowsCount;
                }

                if (bestDist != int.MaxValue)
                {
                    double score = 1.0 - (bestDist / (double)maximum);
                    if (score >= cutoff)
                    {
                        cutoff = res.Score = score;
                    }
                }

                // The first round always scores both outer windows exactly.
                prefixLcsBound = (maximum - scores[0]) / 2;
                suffixLcsBound = Math.Min(len1, (maximum - scores[windowCount - 1]) / 2 + 1);
            }
            finally
            {
                if (queueRental != null)
                    ArrayPool<int>.Shared.Return(queueRental);
                ArrayPool<int>.Shared.Return(scores);
            }
        }

        if (len1 <= DirectEdgeScanMaxLength)
            return ScanEdgesDirect(s1Vector, s2, cutoff, res);

        // Prefixes share the same LCS row: extend it once per character.
        // An edge is used only when it beats res.Score, so skip a scan whose
        // best possible score cannot.
        if (PartialRatioEdges.UpperBound(len1, len1 - 1, prefixLcsBound) > res.Score)
        {
            var prefix = ScanEdge(s1Vector, s2[..(len1 - 1)], reverse: false);
            if (prefix.Score > res.Score && prefix.Score >= cutoff)
            {
                res.Score = cutoff = prefix.Score;
                res.DestStart = 0;
                res.DestEnd = prefix.Length;
            }
        }

        // Reversing both sequences preserves LCS. Scan suffixes shortest-first,
        // retaining the longest on ties to preserve the original alignment order.
        var tail = s2[(len2 - len1)..];
        if (PartialRatioEdges.UpperBound(len1, len1, suffixLcsBound) <= res.Score
            || !ContainsAnyMatch(s1Vector, tail))
        {
            res.Score *= 100.0;
            return res;
        }

        (double Score, int Length) suffix;
        if (len1 <= 64)
        {
            // All forward work is complete. Reuse the owned vector for the
            // reversed suffix instead of allocating and populating another one.
            PatternMatchVector.ReverseSingleWord(s1Vector);
            suffix = ScanEdge(s1Vector, tail, reverse: true);
        }
        else
        {
            using var reversedVector = PatternMatchVector.CreateReversed(s1);
            suffix = ScanEdge(reversedVector, tail, reverse: true);
        }
        if (suffix.Score > res.Score && suffix.Score >= cutoff)
        {
            res.Score = suffix.Score;
            res.DestStart = len2 - suffix.Length;
            res.DestEnd = len2;
        }

        res.Score *= 100.0;

        return res;
    }

    // Pairs per level in the initial separate window queue (64 ints in all).
    private const int InitialWindowPairs = 16;

    // Up to this many windows the queue shares the scores rental (at most
    // ~5 KB): one rent instead of two on short texts.
    private const int SharedQueueMaxWindows = 256;

    /// <summary>
    /// Moves the current window level (its next level is still empty) into a
    /// queue whose two levels each hold at least the next level's possible
    /// pairs, doubling the previous level capacity. The caller lays the levels
    /// out by the rental's length, a multiple of four, so it needs no locals.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int[] GrowWindowQueue(ReadOnlySpan<int> windows, int levelLength, int windowCount, int[] oldRental)
    {
        int nextPairs = Math.Min(windows.Length, windowCount); // two per current window
        int pairs = Math.Max(nextPairs, Math.Min(levelLength, windowCount));
        int[] larger = ArrayPool<int>.Shared.Rent(checked(4 * pairs));
        windows.CopyTo(larger);
        if (oldRental != null)
            ArrayPool<int>.Shared.Return(oldRental);
        return larger;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContainsAnyMatch(IPatternMatchVector<T> vector, ReadOnlySpan<T> text)
    {
        foreach (var symbol in text)
            if (vector.ContainsKey(symbol))
                return true;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ScoreAlignment ScanEdgesDirect(IPatternMatchVector<T> vector,
        ReadOnlySpan<T> text, double cutoff, ScoreAlignment result)
    {
        for (int length = 1; length < vector.Length; length++)
        {
            if (!vector.ContainsKey(text[length - 1])) continue;
            double score = Indel.BlockNormalizedSimilarity(vector, text[..length]);
            if (score > result.Score && score >= cutoff)
            {
                result.Score = cutoff = score;
                result.DestStart = 0;
                result.DestEnd = length;
            }
        }

        // Longest suffix first, preserving the existing tie order.
        for (int start = text.Length - vector.Length; start < text.Length; start++)
        {
            if (!vector.ContainsKey(text[start])) continue;
            double score = Indel.BlockNormalizedSimilarity(vector, text[start..]);
            if (score > result.Score && score >= cutoff)
            {
                result.Score = score;
                result.DestStart = start;
                result.DestEnd = text.Length;
                if (score == 1.0) break;
            }
        }

        result.Score *= 100.0;
        return result;
    }

    // The state after k symbols also represents the LCS for the next
    // prefix after one additional bit-parallel update.
    private static (double Score, int Length) ScanEdge(
        IPatternMatchVector<T> vector, ReadOnlySpan<T> text, bool reverse)
    {
        int m = vector.Length;
        double best = 0;
        int bestLength = 0;
        if (m <= 64)
        {
            ulong state = m == 64 ? ulong.MaxValue : (1UL << m) - 1;
            for (int i = 0; i < text.Length; i++)
            {
                T symbol = text[reverse ? text.Length - i - 1 : i];
                ulong matches = vector.GetOrZero(symbol)[0];
                if (matches == 0)
                    continue; // An unmatched extension cannot improve the ratio.

                ulong u = state & matches;
                state = unchecked((state + u) | (state - u));
                OfferEdge(LongestCommonSubsequence.CountZeroBits(state, m), m, i + 1,
                    reverse, ref best, ref bestLength);
            }
            return (best, bestLength);
        }

        int blocks = vector.Blocks;
        var maskLookup = (IPatternMatchVectorImpl<T>)vector;
        ulong[] rented = blocks > 16 ? ArrayPool<ulong>.Shared.Rent(blocks) : null;
        Span<ulong> row = rented == null ? stackalloc ulong[blocks] : rented.AsSpan(0, blocks);
        try
        {
            row.Fill(ulong.MaxValue);
            int tail = m & 63;
            if (tail != 0)
                row[blocks - 1] = (1UL << tail) - 1;

            // Folded per instantiation: char inputs call the sealed vector directly.
            if (typeof(T) == typeof(char) && vector is PatternMatchVectorChar chars)
            {
                for (int i = 0; i < text.Length; i++)
                {
                    char symbol = PatternMatchVectorChar.At(text, reverse ? text.Length - i - 1 : i);
                    if (!chars.TryGetMask(symbol, out var matches))
                        continue;

                    LongestCommonSubsequence.AdvanceMultiWordRow(row, matches);
                    OfferEdge(LongestCommonSubsequence.CountZeroBits(row, m), m, i + 1,
                        reverse, ref best, ref bestLength);
                }
                return (best, bestLength);
            }

            for (int i = 0; i < text.Length; i++)
            {
                T symbol = text[reverse ? text.Length - i - 1 : i];
                if (!maskLookup.TryGetMask(symbol, out var matches))
                    continue;

                LongestCommonSubsequence.AdvanceMultiWordRow(row, matches);
                OfferEdge(LongestCommonSubsequence.CountZeroBits(row, m), m, i + 1,
                    reverse, ref best, ref bestLength);
            }
            return (best, bestLength);
        }
        finally
        {
            if (rented != null)
                ArrayPool<ulong>.Shared.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OfferEdge(int lcs, int patternLength, int length, bool preferLongest,
        ref double best, ref int bestLength)
    {
        int maximum = patternLength + length;
        // Same floating-point expression as BlockNormalizedSimilarity.
        double score = 1.0 - (maximum - 2 * lcs) / (double)maximum;
        if (score > best || (preferLongest && score == best && score > 0))
        {
            best = score;
            bestLength = length;
        }
    }

    internal record struct ScoreAlignment(double Score, int SrcStart, int SrcEnd, int DestStart, int DestEnd);
}

internal static class PartialRatioEdges
{
    /// <summary>
    /// Largest edge score for edge lengths 1..maxLength when every LCS is at
    /// most lcsBound. The real score peaks at length lcsBound, and correctly
    /// rounded division keeps the computed scores in that order.
    /// </summary>
    internal static double UpperBound(int patternLength, int maxLength, int lcsBound)
    {
        if (maxLength <= 0 || lcsBound <= 0)
            return 0;
        int length = Math.Min(lcsBound, maxLength);
        int maximum = patternLength + length;
        // Same floating-point expression as the edge scans.
        return 1.0 - (maximum - 2 * length) / (double)maximum;
    }
}

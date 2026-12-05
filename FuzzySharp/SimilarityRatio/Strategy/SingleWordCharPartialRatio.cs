using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using Raffinert.FuzzySharp.SimilarityRatio.Strategy.Generic;
using Raffinert.FuzzySharp.Utils;

namespace Raffinert.FuzzySharp.SimilarityRatio.Strategy;

// Score-only string path. The generic alignment implementation remains the
// authority for coordinates/ties and the fallback for patterns over 64 units.
// Stack buffers are written before they are read: mask tables are cleared by
// SingleWordCharPattern or EqualAsciiCore, keys are read only for non-zero
// masks, and match/pending entries are stored before use. Skipping the
// runtime's zero-fill avoids clearing ~2.3 KB of stack per call.
[SkipLocalsInit]
internal static class SingleWordCharPartialRatio
{
    // initialBest (a fraction in [0, 1)) is the score a window must beat; the
    // result is at least initialBest, and exact whenever it is above it.
    internal static double Calculate(ReadOnlySpan<char> first, ReadOnlySpan<char> second, double initialBest = 0)
    {
        if (first.IsEmpty || second.IsEmpty) return first.IsEmpty && second.IsEmpty ? 100 : 0;
        if (first.Length > second.Length) { var temp = first; first = second; second = temp; }
        if (first.Length == second.Length)
            return IsAscii(first) && IsAscii(second) ? EqualAscii(first, second, initialBest) : EqualUnicode(first, second, initialBest);
        Span<ulong> masks = stackalloc ulong[256];
        Span<char> keys = stackalloc char[128];
        double best = Core(first, second, initialBest, masks, keys);
        return best * 100;
    }

    private static double EqualUnicode(ReadOnlySpan<char> first, ReadOnlySpan<char> second, double initialBest)
    {
        Span<ulong> masks = stackalloc ulong[256];
        Span<char> keys = stackalloc char[128];
        Span<ulong> matches = stackalloc ulong[64];
        double best = EqualUnicodeCore(first, second, masks, keys, matches, initialBest);
        if (best < 1) best = EqualUnicodeCore(second, first, masks, keys, matches, best);
        return best * 100;
    }

    private static double EqualUnicodeCore(ReadOnlySpan<char> needle, ReadOnlySpan<char> text,
        Span<ulong> masks, Span<char> keys, Span<ulong> matches, double best)
    {
        var pattern = new SingleWordCharPattern(needle, masks, keys);
        // Resolve Unicode symbols once, reusing their masks for both edges.
        // ASCII retains its cheaper direct-index loop.
        for (int i = 0; i < text.Length; i++) matches[i] = pattern.Mask(text[i]);
        best = ScanProjected(matches.Slice(0, text.Length - 1), needle.Length, best, false);
        return ScanProjected(matches.Slice(0, text.Length), needle.Length, best, true);
    }

    private static double ScanProjected(ReadOnlySpan<ulong> matches, int m, double best, bool reverse)
    {
        ulong state = ulong.MaxValue;
        int minimumLength = (int)(best * m / (2 - best));
        for (int i = 0; i < matches.Length; i++)
        {
            ulong mask = matches[reverse ? matches.Length - i - 1 : i];
            if (mask == 0) continue;
            if (reverse) mask = Polyfill.ReverseBits(mask) >> (64 - m);
            state = SingleWordCharPattern.Advance(state, mask);
            if (i + 1 < minimumLength) continue;
            double score = Score(Polyfill.PopCount(~state), m, i + 1);
            if (score > best) best = score;
        }
        return best;
    }

    private static bool IsAscii(ReadOnlySpan<char> text)
    {
        foreach (char symbol in text) if (symbol >= 128) return false;
        return true;
    }

    // Equal lengths have no interior windows. Keep their ASCII row loop small:
    // there is no pattern object, pooled work queue, or per-symbol hash dispatch.
    private static double EqualAscii(ReadOnlySpan<char> first, ReadOnlySpan<char> second, double initialBest)
    {
        Span<ulong> masks = stackalloc ulong[128];
        double best = EqualAsciiCore(first, second, masks, initialBest);
        if (best < 1) best = EqualAsciiCore(second, first, masks, best);
        return best * 100;
    }

    private static double EqualAsciiCore(ReadOnlySpan<char> needle, ReadOnlySpan<char> text,
        Span<ulong> masks, double best)
    {
        masks.Clear();
        for (int i = 0; i < needle.Length; i++) masks[needle[i]] |= 1UL << i;
        best = ScanAscii(text.Slice(0, needle.Length - 1), masks, needle.Length, best, false);
        masks.Clear();
        for (int i = 0; i < needle.Length; i++) masks[needle[needle.Length - i - 1]] |= 1UL << i;
        return ScanAscii(text, masks, needle.Length, best, true);
    }

    private static double Core(ReadOnlySpan<char> needle, ReadOnlySpan<char> text,
        double best, Span<ulong> masks, Span<char> keys)
    {
        int m = needle.Length;
        var pattern = new SingleWordCharPattern(needle, masks, keys);
        if (text.Length <= 8L * m && !pattern.ContainsAny(text)) return best;

        // Exact outer window scores bound the LCS of every edge (see the
        // generic PartialRatioImpl); an edge that cannot beat best is skipped.
        int prefixLcsBound = m, suffixLcsBound = m;
        int windowCount = text.Length - m;
        if (windowCount > 0)
        {
            int[] scores = ArrayPool<int>.Shared.Rent(windowCount);
            Polyfill.ArrayFill(scores, int.MaxValue, 0, windowCount);
            try
            {
                // Depth-first traversal keeps at most log2(windowCount) pending
                // intervals. 64 pairs cover every possible int-sized span.
                Span<int> pending = stackalloc int[128];
                int count = 2;
                pending[0] = 0;
                pending[1] = windowCount - 1;
                int cutoffDist = (int)Math.Ceiling(2 * m * (1 - best));
                int bestDist = int.MaxValue;
                while (count != 0)
                {
                    int last = pending[--count], start = pending[--count];
                    if (scores[start] == int.MaxValue)
                        scores[start] = 2 * m - 2 * pattern.Lcs(text.Slice(start, m));
                    if (scores[start] < cutoffDist)
                        cutoffDist = bestDist = scores[start];
                    if (scores[last] == int.MaxValue)
                        scores[last] = 2 * m - 2 * pattern.Lcs(text.Slice(last, m));
                    if (scores[last] < cutoffDist)
                        cutoffDist = bestDist = scores[last];
                    if (bestDist == 0) return 1;

                    int width = last - start;
                    if (width <= 1) continue;
                    int knownEdits = Math.Abs(scores[start] - scores[last]);
                    int improvement = ((width - knownEdits / 2) / 2) * 2;
                    if (Math.Min(scores[start], scores[last]) - improvement < cutoffDist)
                    {
                        int middle = start + width / 2;
                        pending[count++] = middle;
                        pending[count++] = last;
                        pending[count++] = start;
                        pending[count++] = middle;
                    }
                }
                if (bestDist != int.MaxValue)
                    best = Math.Max(best, 1 - bestDist / (double)(2 * m));
                // The first interval always scores both outer windows.
                prefixLcsBound = m - scores[0] / 2;
                suffixLcsBound = Math.Min(m, m - scores[windowCount - 1] / 2 + 1);
            }
            finally { ArrayPool<int>.Shared.Return(scores); }
        }

        ulong state = ulong.MaxValue;
        if (PartialRatioEdges.UpperBound(m, m - 1, prefixLcsBound) > best)
        {
            if (pattern.IsAscii)
                best = ScanAscii(text.Slice(0, m - 1), pattern.Masks, m, best, false);
            else for (int i = 0; i < m - 1; i++)
            {
                ulong mask = pattern.Mask(text[i]);
                if (mask == 0) continue;
                state = SingleWordCharPattern.Advance(state, mask);
                best = Math.Max(best, Score(pattern.Count(state), m, i + 1));
            }
        }
        if (PartialRatioEdges.UpperBound(m, m, suffixLcsBound) <= best)
            return best;
        pattern = new SingleWordCharPattern(needle, masks, keys, reverse: true);
        state = ulong.MaxValue;
        if (pattern.IsAscii)
            best = ScanAscii(text.Slice(text.Length - m), pattern.Masks, m, best, true);
        else for (int i = 0; i < m; i++)
        {
            ulong mask = pattern.Mask(text[text.Length - i - 1]);
            if (mask == 0) continue;
            state = SingleWordCharPattern.Advance(state, mask);
            best = Math.Max(best, Score(pattern.Count(state), m, i + 1));
        }
        return best;
    }

    private static double ScanAscii(ReadOnlySpan<char> text, ReadOnlySpan<ulong> table, int m, double best, bool reverse)
    {
        var masks = table.Slice(0, 128);
        ulong state = ulong.MaxValue;
        // Even a perfect shorter edge cannot improve best below this length.
        // Round down so floating-point rounding cannot skip a possible winner.
        int minimumLength = (int)(best * m / (2 - best));
        for (int i = 0; i < text.Length; i++)
        {
            char symbol = text[reverse ? text.Length - i - 1 : i];
            ulong mask = symbol < 128 ? masks[symbol] : 0;
            if (mask == 0) continue;
            state = SingleWordCharPattern.Advance(state, mask);
            if (i + 1 < minimumLength) continue;
            double score = Score(Polyfill.PopCount(~state), m, i + 1);
            if (score > best) best = score;
        }
        return best;
    }

    private static double Score(int lcs, int m, int length) =>
        1 - (m + length - 2 * lcs) / (double)(m + length);
}

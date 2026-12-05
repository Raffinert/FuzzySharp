using Raffinert.FuzzySharp.Utils;
using System;
using System.Buffers;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Jaro similarity (as in RapidFuzz): characters match when equal and at most
/// max(len1, len2) / 2 - 1 positions apart; the score combines the share of
/// matching characters in each sequence and the share of matches in order.
/// The distance is 1 - similarity, and both are already normalized to [0, 1].
/// </summary>
public sealed partial class Jaro
{
    /// <summary>Jaro similarity in [0, 1]; 1 for two empty sequences.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional minimum similarity. A similarity below it is returned as 0.</param>
    public static double Similarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return SimilarityCore(s1, s2, scoreCutoff ?? 0);
    }

    /// <inheritdoc cref="Similarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double?)"/>
    public static double Similarity(string s1, string s2, double? scoreCutoff = null) =>
        Similarity(s1.AsSpan(), s2.AsSpan(), null, scoreCutoff);

    /// <summary>1 - Jaro similarity.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as 1.</param>
    public static double Distance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.NormalizedDistance(1 - SimilarityCore(s1, s2, SimilarityCutoffFor(scoreCutoff)), scoreCutoff);
    }

    /// <inheritdoc cref="Distance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double?)"/>
    public static double Distance(string s1, string s2, double? scoreCutoff = null) =>
        Distance(s1.AsSpan(), s2.AsSpan(), null, scoreCutoff);

    /// <summary>Same as <see cref="Similarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double?)"/>; Jaro is already normalized.</summary>
    public static double NormalizedSimilarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double? scoreCutoff = null) where T : IEquatable<T> =>
        Similarity(s1, s2, processor, scoreCutoff);

    /// <inheritdoc cref="NormalizedSimilarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double?)"/>
    public static double NormalizedSimilarity(string s1, string s2, double? scoreCutoff = null) =>
        Similarity(s1.AsSpan(), s2.AsSpan(), null, scoreCutoff);

    /// <summary>Same as <see cref="Distance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double?)"/>; Jaro is already normalized.</summary>
    public static double NormalizedDistance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, double? scoreCutoff = null) where T : IEquatable<T> =>
        Distance(s1, s2, processor, scoreCutoff);

    /// <inheritdoc cref="NormalizedDistance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, double?)"/>
    public static double NormalizedDistance(string s1, string s2, double? scoreCutoff = null) =>
        Distance(s1.AsSpan(), s2.AsSpan(), null, scoreCutoff);

    /// <summary>
    /// A similarity cutoff for a distance cutoff c, so that the distance API
    /// gets the early exits too. A pair it drops has similarity below
    /// 1 - c - 1e-12, so its distance 1 - similarity is above c even after
    /// rounding, and the distance API returns 1 for it either way. For c of 1
    /// or more every distance passes, so there is no similarity cutoff.
    /// </summary>
    internal static double SimilarityCutoffFor(double? distanceCutoff)
    {
        if (distanceCutoff is not double c || !(c < 1)) return 0;
        return Math.Max(0, 1 - c - 1e-12);
    }

    internal static void ApplyProcessor<T>(ref ReadOnlySpan<T> s1, ref ReadOnlySpan<T> s2, Processor<T> processor)
        where T : IEquatable<T>
    {
        if (processor == null) return;
        processor(ref s1);
        processor(ref s2);
    }

    /// <summary>
    /// Jaro similarity, or 0 when it cannot reach <paramref name="scoreCutoff"/>.
    /// Pairs whose length or match count already bounds the score below the
    /// cutoff skip the rest. With <paramref name="winklerBoost"/> (prefix length
    /// times prefix weight) the cutoff applies to the Jaro-Winkler score: each
    /// Jaro bound is boosted forward and compared with a small margin, instead
    /// of inverting the boost, whose division by (1 - boost) magnifies rounding.
    /// The caller makes the exact final comparison. <paramref name="forceScan"/> is for tests.
    /// </summary>
    internal static double SimilarityCore<T>(ReadOnlySpan<T> p, ReadOnlySpan<T> t, double scoreCutoff,
        bool forceScan = false, double winklerBoost = 0) where T : IEquatable<T>
    {
        int pLen = p.Length, tLen = t.Length;
        if (scoreCutoff > 1.0) return 0;
        if (pLen == 0 && tLen == 0) return 1.0;
        if (!LengthFilter(pLen, tLen, scoreCutoff, winklerBoost)) return 0;
        if (pLen == 1 && tLen == 1) return p[0].Equals(t[0]) ? 1.0 : 0.0;

        // Elements beyond the other length plus the window can never match.
        int bound;
        if (tLen > pLen)
        {
            bound = tLen / 2 - 1;
            if (tLen > pLen + bound) t = t.Slice(0, pLen + bound);
        }
        else
        {
            bound = pLen / 2 - 1;
            if (pLen > tLen + bound) p = p.Slice(0, tLen + bound);
        }

        // A common prefix matches in order and has no transpositions.
        int common = SequenceUtils.CommonPrefix(p, t);
        p = p.Slice(common);
        t = t.Slice(common);
        int transpositions = 0;

        if (!p.IsEmpty && !t.IsEmpty)
        {
            var limits = new JaroLimits(pLen, tLen, common, scoreCutoff, winklerBoost);
            int flagged = forceScan
                ? FlagScan(p, t, bound, out transpositions)
                : p.Length <= 64
                    ? FlagWord(p, t, bound, limits, out transpositions)
                    : FlagIndexed(p, t, bound, limits, out transpositions);
            if (flagged < 0) return 0;
            common += flagged;
            if (!CommonCharFilter(pLen, tLen, common, scoreCutoff, winklerBoost)) return 0;
        }

        double sim = Calculate(pLen, tLen, common, transpositions);
        return Reaches(sim, scoreCutoff, winklerBoost) ? sim : 0;
    }

    /// <summary>The Jaro-Winkler boost, as RapidFuzz applies it.</summary>
    internal static double Boost(double jaro, double winklerBoost)
    {
        if (jaro <= 0.7) return jaro;
        return Math.Min(jaro + winklerBoost * (1.0 - jaro), 1.0);
    }

    // Without a boost the comparison is exact. With one, a Jaro value is a
    // bound (or the score) whose boosted value can differ from the caller's
    // by a few units in the last place; 1e-9 covers that by far.
    private static bool Reaches(double jaroBound, double scoreCutoff, double winklerBoost) =>
        winklerBoost == 0
            ? jaroBound >= scoreCutoff
            : Boost(jaroBound, winklerBoost) >= scoreCutoff - 1e-9;

    private static double Calculate(int pLen, int tLen, int common, int transpositions)
    {
        transpositions /= 2;
        double sim = 0;
        sim += common / (double)pLen;
        sim += common / (double)tLen;
        sim += (common - (double)transpositions) / common;
        return sim / 3.0;
    }

    // Upper bound with every character of the shorter sequence matching in order.
    private static bool LengthFilter(int pLen, int tLen, double scoreCutoff, double winklerBoost)
    {
        if (tLen == 0 || pLen == 0) return false;
        double minLen = Math.Min(pLen, tLen);
        double sim = minLen / pLen + minLen / tLen + 1.0;
        return Reaches(sim / 3.0, scoreCutoff, winklerBoost);
    }

    // Upper bound with the found matches and no transpositions.
    private static bool CommonCharFilter(int pLen, int tLen, int common, double scoreCutoff, double winklerBoost)
    {
        if (common == 0) return false;
        double sim = common / (double)pLen + common / (double)tLen + 1.0;
        return Reaches(sim / 3.0, scoreCutoff, winklerBoost);
    }

    // Pattern up to 64 elements: each element of t takes the first free
    // equal element of p inside its window (lowest set bit of a mask).
    private static int FlagWord<T>(ReadOnlySpan<T> p, ReadOnlySpan<T> t, int bound, in JaroLimits limits,
        out int transpositions) where T : IEquatable<T>
    {
        using var oneOff = PatternMatchVector.CreateOneOff(p);
        return FlagWord(oneOff.Vector, p.Length, t, bound, limits, out transpositions);
    }

    // Only the pattern has to fit one word: a text of any length has at most
    // 64 matches, so instead of a bit per text position we keep the mask of
    // each matched text element, in order, and the transposition count needs
    // no second lookup.
    // Returns -1 when the limits show that the score cannot reach the cutoff.
    internal static int FlagWord<T>(IPatternMatchVector<T> vector, int pLen, ReadOnlySpan<T> t, int bound,
        in JaroLimits limits, out int transpositions) where T : IEquatable<T>
    {
        transpositions = 0;
        int minFlagged = limits.MinFlagged;
        Span<ulong> matchedMasks = stackalloc ulong[64];
        int flagged = 0;
        ulong pFlag = 0;
        int last = pLen - 1;
        ulong free = last == 63 ? ulong.MaxValue : (1UL << pLen) - 1;
        // Text positions past last + bound have an empty window.
        int end = Math.Min(t.Length, last + bound + 1);
        for (int i = 0; i < end; i++)
        {
            // Positional filter: even if every remaining text element matched,
            // too few matches would remain for the cutoff.
            if (flagged + (end - i) < minFlagged) return -1;
            int lo = Math.Max(0, i - bound);
            int hi = Math.Min(last, i + bound);
            ulong low = ~((1UL << lo) - 1);
            // No free pattern position at or right of the window start: nothing more can match.
            if ((free & low) == 0) break;
            ulong window = (hi == 63 ? ulong.MaxValue : (1UL << (hi + 1)) - 1) & low;
            ulong mask = vector.GetOrZero(t[i])[0];
            ulong candidates = mask & window & free;
            if (candidates == 0) continue;
            ulong lowest = candidates & (0UL - candidates);
            free ^= lowest;
            pFlag |= lowest;
            matchedMasks[flagged++] = mask;
        }

        if (flagged < minFlagged) return -1;
        int maxTranspositions = limits.MaxTranspositions(flagged);
        int swaps = 0;
        for (int k = 0; k < flagged; k++)
        {
            ulong patternBit = pFlag & (0UL - pFlag);
            if ((matchedMasks[k] & patternBit) == 0 && ++swaps > maxTranspositions) return -1;
            pFlag ^= patternBit;
        }
        transpositions = swaps;
        return flagged;
    }

    // Longer inputs: the same greedy matching in O(len(p) + len(t)) through a position index.
    private static int FlagIndexed<T>(ReadOnlySpan<T> p, ReadOnlySpan<T> t, int bound, in JaroLimits limits,
        out int transpositions) where T : IEquatable<T>
    {
        using var index = JaroPositionIndex<T>.Create(p, reusable: false);
        return index.Match(p, t, bound, limits, out transpositions);
    }

    /// <summary>
    /// Early exits for the matching kernels, from the cutoff. The kernels see
    /// inputs without the common prefix of length <c>offset</c>, whose matches
    /// count too. Both limits come from the same monotone predicates that
    /// decide the result (the common-character filter and the final score),
    /// found by search around a closed-form estimate, so no rounding of the
    /// estimate can drop a pair that reaches the cutoff.
    /// </summary>
    internal readonly struct JaroLimits
    {
        private readonly int _pLen, _tLen, _offset;
        private readonly double _scoreCutoff, _winklerBoost;

        /// <summary>True when there is a cutoff, so the kernels check the limits.</summary>
        public bool Active => _scoreCutoff > 0;

        /// <summary>Fewest kernel matches that can reach the cutoff (at most 0 when there is no cutoff).</summary>
        public readonly int MinFlagged;

        public JaroLimits(int pLen, int tLen, int offset, double scoreCutoff, double winklerBoost)
        {
            _pLen = pLen;
            _tLen = tLen;
            _offset = offset;
            _scoreCutoff = scoreCutoff;
            _winklerBoost = winklerBoost;
            MinFlagged = scoreCutoff > 0 ? MinCommon(pLen, tLen, scoreCutoff, winklerBoost) - offset : 0;
        }

        // Smallest c with CommonCharFilter(c) (1 + min length when none):
        // (c / pLen + c / tLen + 1) / 3 >= J* gives c >= (3 J* - 1) pLen tLen / (pLen + tLen),
        // where J* is the Jaro score the cutoff needs (lower with a boost).
        private static int MinCommon(int pLen, int tLen, double scoreCutoff, double winklerBoost)
        {
            int max = Math.Min(pLen, tLen);
            double jaro = EstimateJaroCutoff(scoreCutoff, winklerBoost);
            double estimate = (3 * jaro - 1) * pLen * (double)tLen / (pLen + tLen);
            // !(estimate > 1) also catches NaN, which the helper rules out anyway.
            int c = !(estimate > 1) ? 1 : estimate >= max ? max : (int)estimate;
            while (c > 1 && CommonCharFilter(pLen, tLen, c - 1, scoreCutoff, winklerBoost)) c--;
            while (c <= max && !CommonCharFilter(pLen, tLen, c, scoreCutoff, winklerBoost)) c++;
            return c;
        }

        /// <summary>
        /// The Jaro score a Jaro-Winkler cutoff needs, as a starting point for
        /// the searches (they correct any error). A boost of 1 (prefix weight
        /// 0.25 and 4 common prefix elements) would divide 0 by 0 at cutoff 1;
        /// then any Jaro score above 0.7 reaches the cutoff.
        /// </summary>
        internal static double EstimateJaroCutoff(double scoreCutoff, double winklerBoost)
        {
            if (winklerBoost <= 0 || scoreCutoff <= 0.7) return scoreCutoff;
            if (winklerBoost >= 1.0) return 0.7;
            return Math.Max(0.7, (scoreCutoff - winklerBoost) / (1 - winklerBoost));
        }

        /// <summary>
        /// Most out-of-order matched pairs (counted before halving) that still
        /// reach the cutoff with <paramref name="flagged"/> kernel matches.
        /// </summary>
        public int MaxTranspositions(int flagged)
        {
            if (_scoreCutoff <= 0) return int.MaxValue;
            int common = flagged + _offset;
            // Transpositions are halved and are never more than the matches.
            // (c / pLen + c / tLen + (c - h) / c) / 3 >= J* gives h <= c (c / pLen + c / tLen + 1 - 3 J*).
            double jaro = EstimateJaroCutoff(_scoreCutoff, _winklerBoost);
            double estimate = common * (common / (double)_pLen + common / (double)_tLen + 1 - 3 * jaro);
            int half = !(estimate > 0) ? 0 : estimate >= flagged ? flagged : (int)estimate;
            while (half < flagged && Reaches(Calculate(_pLen, _tLen, common, 2 * (half + 1)), _scoreCutoff, _winklerBoost)) half++;
            while (half >= 0 && !Reaches(Calculate(_pLen, _tLen, common, 2 * half), _scoreCutoff, _winklerBoost)) half--;
            // half = -1: even no transpositions miss the cutoff.
            return 2 * half + 1;
        }
    }

    // Reference greedy matching with flag arrays, O(len(t) * window); tests compare against it.
    private static int FlagScan<T>(ReadOnlySpan<T> p, ReadOnlySpan<T> t, int bound, out int transpositions)
        where T : IEquatable<T>
    {
        int total = p.Length + t.Length;
        bool[] rented = total > 512 ? ArrayPool<bool>.Shared.Rent(total) : null;
        Span<bool> flags = rented == null ? stackalloc bool[total] : rented.AsSpan(0, total);
        try
        {
            flags.Clear();
            Span<bool> pFlags = flags.Slice(0, p.Length);
            Span<bool> tFlags = flags.Slice(p.Length, t.Length);
            int flagged = 0;
            for (int i = 0; i < t.Length; i++)
            {
                int hi = Math.Min(p.Length - 1, i + bound);
                for (int j = Math.Max(0, i - bound); j <= hi; j++)
                {
                    if (!pFlags[j] && p[j].Equals(t[i]))
                    {
                        pFlags[j] = true;
                        tFlags[i] = true;
                        flagged++;
                        break;
                    }
                }
            }

            transpositions = 0;
            int k = 0;
            for (int i = 0; i < t.Length; i++)
            {
                if (!tFlags[i]) continue;
                while (!pFlags[k]) k++;
                if (!t[i].Equals(p[k])) transpositions++;
                k++;
            }
            return flagged;
        }
        finally
        {
            if (rented != null) ArrayPool<bool>.Shared.Return(rented);
        }
    }
}

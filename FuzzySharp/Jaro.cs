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
public static class Jaro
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
        return DistanceCutoff.NormalizedDistance(1 - SimilarityCore(s1, s2, 0), scoreCutoff);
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
            int flagged = forceScan
                ? FlagScan(p, t, bound, out transpositions)
                : p.Length <= 64 && t.Length <= 64
                    ? FlagWord(p, t, bound, out transpositions)
                    : FlagIndexed(p, t, bound, out transpositions);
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

    // Both inputs up to 64 elements: each element of t takes the first free
    // equal element of p inside its window (lowest set bit of a mask).
    private static int FlagWord<T>(ReadOnlySpan<T> p, ReadOnlySpan<T> t, int bound, out int transpositions)
        where T : IEquatable<T>
    {
        using var oneOff = PatternMatchVector.CreateOneOff(p);
        var vector = oneOff.Vector;
        ulong pFlag = 0, tFlag = 0;
        int last = p.Length - 1;
        for (int i = 0; i < t.Length; i++)
        {
            int lo = Math.Max(0, i - bound);
            int hi = Math.Min(last, i + bound);
            if (lo > hi) continue;
            ulong window = (hi == 63 ? ulong.MaxValue : (1UL << (hi + 1)) - 1) & ~((1UL << lo) - 1);
            ulong candidates = vector.GetOrZero(t[i])[0] & window & ~pFlag;
            ulong lowest = candidates & (0UL - candidates);
            pFlag |= lowest;
            if (lowest != 0) tFlag |= 1UL << i;
        }

        int flagged = Polyfill.PopCount(pFlag);
        transpositions = 0;
        while (tFlag != 0)
        {
            ulong patternBit = pFlag & (0UL - pFlag);
            if ((vector.GetOrZero(t[Polyfill.TrailingZeroCount(tFlag)])[0] & patternBit) == 0)
                transpositions++;
            tFlag &= tFlag - 1;
            pFlag ^= patternBit;
        }
        return flagged;
    }

    // Longer inputs: the same greedy matching in O(len(p) + len(t)). Each
    // symbol's positions in p form a chain (next[]); head[] points at the
    // first position of the symbol that is still free. Element t[i] takes the
    // first free equal element of p in [i - bound, i + bound]. Both edges only
    // grow with i, and positions are taken in increasing order, so the chain
    // pointer skips positions left of the window once and never moves back.
    private static int FlagIndexed<T>(ReadOnlySpan<T> p, ReadOnlySpan<T> t, int bound, out int transpositions)
        where T : IEquatable<T>
    {
        int pLen = p.Length, tLen = t.Length;
        int[] rented = ArrayPool<int>.Shared.Rent(pLen + tLen);
        bool[] flagsRented = ArrayPool<bool>.Shared.Rent(pLen + tLen);
        try
        {
            Span<int> next = rented.AsSpan(0, pLen);
            Span<int> symbolOfT = rented.AsSpan(pLen, tLen);
            Span<bool> pFlags = flagsRented.AsSpan(0, pLen);
            Span<bool> tFlags = flagsRented.AsSpan(pLen, tLen);
            pFlags.Clear();
            tFlags.Clear();

            // Dense symbol ids: Latin-1 chars index directly, other symbols get
            // ids from a dictionary. head[id] is the chain pointer, -1 when empty.
            var symbols = new SymbolIds<T>();
            int[] idsOfP = ArrayPool<int>.Shared.Rent(pLen);
            try
            {
                for (int j = 0; j < pLen; j++) idsOfP[j] = symbols.GetOrAdd(p[j]);
                for (int i = 0; i < tLen; i++) symbolOfT[i] = symbols.Find(t[i]);

                int[] headRented = ArrayPool<int>.Shared.Rent(symbols.Count);
                try
                {
                    Span<int> head = headRented.AsSpan(0, symbols.Count);
                    head.Fill(-1);
                    for (int j = pLen - 1; j >= 0; j--)
                    {
                        int id = idsOfP[j];
                        next[j] = head[id];
                        head[id] = j;
                    }

                    int flagged = 0;
                    for (int i = 0; i < tLen; i++)
                    {
                        int id = symbolOfT[i];
                        if (id < 0) continue;
                        int position = head[id];
                        int lo = i - bound;
                        while (position >= 0 && position < lo) position = next[position];
                        if (position >= 0 && position <= i + bound)
                        {
                            pFlags[position] = true;
                            tFlags[i] = true;
                            flagged++;
                            position = next[position];
                        }
                        head[id] = position;
                    }

                    transpositions = 0;
                    int k = 0;
                    for (int i = 0; i < tLen; i++)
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
                    ArrayPool<int>.Shared.Return(headRented);
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(idsOfP);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rented);
            ArrayPool<bool>.Shared.Return(flagsRented);
        }
    }

    // Symbol ids for the position index: chars up to 255 map to themselves,
    // everything else to 256, 257, ... through a dictionary created on demand.
    private struct SymbolIds<T> where T : IEquatable<T>
    {
        private System.Collections.Generic.Dictionary<T, int> _other;
        private int _otherCount;

        public int Count => 256 + _otherCount;

        public int GetOrAdd(T value)
        {
            if (typeof(T) == typeof(char))
            {
                char ch = (char)(object)value;
                if (ch <= 255) return ch;
            }
            _other ??= new System.Collections.Generic.Dictionary<T, int>();
            if (!_other.TryGetValue(value, out int id))
            {
                id = 256 + _otherCount++;
                _other.Add(value, id);
            }
            return id;
        }

        public int Find(T value)
        {
            if (typeof(T) == typeof(char))
            {
                char ch = (char)(object)value;
                if (ch <= 255) return ch;
            }
            return _other != null && _other.TryGetValue(value, out int id) ? id : -1;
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

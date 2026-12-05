using System;
using System.Buffers;
using System.Collections.Generic;

namespace Raffinert.FuzzySharp.Utils;

/// <summary>
/// Positions of each symbol of a pattern, for linear-time Jaro matching.
/// Each symbol's positions form a chain through <c>next[]</c>, and
/// <c>head[id]</c> points at the first one (-1 when the symbol is absent).
/// Chars up to 255 are their own ids, so a Latin-1 text needs no lookup table
/// and no per-element id buffers; other symbols get ids 256, 257, ... from a
/// dictionary created on demand. Arrays come from the shared pool; call
/// <see cref="Dispose"/> once.
/// </summary>
internal struct JaroPositionIndex<T> : IDisposable where T : IEquatable<T>
{
    private const int Latin1 = 256;

    private int[] _next;
    private int[] _head;
    private int[] _distinct;
    private Dictionary<T, int> _other;
    private int _headCount;
    private int _distinctCount;

    /// <param name="pattern">The pattern to index.</param>
    /// <param name="reusable">
    /// Record the distinct ids, so that <see cref="Match"/> can run many times
    /// on a private copy of the heads. Without it the single match consumes them.
    /// </param>
    public static JaroPositionIndex<T> Create(ReadOnlySpan<T> pattern, bool reusable)
    {
        int length = pattern.Length;
        var index = new JaroPositionIndex<T>
        {
            _next = ArrayPool<int>.Shared.Rent(Math.Max(length, 1)),
            _head = ArrayPool<int>.Shared.Rent(Latin1 + length),
            _distinct = reusable ? ArrayPool<int>.Shared.Rent(Math.Max(length, 1)) : null,
            _headCount = Latin1
        };
        index._head.AsSpan(0, Latin1).Fill(-1);

        for (int j = length - 1; j >= 0; j--)
        {
            int id = index.GetOrAdd(pattern[j]);
            int head = index._head[id];
            if (head < 0 && reusable) index._distinct[index._distinctCount++] = id;
            index._next[j] = head;
            index._head[id] = j;
        }
        return index;
    }

    private int GetOrAdd(T value)
    {
        if (typeof(T) == typeof(char))
        {
            char ch = (char)(object)value;
            if (ch < Latin1) return ch;
        }
        _other ??= new Dictionary<T, int>();
        if (!_other.TryGetValue(value, out int id))
        {
            id = _headCount++;
            _other.Add(value, id);
            _head[id] = -1;
        }
        return id;
    }

    private readonly int Find(T value)
    {
        if (typeof(T) == typeof(char))
        {
            char ch = (char)(object)value;
            if (ch < Latin1) return ch;
        }
        return _other != null && _other.TryGetValue(value, out int id) ? id : -1;
    }

    /// <summary>
    /// Greedy Jaro matching of <paramref name="pattern"/> (the indexed one)
    /// with <paramref name="text"/>: each element of the text takes the first
    /// free equal element of the pattern in [i - bound, i + bound]. Both window
    /// edges only grow with i and positions are taken in increasing order, so
    /// each chain pointer skips positions left of the window once and never
    /// moves back: O(len(pattern) + len(text)).
    /// </summary>
    /// <returns>The number of matches; <paramref name="transpositions"/> counts matched pairs out of order.</returns>
    /// <remarks>Returns -1 when <paramref name="limits"/> show that the cutoff cannot be reached.</remarks>
    public readonly int Match(ReadOnlySpan<T> pattern, ReadOnlySpan<T> text, int bound, in Jaro.JaroLimits limits,
        out int transpositions)
    {
        if (!limits.Active) return MatchUnlimited(pattern, text, bound, out transpositions);
        transpositions = 0;
        int minFlagged = limits.MinFlagged;
        int pLen = pattern.Length, tLen = text.Length;
        int[] work = null;
        int[] heads = _head;
        if (_distinct != null)
        {
            // Reusable index: match on a copy of the heads of the symbols present.
            work = ArrayPool<int>.Shared.Rent(_headCount);
            for (int k = 0; k < _distinctCount; k++)
            {
                int id = _distinct[k];
                work[id] = _head[id];
            }
            heads = work;
        }

        bool[] flagsRented = ArrayPool<bool>.Shared.Rent(pLen + tLen);
        try
        {
            Span<bool> pFlags = flagsRented.AsSpan(0, pLen);
            Span<bool> tFlags = flagsRented.AsSpan(pLen, tLen);
            pFlags.Clear();
            tFlags.Clear();

            int flagged = 0;
            // Positional filter, checked once per 64 text elements so the
            // matching loop itself stays as tight as without a cutoff.
            for (int blockStart = 0; blockStart < tLen; blockStart += 64)
            {
                if (flagged + (tLen - blockStart) < minFlagged) return -1;
                int blockEnd = Math.Min(tLen, blockStart + 64);
                for (int i = blockStart; i < blockEnd; i++)
                {
                    int id = Find(text[i]);
                    // _head tells whether the symbol occurs at all; heads holds the
                    // current pointer (garbage in a copy for symbols that do not occur).
                    if (id < 0 || _head[id] < 0) continue;
                    int position = heads[id];
                    int lo = i - bound;
                    while (position >= 0 && position < lo) position = _next[position];
                    if (position >= 0 && position <= i + bound)
                    {
                        pFlags[position] = true;
                        tFlags[i] = true;
                        flagged++;
                        position = _next[position];
                    }
                    heads[id] = position;
                }
            }

            if (flagged < minFlagged) return -1;
            int maxTranspositions = limits.MaxTranspositions(flagged);
            int j = 0, swaps = 0;
            for (int i = 0; i < tLen; i++)
            {
                if (!tFlags[i]) continue;
                while (!pFlags[j]) j++;
                if (!text[i].Equals(pattern[j]) && ++swaps > maxTranspositions) return -1;
                j++;
            }
            transpositions = swaps;
            return flagged;
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(flagsRented);
            if (work != null) ArrayPool<int>.Shared.Return(work);
        }
    }

    // Without a cutoff: the plain loops, which the JIT compiles tighter than the ones with limit checks.
    private readonly int MatchUnlimited(ReadOnlySpan<T> pattern, ReadOnlySpan<T> text, int bound, out int transpositions)
    {
        int pLen = pattern.Length, tLen = text.Length;
        int[] work = null;
        int[] heads = _head;
        if (_distinct != null)
        {
            // Reusable index: match on a copy of the heads of the symbols present.
            work = ArrayPool<int>.Shared.Rent(_headCount);
            for (int k = 0; k < _distinctCount; k++)
            {
                int id = _distinct[k];
                work[id] = _head[id];
            }
            heads = work;
        }

        bool[] flagsRented = ArrayPool<bool>.Shared.Rent(pLen + tLen);
        try
        {
            Span<bool> pFlags = flagsRented.AsSpan(0, pLen);
            Span<bool> tFlags = flagsRented.AsSpan(pLen, tLen);
            pFlags.Clear();
            tFlags.Clear();

            int flagged = 0;
            for (int i = 0; i < tLen; i++)
            {
                int id = Find(text[i]);
                // _head tells whether the symbol occurs at all; heads holds the
                // current pointer (garbage in a copy for symbols that do not occur).
                if (id < 0 || _head[id] < 0) continue;
                int position = heads[id];
                int lo = i - bound;
                while (position >= 0 && position < lo) position = _next[position];
                if (position >= 0 && position <= i + bound)
                {
                    pFlags[position] = true;
                    tFlags[i] = true;
                    flagged++;
                    position = _next[position];
                }
                heads[id] = position;
            }

            transpositions = 0;
            int j = 0;
            for (int i = 0; i < tLen; i++)
            {
                if (!tFlags[i]) continue;
                while (!pFlags[j]) j++;
                if (!text[i].Equals(pattern[j])) transpositions++;
                j++;
            }
            return flagged;
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(flagsRented);
            if (work != null) ArrayPool<int>.Shared.Return(work);
        }
    }

    public void Dispose()
    {
        if (_next != null) ArrayPool<int>.Shared.Return(_next);
        if (_head != null) ArrayPool<int>.Shared.Return(_head);
        if (_distinct != null) ArrayPool<int>.Shared.Return(_distinct);
        _next = _head = _distinct = null;
    }
}

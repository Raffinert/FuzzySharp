using Raffinert.FuzzySharp.Utils;
using System;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Cached Jaro similarity: the source is indexed once (bit masks when it has
/// up to 64 chars, a position index otherwise) and compared with many values.
/// <c>new Jaro(a).SimilarityWith(b)</c> equals <c>Jaro.Similarity(a, b)</c>.
/// Instances are safe to use from several threads; dispose them to return
/// the pooled buffers.
/// </summary>
public sealed partial class Jaro : IDisposable
{
    private readonly string _source;
    private readonly IPatternMatchVector<char> _vector;
    private JaroPositionIndex<char> _index;

    /// <summary>Indexes <paramref name="source"/> for repeated comparisons.</summary>
    public Jaro(string source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        // A source up to 64 chars is matched with its masks alone, whatever the value's length.
        if (source.Length <= 64) _vector = PatternMatchVector.Create(source.AsSpan());
        else _index = JaroPositionIndex<char>.Create(source.AsSpan(), reusable: true);
    }

    /// <summary>Jaro similarity of the source and <paramref name="value"/>.</summary>
    /// <param name="value">The value to compare with.</param>
    /// <param name="scoreCutoff">Optional minimum similarity. A similarity below it is returned as 0.</param>
    public double SimilarityWith(string value, double? scoreCutoff = null) =>
        SimilarityWith(value.AsSpan(), scoreCutoff ?? 0, 0);

    /// <summary>1 - Jaro similarity of the source and <paramref name="value"/>.</summary>
    /// <param name="value">The value to compare with.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as 1.</param>
    public double DistanceFrom(string value, double? scoreCutoff = null) =>
        DistanceCutoff.NormalizedDistance(1 - SimilarityWith(value.AsSpan(), SimilarityCutoffFor(scoreCutoff), 0), scoreCutoff);

    internal string Source => _source;

    /// <summary>
    /// The cached counterpart of <see cref="SimilarityCore{T}"/>. It matches
    /// the whole inputs without removing the common prefix: greedy matching
    /// pairs a common prefix with itself anyway, so the counts are the same.
    /// </summary>
    internal double SimilarityWith(ReadOnlySpan<char> t, double scoreCutoff, double winklerBoost)
    {
        var p = _source.AsSpan();
        int pLen = p.Length, tLen = t.Length;
        if (scoreCutoff > 1.0) return 0;
        if (pLen == 0 && tLen == 0) return 1.0;
        if (!LengthFilter(pLen, tLen, scoreCutoff, winklerBoost)) return 0;
        if (pLen == 1 && tLen == 1) return p[0] == t[0] ? 1.0 : 0.0;

        int bound = Math.Max(pLen, tLen) / 2 - 1;
        // Elements of t beyond the length of p plus the window can never match.
        if (tLen > pLen + bound) t = t.Slice(0, pLen + bound);

        int transpositions;
        var limits = new JaroLimits(pLen, tLen, 0, scoreCutoff, winklerBoost);
        int common = _vector != null
            ? FlagWord(_vector, pLen, t, bound, limits, out transpositions)
            : _index.Match(p, t, bound, limits, out transpositions);
        if (common < 0) return 0;
        if (!CommonCharFilter(pLen, tLen, common, scoreCutoff, winklerBoost)) return 0;

        double sim = Calculate(pLen, tLen, common, transpositions);
        return Reaches(sim, scoreCutoff, winklerBoost) ? sim : 0;
    }

    /// <summary>Returns the pooled buffers.</summary>
    public void Dispose()
    {
        _vector?.Dispose();
        _index.Dispose();
    }
}

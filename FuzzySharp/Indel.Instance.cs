using Raffinert.FuzzySharp.Utils;
using System;

namespace Raffinert.FuzzySharp;

public sealed partial class Indel(string source) : IDisposable
{
    private readonly IPatternMatchVector<char> _patternMatchVector = PatternMatchVector.Create(source.AsSpan());

    public int DistanceFrom(string value)
    {
        return DistanceImpl(_patternMatchVector, value.AsSpan());
    }

    public double NormalizedSimilarityWith(string value)
    {
        return NormalizedSimilarityImpl(_patternMatchVector, value.AsSpan());
    }

    internal int SourceLength => _patternMatchVector.Length;

    /// <summary>
    /// <see cref="NormalizedSimilarityWith(string)"/> that returns 0 when the
    /// LCS is below <paramref name="minLcs"/>; long sources run the banded LCS.
    /// </summary>
    internal double NormalizedSimilarityWith(string value, int minLcs)
    {
        var s2 = value.AsSpan();
        int lcs = minLcs > 0
            ? LongestCommonSubsequence.SimilarityImpl(_patternMatchVector, s2, minLcs)
            : LongestCommonSubsequence.SimilarityImpl(_patternMatchVector, s2);
        if (lcs < minLcs)
            return 0;

        int distance = _patternMatchVector.Length + s2.Length - 2 * lcs;
        return 1 - NormalizedDistanceImpl(_patternMatchVector.Length, s2.Length, distance);
    }

    public void Dispose()
    {
        _patternMatchVector.Dispose();
    }
}

public sealed class IndelT<T>(T[] source) : IDisposable where T : IEquatable<T>
{
    private readonly IPatternMatchVector<T> _patternMatchVector = PatternMatchVector.Create(source.AsSpan());

    public int DistanceFrom(T[] value)
    {
        return Indel.DistanceImpl(_patternMatchVector, value.AsSpan());
    }

    public double NormalizedSimilarityWith(T[] value)
    {
        return Indel.NormalizedSimilarityImpl(_patternMatchVector, value.AsSpan());
    }

    public void Dispose()
    {
        _patternMatchVector.Dispose();
    }
}

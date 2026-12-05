using Raffinert.FuzzySharp.Utils;
using System;
#if NET8_0_OR_GREATER
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
#endif

namespace Raffinert.FuzzySharp;

/// <summary>
/// Hamming distance: the number of positions at which two sequences differ (as in RapidFuzz). With padding, sequences of different lengths are compared over the shorter length and the rest counts as mismatches.
/// </summary>
public static class Hamming
{
    /// <summary>Number of differing positions, plus the length difference when padding.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="pad">When false, sequences of different lengths throw <see cref="ArgumentException"/>; when true (default), the extra elements of the longer one count as mismatches.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as <c>scoreCutoff + 1</c>.</param>
    public static int Distance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, bool pad = true, int? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        if (scoreCutoff is not int cutoff)
            return DistanceImpl(s1, s2, pad);

        // The length difference counts first; the comparison stops once the
        // mismatches pass what the cutoff still allows.
        CheckLengths(s1, s2, pad);
        int lengthDifference = Math.Abs(s1.Length - s2.Length);
        if (lengthDifference > cutoff)
            return cutoff + 1;
        int length = Math.Min(s1.Length, s2.Length);
        int distance = lengthDifference + Mismatches(s1.Slice(0, length), s2.Slice(0, length), cutoff - lengthDifference);
        return DistanceCutoff.Distance(distance, scoreCutoff);
    }

    /// <inheritdoc cref="Distance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, bool, int?)"/>
    public static int Distance(string s1, string s2, bool pad = true, int? scoreCutoff = null) =>
        Distance(s1.AsSpan(), s2.AsSpan(), null, pad, scoreCutoff);

    /// <summary>max(len1, len2) minus the Hamming distance: the number of equal positions.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="pad">When false, sequences of different lengths throw <see cref="ArgumentException"/>; when true (default), the extra elements of the longer one count as mismatches.</param>
    /// <param name="scoreCutoff">Optional minimum similarity. A similarity below it is returned as 0.</param>
    public static int Similarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, bool pad = true, int? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.Similarity(SimilarityImpl(s1, s2, pad), scoreCutoff);
    }

    /// <inheritdoc cref="Similarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, bool, int?)"/>
    public static int Similarity(string s1, string s2, bool pad = true, int? scoreCutoff = null) =>
        Similarity(s1.AsSpan(), s2.AsSpan(), null, pad, scoreCutoff);

    /// <summary>Distance divided by its maximum, max(len1, len2), in [0, 1]; 0 for two empty sequences.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="pad">When false, sequences of different lengths throw <see cref="ArgumentException"/>; when true (default), the extra elements of the longer one count as mismatches.</param>
    /// <param name="scoreCutoff">Optional maximum normalized distance. A distance above it is returned as 1.</param>
    public static double NormalizedDistance<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, bool pad = true, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.NormalizedDistance(NormalizedDistanceImpl(s1, s2, pad), scoreCutoff);
    }

    /// <inheritdoc cref="NormalizedDistance{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, bool, double?)"/>
    public static double NormalizedDistance(string s1, string s2, bool pad = true, double? scoreCutoff = null) =>
        NormalizedDistance(s1.AsSpan(), s2.AsSpan(), null, pad, scoreCutoff);

    /// <summary>1 - normalized distance, in [0, 1]; 1 for two empty sequences.</summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="pad">When false, sequences of different lengths throw <see cref="ArgumentException"/>; when true (default), the extra elements of the longer one count as mismatches.</param>
    /// <param name="scoreCutoff">Optional minimum normalized similarity. A similarity below it is returned as 0.</param>
    public static double NormalizedSimilarity<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2,
        Processor<T> processor = null, bool pad = true, double? scoreCutoff = null) where T : IEquatable<T>
    {
        ApplyProcessor(ref s1, ref s2, processor);
        return DistanceCutoff.NormalizedSimilarity(1 - NormalizedDistanceImpl(s1, s2, pad), scoreCutoff);
    }

    /// <inheritdoc cref="NormalizedSimilarity{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, Processor{T}, bool, double?)"/>
    public static double NormalizedSimilarity(string s1, string s2, bool pad = true, double? scoreCutoff = null) =>
        NormalizedSimilarity(s1.AsSpan(), s2.AsSpan(), null, pad, scoreCutoff);

    private static void ApplyProcessor<T>(ref ReadOnlySpan<T> s1, ref ReadOnlySpan<T> s2, Processor<T> processor)
        where T : IEquatable<T>
    {
        if (processor == null) return;
        processor(ref s1);
        processor(ref s2);
    }

    private static int DistanceImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, bool pad) where T : IEquatable<T> =>
        Math.Max(s1.Length, s2.Length) - SimilarityImpl(s1, s2, pad);

    private static double NormalizedDistanceImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, bool pad) where T : IEquatable<T>
    {
        int maximum = Math.Max(s1.Length, s2.Length);
        return maximum == 0 ? 0 : DistanceImpl(s1, s2, pad) / (double)maximum;
    }

    private static void CheckLengths<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, bool pad)
    {
        if (!pad && s1.Length != s2.Length)
            throw new ArgumentException("Sequences must have the same length when pad is false.");
    }

    private static int SimilarityImpl<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, bool pad) where T : IEquatable<T>
    {
        CheckLengths(s1, s2, pad);
        int length = Math.Min(s1.Length, s2.Length);
        return length - Mismatches(s1.Slice(0, length), s2.Slice(0, length), int.MaxValue);
    }

    /// <summary>
    /// Number of differing positions of two equally long spans. Once it is
    /// above <paramref name="limit"/> the count may stop early, at any value
    /// above the limit. Chars are compared 32, 16 or 8 at a time on .NET 8+.
    /// </summary>
    internal static int Mismatches<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, int limit) where T : IEquatable<T>
    {
        int i = 0, mismatches = 0;
#if NET8_0_OR_GREATER
        if (typeof(T) == typeof(char))
        {
            var a = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, ushort>(ref MemoryMarshal.GetReference(s1)), s1.Length);
            var b = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, ushort>(ref MemoryMarshal.GetReference(s2)), s2.Length);
            ref ushort ra = ref MemoryMarshal.GetReference(a);
            ref ushort rb = ref MemoryMarshal.GetReference(b);
            int length = a.Length;
            if (Vector512.IsHardwareAccelerated)
            {
                for (; i + 32 <= length; i += 32)
                {
                    ulong equal = Vector512.Equals(Vector512.LoadUnsafe(ref ra, (nuint)i), Vector512.LoadUnsafe(ref rb, (nuint)i))
                        .ExtractMostSignificantBits();
                    mismatches += 32 - BitOperations.PopCount(equal);
                    if (mismatches > limit) return mismatches;
                }
            }
            if (Vector256.IsHardwareAccelerated)
            {
                for (; i + 16 <= length; i += 16)
                {
                    uint equal = Vector256.Equals(Vector256.LoadUnsafe(ref ra, (nuint)i), Vector256.LoadUnsafe(ref rb, (nuint)i))
                        .ExtractMostSignificantBits();
                    mismatches += 16 - BitOperations.PopCount(equal);
                    if (mismatches > limit) return mismatches;
                }
            }
            if (Vector128.IsHardwareAccelerated)
            {
                for (; i + 8 <= length; i += 8)
                {
                    uint equal = Vector128.Equals(Vector128.LoadUnsafe(ref ra, (nuint)i), Vector128.LoadUnsafe(ref rb, (nuint)i))
                        .ExtractMostSignificantBits();
                    mismatches += 8 - BitOperations.PopCount(equal);
                    if (mismatches > limit) return mismatches;
                }
            }
            for (; i < length; i++)
                if (Unsafe.Add(ref ra, i) != Unsafe.Add(ref rb, i))
                    mismatches++;
            return mismatches;
        }
#endif
        for (; i < s1.Length; i++)
        {
            if (!s1[i].Equals(s2[i]) && ++mismatches > limit)
                return mismatches;
        }
        return mismatches;
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if NET8_0_OR_GREATER
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
#endif

namespace Raffinert.FuzzySharp.Utils;

internal static class SequenceUtils
{
    /// <summary>
    /// Removes the shared prefix and suffix from two character spans.
    /// This is deliberately non-generic: it is on the string scoring hot path,
    /// and direct character comparisons avoid the generic equality comparer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (int PrefixLength, int SuffixLength) TrimCommonAffix(
        ref ReadOnlySpan<char> source,
        ref ReadOnlySpan<char> target)
    {
        int prefixLength = CommonPrefix(source, target);
        int suffixLength = CommonSuffix(source.Slice(prefixLength), target.Slice(prefixLength));
        source = source.Slice(prefixLength, source.Length - prefixLength - suffixLength);
        target = target.Slice(prefixLength, target.Length - prefixLength - suffixLength);
        return (prefixLength, suffixLength);
    }

    /// <summary>Length of the common prefix; vectorized on .NET 8+ for bitwise-comparable types such as char.</summary>
    public static int CommonPrefix<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
#if NET8_0_OR_GREATER
        return s1.CommonPrefixLength(s2);
#else
        int minLength = Math.Min(s1.Length, s2.Length);
        int i = 0;
        while (i < minLength && s1[i].Equals(s2[i])) i++;
        return i;
#endif
    }

    /// <summary>Length of the common suffix; chars are compared 32, 16 or 8 at a time on .NET 8+.</summary>
    public static int CommonSuffix<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        int minLength = Math.Min(s1.Length, s2.Length);
        s1 = s1.Slice(s1.Length - minLength);
        s2 = s2.Slice(s2.Length - minLength);
        // Most pairs differ at the very end; answer those without vector setup.
        if (minLength == 0 || !s1[minLength - 1].Equals(s2[minLength - 1])) return 0;
        int n = 1;
#if NET8_0_OR_GREATER
        if (typeof(T) == typeof(char))
        {
            ref ushort ra = ref Unsafe.As<T, ushort>(ref MemoryMarshal.GetReference(s1));
            ref ushort rb = ref Unsafe.As<T, ushort>(ref MemoryMarshal.GetReference(s2));
            if (Vector512.IsHardwareAccelerated)
            {
                for (; n + 32 <= minLength; n += 32)
                {
                    nuint at = (nuint)(minLength - n - 32);
                    // 32 lanes: bits 0-31, lane 31 is the last element.
                    ulong mismatch = ~Vector512.Equals(Vector512.LoadUnsafe(ref ra, at), Vector512.LoadUnsafe(ref rb, at))
                        .ExtractMostSignificantBits() << 32;
                    if (mismatch != 0) return n + BitOperations.LeadingZeroCount(mismatch);
                }
            }
            if (Vector256.IsHardwareAccelerated)
            {
                for (; n + 16 <= minLength; n += 16)
                {
                    nuint at = (nuint)(minLength - n - 16);
                    uint mismatch = ~Vector256.Equals(Vector256.LoadUnsafe(ref ra, at), Vector256.LoadUnsafe(ref rb, at))
                        .ExtractMostSignificantBits() << 16;
                    if (mismatch != 0) return n + BitOperations.LeadingZeroCount(mismatch);
                }
            }
            if (Vector128.IsHardwareAccelerated)
            {
                for (; n + 8 <= minLength; n += 8)
                {
                    nuint at = (nuint)(minLength - n - 8);
                    uint mismatch = ~Vector128.Equals(Vector128.LoadUnsafe(ref ra, at), Vector128.LoadUnsafe(ref rb, at))
                        .ExtractMostSignificantBits() << 24;
                    if (mismatch != 0) return n + BitOperations.LeadingZeroCount(mismatch);
                }
            }
        }
#endif
        while (n < minLength && s1[minLength - 1 - n].Equals(s2[minLength - 1 - n])) n++;
        return n;
    }

    public static (int PrefixLength, int SuffixLength) CommonAffix<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        int prefixLength = CommonPrefix(s1, s2);
        int suffixLength = CommonSuffix(s1[prefixLength..], s2[prefixLength..]);
        return (prefixLength, suffixLength);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TrimCommonAffixAndSwapIfNeeded<T>(ref ReadOnlySpan<T> source, ref ReadOnlySpan<T> target) where T : IEquatable<T>
    {
        _ = TrimCommonAffix(ref source, ref target);

        SwapIfSourceIsLonger(ref source, ref target);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (int PrefixLength, int SuffixLength) TrimCommonAffix<T>(ref ReadOnlySpan<T> source, ref ReadOnlySpan<T> target) where T : IEquatable<T>
    {
        int prefixLength = CommonPrefix(source, target);
        int suffixLength = CommonSuffix(source.Slice(prefixLength), target.Slice(prefixLength));
        source = source.Slice(prefixLength, source.Length - prefixLength - suffixLength);
        target = target.Slice(prefixLength, target.Length - prefixLength - suffixLength);
        return (prefixLength, suffixLength);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool SwapIfSourceIsLonger<T>(ref ReadOnlySpan<T> source, ref ReadOnlySpan<T> target)
    {
        if (source.Length <= target.Length)
        {
            return false;
        }

        var temp = source;
        source = target;
        target = temp;

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool SwapIfSourceIsLonger(ref string source, ref string target)
    {
        if (source.Length <= target.Length)
        {
            return false;
        }

        (source, target) = (target, source);

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool SwapIfSourceIsLonger<T>(ref List<T> collection1, ref List<T> collection2)
    {
        if (collection1.Count <= collection2.Count)
        {
            return false;
        }

        (collection1, collection2) = (collection2, collection1);

        return true;
    }
}

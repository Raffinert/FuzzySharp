using System;
using System.Buffers;
using System.Runtime.CompilerServices;
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

namespace Raffinert.FuzzySharp.Utils;

// LCS kernels for long patterns: the same column-wise skewed lane groups as
// the Levenshtein ones, over Hyyrö's LCS recurrence.
internal sealed partial class PatternMatchVectorChar
{
#if NET8_0_OR_GREATER
    /// <summary>
    /// True when the skewed SIMD LCS beats the row-wise loop for this pattern
    /// and a text of <paramref name="textLength"/> elements. A short text pays
    /// the fixed cost (row offsets, and for non-Latin-1 patterns a compact copy
    /// of the mask rows) and the lane groups' fill and drain steps over few
    /// positions, so it runs row-wise.
    /// </summary>
    private bool UseLaneGroupLcs(int textLength) =>
        _blocks >= 6 && Avx2.IsSupported
        && textLength >= (_buffer == null ? 16 : _blocks >= 16 ? 48 : 128);

    /// <summary>
    /// Hyyrö's LCS recurrence (S' = (S + (S &amp; M)) | (S &amp; ~M)) for patterns
    /// of six or more words, advanced column-wise: a group of adjacent words
    /// runs over the whole text with its state in registers, and the addition
    /// carry leaving the group at every text position is kept for the next
    /// group, which adds it into its lowest word at the same position. The LCS
    /// is the number of zero bits of the final state.
    /// </summary>
    [SkipLocalsInit]
    private int BlockedSimilarity<T>(ReadOnlySpan<T> text)
    {
        int n = text.Length;
        int blocks = _blocks;
        byte[] rentedCarries = null;
        int[] rentedOffsets = null;
        ulong[] rentedTable = null;
        Span<byte> carries = n <= StackScratchLength
            ? stackalloc byte[StackScratchLength]
            : (rentedCarries = ArrayPool<byte>.Shared.Rent(n));
        Span<int> offsets = n <= StackScratchLength
            ? stackalloc int[StackScratchLength + 2 * OffsetPad]
            : (rentedOffsets = ArrayPool<int>.Shared.Rent(n + 2 * OffsetPad));
        carries = carries.Slice(0, n);
        offsets = offsets.Slice(0, n + 2 * OffsetPad);
        try
        {
            ulong[] table = FillRowOffsets(text, offsets, out rentedTable);
            // No carry enters the first word.
            carries.Clear();

            int tail = Length & 63;
            ulong lastMask = tail == 0 ? ulong.MaxValue : (1UL << tail) - 1;
            int sum = 0;
            int b = 0;
            if (Avx512F.IsSupported && Vector512.IsHardwareAccelerated)
            {
                for (; b + 16 <= blocks; b += 16)
                    sum += LcsLaneGroup16(table, offsets, carries, b, blocks, lastMask);
                if (blocks - b >= 12)
                {
                    sum += LcsLaneGroup16(table, offsets, carries, b, blocks, lastMask);
                    b = blocks;
                }
            }
            for (; b + 8 <= blocks; b += 8)
                sum += LcsLaneGroup8(table, offsets, carries, b, blocks, lastMask);
            // The last group may leave its top lanes idle: their words lie past
            // the pattern, are not counted, and their carries only go further up.
            if (blocks - b >= 5)
                sum += LcsLaneGroup8(table, offsets, carries, b, blocks, lastMask);
            else if (b < blocks)
                sum += LcsLaneGroup4(table, offsets, carries, b, blocks, lastMask);
            return sum;
        }
        finally
        {
            if (rentedCarries != null) ArrayPool<byte>.Shared.Return(rentedCarries);
            if (rentedOffsets != null) ArrayPool<int>.Shared.Return(rentedOffsets);
            if (rentedTable != null) ArrayPool<ulong>.Shared.Return(rentedTable);
        }
    }

    // Lane k of a group holds word b + k and at step t advances it over text
    // position t - k, so the carry it adds left lane k - 1 one step earlier.
    // A lane outside the text reads the zero row with no carry, which leaves
    // its state unchanged, so no lane needs masking. Words past the pattern
    // start all set, are not counted, and pass carries only upward. The last
    // pattern word also starts all set: bits above the pattern have no match
    // and carries only move up, so the counted bits are unaffected.

    /// <summary>Zero bits of word <paramref name="word"/>, or 0 past the pattern.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int LcsWordCount(ulong s, int word, int blocks, ulong lastMask) =>
        word < blocks - 1 ? Polyfill.PopCount(~s)
        : word == blocks - 1 ? Polyfill.PopCount(~s & lastMask) : 0;

    /// <summary>Words [b, b + 16) in two eight-lane vectors.</summary>
    private static unsafe int LcsLaneGroup16(ulong[] table, Span<int> offsets, Span<byte> carries, int b, int blocks, ulong lastMask)
    {
        int n = carries.Length;
        var sA = Vector512<ulong>.AllBitsSet;
        var sB = Vector512<ulong>.AllBitsSet;
        var cA = Vector512<ulong>.Zero;
        var cB = Vector512<ulong>.Zero;
        var wordsA = Vector256.Create(b, b + 1, b + 2, b + 3, b + 4, b + 5, b + 6, b + 7);
        var wordsB = wordsA + Vector256.Create(8);

        fixed (ulong* rows = table)
        fixed (int* offset = offsets)
        fixed (byte* carry = carries)
        {
            int top = OffsetPad + n - 1;
            int steps = n + 15;
            for (int t = 0; t < steps; t++)
            {
                int* at = offset + (top - t);
                var indexA = Avx.LoadVector256(at) + wordsA;
                var indexB = Avx.LoadVector256(at + 8) + wordsB;
                var pmA = Vector512.Create(
                    Avx2.GatherVector256(rows, indexA.GetLower(), 8),
                    Avx2.GatherVector256(rows, indexA.GetUpper(), 8));
                var pmB = Vector512.Create(
                    Avx2.GatherVector256(rows, indexB.GetLower(), 8),
                    Avx2.GatherVector256(rows, indexB.GetUpper(), 8));

                var carryIn = Vector512.Create(t < n ? (ulong)carry[t] : 0UL);
                var cinA = Avx512F.AlignRight64(cA, carryIn, 7);
                var cinB = Avx512F.AlignRight64(cB, cA, 7);
                var uA = sA & pmA;
                var tA = sA + uA + cinA;
                cA = Vector512.ShiftRightLogical(uA | Vector512.AndNot(sA, tA), 63);
                sA = tA | Vector512.AndNot(sA, uA);
                var uB = sB & pmB;
                var tB = sB + uB + cinB;
                cB = Vector512.ShiftRightLogical(uB | Vector512.AndNot(sB, tB), 63);
                sB = tB | Vector512.AndNot(sB, uB);

                if (t >= 15 && t - 15 < n)
                    carry[t - 15] = (byte)cB.GetElement(7);
            }
        }

        int sum = 0;
        for (int k = 0; k < 8; k++)
        {
            sum += LcsWordCount(sA.GetElement(k), b + k, blocks, lastMask);
            sum += LcsWordCount(sB.GetElement(k), b + 8 + k, blocks, lastMask);
        }
        return sum;
    }

    /// <summary>Words [b, b + 8) in two four-lane vectors.</summary>
    private static unsafe int LcsLaneGroup8(ulong[] table, Span<int> offsets, Span<byte> carries, int b, int blocks, ulong lastMask)
    {
        int n = carries.Length;
        var sA = Vector256<ulong>.AllBitsSet;
        var sB = Vector256<ulong>.AllBitsSet;
        var cA = Vector256<ulong>.Zero;
        var cB = Vector256<ulong>.Zero;
        var wordsA = Vector128.Create(b, b + 1, b + 2, b + 3);
        var wordsB = wordsA + Vector128.Create(4);

        fixed (ulong* rows = table)
        fixed (int* offset = offsets)
        fixed (byte* carry = carries)
        {
            int top = OffsetPad + n - 1;
            int steps = n + 7;
            for (int t = 0; t < steps; t++)
            {
                int* at = offset + (top - t);
                var pmA = Avx2.GatherVector256(rows, Sse2.LoadVector128(at) + wordsA, 8);
                var pmB = Avx2.GatherVector256(rows, Sse2.LoadVector128(at + 4) + wordsB, 8);

                var carryIn = Vector256.Create(t < n ? (ulong)carry[t] : 0UL);
                var cinA = ShiftLanesUp(cA, carryIn);
                var cinB = ShiftLanesUp(cB, cA);
                var uA = sA & pmA;
                var tA = sA + uA + cinA;
                cA = Vector256.ShiftRightLogical(uA | Vector256.AndNot(sA, tA), 63);
                sA = tA | Vector256.AndNot(sA, uA);
                var uB = sB & pmB;
                var tB = sB + uB + cinB;
                cB = Vector256.ShiftRightLogical(uB | Vector256.AndNot(sB, tB), 63);
                sB = tB | Vector256.AndNot(sB, uB);

                if (t >= 7 && t - 7 < n)
                    carry[t - 7] = (byte)cB.GetElement(3);
            }
        }

        int sum = 0;
        for (int k = 0; k < 4; k++)
        {
            sum += LcsWordCount(sA.GetElement(k), b + k, blocks, lastMask);
            sum += LcsWordCount(sB.GetElement(k), b + 4 + k, blocks, lastMask);
        }
        return sum;
    }

    /// <summary>Words [b, b + 4) in one four-lane vector.</summary>
    private static unsafe int LcsLaneGroup4(ulong[] table, Span<int> offsets, Span<byte> carries, int b, int blocks, ulong lastMask)
    {
        int n = carries.Length;
        var s = Vector256<ulong>.AllBitsSet;
        var c = Vector256<ulong>.Zero;
        var words = Vector128.Create(b, b + 1, b + 2, b + 3);

        fixed (ulong* rows = table)
        fixed (int* offset = offsets)
        fixed (byte* carry = carries)
        {
            int top = OffsetPad + n - 1;
            int steps = n + 3;
            for (int t = 0; t < steps; t++)
            {
                var pm = Avx2.GatherVector256(rows, Sse2.LoadVector128(offset + (top - t)) + words, 8);
                var carryIn = Vector256.Create(t < n ? (ulong)carry[t] : 0UL);
                var cin = ShiftLanesUp(c, carryIn);
                var u = s & pm;
                var sum = s + u + cin;
                c = Vector256.ShiftRightLogical(u | Vector256.AndNot(s, sum), 63);
                s = sum | Vector256.AndNot(s, u);

                if (t >= 3 && t - 3 < n)
                    carry[t - 3] = (byte)c.GetElement(3);
            }
        }

        int total = 0;
        for (int k = 0; k < 4; k++)
            total += LcsWordCount(s.GetElement(k), b + k, blocks, lastMask);
        return total;
    }
#endif
}

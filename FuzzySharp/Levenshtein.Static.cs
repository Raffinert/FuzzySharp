using Raffinert.FuzzySharp.Edits;
using Raffinert.FuzzySharp.Extensions;
using Raffinert.FuzzySharp.Utils;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp;

/// <summary>
/// Provides static methods for computing the Levenshtein distance and similarity between sequences.
/// Implements bit-parallel and dynamic programming algorithms inspired by RapidFuzz's Levenshtein implementation.
/// </summary>
public sealed partial class Levenshtein
{
    /// <summary>
    /// Computes the Levenshtein distance between two strings with custom operation costs.
    /// </summary>
    /// <param name="source">Source string.</param>
    /// <param name="target">Target string.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as <c>scoreCutoff + 1</c>.</param>
    /// <returns>The Levenshtein distance.</returns>
    public static int Distance(
        string source, string target,
        int insertCost = 1, int deleteCost = 1, int replaceCost = 1,
        int? scoreCutoff = null)
    {
        var sourceSpan = source.AsSpan();
        var targetSpan = target.AsSpan();
        // Every alignment inserts or deletes at least the length difference.
        if (insertCost >= 0 && deleteCost >= 0 && DistanceCutoff.Exceeds(
                targetSpan.Length >= sourceSpan.Length ? (long)(targetSpan.Length - sourceSpan.Length) * insertCost : (long)(sourceSpan.Length - targetSpan.Length) * deleteCost,
                scoreCutoff))
            return scoreCutoff.Value + 1;

        SequenceUtils.TrimCommonAffix(ref sourceSpan, ref targetSpan);

        if (insertCost == deleteCost)
        {
            SequenceUtils.SwapIfSourceIsLonger(ref sourceSpan, ref targetSpan);
        }

        return DistanceCutoff.Distance(DistanceTrimmed(sourceSpan, targetSpan, insertCost, deleteCost, replaceCost, scoreCutoff ?? -1), scoreCutoff);
    }

    /// <summary>
    /// Computes the Levenshtein distance between two sequences with custom operation costs.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="source">Source sequence.</param>
    /// <param name="target">Target sequence.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <param name="scoreCutoff">Optional maximum distance. A distance above it is returned as <c>scoreCutoff + 1</c>.</param>
    /// <returns>The Levenshtein distance.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Distance<T>(
        ReadOnlySpan<T> source, ReadOnlySpan<T> target,
        int insertCost = 1, int deleteCost = 1, int replaceCost = 1,
        int? scoreCutoff = null) where T : IEquatable<T>
    {
        // Every alignment inserts or deletes at least the length difference.
        if (insertCost >= 0 && deleteCost >= 0 && DistanceCutoff.Exceeds(
                target.Length >= source.Length ? (long)(target.Length - source.Length) * insertCost : (long)(source.Length - target.Length) * deleteCost,
                scoreCutoff))
            return scoreCutoff.Value + 1;

        SequenceUtils.TrimCommonAffix(ref source, ref target);

        if (insertCost == deleteCost)
        {
            SequenceUtils.SwapIfSourceIsLonger(ref source, ref target);
        }

        return DistanceCutoff.Distance(DistanceTrimmed(source, target, insertCost, deleteCost, replaceCost, scoreCutoff ?? -1), scoreCutoff);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    // maxDistance < 0 means no cutoff. With one, uniform costs may return any
    // value above maxDistance for pairs beyond it, and long patterns are banded.
    private static int DistanceTrimmed<T>(
        ReadOnlySpan<T> source, ReadOnlySpan<T> target,
        int insertCost, int deleteCost, int replaceCost, int maxDistance = -1) where T : IEquatable<T>
    {
        if (insertCost != 1 || deleteCost != 1 || (replaceCost != 1 && replaceCost != 2))
        {
            return GenericDistance(source, target, insertCost, deleteCost, replaceCost);
        }

        // A cutoff of at most 3 leaves few edit scripts for the trimmed inputs: try them all.
        if (replaceCost == 1 && maxDistance >= 0 && maxDistance <= 3)
        {
            return MbLeven(source, target, maxDistance);
        }

        // A short char pattern (the shorter input after the swap) keeps its masks
        // on the stack instead of building a pattern vector for one comparison.
        // A cutoff whose band fits one word goes to the small-band kernel instead.
        if (typeof(T) == typeof(char) && replaceCost == 1 && source.Length <= ShortCharLevenshtein.MaxLength
            && !UseSmallBand(source.Length, target.Length, maxDistance)
            && ShortCharLevenshtein.TryDistance(source, target, out int shortDistance))
        {
            return shortDistance;
        }

        // Longer char patterns reuse a per-thread vector, so the call allocates nothing.
        using var oneOff = PatternMatchVector.CreateOneOff(source);

        if (replaceCost == 1)
        {
            return maxDistance >= 0
                ? Distance(oneOff.Vector, target, maxDistance)
                : Distance(oneOff.Vector, target);
        }

        // Replacement cost 2 is the Indel distance: len1 + len2 - 2 * LCS.
        long minLcs = ((long)source.Length + target.Length - maxDistance + 1) / 2;
        if (maxDistance >= 0 && minLcs > 0)
        {
            int lcs = LongestCommonSubsequence.SimilarityImpl(oneOff.Vector, target, (int)minLcs);
            return source.Length + target.Length - 2 * lcs;
        }

        return Indel.DistanceImpl(oneOff.Vector, target);
    }


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Distance<T>(IPatternMatchVector<T> sourceVector, ReadOnlySpan<T> target) where T : IEquatable<T>
    {
        // Folded per instantiation: char inputs use the sealed vector directly.
        if (typeof(T) == typeof(char) && sourceVector is PatternMatchVectorChar chars)
        {
            return chars.LevenshteinDistance(target);
        }

        if (sourceVector.Length <= 64)
        {
            return DistanceSingleULong(sourceVector, target);
        }

        return DistanceMultipleULongs(sourceVector, target);
    }

    /// <summary>
    /// Returns a list of matching blocks (contiguous matching subsequences) between s1 and s2 (special case for char spans).
    /// </summary>
    /// <param name="s1">First string.</param>
    /// <param name="s2">Second string.</param>
    /// <returns>List of matching blocks.</returns>
    public static List<MatchingBlock> GetMatchingBlocks(ReadOnlySpan<char> s1, ReadOnlySpan<char> s2)
    {
        var editOps = GetEditOps(s1, s2);
        var matchingBlocks = editOps.AsMatchingBlocks(s1.Length, s2.Length);
        return matchingBlocks;
    }

    /// <summary>
    /// Returns a list of matching blocks (contiguous matching subsequences) between s1 and s2.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">First sequence.</param>
    /// <param name="s2">Second sequence.</param>
    /// <returns>List of matching blocks.</returns>
    public static List<MatchingBlock> GetMatchingBlocks<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        var editOps = GetEditOps(s1, s2);
        var matchingBlocks = editOps.AsMatchingBlocks(s1.Length, s2.Length);
        return matchingBlocks;
    }

    /// <summary>
    /// Computes the sequence of edit operations (insert, delete, replace) to transform s1 into s2 using Levenshtein distance.
    /// </summary>
    /// <param name="s1">Source string.</param>
    /// <param name="s2">Target string.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreHint">Optional score hint (ignored).</param>
    /// <returns>Array of edit operations (EditOp).</returns>
    public static EditOp[] GetEditOps(
        string s1,
        string s2,
        Func<string, string> processor = null,
        int? scoreHint = null
    )
    {
        if (processor != null)
        {
            s1 = processor(s1);
            s2 = processor(s2);
        }

        return GetEditOps(s1.AsSpan(), s2.AsSpan(), scoreHint: scoreHint);
    }

    /// <summary>
    /// Computes the sequence of edit operations (insert, delete, replace) to transform s1 into s2 using Levenshtein distance.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">Source sequence.</param>
    /// <param name="s2">Target sequence.</param>
    /// <param name="processor">Optional preprocessor for normalization.</param>
    /// <param name="scoreHint">Optional score hint (ignored).</param>
    /// <returns>Array of edit operations (EditOp).</returns>
    public static EditOp[] GetEditOps<T>(
        ReadOnlySpan<T> s1,
        ReadOnlySpan<T> s2,
        Processor<T> processor = null,
        int? scoreHint = null
    ) where T : IEquatable<T>
    {
        // 1) Optional preprocessing
        if (processor != null)
        {
            processor(ref s1);
            processor(ref s2);
        }

        // 2) For strings, conv_sequences is identity
        //    (for more general sequences you'd map items to ints)
        // 3) Strip off common prefix+suffix
        var (prefixLen, suffixLen) = SequenceUtils.TrimCommonAffix(ref s1, ref s2);

        // 4) Run the bit-parallel matrix
        var (dist, VPblocks, VNblocks) = Matrix(s1, s2);

        // 5) Initialize backtracking
        var originalDist = dist;
        var opsArray = new EditOp[originalDist];
        var col = s1.Length;
        var row = s2.Length;
        var nextIndex = originalDist; // we’ll decrement before placing

        // 6) If no edits, we’re done
        if (originalDist == 0)
            return [];

        // 7) Backtrack
        while (row > 0 && col > 0)
        {
            // determine which block & bit offset holds the (col-1) bit
            var bitPos = col - 1;
            var blk = bitPos / 64;
            var off = bitPos % 64;
            var bit = 1UL << off;

            // deletion?
            if ((VPblocks[row - 1][blk] & bit) != 0)
            {
                nextIndex--;
                col--;
                opsArray[nextIndex] = new EditOp
                {
                    EditType = EditType.DELETE,
                    SourcePos = col + prefixLen,
                    DestPos = row + prefixLen
                };
            }
            else
            {
                row--;
                // insertion?
                if (row > 0 && (VNblocks[row - 1][blk] & bit) != 0)
                {
                    nextIndex--;
                    opsArray[nextIndex] = new EditOp
                    {
                        EditType = EditType.INSERT,
                        SourcePos = col + prefixLen,
                        DestPos = row + prefixLen
                    };
                }
                else
                {
                    // move diagonally
                    col--;
                    // replace?
                    if (!EqualityComparer<T>.Default.Equals(s1[col], s2[row]))
                    {
                        nextIndex--;
                        opsArray[nextIndex] = new EditOp
                        {
                            EditType = EditType.REPLACE,
                            SourcePos = col + prefixLen,
                            DestPos = row + prefixLen
                        };
                    }
                }
            }
        }

        // any remaining deletes
        while (col > 0)
        {
            nextIndex--;
            col--;
            opsArray[nextIndex] = new EditOp
            {
                EditType = EditType.DELETE,
                SourcePos = col + prefixLen,
                DestPos = row + prefixLen
            };
        }
        // any remaining inserts
        while (row > 0)
        {
            nextIndex--;
            row--;
            opsArray[nextIndex] = new EditOp
            {
                EditType = EditType.INSERT,
                SourcePos = col + prefixLen,
                DestPos = row + prefixLen
            };
        }

        return opsArray;
    }

    /// <summary>
    /// Computes the maximum possible Levenshtein distance between two sequences given the operation costs.
    /// </summary>
    /// <param name="len1">Length of the first sequence.</param>
    /// <param name="len2">Length of the second sequence.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <returns>The maximum possible Levenshtein distance.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LevenshteinMaximum(int len1, int len2, int insertCost, int deleteCost, int replaceCost)
    {
        // Cost of deleting all of s1 then inserting all of s2
        var totalDelIns = len1 * deleteCost + len2 * insertCost;

        // Cost of replacing common prefix and handling extra characters
        var common = len1 < len2 ? len1 : len2;
        var extraCost = len1 >= len2
            ? (len1 - len2) * deleteCost
            : (len2 - len1) * insertCost;

        var replaceAndDiff = common * replaceCost + extraCost;

        // Return the smaller of the two worst-case scenarios
        return totalDelIns < replaceAndDiff ? totalDelIns : replaceAndDiff;
    }

    /// <summary>
    /// Computes the Myers bit-parallel VP/VN matrices and final edit distance for patterns of arbitrary length.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="pattern">Pattern sequence (any length).</param>
    /// <param name="text">Text sequence.</param>
    /// <returns>Tuple of (distance, VP matrix, VN matrix).</returns>
    public static (int Distance, List<ulong[]> VP, List<ulong[]> VN) MatrixMultipleULongs<T>(ReadOnlySpan<T> pattern, ReadOnlySpan<T> text) where T : IEquatable<T>
    {
        var m = pattern.Length;
        if (m == 0)
            return (text.Length, new List<ulong[]>(), new List<ulong[]>());

        // Number of 64‐bit blocks needed to cover the pattern
        var blocks = (m + 63) / 64;

        // Initial VP = all 1s in those m bits, VN = 0
        var VP = new ulong[blocks];
        var VN = new ulong[blocks];
        for (var i = 0; i < blocks; i++)
        {
            // For all but the last block, fill with 0xFFFFFFFFFFFFFFFF
            // For the last block, only the low (m % 64) bits are 1
            if (i < blocks - 1 || m % 64 == 0)
                VP[i] = ulong.MaxValue;
            else
                VP[i] = (1UL << (m % 64)) - 1;
            VN[i] = 0UL;
        }

        // Mask to extract the highest‐order bit of the full m‐bit vector
        var lastBlk = blocks - 1;
        var topBitPos = (m - 1) % 64;
        var topBitMask = 1UL << topBitPos;

        // Build the “block” table: for each character, which bit(s) in each block it sets
        using var blockTable = PatternMatchVector.Create(pattern);

        var currDist = m;
        var matrixVP = new List<ulong[]>();
        var matrixVN = new List<ulong[]>();

        // Process each character of the text
        for (var i = 0; i < text.Length; i++)
        {
            // 1) Load the pattern‐mask for c, or zeros if not present
            var X = blockTable.GetOrZero(text[i]);

            // 2) Compute/update in one loop (D0/HP/HN + shift + VP/VN)
            ulong carry = 0;
            ulong carryHP = 1, carryHN = 0;
            for (var b = 0; b < blocks; b++)
            {
                var pv = VP[b];
                var vn = VN[b];
                var x = X[b] | vn;
                var xAndVp = X[b] & pv;

                // big‐integer add: (X & VP) + VP + carry
                var t = unchecked(xAndVp + pv);
                var c1 = t < xAndVp ? 1UL : 0UL;
                var sum = unchecked(t + carry);
                var c2 = sum < t ? 1UL : 0UL;
                carry = c1 | c2;

                var d0 = (sum ^ pv) | x;
                var hp = vn | ~(d0 | pv);
                var hn = d0 & pv;

                if (b == lastBlk)
                {
                    if ((hp & topBitMask) != 0) currDist++;
                    if ((hn & topBitMask) != 0) currDist--;
                }

                var nextCarryHP = hp >> 63;
                var nextCarryHN = hn >> 63;
                hp = (hp << 1) | carryHP;
                hn = (hn << 1) | carryHN;

                VP[b] = hn | ~(d0 | hp);
                VN[b] = hp & d0;

                carryHP = nextCarryHP;
                carryHN = nextCarryHN;
            }

            // 7) Keep a snapshot of VP/VN for this character
            matrixVP.Add((ulong[])VP.Clone());
            matrixVN.Add((ulong[])VN.Clone());
        }

        return (currDist, matrixVP, matrixVN);
    }

    /// <summary>
    /// Computes the Myers bit-parallel VP/VN matrices and final edit distance for patterns up to 64 elements.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">Pattern sequence (≤ 64 elements).</param>
    /// <param name="s2">Text sequence.</param>
    /// <returns>Tuple of (distance, VP matrix, VN matrix).</returns>
    public static (int Distance, List<ulong[]> VP, List<ulong[]> VN) MatrixSingleULong<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        if (s1.IsEmpty)
            return (s2.Length, [], []);

        if (s1.Length > 64)
            throw new ArgumentException("Pattern too long for 64-bit bit-parallel algorithm.", nameof(s1));

        // Initial bitmasks
        var VP = (1UL << s1.Length) - 1;
        ulong VN = 0;
        var currDist = s1.Length;
        var mask = 1UL << (s1.Length - 1);

        // Build the “block” table: for each character in s1, which bit(s) it sets
        using var blockTable = PatternMatchVector.Create(s1);

        var matrixVP = new List<ulong[]>();
        var matrixVN = new List<ulong[]>();

        for (var i = 0; i < s2.Length; i++)
        {
            var PMj = blockTable.GetOrZero(s2[i])[0];

            // Step 1: D0 = (((PMj & VP) + VP) ^ VP) | PMj | VN
            // Use unchecked so addition wraps modulo 2^64
            var X = PMj;
            var D0 = unchecked(((X & VP) + VP) ^ VP) | X | VN;

            // Step 2: HP = VN | ~(D0 | VP);  HN = D0 & VP
            var HP = VN | ~(D0 | VP);
            var HN = D0 & VP;

            // Step 3: adjust distance by looking at the high bit
            if ((HP & mask) != 0) currDist++;
            if ((HN & mask) != 0) currDist--;

            // Step 4: shift and recompute VP, VN
            HP = (HP << 1) | 1UL;
            HN <<= 1;
            VP = HN | ~(D0 | HP);
            VN = HP & D0;

            matrixVP.Add([VP]);
            matrixVN.Add([VN]);
        }

        return (currDist, matrixVP, matrixVN);
    }

    /// <summary>
    /// Computes the normalized Levenshtein distance in [0, 1].
    /// </summary>
    /// <param name="source">Source string.</param>
    /// <param name="target">Target string.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <param name="scoreCutoff">Optional maximum normalized distance. A distance above it is returned as 1.</param>
    /// <returns>Normalized distance (0 = identical, 1 = completely different).</returns>
    public static double NormalizedDistance(
        ReadOnlySpan<char> source, ReadOnlySpan<char> target,
        int insertCost = 1, int deleteCost = 1, int replaceCost = 1,
        double? scoreCutoff = null)
    {
        int len1 = source.Length, len2 = target.Length;
        if (len1 == 0 && len2 == 0) return DistanceCutoff.NormalizedDistance(0.0, scoreCutoff);
        var maximum = LevenshteinMaximum(len1, len2, insertCost, deleteCost, replaceCost);
        if (maximum == 0) return DistanceCutoff.NormalizedDistance(0.0, scoreCutoff);

        int? maxDistance = null;
        if (scoreCutoff.HasValue)
        {
            int k = MaxDistanceForNormalizedCutoff(maximum, scoreCutoff.Value, similarity: false);
            if (k < 0) return 1;
            if (k < maximum) maxDistance = k;
        }

        var dist = Distance(source, target, insertCost, deleteCost, replaceCost, maxDistance);
        var nd = dist / (double)maximum;
        return DistanceCutoff.NormalizedDistance(nd, scoreCutoff);
    }

    /// <summary>
    /// Computes the normalized Levenshtein distance for two strings.
    /// </summary>
    /// <param name="source">Source string.</param>
    /// <param name="target">Target string.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <param name="scoreCutoff">Optional maximum normalized distance. A distance above it is returned as 1.</param>
    /// <returns>Normalized distance (0 = identical, 1 = completely different).</returns>
    public static double NormalizedDistance(
        string source, string target,
        int insertCost = 1, int deleteCost = 1, int replaceCost = 1,
        double? scoreCutoff = null)
        => NormalizedDistance(source.AsSpan(), target.AsSpan(), insertCost, deleteCost, replaceCost, scoreCutoff);

    /// <summary>
    /// Computes the normalized Levenshtein similarity in [0, 1] (1 - normalized distance).
    /// </summary>
    /// <param name="source">Source string.</param>
    /// <param name="target">Target string.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <param name="scoreCutoff">Optional minimum normalized similarity. A similarity below it is returned as 0.</param>
    /// <returns>Normalized similarity (1 = identical, 0 = completely different).</returns>
    public static double NormalizedSimilarity(
        ReadOnlySpan<char> source, ReadOnlySpan<char> target,
        int insertCost = 1, int deleteCost = 1, int replaceCost = 1,
        double? scoreCutoff = null)
    {
        int len1 = source.Length, len2 = target.Length;
        if (scoreCutoff.HasValue && (len1 != 0 || len2 != 0))
        {
            var maximum = LevenshteinMaximum(len1, len2, insertCost, deleteCost, replaceCost);
            if (maximum != 0)
            {
                int k = MaxDistanceForNormalizedCutoff(maximum, scoreCutoff.Value, similarity: true);
                if (k < 0) return 0;
                if (k < maximum)
                {
                    var dist = Distance(source, target, insertCost, deleteCost, replaceCost, k);
                    return DistanceCutoff.NormalizedSimilarity(1.0 - dist / (double)maximum, scoreCutoff);
                }
            }
        }

        var nd = NormalizedDistance(source, target, insertCost, deleteCost, replaceCost);
        return DistanceCutoff.NormalizedSimilarity(1.0 - nd, scoreCutoff);
    }

    /// <summary>
    /// Largest distance whose normalized distance (or similarity) still meets the
    /// cutoff, evaluated with the same floating-point steps as the result, or -1
    /// when none does. A NaN cutoff filters nothing and gives <paramref name="maximum"/>.
    /// </summary>
    internal static int MaxDistanceForNormalizedCutoff(int maximum, double scoreCutoff, bool similarity)
    {
        if (double.IsNaN(scoreCutoff))
            return maximum;

        bool Meets(long d) => similarity
            ? 1.0 - d / (double)maximum >= scoreCutoff
            : !(d / (double)maximum > scoreCutoff);

        double estimate = similarity ? (1 - scoreCutoff) * maximum : scoreCutoff * maximum;
        long k = estimate >= maximum ? maximum : estimate < 0 ? -1 : (long)Math.Floor(estimate);
        while (k < maximum && Meets(k + 1)) k++;
        while (k >= 0 && !Meets(k)) k--;
        return (int)k;
    }

    /// <summary>
    /// Computes the normalized Levenshtein similarity for two strings.
    /// </summary>
    /// <param name="source">Source string.</param>
    /// <param name="target">Target string.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <param name="scoreCutoff">Optional minimum normalized similarity. A similarity below it is returned as 0.</param>
    /// <returns>Normalized similarity (1 = identical, 0 = completely different).</returns>
    public static double NormalizedSimilarity(
        string source, string target,
        int insertCost = 1, int deleteCost = 1, int replaceCost = 1,
        double? scoreCutoff = null)
        => NormalizedSimilarity(source.AsSpan(), target.AsSpan(), insertCost, deleteCost, replaceCost, scoreCutoff);

    /// <summary>
    /// Computes the Levenshtein similarity (maximum possible distance minus actual distance).
    /// </summary>
    /// <param name="source">Source string.</param>
    /// <param name="target">Target string.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <param name="scoreCutoff">Optional minimum similarity. A similarity below it is returned as 0.</param>
    /// <returns>The Levenshtein similarity score.</returns>
    public static int Similarity(
        ReadOnlySpan<char> source, ReadOnlySpan<char> target,
        int insertCost = 1, int deleteCost = 1, int replaceCost = 1,
        int? scoreCutoff = null)
    {
        int len1 = source.Length, len2 = target.Length;
        var maximum = LevenshteinMaximum(len1, len2, insertCost, deleteCost, replaceCost);
        if (scoreCutoff > maximum)
            return 0;
        // similarity >= cutoff exactly when distance <= maximum - cutoff.
        int? maxDistance = scoreCutoff.HasValue ? maximum - Math.Max(0, scoreCutoff.Value) : null;
        var dist = Distance(source, target, insertCost, deleteCost, replaceCost, maxDistance);
        return DistanceCutoff.Similarity(maximum - dist, scoreCutoff);
    }

    /// <summary>
    /// Computes the Levenshtein similarity for two strings.
    /// </summary>
    /// <param name="source">Source string.</param>
    /// <param name="s2">Target string.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <param name="scoreCutoff">Optional minimum similarity. A similarity below it is returned as 0.</param>
    /// <returns>The Levenshtein similarity score.</returns>
    public static int Similarity(
        string source, string s2,
        int insertCost = 1, int deleteCost = 1, int replaceCost = 1,
        int? scoreCutoff = null)
        => Similarity(source.AsSpan(), s2.AsSpan(), insertCost, deleteCost, replaceCost, scoreCutoff);

    /// <summary>
    /// Computes the Levenshtein distance between two sequences with custom operation costs using a dynamic programming approach.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="source">Source sequence.</param>
    /// <param name="target">Target sequence.</param>
    /// <param name="insertCost">Cost of an insertion.</param>
    /// <param name="deleteCost">Cost of a deletion.</param>
    /// <param name="replaceCost">Cost of a replacement.</param>
    /// <returns>The Levenshtein distance.</returns>
    private static int GenericDistance<T>(
        ReadOnlySpan<T> source, ReadOnlySpan<T> target,
        int insertCost, int deleteCost, int replaceCost) where T : IEquatable<T>
    {
        var len1 = source.Length;
        // allocate a single row of len1+1
        Span<int> row = new int[len1 + 1];
        // initial: cost of deleting all of s1's prefix
        for (var i = 0; i <= len1; i++)
            row[i] = i * deleteCost;

        for (var index = 0; index < target.Length; index++)
        {
            var prev = row[0];
            row[0] += insertCost;
            for (var i = 0; i < len1; i++)
            {
                var curr = row[i + 1];
                var cost = prev;
                if (!EqualityComparer<T>.Default.Equals(source[i], target[index]))
                {
                    var del = row[i] + deleteCost;
                    var ins = row[i + 1] + insertCost;
                    var rep = prev + replaceCost;
                    cost = del < ins
                        ? del < rep ? del : rep
                        : ins < rep
                            ? ins
                            : rep;
                }

                prev = curr;
                row[i + 1] = cost;
            }

        }

        return row[len1];
    }

    /// <summary>
    /// Computes the Myers bit-parallel VP/VN matrices and final edit distance, dispatching to the appropriate implementation.
    /// </summary>
    /// <typeparam name="T">Element type, must implement IEquatable&lt;T&gt;.</typeparam>
    /// <param name="s1">Pattern sequence.</param>
    /// <param name="s2">Text sequence.</param>
    /// <returns>Tuple of (distance, VP matrix, VN matrix).</returns>
    private static (int Distance, List<ulong[]> VP, List<ulong[]> VN) Matrix<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : IEquatable<T>
    {
        return s1.Length <= 64
            ? MatrixSingleULong(s1, s2)
            : MatrixMultipleULongs(s1, s2);
    }

    /// <summary>
    /// True when the Ukkonen band for <paramref name="maxDistance"/> covers fewer
    /// words per row than the pattern of <paramref name="m"/> elements, so banding
    /// saves work. The one- and two-word kernels are not banded.
    /// </summary>
    internal static bool IsBandNarrower(int m, int n, int maxDistance)
    {
        if (maxDistance < 0 || maxDistance < Math.Abs(m - n))
            return false;
        int words = (m + 63) >> 6;
        if (words < 3)
            return false;
        return ((long)maxDistance + 1) / 64 + 2 < words;
    }

    /// <summary>
    /// State of the banded Myers/Hyyrö distance. An alignment of cost at most k
    /// passes through cell (i, j) only when |j - i| + |(m - j) - (n - i)| &lt;= k,
    /// that is when j - i lies in [ceil((m - n - k) / 2), floor((m - n + k) / 2)].
    /// After text element r (row r + 1) only the words holding pattern bits
    /// [r + Lo, r + Hi] are updated.
    ///
    /// Words above the band keep their state; the first updated word takes the
    /// horizontal input of the top row (+1), which can only overstate the cells
    /// it feeds. A word below the band starts, when the band reaches it, from
    /// the score of the word above plus one per bit, which also overstates.
    /// Every computed value is therefore the cost of some alignment, and cells
    /// on an optimal alignment of cost at most k are exact: the distance is
    /// exact when it is at most k and above k otherwise.
    /// </summary>
    internal ref struct LevenshteinBand
    {
        private readonly Span<ulong> _vp;
        private readonly Span<ulong> _vn;
        private readonly Span<int> _scores;
        private readonly int _m;
        private readonly int _words;
        private readonly int _scoreShift;
        private readonly long _lo;
        private readonly long _hi;
        private int _active;

        internal LevenshteinBand(Span<ulong> vp, Span<ulong> vn, Span<int> scores, int m, int n, int maxDistance)
        {
            _vp = vp;
            _vn = vn;
            _scores = scores;
            _m = m;
            _words = (m + 63) >> 6;
            _scoreShift = (m - 1) & 63;
            long d = (long)m - n;
            _lo = -((maxDistance - d) >> 1);
            _hi = (d + maxDistance) >> 1;
            _active = -1;

            int tail = m & 63;
            vp.Fill(ulong.MaxValue);
            if (tail != 0) vp[_words - 1] = (1UL << tail) - 1;
            vn.Clear();
            // Row 0: D[0][j] = j at the bottom bit of each word.
            for (int b = 0; b < _words; b++)
                scores[b] = Math.Min((b + 1) << 6, m);
        }

        internal int Distance => _scores[_words - 1];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Word(long bit) => (int)(Math.Max(0, Math.Min(bit, _m - 1)) >> 6);

        /// <summary>Words to update for text element <paramref name="row"/>; activates new words below.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Range(int row, out int first, out int last)
        {
            first = Word(row + _lo);
            last = Word(row + _hi);
            while (_active < last)
            {
                _active++;
                if (_active > 0)
                    _scores[_active] = _scores[_active - 1] + Math.Min(64, _m - (_active << 6));
            }
        }

        /// <summary>Advances words [first, last] by one text element with match masks <paramref name="pms"/> (all words).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Advance(ReadOnlySpan<ulong> pms, int first, int last)
        {
            ulong carry = 0, hpIn = 1, hnIn = 0;
            for (int b = first; b <= last; b++)
            {
                ulong vp = _vp[b], vn = _vn[b];
                ulong x = pms[b] | vn;
                ulong u = x & vp;
                ulong sum = unchecked(vp + u + carry);
                carry = LongestCommonSubsequence.AddCarry(vp, u, sum);
                ulong d0 = (sum ^ vp) | x;
                ulong hp = vn | ~(d0 | vp);
                ulong hn = d0 & vp;
                int bit = b == _words - 1 ? _scoreShift : 63;
                _scores[b] += (int)((hp >> bit) & 1) - (int)((hn >> bit) & 1);
                ulong hpOut = hp >> 63, hnOut = hn >> 63;
                hp = (hp << 1) | hpIn;
                hn = (hn << 1) | hnIn;
                _vp[b] = hn | ~(d0 | hp);
                _vn[b] = hp & d0;
                hpIn = hpOut;
                hnIn = hnOut;
            }
        }
    }

    // mbleven (as in RapidFuzz's levenshtein_mbleven2018): for each cutoff and
    // length difference, the edit scripts that can stay within the cutoff.
    // Each script is read two bits at a time at every mismatch: bit 0 advances
    // the longer input (deletion), bit 1 the shorter (insertion), both a
    // substitution.
    private static readonly byte[][] MbLevenScripts =
    {
        // cutoff 2: length difference 0, 1, 2
        new byte[] { 0x0F, 0x09, 0x06 },
        new byte[] { 0x0D, 0x07 },
        new byte[] { 0x05 },
        // cutoff 3: length difference 0, 1, 2, 3
        new byte[] { 0x3F, 0x27, 0x2D, 0x39, 0x36, 0x1E, 0x1B },
        new byte[] { 0x3D, 0x37, 0x1F, 0x25, 0x19, 0x16 },
        new byte[] { 0x35, 0x1D, 0x17 },
        new byte[] { 0x15 },
    };

    /// <summary>
    /// Uniform Levenshtein distance of inputs without a common prefix or
    /// suffix when it is at most <paramref name="maxDistance"/> (0 to 3),
    /// otherwise <paramref name="maxDistance"/> + 1.
    /// </summary>
    internal static int MbLeven<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2, int maxDistance) where T : IEquatable<T>
    {
        if (s1.Length < s2.Length)
        {
            var swap = s1;
            s1 = s2;
            s2 = swap;
        }
        int len1 = s1.Length, len2 = s2.Length;
        int lengthDifference = len1 - len2;
        if (len2 == 0) return len1 <= maxDistance ? len1 : maxDistance + 1;
        if (lengthDifference > maxDistance) return maxDistance + 1;
        // Both inputs are non-empty and differ at both ends.
        if (maxDistance == 0) return 1;
        if (maxDistance == 1) return lengthDifference == 0 && len1 == 1 ? 1 : 2;

        byte[] scripts = MbLevenScripts[maxDistance == 2 ? lengthDifference : 3 + lengthDifference];
        int best = maxDistance + 1;
        foreach (byte script in scripts)
        {
            int ops = script, i = 0, j = 0, distance = 0;
            while (i < len1 && j < len2)
            {
                if (s1[i].Equals(s2[j]))
                {
                    i++;
                    j++;
                    continue;
                }
                distance++;
                if (ops == 0) break;
                if ((ops & 1) != 0) i++;
                if ((ops & 2) != 0) j++;
                ops >>= 2;
            }
            distance += len1 - i + len2 - j;
            if (distance < best) best = distance;
        }
        return best <= maxDistance ? best : maxDistance + 1;
    }

    /// <summary>
    /// True when the diagonal band of <paramref name="maxDistance"/> fits in one
    /// 64-bit word (2k + 1 &lt;= 64) for a pattern longer than one word, so
    /// <see cref="SmallBand"/> applies.
    /// </summary>
    internal static bool UseSmallBand(int m, int n, int maxDistance) =>
        m > 64 && maxDistance >= 0 && maxDistance <= 31 && Math.Abs(m - n) <= maxDistance;

    /// <summary>
    /// Hyyrö's (2003) banded bit-parallel Levenshtein in a single word, as in
    /// RapidFuzz's hyrroe2003_small_band. Bit 63 of the word follows the
    /// diagonal cell D[i + 1][i + 1 + k] (pattern position i + k), and the
    /// word holds the 2k + 1 band cells below it; each step shifts the band
    /// down the pattern by one, so the match mask of the text element is read
    /// as a 64-bit window starting at pattern position i + k + 1 - 64. Along
    /// the diagonal the score grows by 0 or 1. Once the diagonal reaches the last
    /// pattern position (after m - k steps) the tracked cell moves along the
    /// last row, one bit lower per step, to D[m][n].
    ///
    /// The tracked score can drop by at most one per remaining text element
    /// on the last row, so once it exceeds 2k + n - m no alignment of cost at
    /// most k remains and the walk stops. Requires m &gt; k, |m - n| &lt;= k and
    /// 2k + 1 &lt;= 64; returns k + 1 for distances above k.
    /// </summary>
    internal ref struct SmallBand
    {
        private readonly int _words;
        private readonly int _diagonalSteps;
        private readonly int _breakScore;
        private readonly int _maxDistance;
        private ulong _vp;
        private ulong _vn;
        private ulong _horizontalMask;
        private int _startPos;
        private int _row;
        private int _distance;

        internal SmallBand(int m, int n, int maxDistance)
        {
            _words = (m + 63) >> 6;
            _maxDistance = maxDistance;
            _diagonalSteps = m - maxDistance;
            _breakScore = 2 * maxDistance + n - m;
            _vp = ulong.MaxValue << (64 - maxDistance - 1);
            _vn = 0;
            _horizontalMask = 1UL << 62;
            _startPos = maxDistance + 1 - 64;
            _row = 0;
            _distance = maxDistance;
        }

        internal int Distance => _distance;

        /// <summary>Advances by one text element with match masks <paramref name="pm"/> (all pattern words); false once the distance exceeds k.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool Step(ReadOnlySpan<ulong> pm)
        {
            ulong x;
            int start = _startPos;
            if (start < 0)
            {
                x = pm[0] << -start;
            }
            else
            {
                int word = start >> 6, shift = start & 63;
                x = pm[word] >> shift;
                if (shift != 0 && word + 1 < _words) x |= pm[word + 1] << (64 - shift);
            }

            ulong vp = _vp, vn = _vn;
            ulong d0 = (((x & vp) + vp) ^ vp) | x | vn;
            ulong hp = vn | ~(d0 | vp);
            ulong hn = d0 & vp;

            if (_row < _diagonalSteps)
            {
                _distance += (int)(~d0 >> 63);
            }
            else
            {
                _distance += (hp & _horizontalMask) != 0 ? 1 : 0;
                _distance -= (hn & _horizontalMask) != 0 ? 1 : 0;
                _horizontalMask >>= 1;
            }

            _vp = hn | ~((d0 >> 1) | hp);
            _vn = (d0 >> 1) & hp;
            _startPos = start + 1;
            _row++;

            if (_distance > _breakScore)
            {
                _distance = _maxDistance + 1;
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Uniform Levenshtein distance when it is at most <paramref name="maxDistance"/>;
    /// otherwise some value above it. Long patterns run the banded kernel.
    /// </summary>
    internal static int Distance<T>(IPatternMatchVector<T> sourceVector, ReadOnlySpan<T> target, int maxDistance)
        where T : IEquatable<T>
    {
        if (typeof(T) == typeof(char) && sourceVector is PatternMatchVectorChar chars)
            return chars.LevenshteinDistance(target, maxDistance);

        if (UseSmallBand(sourceVector.Length, target.Length, maxDistance))
        {
            var small = new SmallBand(sourceVector.Length, target.Length, maxDistance);
            for (int i = 0; i < target.Length; i++)
                if (!small.Step(sourceVector.GetOrZero(target[i]))) break;
            return small.Distance;
        }

        if (!IsBandNarrower(sourceVector.Length, target.Length, maxDistance))
            return Distance(sourceVector, target);

        int m = sourceVector.Length;
        int words = (m + 63) >> 6;
        ulong[] masks = ArrayPool<ulong>.Shared.Rent(2 * words);
        int[] scores = ArrayPool<int>.Shared.Rent(words);
        try
        {
            var band = new LevenshteinBand(masks.AsSpan(0, words), masks.AsSpan(words, words),
                scores.AsSpan(0, words), m, target.Length, maxDistance);
            for (int i = 0; i < target.Length; i++)
            {
                band.Range(i, out int first, out int last);
                band.Advance(sourceVector.GetOrZero(target[i]), first, last);
            }
            return band.Distance;
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(masks);
            ArrayPool<int>.Shared.Return(scores);
        }
    }

    /// <summary>
    /// Computes the Levenshtein distance (Myers’s bit‐parallel over >64 bits).
    /// Uses a dictionary to store per‐character bitmasks rented from ArrayPool, and uses stackalloc if
    /// 6*blocks ≤ STACKALLOC_THRESHOLD_ULONGS; otherwise allocates a new ulong[] on the heap for the six lanes.
    /// </summary>
    private static int DistanceMultipleULongs<T>(IPatternMatchVector<T> sourceVector,
        ReadOnlySpan<T> target) where T : IEquatable<T>
    {
        var m = sourceVector.Length;
        if (m == 0)
        {
            return target.Length;
        }

        // Number of 64‐bit blocks needed to cover pattern length m
        var blocks = (m + 63) >> 6;
        var totalScratch = 2 * blocks;
        var scratchArray = ArrayPool<ulong>.Shared.Rent(totalScratch);
        try
        {
            var result = DistanceMultipleULongsImpl(sourceVector, target, m, blocks, scratchArray);
            return result;
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(scratchArray);
        }
    }


    // ─────────────────────────────────────────────────────────────────────────────
    // Shared implementation that uses the precomputed dictionary of masks.
    // 'scratch' must have Length == 2 * blocks. It is partitioned into two lanes:
    //   scratch[0..blocks)       → VP
    //   scratch[blocks..2*blocks)→ VN
    // ─────────────────────────────────────────────────────────────────────────────
    private static int DistanceMultipleULongsImpl<T>(IPatternMatchVector<T> sourceVector, 
        ReadOnlySpan<T> target,
        int m,
        int blocks,
        Span<ulong> scratch) where T : IEquatable<T>
    {
        // Partition scratch into two spans of length = blocks
        var VP = scratch.Slice(0 * blocks, blocks);
        var VN = scratch.Slice(1 * blocks, blocks);

        // Initialize VP (low m bits = 1) and VN = 0
        for (var b = 0; b < blocks; b++)
        {
            if (b < blocks - 1)
            {
                VP[b] = ulong.MaxValue;
            }
            else
            {
                var rem = m - ((blocks - 1) << 6);
                VP[b] = (rem == 64) ? ulong.MaxValue : ((1UL << rem) - 1);
            }
            VN[b] = 0UL;
        }

        var scoreShift = (m - 1) & 63;
        var dist = m;

        for (var i = 0; i < target.Length; i++)
        {
            // Look up the precomputed bitmask array, or use zeroMask if not found
            var PMitem = sourceVector.GetOrZero(target[i]);

            // Update in one loop (D0/HP/HN + shift + VP/VN)
            var carry = 0UL;
            var carryHP = 1UL;
            var carryHN = 0UL;
            var hpLast = 0UL;
            var hnLast = 0UL;
            for (var b = 0; b < blocks; b++)
            {
                var pm = PMitem[b];
                var vp = VP[b];
                var vn = VN[b];
                var x = pm | vn;
                var tmp = x & vp;

                // tmp + vp
                var sum1 = tmp + vp;
                var c1 = (sum1 < tmp) ? 1UL : 0UL;
                // sum1 + carry
                var sum = sum1 + carry;
                var c2o = (sum < sum1) ? 1UL : 0UL;
                carry = c1 | c2o;

                var d0 = (sum ^ vp) | x;
                var hp = vn | ~(d0 | vp);
                var hn = d0 & vp;

                // Branch-free: the sign of the update depends on the data.
                hpLast = hp;
                hnLast = hn;

                var hpHigh = hp >> 63;
                var hnHigh = hn >> 63;

                hp = (hp << 1) | carryHP;
                hn = (hn << 1) | carryHN;

                VP[b] = hn | ~(d0 | hp);
                VN[b] = hp & d0;

                carryHP = hpHigh;
                carryHN = hnHigh;
            }

            dist += (int)((hpLast >> scoreShift) & 1) - (int)((hnLast >> scoreShift) & 1);
        }

        return dist;
    }

    private static int DistanceSingleULong<T>(IPatternMatchVector<T> sourceVector, ReadOnlySpan<T> target) where T : IEquatable<T>
    {
        var m = sourceVector.Length;
        if (m == 0) return target.Length;

        // initial bitmask: lower m bits set
        var VP = m < 64 ? (1UL << m) - 1 : ulong.MaxValue;
        ulong VN = 0;
        var scoreShift = m - 1;
        var dist = m;

        for (var i = 0; i < target.Length; i++)
        {
            var PM = sourceVector.GetOrZero(target[i])[0];

            // Myers bit-parallel update
            var X = PM | VN;
            var D0 = (((X & VP) + VP) ^ VP) | X;
            D0 |= VN;
            var HP = VN | ~(D0 | VP);
            var HN = D0 & VP;

            // Branch-free: the sign of the update depends on the data.
            dist += (int)((HP >> scoreShift) & 1) - (int)((HN >> scoreShift) & 1);

            // shift in
            HP = (HP << 1) | 1;
            HN <<= 1;
            VP = HN | ~(D0 | HP);
            VN = HP & D0;
        }

        return dist;
    }
}

using System;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.Utils;

/// <summary>
/// Cutoff semantics of the distance APIs (as in RapidFuzz): a distance above the
/// cutoff becomes <c>cutoff + 1</c> (normalized: 1) and a similarity below it 0.
/// </summary>
internal static class DistanceCutoff
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Distance(int distance, int? scoreCutoff) =>
        scoreCutoff.HasValue && distance > scoreCutoff.Value ? scoreCutoff.Value + 1 : distance;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Similarity(int similarity, int? scoreCutoff) =>
        scoreCutoff.HasValue && similarity < scoreCutoff.Value ? 0 : similarity;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double NormalizedDistance(double distance, double? scoreCutoff) =>
        scoreCutoff.HasValue && distance > scoreCutoff.Value ? 1 : distance;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double NormalizedSimilarity(double similarity, double? scoreCutoff) =>
        scoreCutoff.HasValue && similarity < scoreCutoff.Value ? 0 : similarity;

    /// <summary>
    /// True when a lower bound of the distance already exceeds the cutoff, so the
    /// distance itself need not be computed.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Exceeds(long distanceLowerBound, int? scoreCutoff) =>
        scoreCutoff.HasValue && distanceLowerBound > scoreCutoff.Value;
}

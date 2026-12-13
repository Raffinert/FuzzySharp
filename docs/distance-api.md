# Distance APIs

[README](../README.md) · [Algorithms](algorithms.md) · [Extraction](extraction.md) · [Performance](performance.md) · [Custom scorers](custom-scorers.md)

```csharp
using Raffinert.FuzzySharp;
using Raffinert.FuzzySharp.Edits;
```

## Levenshtein Distance API

<p align="right"><a href="https://dotnetfiddle.net/JzzcwS">Run .NET fiddle</a></p>

Low-level access to the bit-parallel Levenshtein distance implementation:

```csharp
// Edit distance
int distance = Levenshtein.Distance("kitten", "sitting");
// 3

// Normalized similarity (1.0 = identical, 0.0 = completely different)
double similarity = Levenshtein.NormalizedSimilarity("kitten", "sitting");
// 0.5714285714285714

// With a cutoff: a distance above it is returned as scoreCutoff + 1
int capped = Levenshtein.Distance("kitten", "sitting", scoreCutoff: 2);
// 3

// Edit operations to transform one string into another
EditOp[] ops = Levenshtein.GetEditOps("kitten", "sitting");
// [REPLACE(0, 0), REPLACE(4, 4), INSERT(6, 6)]
```

A tight cutoff can restrict computation to a band of the bit-parallel matrix when applicable, making long similar inputs faster to compare.

## Other Distance Metrics

`OSA`, `DamerauLevenshtein`, `Jaro`, `JaroWinkler`, `Hamming`, `Prefix` and `Postfix` follow RapidFuzz and have the same `Distance`, `Similarity`, `NormalizedDistance` and `NormalizedSimilarity` methods, with an optional `scoreCutoff`:

```csharp
int osa = OSA.Distance("CA", "ABC");
// 3 (no substring is edited twice)
int damerau = DamerauLevenshtein.Distance("CA", "ABC");
// 2
double jaro = Jaro.Similarity("MARTHA", "MARHTA");
// 0.944...
double jaroWinkler = JaroWinkler.Similarity("MARTHA", "MARHTA");             // prefixWeight: 0.1
// 0.961...
int hamming = Hamming.Distance("karolin", "kathrin");
// 3 (different lengths count the extra elements as mismatches; pad: false throws instead)
int prefix = Prefix.Similarity("prefix", "prelude");
// 3
int postfix = Postfix.Similarity("walking", "talking");
// 6
```

## Instance Distance Classes

The `Levenshtein`, `Indel`, `LongestCommonSubsequence`, `Jaro` and `JaroWinkler` classes also offer an **instance API** for one-to-many comparisons. The constructor precomputes reusable source data (bit masks or a position index, depending on the metric and length). This avoids rebuilding the internal data structure on every comparison, giving a significant speedup when comparing one source against many targets.

All of them implement `IDisposable` -- use `using` to return pooled arrays.

### Levenshtein Instance

<p align="right"><a href="https://dotnetfiddle.net/hxUB72">Run .NET fiddle</a></p>

```csharp
using var lev = new Levenshtein("chicago cubs vs new york mets");

int d1 = lev.DistanceFrom("new york mets vs chicago cubs");
// 22
int d2 = lev.DistanceFrom("atlanta braves vs pittsburgh pirates");
// 26
```

### Indel Instance

<p align="right"><a href="https://dotnetfiddle.net/UkyXk2">Run .NET fiddle</a></p>

Indel distance counts only insertions and deletions (no replacements). `NormalizedSimilarityWith` returns a value between 0.0 (completely different) and 1.0 (identical):

```csharp
using var indel = new Indel("chicago cubs");

int distance = indel.DistanceFrom("chicago white sox");
// 11
double similarity = indel.NormalizedSimilarityWith("chicago white sox");
// 0.6206896551724138
```

A generic variant `IndelT<T>` is available for comparing sequences of any `IEquatable<T>`:

```csharp
using var indel = new IndelT<string>(new[] { "hello", "world" });

int distance = indel.DistanceFrom(new[] { "hello", "there" });
// 2
double similarity = indel.NormalizedSimilarityWith(new[] { "hello", "there" });
// 0.5
```

### LongestCommonSubsequence Instance

<p align="right"><a href="https://dotnetfiddle.net/s60rZT">Run .NET fiddle</a></p>

LCS distance is defined as `max(len1, len2) - LCS_length`:

```csharp
using var lcs = new LongestCommonSubsequence("chicago cubs");

int distance = lcs.DistanceFrom("chicago white sox");
// 8
```

### Jaro and JaroWinkler Instances

`Jaro` and `JaroWinkler` index the source once: 64-bit masks when it has up to 64 characters, a position index otherwise. `SimilarityWith` and `DistanceFrom` return exactly what the static methods return with the source as the first argument, and accept a `scoreCutoff`. Instances are safe to share between threads.

```csharp
using var jaro = new Jaro("MARTHA");
double similarity = jaro.SimilarityWith("MARHTA");
// 0.944...

using var jaroWinkler = new JaroWinkler("MARTHA", prefixWeight: 0.1);
double score = jaroWinkler.SimilarityWith("MARHTA", scoreCutoff: 0.9);
// 0.961...
```

## Score ranges and cutoffs

`Fuzz` and extraction scores use 0–100. Normalized metrics use 0–1; raw integer edit distances count edits or mismatches, and raw Jaro/Jaro-Winkler distance also uses 0–1. A score below a similarity cutoff returns 0. An integer distance above its cutoff returns cutoff + 1; normalized distances and Jaro/Jaro-Winkler distances return 1. These are rejection sentinels, not necessarily exact values.

For generic sequence comparisons, use span-based overloads where available:

```csharp
int d = Indel.Distance<char>("kitten".AsSpan(), "sitting".AsSpan());
int lcs = LongestCommonSubsequence.Similarity<char>("ABCDEF".AsSpan(), "AXCYEF".AsSpan()); // 4
```

Include `using System;` for `AsSpan`. String inputs are compared as UTF-16 code units; choose a different representation or normalize text first if grapheme clusters or canonical Unicode equivalence matter.

---
name: raffinert-fuzzysharp
description: Write C# code with Raffinert.FuzzySharp (NuGet Raffinert.FuzzySharp, namespace Raffinert.FuzzySharp) for fuzzy string matching, similarity scores, best-match search and edit distances. Use instead of the original FuzzySharp package (namespace FuzzySharp, int scores, PreprocessMode).
---

# Raffinert.FuzzySharp

Fast .NET fuzzy string matching in the FuzzyWuzzy/RapidFuzz style. It started as a fork of
[JakeBayer/FuzzySharp](https://github.com/JakeBayer/FuzzySharp) but its API has moved on. Code written for
the original package, or copied from old answers, often does not compile here.

```bash
dotnet add package Raffinert.FuzzySharp
```

Targets .NET Standard 2.0/2.1, .NET Framework 4.5+, .NET Core 3.1 and .NET 6/8/9/10. This guide matches
version 7.x.

## Do not mix it up with the original FuzzySharp

| Original `FuzzySharp` (2.x) | `Raffinert.FuzzySharp` (7.x) |
|---|---|
| package `FuzzySharp`, `using FuzzySharp;` | package `Raffinert.FuzzySharp`, `using Raffinert.FuzzySharp;` |
| scores and cutoffs are `int` | scores and cutoffs are `double` (0 to 100); never cast results to `int` |
| `PreprocessMode.Full` / `PreprocessMode.None` | `StringPreprocessor.Full` / `StringPreprocessor.None`, or any `Func<string, string>` |
| generic `Process.ExtractOne<T>(query, objects, x => x.Name)` | `Process.ExtractOneBy(query, objects, x => x.Name)` (likewise `ExtractTopBy`, `ExtractAllBy`, `ExtractSortedBy`) |
| no cached scorers, no pipelines | `CachedWeightedRatioScorer` and others, `Process.Configure()` pipelines, `Process.Cdist` |
| `partial_ratio` quirks | `PartialRatio` follows RapidFuzz's fixed algorithm, so scores can differ from the original |

Do not reference both packages in one project.

## Namespaces

```csharp
using Raffinert.FuzzySharp;                                     // Fuzz, Process, Levenshtein, Indel, LongestCommonSubsequence, Jaro, JaroWinkler, OSA, DamerauLevenshtein, Hamming, Prefix, Postfix
using Raffinert.FuzzySharp.Extractor;                           // ExtractedResult<T>
using Raffinert.FuzzySharp.PreProcess;                          // StringPreprocessor
using Raffinert.FuzzySharp.SimilarityRatio;                     // ScorerCache
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;              // IRatioScorer, ICachedRatioScorer
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive; // DefaultRatioScorer, PartialRatioScorer, Token*Scorer, CachedDefaultRatioScorer, CachedToken*Scorer
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;    // WeightedRatioScorer, CachedWeightedRatioScorer
using Raffinert.FuzzySharp.Edits;                               // EditOp, OpCode, MatchingBlock
```

## Two strings: `Fuzz`

Every method returns a `double` from 0 to 100 and has three overloads: `(a, b)`,
`(a, b, Func<string, string> preprocessor)` and `(a, b, double scoreCutoff)`.

| Method | Use when |
|---|---|
| `Fuzz.Ratio` | plain similarity of two strings (normalized Indel / LCS) |
| `Fuzz.PartialRatio` | the shorter string should appear inside the longer one |
| `Fuzz.TokenSortRatio` | word order should not matter |
| `Fuzz.TokenSetRatio` | duplicated or extra shared words should not matter |
| `Fuzz.TokenInitialismRatio` | "NASA" vs "National Aeronautics Space Administration" |
| `Fuzz.TokenAbbreviationRatio` | abbreviated words ("bl 420" vs "Baseline section 420") |
| `Fuzz.TokenDifferenceRatio` | compares sorted word lists with whole words as units, so a word is either equal or different |
| `Fuzz.WeightedRatio` | general-purpose default; use it when unsure. It takes the best of scaled `Ratio`, `PartialRatio`, `TokenSortRatio` and `TokenSetRatio` (not the initialism, abbreviation or difference scorers) |

Each token method also has a `Partial*` variant (`PartialTokenSortRatio`, `PartialTokenSetRatio`, and so on).

`Fuzz` compares strings as given, so case and punctuation count. Pass `StringPreprocessor.Full` to
lowercase letters (invariant culture), replace every other non-alphanumeric character with a space and trim
both ends. It does not collapse inner spaces: `"ABC-DEF"` becomes `"abc def"`, but `"ABC---DEF"` becomes
`"abc   def"`, and the extra spaces count in `Ratio`. A null or whitespace-only input becomes `""`.

```csharp
Fuzz.Ratio("new york mets", "NEW YORK METS");                          // < 100
Fuzz.Ratio("new york mets", "NEW YORK METS", StringPreprocessor.Full); // 100
```

With `scoreCutoff`, a score below the cutoff is returned as 0, and built-in scorers skip work for pairs
that cannot reach it:

```csharp
double score = Fuzz.WeightedRatio("new york mets", "atlanta braves", scoreCutoff: 80); // 0
```

## Searching a list: `Process`

```csharp
var choices = new[] { "Atlanta Falcons", "New York Jets", "New York Giants", "Dallas Cowboys" };

ExtractedResult<string> best = Process.ExtractOne("cowboys", choices);
// best.Value == "Dallas Cowboys", best.Score == 90, best.Index == 3

List<ExtractedResult<string>> top = Process.ExtractTop("new york", choices, limit: 2, cutoff: 60).ToList();
```

- Methods: `ExtractOne` (best match, or `null` when nothing reaches `cutoff`), `ExtractTop` (best `limit`,
  default 5, sorted), `ExtractSorted` (all, sorted), `ExtractAll` (all, unsorted). Results with a score
  below `cutoff` are dropped.
- Parameters: `processor` (`Func<string, string>`), `scorer` (`IRatioScorer`), `cutoff` (`double`). Name the
  optional ones, because their positions differ between methods.
- Defaults differ from `Fuzz`: `Process` uses `WeightedRatioScorer` and `StringPreprocessor.Full`.
  Pass `processor: StringPreprocessor.None` to compare raw strings.
- Another scorer: `scorer: ScorerCache.Get<TokenSetScorer>()`. `ScorerCache.Get<T>()` returns a shared
  stateless instance of `DefaultRatioScorer`, `PartialRatioScorer`, `TokenSortScorer`, `TokenSetScorer`,
  `TokenAbbreviationScorer`, `TokenInitialismScorer`, `TokenDifferenceScorer`, `WeightedRatioScorer` or a
  `Partial*` variant.
- Objects: `Process.ExtractOneBy(query, items, x => x.Name)` (also `ExtractTopBy`, `ExtractAllBy`,
  `ExtractSortedBy`). The query can be a string or the same type as the items.
- Results: `ExtractedResult<T>` has the fields `Value`, `Score` (`double`) and `Index` (position in the input).
- `ExtractTop`, `ExtractSorted` and `ExtractAll` return lazy `IEnumerable`s: scoring may run only when you
  enumerate them, and again on every enumeration. Call `.ToList()` once if you use the results more than once.

### Many queries against many choices: `Process.Cdist`

```csharp
double[,] scores = Process.Cdist(queries, choices,
    processor: StringPreprocessor.Full, maxDegreeOfParallelism: -1);
```

Returns `double[queries.Count, choices.Count]`. Like RapidFuzz's `cdist`, its defaults are
`DefaultRatioScorer` (simple ratio) and **no** preprocessing. With `DefaultRatioScorer` on .NET 8+ and hardware
that accelerates `Vector256`, queries of up to 64 characters share one 256-bit vector: 16 queries of up to
16 characters, 8 of up to 32, or 4 of up to 64. Longer queries use a cached scorer per query.

## Reusing work: cached scorers, instances and pipelines

When one query is compared with many strings, build its lookup tables once.

**Cached scorers** (`ICachedRatioScorer`, `IDisposable`): `CachedWeightedRatioScorer`,
`CachedDefaultRatioScorer`, `CachedTokenSortScorer`, `CachedTokenSetScorer`,
`CachedPartialTokenSetScorer`, `CachedTokenDifferenceScorer`.

```csharp
using var scorer = new CachedWeightedRatioScorer(StringPreprocessor.Full(query));
foreach (var candidate in candidates)
{
    double score = scorer.Score(StringPreprocessor.Full(candidate), scoreCutoff: 80);
}
```

A cached scorer does not preprocess its constructor argument, so preprocess the query yourself.
For a single comparison, call `Fuzz.*` instead: building a cached scorer for one pair is slower.

**Pipelines** (`Process.Configure()`) are immutable and reusable:

```csharp
// Per call: a CachedWeightedRatioScorer is built for each query.
var pipeline = Process.Configure().Cached().Parallel().Build();
var matches = pipeline.ExtractTop("goolge", largeChoices, limit: 10, cutoff: 70).ToList();

// Stateless scorer of your choice.
var ratio = Process.Configure().WithScorer(ScorerCache.Get<DefaultRatioScorer>()).Build();

// One external cached scorer for the same query against several choice sets.
// Its Extract* methods take no query argument.
using var queryScorer = new CachedWeightedRatioScorer(StringPreprocessor.Full("new york mets"));
var fixedQuery = Process.Configure().Cached(queryScorer).Parallel().Build();
var results = fixedQuery.ExtractAll(choiceSet1).ToList();
```

`.Cached()` and `.Parallel()` can be called in either order. `.Parallel(new ParallelOptions { ... })`
accepts `MaxDegreeOfParallelism` and a `CancellationToken`, which throws `OperationCanceledException` while
the results are enumerated.

**Distance instances** (`IDisposable`) precompute the source pattern: `new Levenshtein(source).DistanceFrom(t)`,
`new Indel(source).DistanceFrom(t)` / `.NormalizedSimilarityWith(t)`,
`new LongestCommonSubsequence(source).DistanceFrom(t)`, `new Jaro(source).SimilarityWith(t)`,
`new JaroWinkler(source).SimilarityWith(t)`. `IndelT<T>` compares sequences of any `IEquatable<T>`.

## Edit distances

Static classes in `Raffinert.FuzzySharp`, following RapidFuzz's definitions:

```csharp
int d = Levenshtein.Distance("kitten", "sitting");                      // 3
double s = Levenshtein.NormalizedSimilarity("kitten", "sitting");       // 0.571... (0..1, not 0..100)
int capped = Levenshtein.Distance("kitten", "sitting", scoreCutoff: 2); // 3 = cutoff + 1
EditOp[] ops = Levenshtein.GetEditOps("kitten", "sitting");
```

`Levenshtein` also takes `insertCost`, `deleteCost` and `replaceCost`. `Indel`, `LongestCommonSubsequence`,
`OSA`, `DamerauLevenshtein`, `Jaro`, `JaroWinkler`, `Hamming`, `Prefix` and `Postfix` offer `Distance`,
`Similarity`, `NormalizedDistance` and `NormalizedSimilarity`, each with an optional `scoreCutoff`.
Normalized values are 0 to 1, while `Fuzz` and `Process` scores are 0 to 100. When a result misses
`scoreCutoff`, it is not exact:

- integer `Distance` above the cutoff returns `scoreCutoff + 1`;
- `NormalizedDistance`, and the `double` `Jaro.Distance` / `JaroWinkler.Distance`, above the cutoff return `1`;
- `Similarity` and `NormalizedSimilarity` below the cutoff return `0`.

## Performance checklist

1. Pass a cutoff whenever you have a threshold (`cutoff` in `Process`, `scoreCutoff` elsewhere). It prunes
   work; it is not just a filter.
2. Use `ExtractOne` or `ExtractTop` with a `limit` rather than sorting `ExtractAll` yourself: they raise the
   cutoff to the current best as they go.
3. One query against many strings: a cached scorer, a `.Cached()` pipeline or a distance instance.
   Many queries against many strings: `Process.Cdist`.
4. Large choice sets: `.Parallel()` in a pipeline, or `maxDegreeOfParallelism` in `Cdist`.
5. Pick the cheapest scorer that fits: `Ratio` is much cheaper than `WeightedRatio`, which runs several
   scorers per pair.
6. Dispose cached scorers and distance instances (`using`), so their pooled buffers return to the pool.
7. Preprocess choices once if you search them repeatedly, then pass `processor: StringPreprocessor.None`.
   `None` turns off processing of the query too, so apply the same preprocessor to each query yourself.

## Custom scorers

Implement `IRatioScorer` (or derive from `ScorerBase`). Since 7.0 the interface also requires
`double Score(string input1, string input2, double scoreCutoff)`, which returns the score when it reaches
the cutoff and 0 otherwise. `ScorerBase` provides a default. `WeightedRatioScorer` is `sealed`: wrap it
instead of deriving from it.

## More

- README: https://github.com/Raffinert/Raffinert.FuzzySharp#readme
- Changelog, including breaking changes in 5.0, 6.0 and 7.0: https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/CHANGELOG.md

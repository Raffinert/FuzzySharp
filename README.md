[![Stand With Ukraine](https://raw.githubusercontent.com/vshymanskyy/StandWithUkraine/main/banner2-direct.svg)](https://stand-with-ukraine.pp.ua)

## Terms of use<sup>[?](https://github.com/Tyrrrz/.github/blob/master/docs/why-so-political.md)</sup>

By using this project or its source code, for any purpose and in any shape or form, you grant your **implicit agreement** to all the following statements:

- You **condemn Russia and its military aggression against Ukraine**
- You **recognize that Russia is an occupant that unlawfully invaded a sovereign state**
- You **support Ukraine's territorial integrity, including its claims over temporarily occupied territories of Crimea and Donbas**
- You **reject false narratives perpetuated by Russian state propaganda**

To learn more about the war and how you can help, [click here](https://stand-with-ukraine.pp.ua). Glory to Ukraine! 🇺🇦

# Raffinert.FuzzySharp

[![nuget version](https://img.shields.io/nuget/v/Raffinert.FuzzySharp.svg?style=flat-square)](https://www.nuget.org/packages/Raffinert.FuzzySharp)
[![nuget downloads](https://img.shields.io/nuget/dt/Raffinert.FuzzySharp?label=Downloads)](https://www.nuget.org/packages/Raffinert.FuzzySharp)

Raffinert.FuzzySharp is a high-performance .NET fuzzy string matching library inspired by SeatGeek's FuzzyWuzzy and RapidFuzz.

It is a bit-parallel accelerated version of the original [FuzzySharp](https://github.com/JakeBayer/FuzzySharp), with multiple fixes to the [partial_ratio implementation](https://github.com/rapidfuzz/RapidFuzz/blob/main/api_differences.md#partial_ratio-implementation), lower-level distance APIs, cached scorers, and reusable extraction pipelines.

## Overview

Use Raffinert.FuzzySharp when you need to:

- Score two strings for similarity.
- Find the best match in a list of choices.
- Match strings while ignoring word order, duplicate words, case, punctuation, or abbreviations.
- Reuse cached scorers for one-to-many comparisons.
- Run extraction pipelines sequentially or in parallel.
- Access fast Levenshtein, Indel, and Longest Common Subsequence distance APIs directly, plus OSA, Damerau-Levenshtein, Jaro, Jaro-Winkler, Hamming, Prefix and Postfix.

## Contents

- [Installation](#installation)
- [Compatibility](#compatibility)
- [Quick Start](#quick-start)
- [Choosing a Scorer](#choosing-a-scorer)
- [Ratio Examples](#ratio-examples)
- [Process Extraction](#process-extraction)
- [Fluent Pipeline API](#fluent-pipeline-api)
- [Using Different Scorers](#using-different-scorers)
- [Distance APIs](#distance-apis)
- [String Preprocessors](#string-preprocessors)
- [Custom scorers](#custom-scorers)
- [Performance](#performance)
- [AI Assistants](#ai-assistants)
- [Credits](#credits)
- [Support](#support)

## Installation

```powershell
Install-Package Raffinert.FuzzySharp
```

or

```bash
dotnet add package Raffinert.FuzzySharp
```

## Compatibility

Raffinert.FuzzySharp targets:

- .NET Standard 2.0 and 2.1
- .NET Framework 4.5, 4.6, 4.6.2, 4.7.2, and 4.8
- .NET Core 3.1
- .NET 6, .NET 8, .NET 9, and .NET 10

## Quick Start

Find the best match from a list of choices:

```csharp
var choices = new[] { "Atlanta Falcons", "New York Jets", "New York Giants", "Dallas Cowboys" };

var result = Process.ExtractOne("cowboys", choices);
// (string: Dallas Cowboys, score: 90, index: 3)
```

Compare two strings directly:

```csharp
Fuzz.Ratio("mysmilarstring", "mysimilarstring");
// 96.55172413793103

Fuzz.WeightedRatio(
    "The quick brown fox jimps ofver the small lazy dog",
    "the quick brown fox jumps over the small lazy dog");
// 94.94949494949495
```

Similarity scores are `double` values in the range 0–100.

By default, `Fuzz` methods compare strings as-is. `Process` extraction methods use `StringPreprocessor.Full` by default, which lowercases letters, replaces every other non-alphanumeric character with a space, and trims both ends (inner runs of spaces are kept).

## Choosing a Scorer

Choose the simplest metric that captures the differences you want to tolerate. A similarity score is **not a probability that two records are identical**.

**[Try the interactive algorithm playground](https://raffinert.github.io/FuzzySharp/)** — compare real library scores in your browser, with ready-made scenarios and optional preprocessing.

| Use case | Start with | Why / caution |
|---|---|---|
| Typing errors | `OSA.Distance` | Adjacent transpositions count as one edit |
| OCR errors | `Levenshtein.Distance` | Handles insertion, deletion and substitution |
| Personal names | `JaroWinkler.Similarity` | Rewards nearby matching characters and common prefixes |
| Fixed-width codes | `Hamming.Distance` | Counts differing positions; does not realign |
| Invoice numbers, SKUs, PO numbers | Exact match, then Levenshtein or OSA | A fuzzy match is a candidate, not proof of identity |
| Whole descriptions of similar length | `Fuzz.Ratio` | Compares characters in order |
| Company names or reordered words | `Fuzz.TokenSortRatio` | Ignores word order but retains repetitions |
| Search within a long description | `Fuzz.PartialRatio` | Finds the best partial alignment |
| Incomplete product names | `Fuzz.TokenSetRatio` | Tolerates extra words and duplicates |
| Technical attributes | `Fuzz.TokenDifferenceRatio` | Compares whole tokens, not individual characters |
| Initialisms (IBM, NASA) | `Fuzz.TokenInitialismRatio` | Compares initials of the longer phrase |
| Abbreviated words (dept, maint) | `Fuzz.TokenAbbreviationRatio` | Matches ordered letters inside words |
| Autocomplete / shared code prefixes | `Prefix.Similarity` | Counts consecutive equal leading characters |
| Shared suffixes | `Postfix.Similarity` | Counts consecutive equal trailing characters |
| General fuzzy search | `Fuzz.WeightedRatio` | Combines several scorers; more expensive than Ratio |

### Character-level metrics: how they work

**Levenshtein** counts insertions, deletions and substitutions. Transforming `kitten` into `sitting` takes three edits. Use this when missing, extra or misrecognized characters are expected. Custom edit costs are supported.

**OSA and Damerau-Levenshtein** also count an adjacent transposition as one edit. OSA restricts repeated edits of a substring, while full Damerau-Levenshtein does not.

| Input pair | Levenshtein | OSA | Damerau-Levenshtein |
|---|---:|---:|---:|
| google / goolge | 2 | 1 | 1 |
| ABC / ACB | 2 | 1 | 1 |
| CA / ABC | 3 | 3 | 2 |

**LCS (longest common subsequence)** counts the longest sequence of matching characters in the same order, not necessarily contiguous. `ABCDEF` and `AXCYEF` share `ACEF` (length 4). **Indel** allows only insertion and deletion, so replacing a character costs two edits. Indel distance = len(A) + len(B) - 2 × LCS. LCS distance = max(len(A), len(B)) - LCS.

**Hamming** compares corresponding positions. `INV123456` and `INV129458` differ at two positions. An insertion at the beginning may make every position differ; use Levenshtein instead when realignment is needed.

**Jaro** finds equal characters within a positional window and penalizes differences in their relative order. **Jaro-Winkler** rewards a common prefix of up to four characters when the base similarity is sufficiently high. For `MARTHA` / `MARHTA`, Jaro gives approximately 0.944 and Jaro-Winkler 0.961. Shared prefixes can be misleading for identifiers.

**Prefix and Postfix** count exact consecutive matches from the beginning or end. `Prefix.Similarity("ABC123", "ABC456")` is 3; `Postfix.Similarity("PO123456", "INV123456")` is 6.

See [Distance APIs](#distance-apis) for code examples and cutoff semantics.

### Search versus identity

A product search may intentionally match `bosch drill` to both `bosch drill 18v` and `bosch drill 36v`. For product identity, voltage, model, unit and other critical attributes must be checked independently. For financial records, match exact IDs first; use fuzzy scores to shortlist possible OCR errors, then validate against supplier, amount, currency and other business constraints.

Choose thresholds using labeled examples from your domain, including hard negatives. Do not automatically accept a match because its similarity exceeds an arbitrary threshold.

## Ratio Examples

### Simple Ratios

Ratio is normalized Indel similarity on a 0–100 scale, not Levenshtein. For nonempty combined input, Ratio = 200 × LCS / (len(A) + len(B)). Use it as a whole-string baseline.
<p align="right"><a href="https://dotnetfiddle.net/9JpFTQ">Run .NET fiddle</a></p>

```csharp
Fuzz.Ratio("mysmilarstring", "myawfullysimilarstirng");
// 72.22222222222221
Fuzz.Ratio("mysmilarstring", "mysimilarstring");
// 96.55172413793103
```

### Partial Ratio

Finds the best alignment of the shorter input. Useful for searching descriptions, but a substring is not proof of identity: `Fuzz.PartialRatio("123", "99123456")` returns 100.
<p align="right"><a href="https://dotnetfiddle.net/rk0dIO">Run .NET fiddle</a></p>

```csharp
Fuzz.PartialRatio("similar", "somewhresimlrbetweenthisstring");
// 71.42857142857143
```

### Token Sort Ratio

Sorts whitespace-separated words and scores the resulting strings using Ratio. Use for reordered names and descriptions; duplicate words remain.
<p align="right"><a href="https://dotnetfiddle.net/b5RVp2">Run .NET fiddle</a></p>

```csharp
Fuzz.TokenSortRatio("order words out of", "  words out of order");
// 100
Fuzz.PartialTokenSortRatio("order words out of", "  words out of order");
// 100
```

### Token Set Ratio

Compares combinations of shared and distinct token sets, ignoring repetitions. A subset such as `bosch drill` can score 100 against both `bosch drill 18v` and `bosch drill 36v`. Verify critical attributes separately.
<p align="right"><a href="https://dotnetfiddle.net/ZfZRGb">Run .NET fiddle</a></p>

```csharp
Fuzz.TokenSetRatio("fuzzy was a bear", "fuzzy fuzzy fuzzy bear");
// 100
Fuzz.PartialTokenSetRatio("fuzzy was a bear", "fuzzy fuzzy fuzzy bear");
// 100
```

### Token Difference Ratio

Sorts tokens and compares arrays of whole words using Indel similarity. Different tokens are not partially similar just because they share letters.

```csharp
Fuzz.TokenDifferenceRatio("bosch drill 18v", "bosch drill 36v");
// 66.66666666666667
```

Useful for technical attributes; less tolerant of misspellings within a word.

### Token Initialism Ratio

Compares initials of the longer phrase with the shorter input. The longer string must be at least three times as long. This is a lexical heuristic, not an acronym dictionary.
<p align="right"><a href="https://dotnetfiddle.net/87181A">Run .NET fiddle</a></p>

```csharp
Fuzz.TokenInitialismRatio("NASA", "National Aeronautics and Space Administration");
// 88.88888888888889
Fuzz.TokenInitialismRatio("NASA", "National Aeronautics Space Administration");
// 100

Fuzz.TokenInitialismRatio("NASA", "National Aeronautics Space Administration, Kennedy Space Center, Cape Canaveral, Florida 32899");
// 53.333333333333336
Fuzz.PartialTokenInitialismRatio("NASA", "National Aeronautics Space Administration, Kennedy Space Center, Cape Canaveral, Florida 32899");
// 100
```

### Token Abbreviation Ratio

Checks whether the letters of shorter tokens appear in order within longer tokens, exploring token assignments. Requires a length ratio of at least 1.5 and at most four tokens on the smaller token-list side. Digits are not abbreviation tokens. Permutations can become expensive; use selectively for short descriptions.
<p align="right"><a href="https://dotnetfiddle.net/MVlwrW">Run .NET fiddle</a></p>

```csharp
Fuzz.TokenAbbreviationRatio("bl 420", "Baseline section 420", StringPreprocessor.Full);
// 40
Fuzz.PartialTokenAbbreviationRatio("bl 420", "Baseline section 420", StringPreprocessor.Full);
// 66.66666666666667
```

### Weighted Ratio

Selects the best applicable score from Ratio, PartialRatio, TokenSortRatio and TokenSetRatio, with length-dependent penalties. It does not include Jaro, initialism, abbreviation or token-difference scorers. Prefer a narrower scorer when the intended semantics are known.

Every token scorer has a `PartialToken...Ratio` variant for partial alignment. These can be useful when text length and word order both differ, but may be too permissive for identity checks.
<p align="right"><a href="https://dotnetfiddle.net/n9QxAk">Run .NET fiddle</a></p>

```csharp
Fuzz.WeightedRatio("The quick brown fox jimps ofver the small lazy dog", "the quick brown fox jumps over the small lazy dog");
// 94.94949494949495
```

`WeightedRatio` intentionally retains its legacy full `TokenSortRatio`/`TokenSetRatio` partial branch for compatibility.

## Process Extraction

Find the best match(es) from a collection of choices.

<p align="right"><a href="https://dotnetfiddle.net/8lEzk3">Run .NET fiddle</a></p>

```csharp
Process.ExtractOne("cowboys", new[] { "Atlanta Falcons", "New York Jets", "New York Giants", "Dallas Cowboys" });
// (string: Dallas Cowboys, score: 90, index: 3)
```
```csharp
Process.ExtractTop("goolge", new[] { "google", "bing", "facebook", "linkedin", "twitter", "googleplus", "bingnews", "plexoogl" }, limit: 3);
// [(string: google, score: 83.33333333333334, index: 0), (string: googleplus, score: 75.00000000000001, index: 5), (string: plexoogl, score: 42.85714285714286, index: 7)]
```
```csharp
Process.ExtractAll("goolge", new[] { "google", "bing", "facebook", "linkedin", "twitter", "googleplus", "bingnews", "plexoogl" });
// [(string: google, score: 83.33333333333334, index: 0), (string: bing, score: 36, index: 1), ...]

// With score cutoff
Process.ExtractAll("goolge", new[] { "google", "bing", "facebook", "linkedin", "twitter", "googleplus", "bingnews", "plexoogl" }, cutoff: 40);
// [(string: google, score: 83.33333333333334, index: 0), (string: googleplus, score: 75.00000000000001, index: 5), (string: plexoogl, score: 42.85714285714286, index: 7)]
```
```csharp
Process.ExtractSorted("goolge", new[] { "google", "bing", "facebook", "linkedin", "twitter", "googleplus", "bingnews", "plexoogl" });
// [(string: google, score: 83.33333333333334, index: 0), (string: googleplus, score: 75.00000000000001, index: 5), (string: plexoogl, score: 42.85714285714286, index: 7), ...]
```

Extraction uses `WeightedRatio` and `Full` preprocessing by default. Override these in the method parameters to use different scorers and processing:
```csharp
Process.ExtractOne("cowboys", new[] { "Atlanta Falcons", "New York Jets", "New York Giants", "Dallas Cowboys" }, s => s, ScorerCache.Get<DefaultRatioScorer>());
// (string: Dallas Cowboys, score: 57.14285714285714, index: 3)
```

### All-Pairs Scoring (`Cdist`)

`Process.Cdist` scores every query against every choice and returns a `double[queries, choices]` matrix, like RapidFuzz's `cdist`. With `DefaultRatioScorer` on .NET 8+, short queries are packed into SIMD lanes and scored together.

```csharp
string[] queries = { "new york mets", "chicago cubs" };
string[] choices = { "New York Yankees", "Chicago Cubs", "New York Mets" };

// Defaults as in RapidFuzz: simple ratio, no preprocessing.
double[,] scores = Process.Cdist(queries, choices, processor: StringPreprocessor.Full, maxDegreeOfParallelism: -1);
// scores[0, 2] == 100: "new york mets" vs "New York Mets" after full preprocessing
```

### Generic Type Extraction

<p align="right"><a href="https://dotnetfiddle.net/YDtl6k">Run .NET fiddle</a></p>

Extraction can operate on objects of any type. Use the `extractor` parameter to reduce the object to the string it should be compared on:
```csharp
var events = new[]
{
    new[] { "chicago cubs vs new york mets", "CitiField", "2011-05-11", "8pm" },
    new[] { "new york yankees vs boston red sox", "Fenway Park", "2011-05-11", "8pm" },
    new[] { "atlanta braves vs pittsburgh pirates", "PNC Park", "2011-05-11", "8pm" },
};
var query = new[] { "new york mets vs chicago cubs", "CitiField", "2017-03-19", "8pm" };
var best = Process.ExtractOneBy(query, events, strings => strings[0]);
// (value: { "chicago cubs vs new york mets", "CitiField", "2011-05-11", "8pm" }, score: 95, index: 0)
```

If the query is already a string, it can be matched directly against generic choices by providing only a choice extractor:
```csharp
var events = new[]
{
    new { Name = "new york mets vs chicago cubs", Venue = "CitiField" },
    new { Name = "chicago cubs vs chicago white sox", Venue = "Wrigley Field" },
    new { Name = "philadelphia phillies vs atlanta braves", Venue = "Citizens Bank Park" },
};

var query = "new york mets at chicago cubs";

var best = Process.ExtractOneBy(query, events, e => e.Name);
// best.Value.Name == "new york mets vs chicago cubs"

var top = Process.ExtractTopBy(query, events, e => e.Name, limit: 2);
```

## Fluent Pipeline API

The `Process.Configure()` fluent builder creates reusable, immutable pipelines with preconfigured scoring, caching, and parallel execution.

### Basic Pipeline

Equivalent to the static `Process` methods, but reusable across multiple queries:

<p align="right"><a href="https://dotnetfiddle.net/KEFXxm">Run .NET fiddle</a></p>

```csharp
var pipeline = Process.Configure().Build();

var result1 = pipeline.ExtractOne("cowboys", new[] { "Atlanta Falcons", "New York Jets", "New York Giants", "Dallas Cowboys" });
//(string: Dallas Cowboys, score: 90, index: 3)
var result2 = pipeline.ExtractOne(
    "chicago cubs",
    new[]
    {
        "Boston Red Sox",
        "Los Angeles Dodgers",
        "New York Yankees",
        "San Francisco Giants",
        "St. Louis Cardinals",
        "Houston Astros"
    });
//(string: San Francisco Giants, score: 45, index: 3)
```

### Custom Scorer

<p align="right"><a href="https://dotnetfiddle.net/6JVmU9">Run .NET fiddle</a></p>

```csharp
var pipeline = Process.Configure()
    .WithScorer(ScorerCache.Get<DefaultRatioScorer>())
    .Build();

var result = pipeline.ExtractOne("cowboys", new[] { "Atlanta Falcons", "New York Jets", "New York Giants", "Dallas Cowboys" });
//(string: Dallas Cowboys, score: 66.66666666666667, index: 3)
```

### Parallel Execution

Enable multi-threaded processing for large choice sets:
```csharp
var pipeline = Process.Configure()
    .Parallel()
    .Build();

var results = pipeline.ExtractAll("goolge", largeChoicesList);
```

With `ParallelOptions` for fine-grained control:
```csharp
var pipeline = Process.Configure()
    .Parallel(new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount })
    .Build();
```

### Cached Execution

<p align="right"><a href="https://dotnetfiddle.net/y6qMJm">Run .NET fiddle</a></p>

Automatic caching creates a `CachedWeightedRatioScorer` per extraction call, pre-initializing internal data structures for the query string:
```csharp
var pipeline = Process.Configure()
    .Cached()
    .Build();

var result = pipeline.ExtractOne("cowboys", new[] { "Atlanta Falcons", "New York Jets", "New York Giants", "Dallas Cowboys" });
```

Caching pays off when the query is compared with many candidates or reused across calls. For a single score, call `Fuzz.Ratio` or `Fuzz.WeightedRatio` directly; constructing a cached scorer for one comparison adds work and allocations.

### Cached + Parallel

Combine caching and parallelism. Builder methods are **order independent** -- `.Cached().Parallel()` and `.Parallel().Cached()` produce identical results:
```csharp
var pipeline = Process.Configure()
    .Cached()
    .Parallel(new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount })
    .Build();

var results = pipeline.ExtractAll("goolge", largeChoicesList);
```

### External Cached Scorer

For maximum performance when running the same query against different choice sets, provide an externally managed `ICachedRatioScorer`. The scorer pre-initializes once and is reused across all extraction calls:
```csharp
using var scorer = new CachedWeightedRatioScorer("new york mets at atlanta braves");

var pipeline = Process.Configure()
    .Cached(scorer)
    .Parallel()
    .Build();

var results1 = pipeline.ExtractAll(choiceSet1);
var results2 = pipeline.ExtractAll(choiceSet2);
```

> **Note:** External cached scorers implement `IDisposable`. Use `using` to ensure proper cleanup.

### CancellationToken Support

Pass a `CancellationToken` via `ParallelOptions` to cancel long-running parallel extractions:
```csharp
var cts = new CancellationTokenSource();

var pipeline = Process.Configure()
    .Cached()
    .Parallel(new ParallelOptions { CancellationToken = cts.Token })
    .Build();

// Throws OperationCanceledException if cancelled
var results = pipeline.ExtractAll(query, largeChoicesList).ToList();
```

## Using Different Scorers

### Non-Cached Scorers (`IRatioScorer`)

Stateless scorers for use with `Process` static methods and the `WithScorer()` builder method:
```csharp
var ratio              = ScorerCache.Get<DefaultRatioScorer>();
var partialRatio       = ScorerCache.Get<PartialRatioScorer>();
var tokenSet           = ScorerCache.Get<TokenSetScorer>();
var partialTokenSet    = ScorerCache.Get<PartialTokenSetScorer>();
var tokenSort          = ScorerCache.Get<TokenSortScorer>();
var partialTokenSort   = ScorerCache.Get<PartialTokenSortScorer>();
var tokenAbbreviation  = ScorerCache.Get<TokenAbbreviationScorer>();
var partialTokenAbbrev = ScorerCache.Get<PartialTokenAbbreviationScorer>();
var weighted           = ScorerCache.Get<WeightedRatioScorer>();
```

### Cached Scorers (`ICachedRatioScorer`)

<p align="right"><a href="https://dotnetfiddle.net/Ykr94M">Run .NET fiddle</a></p>

Pre-initialize with a query string for repeated comparisons. These implement `IDisposable`:
```csharp
using var scorer = new CachedWeightedRatioScorer("search query");
double score = scorer.Score("candidate string");
// 27.14285714285714
```

Available cached scorers:
- `CachedWeightedRatioScorer` -- weighted combination (default for `.Cached()`)
- `CachedDefaultRatioScorer` -- simple Indel-based ratio
- `CachedTokenSortScorer` -- token sort ratio
- `CachedTokenSetScorer` -- token set ratio
- `CachedPartialTokenSetScorer` -- partial token set ratio
- `CachedTokenDifferenceScorer` -- token difference ratio

## Distance APIs

### Levenshtein Distance API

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

With a cutoff, long inputs (over 128 characters) only compute the band of the bit-parallel matrix that an alignment within the cutoff can pass through, so a tight cutoff is much faster than computing the full distance.

### Other Distance Metrics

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

### Instance Distance Classes

The `Levenshtein`, `Indel`, `LongestCommonSubsequence`, `Jaro` and `JaroWinkler` classes also offer an **instance API** for one-to-many comparisons. The constructor pre-computes a bit-parallel pattern match vector from the source string, which is then reused across all subsequent calls. This avoids rebuilding the internal data structure on every comparison, giving a significant speedup when comparing one source against many targets.

All of them implement `IDisposable` -- use `using` to return pooled arrays.

#### Levenshtein Instance

<p align="right"><a href="https://dotnetfiddle.net/hxUB72">Run .NET fiddle</a></p>

```csharp
using var lev = new Levenshtein("chicago cubs vs new york mets");

int d1 = lev.DistanceFrom("new york mets vs chicago cubs");
// 22
int d2 = lev.DistanceFrom("atlanta braves vs pittsburgh pirates");
// 26
```

#### Indel Instance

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

#### LongestCommonSubsequence Instance

<p align="right"><a href="https://dotnetfiddle.net/s60rZT">Run .NET fiddle</a></p>

LCS distance is defined as `max(len1, len2) - LCS_length`:

```csharp
using var lcs = new LongestCommonSubsequence("chicago cubs");

int distance = lcs.DistanceFrom("chicago white sox");
// 8
```

#### Jaro and JaroWinkler Instances

`Jaro` and `JaroWinkler` index the source once: 64-bit masks when it has up to 64 characters, a position index otherwise. `SimilarityWith` and `DistanceFrom` return exactly what the static methods return with the source as the first argument, and accept a `scoreCutoff`. Instances are safe to share between threads.

```csharp
using var jaro = new Jaro("MARTHA");
double similarity = jaro.SimilarityWith("MARHTA");
// 0.944...

using var jaroWinkler = new JaroWinkler("MARTHA", prefixWeight: 0.1);
double score = jaroWinkler.SimilarityWith("MARHTA", scoreCutoff: 0.9);
// 0.961...
```

## String Preprocessors
<p align="right"><a href="https://dotnetfiddle.net/cIQ6PB">Run .NET fiddle</a></p>

By default, `Fuzz` methods compare strings as-is. Pass `StringPreprocessor.Full` to lowercase letters, replace every other non-alphanumeric character with a space, and trim both ends before comparing (inner runs of spaces are kept, so `"ABC---DEF"` becomes `"abc   def"`):

```csharp
Fuzz.Ratio("new york mets", "NEW YORK METS");
// < 100 (case sensitive)

Fuzz.Ratio("new york mets", "NEW YORK METS", StringPreprocessor.Full);
// 100 (case insensitive after preprocessing)
```

`Process` extraction methods use `StringPreprocessor.Full` by default. The default processor lowercases with invariant Unicode casing, so its results are deterministic across request cultures. Pass `StringPreprocessor.None` (or a custom `processor` function) to override this behavior or provide locale-specific matching.

### Cutoffs and score ranges

`Fuzz` and extraction scores use 0–100. Normalized metrics use 0–1; raw integer edit distances count edits or mismatches, and raw Jaro/Jaro-Winkler distance also uses 0–1. A score below a similarity cutoff returns 0. An integer distance above its cutoff returns cutoff + 1; normalized distances and Jaro/Jaro-Winkler distances return 1. These are rejection sentinels, not necessarily exact values.

When reusing preprocessed choices, apply the same preprocessing to each query before passing `StringPreprocessor.None`. Cached scorers do not preprocess their constructor argument. Use custom preprocessing for identifiers whose punctuation or case matters.

For many-to-many comparisons, `Cdist` returns a dense matrix; shortlist or batch large datasets. Prefer cached scorers for one-to-many comparisons, and dispose them after all lazy results have been consumed.

## Custom scorers

Implement `IRatioScorer` or derive from `ScorerBase` in `Raffinert.FuzzySharp.SimilarityRatio.Scorer`. The cutoff overload must return zero below the cutoff and an exact score otherwise; ScorerBase provides a filtering implementation. `WeightedRatioScorer` is sealed; wrap it instead of deriving from it.

## Performance

The large Levenshtein workload generates 20 seeded words with lengths in `[3, 1024)` and computes 400 ordered pairs per operation. Fastenshtein and Raffinert.FuzzySharp reuse an instance per source word. Lodestar.Text has no instance API, so it calls its static `Levenshtein.Distance` for each pair, and the "(static)" row does the same with Raffinert.FuzzySharp for a like-for-like comparison. Lodestar.Text's distances are checked against Raffinert.FuzzySharp's for every pair before timing. The `FuzzySharp` row is Classic 2.0.2; ratios are relative to naive DP. Times and allocations are per batch.

Measured on **2026-12-09** with Raffinert.FuzzySharp 7.0.1 ([PR 42](https://github.com/Raffinert/FuzzySharp/pull/42)) and Lodestar.Text 0.7.0 (the dependency of Lodestar.Fuzzy 0.5.0) on the maintainer's machine: BenchmarkDotNet 0.15.8, Release, tiered compilation disabled, two launches of five warmups and seven 200 ms iterations, no outliers removed.

| Method               | Mean       | Error     | StdDev    | Ratio | Gen0       | Gen1       | Allocated   | Alloc Ratio |
|--------------------- |-----------:|----------:|----------:|------:|-----------:|-----------:|------------:|------------:|
| NaiveDp              | 154.826 ms | 6.8762 ms | 6.0956 ms |  1.00 | 14000.0000 | 12000.0000 | 275312720 B |       1.000 |
| [FuzzySharp](https://github.com/JakeBayer/FuzzySharp) | 106.457 ms | 1.2670 ms | 1.1232 ms |  0.69 |          - |          - |   1545632 B |       0.006 |
| [Fastenshtein](https://github.com/DanHarltey/Fastenshtein) |  96.861 ms | 0.9972 ms | 0.8840 ms |  0.63 |          - |          - |     33928 B |       0.000 |
| [Quickenshtein](https://github.com/Turnerj/Quickenshtein) |   8.202 ms | 0.3327 ms | 0.2949 ms |  0.053 |          - |          - |           - |       0.000 |
| [Lodestar.Text](https://github.com/CyrilB1531/lodestar) |   1.739 ms | 0.0190 ms | 0.0169 ms |  0.011 |          - |          - |           - |       0.000 |
| [Raffinert.FuzzySharp](https://github.com/Raffinert/FuzzySharp) (static) |   1.120 ms | 0.0148 ms | 0.0131 ms |  0.007 |          - |          - |           - |       0.000 |
| [Raffinert.FuzzySharp](https://github.com/Raffinert/FuzzySharp) |   0.914 ms | 0.0097 ms | 0.0086 ms |  0.006 |          - |          - |      2240 B |       0.000 |

The static API is 1.55 times faster than Lodestar.Text on this workload and one instance per source word 1.90 times. Patterns longer than 128 characters run Myers' blocked recurrence in skewed SIMD lane groups on .NET 8+ with supported AVX hardware (4, 8 or 16 words per pass), and similar long strings first try narrow bands. Per pair, from 64 to 4,000 characters, `Levenshtein.Distance` is 1.06 to 7.9 times faster than Lodestar.Text, ASCII or Cyrillic, similar or random, except one row within noise (100 Cyrillic characters, random: 1.04 times slower, ±25%); at 16 ASCII characters Lodestar.Text is ahead by 5–15 ns per call. The [benchmarks README](https://github.com/Raffinert/FuzzySharp/blob/master/FuzzySharp.Benchmarks/README.md#levenshtein-against-lodestartext-701) has the table and how the kernels work.

See [benchmark results and reproduction instructions](https://github.com/Raffinert/FuzzySharp/blob/master/FuzzySharp.Benchmarks/README.md) for cache/parallel variants, multiword cases, allocations and inputs. These microbenchmarks cover specific inputs on one machine; small differences need longer measurements. Partial-ratio algorithms and score rounding differ between the libraries.

### Linear-time Jaro

For inputs longer than 64 characters, Jaro and Jaro-Winkler run in O(m + n). Each symbol of the first string has a chain of its positions and a pointer to the first one that is still free. Both edges of the matching window only move forward, so each pointer skips a position once and never moves back. RapidFuzz scans multiword bit masks instead, which costs O(n · ⌈m / 64⌉), so the gap grows with the length. When the first string fits in 64 characters, one 64-bit mask per symbol handles a second string of any length.

The same 20 pairs per length (half a text and a copy with 2% edits, half two unrelated texts) were run through both libraries. Every sum of scores is bit-for-bit equal to RapidFuzz's. Times are mean per pair. Raffinert.FuzzySharp ran under BenchmarkDotNet on .NET 10 with tiered compilation off. RapidFuzz C++ ([194bcb3](https://github.com/rapidfuzz/rapidfuzz-cpp/commit/194bcb3)) was built with g++ 13 `-O3 -march=native` and timed natively as the median of 15 runs. There is no interop on either side. Both ran on the same 4-core Linux x64 cloud VM (Intel Xeon), on **2026-12-05**.

| Length | Metric | RapidFuzz C++ | Raffinert.FuzzySharp | Speedup |
| ---: | --- | ---: | ---: | ---: |
| 100 | Jaro | 948 ns | 591 ns | 1.6× |
| 100 | Jaro-Winkler | 945 ns | 631 ns | 1.5× |
| 1,000 | Jaro | 17.8 μs | 5.4 μs | 3.3× |
| 1,000 | Jaro-Winkler | 17.8 μs | 5.1 μs | 3.5× |
| 10,000 | Jaro | 408 μs | 54 μs | 7.6× |
| 10,000 | Jaro-Winkler | 409 μs | 51 μs | 8.1× |

The C++ program and the steps to rerun it are in the [benchmarks README](https://github.com/Raffinert/FuzzySharp/blob/master/FuzzySharp.Benchmarks/README.md). This comparison is for single pairs; RapidFuzz's SIMD batch scorer (`process.cdist` over many short strings) was not measured.

## AI Assistants

The repository ships an [Agent Skill](https://agentskills.io) for this library, [`skills/raffinert-fuzzysharp`](skills/raffinert-fuzzysharp/SKILL.md), and an [`llms.txt`](llms.txt). Install the skill with the [`skills`](https://github.com/vercel-labs/skills) CLI:

```bash
npx skills add Raffinert/FuzzySharp        # add -g for all projects, -a <agent> to choose assistants
```

Or copy the `raffinert-fuzzysharp` folder into your assistant's skills folder (`.claude/skills/`, `.github/skills/` or `.agents/skills/`).

## Credits

- [Adam Cohen (seatgeek/fuzzywuzzy)](https://chairnerd.seatgeek.com/fuzzywuzzy-fuzzy-string-matching-in-python/)
- [Antti Haapala (python-Levenshtein)](https://github.com/ztane)
- [David Necas (python-Levenshtein)](http://publications.physics.muni.cz/author/yeti)
- [Jacob Bayer (original FuzzySharp library)](https://github.com/JakeBayer/FuzzySharp)
- [Max Bachmann (RapidFuzz)](https://github.com/rapidfuzz/RapidFuzz)
- [Mikko Ohtamaa (python-Levenshtein)](https://github.com/miohtama/python-Levenshtein)
- [Panayiotis (Java implementation)](https://github.com/xdrop)

## Support

Support the project through [GitHub Sponsors](https://github.com/sponsors/ycherkes) or via [PayPal](https://www.paypal.com/donate/?business=KXGF7CMW8Y8WJ).

See [CHANGELOG.md](CHANGELOG.md) for release history.

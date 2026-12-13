[![Stand With Ukraine](https://raw.githubusercontent.com/vshymanskyy/StandWithUkraine/main/banner2-direct.svg)](https://stand-with-ukraine.pp.ua)

# Raffinert.FuzzySharp

**High-performance fuzzy string matching for .NET.**

A high-performance fork of the original [FuzzySharp](https://github.com/JakeBayer/FuzzySharp), retaining the familiar `Fuzz` and `Process` APIs while adding faster algorithms, cached scorers, parallel extraction, batch scoring, and extended distance APIs.

[![NuGet version](https://img.shields.io/nuget/v/Raffinert.FuzzySharp.svg?style=flat-square)](https://www.nuget.org/packages/Raffinert.FuzzySharp)
[![NuGet downloads](https://img.shields.io/nuget/dt/Raffinert.FuzzySharp?label=Downloads)](https://www.nuget.org/packages/Raffinert.FuzzySharp)
[![Build](https://github.com/Raffinert/Raffinert.FuzzySharp/actions/workflows/build-nuget-packages.yml/badge.svg?branch=master)](https://github.com/Raffinert/Raffinert.FuzzySharp/actions/workflows/build-nuget-packages.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/LICENSE)

Find similar strings, handle typos and OCR errors, search product descriptions, and identify potential duplicate records. Choose the matching algorithm that fits your data rather than treating every difference as the same kind of error.

**[Try the interactive playground](https://raffinert.github.io/Raffinert.FuzzySharp/)** · [Algorithm guide](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/algorithms.md) · [Benchmarks](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/FuzzySharp.Benchmarks/README.md)

Compare 23 metrics and text scorers in your browser with ready-made scenarios, editable inputs, preprocessing and cutoffs. The playground runs the actual .NET library via WebAssembly.

## Why Raffinert.FuzzySharp?

- **Fast:** bit-parallel edit distances, SIMD where supported, and linear-time Jaro matching for long sequences.
- **Flexible:** character distances, token-based similarity, initialisms, abbreviations and generic sequence APIs.
- **Efficient at scale:** cached scorers, score cutoffs, parallel extraction and all-pairs scoring.
- **Practical:** choose a scorer for your use case, search collections with one call, or reuse a configured pipeline.

Selected measured speedups: **95×** over classic FuzzySharp and **1.55×** over Lodestar.Text for the static Levenshtein batch workload; **8.1×** over RapidFuzz C++ for Jaro-Winkler on 10,000-character pairs. These are workload-specific measurements, not universal speedups. See [performance](#performance).

## Installation

```bash
dotnet add package Raffinert.FuzzySharp
```

In Visual Studio's Package Manager Console, use `Install-Package Raffinert.FuzzySharp`.

## Quick Start

```csharp
using Raffinert.FuzzySharp;

// Handle a typo (one adjacent transposition)
OSA.Distance("google", "goolge"); // 1

// Ignore word order
Fuzz.TokenSortRatio("red bosch drill", "bosch drill red"); // 100

// Find text inside a description
Fuzz.PartialRatio("bosch drill", "professional bosch drill 18v"); // 100

// Compare personal names (normalized similarity)
JaroWinkler.Similarity("MARTHA", "MARHTA"); // 0.9611...
```

Find the best candidate in a collection:

```csharp
var choices = new[] { "google", "bing", "duckduckgo" };

var best = Process.ExtractOne("goolge", choices, cutoff: 60);
// best?.Value == "google"
```

`Fuzz` and extraction scores are `double` values on a 0–100 scale. Normalized distance APIs use 0–1, and raw edit distances count operations. `Fuzz` compares strings as given; `Process` extraction defaults to full preprocessing and WeightedRatio.

## Choosing a Scorer

| Use case | Start with | Why |
|---|---|---|
| Ordinary typos | `OSA.Distance` | Adjacent transpositions cost one edit |
| OCR errors | `Levenshtein.Distance` | Insertion, deletion and substitution |
| Complex edit sequences | `DamerauLevenshtein.Distance` | Full transposition-aware edit distance |
| Names and short records | `JaroWinkler.Similarity` | Nearby matches and a prefix bonus |
| Fixed-width codes | `Hamming.Distance` | Counts positional mismatches |
| Invoice numbers, PO numbers, SKUs | Exact match, then OSA or Levenshtein | Suggest candidates; verify identity independently |
| Whole strings or descriptions | `Fuzz.Ratio` | Normalized Indel similarity |
| Reordered names and words | `Fuzz.TokenSortRatio` | Sorts words; retains duplicates |
| Search within longer text | `Fuzz.PartialRatio` | Best partial alignment |
| Incomplete product descriptions | `Fuzz.TokenSetRatio` | Tolerates extra and duplicate tokens |
| Technical attributes | `Fuzz.TokenDifferenceRatio` | Compares whole tokens |
| Initialisms | `Fuzz.TokenInitialismRatio` | Compares initials of a phrase |
| Abbreviated words | `Fuzz.TokenAbbreviationRatio` | Ordered letters inside words |
| Shared prefixes or suffixes | `Prefix.Similarity` / `Postfix.Similarity` | Consecutive matches at an edge |
| General fuzzy search | `Fuzz.WeightedRatio` | Combines applicable text scorers |
| Shared ordered subsequence | `LongestCommonSubsequence` / `Indel` | Measures common sequence or insertion/deletion distance |

The [algorithm guide](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/algorithms.md) explains how each algorithm works, including partial token variants, examples and trade-offs.

### Search versus identity

`Fuzz.TokenSetRatio("bosch drill", "bosch drill 36v")` can return 100 even when another product is intended. Compare critical attributes such as voltage, model, supplier ID, quantity and currency separately. Fuzzy similarity is not a probability of identity; calibrate thresholds with labeled positive and negative examples.

## Search and match collections

### Extract the best candidates

```csharp
using Raffinert.FuzzySharp;
using Raffinert.FuzzySharp.SimilarityRatio;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

var products = new[]
{
    new { Id = 1, Name = "bosch red drill 18v" },
    new { Id = 2, Name = "bosch blue drill 36v" }
};

var matches = Process.ExtractTopBy(
    "red bosch drill",
    products,
    p => p.Name,
    scorer: ScorerCache.Get<TokenSortScorer>(),
    limit: 2,
    cutoff: 60);
```

Choose `ExtractOne` for a single best match (or `null`), `ExtractTop` for a limited ranked list, `ExtractSorted` for all qualifying results in score order, or `ExtractAll` for unsorted results. The `By` variants accept an object selector.

### Reuse work with caching and parallelism

```csharp
using Raffinert.FuzzySharp.SimilarityRatio.Scorer.Composite;

using var scorer = new CachedWeightedRatioScorer("bosch drill");
double score = scorer.Score("bosch drill 18v", scoreCutoff: 70);
```

For repeated searches, configure a reusable pipeline. Automatic caching creates a cached weighted scorer per query:

```csharp
var pipeline = Process.Configure()
    .Cached()
    .Parallel()
    .Build();

var best = pipeline.ExtractOne("bosch drill", new[] { "bosch drill 18v", "hammer" });
```

### Batch comparisons

```csharp
double[,] scores = Process.Cdist(
    new[] { "red drill", "blue drill" },
    new[] { "red drill", "blue drill", "hammer" },
    maxDegreeOfParallelism: -1);
```

`Cdist` returns a dense matrix, with simple Ratio and no preprocessing by default. Short queries can share SIMD vectors on supported hardware. Batch large matrices or filter candidates first.

See the [extraction guide](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/extraction.md) for all overloads, external cached scorers, cancellation and custom scoring.

## Distance APIs

```csharp
using Raffinert.FuzzySharp;
using Raffinert.FuzzySharp.Edits;

int distance = Levenshtein.Distance("kitten", "sitting"); // 3
double similarity = Levenshtein.NormalizedSimilarity("kitten", "sitting"); // 0.5714...
EditOp[] edits = Levenshtein.GetEditOps("kitten", "sitting");

using var cached = new Levenshtein("kitten");
int result = cached.DistanceFrom("sitting", scoreCutoff: 1); // 2 (cutoff + 1)
```

See [distance APIs](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/distance-api.md) for all metrics, cached instances, generic sequences, edit costs and cutoff semantics.

## String Preprocessors

```csharp
using Raffinert.FuzzySharp.PreProcess;

Fuzz.Ratio("ABC-DEF", "abc def", StringPreprocessor.Full); // 100
```

`Full` lowercases, replaces each non-alphanumeric character with a space and trims the ends. It does not collapse repeated spaces. `Process` uses it by default; pass `StringPreprocessor.None` or a custom function to override. Apply the same preprocessing to cached queries and their candidates.

## Performance

![Large Levenshtein workload: Quickenshtein 8.202 ms, Lodestar.Text 1.739 ms, Raffinert static 1.120 ms and cached 0.914 ms.](https://raw.githubusercontent.com/Raffinert/Raffinert.FuzzySharp/master/docs/assets/levenshtein-benchmark.svg)

400 ordered comparisons of 20 seeded strings, lengths 3–1,023, measured on December 9, 2026. Raffinert.FuzzySharp 7.0.1 static and cached paths are shown separately; the cached path reuses one instance per source. The full results also include classic FuzzySharp, Fastenshtein and naive DP.

| Jaro-Winkler length | RapidFuzz C++ | Raffinert.FuzzySharp | Speedup |
|---:|---:|---:|---:|
| 100 | 945 ns | 631 ns | 1.5× |
| 1,000 | 17.8 μs | 5.1 μs | 3.5× |
| 10,000 | 409 μs | 51 μs | 8.1× |

Jaro-Winkler single-pair benchmark, December 5, 2026. Results depend on data and hardware.

[Full benchmark tables and reproduction instructions](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/FuzzySharp.Benchmarks/README.md) · [Performance and optimization guide](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/performance.md)

## Documentation

| Guide | Covers |
|---|---|
| [Algorithms](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/algorithms.md) | When and why to choose each scorer, with examples |
| [Search and extraction](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/extraction.md) | Process, pipelines, cached scorers, Cdist, cancellation |
| [Distance APIs](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/distance-api.md) | Raw and normalized metrics, generic sequences, edit operations |
| [Performance](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/performance.md) | Choosing workloads, cutoffs, caching, full benchmark data |
| [Custom scorers](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/docs/custom-scorers.md) | IRatioScorer, ScorerBase, custom cutoff implementations |

## AI Assistants

The repository ships an [Agent Skill](https://agentskills.io) for this library, [`skills/raffinert-fuzzysharp`](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/skills/raffinert-fuzzysharp/SKILL.md), and an [`llms.txt`](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/llms.txt). Install the skill with the [`skills`](https://github.com/vercel-labs/skills) CLI:

```bash
npx skills add Raffinert/Raffinert.FuzzySharp        # add -g for all projects, -a <agent> to choose assistants
```

Or copy the `raffinert-fuzzysharp` folder into your assistant's skills folder (`.claude/skills/`, `.github/skills/` or `.agents/skills/`).

## License and credits

Licensed under the [MIT License](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/LICENSE). Inspired by SeatGeek's FuzzyWuzzy and RapidFuzz, originally forked from [FuzzySharp](https://github.com/JakeBayer/FuzzySharp).

- [Adam Cohen (seatgeek/fuzzywuzzy)](https://chairnerd.seatgeek.com/fuzzywuzzy-fuzzy-string-matching-in-python/)
- [Antti Haapala (python-Levenshtein)](https://github.com/ztane)
- [David Necas (python-Levenshtein)](http://publications.physics.muni.cz/author/yeti)
- [Jacob Bayer (original FuzzySharp library)](https://github.com/JakeBayer/FuzzySharp)
- [Max Bachmann (RapidFuzz)](https://github.com/rapidfuzz/RapidFuzz)
- [Mikko Ohtamaa (python-Levenshtein)](https://github.com/miohtama/python-Levenshtein)
- [Panayiotis (Java implementation)](https://github.com/xdrop)

## Support

Support the project through [GitHub Sponsors](https://github.com/sponsors/ycherkes) or via [PayPal](https://www.paypal.com/donate/?business=KXGF7CMW8Y8WJ).

See [CHANGELOG.md](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/CHANGELOG.md) for release history.

## Terms of use<sup>[?](https://github.com/Tyrrrz/.github/blob/master/docs/why-so-political.md)</sup>

By using this project or its source code, for any purpose and in any shape or form, you grant your **implicit agreement** to all the following statements:

- You **condemn Russia and its military aggression against Ukraine**
- You **recognize that Russia is an occupant that unlawfully invaded a sovereign state**
- You **support Ukraine's territorial integrity, including its claims over temporarily occupied territories of Crimea and Donbas**
- You **reject false narratives perpetuated by Russian state propaganda**

To learn more about the war and how you can help, [click here](https://stand-with-ukraine.pp.ua). Glory to Ukraine! 🇺🇦

# Changelog

## v7.0.2

*Faster extraction and score matrix with the built-in scorers*

- `Process.ExtractOne`, `ExtractTop`, `ExtractSorted` and `ExtractAll` with the built-in `DefaultRatioScorer` or `WeightedRatioScorer` hold the processed query in a cached scorer for the whole call, so its pattern table (and, for weighted ratio, its sorted tokens) is built once instead of once per choice. Scores, indices and tie order are those of scoring every pair; a collection of fewer than three choices keeps the pairwise path.
- `CachedWeightedRatioScorer` splits and sorts its query once and scores each candidate through the same single-pass token comparison as `WeightedRatioScorer`, instead of separate cached token-sort and token-set scorers that each split and sorted the candidate again; those are now built only for inputs the single pass declines. It is no longer slower than the stateless scorer.
- Weighted token scoring no longer sorts the intersection and differences of two already sorted token lists again: each sort is a culture comparison per token.
- `Ratio` with a cutoff (stateless and cached) tests the length bound with one division and computes the exact minimum LCS only for patterns longer than 128 characters, where it narrows the band; for shorter ones those divisions made each scored pair about 1.5 times slower.
- `Process.Cdist` with `DefaultRatioScorer` packs two SIMD registers of queries per pass (independent recurrences fill each other's latency), adds 8-bit lanes for queries of up to 8 characters, reads its mask table without bounds checks, gathers LCS counts per block of 64 choices and turns each row into ratios a vector at a time, with bit-identical scores. A width class holding a single query scores it as a held row.
- On the phrase corpus Lodestar.Fuzzy benchmarks against (`ExtractOne` over 1,000 phrases of 1–6 words; one P-core, tiering disabled): `Ratio` 42.0 → 28.7 µs, `WeightedRatio` 1,436 → ~1,000 µs (10,000 phrases: 7,187 → ~4,700 µs); `Cdist` with `Ratio` 18.8 → 12.4 µs at 50 × 50, 332 → 229 µs at 200 × 200 and 2,126 → ~1,270 µs at 500 × 500. The three-record extraction benchmarks: `ExtractOneBy` 4.13 → 2.03 µs, `ExtractAllBy` 4.31 → 3.89 µs, each allocating about 350 B more for the cached query scorer.
- Token-based scorers still sort tokens by the current culture, as FuzzySharp always has, which costs ICU comparisons that RapidFuzz and Lodestar.Fuzzy (ordinal sorting) do not pay: on these phrases `WeightedRatio` is about 1.2–1.45 times faster with invariant globalization. Sorting ordinally would change scores, so it is not done here.

## v7.0.1

*Faster Levenshtein distance and long-text LCS (Ratio, PartialRatio, WeightedRatio, Indel)*

- Patterns of three or more 64-bit words (more than 128 characters) run Myers' blocked recurrence column-wise: a group of adjacent words sweeps the whole text with its state in registers and hands the horizontal delta (+1/-1) at every position to the next group, so no addition carry crosses words (Myers 1999). On .NET 8+ with AVX2 the groups are SIMD: lane k holds word b + k and runs one text position behind lane k - 1, so the delta it needs moves up one lane per step; two vectors (8 words with AVX2, 16 with AVX-512) run per step, and each lane loads its mask through `Unsafe.Add` without bounds checks (no unsafe code or pointers: the AVX2 gather needs a pointer and measured no faster). The last group may leave lanes idle. Three-word patterns use a row-wise kernel with all words in registers.
- Without a cutoff, patterns of three or more words first try narrow bands: a single 64-bit band of 31 (exact when the distance fits) that gives up after 24 rows on dissimilar pairs, then, extrapolated from where it stopped, a Ukkonen band when it covers at most a third of the words. Similar long strings become several times faster.
- One-word patterns keep VP as two terms, which shortens the per-character dependency chain from eleven operations to nine, and read the distance from the last column (`n + popcount(VP) - popcount(VN)`) instead of updating a score per character. Two-word patterns pass the horizontal delta between their words instead of an addition carry.
- The LCS behind `Ratio`, `PartialRatio`, `WeightedRatio`, `Indel` and `LongestCommonSubsequence` runs in the same skewed lane groups on .NET 8+ with AVX2 for patterns of six or more words (more than 320 characters): Hyyrö's recurrence passes only an addition carry between words, so lane k adds the carry lane k - 1 produced one step earlier. 1.1–1.8 times faster at 512 characters and 1.75–2.4 times at 4,000 (ASCII, Cyrillic and mixed scripts; table in the benchmarks README). With a cutoff, a band covering more than three fifths of the words runs the exact lane-group recurrence instead.
- Non-Latin-1 symbols on the page of the pattern's first such symbol (one script, such as Cyrillic or Greek) are looked up through a page index instead of the hash table, which is only allocated once a symbol from another page appears; the per-pattern buffer starts with room for 64 symbols.
- Against Lodestar.Text 0.7.0 (`Lodestar.Text.Distances.Levenshtein.Distance`, same distances): 1.06–1.66 times faster at 64 characters, 1.2–1.45 times at 256, 2.3–3.6 times at 1,000 and 2.7–7.9 times at 4,000 (ASCII and Cyrillic, similar and random pairs); at 16 ASCII characters Lodestar.Text stays 5–15 ns ahead. On the large Levenshtein workload the static API takes 2.40 ms per batch against Lodestar.Text's 3.58 ms, and instances 1.75 ms. Table and method in the benchmarks README.
- Pattern vectors grow by 8 bytes (the page index reference and page); the large workload's 20 instances allocate 2,240 B instead of 2,080 B. The page index is rented from the array pool, so cached scorers and instances allocate only those 8 bytes more (`CachedScorerBenchmarks`); the reused vector of the static APIs owns its page index.

## v7.0.0

*Score cutoffs in the public API*

- **Breaking:** `IRatioScorer` and `ICachedRatioScorer` (and the generic `IRatioScorer<T>` / `ICachedRatioScorer<T>`) gain `Score(..., double scoreCutoff)`, which returns the exact score when it reaches the cutoff and 0 otherwise. `ScorerBase` and `ScorerBase<T>`/`CachedScorerBase<T>` implement it by scoring in full and filtering, so scorers derived from them need no change; classes that implement the interfaces directly must add it.
- Built-in scorers use the cutoff to skip work: `WeightedRatio` (stateless and cached) skips partial/token parts or the whole pair by exact upper bounds, `Ratio` skips pairs by the length bound, and `PartialRatio` on patterns up to 64 units starts its window search from the cutoff. Other built-in scorers filter the full score for now.
- Added `Fuzz.*(input1, input2, double scoreCutoff)` overloads for every ratio.
- Restored `scoreCutoff` on the static `Levenshtein`, `Indel` and `LongestCommonSubsequence` distance and similarity methods, with RapidFuzz semantics: a distance above the cutoff returns `scoreCutoff + 1` (normalized: 1) and a similarity below it 0. The length difference is checked first, so pairs it rules out are not computed.
- Banded LCS (Ukkonen): a cutoff on `Ratio` (stateless and cached), `TokenSortRatio` (cached), the base ratio inside `WeightedRatio`, `LongestCommonSubsequence.Similarity` and `Indel.Distance` becomes a minimum LCS length, and patterns of three or more 64-bit words then update only the words of each row inside the band that every common subsequence of that length lies in. The minimum LCS for a ratio cutoff is corrected with the exact floating-point steps of the ratio, so rounding cannot move a pair across the cutoff. Extraction benefits through the running bound. On 3,000-character texts, `Fuzz.Ratio` with cutoff 90 became about 4 times faster, `Indel.Distance` with a 5% maximum about 7 times, and `ExtractOne` with `Ratio` about 1.8 times; strings up to 128 characters are unaffected.
- Banded Levenshtein: with a cutoff, `Levenshtein.Distance`, `Similarity`, `NormalizedDistance` and `NormalizedSimilarity` (uniform costs, and replacement cost 2 through the banded LCS) turn the cutoff into a maximum distance k, and patterns of three or more words update only the words of each row that an alignment of cost at most k can pass through. Normalized cutoffs are converted with the exact floating-point steps of the result. On 3,000-character texts, `Levenshtein.Distance` with a 5% maximum became about 6.8 times faster and `NormalizedSimilarity` with cutoff 0.9 about 4.9 times. A maximum of 31 or less on patterns longer than 64 runs a single 64-bit word along the diagonal (Hyyrö 2003, as RapidFuzz's small band): about 2 times faster again at 500–3,000 characters. A maximum of 3 or less tries every edit script that fits (mbleven), without a pattern vector: 1.6–5 times faster at 20–64 characters and 14–17 times at 500 or more.
- New distance metrics, as in RapidFuzz: `Jaro`, `JaroWinkler` (prefix weight 0–0.25, default 0.1), `Hamming` (with `pad`), `Prefix` and `Postfix`, each with `Distance`, `Similarity`, `NormalizedDistance` and `NormalizedSimilarity` for spans and strings, an optional processor and `scoreCutoff`. Jaro matches characters with 64-bit masks when both inputs fit in one word and through a position index in O(m + n) otherwise (about 55 times faster than a window scan at 1,000 characters), and skips pairs whose length or match count bounds the score below the cutoff. Hamming compares 8 to 32 chars per step with SIMD on .NET 8+ and stops at the cutoff. The common prefix and suffix (`Prefix`, `Postfix` and the affix trimming before every metric) compare 8 to 32 chars per step on .NET 8+: `Postfix` is up to 11 times faster at 100–1,000 characters and `Fuzz.Ratio` of long near-identical texts up to 7 times. `new Jaro(source)` and `new JaroWinkler(source, prefixWeight)` index the source once for one-to-many search (`SimilarityWith`, `DistanceFrom`, same results as the static methods); the position index uses chars up to 255 as direct indexes, without per-element id buffers. The 64-bit mask kernel only needs the first string to fit in one word, so the second can have any length. On single pairs Jaro is 1.6×, 3.3× and 7.6× faster than RapidFuzz C++ at 100, 1,000 and 10,000 chars, with equal scores. With a cutoff, Jaro and Jaro-Winkler stop matching once the remaining text cannot supply enough matches (positional filter) and stop counting transpositions past the most the cutoff allows: 1.3–2.3 times faster in a 1 × 1,000 search with cutoffs 0.8–0.9. `Distance` and `DistanceFrom` turn a distance cutoff into a slightly lower similarity cutoff, so they get the same early exits.
- New `OSA` (optimal string alignment, Hyyrö's bit-parallel algorithm, one word or linked words) and `DamerauLevenshtein` (Zhao and Sahni, O(len1 · len2)) distances with the same API and RapidFuzz semantics.
- New `Process.Cdist(queries, choices, processor, scorer, cutoff, maxDegreeOfParallelism, cancellationToken)`, as RapidFuzz's `cdist`: the `[queries, choices]` score matrix, optionally in parallel. With `DefaultRatioScorer` on .NET 8+, up to 16 queries of at most 64 characters share one 256-bit vector and are scored in one pass over each choice: about 8 times faster than a cached scorer per query on 100 × 10,000 names. `WeightedRatio` and longer queries reuse one cached scorer per query. Defaults follow RapidFuzz: simple ratio and no preprocessing (unlike the other `Process` methods, which default to weighted ratio and full preprocessing).
- **Breaking:** `ICachedStrategy` gains `Calculate(string input2, double scoreCutoff)` for the cached ratio paths above.
- Extraction calls the new scorer method directly; the internal capability interfaces are gone.
- `ExtractOne`, `ExtractTop` and `ExtractAll`/`ExtractSorted` (sequential, parallel and cached) pass the score a candidate must beat to the built-in `WeightedRatio` and `Ratio` scorers: the cutoff, the current best for `ExtractOne`, and the lowest kept score once the `ExtractTop` heap is full. The scorers skip partial and token scoring, or the whole pair, when exact upper bounds (the length bound of the Indel ratio and the scaled maximum of each component) cannot exceed it. Results, scores and tie order are unchanged; any score above the bound is exact. On 20,000 multi-word names, default `ExtractOne` became about 3 times faster, cached `ExtractOne` about 3.2 times, `ExtractTop(5)` about 1.3 times and `ExtractOne` with `Ratio` about 1.2 times. Custom scorers are scored in full as before.
- **Breaking:** `WeightedRatioScorer` is now `sealed`, so the score-bound path cannot bypass an overridden `Score`. A public GitHub code search found no subclasses outside copies of the library; wrap the scorer instead of deriving from it.

## v6.0.4

- Added stack-backed character masks for short `Ratio` and score-only `PartialRatio` calls, retaining generic alignment and multiword search behavior.
- Avoided partial-ratio window searches when the inputs have disjoint alphabets, including unequal-length inputs.
- Skipped `PartialRatio` prefix/suffix scans when the exact scores of the outer windows prove that no edge can beat the best window.
- Added a direct character LCS kernel (register state for one and two words, branch-free word carry), per-thread clean pattern tables and an open-addressed index for non-Latin-1 symbols, speeding up long `Ratio`, `TokenSetRatio` and `PartialRatio` and removing a dictionary allocation per pattern.
- Levenshtein distance on characters reads masks straight from the pattern table instead of through the vector interface, keeps two-word patterns (65–128 units) in registers, and every bit-parallel Levenshtein path updates the score without data-dependent branches. The static `Levenshtein.Distance` keeps patterns up to 64 units, and ASCII ones up to 128, on the stack. Pattern tables gather Latin-1 presence in registers. The large Levenshtein benchmark drops from 2.36 to 1.70 ms per batch with instances and to 1.83 ms with the static API.
- One-call APIs on long character inputs (`Fuzz.Ratio`, `Fuzz.PartialRatio` and the static `Levenshtein`, `Indel` and `LongestCommonSubsequence` methods) reuse two per-thread pattern vectors and allocate nothing. Per-thread pattern tables now keep the two largest tables: replacing only the first one made equal-length `PartialRatio` above 64 units allocate its tables (up to 66 KB) on every call once shorter inputs had filled the slots.
- Replaced the partial-ratio window lists with the existing pooled scores buffer and skipped stack zero-initialization on short Unicode scoring paths.
- `PartialRatio` returns 100 at once when the shorter string occurs in the longer one (ordinal), before building masks or renting buffers.
- Cached weighted scoring skips token sort/set work when both the query and the candidate are single tokens, as stateless scoring already did; cached token-set scoring returns 0 for an empty query without splitting the candidate.
- Added exact upper-bound exits to stateless and cached weighted scoring, plus single-token shortcuts.
- Reused token preparation in weighted scoring; on .NET 6 and later, small built-in token sets use spans while preserving whitespace and culture-sensitive sorting semantics.
- Added randomized Unicode, hash-collision, culture, allocation and distant-window regression tests, and optional three-way benchmarks against a pinned FuzzySharp revision and Lodestar.

## v6.0.3

- Accelerated `PartialRatio` prefix and suffix scoring with incremental bit-parallel LCS rows while preserving full-window search and alignment tie ordering.
- Reused single-word pattern masks for reversed suffix scans, removing the extra pattern-vector allocation for inputs up to 64 elements.
- Combined multiword partial-ratio mask presence checks and retrieval into one lookup, avoiding duplicate dictionary searches for generic and non-ASCII inputs.
- Simplified multiword LCS updates by eliminating unnecessary borrow propagation in similarity and matrix calculations.
- Reduced built-in `TokenSetRatio` and cached scorer work with exact prefix-length scores and an early return for nonempty token subsets; custom scorer behavior is preserved.
- Added exhaustive dynamic-programming checks for long partial-ratio windows, edge alignments, word boundaries, and short-input allocations.

## v6.0.2

- Reduced parallel extraction allocations by using indexed choices directly and pooling top-N score buffers.
- Added an early exit for high-similarity weighted scores when the base score cannot be beaten.
- Reduced cached token-set scoring allocations by reusing the query token set without cloning it per call.
- Added performance benchmarks and regression coverage for cached scoring, tie ordering, and one-shot choice sequences.

## v6.0.1

- Fixed `PartialRatio` false exact matches for near-perfect long strings.
- Clarified `PartialRatio` empty-input semantics: two empty inputs score 100; one empty input scores 0.
- Corrected cached `WeightedRatio` token-sort scoring to match uncached results and dispose its owned strategy.
- Added validation for `ExtractTop` limits; zero performs no work and negative limits throw `ArgumentOutOfRangeException`.
- Made the default string preprocessor's casing culture-invariant.

## v6.0.0

*Double-precision scoring and simplified distance APIs*

- **Breaking:** Removed `scoreCutoff` from the Indel, Levenshtein, LCS, and partial-ratio APIs.
- **Breaking:** Scorers, scoring strategies, `Fuzz` methods, and extracted-result scores now use `double` and preserve fractional similarity values.
- Extraction `cutoff` parameters now accept `double` values.
- Optimized pattern-match-vector construction with bulk character population, a dedicated single-block fast path, lazy non-ASCII storage, and direct dense-mask lookup for ASCII characters.

## v5.0.3

*Extractor selection performance and allocation improvements*

- Optimized `ExtractOne` and `ExtractTop` across the standard, cached, parallel, and parallel-cached extractors by selecting candidates directly instead of materializing every qualifying `ExtractedResult` and then using LINQ `Max` or `MaxN`.
- `ExtractOne` now tracks the best candidate during scoring; `ExtractTop` retains only the requested number of candidates in a bounded heap.
- Parallel extractors score candidates independently and reduce local results while preserving score ordering and first-occurrence tie-breaking.
- Added extractor selection regression tests and benchmarks for sequential, cached, parallel, and parallel-cached paths.

## v5.0.2

*Levenshtein/LCS correctness and cutoff semantics*

- Fixed `Levenshtein.Distance<T>` weighted dispatch so non-fast-path weights correctly use `GenericDistance` and return the computed value.
- Corrected `LevenshteinMaximum` length-difference math and aligned `Similarity` cutoff handling with RapidFuzz semantics by converting similarity cutoffs to distance cutoffs.
- Fixed `NormalizedSimilarity` cutoff flow to use the corresponding normalized-distance cutoff (`1 - similarityCutoff`).
- Made Levenshtein cutoff short-circuit strict-safe in both single- and multi-block paths using a remaining-length lower bound (`dist > cutoff + remaining`).
- Added Levenshtein tests for weighted cases, cutoff behavior, maximum formula, and recoverable-prefix cutoff safety.
- Updated multi-block LCS update logic and matrix construction to use the correct `u = S & U` transition form with consolidated per-block loops.

## v5.0.1

*LongestCommonSubsequence matrix correctness for long inputs*

- Fixed `LongestCommonSubsequence` matrix update logic for `s1.Length > 64` to match RapidFuzz LCSseq references.
- Corrected transition from using raw mask arithmetic (`S +/- U`) to the proper bit-parallel form based on `u = S & U`, then `S = (S + u) | (S - u)`.
- Refactored the multi-block add/sub computation into a single per-block loop while preserving carry/borrow behavior.
- This fixes incorrect early matrix rows (including the second-row failure case) and downstream reconstruction issues in `GetEditOps` and `MatchingBlocks` for long sequences.

## v5.0.0

*Breaking API changes and preprocessing fixes*

- **Breaking:** Replaced `PreprocessMode`-based APIs with `Func<string, string>` preprocessors across public scoring/extraction APIs. Calls that passed `PreprocessMode.Full`/`PreprocessMode.None` must now pass `StringPreprocessor.Full`/`StringPreprocessor.None` (or a custom delegate).
- **Breaking:** Renamed `PreProcess.StringPreprocessorFactory` to `PreProcess.StringPreprocessor`.
- **Breaking:** Renamed generic extraction methods from `Process.Extract*` to `Process.Extract*By` when an extractor delegate is provided (for example, `ExtractOne` -> `ExtractOneBy`, `ExtractTop` -> `ExtractTopBy`).
- Fixed missing preprocessing in several internal extraction/scoring paths so configured preprocessors are now applied consistently.

## v4.0.2

- Added `string query` overloads for generic choice extraction, allowing a plain string query to be matched against `IEnumerable<T>` choices with a `Func<T, string>` processor.
- Added `ExtractOne`, `ExtractSorted`, and `ExtractTop` support for this overload shape in the sequential and parallel result extractors.
- Extended the `Process` API for string-query generic choice extraction and added matching `ProcessPipeline` overloads for `ExtractTop` and `ExtractOne`.
- Added tests covering string-query generic choice extraction for `Process` and `ProcessPipeline`.

## v4.0.1
- Removed unnecessary abstractions CachedScorerBase and CachedStrategySensitiveScorerBase.

## v4.0.0

*Fluent Pipeline API, Caching, and Parallelism*

- **New fluent builder API** (`Process.Configure()`) for building reusable, immutable pipelines with preconfigured scoring, caching, and parallel execution.
- **Automatic caching** (`.Cached()`) creates a `CachedWeightedRatioScorer` per extraction call for improved performance.
- **External scorer caching** (`.Cached(scorer)`) enables across-run caching by reusing a pre-initialized `ICachedRatioScorer`.
- **Parallel execution** (`.Parallel()`) with configurable `ParallelOptions` including `CancellationToken` support.
- Builder methods are **order independent** — `.Cached().Parallel()` and `.Parallel().Cached()` produce identical results.
- **Type-safe builder design** — the type system prevents invalid configurations (e.g., passing an `IRatioScorer` to a cached pipeline).

## v3.0.9

Implemented RapidFuzz-style window pruning for the full-width partial ratio scan so it avoids evaluating every window when len2 > len1, and adjusted the suffix loop to cover the last full-width window.

## v3.0.8

Removed finalizers from CharMaskBuffer and DictionarySlimPooled as they don't use unmanaged resources.

## v3.0.7

Improved LongestCommonSequence for faster execution. This caused the PartialRatioStrategy speedup.

## v3.0.6

Optimized TokenInitialismRatio for faster execution and reduced memory allocations.

## v3.0.5

Return netstandard2.0 support, small code cleanup.

## v3.0.4

Remove unnecessary dependency, thanks to @laicasaane.

## v3.0.3

Fix partial ratio issue with empty strings, more tests.

## v3.0.1, v3.0.2

Fix critical issue with strings that contain more than 64 unique characters. The issue was introduced in v3.0.0.

## v3.0.0

*Partial Ratio Accuracy and Performance Update*

- **Fixes multiple bugs in the Partial Ratio implementation.** In earlier versions, `Fuzz.PartialRatio` could return suboptimal scores in certain cases (for example, when a short string appeared multiple times in a longer string, it didn't always pick the highest scoring match).
- **Performance Optimizations:** All distance calculations were rewritten to use bit-parallel algorithms. Additionally, the `Levenshtein.Instance`, `Indel.Instance` and `LongestCommonSequence.Instance` classes may help get max speedup — see [BenchmarkAll.FuzzySharpDistanceFrom](https://github.com/Raffinert/FuzzySharp/blob/master/FuzzySharp.Benchmarks/BenchmarkAll.cs#L213).
- Bit-parallel implementations are highly borrowed from the MIT-licensed Python library [RapidFuzz](https://github.com/rapidfuzz/RapidFuzz).

## v2.0.3

Accent to performance and allocations. See [Benchmark](https://github.com/Raffinert/FuzzySharp/blob/dc2b858dc4cc56d8cdf26411904e255a019b0549/FuzzySharp.Benchmarks/BenchmarkDotNet.Artifacts/results/Raffinert.FuzzySharp.Benchmarks.BenchmarkAll-report-github.md).
Support local languages more naturally (removed regexps "a-zA-Z"). All regexps were replaced with string manipulations (fixes [PR!7](https://github.com/JakeBayer/FuzzySharp/pull/7)).
Extra performance improvement, reused approach [Dmitry Sushchevsky](https://github.com/blowin) — see [PR!42](https://github.com/JakeBayer/FuzzySharp/pull/42).
Implemented new `Process.ExtractAll` method, see [Issue!46](https://github.com/JakeBayer/FuzzySharp/issues/46).
Remove support of outdated/vulnerable platforms netcoreapp2.0; netcoreapp2.1; netstandard1.6.

## v2.0.0

As of 2.0.0, all empty strings will return a score of 0. Prior, the partial scoring system would return a score of 100, regardless if the other input had correct value or not. This was a result of the partial scoring system returning an empty set for the matching blocks. As a result, this led to incorrect values in the composite scores; several of them (token set, token sort) relied on the prior value of empty strings.

As a result, many 1.X.X unit tests may be broken with the 2.X.X upgrade, but the upgrade to the 2.X.X series is recommended regardless, as it is closer to the ideal behavior of the library.

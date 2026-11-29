# Character scoring optimization experiment

This local experiment compares the character fast paths with the unchanged
Raffinert.FuzzySharp 6.0.3 library sources at
[`ac2e0a2`](https://github.com/Raffinert/FuzzySharp/commit/ac2e0a280bbed232174c38f18c8ed1df36ecc7bf)
and Lodestar. The tables below were measured against an unmodified Lodestar
source build at
[`52d30ea`](https://github.com/CyrilB1531/lodestar/tree/52d30eae62e4222014d789d30dd0de8c5e07bb4d)
(unreleased Lodestar.Fuzzy 0.5.1). The runner now references the published
`Lodestar.Fuzzy` 0.5.0 package instead, which brings `Lodestar.Text` 0.7.0 and
`Lodestar.Abstractions` 0.2.0, so no Lodestar checkout or build is needed. All
388 scores agree with that package as well, and a repeat of 24 workloads
(Original, 0016-Cyrillic-Equal, 0065-Cyrillic-Near, 0128-ASCII-Near and
1024-Mixed-Near for all four operations, plus extraction) measured the package
within 0.98–1.02× of the source build in 23 of them, with identical allocations;
0065-Cyrillic-Near TokenSetRatio measured 0.91×, in a run where Before moved by
0.95× (`artifacts/optimization-nuget-lodestar`). The earlier
[Lodestar comparison](Lodestar-README.md) remains a separate historical
measurement of 6.0.3.

## Changes under test

- Character-specific, stack-backed LCS masks for patterns up to 64 UTF-16 units:
  direct indexing for ASCII and bounded open addressing for other characters.
- Separate score-only partial-ratio paths for equal-length and windowed inputs.
  Equal-length Unicode inputs resolve masks once and reuse them for both edges.
  Unequal inputs with patterns up to eight units retain the direct generic path;
  its lower setup cost was faster than the new windowed path in the probe.
  The generic alignment implementation retains its coordinate and tie rules;
  the existing multiword window-search algorithm remains in use above 64 units.
- An exact disjoint-alphabet exit before partial-ratio window allocation/search
  for length ratios up to eight. Longer texts retain window pruning without a
  mandatory full-text scan, following the distant-window benchmark results.
- Partial-ratio edge-scan skips. Every prefix shorter than the pattern lies in the
  first window, and every suffix without its last symbol lies in the last window,
  so their exact window LCS values bound the edge LCS. A prefix or suffix scan
  (and the reversed pattern it needs) is skipped only when that bound cannot
  beat the best score found so far; results and alignment tie order are unchanged.
  This applies to both the generic multiword path and the short character path.
- A direct LCS kernel on the character pattern vector, used by `Ratio`, window
  distances and multiword edge scans for `char` input instead of one interface
  call per symbol. One and two words use register state; more words use stack
  state instead of a pooled array, and absent symbols are skipped. The word
  carry is computed without a branch (`(u | (s & ~sum)) >> 63`).
- Character pattern tables for patterns up to 4,096 units come from two
  per-thread slots and are returned clean by clearing only populated entries,
  instead of renting and clearing 256 × words values per vector. Symbols above
  Latin-1 use a pooled open-addressed table with linear probing instead of a
  pooled dictionary object.
- The generic partial-ratio window queue uses the scores rental instead of two
  lists, keeping the breadth-first order and therefore alignment tie order.
- Each short stack table is zeroed once: `[SkipLocalsInit]` plus one clear on
  the short score-only partial-ratio paths and the Unicode branch of short
  `Ratio`, and the runtime's zeroing alone on its ASCII branch; see
  [Measured decisions](#measured-decisions).
- Weighted-ratio exits based on the remaining branches' maximum possible score,
  while retaining the legacy full token-sort/token-set partial branch.
- Shared token preparation and small stack-backed token ranges on .NET 6+.
  This path is limited to 16 raw tokens per input and 256 combined UTF-16 units;
  the measured large-token fallback avoids speculative parsing above that size.
  Whitespace uses `char.IsWhiteSpace`; token equality remains ordinal and sorting
  uses the current culture. Culture-equivalent distinct tokens fall back to the
  original string sorting path. Custom token-set scorers retain their strategy.
  Weighted scoring can reuse an identical token multiset after checking the
  culture-sensitive order, avoiding the second sort and both joined strings.

## Reproduction

The runner accepts an optional `Before` assembly built from a Git revision and
checks its scores exactly before timing. Lodestar agreement uses tolerance
`1e-9`, as in the original comparison. Extraction uses identical candidates and
unique top scores; no public cached Lodestar counterpart is assumed.

```powershell
./FuzzySharp.Benchmarks/Compare-Lodestar.ps1 `
  -BaselineRef ac2e0a280bbed232174c38f18c8ed1df36ecc7bf `
  -Filter @('*LodestarComparisonBenchmarks*', '*LodestarExtractionBenchmarks*')
```

The default profile uses logical CPU 10 (P-core, affinity 1024), disabled JIT
tiering/PGO, two process launches, five warmups, seven measured iterations per
launch, 200 ms target iteration time and no outlier removal. `-DefaultJit`
selects the runtime's default tiering/PGO behavior for a separate sensitivity
check; it then defaults to 50 warmups, the count the 1024-unit workloads needed
to finish tiering up (`-WarmupCount` overrides either default,
see [Default JIT and dynamic PGO](#default-jit-and-dynamic-pgo)). Host: Intel Core Ultra 9 275HX, Windows 11, .NET 10.0.15, SDK 11.0.100,
BenchmarkDotNet 0.15.8.

## Correctness checks

The 388-pair scoring matrix covers lengths 8–1024, ASCII/Cyrillic/mixed BMP
Unicode, independent equal-length strings, exact and near embedded substrings,
and disjoint alphabets. The measured subset contains 44 scoring workloads and
four extraction workloads, each with current, Before and Lodestar methods.

Additional tests compare short Ratio scores with independent dynamic-programming
LCS and PartialRatio with the generic implementation, including NUL, surrogate
units, hash collisions, bit 63, and distant windows in 10,064-character texts.
The character LCS kernel is compared with dynamic-programming LCS for 1–4,097
units; other tests check that per-thread tables come back clean (nested
vectors, changing sizes, double dispose), that the non-Latin-1 index grows
correctly up to 5,000 distinct symbols, that edge skips keep winning prefixes
and suffixes, and that stack zero-initialization is skipped on every target.
Token preparation and cached/stateless weighted scoring are checked under
en-US, tr-TR, uk-UA and ja-JP cultures, including composed/decomposed text and
non-ASCII whitespace. These checks cover the stated inputs, rather than proving
universal equivalence with Lodestar.

## Results

Measured locally on 2026-11-28. Times below are nanoseconds per operation, mean ± 99.9% confidence-interval half-width. Before/current/Lodestar are paired within each run; speedups divide the two reported means.

All 144 methods (44 scoring workloads and four extraction workloads, each current/Before/Lodestar) were measured in one run. The short ASCII `Ratio` table was then changed to rely on the runtime's stack zeroing alone (see [Measured decisions](#measured-decisions)); every workload on that path (Original, 0008-ASCII-Near, 0064-ASCII-Near), two Unicode controls (0016-Cyrillic-Equal, 0032-Mixed-Exact) and the extraction workloads were measured again, and the 0016-Cyrillic-Equal group was repeated once more after a noisy Ratio row (46 ± 17 ns; 31.2 ± 0.4 ns on repeat). The multi-token and distant-window A/B checks come from a repeat of the earlier code, which those paths share. All runs used the two-launch profile above with no observations removed; repeated rows replace the earlier ones and are not averaged.

Across 44 scoring workloads, current/Lodestar confidence intervals are separated in 35 current wins and 8 current losses; 1 overlap. No current scoring mean is over 5% slower than Before on this matrix. This is a description of these measured workloads, not a universal performance guarantee.

Local raw CSV and full BenchmarkDotNet reports are retained under `artifacts/optimization-round3-tc0/results`, `artifacts/optimization-round3-extra/results`, `artifacts/optimization-round4-tc0/results` and `artifacts/optimization-round4-recheck/results` (ignored build artifacts); earlier intermediate runs (`optimization-final`, `-refined`, `-fallback-final`, `-edgebound-*`, `-kernel-tc0`, `-round2-tc0`) document how each change was measured. `artifacts/optimization-scores.csv` records the 388 score checks. Final tests pass on .NET 8/10 (5,320 each) and .NET Framework 4.6.2/4.7.2 (5,313 each); all 12 library targets build.

### Ratio

| Scenario | Before | Current | Lodestar | Before / current | Lodestar / current | Allocated: before / current / Lodestar |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 0008-ASCII-Near | 68.72 ± 0.49 | 32.52 ± 0.08 | 34.96 ± 0.09 | 2.11× | 1.08× | 80 B / 0 B / 0 B |
| 0016-Cyrillic-Equal | 284.68 ± 1.51 | 31.18 ± 0.37 | 239.03 ± 1.27 | 9.13× | 7.67× | 144 B / 0 B / 0 B |
| 0032-Mixed-Exact | 334.31 ± 5.80 | 92.99 ± 0.22 | 315.56 ± 1.61 | 3.60× | 3.39× | 144 B / 0 B / 0 B |
| 0064-ASCII-Near | 279.21 ± 1.38 | 173.32 ± 0.22 | 167.51 ± 0.30 | 1.61× | 0.97× | 80 B / 0 B / 0 B |
| 0065-ASCII-Exact | 525.17 ± 1.73 | 336.18 ± 1.42 | 244.12 ± 0.27 | 1.56× | 0.73× | 80 B / 88 B / 0 B |
| 0065-Cyrillic-Absent | 869.38 ± 13.02 | 426.90 ± 3.49 | 519.32 ± 0.85 | 2.04× | 1.22× | 144 B / 88 B / 0 B |
| 0065-Cyrillic-Near | 1,085.31 ± 3.60 | 614.96 ± 5.03 | 614.01 ± 0.77 | 1.76× | 1.00× | 144 B / 88 B / 0 B |
| 0128-ASCII-Near | 981.78 ± 3.08 | 599.77 ± 2.40 | 439.75 ± 1.37 | 1.64× | 0.73× | 80 B / 88 B / 0 B |
| 0256-Mixed-Equal | 1,730.87 ± 8.19 | 1,314.26 ± 3.61 | 1,269.61 ± 6.56 | 1.32× | 0.97× | 144 B / 88 B / 0 B |
| 1024-Mixed-Near | 59,587.89 ± 397.43 | 35,606.55 ± 93.88 | 38,120.59 ± 313.25 | 1.67× | 1.07× | 144 B / 88 B / 0 B |
| Original | 113.10 ± 1.35 | 53.36 ± 0.41 | 56.85 ± 0.20 | 2.12× | 1.07× | 80 B / 0 B / 0 B |

### PartialRatio

| Scenario | Before | Current | Lodestar | Before / current | Lodestar / current | Allocated: before / current / Lodestar |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 0008-ASCII-Near | 237.80 ± 1.19 | 168.15 ± 1.71 | 190.00 ± 0.48 | 1.41× | 1.13× | 256 B / 80 B / 0 B |
| 0016-Cyrillic-Equal | 835.05 ± 4.46 | 176.01 ± 0.86 | 353.95 ± 2.37 | 4.74× | 2.01× | 288 B / 0 B / 0 B |
| 0032-Mixed-Exact | 769.17 ± 8.09 | 345.84 ± 1.43 | 743.30 ± 12.85 | 2.22× | 2.15× | 320 B / 0 B / 0 B |
| 0064-ASCII-Near | 1,257.37 ± 9.20 | 526.36 ± 0.64 | 2,487.26 ± 15.96 | 2.39× | 4.73× | 256 B / 0 B / 0 B |
| 0065-ASCII-Exact | 1,640.67 ± 4.32 | 856.52 ± 2.64 | 7,244.99 ± 9.64 | 1.92× | 8.46× | 256 B / 88 B / 0 B |
| 0065-Cyrillic-Absent | 19,555.23 ± 54.01 | 376.04 ± 3.21 | 781.75 ± 4.34 | 52.00× | 2.08× | 3480 B / 88 B / 0 B |
| 0065-Cyrillic-Near | 4,058.58 ± 15.32 | 1,496.54 ± 6.28 | 9,670.43 ± 11.38 | 2.71× | 6.46× | 464 B / 88 B / 0 B |
| 0128-ASCII-Near | 4,935.59 ± 17.37 | 1,656.89 ± 4.02 | 27,130.39 ± 35.78 | 2.98× | 16.37× | 336 B / 88 B / 0 B |
| 0256-Mixed-Equal | 10,928.24 ± 231.06 | 8,857.95 ± 58.40 | 7,382.68 ± 10.73 | 1.23× | 0.83× | 576 B / 352 B / 0 B |
| 1024-Mixed-Near | 495,957.68 ± 3,103.74 | 169,466.45 ± 277.76 | 7,397,588.39 ± 15,886.25 | 2.93× | 43.65× | 464 B / 89 B / 0 B |
| Original | 776.04 ± 14.07 | 301.88 ± 0.74 | 544.88 ± 11.05 | 2.57× | 1.80× | 160 B / 0 B / 0 B |

### TokenSetRatio

| Scenario | Before | Current | Lodestar | Before / current | Lodestar / current | Allocated: before / current / Lodestar |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 0008-ASCII-Near | 306.55 ± 3.69 | 53.39 ± 0.32 | 81.52 ± 1.66 | 5.74× | 1.53× | 752 B / 0 B / 64 B |
| 0016-Cyrillic-Equal | 612.14 ± 3.61 | 71.05 ± 0.19 | 318.27 ± 1.96 | 8.62× | 4.48× | 816 B / 0 B / 64 B |
| 0032-Mixed-Exact | 735.68 ± 9.90 | 204.71 ± 0.45 | 496.96 ± 1.17 | 3.59× | 2.43× | 816 B / 0 B / 64 B |
| 0064-ASCII-Near | 641.89 ± 10.37 | 264.54 ± 0.48 | 300.07 ± 1.11 | 2.43× | 1.13× | 752 B / 0 B / 64 B |
| 0065-ASCII-Exact | 895.24 ± 4.52 | 424.95 ± 2.48 | 378.88 ± 1.99 | 2.11× | 0.89× | 752 B / 88 B / 64 B |
| 0065-Cyrillic-Absent | 1,337.61 ± 7.88 | 564.42 ± 3.21 | 727.25 ± 2.43 | 2.37× | 1.29× | 816 B / 88 B / 64 B |
| 0065-Cyrillic-Near | 1,833.45 ± 20.74 | 903.26 ± 2.70 | 1,085.23 ± 3.31 | 2.03× | 1.20× | 816 B / 88 B / 64 B |
| 0128-ASCII-Near | 1,457.69 ± 13.39 | 753.87 ± 1.93 | 686.74 ± 5.12 | 1.93× | 0.91× | 752 B / 88 B / 1120 B |
| 0256-Mixed-Equal | 2,738.68 ± 12.88 | 1,799.63 ± 7.90 | 1,950.09 ± 14.32 | 1.52× | 1.08× | 816 B / 88 B / 64 B |
| 1024-Mixed-Near | 74,418.42 ± 495.69 | 39,482.92 ± 98.13 | 44,154.21 ± 276.26 | 1.88× | 1.12× | 816 B / 88 B / 8288 B |
| Original | 611.56 ± 19.06 | 160.49 ± 1.31 | 492.85 ± 2.42 | 3.81× | 3.07× | 1664 B / 0 B / 896 B |

### WeightedRatio

| Scenario | Before | Current | Lodestar | Before / current | Lodestar / current | Allocated: before / current / Lodestar |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 0008-ASCII-Near | 771.78 ± 11.12 | 226.75 ± 1.69 | 884.74 ± 5.06 | 3.40× | 3.90× | 1232 B / 80 B / 184 B |
| 0016-Cyrillic-Equal | 1,281.15 ± 17.14 | 67.77 ± 0.31 | 903.71 ± 3.06 | 18.90× | 13.33× | 1168 B / 0 B / 64 B |
| 0032-Mixed-Exact | 2,421.80 ± 10.90 | 442.98 ± 0.56 | 3,021.02 ± 23.29 | 5.47× | 6.82× | 1488 B / 0 B / 376 B |
| 0064-ASCII-Near | 2,653.73 ± 17.27 | 693.37 ± 3.83 | 8,507.66 ± 23.98 | 3.83× | 12.27× | 1232 B / 0 B / 632 B |
| 0065-ASCII-Exact | 3,837.23 ± 17.22 | 1,199.69 ± 4.12 | 22,242.41 ± 147.59 | 3.20× | 18.54× | 1232 B / 176 B / 640 B |
| 0065-Cyrillic-Absent | 22,912.41 ± 114.35 | 956.21 ± 6.25 | 3,196.98 ± 22.51 | 23.96× | 3.34× | 4648 B / 176 B / 632 B |
| 0065-Cyrillic-Near | 8,847.72 ± 145.81 | 2,123.42 ± 10.06 | 30,167.74 ± 96.98 | 4.17× | 14.21× | 1632 B / 176 B / 640 B |
| 0128-ASCII-Near | 8,672.87 ± 29.02 | 2,265.21 ± 6.46 | 82,453.40 ± 476.50 | 3.83× | 36.40× | 1312 B / 176 B / 2200 B |
| 0256-Mixed-Equal | 6,942.20 ± 34.12 | 1,796.13 ± 14.09 | 4,568.81 ± 106.23 | 3.87× | 2.54× | 1168 B / 88 B / 64 B |
| 1024-Mixed-Near | 787,540.76 ± 2,450.06 | 204,563.97 ± 339.52 | 22,247,891.27 ± 118,351.30 | 3.85× | 108.76× | 1639 B / 178 B / 16723 B |
| Original | 2,158.27 ± 26.21 | 679.01 ± 3.66 | 635.31 ± 13.31 | 3.18× | 0.94× | 2816 B / 0 B / 1120 B |

### Extraction

| Candidates / limit | Before | Current | Lodestar | Allocated: before / current / Lodestar |
| --- | ---: | ---: | ---: | --- |
| 100 / 1 | 11,837.00 ± 153.60 | 5,824.00 ± 18.10 | 6,336.00 ± 42.10 | 8176 B / 176 B / 32 B |
| 100 / 5 | 12,897.00 ± 74.60 | 7,227.00 ± 40.20 | 6,642.00 ± 56.70 | 9104 B / 1104 B / 208 B |
| 1000 / 1 | 121,976.00 ± 1,358.00 | 59,646.00 ± 544.60 | 62,988.00 ± 218.40 | 80176 B / 176 B / 32 B |
| 1000 / 5 | 123,898.00 ± 1,729.20 | 63,720.00 ± 1,481.30 | 64,361.00 ± 771.10 | 81104 B / 1104 B / 208 B |

### Additional Before/current checks

Multi-token inputs cover overlap, subsets, duplicates and the >16-token fallback. Distant-window inputs place a one-replacement 64/65-unit pattern between two 5,000-NUL paddings. All scores are checked exactly against Before. These are A/B checks; no Lodestar result is inferred.

| Scenario | Before | Current | Before / current | Allocated: before / current |
| --- | ---: | ---: | ---: | --- |
| Distant: length=64, Unicode=False | 10,495.00 ± 58.60 | 6,423.00 ± 139.30 | 1.63× | 3416 B / 0 B |
| Distant: length=64, Unicode=True | 11,385.00 ± 48.40 | 10,258.00 ± 32.30 | 1.11× | 3480 B / 0 B |
| Distant: length=65, Unicode=False | 20,749.00 ± 78.50 | 10,331.00 ± 30.20 | 2.01× | 3416 B / 88 B |
| Distant: length=65, Unicode=True | 21,865.00 ± 91.40 | 11,059.00 ± 39.30 | 1.98× | 3480 B / 88 B |
| Tokens: Duplicates, weighted=False | 675.00 ± 2.92 | 359.20 ± 0.51 | 1.88× | 1600 B / 0 B |
| Tokens: Duplicates, weighted=True | 1,322.30 ± 9.16 | 1,030.80 ± 10.58 | 1.28× | 2432 B / 0 B |
| Tokens: Fallback, weighted=False | 3,224.70 ± 24.69 | 3,197.70 ± 34.58 | 1.01× | 5760 B / 5680 B |
| Tokens: Fallback, weighted=True | 11,147.70 ± 103.62 | 10,291.60 ± 58.66 | 1.08× | 9056 B / 6640 B |
| Tokens: Overlap, weighted=False | 1,002.20 ± 3.63 | 824.00 ± 1.64 | 1.22× | 2024 B / 0 B |
| Tokens: Overlap, weighted=True | 2,155.40 ± 8.03 | 1,809.20 ± 3.66 | 1.19× | 3048 B / 0 B |
| Tokens: Subset, weighted=False | 412.90 ± 2.48 | 119.80 ± 0.83 | 3.45× | 1040 B / 0 B |
| Tokens: Subset, weighted=True | 2,011.60 ± 45.49 | 179.20 ± 1.26 | 11.23× | 2160 B / 0 B |

### Measured decisions

- Short `Ratio` zeroes its stack table once. The ASCII branch first had `stackalloc` (zeroed by the runtime's native `CORINFO_HELP_MEMZERO`) followed by an explicit `Span.Clear` (managed, 256-bit AVX), and adding `[SkipLocalsInit]` to it made 1,000-candidate extraction look ≈10% slower in BenchmarkDotNet (≈64.8 → ≈71.5 μs). A standalone probe found that variant was not slow; the double-clearing one was unstable: depending on which other code had run in the process it took 64.8–74.5 μs, while the `SkipLocalsInit` variant stayed at 69.5–70.8 μs and a variant with the runtime zeroing alone stayed at 59.1–60.4 μs in every context. The hot loops are identical in all three listings, and shifting stack and code placement did not change them. The Unicode branch showed the same pattern more strongly: runtime zeroing followed by inlined 256-bit stores took ≈129 ns for 16 Cyrillic units and ≈39 ns with `DOTNET_EnableAVX=0`, against ≈32 ns with `[SkipLocalsInit]` and one clear. The likely mechanism is an SSE/AVX transition penalty between the native zeroing helper and nearby 256-bit code, whose size depends on prior register state; hardware counters were not available to confirm it. The ASCII branch now relies on runtime zeroing alone and the Unicode branch keeps `[SkipLocalsInit]` with one clear.
- The short score-only partial-ratio path keeps its own window search for unequal lengths of 9–64 units, although it duplicates the generic one. Routing those inputs to the generic search (with its char kernel and char-specialized edge scans) removed about 125 lines but measured +36% on 0032-Mixed-Exact PartialRatio (346 → 472 ns), +30% WeightedRatio, +13–14% on 0064-ASCII-Near and 80 B per call instead of 0 B, against −24% on the 64-unit Unicode distant window; current stayed ahead of Before and Lodestar on all of them. Short queries inside longer text are the main partial-ratio use, so the duplicate was kept (`artifacts/optimization-dedup-tc0`).
- The partial-ratio window queue shares the scores rental only for up to 256 windows; above that it is a separate rental that grows between breadth-first levels with the windows actually queued. A first version kept both levels in the scores rental for every input, so a 65-unit pattern against a 1,000,065-unit text allocated 33,563,888 B on a cold pool against 4,208,712 B for 6.0.3; it now allocates 4,204,040 B. The growth is kept out of the window loop and the method's locals to a minimum: one more local stopped the JIT from inlining it, which cost ≈30 ns on 8-unit patterns. In an isolated A/B against the measured version the final code is within +3% on 8-unit and +2% on 65- and 128-unit Near PartialRatio; the tables above were measured before this change.
- Two shortcuts were added after these runs and measured in an isolated A/B (tiering disabled, CPU 10), not in the tables above. `PartialRatio` returns 100 when the shorter string occurs in the longer one, which is exactly when its score is 100: contained or equal inputs of 8–128 units took 6–16 ns instead of 46–1,667 ns, and the one-million-unit example allocates 3,312 B instead of about 4 MB; inputs without an exact occurrence paid +1–4% (8-unit Near +4%, 128-unit Near +0.8%). Cached `WeightedRatio` with a one-token query and 1,000 one-token candidates took ≈160 μs instead of ≈226 μs and 4 KB instead of 36 KB; other query/candidate shapes paid +1.6–4%.
- After these runs two stored offsets were removed from the character pattern vector object, so rows above that show 88 B (or 176 B for two vectors) now allocate 80 B (160 B). A repeat of 0065-Cyrillic-Near and 0128-ASCII-Near confirmed the new allocations with unchanged timings (`artifacts/optimization-round3-objsize`).
- Under default JIT the 0008-ASCII-Near and 0065-ASCII-Exact PartialRatio paths proved sensitive to small code-layout changes: an A/B run that removed two unrelated assignments moved 0008-ASCII-Near from ≈260 to ≈351 ns. Default-JIT rows for tiny inputs should therefore be compared within one run only.

### Default JIT and dynamic PGO

The tables above disable tiering. A separate sensitivity check used the runtime default (tiered compilation with dynamic PGO), the same CPU 10 affinity, 50 warmups, ten 200 ms measured iterations per launch, two launches and no outlier removal, for six scenarios (all four operations) and the four extraction workloads.

An earlier default-JIT run with five warmups and one launch reported current Ratio ≈172 ns, PartialRatio ≈2,208 ns and TokenSetRatio ≈1,114 ns, far above Before. Repeating that five-warmup profile without code changes showed the cause: in each process all three libraries ran 3–8× slower for roughly the first 2.5 s and then dropped abruptly to their steady-state speed (for example current Ratio 170 → 56 ns, Lodestar 355 → 53 ns, Before 725 → 104 ns). With five warmups this tier-up transition landed inside measured iterations (per-run max/min up to 10×) for current, Before and Lodestar alike, so those numbers measure tier-up timing, not the scoring code. The likely contributor is the single-CPU affinity delaying background Tier1 compilation; that mechanism was not isolated further. No production change, such as `AggressiveOptimization`, was made. With 20 warmups the short transitions finished by warmup 11, but millisecond-scale 1024-unit workloads tier up in several stages and need about 50 warmups, which this check uses throughout. Errors are shown as measured and are not filtered by the 5% noise check above. Lodestar becomes slower after its own tier-up on both 1024-unit workloads.

| Scenario / operation | Before | Current | Lodestar | Before / current | Lodestar / current | Allocated: before / current / Lodestar |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| Original PartialRatio | 718.92 ± 3.12 | 292.87 ± 2.58 | 334.55 ± 3.19 | 2.45× | 1.14× | 160 B / 0 B / 0 B |
| Original Ratio | 99.25 ± 2.39 | 51.19 ± 0.27 | 50.85 ± 0.51 | 1.94× | 0.99× | 80 B / 0 B / 0 B |
| Original TokenSetRatio | 472.59 ± 129.72 | 143.60 ± 1.09 | 313.86 ± 2.43 | 3.29× | 2.19× | 1600 B / 0 B / 896 B |
| Original WeightedRatio | 1,391.66 ± 59.73 | 407.10 ± 24.39 | 421.87 ± 4.31 | 3.42× | 1.04× | 2784 B / 0 B / 1120 B |
| 0016-Cyrillic-Equal PartialRatio | 762.72 ± 6.34 | 143.13 ± 0.66 | 146.49 ± 2.34 | 5.33× | 1.02× | 288 B / 0 B / 0 B |
| 0016-Cyrillic-Equal Ratio | 270.79 ± 4.12 | 28.26 ± 0.05 | 45.28 ± 1.09 | 9.58× | 1.60× | 144 B / 0 B / 0 B |
| 0016-Cyrillic-Equal TokenSetRatio | 381.81 ± 6.49 | 56.60 ± 0.11 | 103.41 ± 1.16 | 6.75× | 1.83× | 752 B / 0 B / 64 B |
| 0016-Cyrillic-Equal WeightedRatio | 985.95 ± 11.67 | 62.03 ± 6.76 | 210.04 ± 3.21 | 15.89× | 3.39× | 1136 B / 0 B / 64 B |
| 0065-Cyrillic-Near PartialRatio | 4,104.60 ± 44.72 | 1,450.57 ± 2.47 | 9,036.11 ± 84.21 | 2.83× | 6.23× | 464 B / 88 B / 0 B |
| 0065-Cyrillic-Near Ratio | 1,210.25 ± 15.40 | 583.66 ± 2.25 | 614.73 ± 5.01 | 2.07× | 1.05× | 144 B / 88 B / 0 B |
| 0065-Cyrillic-Near TokenSetRatio | 1,854.91 ± 173.71 | 794.18 ± 5.86 | 985.23 ± 18.88 | 2.34× | 1.24× | 752 B / 88 B / 64 B |
| 0065-Cyrillic-Near WeightedRatio | 8,722.17 ± 57.29 | 2,083.03 ± 9.97 | 28,127.02 ± 219.92 | 4.19× | 13.50× | 1600 B / 176 B / 640 B |
| 0128-ASCII-Near PartialRatio | 4,844.49 ± 22.46 | 1,648.02 ± 1.97 | 25,684.77 ± 177.32 | 2.94× | 15.59× | 336 B / 88 B / 0 B |
| 0128-ASCII-Near Ratio | 1,358.74 ± 15.58 | 568.92 ± 4.68 | 432.24 ± 0.20 | 2.39× | 0.76× | 80 B / 88 B / 0 B |
| 0128-ASCII-Near TokenSetRatio | 1,642.62 ± 9.07 | 755.96 ± 3.50 | 666.56 ± 3.51 | 2.17× | 0.88× | 688 B / 88 B / 1120 B |
| 0128-ASCII-Near WeightedRatio | 9,479.65 ± 33.40 | 2,223.69 ± 7.23 | 77,811.35 ± 69.41 | 4.26× | 34.99× | 1280 B / 176 B / 2200 B |
| 0256-Mixed-Equal PartialRatio | 10,653.07 ± 75.10 | 8,791.46 ± 31.53 | 7,002.21 ± 23.87 | 1.21× | 0.80× | 576 B / 352 B / 0 B |
| 0256-Mixed-Equal Ratio | 2,015.19 ± 11.74 | 1,369.52 ± 6.19 | 1,247.67 ± 3.97 | 1.47× | 0.91× | 144 B / 88 B / 0 B |
| 0256-Mixed-Equal TokenSetRatio | 2,714.86 ± 19.32 | 1,634.60 ± 4.04 | 1,745.38 ± 5.18 | 1.66× | 1.07× | 752 B / 88 B / 64 B |
| 0256-Mixed-Equal WeightedRatio | 7,110.70 ± 26.98 | 1,685.62 ± 13.34 | 4,287.60 ± 14.82 | 4.22× | 2.54× | 1136 B / 88 B / 64 B |
| 1024-Mixed-Near PartialRatio | 424,350.22 ± 693.26 | 167,994.31 ± 363.43 | 9,246,646.09 ± 200,013.14 | 2.53× | 55.04× | 464 B / 88 B / 0 B |
| 1024-Mixed-Near Ratio | 59,773.72 ± 941.68 | 35,905.24 ± 163.81 | 39,502.13 ± 230.25 | 1.66× | 1.10× | 144 B / 88 B / 0 B |
| 1024-Mixed-Near TokenSetRatio | 72,991.17 ± 293.92 | 38,292.67 ± 217.15 | 42,999.46 ± 545.37 | 1.91× | 1.12× | 752 B / 88 B / 8288 B |
| 1024-Mixed-Near WeightedRatio | 739,917.14 ± 1,365.26 | 206,881.04 ± 275.06 | 29,422,191.67 ± 231,888.34 | 3.58× | 142.22× | 1632 B / 176 B / 16536 B |
| Extract 100 / 1 | 10,393.00 ± 256.40 | 5,510.00 ± 11.40 | 5,603.00 ± 38.00 | 1.89× | 1.02× | 8040 B / 40 B / 0 B |
| Extract 100 / 5 | 11,014.00 ± 252.80 | 6,647.00 ± 22.50 | 7,345.00 ± 1,230.50 | 1.66× | 1.11× | 9104 B / 1104 B / 176 B |
| Extract 1000 / 1 | 110,214.00 ± 2,005.20 | 56,261.00 ± 59.60 | 57,197.00 ± 443.60 | 1.96× | 1.02× | 80040 B / 40 B / 0 B |
| Extract 1000 / 5 | 110,122.00 ± 1,583.80 | 58,895.00 ± 91.70 | 57,844.00 ± 55.10 | 1.87× | 0.98× | 81104 B / 1104 B / 176 B |

Raw default-JIT reports: `artifacts/optimization-round3-pgo/results` and, for the Original and extraction rows, `artifacts/optimization-round4-pgo/results`. Earlier default-JIT investigations, including the five-warmup repeat and the A/B probes, are under `artifacts/optimization-pgo-*` and `artifacts/optimization-edgebound-pgo*`; the original short run is under `artifacts/lodestar-comparison/20261128-173633`.

### Second microarchitecture: efficiency core

The same final code and 144 methods were measured on logical CPU 5, an efficiency core of the same processor (a different microarchitecture from the performance core above), with the same tiering-disabled profile. Current/Lodestar intervals separate in 33 current wins and 10 losses; 38 of 44 scoring workloads reach the same verdict as on the performance core, and 0 current means are over 5% slower than Before. Rows whose verdict differs are listed; all rows are in `artifacts/optimization-round4-ecore`. This is one more microarchitecture, not other vendors, ARM64, other runtimes or default JIT.

| Scenario / operation | Lodestar / current, performance core | Lodestar / current, efficiency core | Before / current, efficiency core |
| --- | ---: | ---: | ---: |
| 0008-ASCII-Near PartialRatio | 1.13× | 0.57× | 1.53× |
| 0008-ASCII-Near Ratio | 1.08× | 0.97× | 2.35× |
| 0016-Cyrillic-Equal PartialRatio | 2.01× | 0.94× | 4.43× |
| 0064-ASCII-Near Ratio | 0.97× | 1.06× | 2.02× |
| 1024-Mixed-Near Ratio | 1.07× | 0.99× | 1.55× |
| Original WeightedRatio | 0.94× | 1.23× | 4.21× |

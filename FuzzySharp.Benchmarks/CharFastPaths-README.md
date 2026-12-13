# Character scoring fast paths (6.0.4)

Compares this version with Raffinert.FuzzySharp 6.0.3 (sources at
[`ac2e0a2`](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/ac2e0a280bbed232174c38f18c8ed1df36ecc7bf),
"Before") and with Lodestar.Fuzzy 0.5.0 from NuGet. Before every timing run the
runner checks all 388 scores of the matrix: exactly against Before and within
`1e-9` against Lodestar.

## What changed

- Short `Ratio` and score-only `PartialRatio` (≤ 64 UTF-16 units) use
  stack-backed character masks.
- Long patterns use a direct `char` LCS kernel with per-thread clean pattern
  tables and an open-addressed index for symbols above Latin-1.
- `PartialRatio` returns 100 for an exact substring, skips prefix/suffix scans
  that the outer windows prove cannot win, and exits early for disjoint alphabets.
- `WeightedRatio` and token-set scoring use exact upper-bound exits, single-token
  shortcuts, shared token preparation and, on .NET 6+, span-based token sets.

## Reproduce

```powershell
./FuzzySharp.Benchmarks/Compare-Lodestar.ps1 `
  -BaselineRef ac2e0a280bbed232174c38f18c8ed1df36ecc7bf `
  -Filter @('*LodestarComparisonBenchmarks*', '*LodestarExtractionBenchmarks*')
```

The runner builds Before from that revision under a renamed assembly and checks
every score. It then times the benchmarks with tiering disabled, two launches,
five warmups, seven 200 ms iterations and no outlier removal, and writes
`summary.md` next to the BenchmarkDotNet results. That summary lists every row
with its ratios, wins and losses against Lodestar, rows more than 5% slower
than Before, and noisy rows to repeat.

- **Core.** On Windows the timed processes run on one performance core, picked
  from the CPU set efficiency classes; pass `-Affinity <mask>` to choose one or
  `-Affinity -1` for none.
- **Profiles.** `-DefaultJit` selects the runtime default with 50 warmups (see
  [Default JIT](#default-jit)); `-Quick` uses one launch and three warmups and
  iterations for checks while iterating; `-VerifyOnly` checks scores without
  timing.
- **Another Lodestar.** `-LodestarVersion 0.6.0` compares with another
  published Lodestar.Fuzzy release.
- **Earlier runs.** `-Against <earlier output folder>` adds each row's change to
  the summary, divided by Before's change to remove machine drift.
  `Summarize-Comparison.ps1 -Results <folder> [-Against <folder>]` does the
  same for existing results.

## Results

Intel Core Ultra 9 275HX performance core, Windows 11, .NET 10.0.15,
BenchmarkDotNet 0.15.8. Mean per call; allocations as Before / current / Lodestar.

| Scenario | Operation | Before | Current | Lodestar | Allocated |
| --- | --- | ---: | ---: | ---: | --- |
| Original | Ratio | 113.1 ns | 53.4 ns | 56.9 ns | 80 / 0 / 0 B |
| Original | PartialRatio | 776.0 ns | 301.9 ns | 544.9 ns | 160 / 0 / 0 B |
| Original | TokenSetRatio | 611.6 ns | 160.5 ns | 492.9 ns | 1664 / 0 / 896 B |
| Original | WeightedRatio | 2,158.3 ns | 679.0 ns | 635.3 ns | 2816 / 0 / 1120 B |
| 0016-Cyrillic-Equal | Ratio | 284.7 ns | 31.2 ns | 239.0 ns | 144 / 0 / 0 B |
| 0064-ASCII-Near | PartialRatio | 1,257.4 ns | 526.4 ns | 2,487.3 ns | 256 / 0 / 0 B |
| 0128-ASCII-Near | PartialRatio | 4,935.6 ns | 1,656.9 ns | 27,130.4 ns | 336 / 80 / 0 B |
| 0128-ASCII-Near | Ratio | 981.8 ns | 599.8 ns | 439.8 ns | 80 / 80 / 0 B |
| 0256-Mixed-Equal | PartialRatio | 10,928.2 ns | 8,858.0 ns | 7,382.7 ns | 576 / 352 / 0 B |
| 1024-Mixed-Near | Ratio | 59.6 µs | 35.6 µs | 38.1 µs | 144 / 80 / 0 B |
| 1024-Mixed-Near | PartialRatio | 496.0 µs | 169.5 µs | 7,397.6 µs | 464 / 89 / 0 B |
| 1024-Mixed-Near | WeightedRatio | 787.5 µs | 204.6 µs | 22,247.9 µs | 1639 / 176 / 16723 B |
| ExtractOne, 1,000 choices | — | 122.0 µs | 59.6 µs | 63.0 µs | 80176 / 176 / 32 B |

- **Scoring matrix.** Over all 44 scoring workloads current wins 35 and loses 8
  against Lodestar with separated 99.9% confidence intervals; no current mean is
  more than 5% slower than Before.
- **Remaining losses.** Lodestar stays ahead on 65–128-unit ASCII
  `Ratio`/`TokenSetRatio`, 256-unit equal-length `PartialRatio`/`Ratio`, 64-unit
  ASCII `Ratio` and the original-phrase `WeightedRatio`.
- **How the table was measured.** The Lodestar column comes from a source build
  at `52d30ea`; on 24 repeated workloads the 0.5.0 package measured within
  0.98–1.02× of it in 23. The table predates the exact-substring and cached
  single-token shortcuts and the bounded window queue; those changes were measured
  in isolated A/B runs, and the queue costs at most 3% on these rows.

## Default JIT

With tiering and dynamic PGO enabled the picture is the same, but only after
enough warmup. Under a single-CPU affinity all three libraries ran 3–8× slower
for the first ≈2.5 s of a process. Millisecond-scale 1024-unit workloads
needed ≈50 warmups to finish tiering up, so short default-JIT runs measure
tier-up rather than scoring.

## Limits and measured decisions

- **Coverage.** One machine and .NET 10. On the processor's efficiency core 38
  of 44 verdicts against Lodestar match; short `PartialRatio` is where they
  differ. AMD, ARM64, .NET 8 and .NET Framework were tested for correctness only,
  and the workloads are synthetic.
- **Stack zeroing.** Each short stack table is zeroed once. Runtime zeroing
  followed by an explicit AVX clear made extraction 7–26% slower and
  process-dependent, likely an SSE/AVX transition penalty.
- **Duplicate window search.** The short score-only path keeps its own window
  search: routing it through the generic search removed about 125 lines but cost
  13–36% and 80 B per call.
- **Inlining.** The generic window search keeps its locals minimal: one more
  stopped the JIT inlining it, at a cost of ≈30 ns on 8-unit patterns.

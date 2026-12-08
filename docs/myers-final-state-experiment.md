# Experimental Myers kernels (not a release)

Base: `4f582179145a965537780642d2dd93dbcba7f3df` (7.0.0).
Final-score-only candidate: `e66acef2a79e10a10620c4778275e8a4cc09e701`.
Combined candidate: `a464f1918b013f7ec6b9a36d93178170958fdf69`.

No package version bump. Do not merge or publish until .NET correctness and performance are verified.
Cutoff-specific banded kernels and traceback/matrix routines remain unchanged.

## Reproduction

From the experiment branch, on .NET 10:

```powershell
dotnet test FuzzySharp.Test/FuzzySharp.Test.csproj -c Release
dotnet run --project FuzzySharp.Benchmarks -c Release -- --filter '*MyersKernelExperimentBenchmarks*' --warmupCount 5 --iterationCount 10 --iterationTime 250
./FuzzySharp.Benchmarks/Compare-Performance.ps1 -BaselineRef 4f582179145a965537780642d2dd93dbcba7f3df -Filter '*LevenshteinKernelRegressionBenchmarks*' -IterationCount 10 -IterationTimeMs 250
./FuzzySharp.Benchmarks/Compare-Performance.ps1 -BaselineRef e66acef2a79e10a10620c4778275e8a4cc09e701 -Filter '*LevenshteinKernelRegressionBenchmarks*' -IterationCount 10 -IterationTimeMs 250
```

The first BDN suite isolates four row-major kernels with precomputed masks (not the specialized production one/two-word paths). The second compares the actual public API, static and cached, on ASCII, Unicode and similar pairs. The third isolates the incremental contribution of removing arithmetic carry after final-score reconstruction. For a direct final-only versus master comparison, check out the final-only revision in a separate worktree, restore the public API benchmark source from the experiment branch, then run the first Compare-Performance command there. For public static comparison to Lodestar, the existing LevenshteinSmall/Normal/Large suites and PublicRaffinert/PublicLodestar methods can also be run; never compare a precomputed kernel timing directly to a public API timing.

## Preliminary native kernel experiment

Clang -O3 -march=native, Intel Xeon Platinum 8573C, random equal-length sequences over 16 symbols, precomputed masks, best of five interleaved rounds. All four recurrence variants agreed with independent rolling-row DP on 450 pairs, including empty text, unequal lengths and word boundaries to 2049. These are **native C measurements, not .NET**; no RyuJIT performance or library build was verified.

| Length | Current (ns) | Final score | Carry-free | Both |
|---:|---:|---:|---:|---:|
| 16 | 106.9 | 114.4 | 108.2 | 113.2 |
| 64 | 425.0 | 430.3 | 400.2 | 409.2 |
| 65 | 500.5 | 470.7 | 436.2 | 436.4 |
| 128 | 945.8 | 946.3 | 911.0 | 865.2 |
| 129 | 1132.2 | 1048.6 | 1074.0 | 1029.4 |
| 257 | 3450.1 | 3457.6 | 3288.3 | 3171.0 |
| 512 | 10841.1 | 10494.1 | 11066.0 | 10868.8 |
| 1025 | 47037.8 | 42997.9 | 52014.5 | 50146.9 |

Treat the native results as exploratory only; choose production dispatch thresholds only after matched .NET benchmarks. The native test did not use the production specialized single/two-word register kernels.

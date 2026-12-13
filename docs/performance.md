# Performance and optimization

[README](../README.md) · [Algorithms](algorithms.md) · [Extraction](extraction.md) · [Distance APIs](distance-api.md) · [Custom scorers](custom-scorers.md)

## Choose the right workload

| Workload | Recommendation |
|---|---|
| One pair | Use the static metric or `Fuzz` scorer |
| One query, many candidates | Cached scorer or distance instance |
| Repeated searches | `Process.Configure()` pipeline; precompute choices if practical |
| Many queries and many choices | `Process.Cdist`; batch or shortlist to bound matrix memory |

Use score cutoffs when a rejection threshold is known. `ExtractOne` and `ExtractTop` can raise the effective cutoff as better candidates are found. Select a cheaper scorer if it captures the intended matching semantics. Prefer a measured workload over assuming that parallelism or caching is always faster.

Preprocess both query and choices consistently. For repeatedly searched preprocessed choices, preprocess each query yourself and pass `StringPreprocessor.None`. Cached scorers do not preprocess their constructor argument. Consume lazy results before disposing the scorer or its underlying distance instance.

The dense `Cdist` matrix requires approximately 8 × query count × choice count bytes for its double cells, in addition to working storage. Shortlist or batch when inputs are large. Parallel extraction and cache construction add overhead, so benchmark representative candidate sets.

See [extraction and caching](extraction.md) for examples and [distance API cutoffs](distance-api.md#score-ranges-and-cutoffs) for the sentinel semantics.

## Benchmark results

The large Levenshtein workload generates 20 seeded words with lengths in `[3, 1024)` and computes 400 ordered pairs per operation. Fastenshtein and Raffinert.FuzzySharp reuse an instance per source word. Lodestar.Text has no instance API, so it calls its static `Levenshtein.Distance` for each pair, and the "(static)" row does the same with Raffinert.FuzzySharp for a like-for-like comparison. Lodestar.Text's distances are checked against Raffinert.FuzzySharp's for every pair before timing. The `FuzzySharp` row is Classic 2.0.2; ratios are relative to naive DP. Times and allocations are per batch.

Measured on **2026-12-09** with Raffinert.FuzzySharp 7.0.1 ([PR 42](https://github.com/Raffinert/Raffinert.FuzzySharp/pull/42)) and Lodestar.Text 0.7.0 (the dependency of Lodestar.Fuzzy 0.5.0) on the maintainer's machine: BenchmarkDotNet 0.15.8, Release, tiered compilation disabled, two launches of five warmups and seven 200 ms iterations, no outliers removed.

| Method               | Mean       | Error     | StdDev    | Ratio | Gen0       | Gen1       | Allocated   | Alloc Ratio |
|--------------------- |-----------:|----------:|----------:|------:|-----------:|-----------:|------------:|------------:|
| NaiveDp              | 154.826 ms | 6.8762 ms | 6.0956 ms |  1.00 | 14000.0000 | 12000.0000 | 275312720 B |       1.000 |
| [FuzzySharp](https://github.com/JakeBayer/FuzzySharp) | 106.457 ms | 1.2670 ms | 1.1232 ms |  0.69 |          - |          - |   1545632 B |       0.006 |
| [Fastenshtein](https://github.com/DanHarltey/Fastenshtein) |  96.861 ms | 0.9972 ms | 0.8840 ms |  0.63 |          - |          - |     33928 B |       0.000 |
| [Quickenshtein](https://github.com/Turnerj/Quickenshtein) |   8.202 ms | 0.3327 ms | 0.2949 ms |  0.053 |          - |          - |           - |       0.000 |
| [Lodestar.Text](https://github.com/CyrilB1531/lodestar) |   1.739 ms | 0.0190 ms | 0.0169 ms |  0.011 |          - |          - |           - |       0.000 |
| [Raffinert.FuzzySharp](https://github.com/Raffinert/Raffinert.FuzzySharp) (static) |   1.120 ms | 0.0148 ms | 0.0131 ms |  0.007 |          - |          - |           - |       0.000 |
| [Raffinert.FuzzySharp](https://github.com/Raffinert/Raffinert.FuzzySharp) |   0.914 ms | 0.0097 ms | 0.0086 ms |  0.006 |          - |          - |      2240 B |       0.000 |

The static API is 1.55 times faster than Lodestar.Text on this workload and one instance per source word 1.90 times. Patterns longer than 128 characters run Myers' blocked recurrence in skewed SIMD lane groups on .NET 8+ with supported AVX hardware (4, 8 or 16 words per pass), and similar long strings first try narrow bands. Per pair, from 64 to 4,000 characters, `Levenshtein.Distance` is 1.06 to 7.9 times faster than Lodestar.Text, ASCII or Cyrillic, similar or random, except one row within noise (100 Cyrillic characters, random: 1.04 times slower, ±25%); at 16 ASCII characters Lodestar.Text is ahead by 5–15 ns per call. The [benchmarks README](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/FuzzySharp.Benchmarks/README.md#levenshtein-against-lodestartext-701) has the table and how the kernels work.

See [benchmark results and reproduction instructions](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/FuzzySharp.Benchmarks/README.md) for cache/parallel variants, multiword cases, allocations and inputs. These microbenchmarks cover specific inputs on one machine; small differences need longer measurements. Partial-ratio algorithms and score rounding differ between the libraries.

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

The C++ program and the steps to rerun it are in the [benchmarks README](https://github.com/Raffinert/Raffinert.FuzzySharp/blob/master/FuzzySharp.Benchmarks/README.md). This comparison is for single pairs; RapidFuzz's SIMD batch scorer (`process.cdist` over many short strings) was not measured.

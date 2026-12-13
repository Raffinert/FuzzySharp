# Benchmarks

[Character scoring fast paths](CharFastPaths-README.md) compares this version
with FuzzySharp 6.0.3 and Lodestar.Fuzzy, and describes the runner, its score
checks and the representative workloads.

## Levenshtein against Lodestar.Text (7.0.1)

[LodestarLevenshteinBenchmarks.cs](LodestarLevenshteinBenchmarks.cs) times one `Levenshtein.Distance` call per pair against `Lodestar.Text.Distances.Levenshtein.Distance` from [Lodestar.Text](https://github.com/CyrilB1531/lodestar) 0.7.0 (the dependency of Lodestar.Fuzzy 0.5.0), both static. Every pair is checked to give the same distance in both libraries and in 7.0.0 before timing. "Similar" pairs change about one symbol in twenty (substitution, deletion or insertion at spread-out positions) and differ in the first symbol, so affix trimming removes little; "random" pairs are two independent strings of the same length. ASCII uses the 26 lowercase letters, Cyrillic the 33 Ukrainian ones.

What changed in 7.0.1:

- **Blocked kernel, column-wise.** Patterns longer than 128 characters (three or more 64-bit words) run Myers' blocked recurrence one group of adjacent words at a time over the whole text, with the group's state in registers. Between groups only the horizontal delta at every text position (+1 or -1, two bits) is kept; as in Myers (1999) a -1 entering a word sets the lowest bit of its match mask, so no addition carry crosses words.
- **SIMD lane groups (.NET 8+, AVX2).** Lane k of a vector holds word b + k and runs one text position behind lane k - 1, so the delta it needs left lane k - 1 one step earlier and moves up one lane per step. Two vectors run per step (8 words with AVX2, 16 with AVX-512), so their dependency chains overlap, and every lane loads its mask from one table through `Unsafe.Add` (non-Latin-1 patterns get a compact copy of their rows; a pointer-based AVX2 gather measured no faster). The last group may leave lanes idle; the tables carry a tail pad for them. Three-word patterns use a row-wise kernel with all words in registers instead.
- **Bands first for similar pairs.** Without a cutoff, patterns of three or more words first run a single 64-bit band of 31 (Hyyrö 2003), exact when the distance fits; on a dissimilar pair it gives up after 24 rows. Where it stopped extrapolates the distance, and a Ukkonen band of that width runs when it covers at most a third of the words.
- **Shorter one-word chain.** VP is kept as two terms, so the dependency chain from one D0 to the next is nine operations instead of eleven, and the distance is read once from the last column (`n + popcount(VP) - popcount(VN)`).
- **One-script non-Latin-1 patterns.** When all non-Latin-1 symbols of a pattern lie in one 256-symbol page (Cyrillic, Greek, ...), lookups use a page index instead of the hash table, and the symbol buffer starts with room for 64 symbols instead of growing from 8.

BenchmarkDotNet 0.15.8, Release, .NET 10.0.15 / SDK 10.0.115, Ubuntu 24.04 cloud VM, Intel Xeon 2.10 GHz (4 vCPUs, AVX-512), pinned to logical CPU 1, `DOTNET_TieredCompilation=0`, two launches of five warmups and seven 200 ms iterations, no outliers removed, measured on 2026-12-08. The VM is shared: differences under about 10% are noise (the 100-character Cyrillic random row has a ±25% interval).

| Length | Alphabet | Pair | Lodestar.Text | 7.0.0 | 7.0.1 | 7.0.1 against Lodestar.Text |
| ---: | --- | --- | ---: | ---: | ---: | ---: |
| 16 | ASCII | similar | 95 ns | 93 ns | 97 ns | 1.03× slower |
| 16 | ASCII | random | 98 ns | 103 ns | 113 ns | 1.16× slower |
| 16 | Cyrillic | similar | 294 ns | 105 ns | 95 ns | 3.10× faster |
| 16 | Cyrillic | random | 314 ns | 122 ns | 108 ns | 2.91× faster |
| 64 | ASCII | similar | 316 ns | 354 ns | 299 ns | 1.06× faster |
| 64 | ASCII | random | 374 ns | 385 ns | 333 ns | 1.12× faster |
| 64 | Cyrillic | similar | 585 ns | 374 ns | 364 ns | 1.60× faster |
| 64 | Cyrillic | random | 657 ns | 432 ns | 396 ns | 1.66× faster |
| 100 | ASCII | similar | 380 ns | 347 ns | 310 ns | 1.23× faster |
| 100 | ASCII | random | 796 ns | 828 ns | 687 ns | 1.16× faster |
| 100 | Cyrillic | similar | 817 ns | 386 ns | 384 ns | 2.13× faster |
| 100 | Cyrillic | random | 1.56 μs | 1.92 μs | 1.62 μs | 1.04× slower |
| 256 | ASCII | similar | 2.76 μs | 3.19 μs | 1.93 μs | 1.43× faster |
| 256 | ASCII | random | 3.60 μs | 4.63 μs | 2.94 μs | 1.23× faster |
| 256 | Cyrillic | similar | 3.39 μs | 4.46 μs | 2.37 μs | 1.43× faster |
| 256 | Cyrillic | random | 6.24 μs | 7.10 μs | 4.30 μs | 1.45× faster |
| 1,000 | ASCII | similar | 49.87 μs | 62.10 μs | 21.57 μs | 2.31× faster |
| 1,000 | ASCII | random | 46.99 μs | 59.61 μs | 20.42 μs | 2.30× faster |
| 1,000 | Cyrillic | similar | 70.95 μs | 62.53 μs | 20.66 μs | 3.43× faster |
| 1,000 | Cyrillic | random | 75.15 μs | 64.88 μs | 20.82 μs | 3.61× faster |
| 4,000 | ASCII | similar | 836.76 μs | 722.68 μs | 128.10 μs | 6.53× faster |
| 4,000 | ASCII | random | 733.20 μs | 741.79 μs | 267.88 μs | 2.74× faster |
| 4,000 | Cyrillic | similar | 1.03 ms | 822.85 μs | 130.13 μs | 7.91× faster |
| 4,000 | Cyrillic | random | 1.08 ms | 784.49 μs | 262.94 μs | 4.11× faster |

Raffinert.FuzzySharp allocates nothing in any row. The 16-character ASCII rows are the one place left where Lodestar.Text is ahead, by 5–15 ns of fixed per-call cost. On the large Levenshtein workload (20 words of 3–1,023 letters, all 400 ordered pairs, same run conditions) Lodestar.Text takes 3.58 ms per batch, the static API 2.40 ms (1.49× faster) and one instance per source word 1.75 ms (2.04× faster); see the main README.

Reproduce from the repository root (the baseline build adds the 7.0.0 column):

```bash
git worktree add /tmp/fuzzysharp-base 4f58217
dotnet build /tmp/fuzzysharp-base/FuzzySharp/FuzzySharp.csproj -c Release -f NET10.0 \
  -p:AssemblyName=FuzzySharp.PerformanceBaseline -p:GeneratePackageOnBuild=false
export FuzzySharpPerformanceBaseline=/tmp/fuzzysharp-base/FuzzySharp/bin/Release/net10.0/FuzzySharp.PerformanceBaseline.dll
dotnet build FuzzySharp.Benchmarks/FuzzySharp.Benchmarks.csproj -c Release -t:Rebuild -p:GeneratePackageOnBuild=false
dotnet FuzzySharp.Benchmarks/bin/Release/net10.0/FuzzySharp.Benchmarks.dll --filter '*LodestarLevenshteinBenchmarks*' '*LevenshteinLarge*' \
  --affinity 2 --envVars DOTNET_TieredCompilation:0 --iterationCount 7 --iterationTime 200 --warmupCount 5 --launchCount 2 --outliers DontRemove
```

## Indel-based scorers on long texts (7.0.1)

[IndelRegressionBenchmarks.cs](IndelRegressionBenchmarks.cs) times `Fuzz.Ratio`, `Fuzz.PartialRatio` (needle: the middle half of the first string), `Indel.Distance` and `Fuzz.WeightedRatio` against the 7.0.0 alias build. Pairs change about one symbol in ten; ASCII uses 26 letters, Cyrillic the 33 Ukrainian ones, and "Mixed" draws from Latin, Cyrillic, Greek and CJK, so non-Latin-1 symbols span several pages. Setup checks equal scores in both builds.

What changed:

- **LCS in skewed lane groups.** Patterns of six or more words (more than 320 characters) run Hyyrö's LCS recurrence column-wise, like the Levenshtein kernel: lane k holds word b + k at text position t - k and adds the carry that lane k - 1 produced a step earlier, so only a carry bit per position passes between groups. A cutoff band covering more than three fifths of the words runs the same exact recurrence.
- **Page index first.** Non-Latin-1 symbols on the page of the pattern's first such symbol are found through the page index; the hash table is allocated only when a symbol from another page appears.

Linux x64 cloud VM, Intel Xeon 2.1 GHz with AVX-512, .NET 10, `DOTNET_TieredCompilation=0`:

| Length | Alphabet | Ratio 7.0.0 → now | PartialRatio | Indel.Distance | WeightedRatio |
|---:|---|---|---|---|---|
| 512 | ASCII | 7,856 ns → 7,002 ns (1.12×) | 22.0 μs → 17.9 μs (1.23×) | 6,398 ns → 4,744 ns (1.35×) | 9,022 ns → 6,145 ns (1.47×) |
| 512 | Cyrillic | 10.4 μs → 6,445 ns (1.61×) | 29.9 μs → 27.6 μs (1.08×) | 10.8 μs → 6,231 ns (1.74×) | 15.9 μs → 8,701 ns (1.83×) |
| 512 | Mixed | 8,897 ns → 7,283 ns (1.22×) | 25.9 μs → 23.7 μs (1.09×) | 9,507 ns → 7,756 ns (1.23×) | 11.9 μs → 10.2 μs (1.17×) |
| 4000 | ASCII | 340.1 μs → 160.0 μs (2.13×) | 2,401.1 μs → 1,214.1 μs (1.98×) | 365.2 μs → 183.2 μs (1.99×) | 375.4 μs → 171.5 μs (2.19×) |
| 4000 | Cyrillic | 396.5 μs → 178.7 μs (2.22×) | 2,882.2 μs → 1,650.2 μs (1.75×) | 452.6 μs → 188.6 μs (2.40×) | 449.8 μs → 202.3 μs (2.22×) |
| 4000 | Mixed | 389.6 μs → 205.4 μs (1.90×) | 2,588.7 μs → 1,377.1 μs (1.88×) | 418.5 μs → 184.9 μs (2.26×) | 471.5 μs → 227.2 μs (2.08×) |

Up to 100 characters the kernels are the 7.0.0 ones, and this VM's BenchmarkDotNet errors (often ±20–50% at that size) are larger than any difference. A pinned A/B run (alternating builds, best of nine) gave: ASCII within ±5% (`Ratio` at 100 characters 3–10% slower in some runs, unexplained, as the kernel is unchanged); Cyrillic `Indel.Distance` 1.1–1.5 times faster and `Ratio`/`WeightedRatio` at 100 characters 1.25–1.35 times faster; mixed scripts within ±5%.

Cached scorers ([CachedScorerBenchmarks.cs](CachedScorerBenchmarks.cs)): "create" builds a `CachedDefaultRatioScorer` or `Indel` instance, scores one choice and disposes it; "reuse" scores with one built in setup. The page index is rented from the array pool, so creation allocates 8 bytes more than 7.0.0 (two fields of the pattern vector) whatever the script. Errors are the current build's (99.9% interval relative to the mean):

| Length | Alphabet | Ratio create 7.0.0 → now | alloc | Ratio reuse | Indel create | alloc | Indel reuse |
|---:|---|---|---|---|---|---|---|
| 16 | ASCII | 177 ns → 212 ns (0.84×, ±28%) | 168 B → 176 B | 42 ns → 32 ns (1.29×, ±21%) | 140 ns → 150 ns (0.93×, ±37%) | 80 B → 88 B | 27 ns → 26 ns (1.04×, ±34%) |
| 16 | Cyrillic | 415 ns → 381 ns (1.09×, ±24%) | 168 B → 176 B | 52 ns → 48 ns (1.09×, ±15%) | 411 ns → 277 ns (1.48×, ±3%) | 80 B → 88 B | 57 ns → 43 ns (1.32×, ±17%) |
| 16 | Mixed | 423 ns → 400 ns (1.06×, ±14%) | 168 B → 176 B | 62 ns → 65 ns (0.96×, ±19%) | 362 ns → 361 ns (1.00×, ±12%) | 80 B → 88 B | 52 ns → 51 ns (1.02×, ±4%) |
| 100 | ASCII | 692 ns → 788 ns (0.88×, ±36%) | 168 B → 176 B | 237 ns → 208 ns (1.14×, ±2%) | 747 ns → 682 ns (1.10×, ±42%) | 80 B → 88 B | 355 ns → 253 ns (1.41×, ±29%) |
| 100 | Cyrillic | 1,483 ns → 1,209 ns (1.23×, ±46%) | 168 B → 176 B | 465 ns → 429 ns (1.08×, ±40%) | 2,089 ns → 1,139 ns (1.83×, ±23%) | 80 B → 88 B | 615 ns → 375 ns (1.64×, ±20%) |
| 100 | Mixed | 1,162 ns → 1,523 ns (0.76×, ±34%) | 168 B → 176 B | 528 ns → 482 ns (1.10×, ±20%) | 1,734 ns → 1,049 ns (1.65×, ±10%) | 80 B → 88 B | 397 ns → 302 ns (1.31×, ±3%) |
| 512 | ASCII | 9,209 ns → 5,873 ns (1.57×, ±37%) | 168 B → 176 B | 7,962 ns → 4,251 ns (1.87×, ±49%) | 10.63 μs → 4,777 ns (2.23×, ±5%) | 80 B → 88 B | 7,157 ns → 4,925 ns (1.45×, ±21%) |
| 512 | Cyrillic | 18.62 μs → 9,394 ns (1.98×, ±14%) | 168 B → 176 B | 9,775 ns → 5,598 ns (1.75×, ±22%) | 15.76 μs → 9,684 ns (1.63×, ±10%) | 80 B → 88 B | 7,998 ns → 5,405 ns (1.48×, ±40%) |
| 512 | Mixed | 12.65 μs → 11.94 μs (1.06×, ±13%) | 168 B → 176 B | 8,197 ns → 5,070 ns (1.62×, ±19%) | 13.80 μs → 11.01 μs (1.25×, ±23%) | 80 B → 88 B | 7,459 ns → 6,398 ns (1.17×, ±20%) |

Reproduce from the repository root (baseline as in the Lodestar section):

```bash
dotnet FuzzySharp.Benchmarks/bin/Release/net10.0/FuzzySharp.Benchmarks.dll --filter '*IndelRegressionBenchmarks*' \
  --envVars DOTNET_TieredCompilation:0 --iterationCount 8 --iterationTime 150 --warmupCount 3 --launchCount 1 --outliers DontRemove
```

## Jaro, Jaro-Winkler and Hamming (7.0.0)

Measured on **2026-12-05**. **Before** is the first 7.0 implementation, [eccb565](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/eccb565), built under a renamed assembly; **Latest** is this branch. Setup throws unless both return the same sums. Times are mean per pair, same host and settings as the sections below. Plan for the next steps: [docs/performance-plan.md](../docs/performance-plan.md).

**Jaro and Jaro-Winkler** ([JaroBenchmarks.cs](JaroBenchmarks.cs)). Inputs over 64 elements used to look for each match by scanning the window, O(m · window). They now index the positions of each symbol (`next[]` chains and a pointer per symbol): both window edges only move forward, so each pointer skips positions left of the window once and the matching is O(m + n). Up to 64 elements the 64-bit mask kernel is unchanged. Pairs: half a text and a copy with 2% character edits, half two unrelated texts.

| Length | Metric | Before | Latest | Latest / Before |
| ---: | --- | ---: | ---: | ---: |
| 100 | Jaro | 6.05 μs | 0.67 μs | 0.11 |
| 100 | Jaro-Winkler | 6.00 μs | 0.71 μs | 0.12 |
| 1,000 | Jaro | 308 μs | 5.6 μs | 0.018 |
| 1,000 | Jaro-Winkler | 303 μs | 5.6 μs | 0.018 |
| 10,000 | Jaro | 18.3 ms | 0.064 ms | 0.0035 |
| 10,000 | Jaro-Winkler | 17.5 ms | 0.063 ms | 0.0036 |

**Position index without id buffers.** The index now uses chars up to 255 as direct indexes and no longer stores a symbol id for every element of each input (`idsOfP`, `symbolOfT`); other symbols still go through a dictionary. Same benchmark, Before = [374d75a](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/374d75a):

| Length | Metric | Before | Latest | Latest / Before |
| ---: | --- | ---: | ---: | ---: |
| 100 | Jaro | 723 ns | 591 ns | 0.82 |
| 100 | Jaro-Winkler | 711 ns | 631 ns | 0.89 |
| 1,000 | Jaro | 6.65 μs | 5.36 μs | 0.81 |
| 1,000 | Jaro-Winkler | 6.19 μs | 5.09 μs | 0.83 |
| 10,000 | Jaro | 64.9 μs | 54.0 μs | 0.83 |
| 10,000 | Jaro-Winkler | 64.8 μs | 50.7 μs | 0.78 |

**Cached Jaro and Jaro-Winkler** ([CachedJaroBenchmarks.cs](CachedJaroBenchmarks.cs)). One query against 10,000 choices: the static methods index the query for every pair, `new Jaro(query)` / `new JaroWinkler(query)` index it once. Half the choices are the query with 2% edits, half unrelated texts; setup throws unless both return the same sums. Times are for all 10,000 choices.

| Length | Metric | Static | Cached | Cached / Static |
| ---: | --- | ---: | ---: | ---: |
| 10 | Jaro | 1.35 ms | 0.99 ms | 0.74 |
| 10 | Jaro-Winkler | 1.36 ms | 1.02 ms | 0.75 |
| 40 | Jaro | 5.00 ms | 4.43 ms | 0.89 |
| 40 | Jaro-Winkler | 4.67 ms | 4.36 ms | 0.93 |
| 100 | Jaro | 10.4 ms | 9.14 ms | 0.88 |
| 100 | Jaro-Winkler | 10.3 ms | 9.26 ms | 0.90 |
| 1,000 | Jaro | 68.7 ms | 54.9 ms | 0.80 |
| 1,000 | Jaro-Winkler | 63.1 ms | 54.2 ms | 0.86 |

Building the index is O(m) and cheap next to the matching, which reads every choice anyway, so caching saves 7–26%. Most of a pair's time is the matching loop over the choice.

**Single-word Jaro for a text of any length** ([ShortJaroBenchmarks.cs](ShortJaroBenchmarks.cs)). The 64-bit mask kernel only needs the query to fit in one word. A text of any length has at most 64 matches, so the kernel keeps the mask of each matched text element instead of a bit per text position. The transposition count then needs no second lookup, and matching stops once no free query position is left at or right of the window start. A cached query of up to 64 chars no longer builds a position index. The query has 10 to 64 chars; the text is as long ("same") or ten times longer ("x10"); half the texts start with an edited copy of the query. Before = [7711eb1](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/7711eb1); times are per pair.

| Query | Text | Mode | Before | Latest | Latest / Before |
| ---: | --- | --- | ---: | ---: | ---: |
| 10 | same | Static | 128 ns | 126 ns | 0.99 |
| 10 | same | Cached | 90 ns | 80 ns | 0.89 |
| 10 | x10 | Static | 388 ns | 336 ns | 0.87 |
| 10 | x10 | Cached | 366 ns | 275 ns | 0.75 |
| 40 | same | Static | 458 ns | 383 ns | 0.84 |
| 40 | same | Cached | 414 ns | 326 ns | 0.79 |
| 40 | x10 | Static | 1,055 ns | 849 ns | 0.81 |
| 40 | x10 | Cached | 1,776 ns | 797 ns | 0.45 |
| 64 | same | Static | 673 ns | 589 ns | 0.88 |
| 64 | same | Cached | 639 ns | 505 ns | 0.79 |
| 64 | x10 | Static | 1,466 ns | 1,111 ns | 0.76 |
| 64 | x10 | Cached | 1,934 ns | 963 ns | 0.50 |

Swapping the arguments of the static API so that the shorter input is the pattern (Jaro is symmetric; a test checks both orders on 20,000 pairs with repeated characters) was measured with the `StaticReversed` mode against [924165f](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/924165f) and not kept. With a 10-char query and a 100-char first argument it took 0.80 of the time, but with 40 and 64 chars it took 1.15 and 1.05. When the long string comes first, the position index over it is as cheap as the mask kernel over the long text.

**Jaro with a cutoff: positional filter and transposition limit** ([JaroCutoffBenchmarks.cs](JaroCutoffBenchmarks.cs)), after [Joining Large String Collections with Jaro-Winkler Similarity](https://arxiv.org/abs/2610.23652) (SIGMOD 2027). With a cutoff, matching stops as soon as the matches so far plus the remaining text elements are fewer than m_min, the fewest matches that can still reach the cutoff. The transposition count stops once it exceeds the most the cutoff allows for the matches found. Both limits are found by searching around the closed form, (3τ − 1)·n1·n2 / (n1 + n2) for m_min, with the same predicates that decide the result, so rounding cannot drop a pair. For Jaro-Winkler, τ is the Jaro score that the prefix boost needs. Without a cutoff the kernels run the unchanged loops. The query is matched against 1,000 choices of the same length: a tenth are edited copies, the rest unrelated texts. Before = [a507d91](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/a507d91); times are per pair, Jaro-Winkler.

| Length | Cutoff | Mode | Before | Latest | Latest / Before |
| ---: | ---: | --- | ---: | ---: | ---: |
| 10 | 0.8 | Static | 138 ns | 106 ns | 0.77 |
| 10 | 0.8 | Cached | 75 ns | 54 ns | 0.72 |
| 10 | 0.9 | Static | 137 ns | 102 ns | 0.75 |
| 10 | 0.9 | Cached | 77 ns | 47 ns | 0.62 |
| 40 | 0.8 | Static | 506 ns | 403 ns | 0.80 |
| 40 | 0.8 | Cached | 379 ns | 263 ns | 0.69 |
| 40 | 0.9 | Static | 524 ns | 310 ns | 0.59 |
| 40 | 0.9 | Cached | 380 ns | 166 ns | 0.44 |
| 300 | 0.8 | Static | 2,789 ns | 2,192 ns | 0.79 |
| 300 | 0.8 | Cached | 2,430 ns | 1,810 ns | 0.75 |
| 300 | 0.9 | Static | 2,852 ns | 1,815 ns | 0.64 |
| 300 | 0.9 | Cached | 2,394 ns | 1,444 ns | 0.60 |

A first version that checked the limits inside the same loops made the position index 5–8% slower without a cutoff (confirmed against a control run of unchanged code), so the index keeps a separate loop for that case.

**Jaro against RapidFuzz C++** ([RapidFuzzComparison/jaro_bench.cpp](RapidFuzzComparison/jaro_bench.cpp)). The table is in the main README under Performance. To rerun: `dotnet run -c Release --project FuzzySharp.Benchmarks -- --dump-jaro-pairs <dir>` writes the JaroBenchmarks pairs and prints FuzzySharp's sums. Then clone [rapidfuzz-cpp](https://github.com/rapidfuzz/rapidfuzz-cpp), build with `g++ -O3 -march=native -std=c++17 -I rapidfuzz-cpp FuzzySharp.Benchmarks/RapidFuzzComparison/jaro_bench.cpp -o jaro_bench` and run `./jaro_bench <dir>`. It prints RapidFuzz's sums, which must equal FuzzySharp's, and the median time per pair over 15 runs. Compare it with the `Latest` rows of `--filter "*.JaroBenchmarks*"`.

**Levenshtein with a small cutoff** ([LevenshteinCutoffBenchmarks.cs](LevenshteinCutoffBenchmarks.cs)). A cutoff k of 3 or less runs mbleven: after trimming the common affix, every edit script of at most k operations is tried directly, with no pattern vector. A cutoff up to 31 on a pattern longer than 64 chars runs Hyyrö's small band: the 2k + 1 band cells fit in one `ulong` that slides along the diagonal, reading the match mask as a 64-bit window across pattern words, and the walk stops once the score cannot come back under k. Pairs: half a text and a copy with max(1, k/2) edits, half two unrelated texts. Before = [36d4cbb](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/36d4cbb); times are per pair.

| Length | k | Before | Latest | Latest / Before |
| ---: | ---: | ---: | ---: | ---: |
| 10 | 1 | 33.5 ns | 12.7 ns | 0.38 |
| 10 | 3 | 35.7 ns | 38.3 ns | 1.08 |
| 20 | 2 | 63.9 ns | 23.6 ns | 0.37 |
| 40 | 3 | 119 ns | 48.7 ns | 0.41 |
| 64 | 3 | 183 ns | 57.2 ns | 0.31 |
| 100 | 3 | 332 ns | 68.7 ns | 0.21 |
| 100 | 5 | 407 ns | 344 ns | 0.85 |
| 100 | 20 | 530 ns | 475 ns | 0.90 |
| 200 | 20 | 1,784 ns | 899 ns | 0.50 |
| 500 | 3 | 2,367 ns | 173 ns | 0.07 |
| 500 | 5 | 3,119 ns | 1,405 ns | 0.45 |
| 500 | 20 | 4,483 ns | 2,219 ns | 0.50 |
| 3,000 | 3 | 14.7 μs | 0.82 μs | 0.06 |
| 3,000 | 5 | 20.2 μs | 9.9 μs | 0.49 |
| 3,000 | 20 | 27.5 μs | 14.2 μs | 0.52 |

At 10 chars with k = 3 mbleven's seven scripts are about 3 ns slower than the one-word kernel; every longer case is faster, so it is not gated by length.

**Common prefix and suffix** ([AffixBenchmarks.cs](AffixBenchmarks.cs)). On .NET 8+ the common prefix uses `MemoryExtensions.CommonPrefixLength` and the common suffix compares 32, 16 or 8 chars at a time from the end (Vector512/256/128 `Equals`, `ExtractMostSignificantBits`, `LeadingZeroCount`) after a scalar check of the last char. The affix trimming before every metric uses both. Pairs differ in one middle position; "Ratio short" is `Fuzz.Ratio` on unrelated 10-char words, where nothing is trimmed.

| Length | Metric | Before | Latest | Latest / Before |
| ---: | --- | ---: | ---: | ---: |
| 16 | Prefix | 6.4 ns | 3.8 ns | 0.59 |
| 16 | Postfix | 7.6 ns | 5.9 ns | 0.78 |
| 16 | Ratio | 30.0 ns | 28.1 ns | 0.94 |
| 100 | Prefix | 25.2 ns | 6.5 ns | 0.26 |
| 100 | Postfix | 43.1 ns | 4.9 ns | 0.11 |
| 100 | Ratio | 97.3 ns | 27.6 ns | 0.28 |
| 1,000 | Prefix | 149 ns | 48 ns | 0.32 |
| 1,000 | Postfix | 328 ns | 31 ns | 0.09 |
| 1,000 | Ratio | 583 ns | 82 ns | 0.14 |
| 10 | Ratio short | 37.5–38.5 ns | 37.2–39.0 ns | 0.98–1.04 |

**Hamming** ([HammingBenchmarks.cs](HammingBenchmarks.cs)). Chars are compared 32, 16 or 8 at a time (Vector512, Vector256, Vector128: `Equals`, `ExtractMostSignificantBits`, `PopCount`), and with a cutoff the count stops as soon as it is exceeded. Equal-length texts with about 10% differing positions; the cutoff is 1% of the length.

| Length | Cutoff | Before | Latest | Latest / Before |
| ---: | --- | ---: | ---: | ---: |
| 16 | none | 9.0 ns | 5.8 ns | 0.64 |
| 16 | 1% | 13.1 ns | 5.2 ns | 0.40 |
| 100 | none | 44.8 ns | 9.7 ns | 0.22 |
| 100 | 1% | 68.5 ns | 5.0 ns | 0.07 |
| 1,000 | none | 767 ns | 51 ns | 0.07 |
| 1,000 | 1% | 856 ns | 10 ns | 0.012 |
| 10,000 | none | 11.6 μs | 0.45 μs | 0.04 |
| 10,000 | 1% | 11.8 μs | 0.07 μs | 0.006 |

## All-pairs scoring with `Process.Cdist` (7.0.0)

Measured on **2026-12-05**. `Process.Cdist(queries, choices, …)` returns the `[queries, choices]` score matrix. With `DefaultRatioScorer` on .NET 8 or later, queries of up to 16, 32 or 64 characters are packed into the 16-, 32- or 64-bit lanes of a 256-bit vector, and one pass over each choice runs the bit-parallel LCS for up to 16 queries at once. Source: [CdistBenchmarks.cs](CdistBenchmarks.cs).

**Latest** is `Process.Cdist` on one thread. **Before** is the fastest loop the previous build allows: one cached scorer per query, scoring every choice. Both build the same matrix (setup checks the checksum). The workload is 100 queries × 10,000 choices, multi-word names of 5–40 characters, no preprocessing. Same host and settings as the sections below.

| Scorer | Before | Latest | Latest / Before | Allocated (Before → Latest) |
| --- | ---: | ---: | ---: | ---: |
| `DefaultRatioScorer` | 59.6 ± 2.7 ms | 7.43 ± 0.09 ms | 0.12 | 68.7 MB → 7.9 MB |
| `WeightedRatioScorer` | 1,540 ± 61 ms | 1,584 ± 81 ms | 1.03 | 829 MB → 829 MB |

- Ratio is about 8 times faster; the 7.9 MB that remain are mostly the result matrix itself.
- `WeightedRatio` has no lane kernel: `Cdist` reuses one cached scorer per query, which is what the loop does, so the time is the same. `maxDegreeOfParallelism: -1` spreads either scorer over all cores.

## Banded LCS and Levenshtein on long strings (7.0.0)

Measured on **2026-12-05**. A cutoff on `Ratio`, `Indel.Distance` or `LongestCommonSubsequence.Similarity` is turned into a minimum LCS length, and a cutoff on the `Levenshtein` distance, similarity or normalized APIs into a maximum distance. For patterns of three or more 64-bit words, each text row then updates only the words inside the Ukkonen band that every qualifying alignment lies in, instead of the whole pattern. Cutoffs on ratios and normalized scores are converted with the same floating-point steps as the result, so no pair crosses the cutoff by rounding. Source: [BandedLcsBenchmarks.cs](BandedLcsBenchmarks.cs).

**Latest** is this branch. **Before** is the same branch without the bands, [d84144b](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/d84144b), built under a renamed assembly. Setup throws unless both return the same sums of scores and distances and the same `ExtractOne` winners.

The workload is 100 texts of the given length built from a 52-word vocabulary. Each operation runs 10 queries, each a copy of a random text with about 2% of its words replaced, inserted or deleted, and scores the query against all 100 texts: `Fuzz.Ratio(query, text, 90)`, `Indel.Distance` and `Levenshtein.Distance` with a maximum of 5% of the query length, and `Levenshtein.NormalizedSimilarity` with cutoff 0.9. `ExtractOne` uses `DefaultRatioScorer`, whose bound is the best score so far. Times are mean per query, with the 99.9% confidence half-width. Same host and settings as the next section.

| Length | Operation | Before | Latest | Latest / Before |
| ---: | --- | ---: | ---: | ---: |
| 300 | `Fuzz.Ratio(…, 90)` × 100 | 237 ± 22 μs | 189 ± 10 μs | 0.80 |
| 300 | `ExtractOne` with `DefaultRatioScorer` | 146 ± 6 μs | 149 ± 17 μs | 1.02 |
| 300 | `Indel.Distance(…, 5%)` × 100 | 237 ± 31 μs | 181 ± 20 μs | 0.77 |
| 300 | `Levenshtein.Distance(…, 5%)` × 100 | 462 ± 19 μs | 279 ± 23 μs | 0.61 |
| 300 | `Levenshtein.NormalizedSimilarity(…, 0.9)` × 100 | 462 ± 11 μs | 295 ± 30 μs | 0.64 |
| 1,000 | `Fuzz.Ratio(…, 90)` × 100 | 1,607 ± 44 μs | 742 ± 40 μs | 0.46 |
| 1,000 | `ExtractOne` with `DefaultRatioScorer` | 1,207 ± 11 μs | 1,096 ± 64 μs | 0.91 |
| 1,000 | `Indel.Distance(…, 5%)` × 100 | 1,593 ± 27 μs | 638 ± 105 μs | 0.40 |
| 1,000 | `Levenshtein.Distance(…, 5%)` × 100 | 3,668 ± 229 μs | 1,020 ± 20 μs | 0.28 |
| 1,000 | `Levenshtein.NormalizedSimilarity(…, 0.9)` × 100 | 3,709 ± 316 μs | 1,262 ± 81 μs | 0.34 |
| 3,000 | `Fuzz.Ratio(…, 90)` × 100 | 14.75 ± 0.21 ms | 3.60 ± 0.21 ms | 0.24 |
| 3,000 | `ExtractOne` with `DefaultRatioScorer` | 14.67 ± 0.17 ms | 8.41 ± 0.49 ms | 0.57 |
| 3,000 | `Indel.Distance(…, 5%)` × 100 | 14.62 ± 0.08 ms | 2.18 ± 0.07 ms | 0.15 |
| 3,000 | `Levenshtein.Distance(…, 5%)` × 100 | 29.89 ± 0.08 ms | 4.40 ± 0.16 ms | 0.15 |
| 3,000 | `Levenshtein.NormalizedSimilarity(…, 0.9)` × 100 | 32.07 ± 2.51 ms | 6.59 ± 1.00 ms | 0.21 |

- The gain grows with length, because the band width depends on the cutoff, not on the pattern: a tighter cutoff or a longer pattern skips more words per row.
- `ExtractOne` gains less, because its bound is low until a close match is found and rows before that run in full.
- Strings up to 128 characters keep the one- and two-word register kernels and are not banded; the short-name extraction benchmarks below are unchanged within noise.

Reproduce as in the next section, with `git worktree add /tmp/fuzzysharp-base d84144b` and `--filter '*BandedLcsBenchmarks*'`.

## Score bounds in extraction (7.0.0)

Measured on **2026-12-05**. `ExtractOne`, `ExtractTop` and `ExtractAll` now pass the score a candidate must beat to the built-in `WeightedRatio` and `Ratio` scorers: the cutoff, then the current best for `ExtractOne`, and the lowest kept score once the `ExtractTop` heap is full. The scorers skip the partial and token parts, or the whole pair, when exact upper bounds cannot exceed that score. Source: [ExtractionCutoffBenchmarks.cs](ExtractionCutoffBenchmarks.cs).

**Latest** is this branch. **Before** is master at [851f4ec](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/851f4ec) (6.0.4), built under a renamed assembly. Setup throws unless both return the same winners, scores, top-5 lists and match counts for every query.

The workload is random multi-word names (2–5 words from a 100-word vocabulary). Each operation runs 10 queries: half are new names, half are copies of a choice with two single-character edits. Times are mean per query, with the 99.9% confidence half-width.

BenchmarkDotNet 0.15.8, one launch, six warmups, ten 300 ms iterations, no outlier removal, `DOTNET_TieredCompilation=0`. Host: Linux (Ubuntu 24.04) cloud VM, Intel Xeon 2.70 GHz, 4 vCPUs, .NET 10.0.15. CPU affinity was not pinned and the VM is shared, so intervals are wider than in the Windows tables below. Treat differences under about 10% as noise.

| Choices | Operation | Before | Latest | Latest / Before |
| ---: | --- | ---: | ---: | ---: |
| 1,000 | `Process.ExtractOne` (WRatio) | 1,978 ± 218 μs | 1,332 ± 90 μs | 0.68 |
| 1,000 | Cached pipeline `ExtractOne` | 2,303 ± 184 μs | 1,448 ± 93 μs | 0.63 |
| 1,000 | `ExtractTop(limit: 5)` | 2,055 ± 171 μs | 2,108 ± 363 μs | 1.03 |
| 1,000 | `ExtractAll(cutoff: 80)` | 2,325 ± 303 μs | 2,233 ± 205 μs | 0.97 |
| 1,000 | `ExtractOne` with `DefaultRatioScorer` | 184.5 ± 13.9 μs | 163.7 ± 15.0 μs | 0.89 |
| 20,000 | `Process.ExtractOne` (WRatio) | 42.2 ± 3.6 ms | 14.7 ± 2.9 ms | 0.35 |
| 20,000 | Cached pipeline `ExtractOne` | 49.0 ± 4.4 ms | 14.8 ± 1.4 ms | 0.30 |
| 20,000 | `ExtractTop(limit: 5)` | 41.2 ± 3.2 ms | 31.7 ± 2.0 ms | 0.77 |
| 20,000 | `ExtractAll(cutoff: 80)` | 47.4 ± 6.8 ms | 47.7 ± 3.1 ms | 1.01 |
| 20,000 | `ExtractOne` with `DefaultRatioScorer` | 3.70 ± 0.24 ms | 2.88 ± 0.02 ms | 0.78 |

- `ExtractOne` gains the most, because once a good match is found most candidates fail the length bound or the 90/95 caps of the partial and token parts. The cached pipeline also allocates 33–64% less, since skipped candidates are never tokenized.
- `ExtractTop(5)` prunes only after its heap is full, against the fifth-best score, so the gain shows only on the larger set.
- `ExtractAll(cutoff: 80)` is unchanged: a bound below 85.5 seldom rules out the token parts, and only the length bound applies.
- Other allocations are the same; they come mostly from the benchmark's own result strings and the default string processor.

Reproduce on Linux or macOS from the repository root (the PowerShell `Compare-Performance.ps1` runner automates the same baseline build):

```bash
git worktree add /tmp/fuzzysharp-base 851f4ec
dotnet build /tmp/fuzzysharp-base/FuzzySharp/FuzzySharp.csproj -c Release -f NET10.0 \
  -p:AssemblyName=FuzzySharp.PerformanceBaseline -p:GeneratePackageOnBuild=false
export FuzzySharpPerformanceBaseline=/tmp/fuzzysharp-base/FuzzySharp/bin/Release/net10.0/FuzzySharp.PerformanceBaseline.dll
dotnet build FuzzySharp.Benchmarks/FuzzySharp.Benchmarks.csproj -c Release -t:Rebuild -p:GeneratePackageOnBuild=false
dotnet FuzzySharp.Benchmarks/bin/Release/net10.0/FuzzySharp.Benchmarks.dll --filter '*ExtractionCutoffBenchmarks*' \
  --envVars DOTNET_TieredCompilation:0 --iterationCount 10 --iterationTime 300 --warmupCount 6 --launchCount 1 --outliers DontRemove
```

Without `FuzzySharpPerformanceBaseline`, only the `Latest` rows run.

## Measured build versus Classic

Measured on **2026-11-29**. **Measured build** is Raffinert.FuzzySharp 6.0.4 built from [feccdde](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/feccdde) (the character scoring fast paths branch). **Classic** is the original [FuzzySharp](https://github.com/JakeBayer/FuzzySharp) **2.0.2** NuGet package. Every pair uses the same benchmark input. Speedup is `Classic mean / measured mean`.

BenchmarkDotNet 0.15.8 ran the workloads in isolated processes with `MemoryDiagnoser`: two launches, six warmups and ten measured iterations per launch, 300 ms target iteration time, and no outlier removal. Host: Windows 11 (10.0.26300.9974), Intel Core Ultra 9 275HX, 24 physical/logical cores, .NET SDK 11.0.100, .NET 10.0.15 x64 RyuJIT. Sequential methods run on logical CPU 10, a P-core (affinity mask `1024`); parallel extraction methods use P-cores 10–13 (mask `15360`). Core classes were checked through [Windows CPU Set Information](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-system_cpu_set_information). `DOTNET_TieredCompilation=0` disables JIT tier transitions and dynamic PGO, selecting optimized code from startup. This is an explicitly controlled JIT configuration rather than the runtime default. Temperature and background load were not recorded.

These tables replace the 2026-11-28 snapshot of [e60e993](https://github.com/Raffinert/Raffinert.FuzzySharp/commit/e60e99337b6ae3d05153a66ce41dbed68598e470), measured with the same profile; every Classic row moved by less than 2% between the two runs. `±` denotes BenchmarkDotNet's 99.9% confidence-interval half-width.

### Scoring

Times are mean nanoseconds per operation with 99.9% confidence intervals. Allocations use the units reported by BenchmarkDotNet.

| Operation | Measured build | Classic 2.0.2 | Speedup | Allocated: measured | Allocated: Classic |
| --- | ---: | ---: | ---: | ---: | ---: |
| Ratio | 27.40 ± 0.10 ns | 172.75 ± 0.75 ns | 6.30× | 0 B | 320 B |
| PartialRatio | 192.80 ± 0.56 ns | 620.80 ± 6.97 ns | 3.22× | 0 B | 3368 B |
| PartialRatio (17-character pattern in 517-character text) | 14.89 ± 0.04 ns | 11,162.46 ± 112.73 ns | 749.66× | 0 B | 59201 B |
| WeightedRatio | 2,112.00 ± 17.20 ns | 9,097.00 ± 23.60 ns | 4.31× | 0 B | 12.47 KB |
| TokenSortRatio | 366.40 ± 4.64 ns | 1,470.40 ± 17.51 ns | 4.01× | 568 B | 2152 B |
| TokenSetRatio | 51.27 ± 0.18 ns | 2,022.52 ± 21.56 ns | 39.45× | 0 B | 4224 B |
| PartialTokenSortRatio | 367.90 ± 3.83 ns | 1,503.90 ± 8.02 ns | 4.09× | 568 B | 2472 B |
| PartialTokenSetRatio | 523.60 ± 3.64 ns | 2,246.70 ± 12.18 ns | 4.29× | 1256 B | 5712 B |
| TokenAbbreviationRatio | 491.90 ± 8.30 ns | 1,220.60 ± 8.04 ns | 2.48× | 1.56 KB | 2.91 KB |
| PartialTokenAbbreviationRatio | 581.80 ± 1.84 ns | 1,371.60 ± 3.94 ns | 2.36× | 1.56 KB | 3.8 KB |
| TokenInitialismRatio1 | 41.76 ± 0.30 ns | 453.98 ± 2.71 ns | 10.87× | 200 B | 904 B |
| TokenInitialismRatio2 | 38.21 ± 0.11 ns | 376.77 ± 3.24 ns | 9.86× | 192 B | 736 B |
| TokenInitialismRatio3 | 76.09 ± 0.47 ns | 839.06 ± 8.55 ns | 11.03× | 312 B | 1552 B |
| PartialTokenInitialismRatio | 76.60 ± 0.65 ns | 922.06 ± 5.25 ns | 12.04× | 312 B | 2144 B |

Two rows take shortcuts that their inputs happen to allow, so they do not show the general search cost. The long `PartialRatio` pattern occurs verbatim in its text, and an exact occurrence scores 100 before any masks are built. In `TokenSetRatio`, the tokens of `fuzzy fuzzy fuzzy bear` are a subset of those of `fuzzy was a bear`, which also scores 100 at once.

### Multiword PartialRatio

Each pair consists of two independently generated strings of the same length, using an alphabet of 16 ASCII or Cyrillic characters and seed `length * 7919`. Pattern lengths exceed 64 elements, exercising multiword prefix/suffix scans. Both libraries receive the same strings; their scores can differ because their partial-ratio algorithms differ. Times are mean microseconds per operation with 99.9% confidence intervals. Source: [PartialRatioMultiwordBenchmarks.cs](PartialRatioMultiwordBenchmarks.cs).

| Length | Alphabet | Measured build | Classic 2.0.2 | Speedup | Allocated: measured | Allocated: Classic |
| ---: | --- | ---: | ---: | ---: | ---: | ---: |
| 65 | ASCII | 1.619 ± 0.003 μs | 25.422 ± 0.160 μs | 15.70× | 0 B | 25488 B |
| 65 | Cyrillic | 2.707 ± 0.005 μs | 25.339 ± 0.173 μs | 9.36× | 0 B | 25488 B |
| 257 | ASCII | 9.359 ± 0.018 μs | 5,447.087 ± 19.692 μs | 582.02× | 0 B | 402751 B |
| 257 | Cyrillic | 12.585 ± 0.042 μs | 5,456.817 ± 23.226 μs | 433.60× | 0 B | 402751 B |
| 1025 | ASCII | 86.392 ± 0.037 μs | 458,908.750 ± 1,090.118 μs | 5,311.94× | 0 B | 6470720 B |
| 1025 | Cyrillic | 97.308 ± 0.101 μs | 458,506.120 ± 975.799 μs | 4,711.91× | 0 B | 6470720 B |

### Cached scoring variants

`Cached per call` includes constructing a scorer for each operation. `Reused cache` creates the scorer during setup and excludes construction. All times below are mean nanoseconds per operation; stateless values come from the same measurements as the scoring table. Allocations for every method are in the generated raw reports. `TokenSetRatio`'s stateless call takes the subset shortcut described above, which the cached scorer does not.

| Operation | Classic | Measured stateless | Cached per call | Reused cache |
| --- | ---: | ---: | ---: | ---: |
| Ratio | 172.75 ± 0.75 ns | 27.40 ± 0.10 ns | 57.97 ± 0.41 ns | 21.03 ± 0.10 ns |
| WeightedRatio | 9,097.00 ± 23.60 ns | 2,112.00 ± 17.20 ns | 3,091.00 ± 28.40 ns | 1,808.00 ± 8.40 ns |
| PartialTokenSetRatio | 2,246.70 ± 12.18 ns | 523.60 ± 3.64 ns | 457.80 ± 4.43 ns | 330.30 ± 1.10 ns |
| TokenSetRatio | 2,022.52 ± 21.56 ns | 51.27 ± 0.18 ns | 301.52 ± 1.76 ns | 185.89 ± 1.11 ns |
| TokenSortRatio | 1,470.40 ± 17.51 ns | 366.40 ± 4.64 ns | 457.90 ± 6.36 ns | 199.60 ± 0.69 ns |

### Extraction

Each operation compares the same query against three event records. Current-library pipelines are created in setup. `Cached` creates a scorer per extraction call; `reused cache` reuses a scorer from setup. Parallel variants use at most four workers. Times are mean microseconds per operation. This small input does not establish parallel scaling for larger collections.

| Operation | Classic | Measured build | Cached | Parallel | Parallel + cached | Reused cache | Parallel + reused cache |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| ExtractOne | 19.309 ± 0.189 μs | 4.126 ± 0.057 μs | 3.624 ± 0.021 μs | 3.906 ± 0.043 μs | 4.956 ± 0.104 μs | 2.789 ± 0.024 μs | 3.854 ± 0.153 μs |
| ExtractAll | 19.512 ± 0.155 μs | 4.307 ± 0.114 μs | 3.787 ± 0.020 μs | 4.105 ± 0.163 μs | 5.196 ± 0.311 μs | 2.868 ± 0.028 μs | 3.552 ± 0.161 μs |

Default ExtractOne measured 4.68× faster than Classic, allocating 904 B versus 27.34 KB. ExtractAll measured 4.53× faster, allocating 1.09 KB versus 27.43 KB.

### Distance APIs

The fixed-input static Levenshtein distance measured 90.88 ± 0.36 ns and no allocation in the current library versus 559.75 ± 4.69 ns and 320 B in Classic (6.16×).

The large-word workload generates 20 words with seed 37 and lengths in `[3, 1024)`. Each operation computes all 400 ordered pairs. Fastenshtein and Raffinert.FuzzySharp reuse one distance instance per source word; the other implementations, and the "(static)" row, use static calls. [Lodestar.Text](https://github.com/CyrilB1531/lodestar) 0.7.0 (the dependency of Lodestar.Fuzzy 0.5.0) has only a static API, so the static row is its like-for-like comparison; its distances are checked against Raffinert.FuzzySharp's for every pair before timing. Times and allocations below are for the whole batch. The `FuzzySharp` row is Classic 2.0.2. Ratio columns use `NaiveDp` as baseline.

| Method               | Mean       | Error     | StdDev    | Ratio | Gen0       | Gen1       | Allocated   | Alloc Ratio |
|--------------------- |-----------:|----------:|----------:|------:|-----------:|-----------:|------------:|------------:|
| NaiveDp              | 147.457 ms | 1.2420 ms | 1.4303 ms |  1.00 | 14500.0000 | 12500.0000 | 275312720 B |       1.000 |
| FuzzySharp           | 106.094 ms | 0.1033 ms | 0.1190 ms |  0.72 |          - |          - |   1545632 B |       0.006 |
| Fastenshtein         |  97.489 ms | 0.5040 ms | 0.5804 ms |  0.66 |          - |          - |     33928 B |       0.000 |
| Quickenshtein        |   8.261 ms | 0.0283 ms | 0.0326 ms |  0.06 |          - |          - |           - |       0.000 |
| Lodestar.Text        |   1.763 ms | 0.0043 ms | 0.0050 ms |  0.01 |          - |          - |           - |       0.000 |
| Raffinert.FuzzySharp (static) |   1.822 ms | 0.0029 ms | 0.0033 ms |  0.01 |          - |          - |           - |       0.000 |
| Raffinert.FuzzySharp |   1.693 ms | 0.0027 ms | 0.0031 ms |  0.01 |          - |          - |      2080 B |       0.000 |

Small-word and normal-word benchmark sources cover maximum generated lengths of 64 and 128 respectively (exclusive) and include the same Lodestar.Text and static rows; they are not part of these tables. Distance implementations: [FuzzySharp](https://github.com/JakeBayer/FuzzySharp), [Fastenshtein](https://github.com/DanHarltey/Fastenshtein), [Quickenshtein](https://github.com/Turnerj/Quickenshtein), [Lodestar.Text](https://github.com/CyrilB1531/lodestar) and [Raffinert.FuzzySharp](https://github.com/Raffinert/Raffinert.FuzzySharp).

### Scope and reports

These are fixed-input microbenchmarks on one machine; small differences require longer runs. Partial-ratio algorithms and score rounding differ between the libraries, so this compares API workloads rather than asserting identical scores. The multiword cases compare the current library with Classic; they do not isolate the gain from any single change.

### Repeatability controls

Ratio, Classic Ratio and Fastenshtein were measured in a separate calibration run before the full series, using the same P-core and JIT settings. The table shows calibration and full-series means with their 99.9% confidence intervals. Drift is `full-series mean / calibration mean - 1`.

| Control | Calibration | Full series | Drift |
| --- | ---: | ---: | ---: |
| Ratio | 27.82 ± 0.13 ns | 27.40 ± 0.10 ns | -1.51% |
| RatioClassic | 176.09 ± 0.96 ns | 172.75 ± 0.75 ns | -1.90% |
| Fastenshtein | 98.140 ± 0.435 ms | 97.489 ± 0.504 ms | -0.66% |

The commands below generate CSV, HTML and Markdown reports with confidence intervals in a local `BenchmarkDotNet.Artifacts` directory. Generated reports are ignored by Git; the tables above retain the measured summary. Scenarios and inputs are defined in the benchmark source files in this directory.

### Reproduce

Run from the repository root in PowerShell. Clearing the optional git-baseline property selects the normal Classic comparison build.

```powershell
$env:FuzzySharpPerformanceBaseline = $null
dotnet build FuzzySharp.Benchmarks/FuzzySharp.Benchmarks.csproj -c Release -t:Rebuild -p:GeneratePackageOnBuild=false
$bench = 'FuzzySharp.Benchmarks/bin/Release/net10.0/FuzzySharp.Benchmarks.dll'
$output = 'FuzzySharp.Benchmarks/BenchmarkDotNet.Artifacts/2026-11-29-pcore'

dotnet $bench --filter '*.RatioBenchmarks.Ratio' '*.RatioBenchmarks.RatioClassic' '*.LevenshteinDistance.LevenshteinLarge.Fastenshtein' --affinity 1024 --envVars DOTNET_TieredCompilation:0 --iterationCount 10 --iterationTime 300 --warmupCount 6 --launchCount 2 --outliers DontRemove --artifacts "$output/pilot"

$sequential = @(
    '*.RatioBenchmarks.*', '*.PartialRatioBenchmarks.*', '*.PartialRatioLongBenchmarks.*',
    '*.PartialRatioMultiwordBenchmarks.*', '*.WeightedRatioBenchmarks.*', '*Token*RatioBenchmarks*',
    '*.ExtractOneBenchmarks.ExtractOneBy', '*.ExtractOneBenchmarks.ExtractOneByClassic',
    '*.ExtractOneBenchmarks.ExtractOneByCached', '*.ExtractOneBenchmarks.ExtractOneByAcrossRunsCached',
    '*.ExtractAllBenchmarks.ExtractAllBy', '*.ExtractAllBenchmarks.ExtractAllByClassic',
    '*.ExtractAllBenchmarks.ExtractAllByCached', '*.ExtractAllBenchmarks.ExtractAllByAcrossRunsCached',
    '*.LevenshteinDistanceBenchmarks.FuzzySharpDistance',
    '*.LevenshteinDistanceBenchmarks.FuzzySharpClassicDistance',
    '*.LevenshteinDistance.LevenshteinLarge.*'
)
dotnet $bench --filter $sequential --affinity 1024 --envVars DOTNET_TieredCompilation:0 --iterationCount 10 --iterationTime 300 --warmupCount 6 --launchCount 2 --outliers DontRemove --artifacts "$output/sequential"

dotnet $bench --filter '*.ExtractOneBenchmarks.*Parallel*' '*.ExtractAllBenchmarks.*Parallel*' --affinity 15360 --envVars DOTNET_TieredCompilation:0 --iterationCount 10 --iterationTime 300 --warmupCount 6 --launchCount 2 --outliers DontRemove --artifacts "$output/parallel"
```

Use a new output directory for later runs to keep reports separate. Verify core topology and choose suitable affinity masks for your machine; these masks refer to this host only. BenchmarkDotNet records the environment and measurement distribution in every report.

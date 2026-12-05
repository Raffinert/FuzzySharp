# Performance plan after 7.0

Recorded on 2026-12-05 from a comparison of the 7.0 algorithms with the RapidFuzz C++ sources. Items are ordered by priority; each lands with a before/after BenchmarkDotNet table in [the benchmarks README](../FuzzySharp.Benchmarks/README.md) and differential tests against a reference implementation.

| # | Optimization | Idea | Effort | Status |
| ---: | --- | --- | --- | --- |
| 1 | Linear-time Jaro for inputs over 64 elements | Index the positions of each symbol (`next[]` chain plus a first-position table, no per-symbol collections). Both window edges only move forward, so each symbol keeps a pointer to its first free position: O(m + n) instead of the O(m · window) scan, and asymptotically better than RapidFuzz's multiword masks, O(n · ⌈m / 64⌉). Inputs up to 64 keep the bit-parallel kernel. | Medium | Done in 7.0 (≈55× at 1,000 chars) |
| 2 | SIMD Hamming | Compare 16 (Vector256) or 32 (Vector512) UTF-16 units per step: `Equals`, `ExtractMostSignificantBits`, `PopCount`; stop once the cutoff is exceeded. | Low | Done in 7.0 (≈14–25× on 1,000+ chars) |
| 3 | Small-band Levenshtein | When the band (2k + 1 diagonals) fits in one word, slide a single `ulong` along the diagonal (RapidFuzz `levenshtein_hyrroe2003_small_band`), without per-word carries and band bookkeeping. | High | Done in 7.0 (≈2× at 500–3,000 chars, k 5–31) |
| 4 | mbleven for Levenshtein cutoff ≤ 3 | Enumerate the few edit scripts allowed by a tiny cutoff, skipping equal runs; no pattern vector for one-off calls (RapidFuzz `levenshtein_mbleven2018`). | Medium | Done in 7.0 (1.6–5× at 20–64 chars, 14–17× at 500+) |
| 5 | SIMD Prefix / Postfix | `CommonPrefixLength` (and a reversed vector compare for the suffix). | Low | Done in 7.0 (Postfix up to 11×, also speeds up affix trimming) |
| 6 | Byte lanes in `Process.Cdist` | Queries up to 8 characters in 8-bit lanes: 32 per Vector256, 64 per Vector512; also Vector512 for the existing lane widths. | Low | Planned |
| 7 | `char` Damerau-Levenshtein | Dense Latin-1 symbol table, `stackalloc` for short inputs and `ArrayPool` for long ones instead of a dictionary and three arrays per call. | Medium | Planned |
| 8 | Banded OSA | Ukkonen band for OSA with a cutoff, as for Levenshtein. | High | Planned |

Done in 7.0 as well: cached `Jaro` / `JaroWinkler` instances for one-to-many search (masks or the position index of the query are built once). A native comparison with RapidFuzz C++ for Jaro is in the main README. Further ideas: a cached OSA scorer, SIMD batches for OSA and Jaro, and more comparisons with RapidFuzz C++.

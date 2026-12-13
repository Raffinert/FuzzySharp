# Custom scorers

[README](../README.md) · [Algorithms](algorithms.md) · [Extraction](extraction.md) · [Distance APIs](distance-api.md) · [Performance](performance.md)

Implement `IRatioScorer` or derive from `ScorerBase` in `Raffinert.FuzzySharp.SimilarityRatio.Scorer`. The cutoff overload must return zero below the cutoff and an exact score otherwise; ScorerBase provides a filtering implementation. `WeightedRatioScorer` is sealed; wrap it instead of deriving from it.

A custom scorer can derive from `ScorerBase` and implement just the exact two-string score; the base class supplies preprocessing and cutoff overloads. For example, to use normalized Levenshtein in extraction:

```csharp
using Raffinert.FuzzySharp;
using Raffinert.FuzzySharp.SimilarityRatio.Scorer;

public sealed class LevenshteinRatioScorer : ScorerBase
{
    public override double Score(string input1, string input2) =>
        100 * Levenshtein.NormalizedSimilarity(input1, input2);
}
```

Then pass the scorer explicitly:

```csharp
var best = Process.ExtractOne(
    "goolge",
    new[] { "google", "bing", "duckduckgo" },
    scorer: new LevenshteinRatioScorer(),
    cutoff: 60);
```

The default cutoff overload filters an exact score. Override it only when you can preserve the result for every pair that reaches the cutoff. Use thread-safe scorer implementations for parallel execution; shared instances from `ScorerCache.Get<T>()` should not hold mutable per-call state. A caller-owned cached scorer must remain alive while results are enumerated.

See [extraction](extraction.md) and [cutoff semantics](distance-api.md#score-ranges-and-cutoffs).

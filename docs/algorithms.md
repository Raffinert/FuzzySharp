# Algorithm guide

[README](../README.md) · [Extraction](extraction.md) · [Distance APIs](distance-api.md) · [Performance](performance.md) · [Custom scorers](custom-scorers.md)

Use the [interactive playground](https://raffinert.github.io/Raffinert.FuzzySharp/) to try these comparisons against the library itself.

## Choosing a Scorer

Choose the simplest metric that captures the differences you want to tolerate. A similarity score is **not a probability that two records are identical**.

**[Try the interactive algorithm playground](https://raffinert.github.io/Raffinert.FuzzySharp/)** — compare real library scores in your browser, with ready-made scenarios and optional preprocessing.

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

See [Distance APIs](distance-api.md) for code examples and cutoff semantics.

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

For pairs with a large length difference, the weighted branch scales the full token-sort and token-set scores as well as PartialRatio. See the implementation for exact scaling.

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


See [score ranges and cutoffs](distance-api.md#score-ranges-and-cutoffs) for numeric conventions.

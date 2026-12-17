#if NET6_0_OR_GREATER
using System;
using System.Globalization;

namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

// Small built-in token sets only. Custom scorers and larger inputs retain the
// original implementation. Ranges avoid allocating token strings or HashSets.
internal static class SpanTokenSet
{
    private const int MaximumCombinedLength = 256;
    private readonly struct Token
    {
        internal readonly int Start, Length;
        internal Token(int start, int length) { Start = start; Length = length; }
        internal ReadOnlySpan<char> Of(ReadOnlySpan<char> source) => source.Slice(Start, Length);
    }

    internal static bool TryScore(ReadOnlySpan<char> a, ReadOnlySpan<char> b, out double score)
    {
        score = 0;
        if (a.Length > MaximumCombinedLength || b.Length > MaximumCombinedLength - a.Length) return false;
        Span<Token> first = stackalloc Token[16];
        Span<Token> second = stackalloc Token[16];
        if (!Split(a, first, out int count1) || !Split(b, second, out int count2)) return false;
        count1 = Unique(first.Slice(0, count1), a);
        count2 = Unique(second.Slice(0, count2), b);
        return TryScorePrepared(a, b, first.Slice(0, count1), second.Slice(0, count2), sorted: false, out score);
    }

    internal static bool TryWeighted(ReadOnlySpan<char> a, ReadOnlySpan<char> b,
        double baseRatio, double partial, double scale, out double score)
    {
        score = 0;
        if (a.Length > MaximumCombinedLength || b.Length > MaximumCombinedLength - a.Length) return false;
        Span<Token> first = stackalloc Token[16];
        Span<Token> second = stackalloc Token[16];
        if (!Split(a, first, out int count1) || !Split(b, second, out int count2)) return false;
        first = first.Slice(0, count1);
        second = second.Slice(0, count2);
        if (!Sort(first, a)) return false;
        return TryWeightedSorted(a, b, first, second, baseRatio, partial, scale, out score);
    }

    /// <summary>
    /// A query split and sorted once, for scoring it against many candidates:
    /// the culture-sensitive sort of its tokens is the costly part of a pair.
    /// </summary>
    internal sealed class PreparedQuery
    {
        private readonly string _text;
        private readonly Token[] _sorted;

        internal PreparedQuery(string text)
        {
            _text = text;
            if (text.Length > MaximumCombinedLength) return;
            Span<Token> tokens = stackalloc Token[16];
            if (!Split(text.AsSpan(), tokens, out int count)) return;
            tokens = tokens.Slice(0, count);
            // A failed sort sends every pair to the fallback, as TryWeighted does.
            if (!Sort(tokens, text.AsSpan())) return;
            _sorted = tokens.ToArray();
        }

        /// <summary><see cref="TryWeighted(ReadOnlySpan{char}, ReadOnlySpan{char}, double, double, double, out double)"/> for this query.</summary>
        internal bool TryWeighted(ReadOnlySpan<char> b, double baseRatio, double partial, double scale, out double score)
        {
            score = 0;
            ReadOnlySpan<char> a = _text.AsSpan();
            if (_sorted == null || b.Length > MaximumCombinedLength - a.Length) return false;
            Span<Token> first = stackalloc Token[16];
            Span<Token> second = stackalloc Token[16];
            if (!Split(b, second, out int count2)) return false;
            // Scoring rearranges the query's tokens in place, so it gets a copy.
            _sorted.CopyTo(first);
            return TryWeightedSorted(a, b, first.Slice(0, _sorted.Length), second.Slice(0, count2),
                baseRatio, partial, scale, out score);
        }
    }

    private static bool TryWeightedSorted(ReadOnlySpan<char> a, ReadOnlySpan<char> b,
        Span<Token> first, Span<Token> second, double baseRatio, double partial, double scale, out double score)
    {
        score = 0;
        // A successful sort excludes distinct culture-equivalent tokens. Equal
        // multisets must therefore produce identical sorted strings, regardless
        // of input order, and both token branches have their maximum score.
        if (SameTokens(first, a, second, b))
        {
            score = Math.Max(baseRatio, Math.Max(partial, 100 * .95 * scale));
            return true;
        }
        if (!Sort(second, b)) return false;
        double sorted = Compare(a, b, ReadOnlySpan<Token>.Empty, first, second) * .95 * scale;
        double best = Math.Max(baseRatio, partial);
        if (sorted >= Math.Max(best, 100 * .95 * scale)) { score = sorted; return true; }
        // The sorted ranges are reused for set scoring, removing duplicates in
        // place. Culture-equivalent distinct tokens already took the fallback.
        first = first.Slice(0, Deduplicate(first, a));
        second = second.Slice(0, Deduplicate(second, b));
        if (!TryScorePrepared(a, b, first, second, sorted: true, out double set)) return false;
        score = Math.Max(best, Math.Max(sorted, set * .95 * scale));
        return true;
    }

    private static bool SameTokens(ReadOnlySpan<Token> first, ReadOnlySpan<char> a,
        ReadOnlySpan<Token> second, ReadOnlySpan<char> b)
    {
        if (first.IsEmpty || first.Length != second.Length) return false;
        uint matched = 0;
        foreach (Token token in first)
        {
            int j = 0;
            for (; j < second.Length; j++)
                if ((matched & (1u << j)) == 0 && token.Of(a).SequenceEqual(second[j].Of(b)))
                {
                    matched |= 1u << j;
                    break;
                }
            if (j == second.Length) return false;
        }
        return true;
    }

    private static int Deduplicate(Span<Token> tokens, ReadOnlySpan<char> source)
    {
        int count = 0;
        for (int i = 0; i < tokens.Length; i++)
            if (count == 0 || !tokens[count - 1].Of(source).SequenceEqual(tokens[i].Of(source)))
                tokens[count++] = tokens[i];
        return count;
    }

    private static int Unique(Span<Token> tokens, ReadOnlySpan<char> source)
    {
        int count = 0;
        foreach (Token token in tokens)
        {
            int j = 0;
            for (; j < count; j++) if (token.Of(source).SequenceEqual(tokens[j].Of(source))) break;
            if (j == count) tokens[count++] = token;
        }
        return count;
    }

    // With sorted, first and second were sorted successfully as a whole. A
    // successful insertion sort meets each token's rightmost culture-equal
    // predecessor and fails unless the two are ordinally equal, so equal-sorting
    // tokens are identical; the intersection and differences, subsequences of
    // the sorted lists, are then already sorted and would sort without a move
    // or a failure. Skipping that sort saves a culture comparison per token.
    private static bool TryScorePrepared(ReadOnlySpan<char> a, ReadOnlySpan<char> b,
        Span<Token> first, Span<Token> second, bool sorted, out double score)
    {
        score = 0;
        int count1 = first.Length, count2 = second.Length;
        if (count1 == 0 || count2 == 0) return true;
        Span<Token> common = stackalloc Token[16];
        Span<bool> matched = stackalloc bool[16];
        matched.Clear();
        int intersection = 0, difference1 = 0;
        for (int i = 0; i < count1; i++)
        {
            Token token = first[i];
            int found = -1;
            for (int j = 0; j < count2; j++)
                if (token.Of(a).SequenceEqual(second[j].Of(b))) { found = j; break; }
            if (found >= 0) { common[intersection++] = token; matched[found] = true; }
            else first[difference1++] = token;
        }
        int difference2 = 0;
        for (int i = 0; i < count2; i++)
            if (!matched[i]) second[difference2++] = second[i];
        if (intersection != 0 && (difference1 == 0 || difference2 == 0)) { score = 100; return true; }
        if (!sorted && (!Sort(common.Slice(0, intersection), a) || !Sort(first.Slice(0, difference1), a) ||
            !Sort(second.Slice(0, difference2), b))) return false;
        score = Compare(a, b, common.Slice(0, intersection), first.Slice(0, difference1), second.Slice(0, difference2));
        return true;
    }

    private static bool Split(ReadOnlySpan<char> text, Span<Token> tokens, out int count)
    {
        count = 0;
        int position = 0;
        while (position < text.Length)
        {
            while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
            int start = position;
            while (position < text.Length && !char.IsWhiteSpace(text[position])) position++;
            if (position == start) break;
            var token = new Token(start, position - start);
            if (count == tokens.Length) return false;
            tokens[count++] = token;
        }
        return true;
    }

    // Tokens sort by CurrentCulture, as FuzzySharp always did (string.CompareTo),
    // so scores keep their meaning for existing callers. This is the main reason
    // token-based scorers (TokenSort, TokenSet, WeightedRatio) are slower than
    // in RapidFuzz or Lodestar.Fuzzy, which sort ordinally: on .NET 5+ a
    // culture comparison goes through ICU and costs tens of nanoseconds even
    // for short ASCII words. Measured on 3–6-word phrases, sorting one phrase's
    // tokens took 335 ns by culture against 144 ns ordinally, and WeightedRatio
    // ran about 1.2–1.45x faster per pair with invariant globalization. An
    // ordinal sort would change scores (case, accents, culture-specific order
    // such as Danish "aa" or Hungarian digraphs), so it is a behavior change,
    // not an optimization; meanwhile the comparisons are kept to a minimum:
    // a held query is sorted once, and sorted lists are not sorted again.
    private static bool Sort(Span<Token> tokens, ReadOnlySpan<char> source)
    {
        var comparer = CultureInfo.CurrentCulture.CompareInfo;
        for (int i = 1; i < tokens.Length; i++)
        {
            Token value = tokens[i];
            int j = i - 1;
            while (j >= 0)
            {
                int order = comparer.Compare(tokens[j].Of(source), value.Of(source), CompareOptions.None);
                // Preserve the old unstable string sort for culture-equivalent,
                // ordinally different strings by falling back in this rare case.
                if (order == 0 && !tokens[j].Of(source).SequenceEqual(value.Of(source))) return false;
                if (order <= 0) break;
                tokens[j + 1] = tokens[j];
                j--;
            }
            tokens[j + 1] = value;
        }
        return true;
    }

    private static double Compare(ReadOnlySpan<char> a, ReadOnlySpan<char> b, ReadOnlySpan<Token> common,
        ReadOnlySpan<Token> first, ReadOnlySpan<Token> second)
    {
        Span<char> buffer = stackalloc char[a.Length + b.Length];
        int length1 = Join(buffer, a, common, a, first);
        int length2 = Join(buffer.Slice(length1), a, common, b, second);
        int prefix = 0;
        foreach (Token token in common) prefix += token.Length + 1;
        if (prefix != 0) prefix--;
        double ratio = length1 == 0 || length2 == 0 ? 0 :
            100 * Indel.NormalizedSimilarityChar(buffer.Slice(0, length1), buffer.Slice(length1, length2));
        return Math.Max(ratio, Math.Max(TokenSetScorerHelpers.PrefixRatio(prefix, length1),
            TokenSetScorerHelpers.PrefixRatio(prefix, length2)));
    }

    private static int Join(Span<char> output, ReadOnlySpan<char> commonSource, ReadOnlySpan<Token> common,
        ReadOnlySpan<char> differentSource, ReadOnlySpan<Token> different)
    {
        int length = 0;
        foreach (Token token in common)
        {
            if (length != 0) output[length++] = ' ';
            token.Of(commonSource).CopyTo(output.Slice(length));
            length += token.Length;
        }
        foreach (Token token in different)
        {
            if (length != 0) output[length++] = ' ';
            token.Of(differentSource).CopyTo(output.Slice(length));
            length += token.Length;
        }
        return length;
    }
}
#endif

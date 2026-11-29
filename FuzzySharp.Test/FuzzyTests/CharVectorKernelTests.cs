using System;
using System.Linq;
using Raffinert.FuzzySharp.Utils;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

// The char pattern vector has a direct LCS kernel (one, two and N words) and a
// per-thread fixed table that is returned clean by clearing populated entries.
public class CharVectorKernelTests
{
    private static readonly string[] Alphabets =
    {
        "abcdefgh",
        "\0aéÿ",              // NUL and Latin-1 upper half
        "abґє漢字éΩ",              // mixed BMP
        "😀😁x" // surrogate units
    };

    [Theory]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(192)]
    [InlineData(257)]
    [InlineData(4096)]
    [InlineData(4097)] // above the per-thread cache: pooled table and pooled row state
    public void SimilarityMatchesDynamicProgramming(int length)
    {
        var random = new Random(4241 + length);
        foreach (string alphabet in Alphabets)
        {
            string pattern = RandomText(random, alphabet, length);
            int textLength = length > 1000 ? 300 : length * 2 + 5;
            string text = RandomText(random, alphabet + "zZ", textLength);
            int expected = ReferenceLcs(pattern, text);

            Assert.Equal(expected, LongestCommonSubsequence.Similarity(pattern.AsSpan(), text.AsSpan()));
            using var vector = PatternMatchVector.Create(pattern.AsSpan());
            Assert.Equal(expected, LongestCommonSubsequence.BlockSimilarity(vector, text.AsSpan()));
        }
    }

    // The char Levenshtein kernel (one word and N words) against the DP, and the
    // generic path through int elements, which keeps its own branch-free score.
    [Theory]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(192)]
    [InlineData(257)]
    [InlineData(4096)]
    [InlineData(4097)] // above the per-thread cache: pooled table and pooled row state
    public void LevenshteinMatchesDynamicProgramming(int length)
    {
        var random = new Random(9173 + length);
        foreach (string alphabet in Alphabets)
        {
            string pattern = RandomText(random, alphabet, length);
            int longer = length > 1000 ? 300 : length * 2 + 5;
            foreach (string text in new[]
                     {
                         "", pattern, RandomText(random, alphabet + "zZ", Math.Max(1, length / 3)),
                         RandomText(random, alphabet + "zZ", length), RandomText(random, alphabet + "zZ", longer)
                     })
            {
                int expected = ReferenceLevenshtein(pattern, text);
                using (var instance = new Levenshtein(pattern))
                    Assert.Equal(expected, instance.DistanceFrom(text));
                Assert.Equal(expected, Levenshtein.Distance(pattern, text));
                Assert.Equal(expected, Levenshtein.Distance<int>(
                    pattern.Select(c => (int)c).ToArray(), text.Select(c => (int)c).ToArray()));
            }
        }
    }

    // The static API keeps patterns up to 128 units on the stack: ASCII patterns
    // in one or two words, other patterns in one word, and longer non-ASCII
    // patterns fall back to the vector. Texts mix in symbols the table lacks.
    [Theory]
    [InlineData("abcdefgh", "zé€😀")]
    [InlineData("abcdefgh", "\u007f\u0080")]
    [InlineData("aé€", "bÿ")]
    public void StaticShortPatternsMatchDynamicProgramming(string patternAlphabet, string extraTextSymbols)
    {
        var random = new Random(611);
        foreach (int length in new[] { 1, 5, 63, 64, 65, 100, 127, 128, 129 })
        {
            string pattern = RandomText(random, patternAlphabet, length);
            string text = RandomText(random, patternAlphabet + extraTextSymbols, length + random.Next(1, 200));
            // The shorter input becomes the pattern; affix trimming is avoided
            // by distinct first and last symbols.
            pattern = "#" + pattern + "#";
            text = "$" + text + "$";
            int expected = ReferenceLevenshtein(pattern, text);
            Assert.Equal(expected, Levenshtein.Distance(pattern, text));
            Assert.Equal(expected, Levenshtein.Distance(text, pattern));
        }
    }

    // Above 128 units (64 non-ASCII) the static API reuses one vector per
    // thread; no state may leak from one call into the next.
    [Fact]
    public void StaticLongPatternsReuseAVectorWithoutLeakingState()
    {
        var random = new Random(733);
        var shapes = new[]
        {
            (Alphabet: "abΩ漢😀", Length: 200), (Alphabet: "abcdefgh", Length: 200), (Alphabet: "abcdefgh", Length: 5000),
            (Alphabet: "aé€", Length: 130), (Alphabet: "xyz", Length: 300), (Alphabet: "абвгґд", Length: 65),
            (Alphabet: "abcdefgh", Length: 129)
        };
        for (int round = 0; round < 2; round++)
        foreach (var (alphabet, length) in shapes)
        {
            string pattern = "#" + RandomText(random, alphabet, length) + "#";
            string text = "$" + RandomText(random, alphabet + "abcz", length + 40) + "$";
            int expected = ReferenceLevenshtein(pattern, text);
            Assert.Equal(expected, Levenshtein.Distance(pattern, text));
            // A pattern vector built meanwhile sees a clean table of its own.
            using var instance = new Levenshtein(pattern);
            Assert.Equal(expected, instance.DistanceFrom(text));
        }
    }

    // A cached one-off vector must not root the arrays it returned to the pools:
    // a pooled table for a huge pattern would otherwise outlive the pool's own
    // trimming on every thread that ever saw one.
    [Fact]
    public void CachedOneOffVectorsHoldNoArrays()
    {
        string asciiPattern = new string('a', 300_000);
        string unicodePattern = new string(Enumerable.Range(0, 5_000).Select(i => (char)(0x0400 + i % 200)).ToArray());
        Assert.Equal(1, LongestCommonSubsequence.Similarity(asciiPattern.AsSpan(), "a".AsSpan()));
        Assert.Equal(unicodePattern.Length - 1, Levenshtein.Distance(unicodePattern, "Ѐ"));
        Fuzz.PartialRatio(unicodePattern, unicodePattern.Substring(1) + "x");

        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var instanceFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        int cached = 0;
        foreach (string slot in new[] { "t_oneOff0", "t_oneOff1" })
        {
            object vector = typeof(PatternMatchVectorChar).GetField(slot, flags).GetValue(null);
            if (vector == null) continue;
            cached++;
            foreach (string field in new[] { "_fixedData", "_buffer", "_slots" })
                Assert.Null(typeof(PatternMatchVectorChar).GetField(field, instanceFlags).GetValue(vector));
        }
        Assert.True(cached > 0);
    }

#if NET8_0_OR_GREATER
    // Both per-thread table slots must grow: after small pairs fill them, two
    // large vectors at once (as partial ratio holds) still reuse their tables.
    [Fact]
    public void ThreadTableSlotsKeepTheTwoLargestTables()
    {
        string small = new string('a', 100), large = new string('b', 1024);
        using (PatternMatchVector.Create(small.AsSpan()))
        using (PatternMatchVector.Create(small.AsSpan())) { }
        void TwoLarge()
        {
            using (PatternMatchVector.Create(large.AsSpan()))
            using (PatternMatchVector.Create(large.AsSpan())) { }
        }
        TwoLarge();
        // Two vector objects, not two 33 KB tables.
        long allocated = MinAllocatedBytes(TwoLarge);
        Assert.True(allocated < 1024, $"allocated {allocated} B");
        // Equal-length partial ratio holds a forward and a reversed vector.
        string first = "x" + large.Substring(1), second = large.Substring(0, 1023) + "y";
        Fuzz.PartialRatio(first, second);
        Assert.Equal(0, MinAllocatedBytes(() => Fuzz.PartialRatio(first, second)));
    }

    [Theory]
    [InlineData("abcdefgh", 1000)]
    [InlineData("abΩ漢", 300)]
    public void StaticLongPatternsAllocateNothing(string alphabet, int length)
    {
        var random = new Random(length);
        string a = RandomText(random, alphabet, length), b = RandomText(random, alphabet, length + 7);
        // Other one-call APIs on long char inputs share the per-thread vectors.
        void All()
        {
            Levenshtein.Distance(a, b);
            Fuzz.Ratio(a, b);
            Fuzz.PartialRatio(a, b);
            Indel.Distance(a.AsSpan(), b.AsSpan());
            LongestCommonSubsequence.Similarity(a.AsSpan(), b.AsSpan());
        }
        for (int i = 0; i < 16; i++) All();
        Assert.Equal(0, MinAllocatedBytes(() => { for (int i = 0; i < 16; i++) All(); }));
    }

    // The least allocated by one of several runs: a one-time allocation by the
    // runtime (a pool trimmed after a GC, a tier-up) must not fail the test,
    // while a per-call allocation shows in every run.
    private static long MinAllocatedBytes(Action action, int samples = 8)
    {
        long least = long.MaxValue;
        for (int sample = 0; sample < samples; sample++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            action();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - start);
        }
        return least;
    }
#endif

    [Fact]
    public void ThreadCachedTablesAreReturnedClean()
    {
        // Populate many Latin-1 symbols, then check a vector with other symbols
        // and other block counts sees none of them.
        string wide = new string(Enumerable.Range(0, 256).Select(i => (char)i).ToArray());
        for (int round = 0; round < 3; round++)
        {
            using (var first = PatternMatchVector.Create(wide.AsSpan())) { }
            using (var nested1 = PatternMatchVector.Create((wide + wide).AsSpan()))
            using (var nested2 = PatternMatchVector.Create(wide.AsSpan(0, 130)))
            using (var nested3 = PatternMatchVector.Create(wide.AsSpan(0, 70)))
            {
                Assert.True(nested3.ContainsKey((char)69));
                Assert.False(nested3.ContainsKey((char)70));
            }

            foreach (int length in new[] { 1, 64, 65, 128, 200, 1024 })
            {
                string pattern = new string('Ω', length);
                using var vector = PatternMatchVector.Create(pattern.AsSpan());
                for (int symbol = 0; symbol < 256; symbol++)
                {
                    Assert.False(vector.ContainsKey((char)symbol));
                    Assert.True(vector.GetOrZero((char)symbol).ToArray().All(word => word == 0));
                }
                Assert.Equal(0, LongestCommonSubsequence.BlockSimilarity(vector, wide.AsSpan()));
                Assert.Equal(length, LongestCommonSubsequence.BlockSimilarity(vector, pattern.AsSpan()));
            }
        }
    }

    [Fact]
    public void DoubleDisposeDoesNotShareATable()
    {
        var vector = PatternMatchVector.Create("abc".PadRight(100, 'x').AsSpan());
        vector.Dispose();
        vector.Dispose();

        using var first = PatternMatchVector.Create(new string('a', 100).AsSpan());
        using var second = PatternMatchVector.Create(new string('b', 100).AsSpan());
        Assert.True(first.ContainsKey('a'));
        Assert.False(first.ContainsKey('b'));
        Assert.True(second.ContainsKey('b'));
        Assert.False(second.ContainsKey('a'));
        Assert.Throws<ObjectDisposedException>(() => vector.ContainsKey('a'));
        Assert.Throws<ObjectDisposedException>(() => LongestCommonSubsequence.BlockSimilarity(vector, "a".AsSpan()));
    }

    [Fact]
    public void ReversedVectorsStayIndependentOfCachedTables()
    {
        var random = new Random(77);
        for (int sample = 0; sample < 6; sample++)
        {
            string pattern = RandomText(random, "abcdeΩ", 65 + sample * 23);
            string text = RandomText(random, "abcdeΩz", pattern.Length * 3);
            double expected = ReferencePartial(pattern, text);
            Assert.Equal(expected, Fuzz.PartialRatio(pattern, text), 12);
            Assert.Equal(expected, Fuzz.PartialRatio(text, pattern), 12);
        }
    }

    // Non-Latin-1 symbols use an open-addressed table that grows at half load;
    // the mask buffer grows independently. Strides spread keys across scripts.
    [Theory]
    [InlineData(1, 1)]
    [InlineData(31, 7)]
    [InlineData(32, 7)]
    [InlineData(33, 7)]
    [InlineData(100, 64)]   // stride equal to the initial table size
    [InlineData(2000, 13)]
    [InlineData(5000, 1)]
    public void NonLatinIndexTableMatchesDynamicProgramming(int distinct, int stride)
    {
        var random = new Random(distinct * 31 + stride);
        var symbols = Enumerable.Range(0, distinct).Select(i => (char)(0x0100 + i * stride)).ToArray();
        var absent = Enumerable.Range(0, 50).Select(i => (char)(0x0100 + (distinct + i) * stride + stride / 2 + 1)).ToArray();
        // The whole pattern goes into the vector, so the index really grows to
        // `distinct` keys (5,000 needs eight doublings of the 64-slot table).
        string pattern = new string(symbols.OrderBy(_ => random.Next()).ToArray());
        Assert.Equal(distinct, pattern.Distinct().Count());
        Assert.DoesNotContain(pattern, symbol => absent.Contains(symbol));
        string text = new string(Enumerable.Range(0, 400)
            .Select(_ => random.Next(4) == 0 ? absent[random.Next(absent.Length)] : pattern[random.Next(pattern.Length)])
            .ToArray());

        using var vector = PatternMatchVector.Create(pattern.AsSpan());
        Assert.Equal(ReferenceLcs(pattern, text), LongestCommonSubsequence.BlockSimilarity(vector, text.AsSpan()));
        foreach (char symbol in pattern)
            Assert.True(vector.ContainsKey(symbol));
        foreach (char symbol in absent)
            Assert.False(vector.ContainsKey(symbol));
        Assert.Equal(ReferenceLcs(pattern, text), LongestCommonSubsequence.Similarity(pattern.AsSpan(), text.AsSpan()));
        using var levenshtein = new Levenshtein(pattern);
        Assert.Equal(ReferenceLevenshtein(pattern, text), levenshtein.DistanceFrom(text));
    }

    // At reinterprets elements as char; any other element type must throw
    // instead of reading memory as the wrong type.
    [Fact]
    public void ElementReinterpretationRejectsNonCharSpans()
    {
        Assert.Equal('b', PatternMatchVectorChar.At<char>("ab".AsSpan(), 1));
        Assert.Throws<InvalidOperationException>(() => PatternMatchVectorChar.At<byte>(new byte[] { 1, 2 }, 1));
        Assert.Throws<InvalidOperationException>(() => PatternMatchVectorChar.At<int>(new[] { 1 }, 0));
        Assert.Throws<InvalidOperationException>(() => PatternMatchVectorChar.At<string>(new[] { "a" }, 0));
    }

    [Theory]
    [InlineData(typeof(Raffinert.FuzzySharp.SimilarityRatio.Strategy.SingleWordCharPartialRatio), "Calculate")]
    [InlineData(typeof(Raffinert.FuzzySharp.SimilarityRatio.Strategy.SingleWordCharPartialRatio), "EqualUnicode")]
    [InlineData(typeof(SingleWordCharPattern), "SimilarityUnicode")]
    public void ShortScorerStackBuffersSkipZeroInit(Type type, string method)
    {
        var info = type.GetMethod(method, System.Reflection.BindingFlags.Static
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        Assert.NotNull(info);
        Assert.False(info.GetMethodBody().InitLocals);
    }

    private static string RandomText(Random random, string alphabet, int length) =>
        new string(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());

    private static int ReferenceLcs(string a, string b)
    {
        var row = new int[b.Length + 1];
        foreach (char x in a)
        {
            int diagonal = 0;
            for (int j = 0; j < b.Length; j++)
            {
                int above = row[j + 1];
                row[j + 1] = x == b[j] ? diagonal + 1 : Math.Max(above, row[j]);
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    private static int ReferenceLevenshtein(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        foreach (char x in a)
        {
            int diagonal = row[0]++;
            for (int j = 0; j < b.Length; j++)
            {
                int above = row[j + 1];
                row[j + 1] = Math.Min(Math.Min(above, row[j]) + 1, diagonal + (x == b[j] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    private static double Ratio(string a, string b)
    {
        int total = a.Length + b.Length;
        return 100 * (1.0 - (total - 2 * ReferenceLcs(a, b)) / (double)total);
    }

    // Exhaustive partial ratio for a shorter pattern: every window and edge.
    private static double ReferencePartial(string pattern, string text)
    {
        double best = 0;
        for (int i = 0; i + pattern.Length <= text.Length; i++)
            best = Math.Max(best, Ratio(pattern, text.Substring(i, pattern.Length)));
        for (int length = 1; length < pattern.Length; length++)
        {
            best = Math.Max(best, Ratio(pattern, text.Substring(0, length)));
            best = Math.Max(best, Ratio(pattern, text.Substring(text.Length - length)));
        }
        return best;
    }
}

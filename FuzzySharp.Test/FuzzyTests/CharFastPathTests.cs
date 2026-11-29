using System;
using System.Linq;
using Raffinert.FuzzySharp.SimilarityRatio.Strategy.Generic;
using Raffinert.FuzzySharp.Utils;
using Xunit;

namespace Raffinert.FuzzySharp.Test.FuzzyTests;

public class CharFastPathTests
{
    [Theory]
    [InlineData(null, null, 100)]
    [InlineData(null, "", 100)]
    [InlineData(null, "abc", 0)]
    [InlineData("abc", null, 0)]
    public void NullPartialInputsRetainEmptySpanSemantics(string a, string b, double expected)
    {
        Assert.Equal(expected, Fuzz.PartialRatio(a, b));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(64)]
    public void ShortStringsMatchIndependentLcsAndGenericPartial(int length)
    {
        var random = new Random(4100 + length);
        foreach (string alphabet in new[] { "abcd\0", "abc\0\u00ff", "абвґ\u0100\uffff", "a漢Ω\ud83d\ude42" })
        for (int sample = 0; sample < 60; sample++)
        {
            string Text(int count) => new string(Enumerable.Range(0, count)
                .Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            string a = Text(length), b = Text(sample % 2 == 0 ? length : length * 3 + 7);
            int lcs = Lcs(a, b);
            double expected = 100 * (1 - (a.Length + b.Length - 2 * lcs) / (double)(a.Length + b.Length));
            Assert.Equal(expected, Fuzz.Ratio(a, b));
            Assert.Equal(expected, Fuzz.Ratio(b, a));
            double partial = PartialRatioStrategy<char>.Calculate(a.AsSpan(), b.AsSpan());
            Assert.Equal(partial, Fuzz.PartialRatio(a, b));
            Assert.Equal(partial, Fuzz.PartialRatio(b, a));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(127)]
    public void UnicodeHashCollisionsAndHighestBitMatchDynamicProgramming(int bucket)
    {
        var keys = Enumerable.Range(256, 65536 - 256).Select(i => (char)i)
            .Where(c => unchecked((uint)c * 0x9E3779B9u) >> 25 == bucket).Take(64).ToArray();
        string patternText = new string(keys), text = new string(keys.Reverse().ToArray());
        Span<ulong> masks = stackalloc ulong[256];
        Span<char> storage = stackalloc char[128];
        var pattern = new SingleWordCharPattern(patternText.AsSpan(), masks, storage);
        Assert.Equal(1, pattern.Lcs(text.AsSpan()));
        Assert.Equal(1UL << 63, pattern.Mask(keys[63]));
        Assert.Equal(0UL, pattern.Mask('\0'));
        Assert.Equal(Lcs(patternText, text), pattern.Lcs(text.AsSpan()));
        Assert.Equal(100 * (1 - 126 / 128.0), Fuzz.Ratio(patternText, text));
        Assert.Equal(PartialRatioStrategy<char>.Calculate(patternText.AsSpan(), text.AsSpan()),
            Fuzz.PartialRatio(patternText, text));
    }

    [Theory]
    [InlineData(33)]
    [InlineData(1024)]
    public void SingleWordSearchFindsDistantInteriorWindows(int firstSymbol)
    {
        string needle = new string(Enumerable.Range(firstSymbol, 64).Select(i => (char)i).ToArray());
        string near = needle.Substring(0, 32) + "\uffff" + needle.Substring(33);
        foreach (string window in new[] { needle, near })
        {
            string text = new string('\0', 5000) + window + new string('\0', 5000);
            double expected = window == needle ? 100 : 100 * (1 - 2 / 128.0);
            Assert.Equal(expected, Fuzz.PartialRatio(needle, text));
            Assert.Equal(expected, Fuzz.PartialRatio(text, needle));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(65)]
    public void EmptyAndDisjointInputsKeepScoresAndAlignment(int length)
    {
        string a = new string('я', length), b = new string('!', 3 * length + 7);
        Assert.Equal(0, Fuzz.Ratio(a, b));
        Assert.Equal(0, Fuzz.PartialRatio(a, b));
        var alignment = PartialRatioStrategy<char>.PartialRatioAlignment(a.AsSpan(), b.AsSpan());
        Assert.Equal(0, alignment.Score);
        Assert.Equal(0, alignment.DestStart);
        Assert.Equal(length, alignment.DestEnd);
    }

#if NET8_0_OR_GREATER
    // A long text whose first window matches must not rent per-window queue
    // space: only the scores buffer (windowCount ints) and a small queue.
    [Fact]
    public void LongTextWithImmediateMatchRentsOnlyTheScoresBuffer()
    {
        string pattern = new string(Enumerable.Range(0, 65).Select(i => (char)('a' + i % 26)).ToArray());
        string text = pattern + new string('!', 1_000_000);
        long start = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(100, Fuzz.PartialRatio(pattern, text));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        // A cold pool allocates the 4 MB scores bucket; five times windowCount
        // ints would instead land in the 32 MB bucket.
        Assert.InRange(allocated, 0, 5_000_000);
    }

    [Theory]
    [InlineData("the quick brown fox jumps over the lazy dog", "the lazy dog jumps over the quick brown fox")]
    [InlineData("абвгґдеєжзиіїйклм", "млкйїіизжєедґгвба")]
    public void EqualLengthShortScoringNeedsNoManagedStorage(string a, string b)
    {
        for (int i = 0; i < 256; i++) { Fuzz.Ratio(a, b); Fuzz.PartialRatio(a, b); }
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 128; i++) { Fuzz.Ratio(a, b); Fuzz.PartialRatio(a, b); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
    }
#endif

    private static int Lcs(string a, string b)
    {
        var row = new int[a.Length + 1];
        foreach (char y in b)
        {
            int diagonal = 0;
            for (int i = 1; i <= a.Length; i++)
            {
                int old = row[i];
                row[i] = a[i - 1] == y ? diagonal + 1 : Math.Max(row[i], row[i - 1]);
                diagonal = old;
            }
        }
        return row[a.Length];
    }
}

using BenchmarkDotNet.Attributes;
using System.Numerics;

namespace Raffinert.FuzzySharp.Benchmarks;

// Benchmark-only experiment. The four kernels receive the same precomputed
// masks. No changes to library dispatch, cutoff paths, API or package version.
[MemoryDiagnoser]
[DisassemblyDiagnoser(maxDepth: 1)]
public class MyersKernelExperimentBenchmarks
{
    [Params(16, 64, 65, 128, 129, 257, 512, 1025)]
    public int Length { get; set; }

    [Params("random", "similar", "repeated")]
    public string Scenario { get; set; } = "";

    private ulong[] _masks = [];
    private byte[] _text = [];
    private string _patternString = "", _textString = "";

    [GlobalSetup]
    public void Setup()
    {
        var rng = new Random(7919 + Length);
        var pattern = new byte[Length];
        _text = new byte[Length];
        for (int i = 0; i < Length; i++)
        {
            pattern[i] = Scenario == "repeated" ? (byte)1 : (byte)rng.Next(16);
            _text[i] = Scenario switch
            {
                "similar" => i % 17 == 0 ? (byte)((pattern[i] + 1) % 16) : pattern[i],
                "repeated" => i % 17 == 0 ? (byte)2 : (byte)1,
                _ => (byte)rng.Next(16)
            };
        }
        int words = (Length + 63) >> 6;
        _masks = new ulong[16 * words];
        for (int i = 0; i < Length; i++)
            _masks[pattern[i] * words + (i >> 6)] |= 1UL << (i & 63);
        _patternString = new string(Array.ConvertAll(pattern, x => (char)('a' + x)));
        _textString = new string(Array.ConvertAll(_text, x => (char)('a' + x)));

        int expected = Reference(pattern, _text);
        if (Baseline() != expected || FinalPopCount() != expected ||
            NoArithmeticCarry() != expected || Both() != expected ||
            PublicRaffinert() != expected || PublicLodestar() != expected)
            throw new InvalidOperationException("Levenshtein distance mismatch.");
    }

    [Benchmark(Baseline = true)] public int Baseline() => CurrentKernel(_masks, _text, Length);
    [Benchmark] public int FinalPopCount() => FinalKernel(_masks, _text, Length);
    [Benchmark] public int NoArithmeticCarry() => BlockedKernel(_masks, _text, Length);
    [Benchmark] public int Both() => BlockedFinalKernel(_masks, _text, Length);

    // Separate end-to-end reference methods: include trimming and mask creation.
    // Do not compare their ratios with the precomputed kernel measurements.
    [Benchmark] public int PublicRaffinert() => Levenshtein.Distance(_patternString, _textString);
    [Benchmark] public int PublicLodestar() => global::Lodestar.Text.Distances.Levenshtein.Distance(_patternString.AsSpan(), _textString.AsSpan());

    private static int Reference(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var row = new int[a.Length + 1];
        for (int i = 0; i < row.Length; i++) row[i] = i;
        for (int j = 1; j <= b.Length; j++)
        {
            int diagonal = row[0];
            row[0] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int old = row[i];
                row[i] = Math.Min(diagonal + (a[i - 1] == b[j - 1] ? 0 : 1),
                    1 + Math.Min(row[i - 1], old));
                diagonal = old;
            }
        }
        return row[a.Length];
    }

    private static ulong TailMask(int m) =>
        (m & 63) == 0 ? ulong.MaxValue : (1UL << (m & 63)) - 1;

    private static int CurrentKernel(ReadOnlySpan<ulong> masks, ReadOnlySpan<byte> text, int m)
    {
        int words = (m + 63) >> 6;
        int shift = (m - 1) & 63;
        ulong tail = TailMask(m);
        Span<ulong> vp = stackalloc ulong[words];
        Span<ulong> vn = stackalloc ulong[words];
        vp.Fill(ulong.MaxValue);
        vp[words - 1] = tail;
        vn.Clear();
        int distance = m;
        foreach (byte symbol in text)
        {
            var pm = masks.Slice(symbol * words, words);
            ulong hpIn = 1, hnIn = 0, hp = 0, hn = 0, hpLast = 0, hnLast = 0;
            ulong carry = 0;
            for (int b = 0; b < words; b++)
            {
                ulong p = vp[b], v = vn[b], eq = pm[b];
                ulong xv = eq | v;
                ulong u = xv & p;
                ulong sum = unchecked(p + u + carry);
                carry = (u | (p & ~sum)) >> 63;
                ulong xh = (sum ^ p) | xv;
                hp = v | ~(xh | p);
                hn = xh & p;
                hpLast = hp;
                hnLast = hn;
                ulong hpOut = hp >> 63, hnOut = hn >> 63;
                hp = (hp << 1) | hpIn;
                hn = (hn << 1) | hnIn;
                vp[b] = hn | ~(xh | hp);
                vn[b] = hp & xh;
                hpIn = hpOut;
                hnIn = hnOut;
            }
            distance += (int)((hpLast >> shift) & 1) - (int)((hnLast >> shift) & 1);
        }
        return distance;
    }

    private static int FinalKernel(ReadOnlySpan<ulong> masks, ReadOnlySpan<byte> text, int m)
    {
        int words = (m + 63) >> 6;
        int shift = (m - 1) & 63;
        ulong tail = TailMask(m);
        Span<ulong> vp = stackalloc ulong[words];
        Span<ulong> vn = stackalloc ulong[words];
        vp.Fill(ulong.MaxValue);
        vp[words - 1] = tail;
        vn.Clear();
        foreach (byte symbol in text)
        {
            var pm = masks.Slice(symbol * words, words);
            ulong hpIn = 1, hnIn = 0, hp = 0, hn = 0;
            ulong carry = 0;
            for (int b = 0; b < words; b++)
            {
                ulong p = vp[b], v = vn[b], eq = pm[b];
                ulong xv = eq | v;
                ulong u = xv & p;
                ulong sum = unchecked(p + u + carry);
                carry = (u | (p & ~sum)) >> 63;
                ulong xh = (sum ^ p) | xv;
                hp = v | ~(xh | p);
                hn = xh & p;
                ulong hpOut = hp >> 63, hnOut = hn >> 63;
                hp = (hp << 1) | hpIn;
                hn = (hn << 1) | hnIn;
                vp[b] = hn | ~(xh | hp);
                vn[b] = hp & xh;
                hpIn = hpOut;
                hnIn = hnOut;
            }
        }
        int distance = text.Length;
        for (int b = 0; b < words; b++)
        {
            ulong mask = b == words - 1 ? tail : ulong.MaxValue;
            distance += BitOperations.PopCount(vp[b] & mask) -
                        BitOperations.PopCount(vn[b] & mask);
        }
        return distance;
    }

    private static int BlockedKernel(ReadOnlySpan<ulong> masks, ReadOnlySpan<byte> text, int m)
    {
        int words = (m + 63) >> 6;
        int shift = (m - 1) & 63;
        ulong tail = TailMask(m);
        Span<ulong> vp = stackalloc ulong[words];
        Span<ulong> vn = stackalloc ulong[words];
        vp.Fill(ulong.MaxValue);
        vp[words - 1] = tail;
        vn.Clear();
        int distance = m;
        foreach (byte symbol in text)
        {
            var pm = masks.Slice(symbol * words, words);
            ulong hpIn = 1, hnIn = 0, hp = 0, hn = 0, hpLast = 0, hnLast = 0;
            for (int b = 0; b < words; b++)
            {
                ulong p = vp[b], v = vn[b], eq = pm[b];
                ulong xv = eq | v;
                eq |= hnIn;
                ulong xh = unchecked((((eq & p) + p) ^ p) | eq);
                hp = v | ~(xh | p);
                hn = xh & p;
                hpLast = hp;
                hnLast = hn;
                ulong hpOut = hp >> 63, hnOut = hn >> 63;
                hp = (hp << 1) | hpIn;
                hn = (hn << 1) | hnIn;
                vp[b] = hn | ~(xv | hp);
                vn[b] = hp & xv;
                hpIn = hpOut;
                hnIn = hnOut;
            }
            distance += (int)((hpLast >> shift) & 1) - (int)((hnLast >> shift) & 1);
        }
        return distance;
    }

    private static int BlockedFinalKernel(ReadOnlySpan<ulong> masks, ReadOnlySpan<byte> text, int m)
    {
        int words = (m + 63) >> 6;
        int shift = (m - 1) & 63;
        ulong tail = TailMask(m);
        Span<ulong> vp = stackalloc ulong[words];
        Span<ulong> vn = stackalloc ulong[words];
        vp.Fill(ulong.MaxValue);
        vp[words - 1] = tail;
        vn.Clear();
        foreach (byte symbol in text)
        {
            var pm = masks.Slice(symbol * words, words);
            ulong hpIn = 1, hnIn = 0, hp = 0, hn = 0;
            for (int b = 0; b < words; b++)
            {
                ulong p = vp[b], v = vn[b], eq = pm[b];
                ulong xv = eq | v;
                eq |= hnIn;
                ulong xh = unchecked((((eq & p) + p) ^ p) | eq);
                hp = v | ~(xh | p);
                hn = xh & p;
                ulong hpOut = hp >> 63, hnOut = hn >> 63;
                hp = (hp << 1) | hpIn;
                hn = (hn << 1) | hnIn;
                vp[b] = hn | ~(xv | hp);
                vn[b] = hp & xv;
                hpIn = hpOut;
                hnIn = hnOut;
            }
        }
        int distance = text.Length;
        for (int b = 0; b < words; b++)
        {
            ulong mask = b == words - 1 ? tail : ulong.MaxValue;
            distance += BitOperations.PopCount(vp[b] & mask) -
                        BitOperations.PopCount(vn[b] & mask);
        }
        return distance;
    }

}

using System;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace Raffinert.FuzzySharp.Utils;

public interface IPatternMatchVector<in TKey> : IDisposable where TKey : notnull, IEquatable<TKey>
{
    int Length { get; }
    int Blocks { get; }
    ReadOnlySpan<ulong> GetOrZero(TKey key);

    bool ContainsKey(TKey key);
}

internal interface IPatternMatchVectorImpl<TKey> : IPatternMatchVector<TKey> where TKey : IEquatable<TKey>
{
    bool TryGetMask(TKey key, out ReadOnlySpan<ulong> mask);
    void Populate(ReadOnlySpan<TKey> source);
    void PopulateReversed(ReadOnlySpan<TKey> source);
    void ReverseSingleWord();
}

public sealed class PatternMatchVector
{
    public static IPatternMatchVector<T> Create<T>(ReadOnlySpan<T> source) where T : notnull, IEquatable<T>
    {
        var pmv = CreateEmpty<T>(source.Length);
        pmv.Populate(source);
        return pmv;
    }

    internal static IPatternMatchVector<T> CreateReversed<T>(ReadOnlySpan<T> source) where T : notnull, IEquatable<T>
    {
        var pmv = CreateEmpty<T>(source.Length);
        pmv.PopulateReversed(source);
        return pmv;
    }

    /// <summary>
    /// A vector for one call. For char a per-thread instance is reused, so the
    /// call allocates nothing; dispose the result to give it back.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static OneOffPatternMatchVector<T> CreateOneOff<T>(ReadOnlySpan<T> source, bool reversed = false)
        where T : notnull, IEquatable<T>
    {
        if (typeof(T) != typeof(char))
            return new OneOffPatternMatchVector<T>(reversed ? CreateReversed(source) : Create(source));

        var vector = (IPatternMatchVectorImpl<T>)(object)PatternMatchVectorChar.RentOneOff(source.Length);
        if (reversed) vector.PopulateReversed(source);
        else vector.Populate(source);
        return new OneOffPatternMatchVector<T>(vector);
    }
    internal static void ReverseSingleWord<T>(IPatternMatchVector<T> vector) where T : notnull, IEquatable<T>
    {
        if (vector.Blocks != 1)
            throw new ArgumentException("Requires a single-word pattern vector", nameof(vector));
        ((IPatternMatchVectorImpl<T>)vector).ReverseSingleWord();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static IPatternMatchVectorImpl<T> CreateEmpty<T>(int length) where T : notnull, IEquatable<T>
    {
        var blocks = (length + 63) >> 6;
        return typeof(T) == typeof(char)
            ? (IPatternMatchVectorImpl<T>)(object)new PatternMatchVectorChar(length, PatternMatchVectorChar.EstimatedNonLatinSymbols(length), blocks: blocks)
            : new PatternMatchVector<T>(length, 64, blocks);
    }
}

internal sealed class PatternMatchVector<T> : IPatternMatchVectorImpl<T> where T : notnull, IEquatable<T>
{
    private readonly ArrayPool<ulong> _pool;
    private readonly DictionarySlimPooled<T, int> _indexMap;
    private ulong[] _buffer;
    private int _capacity;
    private int _next;
    private readonly ulong[] _zeroMask;
    private bool _disposed;

    public PatternMatchVector(int length, int estimatedCharCount, int blocks, ArrayPool<ulong> pool = null)
    {
        Length = length;
        _pool = pool ?? ArrayPool<ulong>.Shared;
        Blocks = blocks;
        _capacity = estimatedCharCount;
        _buffer = _pool.Rent(_capacity * Blocks);
        _zeroMask = _pool.Rent(Blocks);
        Array.Clear(_zeroMask, 0, Blocks);
        _indexMap = new DictionarySlimPooled<T, int>(estimatedCharCount);
        _next = 0;
    }

    public int Length { get; }
    public int Blocks { get; }

    public void Populate(ReadOnlySpan<T> source)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVector<T>));

        for (var position = 0; position < source.Length; position++)
        {
            AddBit(source[position], position);
        }
    }

    public void PopulateReversed(ReadOnlySpan<T> source)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVector<T>));

        for (var position = 0; position < source.Length; position++)
            AddBit(source[source.Length - position - 1], position);
    }

    public void ReverseSingleWord()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVector<T>));

        for (int i = 0; i < _next; i++)
            _buffer[i] = Polyfill.ReverseBits(_buffer[i]) >> (64 - Length);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddBit(T key, int position)
    {
        ref var index = ref _indexMap.GetOrAddValueRef(key);

        if (index == 0)
        {
            if (_next >= _capacity)
            {
                GrowBuffer();
            }

            index = ++_next;

            Array.Clear(_buffer, (index - 1) * Blocks, Blocks);
        }

        int block = position >> 6;
        int offset = position & 63;

        _buffer[(index - 1) * Blocks + block] |= 1UL << offset;
    }

    private void GrowBuffer()
    {
        int newCapacity = _capacity * 2;
        ulong[] newBuffer = _pool.Rent(newCapacity * Blocks);

        // Copy existing masks
        Array.Copy(_buffer, 0, newBuffer, 0, _capacity * Blocks);

        // Return old buffer
        _pool.Return(_buffer);

        _buffer = newBuffer;
        _capacity = newCapacity;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(T key)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVector<T>));

        return _indexMap.ContainsKey(key);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetMask(T key, out ReadOnlySpan<ulong> mask)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PatternMatchVector<T>));

        if (_indexMap.TryGetValue(key, out var index))
        {
            mask = new ReadOnlySpan<ulong>(_buffer, (index - 1) * Blocks, Blocks);
            return true;
        }
        mask = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<ulong> GetOrZero(T key)
    {
        return TryGetMask(key, out var mask) ? mask : _zeroMask;
    }

    public ReadOnlySpan<ulong> GetOrDefault(T key, ReadOnlySpan<ulong> fallback)
    {
        return TryGetMask(key, out var mask) ? mask : fallback;
    }

    public void Dispose()
    {
        if (_disposed) return;
        
        _indexMap.Dispose();
        _pool.Return(_buffer);
        _pool.Return(_zeroMask);

        _disposed = true;
    }
}

/// <summary>Owner of a vector from <see cref="PatternMatchVector.CreateOneOff{T}"/>.</summary>
internal readonly struct OneOffPatternMatchVector<T> : IDisposable where T : notnull, IEquatable<T>
{
    public readonly IPatternMatchVector<T> Vector;

    internal OneOffPatternMatchVector(IPatternMatchVector<T> vector) => Vector = vector;

    public void Dispose()
    {
        if (typeof(T) == typeof(char))
            PatternMatchVectorChar.ReturnOneOff((PatternMatchVectorChar)(object)Vector);
        else
            Vector.Dispose();
    }
}

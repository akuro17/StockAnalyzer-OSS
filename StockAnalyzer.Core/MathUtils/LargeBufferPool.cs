using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Bounded LOH array pooling constants and telemetry snapshots.
/// Buffers strictly larger than <see cref="LargeBufferPool{T}.EffectiveThresholdElements"/>
/// use an isolated bounded pool rather than <see cref="ArrayPool{T}.Shared"/> to prevent long-session LOH retention.
/// </summary>
public static class LargeBufferPool
{
    public const int LargeBufferThresholdElements = 65_536;
    public const int LargeBufferThresholdBytes = 85_000;
    public const int DefaultMaxArraysPerBucket = 4;
    public const int DefaultMaxPooledArrayLength = 16_777_216;

    /// <summary>
    /// Computes the largest power-of-two element count whose byte size stays strictly below
    /// <see cref="LargeBufferThresholdBytes"/> (capped at <see cref="LargeBufferThresholdElements"/>).
    /// Keeping the threshold an exact power of two guarantees <see cref="ArrayPool{T}.Shared"/> never returns
    /// an array longer than the threshold for a smaller request, keeping Rent/Return routing symmetric.
    /// </summary>
    public static int GetThresholdElements(int elementByteSize)
    {
        int safeSize = Math.Max(1, elementByteSize);
        int maxElementsForLoh = Math.Clamp(LargeBufferThresholdBytes / safeSize, 1, LargeBufferThresholdElements);
        int powerOfTwo = 1;
        while ((powerOfTwo << 1) <= maxElementsForLoh)
        {
            powerOfTwo <<= 1;
        }

        return powerOfTwo;
    }
}

[StructLayout(LayoutKind.Explicit, Size = 128)]
internal struct LargeBufferPaddedCounter
{
    [FieldOffset(64)]
    public long Value;
}

internal sealed class LargeBufferPoolCounters
{
    public LargeBufferPaddedCounter SharedRents;
    public LargeBufferPaddedCounter SharedReturns;
    public LargeBufferPaddedCounter LargeRents;
    public LargeBufferPaddedCounter LargeReturns;
    public LargeBufferPaddedCounter ActiveLargeLeases;
}

/// <summary>
/// Telemetry counters captured from <see cref="LargeBufferPool{T}"/>.
/// </summary>
public readonly record struct LargeBufferPoolSnapshot(
    long SharedRents,
    long SharedReturns,
    long LargeRents,
    long LargeReturns,
    long ActiveLargeLeases);

/// <summary>
/// Typed buffer pool separating standard pooled buffers from large LOH buffers
/// via a bounded bucket count and cache-line-isolated telemetry counters.
/// </summary>
public static class LargeBufferPool<T>
{
    private static readonly int s_thresholdElements = LargeBuffer.GetThresholdElements();

    public static int EffectiveThresholdElements => s_thresholdElements;

    private static readonly ArrayPool<T> s_largePool = ArrayPool<T>.Create(
        LargeBufferPool.DefaultMaxPooledArrayLength,
        LargeBufferPool.DefaultMaxArraysPerBucket);

    private static readonly LargeBufferPoolCounters s_counters = new();

    private static class LargeBuffer
    {
        public static int GetThresholdElements() => LargeBufferPool.GetThresholdElements(Unsafe.SizeOf<T>());
    }

    public static T[] Rent(int minimumLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);

        if (minimumLength > s_thresholdElements)
        {
            Interlocked.Increment(ref s_counters.LargeRents.Value);
            Interlocked.Increment(ref s_counters.ActiveLargeLeases.Value);
            return s_largePool.Rent(minimumLength);
        }

        Interlocked.Increment(ref s_counters.SharedRents.Value);
        return ArrayPool<T>.Shared.Rent(minimumLength);
    }

    public static void Return(T[]? array, bool clearArray = false)
    {
        if (array is null)
        {
            return;
        }

        if (array.Length > s_thresholdElements)
        {
            s_largePool.Return(array, clearArray);
            Interlocked.Increment(ref s_counters.LargeReturns.Value);
            Interlocked.Decrement(ref s_counters.ActiveLargeLeases.Value);
            return;
        }

        ArrayPool<T>.Shared.Return(array, clearArray);
        Interlocked.Increment(ref s_counters.SharedReturns.Value);
    }

    public static LargeBufferPoolSnapshot GetSnapshot() => new(
        SharedRents: Volatile.Read(ref s_counters.SharedRents.Value),
        SharedReturns: Volatile.Read(ref s_counters.SharedReturns.Value),
        LargeRents: Volatile.Read(ref s_counters.LargeRents.Value),
        LargeReturns: Volatile.Read(ref s_counters.LargeReturns.Value),
        ActiveLargeLeases: Volatile.Read(ref s_counters.ActiveLargeLeases.Value));
}

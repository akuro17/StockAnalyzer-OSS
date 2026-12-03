using System;
using System.Buffers;
using System.Threading;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Bounded LOH array pooling constants and telemetry snapshots.
/// Buffers strictly larger than <see cref="LargeBufferThresholdElements"/> use an isolated
/// bounded pool rather than <see cref="ArrayPool{T}.Shared"/> to prevent long-session LOH retention.
/// </summary>
public static class LargeBufferPool
{
    public const int LargeBufferThresholdElements = 65_536;
    public const int DefaultMaxArraysPerBucket = 4;
    public const int DefaultMaxPooledArrayLength = 16_777_216;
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
/// Typed buffer pool separating standard pooled buffers (&lt;= 65,536 elements) from large LOH buffers
/// (&gt; 65,536 elements) via a capped bucket count.
/// </summary>
public static class LargeBufferPool<T>
{
    private static readonly ArrayPool<T> s_largePool = ArrayPool<T>.Create(
        LargeBufferPool.DefaultMaxPooledArrayLength,
        LargeBufferPool.DefaultMaxArraysPerBucket);

    private static long s_sharedRents;
    private static long s_sharedReturns;
    private static long s_largeRents;
    private static long s_largeReturns;
    private static long s_activeLargeLeases;

    public static T[] Rent(int minimumLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);

        if (minimumLength > LargeBufferPool.LargeBufferThresholdElements)
        {
            Interlocked.Increment(ref s_largeRents);
            Interlocked.Increment(ref s_activeLargeLeases);
            return s_largePool.Rent(minimumLength);
        }

        Interlocked.Increment(ref s_sharedRents);
        return ArrayPool<T>.Shared.Rent(minimumLength);
    }

    public static void Return(T[]? array, bool clearArray = false)
    {
        if (array is null)
        {
            return;
        }

        if (array.Length > LargeBufferPool.LargeBufferThresholdElements)
        {
            s_largePool.Return(array, clearArray);
            Interlocked.Increment(ref s_largeReturns);
            Interlocked.Decrement(ref s_activeLargeLeases);
            return;
        }

        ArrayPool<T>.Shared.Return(array, clearArray);
        Interlocked.Increment(ref s_sharedReturns);
    }

    public static LargeBufferPoolSnapshot GetSnapshot() => new(
        SharedRents: Volatile.Read(ref s_sharedRents),
        SharedReturns: Volatile.Read(ref s_sharedReturns),
        LargeRents: Volatile.Read(ref s_largeRents),
        LargeReturns: Volatile.Read(ref s_largeReturns),
        ActiveLargeLeases: Volatile.Read(ref s_activeLargeLeases));
}

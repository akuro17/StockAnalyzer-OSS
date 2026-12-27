using System;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Shared buffer-size limit for the zero-allocation math engines. Static math code has no access to
/// configuration, so this is a deliberate compiled constant; new engines must reference it instead of
/// declaring their own copy.
/// </summary>
public static class MathBufferLimits
{
    /// <summary>Maximum candle count of an explicitly bounded rolling-volatility request.</summary>
    public const int VolatilityMaxRequestBars = 2500;

    /// <summary>Maximum bars of an explicitly bounded SSA projection request.</summary>
    public const int SsaMaxRequestBars = 2500;
    public const int SsaMaxRequestEmbedding = 256;
    public const int SsaHeavyEmbeddingThreshold = 128;
    public const int SsaHeavyBarsThreshold = 1000;

    /// <summary>Maximum scheduled refits of an explicitly bounded rolling-volatility request.</summary>
    public const int VolatilityMaxRequestRefits = 128;

    /// <summary>Maximum logical matrix cell count for an explicitly bounded distance request.</summary>
    public const long DtwMaxMatrixCells = 1_000_000;

    internal static void ValidateDtwMatrixBudget(int firstLength, int secondLength)
    {
        long cells = checked((long)firstLength * secondLength);
        if (cells > DtwMaxMatrixCells)
            throw new ArgumentOutOfRangeException(nameof(secondLength), cells, $"At most {DtwMaxMatrixCells} distance matrix cells are allowed.");
    }

    /// <summary>Maximum number of distance bins for a non-MinMax Hough accumulator.</summary>
    public const int HoughMaxRhoBins = 4096;

    /// <summary>Largest element count of a <c>double</c> scratch buffer taken with <c>stackalloc</c> (4 KiB); larger buffers come from <see cref="System.Buffers.ArrayPool{T}"/>.</summary>
    public const int StackAllocThreshold = 512;

    /// <summary>Largest element count of a <c>decimal</c> scratch buffer taken with <c>stackalloc</c> (1 KiB); larger buffers come from <see cref="System.Buffers.ArrayPool{T}"/>.</summary>
    public const int DecimalStackAllocThreshold = 64;
}

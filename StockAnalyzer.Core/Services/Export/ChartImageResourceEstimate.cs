using System;
using System.Threading;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>One render's checked inventory of memory that can be live at the same time.</summary>
public sealed class ChartImageResourceEstimate
{
    private const int RgbaBytesPerPixel = 4;
    private const int EncodedCopies = 2; // Native SKData plus the copied managed response bytes.

    public ChartImageResourceEstimate(int widthPx, int heightPx, int surfaceCount, int pixelCopyCount,
        long maxEncodedBytes, long nativeWorkspaceBytes, long sharedAssetBytes, long metadataWorkspaceBytes = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(widthPx);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightPx);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(surfaceCount);
        ArgumentOutOfRangeException.ThrowIfNegative(pixelCopyCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEncodedBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nativeWorkspaceBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(sharedAssetBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(metadataWorkspaceBytes);
        MetadataWorkspaceBytes = metadataWorkspaceBytes;
        WidthPx = widthPx;
        HeightPx = heightPx;
        MaxEncodedBytes = maxEncodedBytes;
        checked
        {
            PixelBytes = (long)widthPx * heightPx * RgbaBytesPerPixel * ((long)surfaceCount + pixelCopyCount);
            EncodedBytes = maxEncodedBytes * EncodedCopies;
            TotalBytes = PixelBytes + EncodedBytes + nativeWorkspaceBytes + sharedAssetBytes + metadataWorkspaceBytes;
        }
    }

    public int WidthPx { get; }
    public int HeightPx { get; }
    public long MaxEncodedBytes { get; }
    public long PixelBytes { get; }
    public long EncodedBytes { get; }
    public long MetadataWorkspaceBytes { get; }
    public long TotalBytes { get; }
}

/// <summary>Image admission was refused before creating a surface.</summary>
public sealed class ChartImageResourceLimitException()
    : InvalidOperationException("The shared image working-memory reservation was not available.");

/// <summary>Owns the shared reservation until the caller has consumed the encoded bytes.</summary>
public sealed class ChartEncodedRender : IDisposable
{
    private IDisposable? _lease;

    internal ChartEncodedRender(AiChartImageResult geometry, ChartEncodedImage image, IDisposable lease)
    {
        Geometry = geometry;
        Image = image;
        _lease = lease;
    }

    public AiChartImageResult Geometry { get; }
    public ChartEncodedImage Image { get; }

    public void Dispose() => Interlocked.Exchange(ref _lease, null)?.Dispose();
}

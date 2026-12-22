using System;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>Shared image encoding and embedded-metadata mapping over the installed SkiaSharp codecs.</summary>
public static class ChartImageEncodingService
{
    private const string PngMimeType = "image/png";
    private const string JpegMimeType = "image/jpeg";
    private const string WebpMimeType = "image/webp";

    /// <summary>Returns the MIME type used by the established export format mapping.</summary>
    public static string GetMimeType(ImageExportFormat format) => format switch
    {
        ImageExportFormat.Jpeg => JpegMimeType,
        ImageExportFormat.Webp => WebpMimeType,
        _ => PngMimeType,
    };

    /// <summary>
    /// Encodes the caller-owned rendered image using the already validated or legacy effective quality.
    /// Does not create a surface, change the image, make an admission decision, or write a file.
    /// PNG and JPEG can carry embedded metadata; WebP has no embedded metadata support.
    /// </summary>
    public static byte[]? TryEncode(SKImage image, ImageExportFormat format, int effectiveQuality,
        ChartImageMetadata? embeddedMetadata = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        using SKData? data = image.Encode(GetSkiaFormat(format), effectiveQuality);
        if (data is null)
        {
            return null;
        }

        byte[] bytes = data.ToArray();
        if (embeddedMetadata is null)
        {
            return bytes;
        }

        return format switch
        {
            ImageExportFormat.Png => PngMetadataEncoder.InjectMetadata(bytes, embeddedMetadata),
            ImageExportFormat.Jpeg => JpegMetadataEncoder.InjectMetadata(bytes, embeddedMetadata),
            _ => bytes,
        };
    }

    /// <summary>
    /// Encodes an explicitly selected format and validates codec identity and actual encoded dimensions
    /// without copying the encoded buffer for inspection. The caller must reserve all live memory
    /// before creating the image, and keep the reservation through encoding and consumption.
    /// </summary>
    public static ChartEncodedImage EncodeValidated(SKImage image, ImageExportFormat format, int? quality,
        bool transparentBackground, long maxEncodedBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEncodedBytes);
        ValidateSelection(format, quality, transparentBackground);

        int effectiveQuality = format == ImageExportFormat.Png
            ? AiChartImageStyle.PngQuality
            : quality ?? ChartImageExportLimits.DefaultQuality;
        SKEncodedImageFormat expected = GetSkiaFormat(format);
        cancellationToken.ThrowIfCancellationRequested();
        using SKData data = image.Encode(expected, effectiveQuality)
            ?? throw new InvalidOperationException("SkiaSharp could not encode the rendered chart image.");
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Size <= 0 || data.Size > maxEncodedBytes || data.Size > Array.MaxLength)
        {
            throw new InvalidOperationException("Encoded chart image exceeds its admitted output size.");
        }

        using SKCodec codec = SKCodec.Create(data)
            ?? throw new InvalidOperationException("SkiaSharp could not validate the encoded chart image.");
        SKImageInfo info = codec.Info;
        if (codec.EncodedFormat != expected || info.Width != image.Width || info.Height != image.Height)
        {
            throw new InvalidOperationException("Unexpected encoded chart image format or dimensions.");
        }

        byte[] bytes = data.ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return new ChartEncodedImage(format, info.Width, info.Height, bytes);
    }

    /// <summary>Validates an opt-in format before surface allocation or output-path work.</summary>
    public static void ValidateSelection(ImageExportFormat format, int? quality, bool transparentBackground)
    {
        if (!Enum.IsDefined(format))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "Unrecognized chart image format.");
        }

        if (format == ImageExportFormat.Jpeg && transparentBackground)
        {
            throw new ArgumentException("JPEG does not support a transparent background.", nameof(transparentBackground));
        }

        if (format == ImageExportFormat.Png && quality.HasValue)
        {
            throw new ArgumentException("PNG does not accept a quality setting.", nameof(quality));
        }

        if (quality is < ChartImageExportLimits.MinQuality or > ChartImageExportLimits.MaxQuality)
        {
            throw new ArgumentOutOfRangeException(nameof(quality), quality, "Image quality is outside the supported range.");
        }
    }

    private static SKEncodedImageFormat GetSkiaFormat(ImageExportFormat format) => format switch
    {
        ImageExportFormat.Jpeg => SKEncodedImageFormat.Jpeg,
        ImageExportFormat.Webp => SKEncodedImageFormat.Webp,
        _ => SKEncodedImageFormat.Png,
    };
}

/// <summary>An encoded image whose format and dimensions were verified against the renderer output.</summary>
public sealed class ChartEncodedImage
{
    internal ChartEncodedImage(ImageExportFormat format, int width, int height, byte[] bytes)
    {
        Format = format;
        Width = width;
        Height = height;
        Bytes = bytes;
    }

    public ImageExportFormat Format { get; }
    public int Width { get; }
    public int Height { get; }
    public ReadOnlyMemory<byte> Bytes { get; }
    public string MimeType => ChartImageEncodingService.GetMimeType(Format);
}

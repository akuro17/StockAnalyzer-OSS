using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class ChartImageEncodingParityTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ImageExportFormat.Png, SKEncodedImageFormat.Png, "image/png", ".png")]
    [InlineData(ImageExportFormat.Jpeg, SKEncodedImageFormat.Jpeg, "image/jpeg", ".jpg")]
    [InlineData(ImageExportFormat.Webp, SKEncodedImageFormat.Webp, "image/webp", ".webp")]
    public void SharedEncodingMatchesExistingSkiaCodecAndDecodes(
        ImageExportFormat format, SKEncodedImageFormat expectedCodec, string expectedMime, string expectedExtension)
    {
        const int width = 48, height = 32;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(format == ImageExportFormat.Jpeg ? SKColors.White : SKColors.Transparent);
        using var paint = new SKPaint { Color = new SKColor(192, 80, 32, 255) };
        canvas.DrawRect(8, 8, 20, 14, paint);
        using var image = surface.Snapshot();
        var metadata = new ChartImageMetadata { Symbol = "CMT11", GeneratedAt = DateTime.UnixEpoch };

        foreach (int quality in new[] { ChartImageExportLimits.MinQuality, ChartImageExportLimits.DefaultQuality, ChartImageExportLimits.MaxQuality })
        {
            using SKData direct = image.Encode(expectedCodec, quality) ?? throw new InvalidOperationException("SkiaSharp codec unavailable.");
            byte[] directBytes = direct.ToArray();
            byte[] actual = ChartImageEncodingService.TryEncode(image, format, quality)
                ?? throw new InvalidOperationException("Shared codec failed.");
            byte[] withMetadata = ChartImageEncodingService.TryEncode(image, format, quality, metadata)
                ?? throw new InvalidOperationException("Shared codec with metadata failed.");
            byte[] expectedWithMetadata = format switch
            {
                ImageExportFormat.Png => PngMetadataEncoder.InjectMetadata(directBytes, metadata),
                ImageExportFormat.Jpeg => JpegMetadataEncoder.InjectMetadata(directBytes, metadata),
                _ => directBytes,
            };
            Assert.Equal(directBytes, actual);
            Assert.Equal(expectedWithMetadata, withMetadata);
            Assert.Equal(expectedMime, ChartImageEncodingService.GetMimeType(format));
            Assert.Equal(expectedExtension, ChartExportFileNameGenerator.GetFileExtension(format));

            using SKData data = SKData.CreateCopy(actual);
            using SKCodec codec = SKCodec.Create(data) ?? throw new InvalidOperationException("Encoded result did not parse.");
            Assert.Equal(expectedCodec, codec.EncodedFormat);
            using SKBitmap decoded = SKBitmap.Decode(actual) ?? throw new InvalidOperationException("Encoded result did not decode.");
            Assert.Equal(width, decoded.Width);
            Assert.Equal(height, decoded.Height);
            Assert.Equal(format == ImageExportFormat.Jpeg ? (byte)255 : (byte)0, decoded.GetPixel(0, 0).Alpha);
            Assert.Equal((byte)255, decoded.GetPixel(12, 12).Alpha);
            if (format == ImageExportFormat.Png)
            {
                Assert.Equal(paint.Color, decoded.GetPixel(12, 12));
            }

            output.WriteLine($"format={codec.EncodedFormat} quality={quality} dims={decoded.Width}x{decoded.Height} alpha=[{decoded.GetPixel(0, 0).Alpha},{decoded.GetPixel(12, 12).Alpha}] bytes={actual.Length}/{withMetadata.Length} codecDelta=0 metadataDelta=0");
        }
    }

    [Theory]
    [InlineData(ImageExportFormat.Png, SKEncodedImageFormat.Png, true)]
    [InlineData(ImageExportFormat.Jpeg, SKEncodedImageFormat.Jpeg, false)]
    [InlineData(ImageExportFormat.Webp, SKEncodedImageFormat.Webp, true)]
    [Trait(TestTraits.CategoryKey, TestTraits.Slow)]
    public void HighEntropyStandardSurfaceMeasuresEncodedByteBoundary(ImageExportFormat format, SKEncodedImageFormat codec, bool transparent)
    {
        const int width = 1920, height = 1200, seed = 20261221;
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888,
            transparent ? SKAlphaType.Premul : SKAlphaType.Opaque));
        var random = new Random(seed);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int value = random.Next();
                byte alpha = transparent ? (byte)(value >> 23) : byte.MaxValue;
                bitmap.SetPixel(x, y, new SKColor((byte)value, (byte)(value >> 8), (byte)(value >> 16), alpha));
            }
        }
        var marker = new SKColor(207, 43, 121, 255);
        bitmap.SetPixel(1, 0, marker);
        if (transparent) bitmap.SetPixel(0, 0, SKColors.Transparent);

        using var image = SKImage.FromBitmap(bitmap);
        int? requestQuality = format == ImageExportFormat.Png ? null : ChartImageExportLimits.DefaultQuality;
        using SKData direct = image.Encode(codec, ChartImageExportLimits.DefaultQuality)
            ?? throw new InvalidOperationException("Direct installed codec was unavailable.");
        long boundary = direct.Size;
        Assert.True(boundary > 100_000);
        var validated = ChartImageEncodingService.EncodeValidated(image, format, requestQuality, transparent, boundary);
        Assert.Equal(boundary, validated.Bytes.Length);
        Assert.Equal(direct.ToArray(), validated.Bytes.ToArray());
        Assert.Throws<InvalidOperationException>(() =>
            ChartImageEncodingService.EncodeValidated(image, format, requestQuality, transparent, boundary - 1));

        using var decoded = SKBitmap.Decode(validated.Bytes.Span);
        Assert.NotNull(decoded);
        Assert.Equal(width, decoded.Width);
        Assert.Equal(height, decoded.Height);
        Assert.Equal(transparent ? (byte)0 : byte.MaxValue, decoded.GetPixel(0, 0).Alpha);
        Assert.Equal(byte.MaxValue, decoded.GetPixel(1, 0).Alpha);
        if (format == ImageExportFormat.Png) Assert.Equal(marker, decoded.GetPixel(1, 0));
        output.WriteLine($"format={format}; size={width}x{height}; seed={seed}; quality={requestQuality}; nativeOutputB={boundary}; validationDeltaB=0; exactOutputCap=Accepted; capMinusOne=Refused; alpha={decoded.GetPixel(0, 0).Alpha}/{decoded.GetPixel(1, 0).Alpha}; nativeWorkspace=NotMeasured");
    }
    [Theory]
    [InlineData("collision")]
    [InlineData("cancellation")]
    [InlineData("sharing-violation")]
    public async Task WebpSidecarFailureOrCancellationPreservesCommittedImageAndReportsPartialResult(string mode)
    {
        bool cancel = mode == "cancellation";
        using var surface = SKSurface.Create(new SKImageInfo(48, 32, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.SteelBlue);
        using var image = surface.Snapshot();
        var payload = ChartImageEncodingService.EncodeValidated(image, ImageExportFormat.Webp, null, false, 32_768);
        var metadata = new ChartImageMetadata { Symbol = "CMT11", GeneratedAt = DateTime.UnixEpoch };
        DirectoryInfo directory = Directory.CreateTempSubdirectory("cmt11-sidecar-");
        string root = directory.FullName;
        try
        {
            const string name = "fixture.webp";
            string path = Path.Combine(root, name);
            var gateway = new FileChartExportWriteGateway(root);
            using var stop = new CancellationTokenSource();
            var baseline = await gateway.WriteEncodedImageWithMetadataAsync(null, name, payload, metadata, true, true, 32_768);
            Assert.NotNull(baseline.MetadataSidecarRelativeKey);
            string sidecarPath = Path.Combine(root, baseline.MetadataSidecarRelativeKey);
            byte[] expected = payload.Bytes.ToArray();
            await File.WriteAllBytesAsync(path, [5, 4, 3]);
            bool corrupt = mode == "collision";
            byte[] previousSidecar = corrupt ? [1, 2, 3] : await File.ReadAllBytesAsync(sidecarPath);
            if (corrupt) await File.WriteAllBytesAsync(sidecarPath, previousSidecar);

            ChartExportImageWriteResult result;
            if (cancel)
            {
                using var gate = await SerializedPathGate.AcquireAsync(sidecarPath);
                Task<ChartExportImageWriteResult> pending = gateway.WriteEncodedImageWithMetadataAsync(
                    null, name, payload, metadata, true, true, 32_768, stop.Token);
                try
                {
                    await ObserveCommittedLengthAsync(path, expected.Length);
                    Assert.False(pending.IsCompleted);
                    stop.Cancel();
                    result = await pending.WaitAsync(TimeSpan.FromSeconds(3));
                }
                finally
                {
                    stop.Cancel();
                }
            }
            else
            {
                using var locked = mode == "sharing-violation"
                    ? File.Open(sidecarPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
                    : null;
                if (locked is not null)
                    Assert.ThrowsAny<IOException>(() => File.ReadAllBytes(sidecarPath));
                result = await gateway.WriteEncodedImageWithMetadataAsync(null, name, payload, metadata, true, true, 32_768);
            }
            Assert.Equal(ChartExportWriteStatus.Succeeded, result.Status);
            Assert.Equal(name, result.RelativeKey);
            Assert.Equal(expected.Length, result.BytesWritten);
            Assert.Null(result.MetadataSidecarRelativeKey);
            Assert.Contains(cancel ? "cancelled" : "could not be written", result.Reason);
            Assert.DoesNotContain(root, result.Reason!);
            Assert.Equal(expected, await File.ReadAllBytesAsync(path));
            Assert.Equal(previousSidecar, await File.ReadAllBytesAsync(sidecarPath));
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gateway.WriteEncodedImageWithMetadataAsync(
                null, name, payload, metadata, true, true, 32_768, new CancellationToken(true)));
            Assert.Equal(expected, await File.ReadAllBytesAsync(path));
            output.WriteLine($"mode={mode}; imageStatus={result.Status}; actualBytes={result.BytesWritten}; imageByteDelta=0; sidecarPreserved=true; sidecarReported={result.MetadataSidecarRelativeKey is not null}; reason={result.Reason}");
        }
        finally
        {
            if (Path.GetFullPath(directory.Parent!.FullName) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())))
                directory.Delete(recursive: true);
        }
    }

    private static async Task ObserveCommittedLengthAsync(string path, int length)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (new FileInfo(path).Length != length)
            await Task.Delay(5, timeout.Token);
    }

    [Theory]
    [InlineData(ImageExportFormat.Jpeg, ".jpg", ".webp", false)]
    [InlineData(ImageExportFormat.Webp, ".webp", ".jpg", true)]
    public async Task ValidatedEncodingWritesAtomicallyAndRejectsMismatches(
        ImageExportFormat format, string extension, string otherExtension, bool transparent)
    {
        const long fixtureEncodedBudget = 32 * 1024;
        using var surface = SKSurface.Create(new SKImageInfo(48, 32, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(transparent ? SKColors.Transparent : SKColors.White);
        using var image = surface.Snapshot();
        var checkedImage = ChartImageEncodingService.EncodeValidated(image, format, null, transparent, fixtureEncodedBudget);
        Assert.Equal(format, checkedImage.Format);
        Assert.Equal(48, checkedImage.Width);
        Assert.Equal(32, checkedImage.Height);
        foreach (int quality in new[] { 9, 101 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                ChartImageEncodingService.EncodeValidated(image, format, quality, transparent, fixtureEncodedBudget));
        }

        if (format == ImageExportFormat.Jpeg)
        {
            Assert.Throws<ArgumentException>(() =>
                ChartImageEncodingService.EncodeValidated(image, format, null, true, fixtureEncodedBudget));
        }

        Assert.Throws<ArgumentException>(() =>
            ChartImageEncodingService.EncodeValidated(image, ImageExportFormat.Png, 90, transparent, fixtureEncodedBudget));
        Assert.Throws<InvalidOperationException>(() =>
            ChartImageEncodingService.EncodeValidated(image, format, null, transparent, 1));

        // Scope includes only this test-owned directory created by the existing framework API.
        DirectoryInfo directory = Directory.CreateTempSubdirectory("cmt11-encoding-");
        string root = Path.GetFullPath(directory.FullName);
        try
        {
            IChartExportWriteGateway gateway = new FileChartExportWriteGateway(root);
            string fileName = "fixture" + extension;
            string path = Path.Combine(root, "nested", fileName);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                gateway.WriteEncodedImageAsync("nested", "fixture" + otherExtension, checkedImage, false));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                gateway.WriteEncodedImageAsync("../outside", fileName, checkedImage, false));
            Assert.Empty(directory.GetFileSystemInfos());

            ChartExportImageWriteResult result = await gateway.WriteEncodedImageAsync("nested", fileName, checkedImage, false);
            Assert.Equal(ChartExportWriteStatus.Succeeded, result.Status);
            byte[] initialBytes = await File.ReadAllBytesAsync(path);
            Assert.Equal(checkedImage.Bytes.ToArray(), initialBytes);
            Assert.Equal("nested/" + fileName, result.RelativeKey);
            Assert.Equal(initialBytes.LongLength, result.BytesWritten);

            ChartExportImageWriteResult skip = await gateway.WriteEncodedImageAsync("nested", fileName, checkedImage, false);
            Assert.Equal(ChartExportWriteStatus.Skipped, skip.Status);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                gateway.WriteEncodedImageAsync("nested", fileName, checkedImage, true, new CancellationToken(true)));
            Assert.Equal(initialBytes, await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                gateway.WriteImageAsync(new ChartExportImageWriteRequest { FileName = fileName, PngBytes = checkedImage.Bytes }));

            output.WriteLine($"format={format} mime={checkedImage.MimeType} key={result.RelativeKey} bytes={result.BytesWritten} delta=0 skip={skip.Status} cancellationPreserved=True");
        }
        finally
        {
            if (Path.GetFullPath(directory.Parent!.FullName) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())))
            {
                directory.Delete(recursive: true);
            }
        }
    }
}

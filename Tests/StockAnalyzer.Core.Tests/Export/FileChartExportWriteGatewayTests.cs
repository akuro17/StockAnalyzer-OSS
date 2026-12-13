#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class FileChartExportWriteGatewayTests : IDisposable
{
    // Minimal valid 1x1 transparent RGBA PNG (67 bytes).
    private static readonly byte[] MinimalPngBytes =
    {
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
        0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82,
    };

    private readonly string _tempRoot;
    private readonly string _exportRoot;

    public FileChartExportWriteGatewayTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "StockAnalyzer_ExportGatewayTests_" + Guid.NewGuid().ToString("N"));
        _exportRoot = Path.Combine(_tempRoot, "Charts");
        Directory.CreateDirectory(_exportRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task WriteImageAsync_WithMetadata_WritesPngWithItxtChunks()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var metadata = new ChartImageMetadata
        {
            Symbol = "7203",
            CompanyName = "Toyota Motor",
            Timeframe = "Daily",
            StartDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc),
            IndicatorsSummary = "SMA(25)",
            GeneratedAt = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc),
            ApplicationName = "StockAnalyzer",
            Version = "1.0.0",
            Style = "Dark",
            StyleHash = "abc123def456",
            DataAsOf = "2026-12-12",
        };

        ChartExportImageWriteResult result = await gateway.WriteImageAsync(new ChartExportImageWriteRequest
        {
            Subdir = "2026/daily",
            FileName = "7203.png",
            PngBytes = MinimalPngBytes,
            Metadata = metadata,
            Overwrite = false,
        });

        Assert.Equal(ChartExportWriteStatus.Succeeded, result.Status);
        Assert.Equal("2026/daily/7203.png", result.RelativeKey);
        Assert.Null(result.Reason);
        Assert.True(result.BytesWritten > MinimalPngBytes.Length);

        string outputPath = Path.Combine(_exportRoot, "2026", "daily", "7203.png");
        Assert.True(File.Exists(outputPath));

        byte[] writtenBytes = await File.ReadAllBytesAsync(outputPath);
        IReadOnlyDictionary<string, string> itxt = ReadMetadataSync(writtenBytes);
        Assert.Equal("7203", itxt["Symbol"]);
        Assert.Equal("Dark", itxt["Style"]);
        Assert.Equal("abc123def456", itxt["StyleHash"]);
        Assert.Equal("2026-12-12", itxt["DataAsOf"]);
    }

    [Fact]
    public async Task TryPrecheckExistingImage_ReflectsExistenceAndValidatesPath()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        bool before = gateway.TryPrecheckExistingImage("2026", "7203.png", out string keyBefore);
        Assert.False(before);
        Assert.Equal("2026/7203.png", keyBefore);

        await gateway.WriteImageAsync(new ChartExportImageWriteRequest
        {
            Subdir = "2026",
            FileName = "7203.png",
            PngBytes = MinimalPngBytes,
            Overwrite = false,
        });

        bool after = gateway.TryPrecheckExistingImage("2026", "7203.png", out string keyAfter);
        Assert.True(after);
        Assert.Equal("2026/7203.png", keyAfter);

        Directory.CreateDirectory(Path.Combine(_exportRoot, "2026", "dir_conflict.png"));
        Assert.Throws<IOException>(() =>
            gateway.TryPrecheckExistingImage("2026", "dir_conflict.png", out _));
    }

    [Fact]
    public async Task WriteImageAsync_OverwriteFalse_SkipsExistingFileAndPreservesContent()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var firstRequest = new ChartExportImageWriteRequest
        {
            FileName = "7203.png",
            PngBytes = MinimalPngBytes,
            Overwrite = false,
        };

        ChartExportImageWriteResult first = await gateway.WriteImageAsync(firstRequest);
        Assert.Equal(ChartExportWriteStatus.Succeeded, first.Status);

        byte[] replacementBytes = MinimalPngBytes.Concat(new byte[] { 0x00 }).ToArray();
        ChartExportImageWriteResult second = await gateway.WriteImageAsync(new ChartExportImageWriteRequest
        {
            FileName = "7203.png",
            PngBytes = replacementBytes,
            Overwrite = false,
        });

        Assert.Equal(ChartExportWriteStatus.Skipped, second.Status);
        Assert.Equal(FileChartExportWriteGateway.FileAlreadyExistsReason, second.Reason);
        Assert.Equal(0, second.BytesWritten);

        byte[] persisted = await File.ReadAllBytesAsync(Path.Combine(_exportRoot, "7203.png"));
        Assert.Equal(MinimalPngBytes, persisted);
    }

    [Fact]
    public async Task WriteImageAsync_OverwriteTrue_ReplacesExistingFile()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        await gateway.WriteImageAsync(new ChartExportImageWriteRequest
        {
            FileName = "7203.png",
            PngBytes = MinimalPngBytes,
            Overwrite = false,
        });

        var updatedMetadata = new ChartImageMetadata
        {
            Symbol = "7203",
            Style = "Light",
            StyleHash = "hash999",
        };

        ChartExportImageWriteResult overwritten = await gateway.WriteImageAsync(new ChartExportImageWriteRequest
        {
            FileName = "7203.png",
            PngBytes = MinimalPngBytes,
            Metadata = updatedMetadata,
            Overwrite = true,
        });

        Assert.Equal(ChartExportWriteStatus.Succeeded, overwritten.Status);
        byte[] persisted = await File.ReadAllBytesAsync(Path.Combine(_exportRoot, "7203.png"));
        IReadOnlyDictionary<string, string> itxt = ReadMetadataSync(persisted);
        Assert.Equal("Light", itxt["Style"]);
        Assert.Equal("hash999", itxt["StyleHash"]);
    }

    [Fact]
    public async Task WriteImageAsync_ConcurrentOverwriteFalse_ExactlyOneSucceeds()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        Task<ChartExportImageWriteResult>[] tasks = Enumerable.Range(0, 8)
            .Select(_ => gateway.WriteImageAsync(new ChartExportImageWriteRequest
            {
                Subdir = "concurrent",
                FileName = "6758.png",
                PngBytes = MinimalPngBytes,
                Overwrite = false,
            }))
            .ToArray();

        ChartExportImageWriteResult[] results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(r => r.Status == ChartExportWriteStatus.Succeeded));
        Assert.Equal(7, results.Count(r =>
            r.Status == ChartExportWriteStatus.Skipped
            && r.Reason == FileChartExportWriteGateway.FileAlreadyExistsReason));
    }

    [Fact]
    public async Task WriteImageAsync_TargetIsDirectory_ThrowsIOExceptionWithoutHostPath()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        Directory.CreateDirectory(Path.Combine(_exportRoot, "7203.png"));

        IOException ex = await Assert.ThrowsAsync<IOException>(() => gateway.WriteImageAsync(new ChartExportImageWriteRequest
        {
            FileName = "7203.png",
            PngBytes = MinimalPngBytes,
            Overwrite = true,
        }));

        Assert.DoesNotContain(_tempRoot, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OverlayFileLoader_WithUtf8BomAndCrlf_ReturnsCleanLfJson()
    {
        string overlayPath = Path.Combine(_tempRoot, "overlays.json");
        string content = "[\r\n  {\"type\": \"sma\", \"period\": 25}\r\n]\r\n";
        await File.WriteAllBytesAsync(
            overlayPath,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(content));

        string normalized = await ChartExportOverlayFileLoader.LoadNormalizedJsonAsync(overlayPath);

        Assert.DoesNotContain("\r", normalized, StringComparison.Ordinal);
        Assert.StartsWith("[", normalized, StringComparison.Ordinal);
        Assert.Contains("\"sma\"", normalized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OverlayFileLoader_NullElementInArray_ThrowsInvalidDataException()
    {
        string overlayPath = Path.Combine(_tempRoot, "null_elem.json");
        await File.WriteAllTextAsync(overlayPath, "[{\"type\":\"sma\"}, null]", new UTF8Encoding(false));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ChartExportOverlayFileLoader.LoadNormalizedJsonAsync(overlayPath));
    }

    [Fact]
    public async Task OverlayFileLoader_InvalidJson_ThrowsJsonException()
    {
        string overlayPath = Path.Combine(_tempRoot, "corrupt.json");
        await File.WriteAllTextAsync(overlayPath, "[{\"type\":", new UTF8Encoding(false));

        await Assert.ThrowsAnyAsync<JsonException>(() =>
            ChartExportOverlayFileLoader.LoadNormalizedJsonAsync(overlayPath));
    }

    [Fact]
    public async Task OverlayFileLoader_Exceeds4MiB_ThrowsInvalidDataException()
    {
        string overlayPath = Path.Combine(_tempRoot, "too_large.json");
        byte[] oversized = new byte[ChartExportOverlayFileLoader.MaxOverlayFileBytes + 1];
        Array.Fill(oversized, (byte)' ');
        await File.WriteAllBytesAsync(overlayPath, oversized);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ChartExportOverlayFileLoader.LoadNormalizedJsonAsync(overlayPath));
    }

    [Fact]
    public async Task OverlayFileLoader_TargetIsDirectory_ThrowsIOExceptionWithoutHostPath()
    {
        string dirPath = Path.Combine(_tempRoot, "overlay_dir");
        Directory.CreateDirectory(dirPath);

        IOException ex = await Assert.ThrowsAsync<IOException>(() =>
            ChartExportOverlayFileLoader.LoadNormalizedJsonAsync(dirPath));

        Assert.DoesNotContain(_tempRoot, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OverlayFileLoader_MissingFile_ThrowsFileNotFoundExceptionWithoutHostPath()
    {
        string missingPath = Path.Combine(_tempRoot, "missing_overlays.json");

        FileNotFoundException ex = await Assert.ThrowsAsync<FileNotFoundException>(() =>
            ChartExportOverlayFileLoader.LoadNormalizedJsonAsync(missingPath));

        Assert.DoesNotContain(_tempRoot, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyDictionary<string, string> ReadMetadataSync(byte[] pngBytes)
        => PngMetadataEncoder.ReadItxtMetadata(pngBytes);
}

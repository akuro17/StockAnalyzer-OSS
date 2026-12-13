#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class PngMetadataEncoderChartExportTests : IDisposable
{
    private static readonly byte[] MinimalValidPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4, 0x89,
        0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41, 0x54,
        0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00, 0x05, 0x00, 0x01,
        0x0D, 0x0A, 0x2D, 0xB4,
        0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44,
        0xAE, 0x42, 0x60, 0x82
    ];

    private readonly string _tempRoot;

    public PngMetadataEncoderChartExportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_png_export_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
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
        catch
        {
            // Ignore temp cleanup errors.
        }
    }

    [Fact]
    public void InjectMetadata_WithoutExtendedFields_EmitsExactGui8KeysOnly()
    {
        var metadata = new ChartImageMetadata
        {
            Symbol = "7203-T",
            CompanyName = "\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA",
            Timeframe = "D1",
            StartDate = new DateTime(2026, 1, 5),
            EndDate = new DateTime(2026, 12, 12),
            IndicatorsSummary = "SMA(25), RSI(14)",
            GeneratedAt = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc)
        };

        byte[] encoded = PngMetadataEncoder.InjectMetadata(MinimalValidPng, metadata);
        IReadOnlyDictionary<string, string> chunks = PngMetadataEncoder.ReadItxtMetadata(encoded);

        Assert.Equal(8, chunks.Count);
        Assert.True(chunks.ContainsKey("Symbol"));
        Assert.True(chunks.ContainsKey("Title"));
        Assert.True(chunks.ContainsKey("Company"));
        Assert.True(chunks.ContainsKey("Timeframe"));
        Assert.True(chunks.ContainsKey("DateRange"));
        Assert.True(chunks.ContainsKey("Indicators"));
        Assert.True(chunks.ContainsKey("Creation Time"));
        Assert.True(chunks.ContainsKey("Software"));
        Assert.False(chunks.ContainsKey("Style"));
        Assert.False(chunks.ContainsKey("StyleHash"));
        Assert.False(chunks.ContainsKey("DataAsOf"));
    }

    [Fact]
    public void InjectMetadata_WithExtendedFields_EmitsAll11KeysAndRoundTripsUtf8()
    {
        string styleHash = ContentHash.OfText("style=UserSettings\n");
        var metadata = new ChartImageMetadata
        {
            Symbol = "7203-T",
            CompanyName = "\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA",
            Timeframe = "D1",
            StartDate = new DateTime(2026, 1, 5),
            EndDate = new DateTime(2026, 12, 12),
            IndicatorsSummary = "SMA(25)",
            GeneratedAt = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc),
            Style = "UserSettings",
            StyleHash = styleHash,
            DataAsOf = "2026-12-12"
        };

        byte[] encoded = PngMetadataEncoder.InjectMetadata(MinimalValidPng, metadata);
        IReadOnlyDictionary<string, string> chunks = PngMetadataEncoder.ReadItxtMetadata(encoded);

        Assert.Equal(11, chunks.Count);
        Assert.Equal("UserSettings", chunks["Style"]);
        Assert.Equal(styleHash, chunks["StyleHash"]);
        Assert.Equal("2026-12-12", chunks["DataAsOf"]);
        Assert.Equal("\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA", chunks["Company"]);
    }

    [Fact]
    public async Task WriteAllBytesIfNotExistsAsync_CreatesNewFileAndRefusesOverwriteWithoutLeavingTmpFiles()
    {
        string targetPath = Path.Combine(_tempRoot, "sub", "7203_D1.png");
        byte[] firstPayload = [1, 2, 3, 4];
        byte[] secondPayload = [9, 8, 7, 6];

        bool created = await AtomicFileWriter.WriteAllBytesIfNotExistsAsync(targetPath, firstPayload);
        bool overwritten = await AtomicFileWriter.WriteAllBytesIfNotExistsAsync(targetPath, secondPayload);

        Assert.True(created);
        Assert.False(overwritten);
        Assert.Equal(firstPayload, await File.ReadAllBytesAsync(targetPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(targetPath)!, "*.tmp"));
    }

    [Fact]
    public async Task WriteAllBytesIfNotExistsAsync_WhenTargetIsExistingDirectory_ThrowsIOException()
    {
        string existingDir = Path.Combine(_tempRoot, "existing_dir");
        Directory.CreateDirectory(existingDir);

        await Assert.ThrowsAsync<IOException>(
            () => AtomicFileWriter.WriteAllBytesIfNotExistsAsync(existingDir, MinimalValidPng));
    }

    [Fact]
    public async Task WriteAllBytesIfNotExistsAsync_WhenCancelled_DoesNotCreateTargetOrLeaveTmpFiles()
    {
        string targetPath = Path.Combine(_tempRoot, "cancelled.png");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AtomicFileWriter.WriteAllBytesIfNotExistsAsync(targetPath, MinimalValidPng, cts.Token));

        Assert.False(File.Exists(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }
}

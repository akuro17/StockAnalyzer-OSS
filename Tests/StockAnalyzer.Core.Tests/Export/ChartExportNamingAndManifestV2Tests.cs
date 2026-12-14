#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class ChartExportNamingAndManifestV2Tests : IDisposable
{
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

    public ChartExportNamingAndManifestV2Tests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "StockAnalyzer_ExportV2Tests_" + Guid.NewGuid().ToString("N"));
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
    public void SanitizeFileNameToken_AppliesNfc_CollapsesUnderscores_Truncates_AndPrefixesReservedNames()
    {
        // Decomposed 'e' + combining acute accent (U+0301) normalizes to U+00E9 (NFC), then replaced with '_'.
        string decomposed = "sma\u0065\u0301_20";
        Assert.Equal("sma_20", ChartExportPathValidator.SanitizeIndicatorId(decomposed));

        // Reserved Windows device names get prefixed with '_'.
        Assert.Equal("_CON", ChartExportPathValidator.SanitizeIndicatorId("CON"));
        Assert.Equal("_com1", ChartExportPathValidator.SanitizeIndicatorId("com1"));
        Assert.Equal("_LPT9", ChartExportPathValidator.SanitizeFileNameSuffix("LPT9"));

        // Max-length truncation: IndicatorId = 48, Suffix = 32.
        string longId = new('a', 60);
        string longSuffix = new('b', 45);
        Assert.Equal(48, ChartExportPathValidator.SanitizeIndicatorId(longId).Length);
        Assert.Equal(32, ChartExportPathValidator.SanitizeFileNameSuffix(longSuffix)!.Length);

        // Reserved prefix respects maxLength even when maxLength equals reserved name length.
        string shortReserved = ChartExportPathValidator.SanitizeFileNameToken("CON", maxLength: 3);
        Assert.True(shortReserved.Length <= 3);
        Assert.Equal("_CO", shortReserved);

        // Empty sanitized result: MCP throws ArgumentException, GUI falls back to "indicator".
        Assert.Throws<ArgumentException>(() => ChartExportPathValidator.SanitizeIndicatorId("!!!"));
        Assert.Equal("indicator", ChartExportPathValidator.SanitizeGuiIndicatorName("!!!"));
        Assert.Throws<ArgumentException>(() => ChartExportPathValidator.SanitizeFileNameSuffix("   "));
    }

    [Theory]
    [InlineData("bad/path")]
    [InlineData("bad\\path")]
    [InlineData("..")]
    [InlineData("a..b")]
    [InlineData("line\nbreak")]
    [InlineData("null\0char")]
    public void SanitizeFileNameSuffix_RejectsControlCharsSeparatorsAndTraversal(string invalidSuffix)
    {
        Assert.False(ChartExportPathValidator.TryValidateRawFileNameSuffix(invalidSuffix, out _));
        Assert.Throws<ArgumentException>(() => ChartExportPathValidator.SanitizeFileNameSuffix(invalidSuffix));
    }

    [Fact]
    public void NamingConventions_McpCliAndGuiStandaloneIndicator_MatchSpec()
    {
        Assert.Equal(
            "7203-T_D1_spark_20261214.png",
            ChartExportPathValidator.BuildChartPngFileName("7203-T", "D1", new DateOnly(2026, 12, 14), "spark"));

        Assert.Equal(
            "7203-T_D1_spark.png",
            ChartExportPathValidator.BuildChartPngFileName("7203-T", "D1", endDate: null, fileNameSuffix: "spark"));

        Assert.Equal(
            "7203-T_D1_ind_rsi_14_compact_20261214.png",
            ChartExportPathValidator.BuildStandaloneIndicatorPngFileName("7203-T", "D1", "rsi(14)", new DateOnly(2026, 12, 14), "compact"));

        Assert.Equal(
            "7203-T-Toyota_Motor-RSI_14-2026-12-14.png",
            ChartExportFileNameGenerator.GenerateStandaloneIndicatorFileName(
                "7203-T",
                "Toyota Motor",
                "RSI(14)",
                new DateTime(2026, 12, 14),
                ImageExportFormat.Png));

        Assert.Equal(
            "7203-T-indicator-2026-12-14.webp",
            ChartExportFileNameGenerator.GenerateStandaloneIndicatorFileName(
                "7203-T",
                null,
                "***",
                new DateTime(2026, 12, 14),
                ImageExportFormat.Webp));

        // Reserved first-segment symbols (e.g. CON.T, LPT1.JP) must be prefixed in both MCP/CLI and GUI builders.
        Assert.Equal(
            "_CON.T_D1.png",
            ChartExportPathValidator.BuildChartPngFileName("CON.T", "D1"));
        Assert.Equal(
            "_LPT1.JP_D1.png",
            ChartExportPathValidator.BuildChartPngFileName("LPT1.JP", "D1"));
        Assert.Equal(
            "_CON.T-RSI_14-2026-12-14.png",
            ChartExportFileNameGenerator.GenerateStandaloneIndicatorFileName(
                "CON.T",
                null,
                "RSI(14)",
                new DateTime(2026, 12, 14),
                ImageExportFormat.Png));
        Assert.Equal(
            "_LPT1.JP-SMA_20-2026-12-14.png",
            ChartExportFileNameGenerator.GenerateStandaloneIndicatorFileName(
                "LPT1.JP",
                null,
                "SMA(20)",
                new DateTime(2026, 12, 14),
                ImageExportFormat.Png));

        // NFD decomposed sequence normalizes to NFC in SanitizeComponent.
        string nfd = "Cafe\u0301";
        string nfc = nfd.Normalize(NormalizationForm.FormC);
        Assert.Equal(nfc, ChartExportFileNameGenerator.SanitizeComponent(nfd));
    }

    [Fact]
    public void PreFlightCollisionCheck_OrdinalIgnoreCase_ThrowsForMcpCli_AndDeduplicatesForGui()
    {
        string[] colliding = { "7203_D1.png", "7203_d1.png", "7203_D1.PNG" };

        Assert.Throws<ArgumentException>(() => ChartExportPathValidator.ValidateNoFileNameCollisions(colliding));

        IReadOnlyList<string> guiNames = ChartExportFileNameGenerator.ResolveGuiUniqueFileNames(colliding);
        Assert.Equal(new[] { "7203_D1.png", "7203_d1_2.png", "7203_D1_3.PNG" }, guiNames);
    }

    [Fact]
    public async Task WriteGateway_InterfaceDims_WorkOnMinimalStub()
    {
        IChartExportWriteGateway stub = new MinimalWriteGatewayStub(_exportRoot);

        ChartExportManifestSnapshot snapshot = await stub.ReadManifestSnapshotAsync("sub", "manifest.json");
        Assert.Equal(ChartExportManifestReadStatus.NotFound, snapshot.Status);
        Assert.Equal("sub/manifest.json", snapshot.RelativeKey);

        ChartExportImageVerificationResult verification = await stub.VerifyExistingImageAsync("sub", "7203_D1.png");
        Assert.False(verification.IsValidNonEmptyFile);
        Assert.Equal(0L, verification.FileSizeBytes);
    }

    [Fact]
    public async Task FileGateway_MaxManifestBytesDi_CorruptRebuild_FileInfoZeroByte_AndS07Json()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileChartExportWriteGateway(_exportRoot, maxManifestBytes: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileChartExportWriteGateway(_exportRoot, maxManifestBytes: -10));

        var smallCapGateway = new FileChartExportWriteGateway(_exportRoot, maxManifestBytes: 64);
        Assert.Equal(64, smallCapGateway.MaxManifestSizeBytes);

        // Write an oversized manifest (> 64 bytes) and verify Phase 0 reports SizeLimitExceeded.
        string manifestPath = Path.Combine(_exportRoot, "manifest.json");
        await File.WriteAllTextAsync(manifestPath, new string(' ', 128), new UTF8Encoding(false));
        ChartExportManifestSnapshot oversized = await smallCapGateway.ReadManifestSnapshotAsync(null);
        Assert.Equal(ChartExportManifestReadStatus.SizeLimitExceeded, oversized.Status);

        // Corrupt JSON: Phase 0 reports Corrupt; Merge with RebuildOnCorrupt=false throws; RebuildOnCorrupt=true rebuilds.
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        await File.WriteAllTextAsync(manifestPath, "{broken_json", new UTF8Encoding(false));
        ChartExportManifestSnapshot corruptSnap = await gateway.ReadManifestSnapshotAsync(null);
        Assert.Equal(ChartExportManifestReadStatus.Corrupt, corruptSnap.Status);

        var entry = new ChartExportManifestEntry
        {
            RelativeKey = "7203_D1.png",
            Symbol = "7203-T",
            Status = FileChartExportWriteGateway.StatusSucceeded,
            Timeframe = "D1",
            Style = "UserSettings",
            StyleHash = "hash123",
            DataAsOf = "2026-12-14",
            BytesWritten = MinimalPngBytes.Length,
            SourceDailyAsOf = "2026-12-14",
            FirstBarDate = "2026-09-18",
            LastBarDate = "2026-12-14",
            BarCountDrawn = 60,
            RequestedBarCount = 60,
            NormalizationMode = "Index100",
            BaseDate = "2026-09-18",
            BaseClose = 2500.5m,
            LastClose = 2625.0m,
            IndicatorId = null,
            Warnings = new[] { "OVERPLOTTED_SERIES" },
        };

        await Assert.ThrowsAsync<ChartExportManifestCorruptException>(() =>
            gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.Merge,
                Entries = new[] { entry },
                RebuildOnCorrupt = false,
            }));

        ChartExportManifestWriteResult rebuilt = await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Merge,
            Entries = new[] { entry },
            RebuildOnCorrupt = true,
        });

        Assert.True(rebuilt.ManifestWritten);
        Assert.True(rebuilt.CorruptManifestRebuilt);
        Assert.Equal(FileChartExportWriteGateway.CorruptManifestRebuiltWarningCode, rebuilt.WarningCode);

        // Verify BOM-free UTF-8, LF-only, S-07 fields present, null IndicatorId omitted.
        byte[] rawManifest = await File.ReadAllBytesAsync(manifestPath);
        Assert.False(rawManifest.Length >= 3 && rawManifest[0] == 0xEF && rawManifest[1] == 0xBB && rawManifest[2] == 0xBF);
        Assert.DoesNotContain((byte)'\r', rawManifest);

        string jsonText = Encoding.UTF8.GetString(rawManifest);
        Assert.Contains("\"sourceDailyAsOf\": \"2026-12-14\"", jsonText, StringComparison.Ordinal);
        Assert.Contains("\"barCountDrawn\": 60", jsonText, StringComparison.Ordinal);
        Assert.Contains("\"baseClose\": 2500.5", jsonText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"indicatorId\"", jsonText, StringComparison.Ordinal);

        // Phase 0 snapshot now succeeds.
        ChartExportManifestSnapshot validSnap = await gateway.ReadManifestSnapshotAsync(null);
        Assert.Equal(ChartExportManifestReadStatus.Found, validSnap.Status);
        Assert.NotNull(validSnap.Document);
        Assert.Single(validSnap.Document!.Entries);

        // Phase 1 FileInfo verification: 0-byte file is invalid, non-empty PNG is valid.
        string zeroBytePng = Path.Combine(_exportRoot, "empty.png");
        await File.WriteAllBytesAsync(zeroBytePng, Array.Empty<byte>());
        ChartExportImageVerificationResult zeroCheck = await gateway.VerifyExistingImageAsync(null, "empty.png");
        Assert.False(zeroCheck.IsValidNonEmptyFile);
        Assert.Equal(0L, zeroCheck.FileSizeBytes);

        await gateway.WriteImageAsync(new ChartExportImageWriteRequest
        {
            FileName = "7203_D1.png",
            PngBytes = MinimalPngBytes,
            Overwrite = true,
        });
        ChartExportImageVerificationResult nonEmptyCheck = await gateway.VerifyExistingImageAsync(null, "7203_D1.png");
        Assert.True(nonEmptyCheck.IsValidNonEmptyFile);
        Assert.Equal(MinimalPngBytes.Length, nonEmptyCheck.FileSizeBytes);

        // Must 1: Phase 2 write size cap rejects oversized manifest without creating the file.
        string cappedSubdir = "capped";
        string cappedManifestPath = Path.Combine(_exportRoot, cappedSubdir, "manifest.json");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            smallCapGateway.WriteManifestAsync(new ChartExportManifestWriteRequest
            {
                Subdir = cappedSubdir,
                Mode = ChartExportManifestMode.CliSingle,
                Entries = new[] { entry },
            }));
        Assert.False(File.Exists(cappedManifestPath));

        // Should 3: Undefined manifest mode throws ArgumentOutOfRangeException; whitespace-only manifestFileName throws ArgumentException.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
            {
                Mode = (ChartExportManifestMode)99,
                Entries = new[] { entry },
            }));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            gateway.ReadManifestSnapshotAsync(null, "   "));
    }

    [Fact]
    public async Task FileGateway_ParallelNonNestedPhaseWrites_CompleteWithoutDeadlock()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        // Phase 0 read -> Phase 1 parallel image writes -> Phase 2 manifest write.
        _ = await gateway.ReadManifestSnapshotAsync("batch");

        Task<ChartExportImageWriteResult>[] writeTasks = Enumerable.Range(1, 8)
            .Select(i => gateway.WriteImageAsync(new ChartExportImageWriteRequest
            {
                Subdir = "batch",
                FileName = $"sym_{i}.png",
                PngBytes = MinimalPngBytes,
                Overwrite = true,
            }))
            .ToArray();

        ChartExportImageWriteResult[] results = await Task.WhenAll(writeTasks);
        Assert.All(results, r => Assert.Equal(ChartExportWriteStatus.Succeeded, r.Status));

        ChartExportManifestEntry[] entries = results.Select((r, idx) => new ChartExportManifestEntry
        {
            RelativeKey = r.RelativeKey,
            Symbol = $"SYM{idx + 1}",
            Status = FileChartExportWriteGateway.StatusSucceeded,
            BytesWritten = r.BytesWritten,
        }).ToArray();

        ChartExportManifestWriteResult manifestResult = await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Subdir = "batch",
            Mode = ChartExportManifestMode.Merge,
            Entries = entries,
        });

        Assert.True(manifestResult.ManifestWritten);
        Assert.Equal(8, manifestResult.EntryCount);
    }

    private sealed class MinimalWriteGatewayStub : IChartExportWriteGateway
    {
        public MinimalWriteGatewayStub(string exportRootDirectory)
            => ExportRootDirectory = exportRootDirectory;

        public string ExportRootDirectory { get; }

        public bool TryPrecheckExistingImage(string? subdir, string fileName, out string relativeKey)
        {
            relativeKey = string.IsNullOrEmpty(subdir) ? fileName : $"{subdir}/{fileName}";
            return false;
        }

        public Task<ChartExportImageWriteResult> WriteImageAsync(ChartExportImageWriteRequest request, CancellationToken ct = default)
            => throw new NotImplementedException();

        public Task<ChartExportManifestWriteResult> WriteManifestAsync(ChartExportManifestWriteRequest request, CancellationToken ct = default)
            => throw new NotImplementedException();

        public Task<ChartExportManifestWriteResult> TryWriteAbortedManifestAsync(
            ChartExportManifestWriteRequest request,
            IEnumerable<string>? tempFilesToCleanup = null,
            CancellationToken ct = default)
            => throw new NotImplementedException();
    }
}

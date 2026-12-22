#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

/// <summary>
/// Contract tests for CMT04: trustworthy rendering evidence schema, priority lattice,
/// schema-1 backward compatibility, 1,500-entry size feasibility, and exact 4 MiB boundary enforcement.
/// </summary>
public sealed class ChartRenderEvidenceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _exportRoot;

    public ChartRenderEvidenceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "StockAnalyzer_EvidenceTests_" + Guid.NewGuid().ToString("N"));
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
    public void MissingReasonPriorityLattice_SelectsStrictPrecedenceOrder()
    {
        Assert.Equal(
            ChartMissingReasonCodes.ConstituentUnreadable,
            ChartMissingReasonCodes.ResolveByPriority(
                ChartMissingReasonCodes.InsufficientRequestedBars,
                ChartMissingReasonCodes.AsOfNoBars,
                ChartMissingReasonCodes.StrictAlignmentEmpty,
                ChartMissingReasonCodes.QualityThresholdRejected,
                ChartMissingReasonCodes.ConstituentMissing,
                ChartMissingReasonCodes.ConstituentUnreadable));

        Assert.Equal(
            ChartMissingReasonCodes.QualityThresholdRejected,
            ChartMissingReasonCodes.ResolveByPriority(
                null,
                ChartMissingReasonCodes.InsufficientRequestedBars,
                ChartMissingReasonCodes.StrictAlignmentEmpty,
                ChartMissingReasonCodes.QualityThresholdRejected));

        Assert.Equal(
            ChartMissingReasonCodes.AsOfNoBars,
            ChartMissingReasonCodes.ResolveByPriority(
                "unknown_reason",
                ChartMissingReasonCodes.InsufficientRequestedBars,
                ChartMissingReasonCodes.AsOfNoBars));

        Assert.Null(ChartMissingReasonCodes.ResolveByPriority(null, "other_reason"));
    }

    [Fact]
    public void WriteManifestAsync_1500EntriesOrdinaryAndSyntheticWithWarnings_FitInside4MiBCap()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var timestamp = new DateTimeOffset(2026, 12, 21, 7, 0, 0, TimeSpan.Zero);

        var ordinaryEntries = new List<ChartExportManifestEntry>(1500);
        for (int i = 0; i < 1500; i++)
        {
            string sym = FormattableString.Invariant($"{1000 + i}-T");
            ordinaryEntries.Add(new ChartExportManifestEntry
            {
                RelativeKey = FormattableString.Invariant($"ord/{sym}_D1.png"),
                Symbol = sym,
                Status = FileChartExportWriteGateway.StatusSucceeded,
                Timeframe = "D1",
                Style = "UserSettings",
                StyleHash = new string('a', 64),
                DataAsOf = "2026-12-20",
                BytesWritten = 4200,
                UpdatedAtUtc = timestamp,
                SourceDailyAsOf = "2026-12-20",
                FirstBarDate = "2026-09-01",
                LastBarDate = "2026-12-20",
                BarCountDrawn = 60,
                RequestedBarCount = 60,
                PriceAdjustment = ChartPriceAdjustmentEvidence.Unknown,
                RenderConditions = new ChartRenderConditionsEvidence("#F7EEE3", "CloseLine", "Sparkline", "Index100", "Dark"),
            });
        }

        var ordTask = gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Subdir = "ord",
            Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = timestamp,
            Entries = ordinaryEntries,
        });
        ordTask.GetAwaiter().GetResult();

        long ordBytes = new FileInfo(Path.Combine(_exportRoot, "ord", "manifest.json")).Length;
        Assert.InRange(ordBytes, 1, FileChartExportWriteGateway.MaxManifestBytes);

        // Synthetic with warnings: 1500 entries with DerivedFrom + off-list warning
        var synthEntries = new List<ChartExportManifestEntry>(1500);
        for (int i = 0; i < 1500; i++)
        {
            string left = FormattableString.Invariant($"{1000 + i}-T");
            string right = FormattableString.Invariant($"{3000 + i}-T");
            string exprStr = FormattableString.Invariant($"{left} * {right}");
            synthEntries.Add(new ChartExportManifestEntry
            {
                RelativeKey = FormattableString.Invariant($"syn/{left}___{right}__h1234abcd_D1.png"),
                Symbol = exprStr,
                Status = FileChartExportWriteGateway.StatusSucceeded,
                Timeframe = "D1",
                Style = "UserSettings",
                StyleHash = new string('b', 64),
                DataAsOf = "2026-12-20",
                BytesWritten = 4500,
                UpdatedAtUtc = timestamp,
                SourceDailyAsOf = "2026-12-20",
                FirstBarDate = "2026-09-01",
                LastBarDate = "2026-12-20",
                BarCountDrawn = 60,
                RequestedBarCount = 60,
                Warnings = new[] { "Off-list constituent symbol used via allowUnregistered." },
                PriceAdjustment = ChartPriceAdjustmentEvidence.Unknown,
                DerivedFrom = new ChartDerivedFromEvidence(exprStr, "*", left, right, ChartDerivedFromEvidence.StrictInnerJoinMode, left, "2026-12-20", "2026-12-20"),
                RenderConditions = new ChartRenderConditionsEvidence("#FFFFFF", "Candlestick", null, "None", "Light"),
            });
        }

        gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Subdir = "syn",
            Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = timestamp,
            Entries = synthEntries,
        }).GetAwaiter().GetResult();

        long synBytes = new FileInfo(Path.Combine(_exportRoot, "syn", "manifest.json")).Length;
        Assert.InRange(synBytes, 1, FileChartExportWriteGateway.MaxManifestBytes);
    }

    [Fact]
    public async Task WriteManifestAsync_ExactMaxManifestBytesSucceeds_PlusOneByteFailsWithoutOverwritingPriorFiles()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var ts = new DateTimeOffset(2026, 12, 21, 7, 0, 0, TimeSpan.Zero);

        byte[] priorPng = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };
        await gateway.WriteImageAsync(new ChartExportImageWriteRequest
        {
            FileName = "7203_D1.png",
            Subdir = "cap",
            PngBytes = priorPng,
            Overwrite = true,
        });

        await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Subdir = "cap",
            Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = ts,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "cap/7203_D1.png",
                    Symbol = "7203-T",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = priorPng.Length,
                },
            },
        });

        string manifestPath = Path.Combine(_exportRoot, "cap", "manifest.json");
        string initialManifestText = await File.ReadAllTextAsync(manifestPath);

        // Measure base size of a candidate multi-entry manifest and pad last entry's Reason to hit EXACT 4,194,304 vs 4,194,305 bytes.
        List<ChartExportManifestEntry> BuildPaddedEntries(int padLength)
        {
            var list = new List<ChartExportManifestEntry>(1400);
            for (int i = 0; i < 1400; i++)
            {
                list.Add(new ChartExportManifestEntry
                {
                    RelativeKey = FormattableString.Invariant($"cap/{1000 + i}_D1.png"),
                    Symbol = FormattableString.Invariant($"{1000 + i}-T"),
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 1000,
                    PriceAdjustment = ChartPriceAdjustmentEvidence.Unknown,
                });
            }

            list[^1] = list[^1] with { Reason = new string('X', padLength) };
            return list;
        }

        // First probe JSON size with a 1-char reason via temporary gateway with large cap
        string probeRoot = Path.Combine(_tempRoot, "Probe");
        Directory.CreateDirectory(probeRoot);
        var probeGateway = new FileChartExportWriteGateway(probeRoot, maxManifestBytes: 10 * 1024 * 1024);
        await probeGateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = ts,
            Entries = BuildPaddedEntries(1),
        });
        long baseSize = new FileInfo(Path.Combine(probeRoot, "manifest.json")).Length;
        int exactPad = (int)(FileChartExportWriteGateway.MaxManifestBytes - baseSize + 1);

        // Exactly MaxManifestBytes (4,194,304) MUST succeed
        await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Subdir = "cap",
            Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = ts,
            Entries = BuildPaddedEntries(exactPad),
        });
        Assert.Equal(FileChartExportWriteGateway.MaxManifestBytes, new FileInfo(manifestPath).Length);
        string acceptedText = await File.ReadAllTextAsync(manifestPath);

        // MaxManifestBytes + 1 (4,194,305) MUST reject cleanly without modifying manifest.json or PNG
        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Subdir = "cap",
            Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = ts,
            Entries = BuildPaddedEntries(exactPad + 1),
        }));

        Assert.Equal(acceptedText, await File.ReadAllTextAsync(manifestPath));
        Assert.NotEqual(initialManifestText, acceptedText);
        Assert.Equal(priorPng, await File.ReadAllBytesAsync(Path.Combine(_exportRoot, "cap", "7203_D1.png")));
    }

    [Fact]
    public async Task LegacySchema1Manifest_WithoutEvidenceFields_DeserializesCleanlyAndDoesNotBackfill()
    {
        string legacyDir = Path.Combine(_exportRoot, "legacy");
        Directory.CreateDirectory(legacyDir);
        string legacyJson = """
            {
              "schemaVersion": 1,
              "generatedAtUtc": "2026-12-10T00:00:00Z",
              "aborted": false,
              "entries": [
                {
                  "relativeKey": "legacy/MSFT_D1.png",
                  "symbol": "MSFT",
                  "status": "succeeded",
                  "timeFrame": "D1",
                  "style": "UserSettings",
                  "styleHash": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                  "dataAsOf": "2026-12-09",
                  "bytesWritten": 512,
                  "sourceDailyAsOf": "2026-12-09",
                  "requestedBarCount": 60
                }
              ]
            }
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(legacyDir, "manifest.json"), legacyJson + "\n", new UTF8Encoding(false));

        var gateway = new FileChartExportWriteGateway(_exportRoot);
        ChartExportManifestSnapshot snap = await gateway.ReadManifestSnapshotAsync("legacy");
        Assert.Equal(ChartExportManifestReadStatus.Found, snap.Status);
        Assert.NotNull(snap.Document);
        Assert.Equal(1, snap.Document!.SchemaVersion);
        ChartExportManifestEntry entry = Assert.Single(snap.Document.Entries);
        Assert.Null(entry.PriceAdjustment);
        Assert.Null(entry.DerivedFrom);
        Assert.Null(entry.RenderConditions);
        Assert.Null(entry.MissingReason);
    }
}

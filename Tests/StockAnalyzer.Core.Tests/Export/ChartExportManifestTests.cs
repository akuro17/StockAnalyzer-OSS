#nullable enable

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class ChartExportManifestTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _exportRoot;

    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    private static readonly DateTimeOffset GateTime = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    private sealed record ProbeRow(string RelativeKey, string Symbol, string TimeFrame, string? IndicatorId,
        int TargetOrdinal, int UnitIndex, string Status, string? ReasonCode);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Preflight_V1OldReaderReadsAndMergesIdentically(int shape)
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        ChartExportManifestEntry original = ProbeEntry(0, false, false);
        await gateway.WriteManifestAsync(new() { Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = GateTime, Entries = new[] { original } });
        string path = Path.Combine(_exportRoot, "manifest.json");
        byte[] clean = await File.ReadAllBytesAsync(path);
        var rows = shape == 2 ? new[] { ProbeException(1, false, true) } : Array.Empty<ProbeRow>();
        if (shape != 0) await File.WriteAllBytesAsync(path, WithProbeRows(clean, rows));
        ChartExportManifestSnapshot snapshot = await gateway.ReadManifestSnapshotAsync(null);
        Assert.Equal(ChartExportManifestReadStatus.Found, snapshot.Status);
        Assert.Equal(original, Assert.Single(snapshot.Document!.Entries));
        ChartExportManifestEntry next = ProbeEntry(3, false, false);
        ChartExportManifestWriteResult result = await gateway.WriteManifestAsync(new()
        {
            Mode = ChartExportManifestMode.Merge, GeneratedAtUtc = GateTime,
            Entries = new[] { original with { Status = "skipped", BytesWritten = 0 }, next },
        });
        Assert.True(result.ManifestWritten);
        Assert.Equal(new[] { original, next }, (await gateway.ReadManifestSnapshotAsync(null)).Document!.Entries);
        // Older writers may discard unknown data; clean writes need not preserve it.
    }

    [Theory]
    [InlineData(3039, 132, 0, false)]
    [InlineData(1784, 33, 1354, false)]
    [InlineData(0, 3171, 0, false)]
    [InlineData(0, 3171, 0, true)]
    public async Task Preflight_ExactProjectedBytes(int succeeded, int failed, int outstanding, bool longest)
    {
        int total = checked(succeeded + failed + outstanding);
        Assert.Equal(3171, total);
        var entries = new ChartExportManifestEntry[succeeded + failed];
        var rows = new ProbeRow[failed + outstanding];
        for (int i = 0; i < entries.Length; i++) entries[i] = ProbeEntry(i, i >= succeeded, longest);
        for (int i = 0; i < rows.Length; i++) rows[i] = ProbeException(i + succeeded, longest, i < failed);
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        await gateway.WriteManifestAsync(new() { Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = GateTime, Aborted = outstanding != 0,
            AbortReason = outstanding != 0 ? "Batch export was cancelled." : null, Entries = entries });
        string path = Path.Combine(_exportRoot, "manifest.json");
        byte[] clean = await File.ReadAllBytesAsync(path);
        byte[] proposed = WithProbeRows(clean, rows);
        using var doc = JsonDocument.Parse(proposed);
        Assert.Equal(entries.Length, doc.RootElement.GetProperty("entries").GetArrayLength());
        Assert.Equal(rows.Length, doc.RootElement.GetProperty("lastRunExceptions").GetArrayLength());
        Assert.DoesNotContain((byte)13, proposed); Assert.Equal(10, proposed[^1]);
        _output.WriteLine($"succeeded={succeeded} failed={failed} outstanding={outstanding} longest={longest} prior={clean.Length} projected={proposed.Length} cap={gateway.MaxManifestSizeBytes}");
        Assert.True(proposed.Length <= gateway.MaxManifestSizeBytes, $"Measured {proposed.Length} > {gateway.MaxManifestSizeBytes}");
        await File.WriteAllBytesAsync(path, proposed);
        Assert.Equal(entries.Length, (await gateway.ReadManifestSnapshotAsync(null)).Document!.Entries.Count);
        var actualRows = Array.ConvertAll(rows, r => new ChartExportExceptionTarget(r.RelativeKey, r.Symbol,
            r.TimeFrame, r.IndicatorId, r.TargetOrdinal, r.UnitIndex, r.Status, r.ReasonCode));
        await gateway.WriteManifestAsync(new() { Mode = ChartExportManifestMode.CliSingle,
            GeneratedAtUtc = GateTime, Aborted = outstanding != 0,
            AbortReason = outstanding != 0 ? "Batch export was cancelled." : null,
            Entries = entries, LastRunExceptions = actualRows });
        Assert.Equal(proposed, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task SuccessiveMerges_ReplaceExceptionRowsAndCleanSkipOmitsThem()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var clean = ProbeEntry(0, false, false);
        var request = new ChartExportManifestWriteRequest { Mode = ChartExportManifestMode.Merge,
            GeneratedAtUtc = GateTime, Entries = new[] { clean }};
        await gateway.WriteManifestAsync(request);
        for (int i = 1; i <= 2; i++)
        {
            var failed = ProbeEntry(i, true, false);
            var row = new ChartExportExceptionTarget(failed.RelativeKey, failed.Symbol, failed.Timeframe!, null, 0, 0,
                "failed", failed.Reason);
            await gateway.WriteManifestAsync(request with { Entries = new[] { failed }, LastRunExceptions = new[] { row } });
            var saved = (await gateway.ReadManifestSnapshotAsync(null)).Document!;
            Assert.Equal(row, Assert.Single(saved.LastRunExceptions!));
            Assert.Equal(i + 1, saved.Entries.Count);
        }
        await gateway.WriteManifestAsync(request with { Entries = new[] { clean with { Status = "skipped", BytesWritten = 0 } } });
        string path = Path.Combine(_exportRoot, "manifest.json");
        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
        Assert.False(json.RootElement.TryGetProperty("lastRunExceptions", out _));
        var snapshot = (await gateway.ReadManifestSnapshotAsync(null)).Document!;
        Assert.Equal(3, snapshot.Entries.Count);
        Assert.Contains(clean, snapshot.Entries);
    }

    [Fact]
    public async Task Preflight_EscapedMaximumIdentifiersAreNotGuaranteedToFit()
    {
        const int units = 3171;
        var entries = new ChartExportManifestEntry[units];
        var rows = new ProbeRow[units];
        string sub = new string('\u754c', ChartExportPathValidator.MaxSubdirSegmentLength);
        string folder = sub + "/" + sub;
        Assert.True(ChartExportPathValidator.TryValidateSubdir(folder, out string[] dirs, out _));
        string indicator = new string('I', ChartExportPathValidator.MaxIndicatorIdLength);
        string suffix = new string('X', ChartExportPathValidator.MaxFileNameSuffixLength);
        for (int i = 0; i < units; i++)
        {
            var seed = ProbeEntry(i, true, false);
            string symbol = seed.Symbol.PadRight(StockAnalyzer.Core.Models.TickerSymbol.MaxLength, '\u754c');
            Assert.True(StockAnalyzer.Core.Models.TickerSymbol.IsWellFormed(symbol));
            string file = ChartExportPathValidator.BuildStandaloneIndicatorPngFileName(symbol, seed.Timeframe!,
                indicator, new DateOnly(2026, 12, 29), suffix);
            string key = ChartExportPathValidator.BuildRelativeKey(dirs, file);
            Assert.True(ChartExportPathValidator.TryValidateRelativeKey(key));
            entries[i] = seed with { Symbol = symbol, IndicatorId = indicator, RelativeKey = key };
            rows[i] = new(key, symbol, seed.Timeframe!, indicator, 0, i, "failed", seed.Reason);
        }

        // The existing writer enforces its cap before returning bytes. Serialize sorted partitions with
        // the unchanged gateway, then join only complete raw entry spans in the exact same outer document.
        Array.Sort(entries, (left, right) => string.CompareOrdinal(left.RelativeKey, right.RelativeKey));
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var request = new ChartExportManifestWriteRequest { Mode = ChartExportManifestMode.CliSingle,
            Entries = entries, GeneratedAtUtc = GateTime };
        string path = Path.Combine(_exportRoot, "manifest.json");
        var complete = new StringBuilder();
        const string begin = "\"entries\": [\n";
        const string end = "\n  ]\n}\n";
        for (int start = 0; start < units; start += 400)
        {
            var part = entries[start..Math.Min(start + 400, units)];
            await gateway.WriteManifestAsync(request with { Entries = part });
            string chunk = await File.ReadAllTextAsync(path);
            int first = chunk.IndexOf(begin, StringComparison.Ordinal) + begin.Length;
            Assert.True(first >= begin.Length); Assert.EndsWith(end, chunk, StringComparison.Ordinal);
            if (start == 0) complete.Append(chunk.AsSpan(0, first)); else complete.Append(",\n");
            complete.Append(chunk.AsSpan(first, chunk.Length - end.Length - first));
        }
        complete.Append(end);
        byte[] baseBytes = Encoding.UTF8.GetBytes(complete.ToString());
        byte[] proposed = WithProbeRows(baseBytes, rows);
        byte[] previous = await File.ReadAllBytesAsync(path);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.WriteManifestAsync(request));
        Assert.Contains($"({baseBytes.Length} bytes)", ex.Message, StringComparison.Ordinal);
        Assert.Equal(previous, await File.ReadAllBytesAsync(path));
        _output.WriteLine($"max escaped: base={baseBytes.Length}, candidate={proposed.Length}, cap={gateway.MaxManifestSizeBytes}, unchanged previous={previous.Length}");
        await File.WriteAllBytesAsync(path, proposed);
        Assert.Equal(ChartExportManifestReadStatus.SizeLimitExceeded, (await gateway.ReadManifestSnapshotAsync(null)).Status);
    }

    [Fact]
    public async Task Preflight_ExactReadWriteAndNearFullMergeCaps()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var original = ProbeEntry(0, false, false);
        var request = new ChartExportManifestWriteRequest { Mode = ChartExportManifestMode.Merge,
            GeneratedAtUtc = GateTime, Entries = new[] { original }};
        string path = Path.Combine(_exportRoot, "manifest.json");
        await gateway.WriteManifestAsync(request);
        byte[] raw = await File.ReadAllBytesAsync(path);
        byte[] proposed = WithProbeRows(raw, new[] { ProbeException(1, false, false) });
        int n = proposed.Length;
        await gateway.WriteManifestAsync(request with { Entries = new[] { original with { Reason = "" } } });
        int emptyReasonBytes = (await File.ReadAllBytesAsync(path)).Length;
        foreach (int cap in new[] { n, n + 1, n - 1 })
        {
            var bounded = new FileChartExportWriteGateway(_exportRoot, cap);
            await File.WriteAllBytesAsync(path, proposed);
            Assert.Equal(cap >= n ? ChartExportManifestReadStatus.Found : ChartExportManifestReadStatus.SizeLimitExceeded,
                (await bounded.ReadManifestSnapshotAsync(null)).Status);
            Assert.Equal(proposed, await File.ReadAllBytesAsync(path));
            await File.WriteAllBytesAsync(path, raw);
            // The unmodified writer cannot emit the proposed field. Match N with an existing text field;
            // the cap is applied to final serialized bytes, not entry or text counts.
            int pad = n - emptyReasonBytes;
            var enlarged = request with { Entries = new[] { original with { Reason = new string('p', pad) } } };
            if (cap < n)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => bounded.WriteManifestAsync(enlarged));
                Assert.Equal(raw, await File.ReadAllBytesAsync(path));
            }
            else
            {
                Assert.True((await bounded.WriteManifestAsync(enlarged)).ManifestWritten);
                Assert.Equal(n, (await File.ReadAllBytesAsync(path)).Length);
            }
            _output.WriteLine($"cap={cap} N={n} read/write={(cap >= n ? "accepted" : "rejected, prior unchanged")}");
        }
        int full = gateway.MaxManifestSizeBytes;
        var fullRequest = request with { Entries = new[] { original with { Reason = new string('p', full - emptyReasonBytes) } } };
        await gateway.WriteManifestAsync(fullRequest);
        byte[] previous = await File.ReadAllBytesAsync(path);
        Assert.Equal(full, previous.Length);
        int wouldBe = WithProbeRows(previous, new[] { ProbeException(1, false, false) }).Length;
        Assert.True(wouldBe > full);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.WriteManifestAsync(
            request with { Entries = new[] { ProbeEntry(1, true, false) } }));
        Assert.Equal(previous, await File.ReadAllBytesAsync(path));
        _output.WriteLine($"prior={previous.Length} plus exception only={wouldBe}; existing merged-write error: {ex.Message}");
    }

    private static byte[] WithProbeRows(byte[] baseline, ProbeRow[] rows)
    {
        // Preserve the gateway's byte-exact real entry encoding, including dates. The probe supplies
        // only the new last property, using the same indented System.Text.Json camel-case formatting.
        Assert.Equal((byte)'}', baseline[^2]);
        var options = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        string tail = JsonSerializer.Serialize(new { lastRunExceptions = rows }, options).Replace("\r", "", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(baseline, 0, baseline.Length - 3) + "," + tail.Substring(1) + "\n");
    }

    private static ProbeRow ProbeException(int i, bool longest, bool failed)
    {
        var entry = ProbeEntry(i, failed, longest);
        return new(entry.RelativeKey, entry.Symbol, entry.Timeframe!, entry.IndicatorId, 0, i,
            failed ? "failed" : "unprocessed", failed ? StockAnalyzer.Core.Services.OhlcQuarantinedSymbolException.ReasonCode : null);
    }

    private static ChartExportManifestEntry ProbeEntry(int i, bool failed, bool longest)
    {
        string symbol = FormattableString.Invariant($"S{i / 3:D4}");
        if (longest) symbol = symbol.PadRight(StockAnalyzer.Core.Models.TickerSymbol.MaxLength, 'Z');
        Assert.True(StockAnalyzer.Core.Models.TickerSymbol.IsWellFormed(symbol));
        string tf = (i % 3) switch { 0 => "D1", 1 => "W1", _ => "MN1" };
        string? indicator = longest ? new string('I', ChartExportPathValidator.MaxIndicatorIdLength) : null;
        string file = longest ? ChartExportPathValidator.BuildStandaloneIndicatorPngFileName(symbol, tf, indicator!,
            new DateOnly(2026, 12, 29), new string('X', ChartExportPathValidator.MaxFileNameSuffixLength))
            : ChartExportPathValidator.BuildChartPngFileName(symbol, tf);
        string key = longest ? ChartExportPathValidator.BuildRelativeKey(new[] {
            new string('A', ChartExportPathValidator.MaxSubdirSegmentLength), new string('B', ChartExportPathValidator.MaxSubdirSegmentLength) }, file) : file;
        Assert.True(ChartExportPathValidator.TryValidateRelativeKey(key));
        var entry = new ChartExportManifestEntry { RelativeKey = key, Symbol = symbol, Timeframe = tf,
            Style = "UserSettings", Status = failed ? "failed" : "succeeded", UpdatedAtUtc = GateTime,
            Reason = failed ? StockAnalyzer.Core.Services.OhlcQuarantinedSymbolException.ReasonCode : null,
            IndicatorId = indicator };
        return failed ? entry : entry with { BytesWritten = 18642, StyleHash = new string('a', 64), DataAsOf = "2026-12-29",
            SourceDailyAsOf = "2026-12-29", FirstBarDate = "2026-01-05", LastBarDate = "2026-12-29",
            BarCountDrawn = 120, RequestedBarCount = 120, LastClose = 187.50m,
            PriceAdjustment = ChartPriceAdjustmentEvidence.Unknown,
            RenderConditions = new ChartRenderConditionsEvidence("#FFFFFF", "Candlestick", null, "None", "Light") };
    }

    public ChartExportManifestTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "StockAnalyzer_ManifestTests_" + Guid.NewGuid().ToString("N"));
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
    public async Task WriteManifestAsync_UniqueMode_WritesBomFreeLfJsonWithDistinctNames()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var timestamp = new DateTimeOffset(2026, 12, 12, 12, 34, 56, TimeSpan.Zero);

        var request = new ChartExportManifestWriteRequest
        {
            Subdir = "batch",
            Mode = ChartExportManifestMode.Unique,
            GeneratedAtUtc = timestamp,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "batch/7203.png",
                    Symbol = "7203",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 1234,
                },
            },
        };

        ChartExportManifestWriteResult first = await gateway.WriteManifestAsync(request);
        ChartExportManifestWriteResult second = await gateway.WriteManifestAsync(request);

        Assert.True(first.ManifestWritten);
        Assert.True(second.ManifestWritten);
        Assert.NotEqual(first.RelativeKey, second.RelativeKey);
        Assert.StartsWith("batch/manifest_20261212T123456Z_", first.RelativeKey, StringComparison.Ordinal);
        Assert.EndsWith(".json", first.RelativeKey, StringComparison.Ordinal);

        string fullPath = Path.Combine(_exportRoot, first.RelativeKey.Replace('/', Path.DirectorySeparatorChar));
        byte[] raw = await File.ReadAllBytesAsync(fullPath);

        // Verify BOM-free UTF-8 and LF-only line endings.
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);
        string text = Encoding.UTF8.GetString(raw);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteManifestAsync_UniqueModeExplicitNameCollision_ThrowsIOExceptionWithoutOverwriting()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var request = new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Unique,
            ManifestFileName = "custom_manifest.json",
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "7203.png",
                    Symbol = "7203",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 100,
                },
            },
        };

        await gateway.WriteManifestAsync(request);

        IOException ex = await Assert.ThrowsAsync<IOException>(() => gateway.WriteManifestAsync(request));
        Assert.DoesNotContain(_tempRoot, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("custom_manifest.json", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteManifestAsync_CliSingleMode_WritesManifestJsonDirectly()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        ChartExportManifestWriteResult result = await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Subdir = "cli/run1",
            Mode = ChartExportManifestMode.CliSingle,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "cli/run1/9984.png",
                    Symbol = "9984",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 2048,
                },
            },
        });

        Assert.True(result.ManifestWritten);
        Assert.Equal("cli/run1/manifest.json", result.RelativeKey);
        Assert.Equal(1, result.EntryCount);
        Assert.True(File.Exists(Path.Combine(_exportRoot, "cli", "run1", "manifest.json")));
    }

    [Fact]
    public async Task WriteManifestAsync_MergeMode_PreservesExistingSucceededWhenIncomingSkipped()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Merge,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "7203.png",
                    Symbol = "7203",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    Style = "Dark",
                    BytesWritten = 4096,
                },
            },
        });

        ChartExportManifestWriteResult merged = await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Merge,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "7203.png",
                    Symbol = "7203",
                    Status = FileChartExportWriteGateway.StatusSkipped,
                    Reason = FileChartExportWriteGateway.FileAlreadyExistsReason,
                    BytesWritten = 0,
                },
                new ChartExportManifestEntry
                {
                    RelativeKey = "6758.png",
                    Symbol = "6758",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 3000,
                },
            },
        });

        Assert.True(merged.ManifestWritten);
        Assert.Equal(2, merged.EntryCount);

        string json = await File.ReadAllTextAsync(Path.Combine(_exportRoot, "manifest.json"), Encoding.UTF8);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement entries = doc.RootElement.GetProperty("entries");
        Assert.Equal(2, entries.GetArrayLength());

        // Sorted deterministically by relativeKey: 6758.png then 7203.png.
        Assert.Equal("6758.png", entries[0].GetProperty("relativeKey").GetString());
        Assert.Equal("succeeded", entries[0].GetProperty("status").GetString());

        Assert.Equal("7203.png", entries[1].GetProperty("relativeKey").GetString());
        Assert.Equal("succeeded", entries[1].GetProperty("status").GetString());
        Assert.Equal(4096, entries[1].GetProperty("bytesWritten").GetInt64());
    }

    [Fact]
    public async Task WriteManifestAsync_MergeMode_StripsUtf8BomFromExistingManifest()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string manifestPath = Path.Combine(_exportRoot, "manifest.json");
        string existingJson = "{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[{\"relativeKey\":\"7203.png\",\"symbol\":\"7203\",\"status\":\"succeeded\",\"bytesWritten\":512}]}";
        await File.WriteAllBytesAsync(manifestPath, new UTF8Encoding(true).GetBytes(existingJson));

        ChartExportManifestWriteResult merged = await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Merge,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "9984.png",
                    Symbol = "9984",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 1024,
                },
            },
        });

        Assert.True(merged.ManifestWritten);
        Assert.Equal(2, merged.EntryCount);
    }

    [Fact]
    public async Task WriteManifestAsync_MergeMode_CorruptExistingManifest_FailsFastWithoutOverwriting()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string manifestPath = Path.Combine(_exportRoot, "manifest.json");
        const string corruptPayload = "{ invalid json";
        await File.WriteAllTextAsync(manifestPath, corruptPayload, new UTF8Encoding(false));

        ChartExportManifestCorruptException ex = await Assert.ThrowsAsync<ChartExportManifestCorruptException>(() =>
            gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.Merge,
                Entries = new[]
                {
                    new ChartExportManifestEntry
                    {
                        RelativeKey = "7203.png",
                        Symbol = "7203",
                        Status = FileChartExportWriteGateway.StatusSucceeded,
                        BytesWritten = 100,
                    },
                },
            }));

        Assert.Equal("DATA_UNAVAILABLE", ex.ErrorCode);
        Assert.DoesNotContain(_exportRoot, ex.Message, StringComparison.OrdinalIgnoreCase);

        // Corrupt file must remain untouched (never silently overwritten).
        Assert.Equal(corruptPayload, await File.ReadAllTextAsync(manifestPath, Encoding.UTF8));
    }

    [Theory]
    [InlineData("{\"schemaVersion\":2,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[null]}")]
    [InlineData("{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[{\"relativeKey\":\"../escape.png\",\"symbol\":\"7203\",\"status\":\"succeeded\"}]}")]
    [InlineData("{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[{\"relativeKey\":\"7203.png\",\"symbol\":\"\",\"status\":\"succeeded\"}]}")]
    public async Task WriteManifestAsync_MergeMode_InvalidSchemaOrEntries_FailsFast(string badManifestJson)
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string manifestPath = Path.Combine(_exportRoot, "manifest.json");
        await File.WriteAllTextAsync(manifestPath, badManifestJson, new UTF8Encoding(false));

        await Assert.ThrowsAsync<ChartExportManifestCorruptException>(() =>
            gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.Merge,
                Entries = Array.Empty<ChartExportManifestEntry>(),
            }));
    }

    [Fact]
    public async Task TryWriteAbortedManifestAsync_CleansOnlyOwnedTmpFilesAndWritesAbortedFlag()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string ownedTmp = Path.Combine(_exportRoot, "7203.png.abc.tmp");
        string realPng = Path.Combine(_exportRoot, "7203.png");
        string outsideTmp = Path.Combine(_tempRoot, "outside.tmp");

        await File.WriteAllBytesAsync(ownedTmp, new byte[] { 1, 2, 3 });
        await File.WriteAllBytesAsync(realPng, new byte[] { 4, 5, 6 });
        await File.WriteAllBytesAsync(outsideTmp, new byte[] { 7, 8, 9 });

        ChartExportManifestWriteResult result = await gateway.TryWriteAbortedManifestAsync(
            new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.CliSingle,
                AbortReason = "DISK_FULL",
                Entries = new[]
                {
                    new ChartExportManifestEntry
                    {
                        RelativeKey = "7203.png",
                        Symbol = "7203",
                        Status = FileChartExportWriteGateway.StatusFailed,
                        BytesWritten = 0,
                    },
                },
            },
            tempFilesToCleanup: new[] { ownedTmp, realPng, outsideTmp, "relative.tmp" });

        Assert.True(result.ManifestWritten);
        Assert.True(result.Aborted);
        Assert.False(File.Exists(ownedTmp));
        Assert.True(File.Exists(realPng));
        Assert.True(File.Exists(outsideTmp));

        string json = await File.ReadAllTextAsync(Path.Combine(_exportRoot, "manifest.json"), Encoding.UTF8);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("aborted").GetBoolean());
        Assert.Equal("DISK_FULL", doc.RootElement.GetProperty("abortReason").GetString());
    }

    [Fact]
    public async Task TryWriteAbortedManifestAsync_DoesNotDeleteTmpUnderSymlinkedParent()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string outsideDir = Path.Combine(_tempRoot, "OutsideTarget");
        Directory.CreateDirectory(outsideDir);
        string targetTmp = Path.Combine(outsideDir, "victim.tmp");
        await File.WriteAllBytesAsync(targetTmp, new byte[] { 9, 9 });

        string symlinkSubdir = Path.Combine(_exportRoot, "linked_sub");
        try
        {
            Directory.CreateSymbolicLink(symlinkSubdir, outsideDir);
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
        catch (IOException)
        {
            return;
        }

        string candidateThroughSymlink = Path.Combine(symlinkSubdir, "victim.tmp");

        await gateway.TryWriteAbortedManifestAsync(
            new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.CliSingle,
                AbortReason = "ABORTED",
                Entries = Array.Empty<ChartExportManifestEntry>(),
            },
            tempFilesToCleanup: new[] { candidateThroughSymlink });

        Assert.True(File.Exists(targetTmp));
    }

    [Fact]
    public async Task TryWriteAbortedManifestAsync_WhitespaceManifestNameAndBadTempPaths_NeverThrows()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        ChartExportManifestWriteResult result = await gateway.TryWriteAbortedManifestAsync(
            new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.CliSingle,
                ManifestFileName = "   ",
                AbortReason = "ABORTED",
                Entries = Array.Empty<ChartExportManifestEntry>(),
            },
            tempFilesToCleanup: new[] { "   ", "relative\\file.tmp", "bad\0path.tmp" });

        Assert.False(result.ManifestWritten);
        Assert.True(result.Aborted);
        Assert.Equal(FileChartExportWriteGateway.DefaultManifestFileName, result.RelativeKey);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.DoesNotContain(_tempRoot, result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TryWriteAbortedManifestAsync_WhenWriteFails_ReturnsManifestWrittenFalseWithoutHostPath()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        // Block manifest.json with a directory so writing fails.
        Directory.CreateDirectory(Path.Combine(_exportRoot, "manifest.json"));

        ChartExportManifestWriteResult result = await gateway.TryWriteAbortedManifestAsync(
            new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.CliSingle,
                AbortReason = "IO_ERROR",
                Entries = Array.Empty<ChartExportManifestEntry>(),
            });

        Assert.False(result.ManifestWritten);
        Assert.True(result.Aborted);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.DoesNotContain(_tempRoot, result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }
}

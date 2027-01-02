#nullable enable
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Tests for incremental skip (<c>skipUnchanged</c>), 4-state <c>(skipUnchanged, overwrite)</c> matrix,
/// corrupt manifest handling (<c>DATA_UNAVAILABLE</c> vs <c>CORRUPT_MANIFEST_REBUILT</c>),
/// and CLI <c>--skip-unchanged</c> merge promotion.
/// </summary>
public sealed class ExportChartImagesIncrementalSkipTests : IDisposable
{
    private const int StoredDays = 180;
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(StoredDays, "msft", "7203.T");
    private readonly string _exportRoot = TestDataIsolationBootstrap.NewTempDirectory("McpExportSkipTests");
    private readonly List<McpServerRuntime> _runtimes = new();

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
        try
        {
            if (Directory.Exists(_exportRoot))
            {
                Directory.Delete(_exportRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort cleanup
        }
    }

    private async Task<McpMessageDispatcher> StartAsync(
        IReadOnlyChartAppearanceSource? appearanceSource = null,
        params (string Key, string Value)[] limitOverrides)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        foreach ((string key, string value) in limitOverrides)
        {
            values[$"AiIntegration:{key}"] = value;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        McpServerRuntime runtime = McpServerComposition.Create(
            configuration,
            new LogSink(new StringWriter(), quiet: true),
            chartAppearanceSource: appearanceSource ?? new FixedAppearanceSource(),
            enableChartExport: true,
            chartExportsDirectory: _exportRoot);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task SkipUnchanged_RejectsOverwriteTrue_AndRejectsUniqueManifestMode()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using (JsonDocument bothTrue = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"barCount":30,"width":640,"height":420,"skipUnchanged":true,"overwrite":true,"manifestMode":"Merge"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(bothTrue));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(bothTrue));
        }

        using (JsonDocument withUnique = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"barCount":30,"width":640,"height":420,"skipUnchanged":true,"overwrite":false,"manifestMode":"Unique"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(withUnique));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(withUnique));
        }
    }

    [Fact]
    public async Task SkipUnchanged_ShortCircuitsWhenUnchanged_PreservesSucceededMetadata_AndOverwritesOnMismatchOrZeroBytePng()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        const string baseArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":30,"width":160,"height":40,"preset":"Sparkline","exportSubdir":"inc_test","manifestMode":"Merge","skipUnchanged":true}""";

        // 1st run: renders and writes PNG + manifest with S-07 metadata.
        string initialStyleHash;
        using (JsonDocument first = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", baseArgs))!)
        {
            Assert.False(McpTestSupport.IsError(first), McpTestSupport.Structured(first).ToString());
            JsonElement res = McpTestSupport.Structured(first);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            initialStyleHash = res.GetProperty("styleHash").GetString()!;
            Assert.Equal(64, initialStyleHash.Length);
        }

        string manifestPath = Path.Combine(_exportRoot, "inc_test", "manifest.json");
        string pngPath = Path.Combine(_exportRoot, "inc_test", "MSFT_D1.png");
        Assert.True(File.Exists(manifestPath));
        Assert.True(File.Exists(pngPath));
        DateTime initialWriteUtc = File.GetLastWriteTimeUtc(pngPath);

        // Verify S-07 metadata fields are populated in manifest.json.
        using (JsonDocument manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath)))
        {
            JsonElement entry = Assert.Single(manifestDoc.RootElement.GetProperty("entries").EnumerateArray());
            Assert.Equal("succeeded", entry.GetProperty("status").GetString());
            Assert.False(string.IsNullOrEmpty(entry.GetProperty("sourceDailyAsOf").GetString()));
            Assert.False(string.IsNullOrEmpty(entry.GetProperty("firstBarDate").GetString()));
            Assert.False(string.IsNullOrEmpty(entry.GetProperty("lastBarDate").GetString()));
            Assert.Equal(30, entry.GetProperty("barCountDrawn").GetInt32());
            Assert.Equal(30, entry.GetProperty("requestedBarCount").GetInt32());
            Assert.Equal("Index100", entry.GetProperty("normalizationMode").GetString());
            Assert.True(entry.GetProperty("baseClose").GetDecimal() > 0m);
            Assert.True(entry.GetProperty("lastClose").GetDecimal() > 0m);
        }

        // 2nd run: identical inputs -> skipped == 1, PNG untouched, manifest entry still "succeeded".
        using (JsonDocument second = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", baseArgs))!)
        {
            Assert.False(McpTestSupport.IsError(second), McpTestSupport.Structured(second).ToString());
            JsonElement res = McpTestSupport.Structured(second);
            Assert.Equal(0, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(1, res.GetProperty("skipped").GetInt32());
            Assert.Equal(initialStyleHash, res.GetProperty("styleHash").GetString());
        }

        Assert.Equal(initialWriteUtc, File.GetLastWriteTimeUtc(pngPath));
        using (JsonDocument manifestAfterSkip = JsonDocument.Parse(File.ReadAllText(manifestPath)))
        {
            JsonElement entry = Assert.Single(manifestAfterSkip.RootElement.GetProperty("entries").EnumerateArray());
            Assert.Equal("succeeded", entry.GetProperty("status").GetString());
            Assert.Equal(30, entry.GetProperty("barCountDrawn").GetInt32());
        }

        // 3rd run: changed barCount -> style/requestedBarCount mismatch -> re-renders and overwrites.
        const string changedArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":45,"width":160,"height":40,"preset":"Sparkline","exportSubdir":"inc_test","manifestMode":"Merge","skipUnchanged":true}""";
        using (JsonDocument third = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", changedArgs))!)
        {
            Assert.False(McpTestSupport.IsError(third), McpTestSupport.Structured(third).ToString());
            JsonElement res = McpTestSupport.Structured(third);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            Assert.NotEqual(initialStyleHash, res.GetProperty("styleHash").GetString());
        }

        // 4th run: truncate PNG to 0 bytes -> VerifyExistingImageAsync fails -> re-renders and repairs PNG.
        File.WriteAllBytes(pngPath, Array.Empty<byte>());
        Assert.Equal(0L, new FileInfo(pngPath).Length);
        using (JsonDocument fourth = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", changedArgs))!)
        {
            Assert.False(McpTestSupport.IsError(fourth), McpTestSupport.Structured(fourth).ToString());
            JsonElement res = McpTestSupport.Structured(fourth);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
        }

        Assert.True(new FileInfo(pngPath).Length > 0L);
    }

    [Fact]
    public async Task CorruptManifest_ReturnsDataUnavailableOnSkipUnchanged_AndRebuildsWithWarningOnOverwriteTrue()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        string subdirPath = Path.Combine(_exportRoot, "corrupt_state");
        Directory.CreateDirectory(subdirPath);
        string manifestPath = Path.Combine(subdirPath, "manifest.json");
        File.WriteAllText(manifestPath, "{corrupt-json");

        // (skipUnchanged: true, overwrite: false) -> Phase 0 fails fast with DATA_UNAVAILABLE.
        using (JsonDocument skipResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"barCount":30,"width":640,"height":420,"exportSubdir":"corrupt_state","manifestMode":"Merge","skipUnchanged":true}"""))!)
        {
            Assert.True(McpTestSupport.IsError(skipResp));
            Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(skipResp));
        }

        // (skipUnchanged: false, overwrite: true) -> Phase 2 rebuilds corrupt manifest and emits CORRUPT_MANIFEST_REBUILT warning.
        using (JsonDocument overwriteResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"barCount":30,"width":640,"height":420,"exportSubdir":"corrupt_state","manifestMode":"Merge","overwrite":true}"""))!)
        {
            Assert.False(McpTestSupport.IsError(overwriteResp), McpTestSupport.Structured(overwriteResp).ToString());
            JsonElement res = McpTestSupport.Structured(overwriteResp);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.True(res.GetProperty("manifestWritten").GetBoolean());
            string[] warnings = res.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
            Assert.Contains(FileChartExportWriteGateway.CorruptManifestRebuiltWarningCode, warnings);
        }

        using JsonDocument rebuiltDoc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        Assert.Equal(1, rebuiltDoc.RootElement.GetProperty("entries").GetArrayLength());
    }

    [Fact]
    public async Task CliRunner_SkipUnchanged_PromotesCliSingleToMergeAndSkipsSecondRun()
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        McpCommandLineResult parsed = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT",
            "--preset", "Sparkline",
            "--export-subdir", "cli_skip",
            "--skip-unchanged",
        });
        var cmd = Assert.IsType<McpCommand.ExportCharts>(parsed.Command);

        using (var stdout1 = new StringWriter())
        using (var stderr1 = new StringWriter())
        {
            int code1 = await ChartExportCliRunner.RunWithConfigurationAsync(
                cmd.Options,
                config,
                stdout1,
                stderr1,
                writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot),
                appearanceSourceOverride: new FixedAppearanceSource());
            Assert.Equal(McpCommandLine.ExitOk, code1);
            using JsonDocument summary1 = JsonDocument.Parse(stdout1.ToString().Trim());
            Assert.Equal(1, summary1.RootElement.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, summary1.RootElement.GetProperty("skipped").GetInt32());
        }

        using (var stdout2 = new StringWriter())
        using (var stderr2 = new StringWriter())
        {
            int code2 = await ChartExportCliRunner.RunWithConfigurationAsync(
                cmd.Options,
                config,
                stdout2,
                stderr2,
                writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot),
                appearanceSourceOverride: new FixedAppearanceSource());
            Assert.Equal(McpCommandLine.ExitOk, code2);
            using JsonDocument summary2 = JsonDocument.Parse(stdout2.ToString().Trim());
            Assert.Equal(0, summary2.RootElement.GetProperty("succeeded").GetInt32());
            Assert.Equal(1, summary2.RootElement.GetProperty("skipped").GetInt32());
        }
    }

    [Fact]
    public async Task SkipUnchanged_AiRecognitionV1_ComputesStyleHashAndSkipsSecondRun()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        const string aiArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"ai_skip","manifestMode":"Merge","skipUnchanged":true}""";

        string initialStyleHash;
        using (JsonDocument first = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", aiArgs))!)
        {
            Assert.False(McpTestSupport.IsError(first), McpTestSupport.Structured(first).ToString());
            JsonElement res = McpTestSupport.Structured(first);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            initialStyleHash = res.GetProperty("styleHash").GetString()!;
            Assert.Equal(64, initialStyleHash.Length);
        }

        string pngPath = Path.Combine(_exportRoot, "ai_skip", "MSFT_D1.png");
        DateTime initialWriteUtc = File.GetLastWriteTimeUtc(pngPath);

        using (JsonDocument second = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", aiArgs))!)
        {
            Assert.False(McpTestSupport.IsError(second), McpTestSupport.Structured(second).ToString());
            JsonElement res = McpTestSupport.Structured(second);
            Assert.Equal(0, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(1, res.GetProperty("skipped").GetInt32());
            Assert.Equal(initialStyleHash, res.GetProperty("styleHash").GetString());
        }

        Assert.Equal(initialWriteUtc, File.GetLastWriteTimeUtc(pngPath));
    }

    [Fact]
    public async Task SkipUnchanged_LegacyManifestWithNullStyleHash_DoesNotFalseSkipAndUpgradesHash()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        const string aiArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"ai_legacy_null","manifestMode":"Merge","skipUnchanged":true}""";

        using (JsonDocument seed = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", aiArgs))!)
        {
            Assert.False(McpTestSupport.IsError(seed), McpTestSupport.Structured(seed).ToString());
            Assert.Equal(1, McpTestSupport.Structured(seed).GetProperty("succeeded").GetInt32());
        }

        string manifestPath = Path.Combine(_exportRoot, "ai_legacy_null", "manifest.json");
        JsonNode root = JsonNode.Parse(File.ReadAllText(manifestPath))!;
        root["entries"]![0]!["styleHash"] = null;
        File.WriteAllText(manifestPath, root.ToJsonString());

        // Legacy manifest entry with styleHash: null must NOT false-skip; it must re-render and upgrade styleHash.
        using (JsonDocument rerun = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", aiArgs))!)
        {
            Assert.False(McpTestSupport.IsError(rerun), McpTestSupport.Structured(rerun).ToString());
            JsonElement res = McpTestSupport.Structured(rerun);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            Assert.Equal(64, res.GetProperty("styleHash").GetString()!.Length);
        }

        using JsonDocument upgraded = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement upgradedEntry = Assert.Single(upgraded.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Equal(64, upgradedEntry.GetProperty("styleHash").GetString()!.Length);
    }

    [Fact]
    public async Task SkipUnchanged_IndicatorTarget_ReRendersWhenLookbackBarsChanges()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        const string args50 = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":30,"lookbackBars":50,"width":640,"height":420,"overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20}}],"exportSubdir":"ind_lookback","manifestMode":"Merge","skipUnchanged":true}""";
        const string args150 = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":30,"lookbackBars":150,"width":640,"height":420,"overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20}}],"exportSubdir":"ind_lookback","manifestMode":"Merge","skipUnchanged":true}""";

        string hash50;
        using (JsonDocument first = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", args50))!)
        {
            Assert.False(McpTestSupport.IsError(first), McpTestSupport.Structured(first).ToString());
            JsonElement res = McpTestSupport.Structured(first);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            hash50 = res.GetProperty("styleHash").GetString()!;
        }

        using (JsonDocument second = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", args50))!)
        {
            Assert.False(McpTestSupport.IsError(second), McpTestSupport.Structured(second).ToString());
            JsonElement res = McpTestSupport.Structured(second);
            Assert.Equal(0, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(1, res.GetProperty("skipped").GetInt32());
        }

        using (JsonDocument changedLookback = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", args150))!)
        {
            Assert.False(McpTestSupport.IsError(changedLookback), McpTestSupport.Structured(changedLookback).ToString());
            JsonElement res = McpTestSupport.Structured(changedLookback);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            Assert.NotEqual(hash50, res.GetProperty("styleHash").GetString());
        }
    }

    [Fact]
    public async Task SkipUnchanged_IncludeSavedDrawingsTrue_NeverSkips()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        const string drawingArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":30,"width":640,"height":420,"includeSavedDrawings":true,"exportSubdir":"drawings_no_skip","manifestMode":"Merge","skipUnchanged":true}""";

        using (JsonDocument first = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", drawingArgs))!)
        {
            Assert.False(McpTestSupport.IsError(first), McpTestSupport.Structured(first).ToString());
            JsonElement res = McpTestSupport.Structured(first);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
        }

        using (JsonDocument second = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", drawingArgs))!)
        {
            Assert.False(McpTestSupport.IsError(second), McpTestSupport.Structured(second).ToString());
            JsonElement res = McpTestSupport.Structured(second);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
        }
    }

    [Fact]
    public async Task SkipUnchanged_OverlayVolumeMA_OffOnOnOff_ProducesWriteWriteSkipWrite()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        const string baseOff = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":30,"lookbackBars":60,"width":640,"height":420,"overlayVolumeMA":false,"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}}],"exportSubdir":"volma_skip","manifestMode":"Merge","skipUnchanged":true}""";
        const string baseOn = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":30,"lookbackBars":60,"width":640,"height":420,"overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}}],"exportSubdir":"volma_skip","manifestMode":"Merge","skipUnchanged":true}""";

        // 1. off -> write
        string hashOff;
        using (JsonDocument r1 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", baseOff))!)
        {
            Assert.False(McpTestSupport.IsError(r1), McpTestSupport.Structured(r1).ToString());
            JsonElement res = McpTestSupport.Structured(r1);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            hashOff = res.GetProperty("styleHash").GetString()!;
        }

        // 2. on -> write
        string hashOn;
        using (JsonDocument r2 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", baseOn))!)
        {
            Assert.False(McpTestSupport.IsError(r2), McpTestSupport.Structured(r2).ToString());
            JsonElement res = McpTestSupport.Structured(r2);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            hashOn = res.GetProperty("styleHash").GetString()!;
            Assert.NotEqual(hashOff, hashOn);
        }

        // 3. on -> skip
        using (JsonDocument r3 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", baseOn))!)
        {
            Assert.False(McpTestSupport.IsError(r3), McpTestSupport.Structured(r3).ToString());
            JsonElement res = McpTestSupport.Structured(r3);
            Assert.Equal(0, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(1, res.GetProperty("skipped").GetInt32());
            Assert.Equal(hashOn, res.GetProperty("styleHash").GetString());
        }

        // 4. off -> write
        using (JsonDocument r4 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", baseOff))!)
        {
            Assert.False(McpTestSupport.IsError(r4), McpTestSupport.Structured(r4).ToString());
            JsonElement res = McpTestSupport.Structured(r4);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, res.GetProperty("skipped").GetInt32());
            Assert.Equal(hashOff, res.GetProperty("styleHash").GetString());
        }
    }

    private sealed class FixedAppearanceSource : IReadOnlyChartAppearanceSource
    {
        public Task<ChartAppearanceSnapshot> LoadSnapshotAsync(ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current, CancellationToken cancellationToken = default)
        {
            AppThemeMode mode = themeRequest == ChartAppearanceThemeRequest.Dark ? AppThemeMode.Dark : AppThemeMode.Light;
            ThemeColors colors = mode == AppThemeMode.Dark ? ThemeColors.Dark : ThemeColors.Light;
            return Task.FromResult(new ChartAppearanceSnapshot(
                new GlobalChartSettings(),
                mode,
                colors,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(),
                Array.Empty<string>()));
        }
    }
}

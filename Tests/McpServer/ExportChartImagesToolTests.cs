#nullable enable
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Batch 5 tests for <c>sa_export_chart_images</c>: opt-in gate, single appearance load per batch,
/// Unique/Merge manifests, overwrite precheck skip, batch limits, partial failure sanitization, and UserSettings parity.
/// </summary>
public sealed class ExportChartImagesToolTests : IDisposable
{
    private const int StoredDays = 180;
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(StoredDays, "msft", "7203.T");
    private readonly string _exportRoot = TestDataIsolationBootstrap.NewTempDirectory("McpExportToolTests");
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
        bool enableChartExport = true,
        IReadOnlyChartAppearanceSource? appearanceSource = null,
        IChartExportWriteGateway? writeGateway = null,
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
            chartAppearanceSource: appearanceSource,
            enableChartExport: enableChartExport,
            chartExportWriteGateway: writeGateway,
            chartExportsDirectory: writeGateway is null ? _exportRoot : null);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task ToolIsAbsentByDefault_AndRegisteredWhenOptInFlagIsEnabled()
    {
        McpMessageDispatcher disabled = await StartAsync(enableChartExport: false);
        using (JsonDocument listDoc = JsonDocument.Parse((await disabled.DispatchAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", CancellationToken.None))!))
        {
            string[] names = listDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Select(t => t.GetProperty("name").GetString()!)
                .ToArray();
            Assert.DoesNotContain("sa_export_chart_images", names);
        }

        McpMessageDispatcher enabled = await StartAsync(enableChartExport: true);
        using (JsonDocument listDoc = JsonDocument.Parse((await enabled.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!))
        {
            JsonElement exportTool = listDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Single(t => t.GetProperty("name").GetString() == "sa_export_chart_images");
            JsonElement annotations = exportTool.GetProperty("annotations");
            Assert.False(annotations.GetProperty("readOnlyHint").GetBoolean());
            Assert.True(annotations.GetProperty("destructiveHint").GetBoolean());
        }
    }

    [Fact]
    public async Task UserSettingsBatch_LoadsAppearanceOnce_WritesPngsAndUniqueManifest()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        string args = """{"symbols":["MSFT","7203.T"],"timeFrames":["D1","W1"],"barCount":40,"width":640,"height":420,"exportSubdir":"batch_user","overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20},"seriesColors":{"Main":"#FF9900"}}]}""";
        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", args))!;

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(4, result.GetProperty("requested").GetInt32());
        Assert.Equal(4, result.GetProperty("succeeded").GetInt32());
        Assert.Equal(0, result.GetProperty("skipped").GetInt32());
        Assert.Equal(0, result.GetProperty("failed").GetInt32());
        Assert.False(result.GetProperty("aborted").GetBoolean());
        Assert.True(result.GetProperty("manifestWritten").GetBoolean());
        Assert.Equal(ChartRenderProfile.UserSettingsStyleName, result.GetProperty("style").GetString());
        Assert.Equal(64, result.GetProperty("styleHash").GetString()!.Length);
        Assert.Equal("system-default", result.GetProperty("resolvedFontFamily").GetString());
        Assert.Equal(1, appearance.LoadCount);

        string manifestKey = result.GetProperty("manifestRelativeKey").GetString()!;
        Assert.StartsWith("batch_user/", manifestKey, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_exportRoot, manifestKey.Replace('/', Path.DirectorySeparatorChar))));
        Assert.True(File.Exists(Path.Combine(_exportRoot, "batch_user", "MSFT_D1.png")));
        Assert.True(File.Exists(Path.Combine(_exportRoot, "batch_user", "7203-T_W1.png")));
    }

    [Fact]
    public async Task AiRecognitionV1_NeverLoadsAppearanceSource_AndRejectsThemeModeOrIncludeHeader()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        using (JsonDocument badTheme = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT"],"style":"AiRecognitionV1","themeMode":"Dark"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(badTheme));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(badTheme));
        }

        using (JsonDocument badHeader = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT"],"style":"AiRecognitionV1","includeHeader":true}"""))!)
        {
            Assert.True(McpTestSupport.IsError(badHeader));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(badHeader));
        }

        using JsonDocument ok = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420}"""))!;
        Assert.False(McpTestSupport.IsError(ok), McpTestSupport.Structured(ok).ToString());
        JsonElement result = McpTestSupport.Structured(ok);
        Assert.Equal(AiChartImageStyle.Name, result.GetProperty("style").GetString());
        Assert.Equal(64, result.GetProperty("styleHash").GetString()!.Length);
        Assert.Equal(0, appearance.LoadCount);
    }

    [Fact]
    public async Task OverwriteFalseSkipsExistingImages_AndOverwriteTrueReplacesThem()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);
        const string firstArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"ov_test","overwrite":false}""";

        using (JsonDocument first = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", firstArgs))!)
        {
            Assert.False(McpTestSupport.IsError(first));
            Assert.Equal(1, McpTestSupport.Structured(first).GetProperty("succeeded").GetInt32());
            Assert.Equal(0, McpTestSupport.Structured(first).GetProperty("skipped").GetInt32());
        }

        using (JsonDocument second = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", firstArgs))!)
        {
            Assert.False(McpTestSupport.IsError(second));
            Assert.Equal(0, McpTestSupport.Structured(second).GetProperty("succeeded").GetInt32());
            Assert.Equal(1, McpTestSupport.Structured(second).GetProperty("skipped").GetInt32());
        }

        const string overwriteArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"ov_test","overwrite":true}""";
        using (JsonDocument third = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", overwriteArgs))!)
        {
            Assert.False(McpTestSupport.IsError(third));
            Assert.Equal(1, McpTestSupport.Structured(third).GetProperty("succeeded").GetInt32());
            Assert.Equal(0, McpTestSupport.Structured(third).GetProperty("skipped").GetInt32());
        }
    }

    [Fact]
    public async Task MergeManifestMode_ReturnsDataUnavailableWhenExistingManifestIsCorrupt()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);
        string subdirPath = Path.Combine(_exportRoot, "corrupt_merge");
        Directory.CreateDirectory(subdirPath);
        File.WriteAllText(Path.Combine(subdirPath, "manifest.json"), "{not-valid-json");

        using JsonDocument response = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"corrupt_merge","manifestMode":"Merge"}"""))!;

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.ErrorCodeOf(response));
    }

    [Fact]
    public async Task ValidatesTargetMutualExclusion_AndEnforcesBatchLimits()
    {
        McpMessageDispatcher dispatcher = await StartAsync(
            enableChartExport: true,
            limitOverrides: new[] { ("MaxChartExportSymbols", "2"), ("MaxChartExportImages", "2") });

        using (JsonDocument neither = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"style":"AiRecognitionV1"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(neither));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(neither));
        }

        using (JsonDocument offsetWithSymbols = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT"],"offset":1,"style":"AiRecognitionV1"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(offsetWithSymbols));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(offsetWithSymbols));
        }

        using (JsonDocument tooManyImages = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT","7203.T"],"timeFrames":["D1","W1"],"style":"AiRecognitionV1"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(tooManyImages));
            Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(tooManyImages));
        }
    }

    [Fact]
    public async Task PartialFailure_RecordsSanitizedFailureWithoutLeakingHostPaths()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);
        using JsonDocument response = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT","NOSUCH"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"partial"}"""))!;

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(2, result.GetProperty("requested").GetInt32());
        Assert.Equal(1, result.GetProperty("succeeded").GetInt32());
        Assert.Equal(1, result.GetProperty("failed").GetInt32());
        Assert.True(result.GetProperty("manifestWritten").GetBoolean());

        JsonElement failure = Assert.Single(result.GetProperty("failures").EnumerateArray());
        Assert.Equal("NOSUCH", failure.GetProperty("symbol").GetString());
        Assert.Equal("SYMBOL_NOT_FOUND", failure.GetProperty("code").GetString());
        Assert.DoesNotContain(_exportRoot, failure.GetProperty("message").GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CountingChartAppearanceSource : IReadOnlyChartAppearanceSource
    {
        private int _loadCount;

        public int LoadCount => Volatile.Read(ref _loadCount);

        public Task<ChartAppearanceSnapshot> LoadSnapshotAsync(ChartAppearanceThemeRequest themeRequest, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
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

    [Fact]
    public async Task AspectRatioPer100_ComputesDerivedDimensionsAndRejectsXorOrBoundViolations()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        // Width anchor 1000, R = 50 -> 1000x500
        using (JsonDocument widthResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":1000,"aspectRatioPer100":50,"exportSubdir":"ar_w"}"""))!)
        {
            Assert.False(McpTestSupport.IsError(widthResp), McpTestSupport.Structured(widthResp).ToString());
            JsonElement res = McpTestSupport.Structured(widthResp);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            string pngPath = Directory.GetFiles(Path.Combine(_exportRoot, "ar_w"), "*.png", SearchOption.AllDirectories).Single();
            using var bmp = global::SkiaSharp.SKBitmap.Decode(pngPath);
            Assert.Equal(1000, bmp.Width);
            Assert.Equal(500, bmp.Height);
        }

        // Height anchor 540, R = 56.25 -> 960x540
        using (JsonDocument heightResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"height":540,"aspectRatioPer100":56.25,"exportSubdir":"ar_h"}"""))!)
        {
            Assert.False(McpTestSupport.IsError(heightResp), McpTestSupport.Structured(heightResp).ToString());
            string pngPath = Directory.GetFiles(Path.Combine(_exportRoot, "ar_h"), "*.png", SearchOption.AllDirectories).Single();
            using var bmp = global::SkiaSharp.SKBitmap.Decode(pngPath);
            Assert.Equal(960, bmp.Width);
            Assert.Equal(540, bmp.Height);
        }

        // Both width and height -> INVALID_ARGUMENT
        using (JsonDocument both = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","width":1000,"height":500,"aspectRatioPer100":50}"""))!)
        {
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(both));
        }

        // Neither width nor height -> INVALID_ARGUMENT
        using (JsonDocument neither = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","aspectRatioPer100":50}"""))!)
        {
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(neither));
        }

        // Derived height > max (1500 * 100 / 100 = 1500 > 1200) -> LIMIT_EXCEEDED
        using (JsonDocument tooTall = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","width":1500,"aspectRatioPer100":100}"""))!)
        {
            Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(tooTall));
        }
    }

    [Fact]
    public async Task SparklineWithTransparentBackgroundAndThemeMode_ExportsCompactTransparentPng()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        using JsonDocument resp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"preset":"Sparkline","background":"Transparent","themeMode":"Dark","exportSubdir":"spark_trans"}"""))!;

        Assert.False(McpTestSupport.IsError(resp), McpTestSupport.Structured(resp).ToString());
        JsonElement res = McpTestSupport.Structured(resp);
        Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
        string pngPath = Path.Combine(_exportRoot, "spark_trans", "MSFT_D1.png");
        Assert.True(File.Exists(pngPath));
        using var bmp = global::SkiaSharp.SKBitmap.Decode(pngPath);
        Assert.Equal(160, bmp.Width);
        Assert.Equal(40, bmp.Height);
        Assert.Equal(0, bmp.GetPixel(0, 0).Alpha);
    }

    [Fact]
    public async Task AiRecognitionV1_RejectsSparklineAndExportIndicatorsSeparately()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        using (JsonDocument spark = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"style":"AiRecognitionV1","preset":"Sparkline"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(spark));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(spark));
        }

        using (JsonDocument sep = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"style":"AiRecognitionV1","exportIndicatorsSeparately":true,"overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20}}]}"""))!)
        {
            Assert.True(McpTestSupport.IsError(sep));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(sep));
        }
    }

    [Fact]
    public async Task CustomHexBackground_ProducesDistinctStyleHashFromOmitted_AndBypassesSkipUnchangedReuse()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        using JsonDocument omittedResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"style":"UserSettings","manifestMode":"Merge","exportSubdir":"hex_diff"}"""))!;
        Assert.False(McpTestSupport.IsError(omittedResp), McpTestSupport.Structured(omittedResp).ToString());
        string omittedHash = McpTestSupport.Structured(omittedResp).GetProperty("styleHash").GetString()!;

        using JsonDocument whiteHexResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"style":"UserSettings","background":"#ffffff","themeMode":"Light","manifestMode":"Merge","skipUnchanged":true,"exportSubdir":"hex_diff"}"""))!;
        Assert.False(McpTestSupport.IsError(whiteHexResp), McpTestSupport.Structured(whiteHexResp).ToString());
        JsonElement whiteRes = McpTestSupport.Structured(whiteHexResp);
        Assert.NotEqual(omittedHash, whiteRes.GetProperty("styleHash").GetString());
        Assert.Equal(1, whiteRes.GetProperty("succeeded").GetInt32());
        Assert.Equal(0, whiteRes.GetProperty("skipped").GetInt32());
    }

    [Fact]
    public void ComputeStyleHash_AiRecognitionV1_IgnoresNonNullSnapshotThemeMode()
    {
        ChartRenderPalette palette = ChartRenderPalette.FromAiRecognitionV1(AiChartBackground.White);
        var darkSnapshot = new ChartAppearanceSnapshot(
            new GlobalChartSettings(),
            AppThemeMode.Dark,
            ThemeColors.Dark,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());

        string hashWithNull = ChartImageToolSupport.ComputeStyleHash(
            snapshot: null,
            palette,
            includeHeader: false,
            includeVolume: true,
            includeHistogram: false,
            includeSavedDrawings: false,
            width: 640,
            height: 420,
            barCount: 30,
            Array.Empty<(string, string, string, JsonElement, IReadOnlyList<string>)>(),
            Array.Empty<AiChartLegendEntry>(),
            styleName: AiChartImageStyle.Name);

        string hashWithSnapshot = ChartImageToolSupport.ComputeStyleHash(
            snapshot: darkSnapshot,
            palette,
            includeHeader: false,
            includeVolume: true,
            includeHistogram: false,
            includeSavedDrawings: false,
            width: 640,
            height: 420,
            barCount: 30,
            Array.Empty<(string, string, string, JsonElement, IReadOnlyList<string>)>(),
            Array.Empty<AiChartLegendEntry>(),
            styleName: AiChartImageStyle.Name);

        Assert.Equal(hashWithNull, hashWithSnapshot);
    }

    [Fact]
    public async Task EvidenceTruthfulness_CoversSkipIndicatorAllNullRenderErrorConcurrentRaceAndLegacyNoBackfill()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        // 1. Seed a legacy schema-1 manifest + PNG without evidence fields, then skipUnchanged must NOT backfill it
        string legacySubdir = Path.Combine(_exportRoot, "ev_legacy");
        Directory.CreateDirectory(legacySubdir);
        byte[] dummyPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        await File.WriteAllBytesAsync(Path.Combine(legacySubdir, "MSFT_D1.png"), dummyPng);

        using JsonDocument firstExport = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"style":"UserSettings","overwrite":false,"exportSubdir":"ev_legacy"}"""))!;
        Assert.False(McpTestSupport.IsError(firstExport));
        string manifestRel = McpTestSupport.Structured(firstExport).GetProperty("manifestRelativeKey").GetString()!;
        using JsonDocument skipDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_exportRoot, manifestRel.Replace('/', Path.DirectorySeparatorChar))));
        JsonElement preSkipEntry = skipDoc.RootElement.GetProperty("entries")[0];
        Assert.Equal("skipped", preSkipEntry.GetProperty("status").GetString());
        Assert.False(preSkipEntry.TryGetProperty("renderConditions", out _));
        Assert.Equal(dummyPng, await File.ReadAllBytesAsync(Path.Combine(legacySubdir, "MSFT_D1.png")));

        // 2. skipUnchanged with legacy entry absent of evidence fields preserves legacy entry verbatim
        string legacyJson = """
            {
              "schemaVersion": 1,
              "generatedAtUtc": "2026-12-10T00:00:00Z",
              "aborted": false,
              "entries": [
                {
                  "relativeKey": "ev_legacy/7203-T_D1.png",
                  "symbol": "7203-T",
                  "status": "succeeded",
                  "timeFrame": "D1",
                  "style": "AiRecognitionV1",
                  "styleHash": "unused",
                  "dataAsOf": "2026-12-09",
                  "bytesWritten": 8,
                  "sourceDailyAsOf": "2026-12-09",
                  "requestedBarCount": 20
                }
              ]
            }
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
        await File.WriteAllBytesAsync(Path.Combine(legacySubdir, "7203-T_D1.png"), dummyPng);
        await File.WriteAllTextAsync(Path.Combine(legacySubdir, "manifest.json"), legacyJson + "\n");

        // Run valid merge first to record real styleHash + matching latest daily bar date while omitting evidence fields manually
        using JsonDocument seedHash = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["7203-T"],"timeFrames":["D1"],"barCount":20,"style":"AiRecognitionV1","manifestMode":"Merge","overwrite":true,"exportSubdir":"ev_legacy"}"""))!;
        Assert.False(McpTestSupport.IsError(seedHash));
        string realHash = McpTestSupport.Structured(seedHash).GetProperty("styleHash").GetString()!;
        using JsonDocument curManifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(legacySubdir, "manifest.json")));
        string sourceAsOf = curManifest.RootElement.GetProperty("entries")[0].GetProperty("sourceDailyAsOf").GetString()!;
        string strippedLegacy = $$"""
            {
              "schemaVersion": 1,
              "generatedAtUtc": "2026-12-10T00:00:00Z",
              "aborted": false,
              "entries": [
                {
                  "relativeKey": "ev_legacy/7203-T_D1.png",
                  "symbol": "7203-T",
                  "status": "succeeded",
                  "timeFrame": "D1",
                  "style": "AiRecognitionV1",
                  "styleHash": "{{realHash}}",
                  "dataAsOf": "{{sourceAsOf}}",
                  "bytesWritten": 8,
                  "sourceDailyAsOf": "{{sourceAsOf}}",
                  "requestedBarCount": 20
                }
              ]
            }
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(legacySubdir, "manifest.json"), strippedLegacy + "\n");

        using JsonDocument skippedUnchanged = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["7203-T"],"timeFrames":["D1"],"barCount":20,"style":"AiRecognitionV1","manifestMode":"Merge","skipUnchanged":true,"exportSubdir":"ev_legacy"}"""))!;
        Assert.Equal(1, McpTestSupport.Structured(skippedUnchanged).GetProperty("skipped").GetInt32());
        using JsonDocument afterUnchanged = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(legacySubdir, "manifest.json")));
        JsonElement unchangedEntry = afterUnchanged.RootElement.GetProperty("entries")[0];
        Assert.False(unchangedEntry.TryGetProperty("renderConditions", out _));
        Assert.False(unchangedEntry.TryGetProperty("priceAdjustment", out _));

        // 3. INDICATOR_ALL_NULL failure -> no renderConditions and no fabricated missingReason
        using JsonDocument allNullResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":5,"lookbackBars":5,"seriesType":"None","overlays":[{"id":"sma200","type":"SMA","parameters":{"Period":200}}],"exportSubdir":"ev_allnull"}"""))!;
        string allNullRel = McpTestSupport.Structured(allNullResp).GetProperty("manifestRelativeKey").GetString()!;
        using JsonDocument allNullDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_exportRoot, allNullRel.Replace('/', Path.DirectorySeparatorChar))));
        JsonElement allNullEntry = allNullDoc.RootElement.GetProperty("entries")[0];
        Assert.Equal("INDICATOR_ALL_NULL", allNullEntry.GetProperty("reason").GetString());
        Assert.False(allNullEntry.TryGetProperty("renderConditions", out _));
        Assert.False(allNullEntry.TryGetProperty("missingReason", out _));

        // 4. Unit-level synthetic failure (registered constituent missing its parquet file) carries derivedFrom + constituent_missing, no renderConditions
        string prevTickers = await File.ReadAllTextAsync(_fixture.TickerListPath);
        await File.WriteAllTextAsync(_fixture.TickerListPath, prevTickers.Replace("]", ",\"EMPTYLEG\"]", StringComparison.Ordinal));
        using JsonDocument missingSynthResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT * EMPTYLEG"],"timeFrames":["D1"],"barCount":20,"exportSubdir":"ev_missing"}"""))!;
        string missingRel = McpTestSupport.Structured(missingSynthResp).GetProperty("manifestRelativeKey").GetString()!;
        using JsonDocument missingDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_exportRoot, missingRel.Replace('/', Path.DirectorySeparatorChar))));
        JsonElement missingEntry = missingDoc.RootElement.GetProperty("entries")[0];
        Assert.Equal("failed", missingEntry.GetProperty("status").GetString());
        Assert.Equal("constituent_missing", missingEntry.GetProperty("missingReason").GetString());
        Assert.Equal("*", missingEntry.GetProperty("derivedFrom").GetProperty("operator").GetString());
        Assert.False(missingEntry.TryGetProperty("renderConditions", out _));

        // 5. Concurrent write race Skipped post-render must omit renderConditions
        var raceGateway = new RaceSkipWriteGateway(new FileChartExportWriteGateway(_exportRoot));
        McpMessageDispatcher raceDispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance, writeGateway: raceGateway);
        using JsonDocument raceResp = (await McpTestSupport.CallAsync(
            raceDispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"style":"UserSettings","background":"#F7EEE3","exportSubdir":"ev_race"}"""))!;
        string raceRel = McpTestSupport.Structured(raceResp).GetProperty("manifestRelativeKey").GetString()!;
        using JsonDocument raceDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_exportRoot, raceRel.Replace('/', Path.DirectorySeparatorChar))));
        JsonElement raceEntry = raceDoc.RootElement.GetProperty("entries")[0];
        Assert.Equal("skipped", raceEntry.GetProperty("status").GetString());
        Assert.False(raceEntry.TryGetProperty("renderConditions", out _));
    }

    [Fact]
    public async Task LimitSchema_OmitsUnconditionalDefaultValue_AndRetainsBoundsAndConditionalRuntimeBehavior()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);
        using JsonDocument listDoc = JsonDocument.Parse((await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":10,"method":"tools/list"}""", CancellationToken.None))!);
        JsonElement limitSchema = listDoc.RootElement
            .GetProperty("result")
            .GetProperty("tools")
            .EnumerateArray()
            .Single(t => t.GetProperty("name").GetString() == "sa_export_chart_images")
            .GetProperty("inputSchema")
            .GetProperty("properties")
            .GetProperty("limit");

        Assert.False(limitSchema.TryGetProperty("default", out _));
        Assert.Equal(1, limitSchema.GetProperty("minimum").GetInt32());
        Assert.Equal(1500, limitSchema.GetProperty("maximum").GetInt32());
        Assert.Contains("MaxCompactChartExportImages", limitSchema.GetProperty("description").GetString(), StringComparison.Ordinal);

        // Runtime conditional upper bound preserves exact behavior: limit > 50 fails non-compact, passes compact.
        using JsonDocument nonCompactOver50 = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"groupId":"00000000-0000-0000-0000-000000000001","limit":51,"barCount":20}"""))!;
        Assert.True(McpTestSupport.IsError(nonCompactOver50));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(nonCompactOver50));

        using JsonDocument compactOver50 = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"groupId":"00000000-0000-0000-0000-000000000001","limit":51,"style":"UserSettings","preset":"Sparkline"}"""))!;
        Assert.False(McpTestSupport.IsError(compactOver50), McpTestSupport.Structured(compactOver50).ToString());
    }

    [Fact]
    public async Task CandlestickWithBaseline_ReturnsInvalidArgument_AndIncompleteFolderReturnsDataUnavailable()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        using JsonDocument badBaseline = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"UserSettings","baseline":{"mode":"Value","value":13455}}"""))!;
        Assert.True(McpTestSupport.IsError(badBaseline));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(badBaseline));

        Directory.Delete(_fixture.Settings.WeeklyDataPath!, recursive: true);
        McpMessageDispatcher incompleteDispatcher = await StartAsync(enableChartExport: true);
        using JsonDocument incompleteResp = (await McpTestSupport.CallAsync(
            incompleteDispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20}"""))!;
        Assert.True(McpTestSupport.IsError(incompleteResp));
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(incompleteResp));
        Assert.Contains(nameof(MarketDataSettings.WeeklyDataPath), McpTestSupport.Structured(incompleteResp).GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HorizontalLines_SupportsSeparateIndicatorExport_SkipUnchangedAndComparisonRefusal()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        using JsonDocument cmpErr = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images",
            """{"comparisonSeries":[{"symbol":"MSFT"}],"style":"UserSettings","horizontalLines":[{"price":100}]}"""))!;
        Assert.True(McpTestSupport.IsError(cmpErr));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(cmpErr));

        string baselineIndArgs = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"ind_base","exportIndicatorsSeparately":true,"overlays":[{"id":"sma5","type":"SMA","parameters":{"Period":5}}]}""";
        using JsonDocument baseResp = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", baselineIndArgs))!;
        Assert.False(McpTestSupport.IsError(baseResp), McpTestSupport.Structured(baseResp).GetRawText());
        Assert.Equal(2, McpTestSupport.Structured(baseResp).GetProperty("succeeded").GetInt32());

        string withLinesIndArgs = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"ind_lines","exportIndicatorsSeparately":true,"overlays":[{"id":"sma5","type":"SMA","parameters":{"Period":5}}],"horizontalLines":[{"price":105,"label":"Support","outOfRange":"ExpandRange"}]}""";
        using JsonDocument linesResp = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", withLinesIndArgs))!;
        Assert.False(McpTestSupport.IsError(linesResp), McpTestSupport.Structured(linesResp).GetRawText());
        Assert.Equal(2, McpTestSupport.Structured(linesResp).GetProperty("succeeded").GetInt32());

        string basePrimary = Path.Combine(_exportRoot, "ind_base", "MSFT_D1.png");
        string linesPrimary = Path.Combine(_exportRoot, "ind_lines", "MSFT_D1.png");
        string baseInd = Path.Combine(_exportRoot, "ind_base", "MSFT_D1_ind_sma5.png");
        string linesInd = Path.Combine(_exportRoot, "ind_lines", "MSFT_D1_ind_sma5.png");
        using var bmpBasePrimary = global::SkiaSharp.SKBitmap.Decode(basePrimary);
        using var bmpLinesPrimary = global::SkiaSharp.SKBitmap.Decode(linesPrimary);
        using var bmpBaseInd = global::SkiaSharp.SKBitmap.Decode(baseInd);
        using var bmpLinesInd = global::SkiaSharp.SKBitmap.Decode(linesInd);
        Assert.False(bmpBasePrimary.Bytes.AsSpan().SequenceEqual(bmpLinesPrimary.Bytes));
        Assert.True(bmpBaseInd.Bytes.AsSpan().SequenceEqual(bmpLinesInd.Bytes));

        // skipUnchanged styleHash matches identical horizontalLines and invalidates when changed
        string merge1 = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"skip_hl","manifestMode":"Merge","horizontalLines":[{"price":105,"label":"S1"}]}""";
        using JsonDocument m1 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", merge1))!;
        Assert.Equal(1, McpTestSupport.Structured(m1).GetProperty("succeeded").GetInt32());

        string merge2 = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"skip_hl","manifestMode":"Merge","skipUnchanged":true,"horizontalLines":[{"price":105,"label":"S1"}]}""";
        using JsonDocument m2 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", merge2))!;
        Assert.Equal(1, McpTestSupport.Structured(m2).GetProperty("skipped").GetInt32());

        string merge3 = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"skip_hl","manifestMode":"Merge","skipUnchanged":true,"horizontalLines":[{"price":106,"label":"S2"}]}""";
        using JsonDocument m3 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", merge3))!;
        Assert.Equal(1, McpTestSupport.Structured(m3).GetProperty("succeeded").GetInt32());
        Assert.Equal(0, McpTestSupport.Structured(m3).GetProperty("skipped").GetInt32());
    }

    private sealed class RaceSkipWriteGateway : IChartExportWriteGateway
    {
        private readonly FileChartExportWriteGateway _inner;

        public RaceSkipWriteGateway(FileChartExportWriteGateway inner) => _inner = inner;

        public string ExportRootDirectory => _inner.ExportRootDirectory;
        public bool TryPrecheckExistingImage(string? subdir, string fileName, out string relativeKey)
        {
            relativeKey = string.IsNullOrEmpty(subdir) ? fileName : $"{subdir}/{fileName}";
            return false;
        }

        public Task<ChartExportManifestSnapshot> ReadManifestSnapshotAsync(string? subdir, string? manifestFileName = null, CancellationToken ct = default)
            => _inner.ReadManifestSnapshotAsync(subdir, manifestFileName, ct);

        public Task<ChartExportImageVerificationResult> VerifyExistingImageAsync(string? subdir, string fileName, CancellationToken ct = default)
            => _inner.VerifyExistingImageAsync(subdir, fileName, ct);

        public Task<ChartExportImageWriteResult> WriteImageAsync(ChartExportImageWriteRequest request, CancellationToken ct = default)
            => Task.FromResult(new ChartExportImageWriteResult
            {
                RelativeKey = string.IsNullOrEmpty(request.Subdir) ? request.FileName : $"{request.Subdir}/{request.FileName}",
                Status = ChartExportWriteStatus.Skipped,
                Reason = FileChartExportWriteGateway.FileAlreadyExistsReason,
                BytesWritten = 0,
            });

        public Task<ChartExportManifestWriteResult> WriteManifestAsync(ChartExportManifestWriteRequest request, CancellationToken ct = default)
            => _inner.WriteManifestAsync(request, ct);

        public Task<ChartExportManifestWriteResult> TryWriteAbortedManifestAsync(ChartExportManifestWriteRequest request, IEnumerable<string>? tempFilesToCleanup = null, CancellationToken ct = default)
            => _inner.TryWriteAbortedManifestAsync(request, tempFilesToCleanup, ct);
    }
}

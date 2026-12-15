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
}

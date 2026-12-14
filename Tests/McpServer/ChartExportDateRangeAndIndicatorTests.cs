#nullable enable
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Tests for date range (<c>startDate</c>/<c>endDate</c>/<c>completeBarsOnly</c>), standalone indicator export
/// (<c>exportIndicatorsSeparately</c>, <c>seriesType: "None"</c>), <c>fileNameSuffix</c>, pre-flight collision detection,
/// and compact 1,058-symbol group export limits.
/// </summary>
public sealed class ChartExportDateRangeAndIndicatorTests : IDisposable
{
    private const int StoredDays = 180;
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(StoredDays, "msft", "7203.T");
    private readonly string _exportRoot = TestDataIsolationBootstrap.NewTempDirectory("McpExportRangeIndTests");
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
        IReadOnlyWorkspaceSource? workspaceSource = null,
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
            chartAppearanceSource: new FixedAppearanceSource(),
            enableChartExport: true,
            chartExportsDirectory: _exportRoot,
            workspaceSource: workspaceSource);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task StartDateAndEndDate_ValidationAndWeeklyCompleteBarsOnlyWorkEndToEnd()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        // Mutual exclusion: startDate + barCount -> INVALID_ARGUMENT.
        using (JsonDocument conflict = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"startDate":"2024-06-01","barCount":20,"width":640,"height":420}"""))!)
        {
            Assert.True(McpTestSupport.IsError(conflict));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(conflict));
        }

        // Inverted range: startDate > endDate -> INVALID_ARGUMENT.
        using (JsonDocument inverted = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"startDate":"2024-08-01","endDate":"2024-06-01","width":640,"height":420}"""))!)
        {
            Assert.True(McpTestSupport.IsError(inverted));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(inverted));
        }

        // Compare W1 completeBarsOnly: false vs true on a mid-week date (Wednesday 2024-06-19).
        using JsonDocument partialW1 = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_render_chart_image",
            """{"symbol":"MSFT","timeFrame":"W1","startDate":"2024-04-01","endDate":"2024-06-19","completeBarsOnly":false,"width":640,"height":420}"""))!;
        Assert.False(McpTestSupport.IsError(partialW1), McpTestSupport.Structured(partialW1).ToString());
        int partialCount = McpTestSupport.Structured(partialW1).GetProperty("barCountDrawn").GetInt32();

        using JsonDocument completeW1 = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_render_chart_image",
            """{"symbol":"MSFT","timeFrame":"W1","startDate":"2024-04-01","endDate":"2024-06-19","completeBarsOnly":true,"width":640,"height":420}"""))!;
        Assert.False(McpTestSupport.IsError(completeW1), McpTestSupport.Structured(completeW1).ToString());
        int completeCount = McpTestSupport.Structured(completeW1).GetProperty("barCountDrawn").GetInt32();

        Assert.Equal(partialCount - 1, completeCount);
        Assert.True(McpTestSupport.Structured(completeW1).GetProperty("completeBarsOnly").GetBoolean());
    }

    [Fact]
    public async Task ExportIndicatorsSeparately_WritesMainAndStandalonePngs_AndSupportsSeriesTypeNone()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        // Main chart + 2 standalone indicator PNGs = 3 images.
        const string withMainArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":40,"width":640,"height":420,"exportSubdir":"ind_sep_main","exportIndicatorsSeparately":true,"fileNameSuffix":"Q1","overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20}}],"oscillators":[{"id":"rsi14","type":"RSI","parameters":{"Period":14}}]}""";
        using (JsonDocument resp = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", withMainArgs))!)
        {
            Assert.False(McpTestSupport.IsError(resp), McpTestSupport.Structured(resp).ToString());
            JsonElement res = McpTestSupport.Structured(resp);
            Assert.Equal(3, res.GetProperty("requested").GetInt32());
            Assert.Equal(3, res.GetProperty("succeeded").GetInt32());
            Assert.True(File.Exists(Path.Combine(_exportRoot, "ind_sep_main", "MSFT_D1_Q1.png")));
            Assert.True(File.Exists(Path.Combine(_exportRoot, "ind_sep_main", "MSFT_D1_ind_sma20_Q1.png")));
            Assert.True(File.Exists(Path.Combine(_exportRoot, "ind_sep_main", "MSFT_D1_ind_rsi14_Q1.png")));
        }

        // seriesType: "None" + exportIndicatorsSeparately: true -> only 2 standalone indicator PNGs, no main chart.
        const string indOnlyArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":40,"width":640,"height":420,"seriesType":"None","exportSubdir":"ind_sep_only","exportIndicatorsSeparately":true,"overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20}}],"oscillators":[{"id":"rsi14","type":"RSI","parameters":{"Period":14}}]}""";
        using (JsonDocument resp = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", indOnlyArgs))!)
        {
            Assert.False(McpTestSupport.IsError(resp), McpTestSupport.Structured(resp).ToString());
            JsonElement res = McpTestSupport.Structured(resp);
            Assert.Equal(2, res.GetProperty("requested").GetInt32());
            Assert.Equal(2, res.GetProperty("succeeded").GetInt32());
            Assert.False(File.Exists(Path.Combine(_exportRoot, "ind_sep_only", "MSFT_D1.png")));
            Assert.True(File.Exists(Path.Combine(_exportRoot, "ind_sep_only", "MSFT_D1_ind_sma20.png")));
            Assert.True(File.Exists(Path.Combine(_exportRoot, "ind_sep_only", "MSFT_D1_ind_rsi14.png")));
        }
    }

    [Fact]
    public async Task FileNameSuffixTraversalAndCaseInsensitiveCollisions_FailBeforeWritingAnyFile()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using (JsonDocument badSuffix = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"barCount":30,"width":640,"height":420,"exportSubdir":"bad_suf","fileNameSuffix":"../escape"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(badSuffix));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(badSuffix));
        }

        // Two indicators whose sanitized IDs collide case-insensitively ("sma20" vs "SMA20").
        using (JsonDocument collision = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"barCount":30,"width":640,"height":420,"exportSubdir":"collide_dir","exportIndicatorsSeparately":true,"overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20}},{"id":"SMA20","type":"EMA","parameters":{"Period":20}}]}"""))!)
        {
            Assert.True(McpTestSupport.IsError(collision));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(collision));
        }

        Assert.False(Directory.Exists(Path.Combine(_exportRoot, "collide_dir")));
    }

    [Fact]
    public async Task CompactBatchExport_EnforcesCompactLimitsAndBatchPixelCap()
    {
        // Standard 50-symbol cap is bypassed in compact mode (up to MaxCompactChartExportImages),
        // while MaxBatchTotalPixels still guards total pixel count.
        McpMessageDispatcher dispatcher = await StartAsync(
            limitOverrides: new[]
            {
                ("MaxChartExportSymbols", "2"),
                ("MaxChartExportImages", "2"),
                ("MaxCompactChartExportImages", "10"),
                ("MaxBatchTotalPixels", "1000000"),
            });

        // 800 * 700 = 560,000 pixels * 2 images (within MaxChartExportImages=2) = 1,120,000 > 1,000,000 -> LIMIT_EXCEEDED.
        using (JsonDocument tooManyPixels = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT","7203.T"],"timeFrames":["D1"],"barCount":60,"width":800,"height":700,"exportSubdir":"px_cap"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(tooManyPixels));
            Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(tooManyPixels));
        }

        // 160 * 40 = 6,400 pixels * 4 compact images (exceeds standard MaxChartExportImages=2, within MaxCompactChartExportImages=10) -> succeeds.
        using (JsonDocument withinCap = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT","7203.T"],"timeFrames":["D1","W1"],"preset":"Sparkline","width":160,"height":40,"exportSubdir":"px_ok"}"""))!)
        {
            Assert.False(McpTestSupport.IsError(withinCap), McpTestSupport.Structured(withinCap).ToString());
            Assert.Equal(4, McpTestSupport.Structured(withinCap).GetProperty("succeeded").GetInt32());
        }
    }

    [Fact]
    public async Task StandaloneIndicator_AllNullInWindow_RecordsIndicatorAllNullFailureWithoutCrashingBatch()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        // SMA(200) over lookbackBars=30 produces all-null values in the drawn window.
        const string allNullArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":30,"lookbackBars":30,"width":640,"height":420,"seriesType":"None","exportSubdir":"ind_all_null","overlays":[{"id":"sma200","type":"SMA","parameters":{"Period":200}}]}""";
        using JsonDocument resp = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", allNullArgs))!;
        Assert.False(McpTestSupport.IsError(resp), McpTestSupport.Structured(resp).ToString());
        JsonElement res = McpTestSupport.Structured(resp);
        Assert.Equal(1, res.GetProperty("requested").GetInt32());
        Assert.Equal(0, res.GetProperty("succeeded").GetInt32());
        Assert.Equal(1, res.GetProperty("failed").GetInt32());
        Assert.False(res.GetProperty("aborted").GetBoolean());
        JsonElement failure = Assert.Single(res.GetProperty("failures").EnumerateArray());
        Assert.Equal("INDICATOR_ALL_NULL", failure.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ExportIndicatorsSeparately_PriceRangeWithOscillatorOnly_IsRejected()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        const string badOscPriceRange = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":30,"width":640,"height":420,"exportIndicatorsSeparately":true,"yAxisScaleMode":"PriceRange","oscillators":[{"id":"rsi14","type":"RSI","parameters":{"Period":14}}]}""";
        using JsonDocument resp = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", badOscPriceRange))!;
        Assert.True(McpTestSupport.IsError(resp));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(resp));
    }

    private sealed class FixedAppearanceSource : IReadOnlyChartAppearanceSource
    {
        public Task<ChartAppearanceSnapshot> LoadSnapshotAsync(ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ChartAppearanceSnapshot(
                new GlobalChartSettings(),
                AppThemeMode.Light,
                ThemeColors.Light,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(),
                Array.Empty<string>()));
        }
    }
}

#nullable enable
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Batch 5 tests for headless non-MCP <c>--export-charts</c> CLI execution via <see cref="ChartExportCliRunner"/>.
/// </summary>
public sealed class ChartExportCliBatchTests : IDisposable
{
    private const int StoredDays = 180;
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(StoredDays, "msft", "7203.T");
    private readonly string _exportRoot = TestDataIsolationBootstrap.NewTempDirectory("McpExportCliTests");

    public void Dispose()
    {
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

    private IConfiguration BuildConfig(params (string Key, string Value)[] overrides)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        foreach ((string key, string value) in overrides)
        {
            values[$"AiIntegration:{key}"] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Fact]
    public async Task CliRunner_ExportsChartsWithCliSingleManifestAndCleanSummaryJson()
    {
        McpCommandLineResult parsed = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT,7203.T",
            "--timeframes", "D1",
            "--style", "AiRecognitionV1",
            "--bar-count", "30",
            "--width", "640",
            "--height", "420",
            "--export-subdir", "cli_run",
        });
        var cmd = Assert.IsType<McpCommand.ExportCharts>(parsed.Command);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        int exitCode = await ChartExportCliRunner.RunWithConfigurationAsync(
            cmd.Options,
            BuildConfig(),
            stdout,
            stderr,
            writeGatewayOverride: gateway);

        Assert.Equal(McpCommandLine.ExitOk, exitCode);
        string outText = stdout.ToString();
        Assert.EndsWith("\n", outText, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", outText, StringComparison.Ordinal);

        using JsonDocument summary = JsonDocument.Parse(outText.Trim());
        Assert.Equal(2, summary.RootElement.GetProperty("requested").GetInt32());
        Assert.Equal(2, summary.RootElement.GetProperty("succeeded").GetInt32());
        Assert.Equal(0, summary.RootElement.GetProperty("failed").GetInt32());
        Assert.True(summary.RootElement.GetProperty("manifestWritten").GetBoolean());
        Assert.Equal("cli_run/manifest.json", summary.RootElement.GetProperty("manifestRelativeKey").GetString());
        Assert.True(File.Exists(Path.Combine(_exportRoot, "cli_run", "manifest.json")));
        Assert.True(File.Exists(Path.Combine(_exportRoot, "cli_run", "MSFT_D1.png")));
        Assert.True(File.Exists(Path.Combine(_exportRoot, "cli_run", "7203-T_D1.png")));
    }

    [Fact]
    public async Task CliRunner_LoadsOverlaysFileViaCoreLoader_AndRejectsInvalidJsonWithExit64()
    {
        string overlaysDir = Path.Combine(_exportRoot, "_inputs");
        Directory.CreateDirectory(overlaysDir);
        string validFile = Path.Combine(overlaysDir, "overlays.json");
        File.WriteAllText(
            validFile,
            """[{"id":"sma10","type":"SMA","parameters":{"Period":10},"seriesColors":{"Main":"#3366FF"}}]""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        McpCommandLineResult parsedOk = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT",
            "--style", "AiRecognitionV1",
            "--bar-count", "30",
            "--width", "640",
            "--height", "420",
            "--overlays-file", validFile,
            "--export-subdir", "cli_ov",
        });
        var okCmd = Assert.IsType<McpCommand.ExportCharts>(parsedOk.Command);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = await ChartExportCliRunner.RunWithConfigurationAsync(
                okCmd.Options,
                BuildConfig(),
                stdout,
                stderr,
                writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot),
                appearanceSourceOverride: new IsolatedChartAppearanceSource());
            Assert.Equal(McpCommandLine.ExitOk, code);
            using JsonDocument summary = JsonDocument.Parse(stdout.ToString().Trim());
            Assert.Equal(1, summary.RootElement.GetProperty("succeeded").GetInt32());
        }

        string badFile = Path.Combine(overlaysDir, "bad_overlays.json");
        File.WriteAllText(badFile, "{not-an-array");
        McpCommandLineResult parsedBad = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT",
            "--overlays-file", badFile,
        });
        var badCmd = Assert.IsType<McpCommand.ExportCharts>(parsedBad.Command);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = await ChartExportCliRunner.RunWithConfigurationAsync(
                badCmd.Options,
                BuildConfig(),
                stdout,
                stderr,
                writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot),
                appearanceSourceOverride: new IsolatedChartAppearanceSource());
            Assert.Equal(McpCommandLine.ExitInvalidUsage, code);
            Assert.Equal(string.Empty, stdout.ToString());
            Assert.NotEmpty(stderr.ToString());
        }
    }

    [Fact]
    public async Task CliRunner_ReturnsExit1OnPartialFailure_AndExit2OnInvalidConfig()
    {
        McpCommandLineResult partial = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT,NOSUCH",
            "--style", "AiRecognitionV1",
            "--bar-count", "30",
            "--width", "640",
            "--height", "420",
            "--export-subdir", "cli_partial",
        });
        var partialCmd = Assert.IsType<McpCommand.ExportCharts>(partial.Command);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = await ChartExportCliRunner.RunWithConfigurationAsync(
                partialCmd.Options,
                BuildConfig(),
                stdout,
                stderr,
                writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot));
            Assert.Equal(McpCommandLine.ExitInitializationFailed, code);
            using JsonDocument summary = JsonDocument.Parse(stdout.ToString().Trim());
            Assert.Equal(1, summary.RootElement.GetProperty("succeeded").GetInt32());
            Assert.Equal(1, summary.RootElement.GetProperty("failed").GetInt32());
        }

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = await ChartExportCliRunner.RunWithConfigurationAsync(
                partialCmd.Options,
                BuildConfig(("MaxChartExportSymbols", "999999")),
                stdout,
                stderr,
                writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot));
            Assert.Equal(McpCommandLine.ExitInvalidConfiguration, code);
            Assert.Equal(string.Empty, stdout.ToString());
            Assert.Contains("Invalid configuration", stderr.ToString(), StringComparison.Ordinal);
        }
    }

    private sealed class IsolatedChartAppearanceSource : IReadOnlyChartAppearanceSource
    {
        public Task<ChartAppearanceSnapshot> LoadSnapshotAsync(ChartAppearanceThemeRequest themeRequest, CancellationToken cancellationToken = default)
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

    [Fact]
    public async Task CliRunner_AspectRatio_WritesExactDimensions_AndRejectsOutOfBoundsWithExit64()
    {
        McpCommandLineResult valid = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT",
            "--style", "AiRecognitionV1",
            "--bar-count", "30",
            "--width", "1000",
            "--aspect-ratio", "50",
            "--export-subdir", "cli_ar",
        });
        var validCmd = Assert.IsType<McpCommand.ExportCharts>(valid.Command);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = await ChartExportCliRunner.RunWithConfigurationAsync(
                validCmd.Options,
                BuildConfig(),
                stdout,
                stderr,
                writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot));
            Assert.Equal(McpCommandLine.ExitOk, code);
            string pngPath = Directory.GetFiles(Path.Combine(_exportRoot, "cli_ar"), "*.png", SearchOption.AllDirectories).Single();
            using var bmp = global::SkiaSharp.SKBitmap.Decode(pngPath);
            Assert.Equal(1000, bmp.Width);
            Assert.Equal(500, bmp.Height);
        }

        // Width 1500 * R 100 / 100 = 1500 height > MaxChartImageHeight (1200) -> Exit 64
        McpCommandLineResult outOfBounds = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT",
            "--style", "AiRecognitionV1",
            "--width", "1500",
            "--aspect-ratio", "100",
        });
        var oobCmd = Assert.IsType<McpCommand.ExportCharts>(outOfBounds.Command);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int code = await ChartExportCliRunner.RunWithConfigurationAsync(
                oobCmd.Options,
                BuildConfig(),
                stdout,
                stderr,
                writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot));
            Assert.Equal(McpCommandLine.ExitInvalidUsage, code);
            Assert.Equal(string.Empty, stdout.ToString());
            Assert.NotEmpty(stderr.ToString());
        }
    }

    [Fact]
    public async Task CliRunner_SparklinePresetAndFileNameSuffix_WritesCompactPngAndRejectsSkipWithOverwrite()
    {
        McpCommandLineResult conflict = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT",
            "--skip-unchanged",
            "--overwrite",
        });
        Assert.IsType<McpCommand.Invalid>(conflict.Command);

        McpCommandLineResult parsed = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT",
            "--preset", "Sparkline",
            "--background", "Transparent",
            "--theme-mode", "Dark",
            "--file-name-suffix", "mini",
            "--export-subdir", "cli_spark",
        });
        var cmd = Assert.IsType<McpCommand.ExportCharts>(parsed.Command);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = await ChartExportCliRunner.RunWithConfigurationAsync(
            cmd.Options,
            BuildConfig(),
            stdout,
            stderr,
            writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot),
            appearanceSourceOverride: new IsolatedChartAppearanceSource());

        Assert.Equal(McpCommandLine.ExitOk, code);
        string pngPath = Path.Combine(_exportRoot, "cli_spark", "MSFT_D1_mini.png");
        Assert.True(File.Exists(pngPath));
        using var bmp = global::SkiaSharp.SKBitmap.Decode(pngPath);
        Assert.Equal(160, bmp.Width);
        Assert.Equal(40, bmp.Height);
        Assert.Equal(0, bmp.GetPixel(0, 0).Alpha);

        McpCommandLineResult hexParsed = McpCommandLine.Parse(new[]
        {
            "--export-charts",
            "--symbols", "MSFT",
            "--preset", "Sparkline",
            "--background", "#1e293b",
            "--theme-mode", "Dark",
            "--export-subdir", "cli_hex",
        });
        var hexCmd = Assert.IsType<McpCommand.ExportCharts>(hexParsed.Command);
        using var hexOut = new StringWriter();
        using var hexErr = new StringWriter();
        int hexCode = await ChartExportCliRunner.RunWithConfigurationAsync(
            hexCmd.Options,
            BuildConfig(),
            hexOut,
            hexErr,
            writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot),
            appearanceSourceOverride: new IsolatedChartAppearanceSource());

        Assert.Equal(McpCommandLine.ExitOk, hexCode);
        string hexPngPath = Path.Combine(_exportRoot, "cli_hex", "MSFT_D1.png");
        Assert.True(File.Exists(hexPngPath));
        using var hexBmp = global::SkiaSharp.SKBitmap.Decode(hexPngPath);
        global::SkiaSharp.SKColor hexCorner = hexBmp.GetPixel(1, 1);
        Assert.Equal(255, hexCorner.Alpha);
        Assert.Equal(0x1E, hexCorner.Red);
        Assert.Equal(0x29, hexCorner.Green);
        Assert.Equal(0x3B, hexCorner.Blue);
    }
}

#nullable enable
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

[CollectionDefinition("ReservedNormalizationIsolation", DisableParallelization = true)]
public sealed class ReservedNormalizationIsolationCollection { }

[Collection("ReservedNormalizationIsolation")]
public sealed class ReservedNormalizationDiagnosticTests
{
    private const string Diagnostic = "exportExtension.defaultNormalizationBars is deprecated/reserved and ignored by MCP/CLI. Use AiIntegration:DefaultNormalizationBars or explicit per-call barCount instead.";

    [Theory]
    [InlineData(null, 60)]
    [InlineData(22, 22)]
    public async Task Composition_RealSourceLogsOnceAndReservedValuesDoNotChangeMcpOutput(int? configuredBars, int expectedBars)
    {
        using var fixture = new AppearanceFixture(configuredBars);
        using var environment = fixture.EnterEnvironment();
        string? baseline = null;
        foreach (int? persisted in new int?[] { null, 0, 2, 5000 })
        {
            fixture.WriteSettings(persisted);
            var before = fixture.SnapshotSettings();
            using var stderr = new StringWriter();
            using var runtime = McpServerComposition.Create(fixture.Configuration, new LogSink(stderr));
            Assert.IsType<LogSinkLogger<FileReadOnlyChartAppearanceSource>>(runtime.Services.GetRequiredService<ILogger<FileReadOnlyChartAppearanceSource>>());
            Assert.IsType<FileReadOnlyChartAppearanceSource>(runtime.Services.GetRequiredService<IReadOnlyChartAppearanceSource>());
            await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
            for (int iteration = 0; iteration < 2; iteration++)
            {
                using var response = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image", RenderArguments()))!;
                Assert.False(McpTestSupport.IsError(response), response.RootElement.GetRawText());
                string body = McpTestSupport.Structured(response).GetRawText();
                Assert.Equal(expectedBars, McpTestSupport.Structured(response).GetProperty("barCountDrawn").GetInt32());
                baseline ??= body;
                Assert.Equal(baseline, body);
                Assert.DoesNotContain("defaultNormalizationBars", response.RootElement.GetRawText(), StringComparison.Ordinal);
                SaveEvidence($"mcp_{configuredBars}_{persisted}_{iteration}.json", response.RootElement.GetRawText());
            }
            using var explicitResponse = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image", RenderArguments(13)))!;
            Assert.False(McpTestSupport.IsError(explicitResponse), explicitResponse.RootElement.GetRawText());
            Assert.Equal(13, McpTestSupport.Structured(explicitResponse).GetProperty("barCountDrawn").GetInt32());
            AssertDiagnostic(stderr.ToString(), persisted.HasValue ? 1 : 0);
            Assert.Equal(before, fixture.SnapshotSettings());
            SaveEvidence($"mcp_{configuredBars}_{persisted}.stderr.txt", stderr.ToString());
        }
        using var quiet = new StringWriter();
        using var quietRuntime = McpServerComposition.Create(fixture.Configuration, new LogSink(quiet, quiet: true));
        await quietRuntime.Services.GetRequiredService<IReadOnlyChartAppearanceSource>().LoadSnapshotAsync();
        Assert.Equal(string.Empty, quiet.ToString());
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData(22, 22)]
    public async Task Cli_RealRegistrationKeepsSummaryAndPixelsIndependentOfReservedValue(int? configuredBars, int expectedBars)
    {
        using var fixture = new AppearanceFixture(configuredBars);
        using var environment = fixture.EnterEnvironment();
        SkiaSharp.SKColor[]? baselinePixels = null;
        KeyValuePair<string, string>[]? baselineMetadata = null;
        foreach (int? persisted in new int?[] { null, 0, 2, 5000 })
        {
            fixture.WriteSettings(persisted);
            var before = fixture.SnapshotSettings();
            string subdir = "case_" + (persisted?.ToString(CultureInfo.InvariantCulture) ?? "null");
            var command = Assert.IsType<McpCommand.ExportCharts>(McpCommandLine.Parse(new[]
            {
                "--export-charts", "--symbols", "MSFT", "--preset", "Sparkline",
                "--width", "160", "--height", "40", "--export-subdir", subdir
            }).Command);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exit = await ChartExportCliRunner.RunWithConfigurationAsync(command.Options, fixture.Configuration,
                stdout, stderr, writeGatewayOverride: new FileChartExportWriteGateway(fixture.ExportRoot));
            Assert.Equal(0, exit);
            using var summary = JsonDocument.Parse(stdout.ToString());
            Assert.Equal(1, summary.RootElement.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, summary.RootElement.GetProperty("failed").GetInt32());
            Assert.DoesNotContain("defaultNormalizationBars", stdout.ToString(), StringComparison.Ordinal);
            AssertDiagnostic(stderr.ToString(), persisted.HasValue ? 1 : 0);
            byte[] png = File.ReadAllBytes(Path.Combine(fixture.ExportRoot, subdir, "MSFT_D1.png"));
            using var bitmap = SkiaSharp.SKBitmap.Decode(png);
            Assert.Equal(160, bitmap.Width);
            Assert.Equal(40, bitmap.Height);
            baselinePixels ??= bitmap.Pixels;
            Assert.Equal(baselinePixels, bitmap.Pixels);
            // The existing exporter adds a per-export creation time, not a rendering difference.
            var metadata = PngMetadataEncoder.ReadItxtMetadata(png);
            Assert.True(DateTime.TryParseExact(metadata["Creation Time"], "o", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTime created));
            Assert.Equal(DateTimeKind.Utc, created.Kind);
            var stableMetadata = metadata.Where(pair => pair.Key != "Creation Time").OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            baselineMetadata ??= stableMetadata;
            Assert.Equal(baselineMetadata, stableMetadata);
            string manifest = File.ReadAllText(Path.Combine(fixture.ExportRoot, subdir, "manifest.json"));
            using var manifestJson = JsonDocument.Parse(manifest);
            Assert.Equal(expectedBars, Assert.Single(manifestJson.RootElement.GetProperty("entries").EnumerateArray()).GetProperty("barCountDrawn").GetInt32());
            Assert.Equal(before, fixture.SnapshotSettings());
            SaveEvidence($"cli_{configuredBars}_{persisted}.stdout.json", stdout.ToString());
            SaveEvidence($"cli_{configuredBars}_{persisted}.stderr.txt", stderr.ToString());
            SaveEvidence($"cli_{configuredBars}_{persisted}.manifest.json", manifest);
        }
    }

    [Fact]
    public async Task RealChildProcess_ProtocolCliAndHelpKeepDiagnosticOffStdout()
    {
        using var fixture = new AppearanceFixture(22);
        fixture.WriteSettings(5000);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var before = fixture.SnapshotSettings();
        using (Process process = McpServerHostTests.StartIsolatedServer(fixture.Data.Root))
        {
            try
            {
                await process.StandardInput.WriteLineAsync(McpTestSupport.InitializeMessage);
                using var init = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(timeout.Token))!);
                Assert.True(init.RootElement.TryGetProperty("result", out _));
                for (int call = 1; call <= 2; call++)
                {
                    await process.StandardInput.WriteLineAsync(McpTestSupport.CallMessage(call, "sa_render_chart_image", RenderArguments()));
                    string raw = (await process.StandardOutput.ReadLineAsync(timeout.Token))!;
                    using var response = JsonDocument.Parse(raw);
                    Assert.False(McpTestSupport.IsError(response), raw);
                    Assert.Equal(22, McpTestSupport.Structured(response).GetProperty("barCountDrawn").GetInt32());
                    Assert.DoesNotContain("defaultNormalizationBars", raw, StringComparison.Ordinal);
                    SaveEvidence($"process_mcp_{call}.stdout.json", raw);
                }
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
                Assert.Null(await process.StandardOutput.ReadLineAsync(timeout.Token));
                string stderr = await McpServerHostTests.ErrorOutputAsync(process).WaitAsync(timeout.Token);
                AssertDiagnostic(stderr, 1);
                SaveEvidence("process_mcp.stderr.txt", stderr);
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
        foreach (bool help in new[] { false, true })
        {
            string[] args = help ? new[] { "--help" } : new[] { "--export-charts", "--symbols", "MSFT", "--preset", "Sparkline", "--bar-count", "13", "--width", "160", "--height", "40", "--export-subdir", "child" };
            using Process process = McpServerHostTests.StartIsolatedServer(fixture.Data.Root, args);
            try
            {
                process.StandardInput.Close();
                Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                string stdout = await output;
                string stderr = await McpServerHostTests.ErrorOutputAsync(process).WaitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
                Assert.DoesNotContain("defaultNormalizationBars", stdout, StringComparison.Ordinal);
                if (help) { Assert.NotEmpty(stdout); Assert.Equal(string.Empty, stderr); }
                else
                {
                    using var summary = JsonDocument.Parse(stdout);
                    Assert.Equal(1, summary.RootElement.GetProperty("succeeded").GetInt32());
                    AssertDiagnostic(stderr, 1);
                    string manifest = File.ReadAllText(Path.Combine(fixture.Data.Root, "Exports", "Charts", "child", "manifest.json"));
                    Assert.Contains("\"barCountDrawn\": 13", manifest, StringComparison.Ordinal);
                    SaveEvidence("process_cli.manifest.json", manifest);
                }
                SaveEvidence($"process_{(help ? "help" : "cli")}.stdout.txt", stdout);
                SaveEvidence($"process_{(help ? "help" : "cli")}.stderr.txt", stderr);
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
        Assert.Equal(before, fixture.SnapshotSettings());
    }

    private static string RenderArguments(int? barCount = null) =>
        "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\",\"style\":\"UserSettings\",\"preset\":\"Sparkline\",\"width\":160,\"height\":40" +
        (barCount.HasValue ? ",\"barCount\":" + barCount.Value.ToString(CultureInfo.InvariantCulture) : "") + "}";

    private static void AssertDiagnostic(string stderr, int count)
    {
        string[] lines = stderr.Split('\n').Where(line => line.Contains("defaultNormalizationBars", StringComparison.Ordinal)).ToArray();
        Assert.Equal(count, lines.Length);
        Assert.All(lines, line => Assert.Equal("[StockAnalyzer.McpServer] INFO Warning: " + Diagnostic, line.TrimEnd('\r')));
    }

    private static void SaveEvidence(string name, string text)
    {
        string? root = Environment.GetEnvironmentVariable("SA_IP07_EVIDENCE_DIR");
        if (string.IsNullOrEmpty(root)) return;
        string directory = Path.Combine(root, "wire");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, Guid.NewGuid().ToString("N") + "_" + name), text);
    }

    private sealed class AppearanceFixture : IDisposable
    {
        internal ReadOnlyDataTreeFixture Data { get; } = ReadOnlyDataTreeFixture.Create(80, "MSFT");
        internal IConfiguration Configuration { get; }
        internal string ExportRoot => Path.Combine(Data.Root, "Exports", "Charts");
        private string ConfigRoot => Path.Combine(Data.Root, "Config");
        internal AppearanceFixture(int? bars)
        {
            Directory.CreateDirectory(ConfigRoot);
            Directory.CreateDirectory(Path.Combine(Data.Root, "IndicatorDefaults"));
            File.WriteAllText(Path.Combine(ConfigRoot, FileReadOnlyChartAppearanceSource.ThemeFileName), "{\"Mode\":0}");
            File.WriteAllText(Path.Combine(Data.Root, "IndicatorDefaults", FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName), "[]");
            var values = McpTestSupport.DataTreeConfiguration(Data);
            if (bars.HasValue) values["AiIntegration:DefaultNormalizationBars"] = bars.Value.ToString(CultureInfo.InvariantCulture);
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
            File.WriteAllText(Path.Combine(ConfigRoot, McpServerSettings.UserConfigFileName), JsonSerializer.Serialize(new
            {
                AiIntegration = bars.HasValue ? new Dictionary<string, int> { ["DefaultNormalizationBars"] = bars.Value } : new(),
                MarketDataSettings = new { TickerListPath = Data.TickerListPath }
            }));
        }
        internal void WriteSettings(int? bars) => File.WriteAllText(Path.Combine(ConfigRoot, FileReadOnlyChartAppearanceSource.ChartSettingsFileName),
            JsonSerializer.Serialize(new { exportExtension = new { defaultNormalizationBars = bars } }));
        internal string[] SnapshotSettings() => ReadOnlyDataTreeFixture.SnapshotOf(ConfigRoot).Concat(ReadOnlyDataTreeFixture.SnapshotOf(Path.Combine(Data.Root, "IndicatorDefaults"))).ToArray();
        internal IDisposable EnterEnvironment() => new EnvironmentScope(Data.Root);
        public void Dispose() => Data.Dispose();
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly string? enabled = Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable);
        private readonly string? root = Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable);
        internal EnvironmentScope(string dataRoot)
        {
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, "1");
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, dataRoot);
        }
        public void Dispose()
        {
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, enabled);
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, root);
        }
    }
}
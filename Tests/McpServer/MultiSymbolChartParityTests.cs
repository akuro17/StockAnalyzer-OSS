#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class MultiSymbolChartParityTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(180, "msft", "7203.T", "aapl", "ext20a", "ext20b");
    private readonly string _exportRoot = TestDataIsolationBootstrap.NewTempDirectory("McpComparisonParity");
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
        }
    }

    private async Task<McpMessageDispatcher> StartAsync(bool enableChartExport = true)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        McpServerRuntime runtime = McpServerComposition.Create(
            configuration,
            new LogSink(new StringWriter(), quiet: true),
            enableChartExport: enableChartExport,
            chartExportsDirectory: _exportRoot);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task ExplicitMembersRejectInvalidTypesAndCannotReuseSkippedPngForHiddenIndicator()
    {
        var dispatch=await StartAsync();
        const string members="[{\"symbol\":\"EXT20A\",\"chartType\":\"Line\"},{\"symbol\":\"EXT20B\",\"chartType\":\"Line\",\"color\":\"#E2345A\",\"visible\":false}]";
        string prefix="{\"style\":\"UserSettings\",\"barCount\":30,\"comparisonSeries\":"+members;
        using var first=(await McpTestSupport.CallAsync(dispatch,"sa_export_chart_images",prefix+",\"timeFrames\":[\"D1\"]}"))!;
        Assert.Equal(1,McpTestSupport.Structured(first).GetProperty("succeeded").GetInt32());
        string png=Assert.Single(Directory.GetFiles(_exportRoot,"*.png"));byte[] original=File.ReadAllBytes(png);
        using var bad=(await McpTestSupport.CallAsync(dispatch,"sa_export_chart_images",prefix
            +",\"timeFrames\":[\"D1\"],\"overlays\":[{\"id\":\"ma\",\"type\":\"SMA\",\"targetSymbol\":\"EXT20B\"}]}"))!;
        var failed=McpTestSupport.Structured(bad);
        Assert.Equal(0,failed.GetProperty("skipped").GetInt32()); Assert.Equal(1,failed.GetProperty("failed").GetInt32());
        Assert.Equal("InvalidArgument",failed.GetProperty("failures")[0].GetProperty("code").GetString());
        Assert.Contains("hidden",failed.GetProperty("failures")[0].GetProperty("message").GetString());
        Assert.Equal(original, File.ReadAllBytes(png));
        foreach(string wrong in new[]{members.Replace("#E2345A","#f00"),members.Replace("#E2345A","#FFE2345A"),members.Replace("false","\"false\"")})
        {
            using var invalid=(await McpTestSupport.CallAsync(dispatch,"sa_render_chart_image",
                "{\"symbol\":\"EXT20A\",\"timeFrame\":\"D1\",\"style\":\"UserSettings\",\"comparisonSeries\":"+wrong+"}"))!;
            Assert.True(McpTestSupport.IsError(invalid));
            Assert.Equal("INVALID_ARGUMENT",McpTestSupport.Structured(invalid).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task RenderChartImage_ComparisonSeries_EnforcesStyleAndPrimaryMatch()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        // Style defaults to AiRecognitionV1 -> omitted style with comparisonSeries must fail closed (INVALID_ARGUMENT)
        using JsonDocument missingStyle = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
            "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\",\"comparisonSeries\":[{\"symbol\":\"MSFT\",\"chartType\":\"Candlestick\"},{\"symbol\":\"7203-T\",\"chartType\":\"Line\"}]}"))!;
        Assert.True(McpTestSupport.IsError(missingStyle));
        JsonElement missingErr = McpTestSupport.Structured(missingStyle);
        Assert.Equal("INVALID_ARGUMENT", missingErr.GetProperty("code").GetString());
        Assert.Equal("style", missingErr.GetProperty("param").GetString());

        // Mismatch between required top-level symbol and comparisonSeries[0].symbol must reject
        using JsonDocument mismatch = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
            "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\",\"style\":\"UserSettings\",\"comparisonSeries\":[{\"symbol\":\"7203-T\",\"chartType\":\"Line\"},{\"symbol\":\"MSFT\"}]}"))!;
        Assert.True(McpTestSupport.IsError(mismatch));
        JsonElement mismatchErr = McpTestSupport.Structured(mismatch);
        Assert.Equal("INVALID_ARGUMENT", mismatchErr.GetProperty("code").GetString());
        Assert.Equal("comparisonSeries[0].symbol", mismatchErr.GetProperty("param").GetString());

        // Non-time-domain ChartType returns INCOMPATIBLE_AXIS_KIND
        using JsonDocument badAxis = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
            "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\",\"style\":\"UserSettings\",\"comparisonSeries\":[{\"symbol\":\"MSFT\",\"chartType\":\"Renko\"},{\"symbol\":\"7203-T\"}]}"))!;
        Assert.True(McpTestSupport.IsError(badAxis));
        Assert.Equal("INCOMPATIBLE_AXIS_KIND", McpTestSupport.Structured(badAxis).GetProperty("code").GetString());

        // Duplicate canonical symbol returns INVALID_ARGUMENT naming offending index
        using JsonDocument dup = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
            "{\"symbol\":\"7203-T\",\"timeFrame\":\"D1\",\"style\":\"UserSettings\",\"comparisonSeries\":[{\"symbol\":\"7203.T\"},{\"symbol\":\"7203-T\"}]}"))!;
        Assert.True(McpTestSupport.IsError(dup));
        JsonElement dupErr = McpTestSupport.Structured(dup);
        Assert.Equal("INVALID_ARGUMENT", dupErr.GetProperty("code").GetString());
        Assert.Equal("comparisonSeries[1].symbol", dupErr.GetProperty("param").GetString());
    }

    [Fact]
    public async Task RenderChartImage_ComparisonSeries_RendersWithIndicatorsAndBasisMetadata()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument doc = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
            "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\",\"barCount\":30,\"style\":\"UserSettings\",\"normalize\":\"PercentChange\","
            + "\"overlays\":[{\"id\":\"sma5\",\"type\":\"SMA\",\"parameters\":{\"Period\":5}}],"
            + "\"oscillators\":[{\"id\":\"rsi14\",\"type\":\"RSI\",\"parameters\":{\"Period\":14}}],"
            + "\"comparisonSeries\":[{\"symbol\":\"MSFT\",\"chartType\":\"OHLCBar\"},{\"symbol\":\"7203-T\",\"chartType\":\"HeikinAshi\"},{\"symbol\":\"AAPL\",\"chartType\":\"Dot\"}]}"))!;

        Assert.False(McpTestSupport.IsError(doc));
        JsonElement structured = McpTestSupport.Structured(doc);
        Assert.Equal("PercentChange", structured.GetProperty("renderConditions").GetProperty("normalize").GetString());
        JsonElement cmpSeries = structured.GetProperty("comparisonSeries");
        Assert.Equal(3, cmpSeries.GetArrayLength());
        Assert.Equal("MSFT", cmpSeries[0].GetProperty("symbol").GetString());
        Assert.Equal("OHLCBar", cmpSeries[0].GetProperty("chartType").GetString());
        Assert.Equal("7203-T", cmpSeries[1].GetProperty("symbol").GetString());
        Assert.Equal("HeikinAshi", cmpSeries[1].GetProperty("chartType").GetString());
        Assert.False(string.IsNullOrEmpty(structured.GetProperty("styleHash").GetString()));

        JsonElement content = McpTestSupport.Result(doc).GetProperty("content");
        Assert.Equal(2, content.GetArrayLength());
        Assert.Equal("image", content[1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task ExportChartImages_ComparisonSeries_EnforcesMutualExclusionsAndWritesFixedLengthFilename()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        // Mutual exclusion with symbols / groupId / skipUnchanged / offset
        using JsonDocument both = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images",
            "{\"symbols\":[\"MSFT\"],\"comparisonSeries\":[{\"symbol\":\"MSFT\"}]}"))!;
        Assert.True(McpTestSupport.IsError(both));
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.Structured(both).GetProperty("code").GetString());

        using JsonDocument withSkip = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images",
            "{\"comparisonSeries\":[{\"symbol\":\"MSFT\"}],\"skipUnchanged\":true,\"manifestMode\":\"Merge\"}"))!;
        Assert.True(McpTestSupport.IsError(withSkip));
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.Structured(withSkip).GetProperty("code").GetString());

        using JsonDocument withOffset = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images",
            "{\"comparisonSeries\":[{\"symbol\":\"MSFT\"}],\"offset\":1}"))!;
        Assert.True(McpTestSupport.IsError(withOffset));
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.Structured(withOffset).GetProperty("code").GetString());

        // Real comparison export succeeds with fixed-length _cmp_<hash8>_D1.png filename
        using JsonDocument okDoc = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images",
            "{\"comparisonSeries\":[{\"symbol\":\"MSFT\",\"chartType\":\"Candlestick\"},{\"symbol\":\"7203-T\",\"chartType\":\"Line\"}],\"timeFrames\":[\"D1\"],\"barCount\":25}"))!;
        Assert.False(McpTestSupport.IsError(okDoc));
        JsonElement ok = McpTestSupport.Structured(okDoc);
        Assert.Equal(1, ok.GetProperty("succeeded").GetInt32());
        Assert.Equal(0, ok.GetProperty("failed").GetInt32());
        Assert.Single(Directory.GetFiles(_exportRoot, "MSFT_cmp_*_D1.png"));
    }

    [Fact]
    public async Task RenderChartImage_ComparisonBeforeDataExists_ReturnsNoComparableSeries()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument doc = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
            "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\",\"startDate\":\"1990-01-01\",\"endDate\":\"1990-02-01\",\"style\":\"UserSettings\","
            + "\"comparisonSeries\":[{\"symbol\":\"MSFT\",\"chartType\":\"Line\"},{\"symbol\":\"7203-T\",\"chartType\":\"Line\"}]}"))!;
        Assert.True(McpTestSupport.IsError(doc));
        Assert.Equal("NO_COMPARABLE_SERIES", McpTestSupport.Structured(doc).GetProperty("code").GetString());
    }

    [Fact]
    public void ComparisonPathValidator_ProducesFixedLengthSafeNames()
    {
        string file = ChartExportPathValidator.BuildComparisonChartPngFileName("7203-T", "12345678", "D1", new DateOnly(2025, 1, 15), "cmp_v1");
        Assert.Equal("7203-T_cmp_12345678_D1_cmp_v1_20250115.png", file);
    }

    [Fact]
    public async Task CliRunner_ComparisonSeriesFlag_ExportsComparisonPng()
    {
        Directory.CreateDirectory(_exportRoot);
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        McpCommandLineResult parsed = McpCommandLine.Parse(new[]
        {
            McpCommandLine.ExportChartsToken,
            "--comparison-series", "MSFT:Candlestick,7203-T:Area",
            "--timeframes", "D1",
            "--bar-count", "20",
        });
        var cmd = Assert.IsType<McpCommand.ExportCharts>(parsed.Command);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = await ChartExportCliRunner.RunWithConfigurationAsync(
            cmd.Options,
            configuration,
            stdout,
            stderr,
            writeGatewayOverride: new FileChartExportWriteGateway(_exportRoot, new StockAnalyzer.McpServer.Limits.McpLimits().MaxManifestBytes),
            cancellationToken: CancellationToken.None);

        Assert.Equal(McpCommandLine.ExitOk, exitCode);
        Assert.Single(Directory.GetFiles(_exportRoot, "MSFT_cmp_*_D1.png"));
    }
}

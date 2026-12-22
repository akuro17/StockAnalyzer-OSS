using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Verifies literal-first symbol resolution parity across all MCP entrypoints and prompts (D1-A),
/// including multi-hyphen registered tickers (<c>DX-Y.NYB</c>/<c>DX-Y-NYB</c>), colliding subtraction symbols,
/// 0-row daily files, empty master lists, progressive discovery, and physical-only rejections.
/// </summary>
public sealed class SymbolResolutionEntryPointParityTests : IDisposable
{
    private const int Days = 45;
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(
        Days,
        "DX-Y.NYB",
        "7203.T",
        "7267.T",
        "9984-9983",
        "9984.T",
        "9983.T");

    private readonly List<McpServerRuntime> _runtimes = new();
    private readonly string _exportsDir = TestDataIsolationBootstrap.NewTempDirectory("CMT01Exports");

    public SymbolResolutionEntryPointParityTests()
    {
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, "OFFLIST", Days);
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
        if (Directory.Exists(_exportsDir))
        {
            Directory.Delete(_exportsDir, recursive: true);
        }
    }

    private async Task<McpMessageDispatcher> StartAsync(bool progressiveDiscovery = false, bool enableChartExport = false)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(_fixture))
            .Build();
        McpServerRuntime runtime = McpServerComposition.Create(
            configuration,
            new LogSink(new StringWriter()),
            progressiveDiscovery: progressiveDiscovery,
            enableChartExport: enableChartExport,
            chartExportsDirectory: _exportsDir);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string tool, string argumentsJson)
        => (await McpTestSupport.CallAsync(dispatcher, tool, argumentsJson))!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredMultiHyphen_ResolvesLiterallyAcrossCandlesMetadataCoverageDrawingsAndImages(bool progressiveDiscovery)
    {
        await _fixture.SeedMetadataAsync("DX-Y-NYB", TickerMetadata.Unknown with { ShortName = "DXY" });
        var dispatcher = await StartAsync(progressiveDiscovery: progressiveDiscovery);

        async Task<JsonDocument> CallToolAsync(string name, string argsJson)
        {
            if (!progressiveDiscovery)
            {
                return await CallAsync(dispatcher, name, argsJson);
            }

            string wrapped = $$"""{"toolName":"{{name}}","arguments":{{argsJson}}}""";
            return await CallAsync(dispatcher, "sa_invoke_tool", wrapped);
        }

        using var candlesDot = await CallToolAsync("sa_get_candles", """{"symbol":"DX-Y.NYB","timeFrame":"D1","count":15}""");
        using var candlesHyphen = await CallToolAsync("sa_get_candles", """{"symbol":"dx-y-nyb","timeFrame":"D1","count":15}""");
        Assert.False(McpTestSupport.IsError(candlesDot));
        Assert.Equal(McpTestSupport.Structured(candlesDot).GetRawText(), McpTestSupport.Structured(candlesHyphen).GetRawText());
        Assert.Equal("DX-Y-NYB", McpTestSupport.Structured(candlesDot).GetProperty("symbol").GetString());

        using var metadata = await CallToolAsync("sa_get_ticker_metadata", """{"symbols":["DX-Y.NYB","DX-Y-NYB"]}""");
        Assert.False(McpTestSupport.IsError(metadata));
        var metaResults = McpTestSupport.Structured(metadata).GetProperty("results").EnumerateArray().ToArray();
        Assert.Single(metaResults);
        Assert.Equal("DX-Y-NYB", metaResults[0].GetProperty("symbol").GetString());
        Assert.True(metaResults[0].GetProperty("found").GetBoolean());

        using var coverage = await CallToolAsync("sa_get_symbol_coverage", """{"symbols":["DX-Y.NYB","DX-Y-NYB"]}""");
        Assert.False(McpTestSupport.IsError(coverage));
        var covResults = McpTestSupport.Structured(coverage).GetProperty("results").EnumerateArray().ToArray();
        Assert.Single(covResults);
        Assert.Equal("DX-Y-NYB", covResults[0].GetProperty("symbol").GetString());
        Assert.True(covResults[0].GetProperty("found").GetBoolean());

        using var imgDot = await CallToolAsync("sa_render_chart_image", """{"symbol":"DX-Y.NYB","timeFrame":"D1","barCount":15,"style":"UserSettings","preset":"Sparkline"}""");
        using var imgHyphen = await CallToolAsync("sa_render_chart_image", """{"symbol":"DX-Y-NYB","timeFrame":"D1","barCount":15,"style":"UserSettings","preset":"Sparkline"}""");
        Assert.False(McpTestSupport.IsError(imgDot));
        Assert.Equal(
            McpTestSupport.Structured(imgDot).GetProperty("dataAsOf").GetString(),
            McpTestSupport.Structured(imgHyphen).GetProperty("dataAsOf").GetString());
    }

    [Fact]
    public async Task AllD1AEntryPoints_PreserveMultiHyphenLiterals_AndKeepSpacedSubtractionFormula()
    {
        var dispatcher = await StartAsync(enableChartExport: true);

        // 1. sa_calculate_indicators_batch
        using var batchInd = await CallAsync(dispatcher, "sa_calculate_indicators_batch",
            """{"symbols":["DX-Y.NYB","DX-Y-NYB","9984-9983","9984 - 9983"],"timeFrame":"D1","indicators":[{"id":"sma5","type":"SMA","parameters":{"Period":5}}]}""");
        Assert.False(McpTestSupport.IsError(batchInd));
        var items = McpTestSupport.Structured(batchInd).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "DX-Y-NYB", "9984-9983", "9984-T - 9983-T" }, items.Select(i => i.GetProperty("symbol").GetString()).ToArray());
        Assert.All(items, i => Assert.True(i.GetProperty("isSuccessful").GetBoolean()));

        // 2. sa_calculate_cross_asset_stats (benchmark + symbols)
        using var crossAsset = await CallAsync(dispatcher, "sa_calculate_cross_asset_stats",
            """{"symbols":["DX-Y.NYB","7203-T"],"benchmark":"9984-9983","timeFrame":"D1","lookbackBars":30}""");
        Assert.False(McpTestSupport.IsError(crossAsset), McpTestSupport.Structured(crossAsset).GetRawText());
        Assert.Empty(McpTestSupport.Structured(crossAsset).GetProperty("excludedSymbols").EnumerateArray());
        Assert.Equal(
            new[] { "DX-Y-NYB", "7203-T" },
            McpTestSupport.Structured(crossAsset).GetProperty("betaAlpha").EnumerateArray()
                .Select(b => b.GetProperty("symbol").GetString())
                .ToArray());

        // 3. sa_calculate_market_breadth
        using var breadth = await CallAsync(dispatcher, "sa_calculate_market_breadth",
            """{"symbols":["DX-Y.NYB","9984-9983"],"timeFrame":"D1","lookbackBars":30}""");
        Assert.False(McpTestSupport.IsError(breadth), McpTestSupport.Structured(breadth).GetRawText());

        // 4. sa_calculate_relative_performance
        using var relPerf = await CallAsync(dispatcher, "sa_calculate_relative_performance",
            """{"symbol":"7203-T","comparisonSymbols":["DX-Y.NYB","DX-Y-NYB","9984-9983"],"timeFrame":"D1","lookbackBars":30}""");
        Assert.False(McpTestSupport.IsError(relPerf), McpTestSupport.Structured(relPerf).GetRawText());

        // 5. sa_filter_tickers
        using var filter = await CallAsync(dispatcher, "sa_filter_tickers",
            """{"symbols":["DX-Y.NYB","9984-9983"],"rules":[{"field":"Close","operator":">","value":"0"}]}""");
        Assert.False(McpTestSupport.IsError(filter), McpTestSupport.Structured(filter).GetRawText());
        Assert.Equal(
            new[] { "9984-9983", "DX-Y-NYB" },
            McpTestSupport.Structured(filter).GetProperty("matches").EnumerateArray()
                .Select(m => m.GetProperty("symbol").GetString())
                .ToArray());

        // 6. sa_run_screener with literal multi-hyphen ComparisonSymbol
        using var screener = await CallAsync(dispatcher, "sa_run_screener",
            """{"symbols":["7203-T"],"timeFrame":"D1","conditionTree":{"left":{"indicator":"Correlation","parameters":{"Period":10,"ComparisonSymbol":"DX-Y.NYB"}},"comparison":"GreaterThan","right":-2}}""");
        Assert.False(McpTestSupport.IsError(screener), McpTestSupport.Structured(screener).GetRawText());

        // 7. sa_run_backtest with literal multi-hyphen symbol & ComparisonSymbol
        using var backtest = await CallAsync(dispatcher, "sa_run_backtest",
            """{"symbol":"DX-Y.NYB","conditions":{"entryLong":{"left":{"indicator":"Correlation","parameters":{"Period":10,"ComparisonSymbol":"9984-9983"}},"comparison":"GreaterThan","right":-2},"exitLong":{"left":{"price":"Close"},"comparison":"LessThan","right":0}}}""");
        Assert.False(McpTestSupport.IsError(backtest), McpTestSupport.Structured(backtest).GetRawText());

        // 8. sa_export_chart_images
        using var export = await CallAsync(dispatcher, "sa_export_chart_images",
            """{"symbols":["DX-Y.NYB","DX-Y-NYB"],"timeFrames":["D1"],"barCount":15,"style":"UserSettings","preset":"Sparkline"}""");
        Assert.False(McpTestSupport.IsError(export), McpTestSupport.Structured(export).GetRawText());
        Assert.Equal(1, McpTestSupport.Structured(export).GetProperty("requested").GetInt32());
        Assert.Equal(1, McpTestSupport.Structured(export).GetProperty("succeeded").GetInt32());

        // 9. Physical-only allowSynthetic:false tool accepts DX-Y.NYB and rejects formula
        using var fundOk = await CallAsync(dispatcher, "sa_get_fundamentals", """{"symbols":["DX-Y.NYB"],"fields":["FiledRevenue"]}""");
        Assert.False(McpTestSupport.IsError(fundOk), McpTestSupport.Structured(fundOk).GetRawText());
        using var fundReject = await CallAsync(dispatcher, "sa_get_fundamentals", """{"symbols":["7203 - 7267"],"fields":["FiledRevenue"]}""");
        Assert.True(McpTestSupport.IsError(fundReject));
        Assert.Equal("symbols[0]", McpTestSupport.Structured(fundReject).GetProperty("param").GetString());

        // 10. McpPromptRegistry preserves DX-Y-NYB without inserting spaces
        using var prompt = JsonDocument.Parse((await dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":77,"method":"prompts/get","params":{"name":"technical_diagnosis","arguments":{"symbol":"DX-Y.NYB"}}}""",
            CancellationToken.None))!);
        string promptText = prompt.RootElement.GetProperty("result").GetProperty("messages")[0].GetProperty("content").GetProperty("text").GetString()!;
        Assert.Contains("DX-Y-NYB", promptText, StringComparison.Ordinal);
        Assert.DoesNotContain("DX - Y-NYB", promptText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptyMasterList_AndZeroRowDaily_ProduceSingleCoverageRowAndNullLastUpdated()
    {
        File.WriteAllText(_fixture.TickerListPath, "[]");
        string zeroPath = Path.Combine(_fixture.DailyDirectory, "ZEROROW.parquet");
        using (var conn = new DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"COPY (SELECT CAST('2024-01-01' AS DATE) AS date, 0.0 AS open, 0.0 AS high, 0.0 AS low, 0.0 AS close, CAST(0 AS BIGINT) AS volume WHERE FALSE) " +
                $"TO '{zeroPath.Replace('\\', '/')}' (FORMAT PARQUET)";
            cmd.ExecuteNonQuery();
        }

        var dispatcher = await StartAsync();

        // Empty master list must never produce duplicate coverage rows for aliases of one symbol (including unregistered dot/hyphen multi-hyphen).
        using var cov = await CallAsync(dispatcher, "sa_get_symbol_coverage", """{"symbols":["7203.T","7203-T","ZEROROW","DX-Y.NYB","DX-Y-NYB"]}""");
        Assert.False(McpTestSupport.IsError(cov));
        var results = McpTestSupport.Structured(cov).GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(3, results.Length);
        Assert.Equal("7203-T", results[0].GetProperty("symbol").GetString());
        Assert.Equal("ZEROROW", results[1].GetProperty("symbol").GetString());
        Assert.Equal(JsonValueKind.Null, results[1].GetProperty("timeSeriesLastUpdated").ValueKind);
        Assert.Equal("DX - Y-NYB", results[2].GetProperty("symbol").GetString());

        using var meta = await CallAsync(dispatcher, "sa_get_ticker_metadata", """{"symbols":["ZEROROW"]}""");
        Assert.False(McpTestSupport.IsError(meta));
        var metaItem = McpTestSupport.Structured(meta).GetProperty("results").EnumerateArray().Single();
        Assert.Equal(JsonValueKind.Null, metaItem.GetProperty("timeSeriesLastUpdated").ValueKind);
    }
}

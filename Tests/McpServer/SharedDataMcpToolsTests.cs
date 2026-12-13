#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.ReadOnly.SharedData;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class SharedDataMcpToolsTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dataTreeRoot;

    public SharedDataMcpToolsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_mcp_shared_tools_" + Guid.NewGuid().ToString("N"));
        _dataTreeRoot = Path.Combine(Path.GetTempPath(), "sa_mcp_shared_data_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "02_edinet"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "03_jquants"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "04_jpx-and-other"));
        Directory.CreateDirectory(Path.Combine(_dataTreeRoot, "Daily"));
        Directory.CreateDirectory(Path.Combine(_dataTreeRoot, "Weekly"));
        Directory.CreateDirectory(Path.Combine(_dataTreeRoot, "Monthly"));
        Directory.CreateDirectory(Path.Combine(_dataTreeRoot, "Metadata"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }

        if (Directory.Exists(_dataTreeRoot))
        {
            Directory.Delete(_dataTreeRoot, recursive: true);
        }
    }

    private void SeedSharedDataFiles()
    {
        var utf8NoBom = new UTF8Encoding(false);
        File.WriteAllText(
            Path.Combine(_tempRoot, "02_edinet", "edinet-constituent-manifest.jsonl"),
            "{\"code\":\"7203\",\"docID\":\"S100X001\",\"docTypeCode\":\"120\",\"filedDate\":\"2026-06-20\",\"periodStart\":\"2025-04-01\",\"periodEnd\":\"2026-03-31\",\"filerName\":\"Toyota\",\"path\":null,\"as_of\":\"2026-12-12\",\"source\":\"edinet_constituent\",\"schema_version\":\"1.0.0\"}\n",
            utf8NoBom);
        File.WriteAllText(
            Path.Combine(_tempRoot, "03_jquants", "jquants-summary-all.jsonl"),
            "{\"Code\":\"72030\",\"DiscDate\":\"2026-06-25\",\"CurFYEn\":\"2026-03-31\",\"CurPerType\":\"FY\",\"ShOutFY\":15794987460,\"TrShFY\":2258123450,\"DivAnn\":95}\n",
            utf8NoBom);
        File.WriteAllLines(
            Path.Combine(_tempRoot, "04_jpx-and-other", "company-master.csv"),
            new[]
            {
                "code,name,market,sector33,sector17,scale,is_stock,registered,fiscal_month,edinet_code,accounting_standard,consolidated_flag,listing_date,delisting_date,as_of,source,schema_version",
                "7203,Toyota,Prime,Transport,Auto,Core30,true,true,3,E02144,IFRS,Consolidated,,,2026-12-12,company_master_local_merge,1.0.0"
            },
            utf8NoBom);
        File.WriteAllLines(
            Path.Combine(_tempRoot, "04_jpx-and-other", "constituents-snapshot.csv"),
            new[]
            {
                "index_or_etf_code,constituent_code,weight,as_of,source,schema_version",
                "topix500,7203,,2026-12-11,index-constituents.json,1.0.0"
            },
            utf8NoBom);
    }

    private void SeedYahooDailyParquet(string canonicalSymbol, DateOnly fyDate, DateOnly latestDate, decimal latestClose, double postSplitRatio = 0.0)
    {
        var dailyDir = Path.Combine(_dataTreeRoot, "Daily");
        var filePath = Path.Combine(dailyDir, $"{canonicalSymbol}.parquet");
        var escaped = ParquetMarketDataProvider.FormatDuckDbPath(filePath);
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            COPY (
                SELECT * FROM (VALUES
                    (DATE '{fyDate:yyyy-MM-dd}', CAST({latestClose} AS DOUBLE), CAST({latestClose} AS DOUBLE), CAST({latestClose} AS DOUBLE), CAST({latestClose} AS DOUBLE), CAST(1000 AS BIGINT), CAST({latestClose} AS DOUBLE), CAST(0.0 AS DOUBLE), CAST(0.0 AS DOUBLE)),
                    (DATE '{latestDate:yyyy-MM-dd}', CAST({latestClose} AS DOUBLE), CAST({latestClose} AS DOUBLE), CAST({latestClose} AS DOUBLE), CAST({latestClose} AS DOUBLE), CAST(1000 AS BIGINT), CAST({latestClose} AS DOUBLE), CAST(0.0 AS DOUBLE), CAST({postSplitRatio} AS DOUBLE))
                ) AS t(date, open, high, low, close, volume, adj_close, dividends, stock_splits)
            ) TO '{escaped}' (FORMAT PARQUET)
            """;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task AllFourSharedDataTools_InvokeSuccessfullyAndReturnValidJson()
    {
        SeedSharedDataFiles();
        SeedYahooDailyParquet("7203-T", new DateOnly(2026, 3, 31), new DateOnly(2026, 12, 11), 2850.5m);
        var resolver = new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot });

        var edinetTool = new ListEdinetFilingsTool(new EdinetManifestSource(resolver));
        using (var args = JsonDocument.Parse("{\"symbol\":\"7203\",\"bundle\":\"constituent\"}"))
        {
            var json = await edinetTool.InvokeAsync(args.RootElement, CancellationToken.None);
            using var resp = JsonDocument.Parse(json);
            Assert.True(resp.RootElement.GetProperty("isSuccess").GetBoolean());
            Assert.Equal(1, resp.RootElement.GetProperty("totalCount").GetInt32());
        }

        var masterTool = new QueryCompanyMasterTool(new CompanyMasterSource(resolver));
        using (var args = JsonDocument.Parse("{\"symbol\":\"7203\"}"))
        {
            var json = await masterTool.InvokeAsync(args.RootElement, CancellationToken.None);
            using var resp = JsonDocument.Parse(json);
            Assert.True(resp.RootElement.GetProperty("isSuccess").GetBoolean());
            Assert.Equal(1, resp.RootElement.GetProperty("totalCount").GetInt32());
        }

        var indexTool = new ListIndexConstituentsTool(new IndexConstituentsSource(resolver));
        using (var args = JsonDocument.Parse("{\"indexCode\":\"topix500\"}"))
        {
            var json = await indexTool.InvokeAsync(args.RootElement, CancellationToken.None);
            using var resp = JsonDocument.Parse(json);
            Assert.True(resp.RootElement.GetProperty("isSuccess").GetBoolean());
            Assert.False(resp.RootElement.GetProperty("weightAvailable").GetBoolean());
        }

        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 1);
        var splitSource = new ParquetSplitDividendSource(
            Options.Create(new MarketDataSettings { DailyDataPath = Path.Combine(_dataTreeRoot, "Daily") }),
            pool);
        var mcapTool = new CalculateLocalMarketCapTool(splitSource, new JQuantsSummarySource(resolver));
        using (var args = JsonDocument.Parse("{\"symbols\":[\"7203\",\"6758\"]}"))
        {
            var json = await mcapTool.InvokeAsync(args.RootElement, CancellationToken.None);
            using var resp = JsonDocument.Parse(json);
            Assert.True(resp.RootElement.GetProperty("isSuccess").GetBoolean());
            var item7203 = resp.RootElement.GetProperty("items")[0];
            Assert.Equal(38586830860505.0m, item7203.GetProperty("marketCap").GetDecimal());
            Assert.True(item7203.GetProperty("splitAdjusted").GetBoolean());
            Assert.Equal(JsonValueKind.Null, item7203.GetProperty("reason").ValueKind);

            var item6758 = resp.RootElement.GetProperty("items")[1];
            Assert.Equal("PRICE_UNAVAILABLE", item6758.GetProperty("reason").GetString());
        }
    }

    [Fact]
    public async Task McpServerComposition_BindsSharedDataRootFromConfiguration_AndComputesLocalMarketCapEndToEnd()
    {
        SeedSharedDataFiles();
        SeedYahooDailyParquet("7203-T", new DateOnly(2026, 3, 31), new DateOnly(2026, 12, 11), 2850.5m);
        var tickerListPath = Path.Combine(_dataTreeRoot, "tickers.json");
        File.WriteAllText(tickerListPath, "[\"7203.T\"]");

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MarketDataSettings:DailyDataPath"] = Path.Combine(_dataTreeRoot, "Daily"),
                ["MarketDataSettings:WeeklyDataPath"] = Path.Combine(_dataTreeRoot, "Weekly"),
                ["MarketDataSettings:MonthlyDataPath"] = Path.Combine(_dataTreeRoot, "Monthly"),
                ["MarketDataSettings:MetadataPath"] = Path.Combine(_dataTreeRoot, "Metadata"),
                ["MarketDataSettings:TickerListPath"] = tickerListPath,
                [SharedDataOptions.ConfigSectionKey] = _tempRoot,
            })
            .Build();

        using var runtime = McpServerComposition.Create(config, new LogSink(TextWriter.Null));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument okResp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_query_company_master",
            """{"symbol":"7203"}"""))!;
        Assert.False(McpTestSupport.IsError(okResp));
        Assert.Equal(1, McpTestSupport.Structured(okResp).GetProperty("totalCount").GetInt32());

        using JsonDocument mcapResp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_calculate_local_market_cap",
            """{"symbols":["7203"]}"""))!;
        Assert.False(McpTestSupport.IsError(mcapResp));
        var mcapItem = McpTestSupport.Structured(mcapResp).GetProperty("items")[0];
        Assert.Equal(38586830860505.0m, mcapItem.GetProperty("marketCap").GetDecimal());
        Assert.True(mcapItem.GetProperty("splitAdjusted").GetBoolean());

        using JsonDocument badLimitResp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_list_edinet_filings",
            """{"limit":501}"""))!;
        Assert.True(McpTestSupport.IsError(badLimitResp));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(badLimitResp));
        Assert.Equal("limit", McpTestSupport.Structured(badLimitResp).GetProperty("param").GetString());

        using JsonDocument overflowResp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_list_edinet_filings",
            """{"limit":2147483648}"""))!;
        Assert.True(McpTestSupport.IsError(overflowResp));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(overflowResp));

        using JsonDocument traversalResp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_list_edinet_filings",
            """{"symbol":"../secret"}"""))!;
        Assert.True(McpTestSupport.IsError(traversalResp));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(traversalResp));
    }

    [Fact]
    public async Task McpServerComposition_WhenSharedDataRootUnset_ReturnsDataUnavailableWithoutLeakingPaths()
    {
        var emptyConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        using var runtime = McpServerComposition.Create(emptyConfig, new LogSink(TextWriter.Null));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDataOptions.EnvironmentVariableName)))
        {
            using JsonDocument resp = (await McpTestSupport.CallAsync(
                runtime.Dispatcher,
                "sa_list_index_constituents",
                """{"indexCode":"topix500"}"""))!;
            Assert.True(McpTestSupport.IsError(resp));
            Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(resp));
        }
    }
}

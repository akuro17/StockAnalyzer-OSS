using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Rebalance;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// <c>sa_run_rebalance_backtest</c> MCP tool tests: end-to-end rebalance via filed columns,
/// configurable limits (<c>MaxRebalanceUniverseSymbols</c>, <c>MaxRebalanceHoldings</c>, <c>MaxRebalanceDates</c>),
/// currency mix refusal, snapshot refusal, whole-share disclosure, and warnings.
/// </summary>
public sealed class RunRebalanceBacktestToolTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(300, "MSFT", "AAPL", "7203-T");
    private readonly List<McpServerRuntime> _runtimes = new();
    private readonly string _fundDir;

    public RunRebalanceBacktestToolTests()
    {
        _fundDir = Path.Combine(_fixture.Root, "Fundamentals");
        Directory.CreateDirectory(_fundDir);
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
    }

    [Theory]
    [InlineData("\"policy\":{\"bufferRanks\":2147483648}", "LIMIT_EXCEEDED","policy.bufferRanks")]
    [InlineData("\"policy\":{\"bufferRanks\":9223372036854775807,\"bufferRanks\":0}", "INVALID_ARGUMENT","policy.bufferRanks")]
    [InlineData("\"policy\":{\"bufferRanks\":0,\"bufferRanks\":9223372036854775807}", "INVALID_ARGUMENT","policy.bufferRanks")]
    [InlineData("\"policy\":{\"bufferRanks\":9223372036854775807},\"policy\":null", "INVALID_ARGUMENT","policy")]
    [InlineData("\"policy\":null,\"policy\":{\"bufferRanks\":9223372036854775807}", "INVALID_ARGUMENT","policy")]
    [InlineData("\"policy\":{\"bufferRanks\":9223372036854775807,\"shortfallMode\":null}", "INVALID_ARGUMENT","policy.shortfallMode")]
    [InlineData("\"policy\":{\"bufferRanks\":9223372036854775807},\"includePolicyDetails\":false,\"includePolicyDetails\":false", "INVALID_ARGUMENT","includePolicyDetails")]
    [InlineData("\"policy\":{\"bufferRanks\":-1}", "INVALID_ARGUMENT","policy.bufferRanks")]
    [InlineData("\"policy\":{\"shortfallMode\":null}", "INVALID_ARGUMENT","policy.shortfallMode")]
    [InlineData("\"policy\":{\"bufferRanks\":1,\"bufferRanks\":1}", "INVALID_ARGUMENT","policy.bufferRanks")]
    [InlineData("\"policy\":null,\"policy\":{}", "INVALID_ARGUMENT","policy")]
    [InlineData("\"includePolicyDetails\":false,\"includePolicyDetails\":false", "INVALID_ARGUMENT","includePolicyDetails")]
    [InlineData("\"policy\":{\"account\":{}}", "INVALID_ARGUMENT","policy.account")]
    public async Task PolicyInputRejectedBeforeUniverseRead(string fragment,string code,string path)
    {
        var api=await StartAsync();
        string args="{\"symbols\":[\"NOTREGISTERED\"],\"rankBy\":[{\"price\":\"Close\"}],\"holdings\":1,\"startDate\":\"2024-01-01\",\"endDate\":\"2024-03-01\","+fragment+"}";
        using var response=await McpTestSupport.CallAsync(api,"sa_run_rebalance_backtest",args);
        Assert.Equal(code,McpTestSupport.ErrorCodeOf(response!));
        Assert.Equal(path,McpTestSupport.Structured(response!).GetProperty("param").GetString());
    }

    private async Task<McpMessageDispatcher> StartAsync(params (string Key, string Value)[] limitOverrides)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        foreach ((string key, string value) in limitOverrides)
        {
            values[$"AiIntegration:{key}"] = value;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task RunRebalanceBacktest_ExecutesWithFiledFilterAndRankBy_AndEmitsRequiredWarningsAndReport()
    {
        await _fixture.SeedMetadataAsync("MSFT", new TickerMetadata { Currency = "USD", Sector = "Technology" });
        await _fixture.SeedMetadataAsync("AAPL", new TickerMetadata { Currency = "USD", Sector = "Technology" });

        // Fixture bars run 2024-01-01..2024-10-26 (300 consecutive days).
        DateOnly start = new(2024, 1, 1);
        DateOnly end = new(2024, 10, 26);

        SeedFacts("MSFT",
            ("TotalAssets", 900m, new DateOnly(2022, 12, 31), new DateOnly(2023, 2, 15)),
            ("Revenue", 550m, new DateOnly(2022, 12, 31), new DateOnly(2023, 2, 15)),
            ("TotalAssets", 1000m, new DateOnly(2023, 12, 31), new DateOnly(2024, 2, 15)),
            ("Revenue", 600m, new DateOnly(2023, 12, 31), new DateOnly(2024, 2, 15)));
        SeedFacts("AAPL",
            ("TotalAssets", 900m, new DateOnly(2022, 12, 31), new DateOnly(2023, 2, 15)),
            ("Revenue", 250m, new DateOnly(2022, 12, 31), new DateOnly(2023, 2, 15)),
            ("TotalAssets", 1000m, new DateOnly(2023, 12, 31), new DateOnly(2024, 2, 15)),
            ("Revenue", 300m, new DateOnly(2023, 12, 31), new DateOnly(2024, 2, 15)));

        var dispatcher = await StartAsync();

        using var resp = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_rebalance_backtest",
            $$$"""
            {
              "symbols": ["MSFT", "AAPL"],
              "filter": { "left": { "column": "FiledRevenue" }, "comparison": "GreaterThan", "right": 200 },
              "rankBy": [
                { "column": "FiledRevenue", "direction": "Descending" },
                { "price": "Close", "direction": "Ascending" }
              ],
              "holdings": 1,
              "frequency": "Monthly",
              "startDate": "{{{start:yyyy-MM-dd}}}",
              "endDate": "{{{end:yyyy-MM-dd}}}",
              "includeEquityCurve": "Monthly"
            }
            """);
        Assert.False(McpTestSupport.IsError(resp!), McpTestSupport.Structured(resp!).ToString());

        JsonElement root = McpTestSupport.Structured(resp!);
        Assert.Equal(2, root.GetProperty("universeCount").GetInt32());
        Assert.True(root.GetProperty("evaluationDatesCount").GetInt32() >= 3);
        Assert.Equal("Valid", root.GetProperty("report").GetProperty("totalReturn").GetProperty("status").GetString());
        Assert.True(root.TryGetProperty("equityCurve", out JsonElement ec));
        Assert.Equal("Monthly", ec.GetProperty("resolution").GetString());

        string[] warnings = root.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
        Assert.Contains(RebalanceBacktestWarnings.SurvivorshipBias, warnings);
        Assert.Contains(RebalanceBacktestWarnings.DividendsExcluded, warnings);

        // Description explicitly states Japanese 100-share trading units are not reproduced (whole shares).
        string listJson = (await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":99,"method":"tools/list"}""", CancellationToken.None))!;
        using JsonDocument listDoc = JsonDocument.Parse(listJson);
        JsonElement toolEntry = listDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Single(t => t.GetProperty("name").GetString() == "sa_run_rebalance_backtest");
        Assert.Contains("100-share", toolEntry.GetProperty("description").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunRebalanceBacktest_EnforcesConfigurableLimitsCurrencyMixAndSnapshotRefusal()
    {
        await _fixture.SeedMetadataAsync("MSFT", new TickerMetadata { Currency = "USD" });
        await _fixture.SeedMetadataAsync("AAPL", new TickerMetadata { Currency = "USD" });
        await _fixture.SeedMetadataAsync("7203-T", new TickerMetadata { Currency = "JPY" });

        DateOnly start = new(2024, 1, 1);
        DateOnly end = new(2024, 10, 26);

        var dispatcher = await StartAsync(
            ("MaxRebalanceUniverseSymbols", "2"),
            ("MaxRebalanceHoldings", "1"),
            ("MaxRebalanceDates", "2"));

        // 1. Universe > MaxRebalanceUniverseSymbols -> LIMIT_EXCEEDED naming MaxRebalanceUniverseSymbols.
        using var overUniverse = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_rebalance_backtest",
            $$$"""{"symbols":["MSFT","AAPL","7203-T"],"rankBy":[{"price":"Close","direction":"Descending"}],"holdings":1,"startDate":"{{{start:yyyy-MM-dd}}}","endDate":"{{{end:yyyy-MM-dd}}}"}""");
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(overUniverse!));
        Assert.Contains("MaxRebalanceUniverseSymbols", McpTestSupport.Structured(overUniverse!).GetProperty("hint").GetString()!, StringComparison.Ordinal);

        // 2. Holdings > MaxRebalanceHoldings -> LIMIT_EXCEEDED naming MaxRebalanceHoldings.
        using var overHoldings = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_rebalance_backtest",
            $$$"""{"symbols":["MSFT","AAPL"],"rankBy":[{"price":"Close","direction":"Descending"}],"holdings":2,"startDate":"{{{start:yyyy-MM-dd}}}","endDate":"{{{end:yyyy-MM-dd}}}"}""");
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(overHoldings!));
        Assert.Contains("MaxRebalanceHoldings", McpTestSupport.Structured(overHoldings!).GetProperty("hint").GetString()!, StringComparison.Ordinal);

        // 3. Evaluation dates > MaxRebalanceDates -> LIMIT_EXCEEDED naming MaxRebalanceDates.
        using var overDates = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_rebalance_backtest",
            $$$"""{"symbols":["MSFT","AAPL"],"rankBy":[{"price":"Close","direction":"Descending"}],"holdings":1,"frequency":"Monthly","startDate":"{{{start:yyyy-MM-dd}}}","endDate":"{{{end:yyyy-MM-dd}}}"}""");
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(overDates!));
        Assert.Contains("MaxRebalanceDates", McpTestSupport.Structured(overDates!).GetProperty("hint").GetString()!, StringComparison.Ordinal);

        // 4. Currency mix (USD + JPY) -> INVALID_ARGUMENT naming both currencies.
        using var mixed = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_rebalance_backtest",
            $$$"""{"symbols":["MSFT","7203-T"],"rankBy":[{"price":"Close","direction":"Descending"}],"holdings":1,"frequency":"Annual","startDate":"{{{start:yyyy-MM-dd}}}","endDate":"{{{end:yyyy-MM-dd}}}"}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(mixed!));
        string msg = McpTestSupport.Structured(mixed!).GetProperty("message").GetString()!;
        Assert.Contains("USD", msg, StringComparison.Ordinal);
        Assert.Contains("JPY", msg, StringComparison.Ordinal);

        // 5. Snapshot column refused in rankBy and filter -> INVALID_ARGUMENT.
        using var snapshotRank = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_rebalance_backtest",
            $$$"""{"symbols":["MSFT"],"rankBy":[{"column":"Trailing P/E","direction":"Ascending"}],"holdings":1,"startDate":"{{{start:yyyy-MM-dd}}}","endDate":"{{{end:yyyy-MM-dd}}}"}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(snapshotRank!));

        // 6. Synthetic expression stored in symbolsFromResultId -> INVALID_ARGUMENT (never INTERNAL_ERROR).
        using var synthFilter = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_filter_tickers",
            """{"symbols":["MSFT/AAPL"],"storeResult":true}""");
        Assert.False(McpTestSupport.IsError(synthFilter!), McpTestSupport.Structured(synthFilter!).ToString());
        string synthResultId = McpTestSupport.Structured(synthFilter!).GetProperty("resultId").GetString()!;

        using var synthRebal = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_rebalance_backtest",
            $$$"""{"symbolsFromResultId":"{{{synthResultId}}}","rankBy":[{"price":"Close","direction":"Descending"}],"holdings":1,"startDate":"{{{start:yyyy-MM-dd}}}","endDate":"{{{end:yyyy-MM-dd}}}"}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(synthRebal!));
        Assert.Equal("symbolsFromResultId", McpTestSupport.Structured(synthRebal!).GetProperty("param").GetString());

        // 7. Mixed-currency universe via symbolsFromResultId reports param == "symbolsFromResultId".
        using var mixedFilter = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_filter_tickers",
            """{"symbols":["MSFT","7203-T"],"storeResult":true}""");
        Assert.False(McpTestSupport.IsError(mixedFilter!), McpTestSupport.Structured(mixedFilter!).ToString());
        string mixedResultId = McpTestSupport.Structured(mixedFilter!).GetProperty("resultId").GetString()!;

        using var mixedFromHandle = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_rebalance_backtest",
            $$$"""{"symbolsFromResultId":"{{{mixedResultId}}}","rankBy":[{"price":"Close","direction":"Descending"}],"holdings":1,"startDate":"{{{start:yyyy-MM-dd}}}","endDate":"{{{end:yyyy-MM-dd}}}"}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(mixedFromHandle!));
        Assert.Equal("symbolsFromResultId", McpTestSupport.Structured(mixedFromHandle!).GetProperty("param").GetString());
    }

    [Theory]
    [InlineData("\"rankMode\":null", "rankMode")]
    [InlineData("\"rankMode\":\"competitionrank\"", "rankMode")]
    [InlineData("\"rankMode\":\"1\"", "rankMode")]
    [InlineData("\"rankMode\":1", "rankMode")]
    [InlineData("\"rankMode\":\"CompetitionRank\",\"rankMode\":\"MidrankPercentile\"", "rankMode")]
    [InlineData("\"includeRankDetails\":null", "includeRankDetails")]
    [InlineData("\"includeRankDetails\":1", "includeRankDetails")]
    [InlineData("\"includeRankDetails\":true,\"includeRankDetails\":false", "includeRankDetails")]
    public async Task NewRankScalars_RejectBeforeMissingUniverseLookup(string fields,string path)
    {
        var dispatcher=await StartAsync();
        string args="{"+fields+""", "symbols":["NOTREGISTERED"],"rankBy":[{"price":"Close"}],"holdings":1,"startDate":"2024-01-01","endDate":"2024-10-26"}""";
        using var result=await McpTestSupport.CallAsync(dispatcher,"sa_run_rebalance_backtest",args);
        Assert.Equal("INVALID_ARGUMENT",McpTestSupport.ErrorCodeOf(result!));
        Assert.Equal(path,McpTestSupport.Structured(result!).GetProperty("param").GetString());
    }

    [Fact]
    public async Task RankModes_ScoreWholePerKeyPopulation_AndOnlyDiscloseReturnedDate()
    {
        DateOnly yearEnd = new(2023, 12, 31);
        DateOnly filed = new(2024, 1, 10);
        foreach (string symbol in new[] { "AAPL", "MSFT", "7203-T" })
        {
            await _fixture.SeedMetadataAsync(symbol, new TickerMetadata { Currency = "USD" });
        }

        SeedFacts("AAPL", ("TotalAssets", 30m, yearEnd, filed), ("Revenue", 1m, yearEnd, filed));
        SeedFacts("MSFT", ("TotalAssets", 20m, yearEnd, filed), ("Revenue", 2m, yearEnd, filed));
        SeedFacts("7203-T", ("TotalAssets", 10m, yearEnd, filed));
        const string fields = """
            "symbols":["7203-T","MSFT","AAPL"],"rankBy":[{"column":"FiledTotalAssets"},{"column":"FiledRevenue","direction":null}],"holdings":1,"frequency":"Monthly","startDate":"2024-01-01","endDate":"2024-04-15"
            """;
        var dispatcher = await StartAsync(("MaxReturnedTrades", "1"));
        async Task<JsonDocument> Run(string options)
            => (await McpTestSupport.CallAsync(dispatcher, "sa_run_rebalance_backtest", "{" + fields + options + "}"))!;
        using var legacy = await Run("");
        using var explicitLegacy = await Run(""","rankMode":"CompetitionRank","includeRankDetails":false""");
        Assert.False(McpTestSupport.IsError(legacy), legacy.RootElement.GetRawText());
        Assert.Equal(legacy.RootElement.GetRawText(), explicitLegacy.RootElement.GetRawText());
        using var diagnostic = await Run(""","rankMode":"MidrankPercentile","includeRankDetails":true""");
        Assert.False(McpTestSupport.IsError(diagnostic), diagnostic.RootElement.GetRawText());
        var payload = McpTestSupport.Structured(diagnostic);
        var returned = Assert.Single(payload.GetProperty("rebalances").EnumerateArray());
        Assert.True(payload.GetProperty("totalRebalanceRows").GetInt32() > 1);
        Assert.True(payload.GetProperty("rebalanceRowsTruncated").GetBoolean());
        Assert.Equal("DisadvantagePointSum", payload.GetProperty("rankScoring").GetProperty("unit").GetString());
        var selected = Assert.Single(returned.GetProperty("selected").EnumerateArray());
        Assert.Equal("MSFT", selected.GetProperty("symbol").GetString());
        Assert.Equal(3m, selected.GetProperty("score").GetDecimal());
        Assert.Equal(50m, selected.GetProperty("selectionScore").GetDecimal());
        var details = returned.GetProperty("rankDetails");
        Assert.Equal(3, details.GetProperty("candidateCount").GetInt32());
        Assert.Equal(2, details.GetProperty("allKeysValidCount").GetInt32());
        Assert.Equal(1, details.GetProperty("missingAnyKeyCount").GetInt32());
        Assert.Equal(new[] { 3, 2 }, details.GetProperty("keys").EnumerateArray().Select(k => k.GetProperty("denominatorCount").GetInt32()));
        Assert.Equal("ValueUnavailable", details.GetProperty("keys")[1].GetProperty("missingReasons")[0].GetProperty("reason").GetString());
        Assert.Equal(1, Assert.Single(details.GetProperty("selected").EnumerateArray()).GetProperty("ordinalRank").GetInt32());
    }

    private void SeedFacts(string symbol, params (string Item, decimal Value, DateOnly PeriodEnd, DateOnly FiledDate)[] rows)
    {
        string path = Path.Combine(_fundDir, $"{symbol}.facts.parquet");
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(path);
        var values = rows.Select(r =>
            FormattableString.Invariant(
                $"(CAST(1 AS INTEGER), CAST(1 AS INTEGER), '{symbol}', '{r.Item}', DATE '{r.PeriodEnd.AddDays(-364):yyyy-MM-dd}', DATE '{r.PeriodEnd:yyyy-MM-dd}', DATE '{r.PeriodEnd:yyyy-MM-dd}', CAST({r.Value} AS DECIMAL(28, 4)), 'USD', 'Consolidated', 'USGAAP', 'EDGAR', 'DOC-{r.PeriodEnd:yyyyMMdd}', '10-K', 'us-gaap:{r.Item}', DATE '{r.FiledDate:yyyy-MM-dd}', TIMESTAMP '2026-07-01 00:00:00')"));

        using var conn = new DuckDB.NET.Data.DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            COPY (
                SELECT * FROM (VALUES
                    {string.Join(",\n                    ", values)}
                ) AS t(schema_version, mapping_version, symbol, item, period_start, period_end, split_basis_date, value, unit, consolidation, standard, source, doc_id, form, element, filed_date, ingested_at)
            ) TO '{escaped}' (FORMAT PARQUET)
            """;
        cmd.ExecuteNonQuery();
    }
}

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
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// <c>sa_get_fundamentals</c> MCP tool tests: point-in-time filing visibility, fiscal periods,
/// U-4 Financial Services exclusions, U-24 assumed-zero signaling, provenance flags, status handling,
/// unregistered symbol resolution, and argument bounds.
/// </summary>
public sealed class GetFundamentalsToolTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(10, "MSFT", "FIN", "NOFILING", "STALE", "NOSTORE");
    private readonly List<McpServerRuntime> _runtimes = new();
    private readonly string _fundDir;

    public GetFundamentalsToolTests()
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
    public async Task GetFundamentals_EvaluatesPitDerivedReasonsProvenanceAndStatuses()
    {
        await _fixture.SeedMetadataAsync("FIN", new TickerMetadata { ShortName = "Finance Co", Sector = "Financial Services", Currency = "USD" });

        // MSFT has 2 fiscal years; newest (2025-12-31) filed 2026-02-15 is invisible as of 2026-01-15.
        SeedFacts("MSFT",
            ("TotalAssets", 1000m, new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15)),
            ("Revenue", 400m, new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15)),
            ("NetIncomeParent", 120m, new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15)),
            ("TotalLiabilities", 300m, new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15)),
            ("CurrentAssets", 500m, new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15)),
            ("TotalAssets", 1200m, new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 15)),
            ("Revenue", 600m, new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 15)));

        // FIN is Financial Services (U-4 allows FiledConsecutiveProfitYears, rejects FiledWorkingCapital with NotApplicableSector).
        SeedFacts("FIN",
            ("TotalAssets", 5000m, new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 10)),
            ("NetIncomeParent", 250m, new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 10)));

        // NOFILING exists as an empty-before-asOf store (filed after 2026-01-15).
        SeedFacts("NOFILING",
            ("TotalAssets", 100m, new DateOnly(2025, 12, 31), new DateOnly(2026, 3, 1)));

        // STALE has TotalAssets older than 550 days as of 2026-01-15.
        SeedFacts("STALE",
            ("TotalAssets", 100m, new DateOnly(2023, 12, 31), new DateOnly(2024, 2, 15)));

        var dispatcher = await StartAsync();

        // Duplicate symbols (msft, MSFT) and duplicate fields fold cleanly.
        using var resp = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["msft","MSFT","FIN","NOFILING","STALE","NOSTORE"],"fields":["FiledRevenue","FiledRevenue","FiledLongTermDebtTotal","FiledWorkingCapital","FiledFScore","FiledConsecutiveProfitYears"],"periods":3,"asOfDate":"2026-01-15","includeProvenance":true}""");
        Assert.False(McpTestSupport.IsError(resp!));

        JsonElement root = McpTestSupport.Structured(resp!);
        Assert.Equal("2026-01-15", root.GetProperty("asOfDate").GetString());

        JsonElement results = root.GetProperty("results");
        Assert.Equal(5, results.GetArrayLength());

        // 1. MSFT: only 2024-12-31 visible (2026-02-15 filing hidden); U-24 AssumedZero on FiledLongTermDebtTotal; MissingPriorYear on FiledFScore.
        JsonElement msft = results[0];
        Assert.Equal("MSFT", msft.GetProperty("symbol").GetString());
        Assert.Equal("Ok", msft.GetProperty("status").GetString());
        Assert.Equal(1, msft.GetProperty("fiscalYears").GetArrayLength());
        JsonElement msftFy0 = msft.GetProperty("fiscalYears")[0];
        Assert.Equal(0, msftFy0.GetProperty("fiscalOffset").GetInt32());
        Assert.Equal("2024-12-31", msftFy0.GetProperty("periodEnd").GetString());

        JsonElement rev = msftFy0.GetProperty("values").GetProperty("FiledRevenue");
        Assert.Equal(400m, rev.GetProperty("value").GetDecimal());
        Assert.False(rev.TryGetProperty("reason", out _));
        Assert.Equal("us-gaap:Revenue", rev.GetProperty("element").GetString());
        Assert.Equal("DOC-20241231", rev.GetProperty("docId").GetString());
        Assert.Equal("2025-02-15", rev.GetProperty("filedDate").GetString());
        Assert.Equal("USGAAP", rev.GetProperty("standard").GetString());
        Assert.Equal("Consolidated", rev.GetProperty("consolidation").GetString());

        JsonElement ltdTotal = msftFy0.GetProperty("values").GetProperty("FiledLongTermDebtTotal");
        Assert.Equal(0m, ltdTotal.GetProperty("value").GetDecimal());
        Assert.True(ltdTotal.GetProperty("assumedZero").GetBoolean());

        JsonElement fscore = msftFy0.GetProperty("values").GetProperty("FiledFScore");
        Assert.Equal(JsonValueKind.Null, fscore.GetProperty("value").ValueKind);
        Assert.Equal("MissingPriorYear", fscore.GetProperty("reason").GetString());

        // 2. FIN: Financial Services sector (U-4).
        JsonElement fin = results[1];
        Assert.Equal("Ok", fin.GetProperty("status").GetString());
        JsonElement finVals = fin.GetProperty("fiscalYears")[0].GetProperty("values");
        Assert.Equal(JsonValueKind.Null, finVals.GetProperty("FiledWorkingCapital").GetProperty("value").ValueKind);
        Assert.Equal("NotApplicableSector", finVals.GetProperty("FiledWorkingCapital").GetProperty("reason").GetString());
        Assert.Equal(1m, finVals.GetProperty("FiledConsecutiveProfitYears").GetProperty("value").GetDecimal());

        // 3. NOFILING, STALE, NOSTORE statuses.
        Assert.Equal("NoFilingAsOf", results[2].GetProperty("status").GetString());
        Assert.Equal(0, results[2].GetProperty("fiscalYears").GetArrayLength());
        Assert.Equal("Stale", results[3].GetProperty("status").GetString());
        Assert.Equal("NoStore", results[4].GetProperty("status").GetString());

        // includeProvenance: false omits element/docId/filedDate/standard/consolidation.
        using var noProvResp = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["MSFT"],"fields":["FiledRevenue"],"periods":2,"asOfDate":"2026-07-01","includeProvenance":false}""");
        Assert.False(McpTestSupport.IsError(noProvResp!));
        JsonElement msftYears = McpTestSupport.Structured(noProvResp!).GetProperty("results")[0].GetProperty("fiscalYears");
        Assert.Equal(2, msftYears.GetArrayLength());
        Assert.Equal(600m, msftYears[0].GetProperty("values").GetProperty("FiledRevenue").GetProperty("value").GetDecimal());
        Assert.Equal(400m, msftYears[1].GetProperty("values").GetProperty("FiledRevenue").GetProperty("value").GetDecimal());
        Assert.False(msftYears[0].GetProperty("values").GetProperty("FiledRevenue").TryGetProperty("element", out _));
    }

    [Fact]
    public async Task GetFundamentals_AllowUnregisteredAndValidationErrors()
    {
        // Unregistered symbol with stored daily bars + facts.
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, "UNREG", 15);
        SeedFacts("UNREG",
            ("TotalAssets", 900m, new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 1)),
            ("Revenue", 250m, new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 1)));

        var dispatcher = await StartAsync(("MaxSymbolsPerMetadataCall", "2"));

        // allowUnregistered false rejects UNREG.
        using var denied = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["UNREG"],"fields":["FiledRevenue"]}""");
        Assert.Equal("SYMBOL_NOT_FOUND", McpTestSupport.ErrorCodeOf(denied!));

        // allowUnregistered true accepts UNREG and emits warning.
        using var allowed = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["UNREG"],"fields":["FiledRevenue"],"asOfDate":"2026-03-01","allowUnregistered":true}""");
        Assert.False(McpTestSupport.IsError(allowed!));
        JsonElement allowedJson = McpTestSupport.Structured(allowed!);
        Assert.Equal(250m, allowedJson.GetProperty("results")[0].GetProperty("fiscalYears")[0].GetProperty("values").GetProperty("FiledRevenue").GetProperty("value").GetDecimal());
        Assert.Single(allowedJson.GetProperty("warnings").EnumerateArray());

        // Unknown field -> INVALID_ARGUMENT.
        using var badField = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["MSFT"],"fields":["FiledRevenue","NotARealField"]}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(badField!));

        // Raw item key without "Filed" prefix is not a member key -> INVALID_ARGUMENT.
        using var nonMemberField = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["MSFT"],"fields":["Revenue"]}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(nonMemberField!));

        // Exceeding MaxSymbolsPerMetadataCall -> LIMIT_EXCEEDED.
        using var tooManySymbols = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["MSFT","FIN","STALE"],"fields":["FiledRevenue"]}""");
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(tooManySymbols!));

        // Exceeding 64 fields -> LIMIT_EXCEEDED.
        string sixtyFiveFields = string.Join(",", Enumerable.Repeat("\"FiledRevenue\"", 65));
        using var tooManyFields = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            $$$"""{"symbols":["MSFT"],"fields":[{{{sixtyFiveFields}}}]}""");
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(tooManyFields!));

        // periods > 10 -> LIMIT_EXCEEDED; periods < 1 -> INVALID_ARGUMENT.
        using var tooManyPeriods = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["MSFT"],"fields":["FiledRevenue"],"periods":11}""");
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(tooManyPeriods!));

        using var zeroPeriods = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["MSFT"],"fields":["FiledRevenue"],"periods":0}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(zeroPeriods!));
    }

    [Fact]
    public async Task GetFundamentals_EmitsIsLowerBoundOnlyWhenTrue()
    {
        // FIN has only 1 profitable year (history truncates before fy1) -> IsLowerBound == true
        SeedFacts("FIN",
            ("TotalAssets", 5000m, new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 10)),
            ("NetIncomeParent", 250m, new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 10)));

        // MSFT has 2025 profit (+100) followed by 2024 loss (-20) -> exact streak 1, IsLowerBound == false
        SeedFacts("MSFT",
            ("TotalAssets", 1200m, new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 10)),
            ("NetIncomeParent", 100m, new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 10)),
            ("TotalAssets", 1000m, new DateOnly(2024, 12, 31), new DateOnly(2025, 1, 10)),
            ("NetIncomeParent", -20m, new DateOnly(2024, 12, 31), new DateOnly(2025, 1, 10)));

        var dispatcher = await StartAsync();
        using var resp = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_get_fundamentals",
            """{"symbols":["FIN","MSFT"],"fields":["FiledConsecutiveProfitYears"],"periods":1,"asOfDate":"2026-02-01","includeProvenance":false}""");
        Assert.False(McpTestSupport.IsError(resp!));

        JsonElement results = McpTestSupport.Structured(resp!).GetProperty("results");
        JsonElement finVal = results[0].GetProperty("fiscalYears")[0].GetProperty("values").GetProperty("FiledConsecutiveProfitYears");
        Assert.Equal(1m, finVal.GetProperty("value").GetDecimal());
        Assert.True(finVal.GetProperty("isLowerBound").GetBoolean());

        JsonElement msftVal = results[1].GetProperty("fiscalYears")[0].GetProperty("values").GetProperty("FiledConsecutiveProfitYears");
        Assert.Equal(1m, msftVal.GetProperty("value").GetDecimal());
        Assert.False(msftVal.TryGetProperty("isLowerBound", out _));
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

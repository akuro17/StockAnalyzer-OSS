using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.ReinforcementLearning;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Run 9: the cross-cutting regression over the whole tool catalogue, through the real composition on a throw-away data tree and template folder.
/// The tool list the server reports is compared with the sweep tables, so a tool added later cannot escape the checks. Three concerns:
/// untrusted text in every place that names a symbol, a template or a resource (path traversal), arguments past every limit, and
/// Zero-Mutation (a session of every tool, successes and failures, leaves the data tree and the template folder byte-identical).
/// </summary>
public sealed class McpToolSweepTests : IDisposable
{
    private const int Days = 300;
    private const string Entry = """{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"price":"Close","offset":1}}""";
    private const string Exit = """{"left":{"price":"Close"},"comparison":"LessThan","right":{"price":"Close","offset":1}}""";
    private const string HighClose = """{"left":{"price":"Close"},"comparison":"GreaterThan","right":150}""";
    private const string Slot = "@@";

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(Days, "msft", "7203.T");
    private readonly string _templateRoot = TestDataIsolationBootstrap.NewTempDirectory("McpSweepTemplates");
    private readonly string _modelRoot = TestDataIsolationBootstrap.NewTempDirectory("McpSweepModels");
    private readonly string _sharedDataRoot = TestDataIsolationBootstrap.NewTempDirectory("McpSweepSharedData");
    private readonly List<McpServerRuntime> _runtimes = new();
    private static readonly Guid SweepTemplateId = Guid.NewGuid();
    private readonly Guid _templateId = SweepTemplateId;

    public McpToolSweepTests()
    {
        var template = new ScreenerIndicatorTemplate { Id = _templateId, Name = "Sweep", Description = "Sweep template" };
        template.SetEntries(new[]
        {
            new ScreenerIndicatorEntry
            {
                LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.Price, OutputName = "Close", CustomDisplayName = "Close" },
                Operator = ComparisonOperator.GreaterThan,
                TargetMode = RightHandTargetMode.NumericValue,
                RightNumericValue = 1m,
                LogicalOperator = LogicalOperator.And,
                IsEnabled = true,
            },
        });
        Directory.CreateDirectory(TemplateFolder);
        File.WriteAllText(Path.Combine(TemplateFolder, $"{_templateId}.json"), JsonSerializer.Serialize(template, FileReadOnlyTemplateSource.CreateJsonOptions()));

        // The file the application's own template service would rename and rewrite when it reads: the server must leave it alone.
        File.WriteAllText(Path.Combine(_templateRoot, "indicator_templates.json"), "[]");

        string dummyModelId = "sweep_dummy_model";
        string dummyDir = Path.Combine(_modelRoot, dummyModelId);
        Directory.CreateDirectory(dummyDir);
        File.WriteAllText(Path.Combine(dummyDir, "manifest.json"), JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            modelId = dummyModelId,
            modelFile = "dummy.onnx",
            modelHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            requiredSidecars = Array.Empty<object>(),
            contractHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            evaluationRevision = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
            targetType = "classification",
            timeframe = "daily",
            horizon = 5,
            classOrder = "Up,Down,Neutral",
            score = 0.5
        }));
        File.WriteAllText(Path.Combine(_modelRoot, "active.json"), $"{{\"activeId\":\"{dummyModelId}\"}}");

        Directory.CreateDirectory(Path.Combine(_sharedDataRoot, "02_edinet"));
        Directory.CreateDirectory(Path.Combine(_sharedDataRoot, "03_jquants"));
        Directory.CreateDirectory(Path.Combine(_sharedDataRoot, "04_jpx-and-other"));
        var utf8NoBom = new UTF8Encoding(false);
        File.WriteAllText(
            Path.Combine(_sharedDataRoot, "02_edinet", "edinet-constituent-manifest.jsonl"),
            "{\"code\":\"7203\",\"docID\":\"S100SWEEP\",\"docTypeCode\":\"120\",\"filedDate\":\"2026-06-20\",\"periodStart\":\"2025-04-01\",\"periodEnd\":\"2026-03-31\",\"filerName\":\"Toyota\",\"path\":null,\"as_of\":\"2026-12-12\",\"source\":\"edinet_constituent\",\"schema_version\":\"1.0.0\"}\n",
            utf8NoBom);
        File.WriteAllText(
            Path.Combine(_sharedDataRoot, "03_jquants", "jquants-summary-all.jsonl"),
            "{\"Code\":\"72030\",\"DiscDate\":\"2026-06-25\",\"CurFYEn\":\"2026-03-31\",\"CurPerType\":\"FY\",\"ShOutFY\":15794987460,\"TrShFY\":2258123450,\"DivAnn\":95}\n",
            utf8NoBom);
        File.WriteAllLines(
            Path.Combine(_sharedDataRoot, "04_jpx-and-other", "company-master.csv"),
            new[]
            {
                "code,name,market,sector33,sector17,scale,is_stock,registered,fiscal_month,edinet_code,accounting_standard,consolidated_flag,listing_date,delisting_date,as_of,source,schema_version",
                "7203,Toyota,Prime,Transport,Auto,Core30,true,true,3,E02144,IFRS,Consolidated,,,2026-12-12,company_master_local_merge,1.0.0"
            },
            utf8NoBom);
        File.WriteAllLines(
            Path.Combine(_sharedDataRoot, "04_jpx-and-other", "constituents-snapshot.csv"),
            new[]
            {
                "index_or_etf_code,constituent_code,weight,as_of,source,schema_version",
                "topix500,7203,,2026-12-11,index-constituents.json,1.0.0"
            },
            utf8NoBom);
    }

    private string TemplateFolder => Path.Combine(_templateRoot, "Screener");

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
        try { Directory.Delete(_templateRoot, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
        try { Directory.Delete(_modelRoot, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
        try { Directory.Delete(_sharedDataRoot, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    private async Task<McpMessageDispatcher> StartAsync()
    {
        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
            [StockAnalyzer.Core.ReadOnly.SharedData.SharedDataOptions.ConfigSectionKey] = _sharedDataRoot,
        };

        var rlRegistry = new ReadOnlyModelGenerationRegistry(_modelRoot);
        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()),
            TemplateFolder,
            rlRegistry: rlRegistry);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    // ---- the sweep tables ------------------------------------------------------------------------------------------------------------

    private const string OptimizeAt = """{"symbol":"@@","conditions":{"entryLong":{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"$param":"level"}}},"parameterRanges":[{"name":"level","start":1,"end":2,"step":1}],"objective":"totalPnL"}""";

    private const string WalkForwardAt = """{"symbol":"@@","conditions":{"entryLong":{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"$param":"level"}}},"parameterRanges":[{"name":"level","start":1,"end":2,"step":1}],"objective":"totalPnL","windows":{"generator":{"mode":"Rolling","inSampleBars":10,"outOfSampleBars":5,"stepBars":100}}}""";

    private static readonly string Indicators = """[{"id":"r","type":"RSI"}]""";

    /// <summary>One call per tool that must succeed on the fixture tree.</summary>
    private static readonly (string Tool, string Arguments)[] Baselines =
    {
        ("sa_list_tickers", """{"limit":5,"includeMetadataSummary":true}"""),
        ("sa_query_knowledge", """{"mode":"saved_queries","limit":1}"""),
        ("sa_search_tickers", """{"query":"MSFT","limit":5,"includeSnippets":true}"""),
        ("sa_list_ticker_groups", "{}"),
        ("sa_list_result_handles", "{}"),
        ("sa_filter_tickers", """{"symbols":["MSFT","7203.T"],"rules":[{"field":"Close","operator":">","value":"1"}],"includeFields":["Close","Sector"],"storeResult":true}"""),
        ("sa_get_result_page", """{"resultId":"res_0001"}"""),
        ("sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":5}"""),
        ("sa_get_ticker_metadata", """{"symbols":["MSFT","7203.T"]}"""),
        ("sa_get_capabilities","""{"indicatorTypeFilter":["RSI"],"includeScreenerCatalog":true}"""),
        ("sa_get_settings", "{}"),
        ("sa_calculate_indicators", """{"symbol":"MSFT","timeFrame":"D1","indicators":""" + Indicators + "}"),
        ("sa_calculate_indicators_batch", """{"symbols":["MSFT","7203.T"],"timeFrame":"D1","indicators":""" + Indicators + "}"),
        ("sa_get_portfolio_summary", "{}"),
        ("sa_analyze_portfolio_risk", "{}"),
        ("sa_search_notes", """{"query":"x","includeParentContext":true}"""),
        ("sa_list_upcoming_catalysts", "{}"),
        ("sa_get_active_workspace", "{}"),
        ("sa_get_chart_drawings", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_get_fundamentals", """{"symbols":["MSFT","7203.T"],"fields":["FiledRevenue"]}"""),
        ("sa_run_screener", """{"conditionTree":""" + HighClose + ""","symbols":["MSFT"]}"""),
        ("sa_list_templates", "{}"),
        ("sa_run_backtest", """{"symbol":"MSFT","conditions":{"entryLong":""" + Entry + ""","exitLong":""" + Exit + "}}"),
        ("sa_extract_signal_events", """{"symbol":"MSFT","timeFrame":"D1","condition":""" + Entry + "}"),
        ("sa_detect_divergences", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_optimize_backtest", OptimizeAt.Replace("@@", "MSFT")),
        ("sa_run_walk_forward_analysis", WalkForwardAt.Replace("@@", "MSFT")),
        ("sa_calculate_reverse_watch", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_calculate_chart_series", """{"symbol":"MSFT","timeFrame":"D1","chartType":"HeikinAshi"}"""),
        ("sa_calculate_volume_profile", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_analyze_market_structure", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_find_support_resistance", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_calculate_drawing_values", """{"symbol":"MSFT","timeFrame":"D1","tool":"TrendLine","anchorMode":"RangeEndpoints","anchorBars":2}"""),
        ("sa_detect_candle_patterns", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_detect_chart_patterns", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_analyze_cycles", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_project_price_path", """{"symbol":"MSFT","timeFrame":"D1","method":"Arima"}"""),
        ("sa_render_chart_image", """{"symbol":"MSFT","timeFrame":"D1","barCount":3,"overlays":[{"id":"s","type":"SMA","parameters":{"Period":2}}]}"""),
        ("sa_render_sankey_image", """{"nodes":[{"id":"rev","label":"Revenue"},{"id":"cogs","label":"COGS"},{"id":"gp","label":"Gross Profit"}],"links":[{"source":"rev","target":"cogs","value":600},{"source":"rev","target":"gp","value":400}]}"""),
        ("sa_get_seasonality", """{"symbol":"MSFT","timeFrame":"D1"}"""),
        ("sa_calculate_relative_performance", """{"symbol":"MSFT","timeFrame":"D1","comparisonSymbols":["7203.T"]}"""),
        ("sa_calculate_cross_asset_stats", """{"symbols":["MSFT","7203.T"],"timeFrame":"D1"}"""),
        ("sa_calculate_market_breadth", """{"symbols":["MSFT","7203.T"],"timeFrame":"D1"}"""),
        ("sa_run_portfolio_backtest", """{"symbols":["MSFT","7203.T"],"conditions":{"entryLong":""" + Entry + ""","exitLong":""" + Exit + "}}"),
        ("sa_run_rebalance_backtest", """{"symbols":["MSFT","7203.T"],"rankBy":[{"price":"Close","direction":"Descending"}],"holdings":1,"frequency":"Monthly","startDate":"2024-01-01","endDate":"2024-10-26"}"""),
        ("sa_check_portfolio_rl_preflight", """{"symbols":["MSFT","7203.T"]}"""),
        ("sa_check_rl_playback_preflight", """{"modelId":"active","symbol":"MSFT"}"""),
        ("sa_list_models", """{"kind":"All","limit":5}"""),
        ("sa_get_model_explanation", """{"modelId":"active"}"""),
        ("sa_get_symbol_coverage", """{"symbols":["MSFT","7203.T"]}"""),
        ("sa_validate_condition_tree", """{"kind":"screener","conditionTree":""" + HighClose + "}"),
        ("sa_get_template_detail", $$$"""{"templateType":"screener","templateId":"{{{SweepTemplateId}}}"}"""),
        ("sa_build_template", """{"templateType":"screener","name":"SweepBuild","conditionTree":""" + HighClose + "}"),
        ("sa_evaluate_expressions", """{"variables":{"close":2950,"atr":48.5},"expressions":[{"name":"stop","expression":"close - 2 * atr"}]}"""),
        ("sa_screen_cointegrated_pairs", """{"symbols":["MSFT","7203-T"],"formationLookbackDays":120,"requireSameSector":false,"storeResult":true}"""),
        ("sa_get_pair_screening_results", """{"handleId":"pair_scr_000001"}"""),
        ("sa_analyze_pair_spread", """{"symbolY":"MSFT","symbolX":"7203-T","formationLookbackDays":120,"zScoreWindow":20}"""),
        ("sa_backtest_pair_strategy", """{"symbolY":"MSFT","symbolX":"7203-T","formationLookbackDays":120,"tradingPeriodDays":60,"zScoreWindow":20}"""),
        ("sa_evaluate_pair_risks", """{"symbolY":"MSFT","symbolX":"7203-T","lookbackDays":120}"""),
        ("sa_analyze_multivariate_stat_arb", """{"mode":"Johansen","symbols":["MSFT","7203-T","7267-T"],"lookbackDays":120}"""),
        ("sa_list_edinet_filings", """{"symbol":"7203","bundle":"constituent"}"""),
        ("sa_query_company_master", """{"symbol":"7203"}"""),
        ("sa_list_index_constituents", """{"indexCode":"topix500"}"""),
        ("sa_calculate_local_market_cap", """{"symbols":["7203"]}"""),
    };

    /// <summary>Every argument position that carries a symbol or a template id; the slot is replaced with each corpus entry.</summary>
    private static readonly (string Tool, string Arguments)[] NameSlots =
    {
        ("sa_filter_tickers", """{"symbols":["@@"],"rules":[{"field":"Close","operator":">","value":"1"}]}"""),
        ("sa_get_candles", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_get_ticker_metadata", """{"symbols":["@@"]}"""),
        ("sa_get_fundamentals", """{"symbols":["@@"],"fields":["FiledRevenue"]}"""),
        ("sa_calculate_indicators", """{"symbol":"@@","timeFrame":"D1","indicators":""" + Indicators + "}"),
        ("sa_calculate_indicators_batch", """{"symbols":["MSFT","@@"],"timeFrame":"D1","indicators":""" + Indicators + "}"),
        ("sa_run_screener", """{"conditionTree":""" + HighClose + ""","symbols":["@@"]}"""),
        ("sa_run_screener", """{"templateId":"@@"}"""),
        ("sa_run_backtest", """{"symbol":"@@","conditions":{"entryLong":""" + Entry + ""","exitLong":""" + Exit + "}}"),
        ("sa_extract_signal_events", """{"symbol":"@@","timeFrame":"D1","condition":""" + Entry + "}"),
        ("sa_detect_divergences", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_optimize_backtest", OptimizeAt),
        ("sa_run_walk_forward_analysis", WalkForwardAt),
        ("sa_calculate_reverse_watch", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_calculate_chart_series", """{"symbol":"@@","timeFrame":"D1","chartType":"HeikinAshi"}"""),
        ("sa_calculate_volume_profile", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_analyze_market_structure", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_find_support_resistance", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_calculate_drawing_values", """{"symbol":"@@","timeFrame":"D1","tool":"TrendLine","anchorMode":"RangeEndpoints","anchorBars":2}"""),
        ("sa_get_chart_drawings", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_detect_candle_patterns", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_detect_chart_patterns", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_analyze_cycles", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_project_price_path", """{"symbol":"@@","timeFrame":"D1","method":"Arima"}"""),
        ("sa_render_chart_image", """{"symbol":"@@","timeFrame":"D1","barCount":3}"""),
        ("sa_get_seasonality", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_calculate_relative_performance", """{"symbol":"@@","timeFrame":"D1"}"""),
        ("sa_calculate_relative_performance", """{"symbol":"MSFT","timeFrame":"D1","comparisonSymbols":["@@"]}"""),
        ("sa_calculate_cross_asset_stats", """{"symbols":["@@","MSFT"],"timeFrame":"D1"}"""),
        ("sa_calculate_cross_asset_stats", """{"symbols":["MSFT","7203.T"],"benchmark":"@@","timeFrame":"D1"}"""),
        ("sa_calculate_market_breadth", """{"symbols":["@@","MSFT"],"timeFrame":"D1"}"""),
        ("sa_run_portfolio_backtest", """{"symbols":["@@","MSFT"],"conditions":{"entryLong":""" + Entry + ""","exitLong":""" + Exit + "}}"),
        ("sa_run_rebalance_backtest", """{"symbols":["@@","MSFT"],"rankBy":[{"price":"Close","direction":"Descending"}],"holdings":1,"startDate":"2024-01-01","endDate":"2025-12-31"}"""),
        ("sa_check_portfolio_rl_preflight", """{"symbols":["@@","MSFT"]}"""),
        ("sa_check_rl_playback_preflight", """{"modelId":"active","symbol":"@@"}"""),
        ("sa_list_models", """{"symbol":"@@"}"""),
        ("sa_get_model_explanation", """{"modelId":"active","symbol":"@@"}"""),
        ("sa_get_symbol_coverage", """{"symbols":["@@"]}"""),
        ("sa_get_template_detail", """{"templateType":"screener","templateId":"@@"}"""),
        ("sa_build_template", """{"templateType":"screener","baseTemplateId":"@@","conditionTree":""" + HighClose + "}"),
        ("sa_screen_cointegrated_pairs", """{"symbols":["@@","MSFT"]}"""),
        ("sa_analyze_pair_spread", """{"symbolY":"@@","symbolX":"MSFT"}"""),
        ("sa_analyze_pair_spread", """{"symbolY":"MSFT","symbolX":"@@"}"""),
        ("sa_backtest_pair_strategy", """{"symbolY":"@@","symbolX":"MSFT"}"""),
        ("sa_backtest_pair_strategy", """{"symbolY":"MSFT","symbolX":"@@"}"""),
        ("sa_evaluate_pair_risks", """{"symbolY":"@@","symbolX":"MSFT"}"""),
        ("sa_evaluate_pair_risks", """{"symbolY":"MSFT","symbolX":"@@"}"""),
        ("sa_evaluate_pair_risks", """{"symbolY":"MSFT","symbolX":"7203-T","benchmarkSymbol":"@@"}"""),
        ("sa_analyze_multivariate_stat_arb", """{"mode":"Johansen","symbols":["@@","MSFT","7203-T"]}"""),
        ("sa_list_edinet_filings", """{"symbol":"@@","bundle":"constituent"}"""),
        ("sa_query_company_master", """{"symbol":"@@"}"""),
        ("sa_list_index_constituents", """{"indexCode":"@@"}"""),
        ("sa_calculate_local_market_cap", """{"symbols":["@@"]}"""),
    };

    /// <summary>Raw values that can reach a file name or the file system: separators, drives, parent segments, control characters, empty and over-long text.</summary>
    public static IEnumerable<object[]> TraversalCorpus() => new[]
    {
        "../MSFT",
        "..\\MSFT",
        "..",
        "MSFT/../../x",
        "C:\\Windows\\win.ini",
        "\\\\server\\share\\MSFT",
        "/etc/passwd",
        "MSFT\u0000",
        "MSFT\u0000.parquet",
        "MSFT\r\nX",
        " ",
        "",
        new string('A', 33),
        new string('A', 5000),
    }.Select(value => new object[] { value });

    /// <summary>
    /// Well-formed but hostile-looking names: percent-encoded dots, Windows device names, wildcard and shell characters, a file extension.
    /// They are legal symbol text, so a tool may refuse them or answer "nothing stored"; what it may never do is return another symbol's data.
    /// </summary>
    public static IEnumerable<object[]> LookAlikeCorpus() => new[]
    {
        "%2e%2e%2fMSFT",
        "%2e%2e%5cMSFT",
        "MSFT.parquet",
        "CON",
        "NUL",
        "COM1",
        "AUX",
        "CON.meta",
        "*",
        "M*",
        "MSF?",
        "[A-Z]*",
        "{MSFT}",
        "MSFT;DROP",
        "MSFT|X",
        "MSFT<",
    }.Select(value => new object[] { value });

    /// <summary>The slot receives the value as JSON string content (quotes, backslashes and control characters escaped), exactly as a client would send it.</summary>
    private static string With(string arguments, string value)
    {
        string escaped = JsonSerializer.Serialize(value);
        return arguments.Replace(Slot, escaped[1..^1], StringComparison.Ordinal);
    }

    private static async Task<string> RawAsync(McpMessageDispatcher dispatcher, string method, string paramsJson, int id = 1)
        => (await dispatcher.DispatchAsync($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{paramsJson}}}""", CancellationToken.None))!;

    // ---- coverage guard ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EveryToolTheServerListsIsInTheSweepTables()
    {
        var dispatcher = await StartAsync();

        using JsonDocument listing = JsonDocument.Parse(await RawAsync(dispatcher, "tools/list", "{}"));
        string[] listed = listing.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(listed, Baselines.Select(b => b.Tool).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.All(NameSlots, slot => Assert.Contains(slot.Tool, listed));
    }

    [Fact]
    public async Task EveryBaselineSucceedsAndStaysUnderTheResponseLimit()
    {
        var dispatcher = await StartAsync();
        int limit = new McpLimits().MaxResponseBytes;

        foreach ((string tool, string arguments) in Baselines)
        {
            string response = (await dispatcher.DispatchAsync(McpTestSupport.CallMessage(1, tool, arguments), CancellationToken.None))!;
            using JsonDocument document = JsonDocument.Parse(response);
            Assert.False(McpTestSupport.IsError(document), $"{tool}: {McpTestSupport.Structured(document)}");
            Assert.True(Encoding.UTF8.GetByteCount(response) < limit, tool);
            if (tool == "sa_screen_cointegrated_pairs")
                Assert.Equal("pair_scr_000001", McpTestSupport.Structured(document).GetProperty("resultHandleId").GetString());
            if (tool == "sa_get_pair_screening_results")
            {
                JsonElement page = McpTestSupport.Structured(document);
                Assert.Equal(page.GetProperty("retainedCount").GetInt32(), page.GetProperty("returnedCount").GetInt32());
                Assert.Equal(page.GetProperty("returnedCount").GetInt32(), page.GetProperty("candidates").GetArrayLength());
            }
        }
    }

    // ---- path traversal ------------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(TraversalCorpus))]
    public async Task TextThatCanReachTheFileSystemIsRefusedInEverySymbolAndTemplateSlot(string value)
    {
        var before = _fixture.Snapshot();
        var templatesBefore = ReadOnlyDataTreeFixture.SnapshotOf(_templateRoot);
        var dispatcher = await StartAsync();
        string[] refusals = { "INVALID_ARGUMENT", "SYMBOL_NOT_FOUND", "TEMPLATE_NOT_FOUND" };

        foreach ((string tool, string template) in NameSlots)
        {
            string response = (await dispatcher.DispatchAsync(McpTestSupport.CallMessage(1, tool, With(template, value)), CancellationToken.None))!;
            using JsonDocument document = JsonDocument.Parse(response);

            Assert.True(McpTestSupport.IsError(document), $"{tool} accepted '{value}'");
            Assert.Contains(McpTestSupport.ErrorCodeOf(document), refusals);
            AssertNoLeak(response);
        }

        Assert.Equal(before, _fixture.Snapshot());
        Assert.Equal(templatesBefore, ReadOnlyDataTreeFixture.SnapshotOf(_templateRoot));
    }

    [Theory]
    [MemberData(nameof(LookAlikeCorpus))]
    public async Task ALegalButHostileLookingNameEitherFailsCleanlyOrFindsNothingAndNeverReturnsAnotherSymbolsData(string value)
    {
        await _fixture.SeedMetadataAsync("MSFT", TickerMetadata.Unknown with { ShortName = "Microsoft", Sector = "Technology" });
        var before = _fixture.Snapshot();
        var dispatcher = await StartAsync();
        string[] refusals = { "INVALID_ARGUMENT", "SYMBOL_NOT_FOUND", "TEMPLATE_NOT_FOUND" };

        foreach ((string tool, string template) in NameSlots)
        {
            string response = (await dispatcher.DispatchAsync(McpTestSupport.CallMessage(1, tool, With(template, value)), CancellationToken.None))!;
            using JsonDocument document = JsonDocument.Parse(response);

            if (McpTestSupport.IsError(document))
            {
                Assert.True(refusals.Contains(McpTestSupport.ErrorCodeOf(document)), $"{tool} with '{value}': {response}");
            }
            else
            {
                JsonElement result = McpTestSupport.Structured(document);
                Assert.DoesNotContain("Microsoft", response, StringComparison.Ordinal);
                Assert.DoesNotContain("\"found\":true", response, StringComparison.Ordinal);
                if (result.TryGetProperty("matchedSymbols", out JsonElement matched))
                {
                    Assert.Equal(0, matched.GetArrayLength());
                }

                if (result.TryGetProperty("candles", out JsonElement candles))
                {
                    Assert.Equal(0, candles.GetArrayLength());
                }
            }

            AssertNoLeak(response);
        }

        Assert.Equal(before, _fixture.Snapshot());
    }

    private void AssertNoLeak(string response)
    {
        Assert.DoesNotContain(_fixture.Root, response, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_templateRoot, response, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("stockanalyzer://catalog/../settings/current")]
    [InlineData("stockanalyzer://catalog/indicators/../../x")]
    [InlineData("stockanalyzer://%2e%2e/x")]
    [InlineData("stockanalyzer://catalog/indicators?x=1")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("C:\\\\Windows\\\\win.ini")]
    [InlineData("..\\\\x")]
    [InlineData("stockanalyzer://catalog/indicators\\u0000")]
    [InlineData("")]
    public async Task AResourceUriThatIsNotOneOfTheThreeIsRefusedAsAnErrorNeverAsContent(string uri)
    {
        var before = _fixture.Snapshot();
        var dispatcher = await StartAsync();

        using JsonDocument document = JsonDocument.Parse(await RawAsync(dispatcher, "resources/read", $$"""{"uri":"{{uri}}"}"""));

        Assert.True(document.RootElement.TryGetProperty("error", out JsonElement error), "a non-resource URI must not return content");
        Assert.Contains(error.GetProperty("code").GetInt32(), new[] { -32002, -32602 });
        Assert.False(document.RootElement.TryGetProperty("result", out _));
        Assert.Equal(before, _fixture.Snapshot());
    }

    // ---- limits --------------------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> OverLimitCalls()
    {
        var limits = new McpLimits();
        string Symbols(int count) => string.Join(",", Enumerable.Range(0, count).Select(i => $"\"S{i}\""));
        string EvaluationDates(int count) => string.Join(",", Enumerable.Range(0, count).Select(i => $"\"{new DateTime(2020, 1, 1).AddDays(i):yyyy-MM-dd}\""));
        string Many(int count) => string.Join(",", Enumerable.Range(0, count).Select(i => $"{{\"id\":\"i{i}\",\"type\":\"RSI\"}}"));
        string DerivedMany(int count) => string.Join(",", Enumerable.Range(0, count).Select(i => $"{{\"id\":\"d{i}\",\"op\":\"Add\",\"left\":{{\"ref\":\"i0\"}},\"right\":{{\"constant\":1}}}}"));
        string Rules(int count) => "[" + string.Join(",", Enumerable.Repeat("""{"field":"Close","operator":">","value":"1"}""", count)) + "]";
        const string Frame = "\"symbol\":\"MSFT\",\"timeFrame\":\"D1\"";

        return new (string Tool, string Arguments, string Parameter)[]
        {
            ("sa_list_tickers", $"{{\"limit\":{limits.MaxTickersPerPage + 1}}}", "limit"),
            ("sa_search_tickers", """{"query":"MSFT","limit":101}""", "limit"),
            ("sa_search_tickers", """{"query":"MSFT","includeSnippets":true,"limit":21}""", "limit"),
            ("sa_get_candles", $"{{{Frame},\"count\":{limits.MaxCandlesPerRequest + 1}}}", "count"),
            ("sa_get_ticker_metadata", $"{{\"symbols\":[{Symbols(limits.MaxSymbolsPerMetadataCall + 1)}]}}", "symbols"),
            ("sa_get_symbol_coverage", $"{{\"symbols\":[{Symbols(limits.MaxSymbolsPerMetadataCall + 1)}]}}", "symbols"),
            ("sa_calculate_indicators", $"{{{Frame},\"indicators\":{Indicators},\"lookbackBars\":{limits.MaxCandlesPerRequest + 1}}}", "lookbackBars"),
            ("sa_calculate_indicators", $"{{{Frame},\"indicators\":{Indicators},\"outputTailCount\":{limits.MaxOutputTailBars + 1}}}", "outputTailCount"),
            ("sa_calculate_indicators", $"{{{Frame},\"indicators\":[{Many(limits.MaxIndicatorsPerCall + 1)}]}}", "indicators"),
            ("sa_calculate_indicators", $"{{{Frame},\"indicators\":[{{\"id\":\"i0\",\"type\":\"RSI\"}}],\"derived\":[{DerivedMany(limits.MaxDerivedSeriesPerCall + 1)}]}}", "derived"),
            ("sa_calculate_indicators", $"{{{Frame},\"indicators\":{Indicators},\"lookbackOffsets\":[{string.Join(",", Enumerable.Range(0, limits.MaxLookbackOffsets + 1))}]}}", "lookbackOffsets"),
            ("sa_calculate_indicators", $"{{{Frame},\"indicators\":{Indicators},\"summary\":true,\"trendBars\":{limits.MaxCandlesPerRequest + 1}}}", "trendBars"),
            ("sa_search_notes", $"{{\"limit\":{limits.MaxReturnedNotes + 1}}}", "limit"),
            ("sa_list_upcoming_catalysts", $"{{\"horizonDays\":{limits.MaxCatalystHorizonDays + 1}}}", "horizonDays"),
            ("sa_calculate_indicators_batch", $"{{\"symbols\":[{Symbols(limits.MaxBatchIndicatorSymbols + 1)}],\"timeFrame\":\"D1\",\"indicators\":{Indicators}}}", "symbols"),
            ("sa_calculate_indicators_batch", $"{{\"symbols\":[\"MSFT\"],\"timeFrame\":\"D1\",\"indicators\":{Indicators},\"lookbackBars\":{limits.MaxCandlesPerRequest + 1}}}", "lookbackBars"),
            ("sa_calculate_indicators_batch", $"{{\"symbols\":[\"MSFT\"],\"timeFrame\":\"D1\",\"indicators\":{Indicators},\"includeSeries\":true,\"outputTailCount\":{limits.MaxBatchIndicatorTailBars + 1}}}", "outputTailCount"),
            ("sa_calculate_indicators_batch", $"{{\"symbols\":[\"MSFT\"],\"timeFrame\":\"D1\",\"indicators\":[{Many(limits.MaxIndicatorsPerCall + 1)}]}}", "indicators"),
            ("sa_calculate_reverse_watch", $"{{{Frame},\"lookbackBars\":{limits.MaxCandlesPerRequest + 1}}}", "lookbackBars"),
            ("sa_calculate_reverse_watch", $"{{{Frame},\"outputTailCount\":{limits.MaxOutputTailBars + 1}}}", "outputTailCount"),
            ("sa_calculate_reverse_watch", $"{{{Frame},\"period\":{limits.MaxCandlesPerRequest + 1}}}", "period"),
            ("sa_run_screener", $"{{\"conditionTree\":{HighClose},\"maxReturnedMatches\":{limits.MaxReturnedMatches + 1}}}", "maxReturnedMatches"),
            ("sa_run_screener", $"{{\"conditionTree\":{HighClose},\"symbols\":[{Symbols(limits.MaxScreenerSymbols + 1)}]}}", "symbols"),
            ("sa_run_backtest", $"{{\"symbol\":\"MSFT\",\"conditions\":{{\"entryLong\":{Entry}}},\"maxReturnedTrades\":{limits.MaxReturnedTrades + 1}}}", "maxReturnedTrades"),
            ("sa_optimize_backtest", OptimizeAt.Replace("@@", "MSFT").Replace("\"objective\"", $"\"topK\":{limits.MaxOptimizationTopK + 1},\"objective\""), "topK"),
            ("sa_filter_tickers", $"{{\"rules\":{Rules(limits.MaxInlineFilterRules + 1)}}}", "rules"),
            ("sa_filter_tickers", $"{{\"symbols\":[{Symbols(limits.MaxFilterEvaluationSymbols + 1)}]}}", "symbols"),
            ("sa_filter_tickers", $"{{\"limit\":{limits.MaxTickersPerPage + 1}}}", "limit"),
            ("sa_extract_signal_events", $"{{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\",\"condition\":{{\"left\":{{\"price\":\"Close\"}},\"comparison\":\"GreaterThan\",\"right\":0}},\"maxEvents\":{limits.MaxReturnedEvents + 1}}}", "maxEvents"),
            ("sa_extract_signal_events", $"{{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\",\"condition\":{{\"left\":{{\"price\":\"Close\"}},\"comparison\":\"GreaterThan\",\"right\":0}},\"forwardBars\":[{string.Join(",", Enumerable.Repeat(1, limits.MaxForwardBarsList + 1))}]}}", "forwardBars"),
            ("sa_detect_divergences", $"{{{Frame},\"maxEvents\":{limits.MaxReturnedEvents + 1}}}", "maxEvents"),
            ("sa_calculate_volume_profile", $"{{{Frame},\"binCount\":{limits.MaxVolumeProfileBins + 1}}}", "binCount"),
            ("sa_calculate_volume_profile", $"{{{Frame},\"rangeBars\":{limits.MaxCandlesPerRequest + 1}}}", "rangeBars"),
            ("sa_find_support_resistance", $"{{{Frame},\"maxLevels\":{limits.MaxSupportResistanceLevels + 1}}}", "maxLevels"),
            ("sa_calculate_drawing_values", $"{{{Frame},\"tool\":\"TrendLine\",\"anchorMode\":\"RangeEndpoints\",\"anchorBars\":2,\"evaluationDates\":[{EvaluationDates(limits.MaxDrawingEvaluationDates + 1)}]}}", "evaluationDates"),
            ("sa_calculate_drawing_values", $"{{{Frame},\"tool\":\"TrendLine\",\"anchorMode\":\"RangeEndpoints\",\"anchorBars\":{limits.MaxCandlesPerRequest + 1}}}", "anchorBars"),
            ("sa_calculate_drawing_values", $"{{{Frame},\"tool\":\"TrendLine\",\"anchorMode\":\"RangeEndpoints\",\"anchorBars\":2,\"lookbackBars\":{limits.MaxCandlesPerRequest + 1}}}", "lookbackBars"),
            ("sa_calculate_drawing_values", $"{{{Frame},\"tool\":\"TrendLine\",\"anchorMode\":\"AutoPivots\",\"pivotLeftStrength\":{limits.MaxPivotStrength + 1}}}", "pivotLeftStrength"),
            ("sa_calculate_drawing_values", $"{{{Frame},\"tool\":\"TrendLine\",\"anchorMode\":\"AutoPivots\",\"pivotRightStrength\":{limits.MaxPivotStrength + 1}}}", "pivotRightStrength"),
            ("sa_get_chart_drawings", $"{{{Frame},\"lookbackBars\":{limits.MaxCandlesPerRequest + 1}}}", "lookbackBars"),
            ("sa_detect_candle_patterns", $"{{{Frame},\"windowBars\":{limits.MaxOutputTailBars + 1}}}", "windowBars"),
            ("sa_detect_chart_patterns", $"{{{Frame},\"maxPatterns\":{limits.MaxReturnedPatterns + 1}}}", "maxPatterns"),
            ("sa_analyze_cycles", $"{{{Frame},\"topBins\":{limits.MaxCycleBins + 1}}}", "topBins"),
            ("sa_analyze_cycles", $"{{{Frame},\"rangeBars\":{limits.MaxCandlesPerRequest + 1}}}", "rangeBars"),
            ("sa_project_price_path", $"{{{Frame},\"method\":\"Arima\",\"horizonBars\":{limits.MaxProjectionBars + 1}}}", "horizonBars"),
            ("sa_get_seasonality", $"{{{Frame},\"years\":{limits.MaxSeasonalityYears + 1}}}", "years"),
            ("sa_render_chart_image", $"{{{Frame},\"barCount\":{limits.MaxChartImageBars + 1}}}", "barCount"),
            ("sa_render_chart_image", $"{{{Frame},\"width\":{limits.MaxChartImageWidth + 1}}}", "width"),
            ("sa_render_chart_image", $"{{{Frame},\"height\":{limits.MaxChartImageHeight + 1}}}", "height"),
            ("sa_render_chart_image", $"{{{Frame},\"lookbackBars\":{limits.MaxCandlesPerRequest + 1}}}", "lookbackBars"),
            ("sa_render_chart_image", $"{{{Frame},\"overlays\":[{Many(limits.MaxImageOverlays + 1)}]}}", "overlays"),
            ("sa_render_chart_image", $"{{{Frame},\"oscillators\":[{Many(3)}]}}", "oscillators"),
            ("sa_render_chart_image", $"{{{Frame},\"markers\":[{string.Join(",", Enumerable.Repeat("{\"date\":\"2020-01-02\",\"side\":\"Buy\"}", limits.MaxImageMarkers + 1))}]}}", "markers"),
            ("sa_calculate_cross_asset_stats", $"{{\"symbols\":[{Symbols(limits.MaxCrossAssetSymbols + 1)}]}}", "symbols"),
            ("sa_calculate_cross_asset_stats", $"{{\"symbols\":[\"MSFT\",\"AAPL\"],\"lookbackBars\":{limits.MaxCandlesPerRequest + 1}}}", "lookbackBars"),
            ("sa_calculate_market_breadth", $"{{\"symbols\":[{Symbols(limits.MaxBreadthSymbols + 1)}]}}", "symbols"),
            ("sa_calculate_market_breadth", $"{{\"lookbackBars\":{limits.MaxCandlesPerRequest + 1}}}", "lookbackBars"),
            ("sa_calculate_market_breadth", $"{{\"outputTailCount\":{limits.MaxOutputTailBars + 1}}}", "outputTailCount"),
            ("sa_calculate_market_breadth", $"{{\"maBars\":{limits.MaxCandlesPerRequest + 1}}}", "maBars"),
            ("sa_run_portfolio_backtest", $"{{\"symbols\":[{Symbols(limits.MaxPortfolioBacktestSymbols + 1)}],\"conditions\":{{\"entryLong\":{Entry},\"exitLong\":{Exit}}}}}", "symbols"),
            ("sa_run_rebalance_backtest", $"{{\"symbols\":[{Symbols(limits.MaxRebalanceUniverseSymbols + 1)}],\"rankBy\":[{{\"price\":\"Close\",\"direction\":\"Descending\"}}],\"holdings\":1,\"startDate\":\"2024-01-01\",\"endDate\":\"2025-12-31\"}}", "symbols"),
            ("sa_run_rebalance_backtest", $"{{\"symbols\":[\"MSFT\",\"7203.T\"],\"rankBy\":[{{\"price\":\"Close\",\"direction\":\"Descending\"}}],\"holdings\":{limits.MaxRebalanceHoldings + 1},\"startDate\":\"2024-01-01\",\"endDate\":\"2025-12-31\"}}", "holdings"),
            ("sa_run_rebalance_backtest", $"{{\"symbols\":[\"MSFT\",\"7203.T\"],\"rankBy\":[{{\"price\":\"Close\"}},{{\"price\":\"Open\"}},{{\"price\":\"High\"}},{{\"price\":\"Low\"}},{{\"price\":\"Volume\"}}],\"holdings\":1,\"startDate\":\"2024-01-01\",\"endDate\":\"2025-12-31\"}}", "rankBy"),
            ("sa_list_models", $"{{\"limit\":{limits.MaxListedModels + 1}}}", "limit"),
            // 32-bit and 64-bit overflow must be a refusal as well, never a wrap-around or an exception.
            ("sa_get_candles", $"{{{Frame},\"count\":2147483648}}", "count"),
            ("sa_list_tickers", "{\"limit\":9223372036854775807}", "limit"),
            ("sa_calculate_volume_profile", $"{{{Frame},\"binCount\":4294967320}}", "binCount"),
            ("sa_detect_chart_patterns", $"{{{Frame},\"dtwMinWindow\":4294967320}}", "dtwMinWindow"),
            ("sa_project_price_path", $"{{{Frame},\"method\":\"Arima\",\"horizonBars\":4294967320}}", "horizonBars"),
            ("sa_get_seasonality", $"{{{Frame},\"years\":4294967320}}", "years"),
            ("sa_render_chart_image", $"{{{Frame},\"barCount\":2147483648}}", "barCount"),
            ("sa_render_chart_image", $"{{{Frame},\"width\":4294967320}}", "width"),
            ("sa_evaluate_expressions", $"{{\"expressions\":[{string.Join(",", Enumerable.Range(0, limits.MaxCalculatorExpressions + 1).Select(i => $"{{\"name\":\"e{i}\",\"expression\":\"1\"}}"))}]}}", "expressions"),
            ("sa_evaluate_expressions", $"{{\"variables\":{{{string.Join(",", Enumerable.Range(0, limits.MaxCalculatorVariables + 1).Select(i => $"\"v{i}\":1"))}}},\"expressions\":[{{\"name\":\"e0\",\"expression\":\"1\"}}]}}", "variables"),
            ("sa_screen_cointegrated_pairs", $"{{\"symbols\":[{Symbols(limits.MaxPairScreenSymbols + 1)}]}}", "symbols"),
            ("sa_screen_cointegrated_pairs", $"{{\"symbols\":[\"MSFT\",\"7203-T\"],\"maxReturnedPairs\":{limits.MaxPairScreenReturnedCandidates + 1}}}", "maxReturnedPairs"),
            ("sa_analyze_pair_spread", """{"symbolY":"MSFT","symbolX":"7203-T","formationLookbackDays":1501}""", "formationLookbackDays"),
            ("sa_backtest_pair_strategy", $"{{\"symbolY\":\"MSFT\",\"symbolX\":\"7203-T\",\"maxReturnedTrades\":{limits.MaxPairBacktestTrades + 1}}}", "maxReturnedTrades"),
            ("sa_evaluate_pair_risks", """{"symbolY":"MSFT","symbolX":"7203-T","lookbackDays":1501}""", "lookbackDays"),
            ("sa_analyze_multivariate_stat_arb", $"{{\"mode\":\"Johansen\",\"symbols\":[{Symbols(limits.MaxPairMultivariateAssets + 1)}]}}", "symbols"),
            ("sa_analyze_multivariate_stat_arb", $"{{\"mode\":\"PortfolioNetting\",\"nettingPairs\":[{string.Join(",", Enumerable.Range(1, limits.MaxPairNettingPairs + 1).Select(i => $"{{\"symbolY\":\"Y{i}\",\"symbolX\":\"X{i}\",\"allocatedGrossCapital\":10000}}"))}]}}", "nettingPairs"),
            ("sa_list_edinet_filings", """{"limit":501}""", "limit"),
            ("sa_query_company_master", """{"limit":501}""", "limit"),
            ("sa_calculate_local_market_cap", $"{{\"symbols\":[{Symbols(StockAnalyzer.Core.ReadOnly.SharedData.LocalMarketCapCalculator.MaxSymbolsPerRequest + 1)}]}}", "symbols"),
        }.Select(call => new object[] { call.Tool, call.Arguments, call.Parameter });
    }

    [Theory]
    [MemberData(nameof(OverLimitCalls))]
    public async Task AnArgumentPastItsLimitIsRefusedNamingTheArgument(string tool, string arguments, string parameter)
    {
        var dispatcher = await StartAsync();

        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, tool, arguments))!;

        Assert.True(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, McpTestSupport.Structured(response).GetProperty("param").GetString());
    }

    [Theory]
    [InlineData("sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":-1}""")]
    [InlineData("sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":0}""")]
    [InlineData("sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":1.5}""")]
    [InlineData("sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":"5"}""")]
    [InlineData("sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":99999999999999999999}""")]
    [InlineData("sa_list_tickers", """{"offset":-1}""")]
    [InlineData("sa_search_tickers", """{"query":"MSFT","offset":-1}""")]
    [InlineData("sa_search_tickers", """{"query":"MSFT","limit":0}""")]
    [InlineData("sa_search_tickers", """{"query":"MSFT","searchFields":["businessSummary"]}""")]
    [InlineData("sa_list_tickers", """{"limit":1e9}""")]
    [InlineData("sa_run_backtest", """{"symbol":"MSFT","conditions":{},"maxReturnedTrades":-5}""")]
    [InlineData("sa_optimize_backtest", """{"symbol":"MSFT","conditions":{},"parameterRanges":[{"name":"a","start":1,"end":2,"step":1}],"objective":"totalPnL","topK":-5}""")]
    [InlineData("sa_run_walk_forward_analysis", """{"symbol":"MSFT","conditions":{},"parameterRanges":[{"name":"a","start":1,"end":2,"step":1}],"objective":"totalPnL","windows":{"generator":{"mode":"Rolling","inSampleBars":-5,"outOfSampleBars":5,"stepBars":5}}}""")]
    [InlineData("sa_extract_signal_events", """{"symbol":"MSFT","timeFrame":"D1","condition":{"left":{"price":"Close"},"comparison":"GreaterThan","right":0},"maxEvents":-1}""")]
    [InlineData("sa_detect_divergences", """{"symbol":"MSFT","timeFrame":"D1","pivotOrder":-1}""")]
    [InlineData("sa_detect_divergences", """{"symbol":"MSFT","timeFrame":"D1","shortMaPeriod":-1}""")]
    [InlineData("sa_project_price_path", """{"symbol":"MSFT","timeFrame":"D1","method":"Arima","arimaP":4294967320}""")]
    [InlineData("sa_get_seasonality", """{"symbol":"MSFT","timeFrame":"D1","startMonth":4294967320}""")]
    [InlineData("sa_list_models", """{"limit":-1}""")]
    [InlineData("sa_list_models", """{"offset":-1}""")]
    [InlineData("sa_query_knowledge", """{"mode":"saved_queries","offset":2147483648}""")]
    public async Task ANonsenseNumberIsRefusedAndNeverBecomesAnInternalError(string tool, string arguments)
    {
        var dispatcher = await StartAsync();

        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, tool, arguments))!;

        Assert.True(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        Assert.Contains(McpTestSupport.ErrorCodeOf(response), new[] { "INVALID_ARGUMENT", "LIMIT_EXCEEDED" });
    }

    [Theory]
    [InlineData("sa_run_screener", "conditionTree")]
    [InlineData("sa_run_backtest", "conditions")]
    [InlineData("sa_optimize_backtest", "conditions")]
    [InlineData("sa_run_walk_forward_analysis", "conditions")]
    [InlineData("sa_calculate_indicators", "parameters")]
    [InlineData("sa_extract_signal_events", "condition")]
    [InlineData("sa_detect_divergences", "indicatorParameters")]
    public async Task ADeeplyNestedArgumentIsAnAnsweredErrorNotACrash(string tool, string where)
    {
        var dispatcher = await StartAsync();
        string nested = new string('[', 500) + new string(']', 500);
        string arguments = tool switch
        {
            "sa_run_screener" => $$"""{"{{where}}":{{nested}}}""",
            "sa_run_backtest" or "sa_optimize_backtest" or "sa_run_walk_forward_analysis" => $$"""{"symbol":"MSFT","{{where}}":{{nested}}}""",
            "sa_extract_signal_events" or "sa_detect_divergences" => $$"""{"symbol":"MSFT","timeFrame":"D1","{{where}}":{{nested}}}""",
            _ => $$"""{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"r","type":"RSI","{{where}}":{{nested}}}]}""",
        };

        string response = (await dispatcher.DispatchAsync(McpTestSupport.CallMessage(1, tool, arguments), CancellationToken.None))!;

        using JsonDocument document = JsonDocument.Parse(response);
        Assert.True(document.RootElement.TryGetProperty("error", out _) || McpTestSupport.IsError(document), "the call must be refused");

        // The server is still usable afterwards.
        using JsonDocument ping = JsonDocument.Parse(await RawAsync(dispatcher, "ping", "{}", id: 2));
        Assert.Equal(2, ping.RootElement.GetProperty("id").GetInt32());
    }

    // ---- Zero-Mutation -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASessionOfEveryToolAndResourceIncludingFailuresLeavesTheDataTreeAndTheTemplateFolderUnchanged()
    {
        await _fixture.SeedMetadataAsync("MSFT", TickerMetadata.Unknown with { ShortName = "Microsoft", Sector = "Technology" });
        var dataBefore = _fixture.Snapshot();
        var templatesBefore = ReadOnlyDataTreeFixture.SnapshotOf(_templateRoot);
        var sharedDataBefore = ReadOnlyDataTreeFixture.SnapshotOf(_sharedDataRoot);
        var dispatcher = await StartAsync();

        foreach ((string tool, string arguments) in Baselines)
        {
            (await McpTestSupport.CallAsync(dispatcher, tool, arguments))!.Dispose();
        }

        foreach ((string tool, string arguments) in NameSlots)
        {
            (await McpTestSupport.CallAsync(dispatcher, tool, With(arguments, "NOSUCH")))!.Dispose();
            (await McpTestSupport.CallAsync(dispatcher, tool, With(arguments, "../x")))!.Dispose();
        }

        foreach (object[] call in OverLimitCalls())
        {
            (await McpTestSupport.CallAsync(dispatcher, (string)call[0], (string)call[1]))!.Dispose();
        }

        (await McpTestSupport.CallAsync(dispatcher, "sa_run_screener", $$"""{"templateId":"{{_templateId}}","symbols":["MSFT"]}"""))!.Dispose();
        foreach (string uri in new[] { "stockanalyzer://catalog/indicators", "stockanalyzer://catalog/screener", "stockanalyzer://settings/current", "stockanalyzer://workspace/active", "stockanalyzer://nothing" })
        {
            await RawAsync(dispatcher, "resources/read", $$"""{"uri":"{{uri}}"}""");
        }

        Assert.Equal(dataBefore, _fixture.Snapshot());
        Assert.Equal(templatesBefore, ReadOnlyDataTreeFixture.SnapshotOf(_templateRoot));
        Assert.Equal(sharedDataBefore, ReadOnlyDataTreeFixture.SnapshotOf(_sharedDataRoot));
        Assert.True(File.Exists(Path.Combine(_templateRoot, "indicator_templates.json")), "the legacy template file must not be renamed");
    }

    [Fact]
    public async Task RunningATemplateByIdChangesNothingInTheTemplateFolder()
    {
        var templatesBefore = ReadOnlyDataTreeFixture.SnapshotOf(_templateRoot);
        var dispatcher = await StartAsync();

        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, "sa_run_screener", $$"""{"templateId":"{{_templateId}}","symbols":["MSFT"]}"""))!;

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        Assert.Equal(templatesBefore, ReadOnlyDataTreeFixture.SnapshotOf(_templateRoot));
    }

    [Fact]
    public async Task ChartExportTool_RefusesTraversalInSymbolsAndExportSubdir()
    {
        string exportRoot = TestDataIsolationBootstrap.NewTempDirectory("McpSweepChartExport");
        try
        {
            var values = new Dictionary<string, string?>
            {
                ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
                ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
                ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
                ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
                ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
            };

            using McpServerRuntime runtime = McpServerComposition.Create(
                new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
                new LogSink(new StringWriter(), quiet: true),
                TemplateFolder,
                enableChartExport: true,
                chartExportsDirectory: exportRoot);
            await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

            foreach (string badSubdir in new[] { "../escape", "..\\escape", "/etc", "C:\\Windows", "a/../b" })
            {
                string argsJson = JsonSerializer.Serialize(new { symbols = new[] { "MSFT" }, exportSubdir = badSubdir, style = "AiRecognitionV1" });
                using JsonDocument response = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_export_chart_images", argsJson))!;
                Assert.True(McpTestSupport.IsError(response));
                Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(response));
            }

            foreach (string badSymbol in new[] { "../MSFT", "..\\MSFT", "/etc/passwd", "C:\\Windows\\win.ini" })
            {
                string argsJson = JsonSerializer.Serialize(new { symbols = new[] { badSymbol }, style = "AiRecognitionV1" });
                using JsonDocument response = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_export_chart_images", argsJson))!;
                Assert.True(McpTestSupport.IsError(response));
                Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(response));
            }
        }
        finally
        {
            if (Directory.Exists(exportRoot))
            {
                Directory.Delete(exportRoot, recursive: true);
            }
        }
    }
}

using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Run 9: stdout purity over the whole catalogue, in a real child process. A session calls every tool (successes and refusals), the resources
/// and a hostile symbol, and sends a malformed line and an unknown method; stdout must then hold exactly one JSON-RPC object per request that
/// needs an answer and nothing else (no log text, no BOM, no partial line), while the log goes to stderr. The calls are chosen to give the same
/// protocol shape on any machine: they use a symbol that is not stored. Every child here runs on a temporary data root, so no session reads the
/// user's files (sa_search_notes and sa_list_upcoming_catalysts would otherwise open the user's notes.db).
/// </summary>
public sealed class McpStdoutPurityTests
{
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(90);
    private static readonly string[] Tools =
    {
        "sa_list_tickers", "sa_search_tickers", "sa_list_ticker_groups", "sa_get_candles", "sa_get_ticker_metadata", "sa_get_capabilities", "sa_get_settings",
        "sa_calculate_indicators", "sa_calculate_indicators_batch", "sa_get_portfolio_summary", "sa_analyze_portfolio_risk", "sa_search_notes", "sa_list_upcoming_catalysts", "sa_get_active_workspace", "sa_get_chart_drawings", "sa_run_screener", "sa_list_templates", "sa_run_backtest", "sa_calculate_reverse_watch", "sa_calculate_chart_series",
        "sa_check_portfolio_rl_preflight", "sa_check_rl_playback_preflight", "sa_calculate_relative_performance", "sa_calculate_cross_asset_stats", "sa_calculate_market_breadth", "sa_filter_tickers", "sa_optimize_backtest", "sa_run_walk_forward_analysis",
        "sa_run_portfolio_backtest",
        "sa_extract_signal_events", "sa_detect_divergences",
        "sa_evaluate_expressions",
        "sa_calculate_volume_profile", "sa_analyze_market_structure", "sa_find_support_resistance", "sa_detect_candle_patterns",
        "sa_detect_chart_patterns",
        "sa_analyze_cycles",
        "sa_project_price_path",
        "sa_render_chart_image",
        "sa_render_sankey_image",
        "sa_get_seasonality",
        "sa_list_models",
        "sa_list_result_handles",
        "sa_get_result_page",
        "sa_get_model_explanation",
        "sa_get_symbol_coverage",
        "sa_get_template_detail",
        "sa_build_template",
        "sa_validate_condition_tree",
        "sa_calculate_drawing_values",
        "sa_get_fundamentals",
        "sa_run_rebalance_backtest",
        "sa_screen_cointegrated_pairs",
        "sa_get_pair_screening_results",
        "sa_analyze_pair_spread",
        "sa_backtest_pair_strategy",
        "sa_evaluate_pair_risks",
        "sa_analyze_multivariate_stat_arb",
        "sa_list_edinet_filings",
        "sa_query_company_master",
        "sa_query_knowledge",
        "sa_list_index_constituents",
        "sa_calculate_local_market_cap",
    };

    private const string Entry = """{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"price":"Close","offset":1}}""";
    private const string Indicators = """[{"id":"r","type":"RSI"}]""";

    [Fact]
    public async Task ChildProcess_EveryToolAndResourceAnswersWithOneCleanJsonLineAndTheLogStaysOnStderr()
    {
        var requests = new List<(int Id, string Line)>
        {
            (10, McpTestSupport.CallMessage(10, "sa_list_tickers", """{"limit":3}""")),
            (11, McpTestSupport.CallMessage(11, "sa_get_candles", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (12, McpTestSupport.CallMessage(12, "sa_get_ticker_metadata", """{"symbols":["NOSUCH"]}""")),
            (13, McpTestSupport.CallMessage(13, "sa_get_capabilities", """{"indicatorTypeFilter":["RSI"],"includeScreenerCatalog":true}""")),
            (14, McpTestSupport.CallMessage(14, "sa_get_settings", "{}")),
            (15, McpTestSupport.CallMessage(15, "sa_calculate_indicators", """{"symbol":"NOSUCH","timeFrame":"D1","indicators":""" + Indicators + "}")),
            (61, McpTestSupport.CallMessage(61, "sa_calculate_indicators_batch", """{"symbols":["NOSUCH"],"timeFrame":"D1","indicators":""" + Indicators + "}")),
            (62, McpTestSupport.CallMessage(62, "sa_get_portfolio_summary", "{}")),
            (63, McpTestSupport.CallMessage(63, "sa_analyze_portfolio_risk", "{}")),
            (64, McpTestSupport.CallMessage(64, "sa_search_notes", """{"query":"x"}""")),
            (65, McpTestSupport.CallMessage(65, "sa_list_upcoming_catalysts", "{}")),
            (66, McpTestSupport.CallMessage(66, "sa_get_active_workspace", "{}")),
            (68, McpTestSupport.CallMessage(68, "sa_get_chart_drawings", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (69, McpTestSupport.CallMessage(69, "sa_evaluate_expressions", """{"expressions":[{"name":"v","expression":"1+1"}]}""")),
            (67, """{"jsonrpc":"2.0","id":67,"method":"resources/read","params":{"uri":"stockanalyzer://workspace/active"}}"""),
            (16, McpTestSupport.CallMessage(16, "sa_run_screener", """{"templateId":"00000000-0000-0000-0000-000000000000"}""")),
            (17, McpTestSupport.CallMessage(17, "sa_list_templates", "{}")),
            (18, McpTestSupport.CallMessage(18, "sa_run_backtest", """{"symbol":"NOSUCH","conditions":{"entryLong":""" + Entry + "}}")),
            (42, McpTestSupport.CallMessage(42, "sa_extract_signal_events", """{"symbol":"NOSUCH","timeFrame":"D1","condition":""" + Entry + "}")),
            (43, McpTestSupport.CallMessage(43, "sa_detect_divergences", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (44, McpTestSupport.CallMessage(44, "sa_calculate_volume_profile", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (45, McpTestSupport.CallMessage(45, "sa_analyze_market_structure", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (46, McpTestSupport.CallMessage(46, "sa_find_support_resistance", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (47, McpTestSupport.CallMessage(47, "sa_detect_candle_patterns", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (49, McpTestSupport.CallMessage(49, "sa_detect_chart_patterns", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (48, McpTestSupport.CallMessage(48, "sa_analyze_cycles", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (50, McpTestSupport.CallMessage(50, "sa_project_price_path", """{"symbol":"NOSUCH","timeFrame":"D1","method":"Arima"}""")),
            (58, McpTestSupport.CallMessage(58, "sa_render_chart_image", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (85, McpTestSupport.CallMessage(85, "sa_render_sankey_image", """{"nodes":[{"id":"a"}],"links":[{"source":"a","target":"b","value":1}]}""")),
            (51, McpTestSupport.CallMessage(51, "sa_get_seasonality", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (52, McpTestSupport.CallMessage(52, "sa_run_portfolio_backtest", """{"symbols":["NOSUCH"],"conditions":{"entryLong":""" + Entry + "}}")),
            (53, McpTestSupport.CallMessage(53, "sa_list_models", "{}")),
            (54, McpTestSupport.CallMessage(54, "sa_get_model_explanation", """{"modelId":"NOSUCH"}""")),
            (55, McpTestSupport.CallMessage(55, "sa_get_symbol_coverage", """{"symbols":["NOSUCH"]}""")),
            (56, McpTestSupport.CallMessage(56, "sa_get_template_detail", """{"templateId":"00000000-0000-0000-0000-000000000000"}""")),
            (57, McpTestSupport.CallMessage(57, "sa_validate_condition_tree", """{"kind":"screener","conditionTree":{"left":{"price":"Close"},"operator":">","right":100}}""")),
            (59, McpTestSupport.CallMessage(59, "sa_build_template", """{"templateType":"screener","name":"Purity","conditionTree":{"left":{"price":"Close"},"comparison":"GreaterThan","right":100}}""")),
            (60, McpTestSupport.CallMessage(60, "sa_calculate_drawing_values", """{"symbol":"NOSUCH","timeFrame":"D1","tool":"TrendLine","anchorMode":"RangeEndpoints","anchorBars":2}""")),
            (19, McpTestSupport.CallMessage(19, "sa_calculate_reverse_watch", """{"symbol":"NOSUCH","timeFrame":"D1"}""")),
            (20, McpTestSupport.CallMessage(20, "sa_get_candles", """{"symbol":"..\\..\\Windows","timeFrame":"D1"}""")),
            (21, McpTestSupport.CallMessage(21, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":99999}""")),
            (22, McpTestSupport.CallMessage(22, "sa_nothing", "{}")),
            (23, McpTestSupport.CallMessage(23, "sa_list_ticker_groups", "{}")),
            (70, McpTestSupport.CallMessage(70, "sa_list_result_handles", "{}")),
            (83, McpTestSupport.CallMessage(83, "sa_get_result_page", """{"resultId":"res_absent"}""")),
            (71, McpTestSupport.CallMessage(71, "sa_get_fundamentals", """{"symbols":["NOSUCH"],"fields":["FiledRevenue"]}""")),
            (72, McpTestSupport.CallMessage(72, "sa_run_rebalance_backtest", """{"symbols":["NOSUCH"],"rankBy":[{"price":"Close","direction":"Descending"}],"holdings":1,"startDate":"2024-01-01","endDate":"2024-12-31"}""")),
            (73, McpTestSupport.CallMessage(73, "sa_screen_cointegrated_pairs", """{"symbols":["NOSUCH1","NOSUCH2"]}""")),
            (84, McpTestSupport.CallMessage(84, "sa_get_pair_screening_results", """{"handleId":"pair_scr_000001"}""")),
            (74, McpTestSupport.CallMessage(74, "sa_analyze_pair_spread", """{"symbolY":"NOSUCH1","symbolX":"NOSUCH2"}""")),
            (75, McpTestSupport.CallMessage(75, "sa_backtest_pair_strategy", """{"symbolY":"NOSUCH1","symbolX":"NOSUCH2"}""")),
            (76, McpTestSupport.CallMessage(76, "sa_evaluate_pair_risks", """{"symbolY":"NOSUCH1","symbolX":"NOSUCH2"}""")),
            (85, McpTestSupport.CallMessage(85, "sa_analyze_multivariate_stat_arb", """{"mode":"Johansen","symbols":["NOSUCH1","NOSUCH2","NOSUCH3"]}""")),
            (77, McpTestSupport.CallMessage(77, "sa_list_edinet_filings", """{"symbol":"NOSUCH"}""")),
            (78, McpTestSupport.CallMessage(78, "sa_query_company_master", """{"symbol":"NOSUCH"}""")),
            (79, McpTestSupport.CallMessage(79, "sa_list_index_constituents", """{"indexCode":"NOSUCH"}""")),
            (80, McpTestSupport.CallMessage(80, "sa_calculate_local_market_cap", """{"symbols":["NOSUCH"]}""")),
            (82, McpTestSupport.CallMessage(82, "sa_query_knowledge", """{"mode":"saved_queries","limit":1}""")),
            (81, McpTestSupport.CallMessage(81, "sa_search_tickers", """{"query":"NOSUCH"}""")),
            (24, McpTestSupport.CallMessage(24, "sa_calculate_chart_series", """{"symbol":"NOSUCH","timeFrame":"D1","chartType":"HeikinAshi"}""")),
            (25, McpTestSupport.CallMessage(25, "sa_check_portfolio_rl_preflight", """{"symbols":["NOSUCH1","NOSUCH2"]}""")),
            (26, McpTestSupport.CallMessage(26, "sa_check_rl_playback_preflight", """{"modelId":"NOSUCH"}""")),
            (27, McpTestSupport.CallMessage(27, "sa_calculate_relative_performance", """{"symbol":"NOSUCH","timeFrame":"D1","comparisonSymbols":["NOSUCH2"]}""")),
            (36, McpTestSupport.CallMessage(36, "sa_calculate_cross_asset_stats", """{"symbols":["NOSUCH1","NOSUCH2"],"timeFrame":"D1"}""")),
            (37, McpTestSupport.CallMessage(37, "sa_calculate_market_breadth", """{"symbols":["NOSUCH1","NOSUCH2"],"timeFrame":"D1"}""")),
            (28, McpTestSupport.CallMessage(28, "sa_filter_tickers", """{"symbols":["NOSUCH"],"rules":[{"field":"Close","operator":">","value":"1"}]}""")),
            (29, McpTestSupport.CallMessage(29, "sa_optimize_backtest", """{"symbol":"NOSUCH","conditions":{"entryLong":{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"$param":"level"}}},"parameterRanges":[{"name":"level","start":1,"end":2,"step":1}],"objective":"totalPnL"}""")),
            (35, McpTestSupport.CallMessage(35, "sa_run_walk_forward_analysis", """{"symbol":"NOSUCH","conditions":{"entryLong":{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"$param":"level"}}},"parameterRanges":[{"name":"level","start":1,"end":2,"step":1}],"objective":"totalPnL","windows":{"generator":{"mode":"Rolling","inSampleBars":10,"outOfSampleBars":5,"stepBars":5}}}""")),
            (30, """{"jsonrpc":"2.0","id":30,"method":"resources/list"}"""),
            (31, """{"jsonrpc":"2.0","id":31,"method":"resources/read","params":{"uri":"stockanalyzer://catalog/indicators"}}"""),
            (32, """{"jsonrpc":"2.0","id":32,"method":"resources/read","params":{"uri":"stockanalyzer://catalog/screener"}}"""),
            (33, """{"jsonrpc":"2.0","id":33,"method":"resources/read","params":{"uri":"stockanalyzer://settings/current"}}"""),
            (34, """{"jsonrpc":"2.0","id":34,"method":"resources/read","params":{"uri":"file:///C:/Windows/win.ini"}}"""),
            (40, """{"jsonrpc":"2.0","id":40,"method":"no/such/method"}"""),
            (41, """{"jsonrpc":"2.0","id":41,"method":"tools/list"}"""),
        };
        const int ParseErrorAnswers = 1;
        Assert.All(Tools, tool => Assert.Contains(requests, request => request.Line.Contains($"\"name\":\"{tool}\"", StringComparison.Ordinal)));

        string dataRoot = TestDataIsolationBootstrap.NewTempDirectory("McpPurityData");
        Directory.CreateDirectory(dataRoot);
        using Process process = McpServerHostTests.StartIsolatedServer(
            dataRoot,
            McpCommandLine.NoProgressiveDiscoveryToken,
            McpCommandLine.ToolsetToken,
            StockAnalyzer.Core.Models.Settings.McpToolsetProfiles.All);
        try
        {
            using var cancellation = new CancellationTokenSource(SessionTimeout);
            var stdin = process.StandardInput;
            var stdout = process.StandardOutput;

            int expected = 1 + ParseErrorAnswers + requests.Count; // initialize + the malformed line + every request
            var lines = new List<string>();

            // The answers are read while the requests are written: the answers together are larger than a pipe buffer, so a server that has not been read from stops
            // reading its own input, and a client that writes everything first then waits for ever on a full input pipe.
            Task reading = Task.Run(async () =>
            {
                while (lines.Count < expected)
                {
                    string? line = await stdout.ReadLineAsync(cancellation.Token);
                    Assert.NotNull(line);
                    lines.Add(line!);
                }
            });

            await stdin.WriteLineAsync(McpTestSupport.InitializeMessage);
            await stdin.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await stdin.WriteLineAsync("{not json");
            foreach ((_, string line) in requests)
            {
                await stdin.WriteLineAsync(line);
            }

            await reading;

            stdin.Close();
            Assert.True(process.WaitForExit((int)SessionTimeout.TotalMilliseconds), "the server must exit when stdin closes");
            Assert.Equal(0, process.ExitCode);
            Assert.Null(await stdout.ReadLineAsync(cancellation.Token));

            var ids = new List<int>();
            string[]? listedTools = null;
            foreach (string line in lines)
            {
                using JsonDocument document = ParseCleanLine(line);
                JsonElement root = document.RootElement;
                JsonElement id = root.GetProperty("id");
                if (id.ValueKind == JsonValueKind.Number)
                {
                    ids.Add(id.GetInt32());
                    if (id.GetInt32() == 84)
                    {
                        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.ErrorCodeOf(document));
                    }
                    if (id.GetInt32() == 41)
                    {
                        listedTools = root.GetProperty("result").GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()!).ToArray();
                    }
                }
                else
                {
                    Assert.Equal(JsonValueKind.Null, id.ValueKind);
                    Assert.Equal(-32700, root.GetProperty("error").GetProperty("code").GetInt32());
                }
            }

            Assert.Equal(Tools.OrderBy(n => n, StringComparer.Ordinal), listedTools!.OrderBy(n => n, StringComparer.Ordinal));
            Assert.Equal(new[] { 0 }.Concat(requests.Select(r => r.Id)).OrderBy(i => i), ids.OrderBy(i => i));

            string errorOutput = await McpServerHostTests.ErrorOutputAsync(process).WaitAsync(cancellation.Token);
            Assert.Contains("Started", errorOutput);
            Assert.DoesNotContain(lines, line => line.Contains("Started", StringComparison.Ordinal));
        }
        finally
        {
            Stop(process);
            Directory.Delete(dataRoot, recursive: true);
        }
    }

    /// <summary>
    /// The note tools write notes.db, so their session sends one request at a time on a temporary data root, and no write leaves the test
    /// before the child answered with a note that exists only there. A failed proof fails the test.
    /// </summary>
    [Fact]
    public async Task ChildProcess_TheNoteToolsAnswerWithOneCleanJsonLine_AndWriteTheTemporaryDatabaseOnly()
    {
        string dataRoot = TestDataIsolationBootstrap.NewTempDirectory("McpNotePurityData");
        try
        {
            var connections = new NoteDatabaseConnectionManager(notesDirectoryOverride: Path.Combine(dataRoot, PathDiscovery.NotesFolderName), pooling: false);
            await new NoteSchemaInitializer(connections).InitializeAsync();
            var notes = new NoteRepository(connections);
            var canary = new Note(Guid.NewGuid(), "canary " + Guid.NewGuid(), DateTime.Now, DateTime.Now);
            await notes.CreateAsync(canary);
            var id = Guid.NewGuid();

            using Process process = McpServerHostTests.StartIsolatedServer(dataRoot, McpCommandLine.EnableNotesWriteToken);
            try
            {
                using var cancellation = new CancellationTokenSource(SessionTimeout);
                var lines = new List<string>();
                int requestId = 0;

                async Task<JsonDocument> SendAsync(string line)
                {
                    await process.StandardInput.WriteLineAsync(line);
                    string? answer = await process.StandardOutput.ReadLineAsync(cancellation.Token);
                    Assert.NotNull(answer);
                    lines.Add(answer!);
                    return ParseCleanLine(answer!);
                }

                async Task<JsonElement> CallAsync(string tool, object arguments, string? errorCode = null)
                {
                    int sent = ++requestId;
                    using JsonDocument response = await SendAsync(McpTestSupport.CallMessage(sent, tool, JsonSerializer.Serialize(arguments)));
                    Assert.Equal(sent, response.RootElement.GetProperty("id").GetInt32());
                    Assert.True(McpTestSupport.IsError(response) == (errorCode is not null), $"{tool}: {McpTestSupport.Structured(response)}");
                    if (errorCode is not null)
                    {
                        Assert.Equal(errorCode, McpTestSupport.ErrorCodeOf(response));
                    }

                    return McpTestSupport.Structured(response).Clone();
                }

                using (await SendAsync(McpTestSupport.InitializeMessage))
                {
                }

                await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");

                // The proof: only a child that reads the temporary folder can return this note. Nothing below runs unless it does.
                JsonElement proof = await CallAsync("sa_get_note", new { noteId = canary.Id });
                Assert.Equal(canary.Body, proof.GetProperty("note").GetProperty("body").GetString());

                string revision = (await CallAsync("sa_create_note", new { noteId = id, body = "purity #tag" })).GetProperty("revision").GetString()!;
                await CallAsync("sa_get_note", new { noteId = id });
                string updated = (await CallAsync("sa_update_note", new { noteId = id, expectedRevision = revision, body = "purity updated" })).GetProperty("revision").GetString()!;
                await CallAsync("sa_create_note", new { noteId = id, body = "purity #tag" }, "CONFLICT");
                await CallAsync("sa_update_note", new { noteId = id, expectedRevision = revision, body = "stale" }, "CONFLICT");
                await CallAsync("sa_update_note", new { noteId = canary.Id, expectedRevision = "r", body = "y" }, "FORBIDDEN_OPERATION");
                await CallAsync("sa_create_note", new { body = "x", catalystDate = "..\\..\\Windows" }, "INVALID_ARGUMENT");
                await CallAsync("sa_get_note", new { noteId = "../x" }, "INVALID_ARGUMENT");
                using (JsonDocument broken = await SendAsync("{not json"))
                {
                    Assert.Equal(-32700, broken.RootElement.GetProperty("error").GetProperty("code").GetInt32());
                }

                await CallAsync("sa_delete_note", new { noteId = id, expectedRevision = updated });
                await CallAsync("sa_get_note", new { noteId = id }, "NOTE_NOT_FOUND");

                process.StandardInput.Close();
                Assert.True(process.WaitForExit((int)SessionTimeout.TotalMilliseconds), "the server must exit when stdin closes");
                Assert.Equal(0, process.ExitCode);
                Assert.Null(await process.StandardOutput.ReadLineAsync(cancellation.Token));
                Assert.Contains("Started", await McpServerHostTests.ErrorOutputAsync(process).WaitAsync(cancellation.Token));
                Assert.DoesNotContain(lines, line => line.Contains("Started", StringComparison.Ordinal));

                Assert.True((await notes.GetByIdAsync(id))!.IsDeleted); // the writes went to the temporary database
                Assert.Equal(canary.Body, (await notes.GetByIdAsync(canary.Id))!.Body);
            }
            finally
            {
                Stop(process);
            }
        }
        finally
        {
            Directory.Delete(dataRoot, recursive: true);
        }
    }

    /// <summary>
    /// The portfolio write tools mutate only the temporary data root's Portfolios/portfolio.lock/PortfolioBackups, answering one clean JSON line per request.
    /// </summary>
    [Fact]
    public async Task ChildProcess_ThePortfolioToolsAnswerWithOneCleanJsonLine_AndWriteTheTemporaryPortfoliosOnly()
    {
        string dataRoot = TestDataIsolationBootstrap.NewTempDirectory("McpPortfolioPurityData");
        Directory.CreateDirectory(dataRoot);
        try
        {
            var canary = new StockAnalyzer.Core.Models.Portfolio.Transaction(
                executedAt: new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
                type: StockAnalyzer.Core.Models.Portfolio.TransactionType.Deposit,
                ticker: null,
                quantity: 0m,
                pricePerUnit: 0m,
                cashAmount: 5000m,
                notes: "canary " + Guid.NewGuid(),
                price: new StockAnalyzer.Core.Models.Portfolio.Money(5000m, StockAnalyzer.Core.Models.Portfolio.CurrencyCode.USD),
                commission: new StockAnalyzer.Core.Models.Portfolio.Money(0m, StockAnalyzer.Core.Models.Portfolio.CurrencyCode.USD));

            using (var repo = new StockAnalyzer.Core.Services.UserPortfolioRepository(Path.Combine(dataRoot, "portfolio.json")))
            {
                StockAnalyzer.Core.Models.Portfolio.Portfolio rebuilt = new StockAnalyzer.Core.Services.PortfolioManager().RebuildPortfolio(
                    0m, new[] { canary }, StockAnalyzer.Core.Models.Portfolio.PortfolioAccountingDefaults.CostBasis);
                await repo.SavePortfolioAsync(rebuilt);
            }

            var id = Guid.NewGuid();
            using Process process = McpServerHostTests.StartIsolatedServer(dataRoot, McpCommandLine.EnablePortfolioWriteToken);
            try
            {
                using var cancellation = new CancellationTokenSource(SessionTimeout);
                var lines = new List<string>();
                int requestId = 0;

                async Task<JsonDocument> SendAsync(string line)
                {
                    await process.StandardInput.WriteLineAsync(line);
                    string? answer = await process.StandardOutput.ReadLineAsync(cancellation.Token);
                    Assert.NotNull(answer);
                    lines.Add(answer!);
                    return ParseCleanLine(answer!);
                }

                async Task<JsonElement> CallAsync(string tool, object arguments, string? errorCode = null)
                {
                    int sent = ++requestId;
                    using JsonDocument response = await SendAsync(McpTestSupport.CallMessage(sent, tool, JsonSerializer.Serialize(arguments)));
                    Assert.Equal(sent, response.RootElement.GetProperty("id").GetInt32());
                    Assert.True(McpTestSupport.IsError(response) == (errorCode is not null), $"{tool}: {McpTestSupport.Structured(response)}");
                    if (errorCode is not null)
                    {
                        Assert.Equal(errorCode, McpTestSupport.ErrorCodeOf(response));
                    }

                    return McpTestSupport.Structured(response).Clone();
                }

                using (await SendAsync(McpTestSupport.InitializeMessage))
                {
                }

                await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");

                JsonElement proof = await CallAsync("sa_get_portfolio_transaction", new { transactionId = canary.Id });
                Assert.False(proof.GetProperty("createdByMcp").GetBoolean());
                Assert.False(proof.GetProperty("transaction").TryGetProperty("notes", out _));

                string revision = (await CallAsync("sa_add_portfolio_transaction", new
                {
                    transactionId = id,
                    type = "Deposit",
                    executedAt = "2026-12-01T10:00:00Z",
                    currency = "USD",
                    cashAmount = 1000m,
                    notes = "purity test",
                })).GetProperty("revision").GetString()!;
                await CallAsync("sa_get_portfolio_transaction", new { transactionId = id });
                string updated = (await CallAsync("sa_update_portfolio_transaction", new
                {
                    transactionId = id,
                    expectedRevision = revision,
                    cashAmount = 1500m,
                })).GetProperty("revision").GetString()!;
                await CallAsync("sa_add_portfolio_transaction", new
                {
                    transactionId = id,
                    type = "Deposit",
                    executedAt = "2026-12-01T10:00:00Z",
                    currency = "USD",
                    cashAmount = 2000m,
                }, "CONFLICT");
                await CallAsync("sa_update_portfolio_transaction", new
                {
                    transactionId = id,
                    expectedRevision = revision,
                    cashAmount = 999m,
                }, "CONFLICT");
                await CallAsync("sa_update_portfolio_transaction", new
                {
                    transactionId = canary.Id,
                    expectedRevision = "r",
                    cashAmount = 1m,
                }, "FORBIDDEN_OPERATION");
                await CallAsync("sa_get_portfolio_transaction", new { transactionId = "../x" }, "INVALID_ARGUMENT");
                using (JsonDocument broken = await SendAsync("{not json"))
                {
                    Assert.Equal(-32700, broken.RootElement.GetProperty("error").GetProperty("code").GetInt32());
                }

                await CallAsync("sa_delete_portfolio_transaction", new { transactionId = id, expectedRevision = updated });
                await CallAsync("sa_get_portfolio_transaction", new { transactionId = id }, "TRANSACTION_NOT_FOUND");

                process.StandardInput.Close();
                Assert.True(process.WaitForExit((int)SessionTimeout.TotalMilliseconds), "the server must exit when stdin closes");
                Assert.Equal(0, process.ExitCode);
                Assert.Null(await process.StandardOutput.ReadLineAsync(cancellation.Token));
                Assert.Contains("Started", await McpServerHostTests.ErrorOutputAsync(process).WaitAsync(cancellation.Token));
                Assert.DoesNotContain(lines, line => line.Contains("Started", StringComparison.Ordinal));

                using var verifyRepo = new StockAnalyzer.Core.Services.UserPortfolioRepository(Path.Combine(dataRoot, "portfolio.json"));
                StockAnalyzer.Core.Models.Portfolio.Portfolio reloaded = await verifyRepo.LoadPortfolioAsync();
                Assert.Single(reloaded.History);
                Assert.Equal(canary.Id, reloaded.History[0].Id);
                Assert.Equal(5000m, reloaded.History[0].CashAmount);
            }
            finally
            {
                Stop(process);
            }
        }
        finally
        {
            Directory.Delete(dataRoot, recursive: true);
        }
    }

    /// <summary>One line of stdout: a single JSON-RPC answer, nothing else.</summary>
    private static JsonDocument ParseCleanLine(string line)
    {
        Assert.DoesNotContain('\r', line);
        JsonDocument document = JsonDocument.Parse(line);
        JsonElement root = document.RootElement;
        Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
        Assert.True(root.TryGetProperty("result", out _) ^ root.TryGetProperty("error", out _), "exactly one of result and error: " + line);
        return document;
    }

    [Fact]
    public async Task ChildProcess_TheChartExportToolAnswersWithOneCleanJsonLine_AndKeepsStdoutPure()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create();
        using Process process = McpServerHostTests.StartIsolatedServer(
            fixture.Root, McpCommandLine.DataDirToken, fixture.Root, McpCommandLine.EnableChartExportToken);
        try
        {
            using var cancellation = new CancellationTokenSource(SessionTimeout);
            await process.StandardInput.WriteLineAsync(McpTestSupport.InitializeMessage);
            string? initLine = await process.StandardOutput.ReadLineAsync(cancellation.Token);
            Assert.NotNull(initLine);
            using (ParseCleanLine(initLine!)) { }

            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await process.StandardInput.WriteLineAsync(McpTestSupport.CallMessage(2, "sa_export_chart_images", """{"symbols":["NOSUCH"],"timeFrames":["D1"],"style":"AiRecognitionV1"}"""));
            string? exportLine = await process.StandardOutput.ReadLineAsync(cancellation.Token);
            Assert.NotNull(exportLine);
            using (JsonDocument response = ParseCleanLine(exportLine!))
            {
                JsonElement result = response.RootElement.GetProperty("result");
                Assert.False(result.GetProperty("isError").GetBoolean(), exportLine);
                JsonElement body = result.GetProperty("structuredContent");
                Assert.Equal(1, body.GetProperty("failed").GetInt32());
                JsonElement failure = Assert.Single(body.GetProperty("failures").EnumerateArray());
                Assert.Equal("NOSUCH", failure.GetProperty("symbol").GetString());
                Assert.Equal("SYMBOL_NOT_FOUND", failure.GetProperty("code").GetString());
            }

            process.StandardInput.Close();
            Assert.True(process.WaitForExit((int)SessionTimeout.TotalMilliseconds), "the server must exit when stdin closes");
            Assert.Equal(0, process.ExitCode);
            Assert.Null(await process.StandardOutput.ReadLineAsync(cancellation.Token));
        }
        finally
        {
            Stop(process);
        }
    }

    /// <summary>Ends the child and waits, so that it holds no file of its data folder any more.</summary>
    private static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }

        process.WaitForExit();
    }
}

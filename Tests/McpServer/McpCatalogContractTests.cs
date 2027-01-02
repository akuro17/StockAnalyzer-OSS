using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Common;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>MPD01 catalog-only contract matrix. Real handlers/registry; no market calculation substitutes.</summary>
public sealed class McpCatalogContractTests(Xunit.Abstractions.ITestOutputHelper measurements)
{
    private static string ProjectSingleNotePreviewCatalog(string wire)
    {
        var copy = JsonNode.Parse(wire)!;
        foreach (var tool in copy["result"]!["tools"]!.AsArray().Where(t =>
            t!["name"]!.GetValue<string>() is "sa_create_note" or "sa_update_note" or "sa_delete_note"))
        {
            var schema = tool!["inputSchema"]!;
            var props = schema["properties"]!.AsObject();
            Assert.Equal("""{"type":"boolean","description":"True previews without writing; omitted/null/false applies."}""", props["dryRun"]!.ToJsonString());
            Assert.DoesNotContain("dryRun", schema["required"]!.AsArray().Select(k => k!.GetValue<string>()));
            Assert.True(props.Remove("dryRun")); // This copy is for the historical digest and budgets only.
        }
        return copy.ToJsonString();
    }

    // Original MPD01 projection plus approved CMT03-CMT05 and CMT19 comparisonSeries changes.
    // SyncMcpNotes v1.0.2 adds the existing Portfolio input and approved SMN03/SMN06 schemas.
    // The search snapshot adds only the approved Notes-enabled index order.
    private const string ExpectedSemanticDigest = "F666C3F78BDBE67B97CBCEFD63A6330431790AA733F3657C178DB3146ACEA769";
    private const string ExpectedSearchDigest = "08978AD90A40EBF68406EE104141C914165041C76A6DE8492DE7ED3DE1B701D0";
    private const string ExpectedScopedSearchDigest = "E547930E6BEFA553069BACE0ABD7BC3CC4FE65F56F57F2FD0A912744C3536138";
    private static readonly string[] Profiles = ["all", "core", "technical", "technical-extended", "screener", "backtest", "portfolio", "ml", "pair-trading", "core,technical"];
    private const string ListRequest = """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""";
    private static string Sha(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [Fact]
    public async Task AllCatalogAxesPreserveContractsAndSearchAndSameParsedSchema()
    {
        string temp = Path.Combine(Path.GetTempPath(), "mpd-contract-" + Guid.NewGuid().ToString("N"));
        var cases = new List<(int Mask, string Profile, McpResponseFormat Format, bool Compact, bool Custom, string Protocol)>();
        foreach (int mask in new[] { 0, 31 })
        {
            foreach (string profile in Profiles) cases.Add((mask, profile, McpResponseFormat.Dual, false, false, "2025-11-25"));
            cases.Add((mask, "all", McpResponseFormat.TextOnly, false, false, "2025-11-25"));
            cases.Add((mask, "all", McpResponseFormat.Dual, true, false, "2025-11-25"));
            cases.Add((mask, "all", McpResponseFormat.Dual, false, true, "2025-11-25"));
            cases.Add((mask, "all", McpResponseFormat.Dual, false, false, "2025-06-18"));
        }
        cases.Add((1, "all", McpResponseFormat.Dual, false, false, "2025-11-25"));
        var records = new JsonArray();
        var unrestrictedLeanBytes = new Dictionary<string, int>(StringComparer.Ordinal);
        var semantic = new StringBuilder();
        var search = new JsonObject();
        var scopedSearch = new JsonObject();
        foreach (var c in cases)
        {
            string key = $"{c.Mask}:{c.Profile}:{c.Format}:{c.Compact}:{c.Custom}:{c.Protocol}";
            var config = c.Custom
                ? McpTestSupport.EmptyDataConfiguration(temp, ("MaxCandlesPerRequest", 15000), ("DefaultCandleCount", 300), ("MaxReturnedTickers", 700))
                : McpTestSupport.EmptyDataConfiguration(temp);
            McpServerRuntime Create(bool lean) => McpServerComposition.Create(config, new LogSink(TextWriter.Null),
                enableExecution: (c.Mask & 1) != 0, enableDiscussion: (c.Mask & 2) != 0,
                enableNotesWrite: (c.Mask & 4) != 0, enablePortfolioWrite: (c.Mask & 8) != 0,
                enableChartExport: (c.Mask & 16) != 0, toolsets: c.Profile.Split(','), responseFormat: c.Format,
                compactDefaults: c.Compact, progressiveDiscovery: lean,
                notesDirectory: Path.Combine(temp, "Notes"), portfoliosDirectory: Path.Combine(temp, "Portfolios"),
                chartExportsDirectory: Path.Combine(temp, "Exports"));
            using var full = Create(false);
            using var lean = Create(true);
            string init = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = c.Protocol, capabilities = new { }, clientInfo = new { name = "MPD01-contract", version = "1" } } });
            await full.Dispatcher.DispatchAsync(init, CancellationToken.None);
            await lean.Dispatcher.DispatchAsync(init, CancellationToken.None);
            string f = (await full.Dispatcher.DispatchAsync(ListRequest, CancellationToken.None))!;
            string l = (await lean.Dispatcher.DispatchAsync(ListRequest, CancellationToken.None))!;
            bool expectRender = c.Profile.Split(',').Any(profile => profile is "all" or "technical");
            string legacyWire = ProjectLegacyChartCatalog(ProjectLegacyRebalanceCatalog(ProjectComparisonCatalog(ProjectAnalysisCatalog(ProjectSingleNotePreviewCatalog(f), c.Format == McpResponseFormat.Dual))), expectRender, expectExport: (c.Mask & 16) != 0);
            using JsonDocument rawDirect = JsonDocument.Parse(f);
            var fd = JsonNode.Parse(f)!; var ld = JsonNode.Parse(l)!;
            JsonArray ft = fd["result"]!["tools"]!.AsArray(); JsonArray lt = ld["result"]!["tools"]!.AsArray();
            Assert.Equal(full.Tools.CallableTools.Select(t => t.Tool.Name), lean.Tools.CallableTools.Where(t => t.Tool is not InvokeToolProxyTool and not SearchToolsTool).Select(t => t.Tool.Name));
            Assert.Equal(full.Tools.CallableTools.Any(t => !t.Tool.IsReadOnly) ? 3 : 2, lt.Count);
            int fullBytes = Encoding.UTF8.GetByteCount(f);
            int leanBytes = Encoding.UTF8.GetByteCount(l);
            McpTestSupport.AssertDirectCatalogWithinBudget(f, rawDirect.RootElement.GetProperty("result").GetProperty("tools"), key);
            Assert.True(leanBytes < McpTestSupport.ProgressiveToolsListByteBudget, $"{key}: leanBytes {leanBytes} >= {McpTestSupport.ProgressiveToolsListByteBudget}");
            measurements.WriteLine($"Top7D profile={key} N={ft.Count} direct={fullBytes} progressive={leanBytes} desc={ft.Sum(t => Encoding.UTF8.GetByteCount(t!["description"]!.GetValue<string>()))} maxTool={ft.Max(t => Encoding.UTF8.GetByteCount(t!.ToJsonString()))} maxDesc={ft.Max(t => Encoding.UTF8.GetByteCount(t!["description"]!.GetValue<string>()))}");
            string groupKey = $"{c.Mask}:{c.Format}:{c.Compact}:{c.Custom}:{c.Protocol}";
            if (c.Profile == "all")
            {
                Assert.True(leanBytes * 10 <= fullBytes, $"{key}: {leanBytes} * 10 > {fullBytes}");
                unrestrictedLeanBytes[groupKey] = leanBytes;
            }
            else
            {
                // Q2-A revised: narrow --toolset subsets are verified for profile-independence, <4000 B ceiling, and non-expansion.
                Assert.Equal(unrestrictedLeanBytes[groupKey], leanBytes);
                Assert.True(leanBytes <= fullBytes, $"{key}: leanBytes {leanBytes} > fullBytes {fullBytes}");
            }
            foreach (RegisteredTool registered in lean.Tools.CallableTools.Where(t => t.Tool is not InvokeToolProxyTool and not SearchToolsTool))
            {
                Assert.True(full.Tools.TryGetCallable(registered.Tool.Name, out RegisteredTool direct));
                Assert.Equal(direct.Schema.GetRawText(), registered.Schema.GetRawText());
                Assert.Equal(direct.OutputSchema?.GetRawText(), registered.OutputSchema?.GetRawText());
                using JsonDocument args = JsonDocument.Parse(JsonSerializer.Serialize(new { toolNames = new[] { registered.Tool.Name }, includeSchema = true }));
                IMcpTool finder = lean.Tools.Tools.Single(t => t.Tool is SearchToolsTool).Tool;
                using JsonDocument found = JsonDocument.Parse(await finder.InvokeAsync(args.RootElement, CancellationToken.None));
                JsonElement item = found.RootElement.GetProperty("tools")[0];
                Assert.Equal(registered.Schema.GetRawText(), item.GetProperty("inputSchema").GetRawText());
                if (registered.Tool.Name is "sa_render_chart_image" or "sa_export_chart_images")
                {
                    JsonElement listed = rawDirect.RootElement.GetProperty("result").GetProperty("tools")
                        .EnumerateArray().Single(t => t.GetProperty("name").GetString() == registered.Tool.Name);
                    await AssertChartInputsAsync(full, listed, item.GetProperty("inputSchema"), c.Compact);
                }
                Assert.Equal($"stockanalyzer://docs/tools/{registered.Tool.Name}", item.GetProperty("docUri").GetString());
            }
            if ((c.Mask is 0 or 31) && c.Format == McpResponseFormat.Dual && !c.Compact && !c.Custom && c.Protocol == "2025-11-25")
            {
                IMcpTool finder = lean.Tools.Tools.Single(t => t.Tool is SearchToolsTool).Tool;
                foreach (string query in new[] { "confirmation", "speaking", "historical" })
                foreach (bool includeSchema in new[] { false, true })
                {
                    using var args = JsonDocument.Parse(JsonSerializer.Serialize(new { query, includeSchema, limit = SearchToolsTool.MaxSchemaResults }));
                    using var result = JsonDocument.Parse(await finder.InvokeAsync(args.RootElement, CancellationToken.None));
                    Assert.False(result.RootElement.GetProperty("hasMore").GetBoolean());
                    var names = new JsonArray();
                    foreach (JsonElement t in result.RootElement.GetProperty("tools").EnumerateArray())
                    {
                        Assert.Equal(includeSchema, t.TryGetProperty("inputSchema", out _));
                        names.Add(t.GetProperty("name").GetString());
                    }
                    scopedSearch[$"{c.Mask}:{c.Profile}:{includeSchema}:{query}"] = names;
                }
            }
            // The domain can enforce a narrower set than a shared validation enum: retain the help on the wire.
            string[] constrainedTools = ["sa_analyze_cycles", "sa_analyze_market_structure", "sa_calculate_cross_asset_stats",
                "sa_calculate_market_breadth", "sa_calculate_volume_profile", "sa_detect_candle_patterns", "sa_find_support_resistance",
                "sa_get_seasonality", "sa_render_chart_image", "sa_build_template"];
            foreach (JsonNode t in ft.Select(t => t!))
            {
                string name = t["name"]!.GetValue<string>();
                JsonNode properties = t["inputSchema"]!["properties"]!;
                if (constrainedTools.Contains(name, StringComparer.Ordinal))
                {
                    string timeframe = properties["timeFrame"]!["description"]!.GetValue<string>();
                    Assert.Contains("D1", timeframe); Assert.Contains("W1", timeframe); Assert.Contains("MN1", timeframe);
                    if (name is not "sa_build_template") Assert.Contains("only", timeframe);
                }
                if (name == "sa_detect_chart_patterns")
                {
                    JsonNode maxWindow = properties["dtwMaxWindow"]!;
                    Assert.Equal($"DTW max bars: dtwMinWindow to {maxWindow["maximum"]!.GetValue<int>()}.", maxWindow["description"]!.GetValue<string>());
                }
            }
            // The existing semantic projection is unchanged, and receives the exact legacy comparison copy.
            JsonNode legacySemantic = JsonNode.Parse(legacyWire)!;
            // Pin the opt-in alignment schema separately; the historical semantic digest covers everything else.
            JsonNode? capabilities = legacySemantic["result"]!["tools"]!.AsArray()
                .SingleOrDefault(t => t!["name"]!.GetValue<string>() == "sa_get_capabilities");
            if (capabilities?["outputSchema"]?["properties"] is JsonObject capabilityProperties)
            {
                Assert.Equal("""{"type":"object","properties":{"maxGapBars":{"type":"integer","minimum":1,"maximum":10000}},"required":["maxGapBars"],"additionalProperties":false}""", capabilityProperties["crossTickerAlignment"]!.ToJsonString());
                Assert.True(capabilityProperties.Remove("crossTickerAlignment"));
            }
            // Description projection traverses only JSON Schema positions, never user data named description.
            foreach (JsonNode entry in legacySemantic["result"]!["tools"]!.AsArray().Select(t => t!))
            {
                entry.AsObject().Remove("description");
                entry["inputSchema"] = StripSchema(entry["inputSchema"]!);
                if (entry["outputSchema"] is not null) entry["outputSchema"] = StripSchema(entry["outputSchema"]!);
            }
            string digest = Sha(legacySemantic.ToJsonString());semantic.Append(key).Append(':').Append(digest).Append('\n');
            int descriptions = JsonNode.Parse(f)!["result"]!["tools"]!.AsArray().Sum(t => Encoding.UTF8.GetByteCount(t!["description"]!.GetValue<string>()));
            JsonNode legacy = JsonNode.Parse(legacyWire)!;
            JsonNode? capability = legacy["result"]!["tools"]!.AsArray().FirstOrDefault(t => t!["name"]!.GetValue<string>() == "sa_get_capabilities");
            if (capability is not null)
            {
                capability["inputSchema"]!["properties"]!.AsObject().Remove("includeExecutionContracts");
                if (capability["outputSchema"]?["properties"] is JsonObject properties) properties.Remove("executionContracts");
            }
            records.Add(new JsonObject { ["key"] = key, ["fullBytes"] = Encoding.UTF8.GetByteCount(f), ["leanBytes"] = Encoding.UTF8.GetByteCount(l), ["descriptions"] = descriptions, ["legacyWireBytes"] = Encoding.UTF8.GetByteCount(legacyWire), ["semantic"] = digest, ["full"] = f, ["lean"] = l, ["legacyProjection"] = legacy.ToJsonString() });
            Assert.Equal(l, await lean.Dispatcher.DispatchAsync(ListRequest, CancellationToken.None));
            if (c.Mask == 31 && c.Profile == "all" && c.Format == McpResponseFormat.Dual && !c.Compact && !c.Custom && c.Protocol == "2025-11-25")
            {
                IMcpTool finder = lean.Tools.Tools.Single(t => t.Tool is SearchToolsTool).Tool;
                var queries = McpToolSearchAliases.ByToolName.Values.SelectMany(x => x)
                    .Concat(full.Tools.Tools.Select(t => t.Tool.Name))
                    .Concat(new[] { "local", "relations", "symbol", "read-only", "backtest", "Sankey", "export", "RL", "roundRobin", "floor", "participant", "untrusted", "interpretation", "replay", "transaction", "legacy", "metadata", "read", "create", "returns", "analysis" })
                    .Distinct(StringComparer.Ordinal).OrderBy(q => q, StringComparer.Ordinal);
                foreach (string query in queries)
                {
                    var names = new JsonArray();
                    for (int offset = 0; ; offset += SearchToolsTool.MaxSummaryResults)
                    {
                        using var args = JsonDocument.Parse(JsonSerializer.Serialize(new { query, includeSchema = false, limit = SearchToolsTool.MaxSummaryResults, offset }));
                        using var result = JsonDocument.Parse(await finder.InvokeAsync(args.RootElement, CancellationToken.None));
                        foreach (JsonElement t in result.RootElement.GetProperty("tools").EnumerateArray()) { Assert.False(t.TryGetProperty("inputSchema", out _)); names.Add(t.GetProperty("name").GetString()); }
                        if (!result.RootElement.GetProperty("hasMore").GetBoolean()) break;
                    }
                    search[query] = names;
                }
            }
        }
        string semanticDigest = Sha(semantic.ToString()); string searchDigest = Sha(search.ToJsonString());
        string? output = Environment.GetEnvironmentVariable("MPD_MATRIX_OUTPUT");
        if (!string.IsNullOrEmpty(output))
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "matrix.json"), records.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default) { WriteIndented = true }));
            File.WriteAllText(Path.Combine(output, "scoped-search.json"), scopedSearch.ToJsonString());
            File.WriteAllText(Path.Combine(output, "search.json"), search.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default) { WriteIndented = true }));
            File.WriteAllText(Path.Combine(output, "identity.json"), JsonSerializer.Serialize(new { semanticDigest, searchDigest, runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, mcp = typeof(McpServerComposition).Assembly.Location, mvid = typeof(McpServerComposition).Module.ModuleVersionId }));
        }
        Assert.Equal(ExpectedSemanticDigest, semanticDigest);
        Assert.Equal(398, search.Count);
        Assert.Equal(ExpectedSearchDigest, LegacySearchDigest(search));
        Assert.Equal(120, scopedSearch.Count);
        Assert.Equal(ExpectedScopedSearchDigest, Sha(scopedSearch.ToJsonString()));
    }


    // Verify the two explicit direct-discovery exceptions against the full lookup, including actual
    // property order and exact operational explanations in the packaged, callable documentation.
    internal static async Task AssertChartInputsAsync(McpServerRuntime runtime, JsonElement listed, JsonElement registered, bool compact)
    {
        string name = listed.GetProperty("name").GetString()!;
        string uri = $"stockanalyzer://docs/tools/{name}";
        Assert.EndsWith("Docs: " + uri, listed.GetProperty("description").GetString()!);
        string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 140, method = "resources/read", @params = new { uri } });
        using var resource = JsonDocument.Parse((await runtime.Dispatcher.DispatchAsync(request, CancellationToken.None))!);
        JsonElement content = resource.RootElement.GetProperty("result").GetProperty("contents")[0];
        Assert.Equal(uri, content.GetProperty("uri").GetString());
        string documentation = content.GetProperty("text").GetString()!;
        Assert.Contains("## Extended discovery notes", documentation);
        JsonNode expected = JsonNode.Parse(registered.GetRawText())!;
        // Refuse silent changes to whitespace, escapes, number lexemes or ordering by the test serializer.
        Assert.Equal(registered.GetRawText(), expected.ToJsonString());
        JsonNode fields = expected["properties"]!;
        if (name == "sa_render_chart_image")
        {
            Assert.Equal("Draw oscillator histogram bars. Default false.", fields["includeHistogram"]!["description"]!.GetValue<string>());
            Assert.Equal("Draw saved user chart drawings. Default false.", fields["includeSavedDrawings"]!["description"]!.GetValue<string>());
            Assert.Equal($"Include bars coordinate array. Default {(compact ? "false" : "true")}.", fields["includeBarCoordinates"]!["description"]!.GetValue<string>());
            int limit = fields["lookbackBars"]!["maximum"]!.GetValue<int>();
            Assert.Equal($"Stored bars loaded for indicator calculations (max {limit}).", fields["lookbackBars"]!["description"]!.GetValue<string>());
            Assert.Equal("Accept unregistered symbols with stored daily bars. Default false.", fields["allowUnregistered"]!["description"]!.GetValue<string>());
        }
        Assert.True(fields["horizontalLines"]!.AsObject().Remove("description"));
        if (fields["bars"] is JsonObject barsField)
        {
            Assert.True(barsField.Remove("description"));
        }
        foreach (var (field, legacyDescription) in ComparisonDescriptions(name))
        {
            Assert.Equal(legacyDescription, fields[field]!["description"]!.GetValue<string>());
            string pointer = $"/inputSchema/properties/{field}/description";
            Assert.Single(documentation.Split('\n').Where(line => line.Contains($"`{pointer}`", StringComparison.Ordinal)));
            Assert.Contains($"`{pointer}`: {legacyDescription}", documentation, StringComparison.Ordinal);
            Assert.True(fields[field]!.AsObject().Remove("description"));
        }
        string[] indicator = ["id", "type", "parameters", "priceSource", "sourceIndicatorId", "sourceOutputSeriesName",
            "dynamicPeriodIndicatorId", "dynamicPeriodOutputSeriesName", "color", "seriesColors"];
        (string Parent, bool Array, string[] Children)[] allow =
        [
            ("baseline", false, ["mode", "value", "aboveColor", "belowColor", "lineColor", "lineStyle", "fillAlpha", "showLine"]),
            ("minimal", false, ["includePriceAxis", "includeTimeAxis", "includeLegend", "includeGrid", "paddingPx"]),
            ("overlays", true, indicator), ("oscillators", true, indicator)
        ];
        foreach (var (parent, array, children) in allow)
        {
            JsonNode members = (array ? fields[parent]!["items"] : fields[parent])!["properties"]!;
            foreach (string child in children)
            {
                var schema = members[child]!.AsObject();
                string description = schema["description"]!.GetValue<string>();
                string pointer = $"/inputSchema/properties/{parent}/{(array ? "items/" : "")}properties/{child}/description";
                Assert.Contains($"`{pointer}`: {description}", documentation);
                Assert.True(schema.Remove("description"));
            }
        }
        fields["baseline"]!["description"] = "Hex colors (equality: above); Value mode: abs(value) at most 1e15; fillAlpha: CloseArea; showLine default true.";
        fields["overlays"]!["description"] = fields["overlays"]!["description"]!.GetValue<string>() +
            " Both: unique id; types via sa_get_capabilities; named params; indicator-default price; colors #RRGGBB/#AARRGGBB.";
        Assert.Equal(expected.ToJsonString(), listed.GetProperty("inputSchema").GetRawText());
    }

    // Historical projected caps, plus only the attributed UTF-8 schema deltas:
    // existing Portfolio +176 B, capabilities v2 +3,083 B, and Notes +108 B when mask includes bit 4.
    // Subtract only the reviewed direct-input annotation deltas: renderer 1,545 B; exporter 1,593 B when present.
    // The legacy projections above are independent of the current raw proportional and per-tool budgets below.
    [Theory]
    [InlineData(0, 141722, 17202, 64)]
    [InlineData(1, 149956, 19405, 73)]
    [InlineData(2, 151878, 20066, 73)]
    [InlineData(3, 160112, 22269, 82)]
    [InlineData(4, 148583, 18579, 72)]
    [InlineData(5, 156817, 20782, 81)]
    [InlineData(6, 158739, 21443, 81)]
    [InlineData(7, 166973, 23646, 90)]
    [InlineData(8, 147377, 18574, 68)]
    [InlineData(9, 155611, 20777, 77)]
    [InlineData(10, 157533, 21438, 77)]
    [InlineData(11, 165767, 23641, 86)]
    [InlineData(12, 154238, 19951, 76)]
    [InlineData(13, 162472, 22154, 85)]
    [InlineData(14, 164394, 22815, 85)]
    [InlineData(15, 172628, 25018, 94)]
    [InlineData(16, 148101, 17350, 65)]
    [InlineData(17, 156335, 19553, 74)]
    [InlineData(18, 158257, 20214, 74)]
    [InlineData(19, 166491, 22417, 83)]
    [InlineData(20, 154962, 18727, 73)]
    [InlineData(21, 163196, 20930, 82)]
    [InlineData(22, 165118, 21591, 82)]
    [InlineData(23, 173352, 23794, 91)]
    [InlineData(24, 153756, 18722, 69)]
    [InlineData(25, 161990, 20925, 78)]
    [InlineData(26, 163912, 21586, 78)]
    [InlineData(27, 172146, 23789, 87)]
    [InlineData(28, 160617, 20099, 77)]
    [InlineData(29, 168851, 22302, 86)]
    [InlineData(30, 170773, 22963, 86)]
    [InlineData(31, 179007, 25166, 95)]
    public async Task EveryOptInSignatureKeepsMeasuredCatalogBudget(int mask, int fullBytes, int descriptionBytes, int count)
    {
        string temp = Path.Combine(Path.GetTempPath(), "mpd-budget-" + Guid.NewGuid().ToString("N"));
        var config = McpTestSupport.EmptyDataConfiguration(temp);
        foreach (bool leanMode in new[] { true, false })
        {
            using var runtime = McpServerComposition.Create(config, new LogSink(TextWriter.Null),
                enableExecution: (mask & 1) != 0, enableDiscussion: (mask & 2) != 0,
                enableNotesWrite: (mask & 4) != 0, enablePortfolioWrite: (mask & 8) != 0,
                enableChartExport: (mask & 16) != 0, progressiveDiscovery: leanMode,
                notesDirectory: Path.Combine(temp, "Notes"), portfoliosDirectory: Path.Combine(temp, "Portfolios"),
                chartExportsDirectory: Path.Combine(temp, "Exports"));
            await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
            string response = (await runtime.Dispatcher.DispatchAsync(ListRequest, CancellationToken.None))!;
            using var doc = JsonDocument.Parse(response);
            var tools = doc.RootElement.GetProperty("result").GetProperty("tools");
            int bytes = Encoding.UTF8.GetByteCount(response);
            int descriptions = tools.EnumerateArray().Sum(t => Encoding.UTF8.GetByteCount(t.GetProperty("description").GetString()!));
            measurements.WriteLine($"Top7D mask={mask} progressive={leanMode} N={tools.GetArrayLength()} bytes={bytes} desc={descriptions} maxTool={tools.EnumerateArray().Max(t => Encoding.UTF8.GetByteCount(t.GetRawText()))} maxDesc={tools.EnumerateArray().Max(t => Encoding.UTF8.GetByteCount(t.GetProperty("description").GetString()!))}");
            if (leanMode)
            {
                Assert.Equal(mask == 0 ? 2 : 3, tools.GetArrayLength());
                Assert.True(bytes * 10 <= fullBytes, $"mask {mask}: lean {bytes} * 10 > full {fullBytes}");
                Assert.True(bytes < McpTestSupport.ProgressiveToolsListByteBudget, $"mask {mask}: lean {bytes} >= {McpTestSupport.ProgressiveToolsListByteBudget}");
                if (Environment.GetEnvironmentVariable("MPD_MATRIX_OUTPUT") is { Length: > 0 } output)
                {
                    await AtomicFileWriter.WriteAllBytesAsync(Path.Combine(output, $"mask-{mask:D2}-lean-counts.json"),
                        JsonSerializer.SerializeToUtf8Bytes(new { mask, count = tools.GetArrayLength(), bytes, descriptions }));
                }
            }
            else
            {
                Assert.Equal(count, tools.GetArrayLength());
                string legacy = ProjectLegacyChartCatalog(ProjectLegacyRebalanceCatalog(ProjectComparisonCatalog(ProjectAnalysisCatalog(ProjectSingleNotePreviewCatalog(response), expectOutput: true))), expectRender: true, expectExport: (mask & 16) != 0);
                int legacyBytes = Encoding.UTF8.GetByteCount(legacy);
                using JsonDocument legacyDocument = JsonDocument.Parse(legacy);
                JsonElement legacyTools = legacyDocument.RootElement.GetProperty("result").GetProperty("tools");
                Assert.Equal(count, legacyTools.GetArrayLength());
                int legacyDescriptions = legacyTools.EnumerateArray()
                    .Sum(t => Encoding.UTF8.GetByteCount(t.GetProperty("description").GetString()!));
                Assert.Equal(legacyDescriptions + Encoding.UTF8.GetByteCount(", Kalman"), descriptions);
                Assert.True(legacyBytes <= fullBytes, $"mask {mask} legacy: {legacyBytes} > {fullBytes}");
                Assert.True(legacyDescriptions <= descriptionBytes);
                if (Environment.GetEnvironmentVariable("MPD_MATRIX_OUTPUT") is { Length: > 0 } output)
                {
                    await AtomicFileWriter.WriteAllBytesAsync(Path.Combine(output, $"mask-{mask:D2}.json"), Encoding.UTF8.GetBytes(response));
                    await AtomicFileWriter.WriteAllBytesAsync(Path.Combine(output, $"mask-{mask:D2}-counts.json"),
                        JsonSerializer.SerializeToUtf8Bytes(new { mask, count, legacyBytes, fullBytes, legacyDescriptions, descriptionBytes }));
                }
                McpTestSupport.AssertDirectCatalogWithinBudget(response, tools, $"mask {mask} raw");
            }
        }
    }

    [Fact]
    public void ScaledCatalogWireBudget_RejectsAtAndAboveExactUtf8Boundary()
    {
        const int count = 26;
        var jsonOptions = new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
                System.Text.Unicode.UnicodeRanges.BasicLatin, System.Text.Unicode.UnicodeRanges.Latin1Supplement),
        };
        string Payload(int padding) => JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            result = new
            {
                tools = Enumerable.Range(0, count).Select(i => new
                {
                    name = FormattableString.Invariant($"sa_boundary_{i}"),
                    description = "\u00e9",
                    inputSchema = new { type = "object", title = new string('x', padding / count + (i < padding % count ? 1 : 0)) },
                }),
            },
        }, jsonOptions);

        int unpaddedBytes = Encoding.UTF8.GetByteCount(Payload(0));
        foreach (int expectedBytes in new[] { 65_511, 65_512, 65_513 })
        {
            string wire = Payload(expectedBytes - unpaddedBytes);
            byte[] utf8 = Encoding.UTF8.GetBytes(wire);
            Assert.Equal(expectedBytes, utf8.Length);
            Assert.True(wire.Length < utf8.Length);
            using JsonDocument document = JsonDocument.Parse(utf8);
            Assert.Equal(2, document.RootElement.GetProperty("id").GetInt32());
            JsonElement tools = document.RootElement.GetProperty("result").GetProperty("tools");
            Assert.Equal(count, tools.GetArrayLength());
            int totalDescriptionBytes = 0;
            foreach (JsonElement tool in tools.EnumerateArray())
            {
                int descriptionBytes = Encoding.UTF8.GetByteCount(tool.GetProperty("description").GetString()!);
                Assert.InRange(Encoding.UTF8.GetByteCount(tool.GetRawText()), 1, 9_000);
                Assert.InRange(descriptionBytes, 1, 768);
                totalDescriptionBytes += descriptionBytes;
            }

            Assert.True(totalDescriptionBytes < Math.Max(4_500, 285 * count));
            if (expectedBytes == 65_511)
            {
                McpTestSupport.AssertDirectCatalogWithinBudget(wire, tools);
            }
            else
            {
                var error = Assert.Throws<Xunit.Sdk.TrueException>(() => McpTestSupport.AssertDirectCatalogWithinBudget(wire, tools));
                Assert.Equal($"direct tools/list (26 tools) {expectedBytes} B >= scaled limit 65512 B.", error.Message);
            }
        }
    }

    [Fact]
    public void ScaledCatalogBudgetHelper_ValidatesBoundariesAndPerToolCeilings()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => McpTestSupport.ComputeScaledWireByteBudget(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => McpTestSupport.ComputeScaledWireByteBudget(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => McpTestSupport.ComputeScaledDescriptionByteBudget(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => McpTestSupport.ComputeScaledDescriptionByteBudget(-1));

        // Dense small-profile floors remain intact below the N=26 wire / N=16 description crossovers
        Assert.Equal(McpTestSupport.PartialPresetToolsListByteBudget, McpTestSupport.ComputeScaledWireByteBudget(1));
        Assert.Equal(McpTestSupport.PartialPresetToolsListByteBudget, McpTestSupport.ComputeScaledWireByteBudget(6));
        Assert.Equal(McpTestSupport.PartialPresetToolsListByteBudget, McpTestSupport.ComputeScaledWireByteBudget(25));
        Assert.Equal(65_512L, McpTestSupport.ComputeScaledWireByteBudget(26));
        Assert.Equal(160_512L, McpTestSupport.ComputeScaledWireByteBudget(64));
        Assert.Equal(163_012L, McpTestSupport.ComputeScaledWireByteBudget(65));
        Assert.Equal(173_012L, McpTestSupport.ComputeScaledWireByteBudget(69));
        Assert.Equal(238_012L, McpTestSupport.ComputeScaledWireByteBudget(95));
        Assert.Equal(250_512L, McpTestSupport.ComputeScaledWireByteBudget(100));
        Assert.Equal(5_368_709_118_012L, McpTestSupport.ComputeScaledWireByteBudget(int.MaxValue));

        Assert.Equal(4_500L, McpTestSupport.ComputeScaledDescriptionByteBudget(1));
        Assert.Equal(4_500L, McpTestSupport.ComputeScaledDescriptionByteBudget(6));
        Assert.Equal(18_240L, McpTestSupport.ComputeScaledDescriptionByteBudget(64));
        Assert.Equal(27_075L, McpTestSupport.ComputeScaledDescriptionByteBudget(95));

        string bloatedDescPayload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            result = new
            {
                tools = new[]
                {
                    new { name = "sa_bloated", description = new string('a', McpTestSupport.SingleToolDescriptionByteBudget + 1) },
                },
            },
        });
        using JsonDocument bloatedDescDoc = JsonDocument.Parse(bloatedDescPayload);
        Assert.ThrowsAny<Exception>(() => McpTestSupport.AssertDirectCatalogWithinBudget(bloatedDescPayload, bloatedDescDoc.RootElement.GetProperty("result").GetProperty("tools"), "bloated desc"));

        string bloatedWirePayload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            result = new
            {
                tools = new[]
                {
                    new { name = "sa_bloated_wire", description = "ok", pad = new string('a', McpTestSupport.SingleToolWireByteBudget) },
                },
            },
        });
        using JsonDocument bloatedWireDoc = JsonDocument.Parse(bloatedWirePayload);
        Assert.ThrowsAny<Exception>(() => McpTestSupport.AssertDirectCatalogWithinBudget(bloatedWirePayload, bloatedWireDoc.RootElement.GetProperty("result").GetProperty("tools"), "bloated wire"));
    }

    [Fact]
    public void SemanticProjectionKeepsUserDescriptionPropertyAndLiteralPayloads()
    {
        var input = JsonNode.Parse("""{"description":"annotation","properties":{"description":{"type":"string","description":"field annotation","enum":["description"],"default":"description"}},"examples":[{"description":"literal"}]}""")!;
        var result = StripSchema(input);
        Assert.Null(result["description"]);
        Assert.Equal("string", result["properties"]!["description"]!["type"]!.GetValue<string>());
        Assert.Equal("description", result["properties"]!["description"]!["default"]!.GetValue<string>());
        Assert.Equal("literal", result["examples"]![0]!["description"]!.GetValue<string>());
    }

    private const string RenderToolName = "sa_render_chart_image";
    private const string ExportToolName = "sa_export_chart_images";

    private static readonly string[] TypedChartTypeNames =
    [
        "Candlestick", "HeikinAshi", "Line", "Area", "Dot", "Renko", "Kagi", "PointAndFigure",
        "ThreeLineBreak", "OHLCBar", "ReverseWatch", "RelativePerformance", "Invisible",
    ];

    private static readonly (string Name, string Type)[] TypedParameterFields =
    [
        ("sizingMode", "string"), ("size", "number"), ("percentage", "number"), ("atrPeriod", "integer"),
        ("atrMultiplier", "number"), ("roundingMode", "string"), ("fallbackMode", "string"), ("reversal", "integer"),
        ("initialColumn", "integer"), ("lineCount", "integer"), ("minimumMove", "number"), ("tolerance", "number"),
    ];

    // Only the approved T10 price and range-statistics extensions are absent from the frozen catalog.
    private const string PriceName = "sa_project_price_path";
    private const string DrawingName = "sa_calculate_drawing_values";
    private const string ModelList = "(Arima, Fft, Ssa, Hmm)";
    private const string ExtendedModelList = "(Arima, Fft, Ssa, Hmm, Kalman)";

    private static string ProjectAnalysisCatalog(string raw, bool expectOutput)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(raw);
        int Child(int start, string name) => ReadWireObject(bytes, start).Single(p => p.Name == name).ValueStart;
        int start = Child(Child(0, "result"), "tools");
        var reader = new Utf8JsonReader(bytes.AsSpan(start));
        Assert.True(reader.Read() && reader.TokenType == JsonTokenType.StartArray);
        using var dest = new MemoryStream(bytes.Length);
        int cursor = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            int from = checked(start + (int)reader.TokenStartIndex);
            reader.Skip();
            int end = checked(start + (int)reader.BytesConsumed);
            using var doc = JsonDocument.Parse(bytes.AsMemory(from, end - from));
            string name = doc.RootElement.GetProperty("name").GetString()!;
            if (name is not (PriceName or DrawingName)) continue;

            var tool = JsonNode.Parse(doc.RootElement.GetRawText())!.AsObject();
            Assert.Equal(doc.RootElement.GetRawText(), tool.ToJsonString()); // No accidental canonicalization.
            var schema = tool["inputSchema"]!;
            var props = schema["properties"]!.AsObject();
            void RemoveBlock(string before, string after, string[] added, string signature)
            {
                string[] keys = props.Select(p => p.Key).ToArray();
                Assert.Equal(new[] { before }.Concat(added).Append(after),
                    keys.SkipWhile(k => k != before).Take(added.Length + 2));
                string block = string.Join(",", added.Select(k => $"\"{k}\":{props[k]!.ToJsonString()}"));
                Assert.Equal(signature, Sha(block)); // Exact schema bytes, including nested defaults and enums.
                foreach (string key in added)
                {
                    Assert.DoesNotContain(schema["required"]!.AsArray(), r => r!.GetValue<string>() == key);
                    Assert.True(props.Remove(key));
                }
            }
            if (name == DrawingName)
            {
                RemoveBlock("points", "evaluationDates",
                    ["regimeCardSections", "pAdjustMethod", "regimeCardPeriodsPerYear", "distributionOverlayFlags",
                     "showExtendedStatistics", "trimFraction", "tailConfidence", "distributionReferenceDistribution",
                     "distributionDataMode", "distributionPriceSource"],
                    "93D525C1A5DC830A74289DD78DA936A3ED86F7B34FDE362CDDE554AA51BD0E8F");
            }
            else
            {
                RemoveBlock("ssaEmbeddingDimension", "ssaNumComponents",
                    ["ssaDetrendMode", "ssaForecastMode", "kalmanProcessNoise", "kalmanMeasurementNoise"],
                    "E23870CB260C0C62D40453797393137AC77C4E7D7697956331C7BF04032D12D9");
                string description = tool["description"]!.GetValue<string>();
                Assert.Equal(2, description.Split(ExtendedModelList, StringSplitOptions.None).Length);
                tool["description"] = description.Replace(ExtendedModelList, ModelList, StringComparison.Ordinal);
                var methods = props["method"]!["enum"]!.AsArray();
                Assert.Equal(new[] { "Arima", "Fft", "Ssa", "Hmm", "Kalman" }, methods.Select(m => m!.GetValue<string>()));
                methods.RemoveAt(methods.Count - 1);
                var embedding = props["ssaEmbeddingDimension"]!.AsObject();
                Assert.Equal("SSA L; >100 or either explicit mode selects bounded SSA.", embedding["description"]!.GetValue<string>());
                Assert.Equal(256, embedding["maximum"]!.GetValue<int>());
                embedding["description"] = "SSA lag dimension.";
                embedding["maximum"] = 100;
                var lookback = props["lookbackBars"]!;
                int max = lookback["maximum"]!.GetValue<int>();
                var expected = new JsonObject { ["type"] = "integer",
                    ["description"] = $"Default/max {max}; bounded SSA default/max {Math.Min(max, 2500)} when either mode is supplied (even default) or requested L>100.",
                    ["minimum"] = 1, ["maximum"] = max };
                Assert.Equal(expected.ToJsonString(), lookback.ToJsonString());
                props["lookbackBars"] = new JsonObject { ["type"] = "integer", ["description"] = "Stored bars loaded up to endDate.",
                    ["default"] = max, ["minimum"] = 1, ["maximum"] = max };
                Assert.Equal(expectOutput, tool.ContainsKey("outputSchema"));
                if (expectOutput)
                {
                    Assert.Equal(new[] { "inputSchema", "outputSchema", "annotations" },
                        tool.Select(p => p.Key).SkipWhile(k => k != "inputSchema").Take(3));
                    Assert.Equal("B19ED1E59E0A8F3882766837181644BFA782AE07B1EF561932FE0CADFB4752C1",
                        Sha(tool["outputSchema"]!.ToJsonString()));
                    Assert.True(tool.Remove("outputSchema"));
                }
            }
            dest.Write(bytes.AsSpan(cursor, from - cursor));
            dest.Write(Encoding.UTF8.GetBytes(tool.ToJsonString()));
            cursor = end;
        }
        dest.Write(bytes.AsSpan(cursor));
        return Encoding.UTF8.GetString(dest.GetBuffer(), 0, checked((int)dest.Length));
    }

    // Assert the full modern answers before removing precisely the new match from each frozen search.
    private static string LegacySearchDigest(JsonObject actual)
    {
        var prior = actual.DeepClone().AsObject();
        void Match(string query, params string[] result)
        {
            var matches = prior[query]!.AsArray();
            Assert.Equal(result, matches.Select(n => n!.GetValue<string>()));
            matches.RemoveAt(matches.Count - 1);
        }
        Match("flag", "sa_detect_chart_patterns", "sa_analyze_multivariate_stat_arb", DrawingName);
        Match("kalman", "sa_calculate_indicators", PriceName);
        Match("statistics", "sa_evaluate_expressions", DrawingName);
        return Sha(prior.ToJsonString());
    }

    [Fact]
    public async Task AnalysisProjectionRejectsUnapprovedChangesAndPreservesOutsideBytes()
    {
        string temp = Path.Combine(Path.GetTempPath(), "analysis-contract-" + Guid.NewGuid().ToString("N"));
        using var runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(temp), new LogSink(TextWriter.Null));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string raw = (await runtime.Dispatcher.DispatchAsync(ListRequest, CancellationToken.None))!;
        string old = ProjectAnalysisCatalog(raw, true);
        const string version = "\"jsonrpc\":\"2.0\"";
        const string witness = version + ", \"witness\":{\"kalmanProcessNoise\":true,\"regimeCardPeriodsPerYear\":7}";
        Assert.Equal(old.Replace(version, witness), ProjectAnalysisCatalog(raw.Replace(version, witness), true));
        foreach (var (expected, mutated) in new[] {
            ("Kalman Q; default 0.01.", "Kalman Q; default 1."),
            ("periods per year.\",\"default\":252", "periods per year.\",\"default\":250"),
            ("\"terminalGainVelocity\":", "\"unapprovedMember\":"),
            ("\"symbol\",\"timeFrame\",\"method\"]", "\"symbol\",\"timeFrame\",\"method\",\"ssaForecastMode\"]") })
        {
            Assert.Contains(expected, raw);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectAnalysisCatalog(raw.Replace(expected, mutated), true));
        }
    }

    // This transforms only the test's comparison copy. Reader offsets keep all other UTF-8 bytes
    // (including escape spelling, whitespace and property order) exactly as the server sent them.
    private static string ProjectLegacyRebalanceCatalog(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        foreach (var tool in doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray())
        {
            if (tool.GetProperty("name").GetString() != "sa_run_rebalance_backtest") continue;
            var schema = tool.GetProperty("inputSchema");
            var properties = schema.GetProperty("properties");
            var mode = properties.GetProperty("rankMode");
            var details = properties.GetProperty("includeRankDetails");
            Assert.Equal("string",mode.GetProperty("type").GetString());
            Assert.Equal(new[] {"CompetitionRank","MidrankPercentile"},mode.GetProperty("enum").EnumerateArray().Select(v=>v.GetString()));
            Assert.Equal("boolean",details.GetProperty("type").GetString());
            Assert.DoesNotContain(schema.GetProperty("required").EnumerateArray(),v=>v.GetString() is "rankMode" or "includeRankDetails");
            var policy = properties.GetProperty("policy"); var policyDetails = properties.GetProperty("includePolicyDetails");
            Assert.Equal(new[] {"object", "null"},policy.GetProperty("type").EnumerateArray().Select(t=>t.GetString()));
            Assert.False(policy.GetProperty("additionalProperties").GetBoolean());
            var options = policy.GetProperty("properties");
            Assert.Equal(new[] {"KeepCash","RedistributeSelected"},options.GetProperty("shortfallMode").GetProperty("enum").EnumerateArray().Select(t=>t.GetString()));
            Assert.Equal(0,options.GetProperty("bufferRanks").GetProperty("minimum").GetInt32());
            Assert.True(options.GetProperty("bufferRanks").GetProperty("maximum").GetInt32() > 0);
            Assert.Equal("boolean",policyDetails.GetProperty("type").GetString());
            Assert.DoesNotContain(schema.GetProperty("required").EnumerateArray(), v=>v.GetString() is "policy" or "includePolicyDetails");
            // Validate and remove only these four contiguous additions in the legacy semantic projection.
            string before = tool.GetRawText();
            string added = ",\"rankMode\":" + mode.GetRawText() + ",\"includeRankDetails\":" + details.GetRawText()
                + ",\"policy\":" + policy.GetRawText() + ",\"includePolicyDetails\":" + policyDetails.GetRawText();
            Assert.Contains(added,before,StringComparison.Ordinal);
            return raw.Replace(before,before.Replace(added,string.Empty,StringComparison.Ordinal),StringComparison.Ordinal);
        }
        return raw;
    }

    private static (string Field, string Original)[] ComparisonDescriptions(string name)
    {
        var common = new List<(string Field, string Original)>
        {
            ("seriesType", "Primary series type."),
            ("normalize", "Series normalization."),
            ("yAxisScaleMode", name == RenderToolName ? "Standalone indicator Y-axis: IndicatorAuto or PriceRange." : "Indicator Y-axis: IndicatorAuto or PriceRange."),
            ("minimal", name == RenderToolName ? "Chrome visibility and outer padding options." : "Chrome/padding options."),
            ("aspectRatioPer100", name == RenderToolName ? "Aspect ratio R: Width 100 : Height R." : "Aspect ratio R (W 100 : H R)."),
            ("background", name == RenderToolName ? "Background: White, LightGray, Transparent, or #RRGGBB (UserSettings)." : "Background color (UserSettings)."),
            ("style", name == RenderToolName ? "Chart style. Default AiRecognitionV1." : "Chart style. Default UserSettings."),
            ("themeMode", name == RenderToolName ? "Theme for UserSettings. Default Current." : "UserSettings theme."),
            ("includeHeader", name == RenderToolName ? "Draw header band (UserSettings default true)." : "Draw header (UserSettings default true)."),
            ("includeVolume", name == RenderToolName ? "Draw volume panel. Default true (false for Sparkline/None)." : "Draw volume."),
            ("preset", name == RenderToolName ? "Layout preset (Sparkline; UserSettings only)." : "Layout preset (Sparkline; UserSettings)."),
            ("minBarsToRender", name == RenderToolName ? "Minimum bars for normalized series." : "Min bars when normalized."),
            ("compactVerticalPaddingPercent", name == RenderToolName ? "Compact vertical padding percent." : "Compact padding %."),
        };
        if (name == ExportToolName)
        {
            common.Add(("includeHistogram", "Draw histogram."));
            common.Add(("includeSavedDrawings", "Draw saved drawings."));
            common.Add(("exportSubdir", "Export subdir."));
            common.Add(("overwrite", "Overwrite existing PNGs."));
            common.Add(("skipUnchanged", "Skip unchanged PNGs."));
            common.Add(("exportIndicatorsSeparately", "Export standalone indicator PNGs."));
            common.Add(("fileNameSuffix", "Filename suffix (max 32 chars)."));
            common.Add(("manifestMode", "Manifest: Unique (default) or Merge."));
            common.Add(("allowUnregistered", "Allow unregistered symbols."));
        }
        return common.ToArray();
    }

    // This inverse edits exact byte spans of direct tools/list, not serialized JSON or strings with matching text.
    internal static string ProjectComparisonCatalog(string raw)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(raw);
        int Child(int start, string name) => ReadWireObject(bytes, start).Single(p => p.Name == name).ValueStart;
        int tools = Child(Child(0, "result"), "tools");
        var r = new Utf8JsonReader(bytes.AsSpan(tools)); Assert.True(r.Read()); Assert.Equal(JsonTokenType.StartArray, r.TokenType);
        var changes = new List<(int Start, int End, string Insert)>();
        var deletions = new List<(int Start, int End)>();
        void RemoveLast(int schema, string previous, string name, string value)
        {
            var members = ReadWireObject(bytes, Child(schema, "properties"));
            int i = members.FindIndex(m => m.Name == name);
            Assert.InRange(i, 1, members.Count - 1);
            Assert.Equal(previous, members[i-1].Name);
            var m = members[i];
            Assert.Equal(value, Encoding.UTF8.GetString(bytes, m.ValueStart, m.ValueEnd - m.ValueStart));
            var required = ReadWireObject(bytes, schema).Where(m => m.Name == "required").ToArray();
            if (required.Length != 0)
            {
                using var req = JsonDocument.Parse(bytes.AsMemory(required[0].ValueStart, required[0].ValueEnd - required[0].ValueStart));
                Assert.DoesNotContain(req.RootElement.EnumerateArray(), n => n.GetString() == name);
            }
            AddMemberRemoval(bytes, members[i-1], m, deletions);
        }
        while (r.Read() && r.TokenType != JsonTokenType.EndArray)
        {
            int t = checked(tools + (int)r.TokenStartIndex); Assert.Equal(JsonTokenType.StartObject, r.TokenType);
            int nameOffset = Child(t, "name");
            var nr = new Utf8JsonReader(bytes.AsSpan(nameOffset)); Assert.True(nr.Read()); string name = nr.GetString()!;
            if (name is RenderToolName or ExportToolName)
            {
                int schema = Child(t, "inputSchema"), p = Child(schema, "properties");
                Assert.Equal("savedDrawingsTargetSymbol", ReadWireObject(bytes, p)[^1].Name);
                RemoveLast(
                    schema,
                    "comparisonSeries",
                    "horizontalLines",
                    """{"type":"array","minItems":1,"items":{"type":"object","properties":{"price":{"type":"number"},"label":{"type":"string"},"lineStyle":{"type":"string","enum":["Solid","Dashed","Dotted"]},"color":{"type":"string"},"outOfRange":{"type":"string","enum":["Hide","PinToEdge","ExpandRange"]}},"required":["price"],"additionalProperties":false}}""");
                if (name == RenderToolName)
                {
                    RemoveLast(
                        schema,
                        "horizontalLines",
                        "bars",
                        """{"type":"array","minItems":1,"items":{"type":"object","properties":{"date":{"type":"string"},"open":{"type":"number"},"high":{"type":"number"},"low":{"type":"number"},"close":{"type":"number"},"volume":{"type":"number"}},"required":["date","open","high","low","close"],"additionalProperties":false}}""");
                    RemoveLast(schema, "bars", "savedDrawingsTargetSymbol", """{"type":"string"}""");
                }
                else
                {
                    RemoveLast(schema, "horizontalLines", "savedDrawingsTargetSymbol", """{"type":"string"}""");
                }
                int cmp = Child(Child(p, "comparisonSeries"), "items");
                Assert.Equal(new[]{"symbol","chartType","color","visible"}, ReadWireObject(bytes, Child(cmp,"properties")).Select(m => m.Name));
                RemoveLast(cmp, "chartType","color", """{"type":"string","pattern":"^#[0-9A-Fa-f]{6}$"}""");
                RemoveLast(cmp, "color","visible", """{"type":"boolean","default":true}""");
                foreach (string panel in new[]{"overlays","oscillators"})
                {
                    int item = Child(Child(p, panel), "items");
                    Assert.Equal("targetSymbol", ReadWireObject(bytes, Child(item, "properties"))[^1].Name);
                    RemoveLast(item, "seriesColors", "targetSymbol", """{"type":"string"}""");
                }
                foreach (var (field, text) in ComparisonDescriptions(name))
                {
                    var keys = ReadWireObject(bytes, Child(p,field));
                    bool first = field == "minimal";
                    Assert.Equal("type", keys[0].Name);
                    Assert.DoesNotContain(keys, k => k.Name == "description");
                    int at = first ? keys[0].NameStart : keys[0].ValueEnd;
                    string prop = "\"description\":" + JsonSerializer.Serialize(text);
                    changes.Add((at, at, first ? prop + "," : "," + prop));
                }
            }
            r.Skip();
        }
        changes.AddRange(deletions.Select(span => (span.Start,span.End,string.Empty)));
        using var dest = new MemoryStream(bytes.Length); int cursor = 0;
        foreach (var (start,end,insert) in changes.OrderBy(c=>c.Start))
        {
            Assert.True(cursor <= start);
            dest.Write(bytes.AsSpan(cursor,start-cursor)); if (insert.Length > 0) dest.Write(Encoding.UTF8.GetBytes(insert)); cursor=end;
        }
        dest.Write(bytes.AsSpan(cursor)); return Encoding.UTF8.GetString(dest.GetBuffer(),0,(int)dest.Length);
    }

    internal static string ProjectLegacyChartCatalog(string raw, bool expectRender, bool expectExport)
    {
        using var parsed = JsonDocument.Parse(raw);
        JsonElement rawTools = parsed.RootElement.GetProperty("result").GetProperty("tools");
        var entries = rawTools.EnumerateArray().ToArray();
        var names = entries.Select(tool => tool.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expectRender, names.Contains(RenderToolName, StringComparer.Ordinal));
        Assert.Equal(expectExport, names.Contains(ExportToolName, StringComparer.Ordinal));

        byte[] bytes = Encoding.UTF8.GetBytes(raw);
        int resultStart = ReadWireObject(bytes, 0).Single(member => member.Name == "result").ValueStart;
        int toolsStart = ReadWireObject(bytes, resultStart).Single(member => member.Name == "tools").ValueStart;
        var reader = new Utf8JsonReader(bytes.AsSpan(toolsStart));
        Assert.True(reader.Read());
        Assert.Equal(JsonTokenType.StartArray, reader.TokenType);
        var ranges = new List<(int Start, int End)>();
        int index = 0;
        int projectedTools = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            Assert.Equal(JsonTokenType.StartObject, reader.TokenType);
            int toolStart = checked(toolsStart + (int)reader.TokenStartIndex);
            var toolProperties = ReadWireObject(bytes, toolStart);
            if (names[index] == QueryKnowledgeTool.ToolName)
            {
                const string added = "includeReachedEntityDetails";
                const string addedEntity = "includeEntityRegistrationDetails";
                var input = entries[index].GetProperty("inputSchema");
                Assert.DoesNotContain(input.GetProperty("required").EnumerateArray(), key => key.GetString() is added or addedEntity);
                int start = toolProperties.Single(p => p.Name == "inputSchema").ValueStart;
                int fields = ReadWireObject(bytes, start).Single(p => p.Name == "properties").ValueStart;
                var props = ReadWireObject(bytes, fields);
                int i = props.FindIndex(p => p.Name == added);
                Assert.InRange(i, 1, props.Count - 3);
                Assert.Equal("resolveUnregisteredSymbols", props[i - 1].Name);
                Assert.Equal(addedEntity, props[i + 1].Name);
                Assert.Equal("symbol", props[i + 2].Name);
                var schemaProps = input.GetProperty("properties");
                Assert.Equal("""{"type":"boolean"}""", schemaProps.GetProperty(added).GetRawText());
                Assert.Equal("""{"type":"boolean"}""", schemaProps.GetProperty(addedEntity).GetRawText());
                AddMemberRemoval(bytes, props[i - 1], props[i], ranges);
                AddMemberRemoval(bytes, props[i], props[i + 1], ranges);
            }
            if (names[index] is RenderToolName or ExportToolName)
            {
                JsonElement schema = entries[index].GetProperty("inputSchema");
                AssertTypedChartSchema(schema);
                int inputStart = toolProperties.Single(member => member.Name == "inputSchema").ValueStart;
                int propertiesStart = ReadWireObject(bytes, inputStart).Single(member => member.Name == "properties").ValueStart;
                var properties = ReadWireObject(bytes, propertiesStart);
                int first = properties.FindIndex(member => member.Name == "chartType");
                Assert.InRange(first, 1, properties.Count - 3);
                Assert.Equal("preset", properties[first - 1].Name);
                Assert.Equal("parameters", properties[first + 1].Name);
                Assert.Equal("seriesType", properties[first + 2].Name);
                AddMemberRemoval(bytes, properties[first - 1], properties[first], ranges);
                AddMemberRemoval(bytes, properties[first], properties[first + 1], ranges);
                projectedTools++;
            }

            reader.Skip();
            index++;
        }

        Assert.Equal(JsonTokenType.EndArray, reader.TokenType);
        Assert.Equal(entries.Length, index);
        Assert.Equal((expectRender ? 1 : 0) + (expectExport ? 1 : 0), projectedTools);
        using var projected = new MemoryStream(bytes.Length);
        int cursor = 0;
        foreach (var (start, end) in ranges)
        {
            Assert.True(cursor <= start && start < end);
            projected.Write(bytes.AsSpan(cursor, start - cursor));
            cursor = end;
        }

        projected.Write(bytes.AsSpan(cursor));
        return Encoding.UTF8.GetString(projected.GetBuffer().AsSpan(0, checked((int)projected.Length)));
    }

    private readonly record struct WireProperty(string Name, int NameStart, int ValueStart, int ValueEnd);

    private static void AddMemberRemoval(ReadOnlySpan<byte> bytes, WireProperty previous, WireProperty member,
        List<(int Start, int End)> ranges)
    {
        // Own the separator itself, not any whitespace on either side of it.
        var boundary = bytes[previous.ValueEnd..member.NameStart];
        int offset = boundary.IndexOf((byte)',');
        Assert.True(offset >= 0 && offset == boundary.LastIndexOf((byte)','));
        int comma = previous.ValueEnd + offset;
        ranges.Add((comma, comma + 1));
        ranges.Add((member.NameStart, member.ValueEnd));
    }

    private static List<WireProperty> ReadWireObject(ReadOnlySpan<byte> bytes, int start)
    {
        var reader = new Utf8JsonReader(bytes[start..]);
        Assert.True(reader.Read());
        Assert.Equal(JsonTokenType.StartObject, reader.TokenType);
        var members = new List<WireProperty>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            Assert.Equal(JsonTokenType.PropertyName, reader.TokenType);
            int nameStart = checked(start + (int)reader.TokenStartIndex);
            string name = reader.GetString()!;
            Assert.True(names.Add(name), $"Duplicate JSON member '{name}'.");
            Assert.True(reader.Read());
            int valueStart = checked(start + (int)reader.TokenStartIndex);
            reader.Skip();
            members.Add(new(name, nameStart, valueStart, checked(start + (int)reader.BytesConsumed)));
        }

        Assert.Equal(JsonTokenType.EndObject, reader.TokenType);
        return members;
    }

    private static void AssertTypedChartSchema(JsonElement schema)
    {
        JsonElement properties = schema.GetProperty("properties");
        JsonElement chartType = properties.GetProperty("chartType");
        JsonElement parameters = properties.GetProperty("parameters");
        Assert.Equal(new[] { "type", "description", "enum" }, chartType.EnumerateObject().Select(p => p.Name));
        Assert.Equal("string", chartType.GetProperty("type").GetString());
        Assert.Equal("UserSettings only.", chartType.GetProperty("description").GetString());
        Assert.Equal(TypedChartTypeNames, chartType.GetProperty("enum").EnumerateArray().Select(member => member.GetString()));

        Assert.Equal(new[] { "description", "type", "properties", "additionalProperties" }, parameters.EnumerateObject().Select(p => p.Name));
        Assert.Equal("object", parameters.GetProperty("type").GetString());
        Assert.False(parameters.GetProperty("additionalProperties").GetBoolean());
        string description = parameters.GetProperty("description").GetString()!;
        Assert.Contains("atrPeriod in bars", description, StringComparison.Ordinal);
        Assert.Contains("PointAndFigure: reversal in boxes", description, StringComparison.Ordinal);
        Assert.Contains("Kagi: initialColumn", description, StringComparison.Ordinal);
        Assert.Contains("ThreeLineBreak: lineCount, minimumMove, tolerance", description, StringComparison.Ordinal);

        var fields = parameters.GetProperty("properties").EnumerateObject().ToArray();
        Assert.Equal(TypedParameterFields.Select(f => f.Name), fields.Select(f => f.Name));
        for (int i = 0; i < fields.Length; i++)
        {
            JsonProperty type = Assert.Single(fields[i].Value.EnumerateObject());
            Assert.Equal("type", type.Name);
            Assert.Equal(TypedParameterFields[i].Type, type.Value.GetString());
        }

        if (schema.TryGetProperty("required", out var required))
        {
            Assert.DoesNotContain(required.EnumerateArray(), p => p.GetString() is "chartType" or "parameters");
        }
    }

    [Fact]
    public async Task LegacyChartProjectionPreservesOtherWireBytesAndRejectsTamperedTypedInputs()
    {
        string temp = Path.Combine(Path.GetTempPath(), "cmt06-projection-" + Guid.NewGuid().ToString("N"));
        using var runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(temp), new LogSink(TextWriter.Null));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string raw = (await runtime.Dispatcher.DispatchAsync(ListRequest, CancellationToken.None))!;
        string modern = raw;
        raw = ProjectComparisonCatalog(modern);
        Assert.NotEqual(modern,raw);
        const string color = """{"type":"string","pattern":"^#[0-9A-Fa-f]{6}$"}""";
        const string visible = """{"type":"boolean","default":true}""";
        Assert.Contains(color,modern); Assert.Contains(visible,modern);
        foreach (string bad in new[]{modern.Replace(color, """{"type":"string","pattern":"^.*$"}"""),
            modern.Replace(visible, """{"type":"boolean","default":false}"""),
            modern.Replace("\"savedDrawingsTargetSymbol\":{\"type\":\"string\"}","\"savedDrawingsTargetSymbol\":{\"type\":\"array\"}"),
            modern.Replace("\"targetSymbol\":{\"type\":\"string\"}","\"targetSymbol\":{\"type\":\"string\",\"description\":\"extra\"}")})
        {
            Assert.NotEqual(modern,bad);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(()=>ProjectComparisonCatalog(bad));
        }
        const string witnessExt = "\"nested\":{\"savedDrawingsTargetSymbol\":{\"type\":\"string\"},\"description\":\"targetSymbol\"}";
        const string wireVersion = "\"jsonrpc\":\"2.0\"";
        Assert.Equal(raw.Replace(wireVersion,wireVersion + "," + witnessExt),
            ProjectComparisonCatalog(modern.Replace(wireVersion,wireVersion + "," + witnessExt)));
        string projected = ProjectLegacyChartCatalog(raw, expectRender: true, expectExport: false);
        const string detailName = "includeReachedEntityDetails";
        const string detailMember = ""","includeReachedEntityDetails":{"type":"boolean"}""";
        const string entityDetailName = "includeEntityRegistrationDetails";
        const string entityDetailMember = ""","includeEntityRegistrationDetails":{"type":"boolean"}""";
        Assert.Contains(detailMember, raw);
        Assert.Contains(entityDetailMember, raw);
        Assert.DoesNotContain(detailName, projected);
        Assert.DoesNotContain(entityDetailName, projected);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectLegacyChartCatalog(
            raw.Replace(detailMember, detailMember.Replace("boolean", "integer"), StringComparison.Ordinal), true, false));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectLegacyChartCatalog(
            raw.Replace(entityDetailMember, entityDetailMember.Replace("boolean", "integer"), StringComparison.Ordinal), true, false));
        const string envelopeKey = "\"jsonrpc\":\"2.0\"";
        const string witness = """{"description":"\u0041","chartType":"keep","parameters":{"required":[]}}""";
        string marker = envelopeKey + ", \"witness\": " + witness;
        Assert.Equal(projected.Replace(envelopeKey, marker, StringComparison.Ordinal),
            ProjectLegacyChartCatalog(raw.Replace(envelopeKey, marker, StringComparison.Ordinal), expectRender: true, expectExport: false));
        const string typeBoundary = ",\"chartType\":{\"type\":\"string\",\"description\":\"UserSettings only.\"";
        const string paramsBoundary = ",\"parameters\":{\"description\":\"By chartType.";
        const string seriesBoundary = ",\"seriesType\":";
        int typeComma = raw.IndexOf(typeBoundary, StringComparison.Ordinal);
        Assert.True(typeComma >= 0);
        int paramsComma = raw.IndexOf(paramsBoundary, typeComma, StringComparison.Ordinal);
        Assert.True(paramsComma > typeComma);
        int seriesComma = raw.IndexOf(seriesBoundary, paramsComma, StringComparison.Ordinal);
        Assert.True(seriesComma > paramsComma);

        const string left1 = " \n";
        const string right1 = "\t ";
        const string left2 = "\r\n ";
        const string right2 = " \t";
        const string left3 = "\n\t";
        const string right3 = " \r\n";
        string spaced = raw[..typeComma] + left1 + "," + right1 + raw[(typeComma + 1)..paramsComma]
            + left2 + "," + right2 + raw[(paramsComma + 1)..seriesComma]
            + left3 + "," + right3 + raw[(seriesComma + 1)..];
        string expectedSpaced = raw[..typeComma] + left1 + right1 + left2 + right2 + left3 + "," + right3
            + raw[(seriesComma + 1)..];
        // The expected string above removed chart fields only. The distinct, compact
        // knowledge properties must also be absent in the expected legacy wire.
        Assert.Equal(1, expectedSpaced.Split(detailMember, StringSplitOptions.None).Length - 1);
        Assert.Equal(1, expectedSpaced.Split(entityDetailMember, StringSplitOptions.None).Length - 1);
        Assert.Equal(
            expectedSpaced.Replace(detailMember, string.Empty, StringComparison.Ordinal).Replace(entityDetailMember, string.Empty, StringComparison.Ordinal),
            ProjectLegacyChartCatalog(spaced, expectRender: true, expectExport: false));

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectLegacyChartCatalog(raw, expectRender: true, expectExport: true));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectLegacyChartCatalog(raw, expectRender: false, expectExport: false));

        JsonNode altered = JsonNode.Parse(raw)!;
        var properties = altered["result"]!["tools"]!.AsArray()
            .Single(t => t!["name"]!.GetValue<string>() == RenderToolName)!["inputSchema"]!["properties"]!.AsObject();
        Assert.True(properties.Remove("parameters"));
        Assert.Throws<KeyNotFoundException>(() => ProjectLegacyChartCatalog(altered.ToJsonString(), expectRender: true, expectExport: false));

        const string lineCountKey = "\"lineCount\":{\"type\":\"integer\"}";
        Assert.Contains(lineCountKey, raw, StringComparison.Ordinal);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectLegacyChartCatalog(
            raw.Replace(lineCountKey, "\"lineCount\":{\"type\":\"number\"}", StringComparison.Ordinal),
            expectRender: true, expectExport: false));
        const string chartTypeKey = ",\"chartType\":{\"type\":\"string\"";
        Assert.Contains(chartTypeKey, raw, StringComparison.Ordinal);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectLegacyChartCatalog(
            raw.Replace(chartTypeKey, ",\"chartType\":null" + chartTypeKey, StringComparison.Ordinal),
            expectRender: true, expectExport: false));
    }

    [Fact]
    public async Task RawTypedChartCallsKeepLegacyOmissionAndEnforceTlbInputAtTheActualAdapter()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(120, "msft");
        using var runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build(),
            new LogSink(TextWriter.Null));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        const string request = """{"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","barCount":25,"width":900,"height":550""";
        async Task<JsonDocument> Call(string suffix)
            => (await McpTestSupport.CallAsync(runtime.Dispatcher, RenderToolName, request + suffix + "}"))!;

        using var omitted = await Call("");
        using var explicitNull = await Call(",\"chartType\":null");
        Assert.False(McpTestSupport.IsError(omitted));
        Assert.False(McpTestSupport.IsError(explicitNull));
        Assert.Equal(McpTestSupport.Structured(omitted).GetRawText(), McpTestSupport.Structured(explicitNull).GetRawText());
        Assert.False(McpTestSupport.Structured(omitted).TryGetProperty("axisKind", out _));

        foreach (int limit in new[] { 1, 20 })
        {
            using var actual = await Call($$""","chartType":"ThreeLineBreak","parameters":{"lineCount":{{limit}}}""");
            Assert.False(McpTestSupport.IsError(actual), McpTestSupport.Structured(actual).GetRawText());
            Assert.Equal("Index", McpTestSupport.Structured(actual).GetProperty("axisKind").GetString());
            Assert.Equal(limit, McpTestSupport.Structured(actual).GetProperty("effectiveParameters").GetProperty("lineCount").GetInt32());
        }

        foreach (string rejected in new[]
        {
            ""","chartType":"ThreeLineBreak","parameters":{"lineCount":0}""",
            ""","chartType":"ThreeLineBreak","parameters":{"lineCount":21}""",
            ""","chartType":"ThreeLineBreak","parameters":{"lineCount":100}""",
            ""","parameters":{}""",
            ""","chartType":"Candlestick","seriesType":"Candlestick" """,
        })
        {
            using var actual = await Call(rejected);
            Assert.True(McpTestSupport.IsError(actual), McpTestSupport.Structured(actual).GetRawText());
        }
    }

    private static JsonNode StripSchema(JsonNode schema)
    {
        if (schema is not JsonObject obj) return schema.DeepClone();
        var result = new JsonObject();
        foreach (var p in obj)
        {
            if (p.Key == "description") continue;
            if (p.Value is null) { result[p.Key] = null; continue; }
            if (p.Key is "properties" or "patternProperties" or "$defs" or "definitions" or "dependentSchemas")
            {
                var map = new JsonObject();
                foreach (var child in p.Value.AsObject())
                {
                    map[child.Key] = child.Value is null ? null : StripSchema(child.Value);
                }
                result[p.Key] = map;
            }
            else if (p.Key is "allOf" or "anyOf" or "oneOf" or "prefixItems")
            {
                result[p.Key] = new JsonArray(p.Value.AsArray().Select(x => x is null ? null : StripSchema(x)).ToArray());
            }
            else if (p.Key is "items" or "additionalProperties" or "unevaluatedProperties" or "not" or "if" or "then" or "else" or "contains" or "propertyNames") result[p.Key] = StripSchema(p.Value);
            else result[p.Key] = p.Value.DeepClone();
        }
        return result;
    }
}

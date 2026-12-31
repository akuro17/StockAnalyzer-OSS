using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.IO;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class McpOutputSchemaTests
{
    private sealed class OutputSchemaFakeGateway : EmptyReadOnlyStockAnalyzerGateway
    {
        public override Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "MSFT", "7203-T" });

        public override Task<TickerMetadata?> GetStoredTickerMetadataAsync(string symbol, CancellationToken cancellationToken = default)
            => Task.FromResult<TickerMetadata?>(new TickerMetadata
            {
                ShortName = $"{symbol} Corp",
                LongName = $"{symbol} Corporation",
                Region = "US",
                Sector = "Technology",
                Industry = "Software",
                Currency = "USD",
            });

        public override Task<IReadOnlyList<CandleData>> GetCandlesAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default)
        {
            var bars = new List<CandleData>
            {
                new() { Timestamp = new DateTime(2024, 1, 1), Open = 100m, High = 105m, Low = 99m, Close = 104m, Volume = 1000 },
                new() { Timestamp = new DateTime(2024, 1, 2), Open = 104m, High = 108m, Low = 103m, Close = 107m, Volume = 1500 },
            };
            return Task.FromResult<IReadOnlyList<CandleData>>(bars.Take(Math.Min(count, bars.Count)).ToList());
        }
    }

    [Fact]
    public async Task ProofA_ToolsList_OnlySuppliedToolsDeclaringOutputSchemaIncludeIt()
    {
        // This fixture supplies three tools declaring outputSchema and one without it.
        // All other tools omit outputSchema completely, preserving byte-exact shape (name, description, inputSchema, annotations).
        var gateway = new OutputSchemaFakeGateway();
        var limits = new McpLimits();
        var catalogProvider = new ScreenerCatalogProvider();
        var factory = IndicatorFactory.Default;
        var catalog = new IndicatorCatalog(factory, catalogProvider);
        var screenerCatalog = new ScreenerCatalog(catalogProvider, factory);
        var symbols = new SymbolResolver(gateway);

        var listTickers = new ListTickersTool(gateway, limits);
        var getCandles = new GetCandlesTool(gateway, symbols, limits);
        var getCapabilities = new GetCapabilitiesTool(catalog, screenerCatalog);
        var dummyTool = new FakeTool("sa_dummy_tool", (args, ct) => Task.FromResult("{}"));

        var dispatcher = McpTestSupport.CreateDispatcher(new IMcpTool[] { listTickers, getCandles, getCapabilities, dummyTool });

        // Initialize dispatcher
        await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test"}}}""", CancellationToken.None);

        string? listResponse = await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None);
        Assert.NotNull(listResponse);

        using var doc = JsonDocument.Parse(listResponse);
        JsonElement toolsArray = doc.RootElement.GetProperty("result").GetProperty("tools");

        var toolsWithOutputSchema = new List<string>();
        var toolsWithoutOutputSchema = new List<string>();

        foreach (JsonElement tool in toolsArray.EnumerateArray())
        {
            string name = tool.GetProperty("name").GetString()!;
            if (tool.TryGetProperty("outputSchema", out _))
            {
                toolsWithOutputSchema.Add(name);
            }
            else
            {
                toolsWithoutOutputSchema.Add(name);

                // Verify exact keys present in tools without outputSchema: name, description, inputSchema, annotations
                var propertyNames = tool.EnumerateObject().Select(p => p.Name).ToList();
                Assert.Equal(new[] { "name", "description", "inputSchema", "annotations" }, propertyNames);
            }
        }

        Assert.Equal(new[] { "sa_get_candles", "sa_get_capabilities", "sa_list_tickers" }, toolsWithOutputSchema.OrderBy(n => n).ToArray());
        Assert.Contains("sa_dummy_tool", toolsWithoutOutputSchema);
    }

    [Fact]
    public async Task DirectDiscovery_OmitsOnlyOutputAnnotations_AndFullSchemasRemainAvailable()
    {
        string root = Path.Combine(Path.GetTempPath(), "sa_discovery_schema_" + Guid.NewGuid().ToString("N"));
        using var direct = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(root), new LogSink(TextWriter.Null));
        await direct.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument listing = JsonDocument.Parse((await direct.Dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!);
        var fullSchemas = direct.Tools.Tools.Where(t => t.OutputSchema.HasValue)
            .ToDictionary(t => t.Tool.Name, t => t.OutputSchema!.Value, StringComparer.Ordinal);
        Assert.Equal(5, fullSchemas.Count);

        foreach (JsonElement entry in listing.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray())
        {
            string name = entry.GetProperty("name").GetString()!;
            Assert.True(direct.Tools.TryGet(name, out var registered));
            if (name is "sa_render_chart_image" or "sa_export_chart_images")
                await McpCatalogContractTests.AssertChartInputsAsync(direct, entry, registered.Schema, compact: false);
            else
                Assert.Equal(registered.Schema.GetRawText(), entry.GetProperty("inputSchema").GetRawText());
            if (!fullSchemas.TryGetValue(name, out JsonElement full))
            {
                Assert.False(entry.TryGetProperty("outputSchema", out _));
                continue;
            }

            JsonNode expected = JsonNode.Parse(full.GetRawText())!;
            JsonNode compact = expected.DeepClone();
            RemoveSchemaDescriptions(compact);
            Assert.True(JsonNode.DeepEquals(compact, JsonNode.Parse(entry.GetProperty("outputSchema").GetRawText())), name);

            string doc = File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(), "docs", "MCP", "tools", name + ".md"));
            Match block = Regex.Match(doc, @"## Output Schema \(`outputSchema`\)\r?\n\r?\n```json\r?\n(?<schema>[\s\S]*?)\r?\n```");
            Assert.True(block.Success, $"Missing full output schema documentation for {name}");
            Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(block.Groups["schema"].Value)), name);
        }

        using var progressive = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(root), new LogSink(TextWriter.Null),
            progressiveDiscovery: true);
        await progressive.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string arguments = JsonSerializer.Serialize(new { toolNames = fullSchemas.Keys.ToArray(), includeSchema = true });
        using JsonDocument inspection = (await McpTestSupport.CallAsync(progressive.Dispatcher, "sa_search_tools", arguments))!;
        JsonElement[] entries = McpTestSupport.Structured(inspection).GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(fullSchemas.Count, entries.Length);
        foreach (var entry in entries)
        {
            string name = entry.GetProperty("name").GetString()!;
            Assert.Equal(fullSchemas[name].GetRawText(), entry.GetProperty("outputSchema").GetRawText());
        }
    }

    private static void RemoveSchemaDescriptions(JsonNode node)
    {
        if (node is not JsonObject schema)
            return;
        schema.Remove("description");
        if (schema["properties"] is JsonObject properties)
        {
            foreach (var (_, property) in properties)
                if (property is not null)
                    RemoveSchemaDescriptions(property);
        }
        if (schema["items"] is JsonObject items)
            RemoveSchemaDescriptions(items);
    }

    [Fact]
    public async Task DirectDiscovery_PreservesNamedDescriptionPropertiesAndLiteralObjects()
    {
        const string full = """
            {"type":"object","description":"Root annotation","properties":{
              "description":{"type":"string","description":"Named field annotation","default":"keep"},
              "rows":{"type":"array","description":"Rows annotation","items":{"type":"object","description":"Item annotation","properties":{"description":{"type":"string","description":"Nested field annotation"}},"required":["description"],"additionalProperties":false}},
              "payload":{"type":"object","description":"Payload annotation","default":{"description":"literal default","items":{"description":"nested literal"}},"enum":[{"description":"literal enum"}],"examples":[{"description":"literal example"}]},
              "never":false,"empty":{"type":"array","items":false}},"required":["description","rows"],"additionalProperties":false}
            """;
        const string expected = """
            {"type":"object","properties":{
              "description":{"type":"string","default":"keep"},
              "rows":{"type":"array","items":{"type":"object","properties":{"description":{"type":"string"}},"required":["description"],"additionalProperties":false}},
              "payload":{"type":"object","default":{"description":"literal default","items":{"description":"nested literal"}},"enum":[{"description":"literal enum"}],"examples":[{"description":"literal example"}]},
              "never":false,"empty":{"type":"array","items":false}},"required":["description","rows"],"additionalProperties":false}
            """;

        var tool = new FakeTool("sa_schema_fixture", (_, _) => Task.FromResult("{}"), outputSchemaJson: full);
        var dispatcher = McpTestSupport.CreateDispatcher(new IMcpTool[] { tool });
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument listing = JsonDocument.Parse((await dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!);
        JsonElement entry = Assert.Single(listing.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(entry.GetProperty("outputSchema").GetRawText())));
    }

    [Fact]
    public async Task ProofA_ToolsList_TextOnlyOmitsOutputSchemaOnAllTools()
    {
        var gateway = new OutputSchemaFakeGateway();
        var limits = new McpLimits();
        var catalogProvider = new ScreenerCatalogProvider();
        var factory = IndicatorFactory.Default;
        var catalog = new IndicatorCatalog(factory, catalogProvider);
        var screenerCatalog = new ScreenerCatalog(catalogProvider, factory);
        var symbols = new SymbolResolver(gateway);

        var tools = new IMcpTool[]
        {
            new ListTickersTool(gateway, limits),
            new GetCandlesTool(gateway, symbols, limits),
            new GetCapabilitiesTool(catalog, screenerCatalog),
        };
        var log = new LogSink(System.IO.TextWriter.Null);
        var executor = new ToolExecutor(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), log, responseFormat: McpResponseFormat.TextOnly);
        var dispatcher = new McpMessageDispatcher(log, new McpToolRegistry(tools), executor);

        await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test"}}}""", CancellationToken.None);
        string? listResponse = await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None);
        Assert.NotNull(listResponse);

        using var doc = JsonDocument.Parse(listResponse);
        JsonElement toolsArray = doc.RootElement.GetProperty("result").GetProperty("tools");
        Assert.Equal(3, toolsArray.GetArrayLength());
        foreach (JsonElement tool in toolsArray.EnumerateArray())
        {
            Assert.False(tool.TryGetProperty("outputSchema", out _), $"{tool.GetProperty("name").GetString()} must omit outputSchema in TextOnly mode.");
            Assert.Equal(new[] { "name", "description", "inputSchema", "annotations" }, tool.EnumerateObject().Select(p => p.Name).ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProofD_ListTickersOutput_ConformsToDeclaredSchema(bool includeMetadataSummary)
    {
        // Proof obligation (d): sa_list_tickers real output conforms to outputSchema
        var gateway = new OutputSchemaFakeGateway();
        var limits = new McpLimits();
        var tool = new ListTickersTool(gateway, limits);

        string args = JsonSerializer.Serialize(new
        {
            limit = 5,
            includeMetadataSummary = includeMetadataSummary,
        });

        string output = await tool.InvokeAsync(JsonDocument.Parse(args).RootElement, CancellationToken.None);

        Assert.NotNull(tool.OutputSchemaJson);
        using var schemaDoc = JsonDocument.Parse(tool.OutputSchemaJson);
        using var dataDoc = JsonDocument.Parse(output);

        AssertConformsToSchema(schemaDoc.RootElement, dataDoc.RootElement, "$");
    }

    [Theory]
    [InlineData("D1", false)]
    [InlineData("W1", true)]
    public async Task ProofD_GetCandlesOutput_ConformsToDeclaredSchema(string timeFrame, bool completeBarsOnly)
    {
        // Proof obligation (d): sa_get_candles real output conforms to outputSchema
        var gateway = new OutputSchemaFakeGateway();
        var limits = new McpLimits();
        var symbols = new SymbolResolver(gateway);
        var tool = new GetCandlesTool(gateway, symbols, limits);

        string args = JsonSerializer.Serialize(new
        {
            symbol = "MSFT",
            timeFrame = timeFrame,
            count = 10,
            completeBarsOnly = completeBarsOnly,
        });

        string output = await tool.InvokeAsync(JsonDocument.Parse(args).RootElement, CancellationToken.None);

        Assert.NotNull(tool.OutputSchemaJson);
        using var schemaDoc = JsonDocument.Parse(tool.OutputSchemaJson);
        using var dataDoc = JsonDocument.Parse(output);

        AssertConformsToSchema(schemaDoc.RootElement, dataDoc.RootElement, "$");
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    public async Task ProofD_GetCapabilitiesOutput_ConformsToDeclaredSchema(bool includeDetails, bool includeScreenerCatalog, bool includeIndicators)
    {
        // Proof obligation (d): sa_get_capabilities real output conforms to outputSchema
        var catalogProvider = new ScreenerCatalogProvider();
        var factory = IndicatorFactory.Default;
        var catalog = new IndicatorCatalog(factory, catalogProvider);
        var screenerCatalog = new ScreenerCatalog(catalogProvider, factory);
        var tool = new GetCapabilitiesTool(catalog, screenerCatalog);

        string args = JsonSerializer.Serialize(new
        {
            includeDetails = includeDetails,
            includeScreenerCatalog = includeScreenerCatalog,
            includeIndicators = includeIndicators,
        });

        string output = await tool.InvokeAsync(JsonDocument.Parse(args).RootElement, CancellationToken.None);

        Assert.NotNull(tool.OutputSchemaJson);
        using var schemaDoc = JsonDocument.Parse(tool.OutputSchemaJson);
        using var dataDoc = JsonDocument.Parse(output);

        JsonElement itemProps = schemaDoc.RootElement
            .GetProperty("properties")
            .GetProperty("indicators")
            .GetProperty("items")
            .GetProperty("properties");
        Assert.True(itemProps.TryGetProperty("seriesUnits", out _));

        AssertConformsToSchema(schemaDoc.RootElement, dataDoc.RootElement, "$");

        if (includeIndicators)
        {
            Assert.Empty(dataDoc.RootElement.GetProperty("unitUndefined").EnumerateArray());
            JsonElement registered = dataDoc.RootElement.GetProperty("indicators").EnumerateArray().First(i => i.GetProperty("isRegistered").GetBoolean());
            Assert.Equal(includeDetails, registered.TryGetProperty("unit", out _));
            Assert.Equal(includeDetails, registered.TryGetProperty("seriesUnits", out _));
        }
    }

    [Fact]
    public async Task TypedCapabilitySchemaMatchesWireAndRejectsWrongTypesAndMissingChildren()
    {
        using var runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(Path.GetTempPath()), new LogSink(TextWriter.Null),
            toolsets: ["all"], progressiveDiscovery: true);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using var search = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_search_tools",
            """{"toolNames":["sa_get_capabilities"],"includeSchema":true}"""))!;
        JsonElement spec = McpTestSupport.Structured(search).GetProperty("tools")[0];
        JsonElement schema = spec.GetProperty("outputSchema");
        JsonElement nested = schema.GetProperty("properties").GetProperty("executionContractsV2");
        Assert.True(nested.TryGetProperty("description", out _));
        Assert.False(nested.GetProperty("additionalProperties").GetBoolean());
        Assert.DoesNotContain("executionContractsV2", schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));

        using var response = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_get_capabilities",
            """{"includeIndicators":false,"includeExecutionContracts":true,"executionContractsSchemaVersion":2}"""))!;
        JsonElement data = McpTestSupport.Structured(response);
        AssertConformsToSchema(schema, data, "$");
        var errors = new (string ObjectName, string Field, JsonNode? Value)[]
        {
            ("readOnlyHost", "effectiveParallelism", JsonValue.Create("2")),
            ("readOnlyHost", "workingMemoryBudgetBytes", JsonValue.Create(64.5m)),
            ("readOnlyHost", "reservationCeilingBytes", JsonValue.Create(false)),
            ("readOnlyHost", "profileResourceSettingsApplied", JsonValue.Create(1)),
            ("readOnlyHost", "hostMemoryShareRatio", JsonValue.Create("0.5")),
            ("readOnlyHost", "reservationScope", null),
            ("dsl", "mode", JsonValue.Create(null as string)),
            ("dsl", "profileExpandedSupported", JsonValue.Create("false")),
        };
        foreach (var (obj, name, value) in errors)
        {
            var modified = JsonNode.Parse(data.GetRawText())!;
            var target = modified["executionContractsV2"]![obj]!.AsObject();
            if (obj == "readOnlyHost" && name == "reservationScope") target.Remove(name);
            else target[name] = value;
            using var negative = JsonDocument.Parse(modified.ToJsonString());
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertConformsToSchema(schema, negative.RootElement, "$"));
        }
    }

    [Fact]
    public async Task AlignmentSchemaMatchesRealOptInResponsesAndRejectsInvalidChildren()
    {
        using var runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(Path.GetTempPath()),
            new LogSink(TextWriter.Null), toolsets: ["all"], progressiveDiscovery: true);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using var search = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_search_tools",
            """{"toolNames":["sa_get_capabilities"],"includeSchema":true}"""))!;
        var schema = McpTestSupport.Structured(search).GetProperty("tools")[0].GetProperty("outputSchema");
        const string key = "crossTickerAlignment";
        Assert.DoesNotContain(schema.GetProperty("required").EnumerateArray(), p => p.GetString() == key);
        var child = schema.GetProperty("properties").GetProperty(key);
        Assert.False(child.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("maxGapBars", Assert.Single(child.GetProperty("required").EnumerateArray()).GetString());
        Assert.Equal("maxGapBars", Assert.Single(child.GetProperty("properties").EnumerateObject()).Name);
        foreach (bool includeLimits in new[] { false, true })
        {
            using var response = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_get_capabilities",
                JsonSerializer.Serialize(new { includeIndicators = false, includeLimits })))!;
            var body = McpTestSupport.Structured(response);
            Assert.Equal(includeLimits, body.TryGetProperty(key, out _));
            AssertConformsToSchema(schema, body, "$");
        }
        foreach (string bad in new[] { "null", "{}", """{"maxGapBars":null}""", """{"maxGapBars":1,"extra":2}""",
            """{"maxGapBars":"1"}""", """{"maxGapBars":0}""", """{"maxGapBars":10001}""" })
        {
            using var sample = JsonDocument.Parse(bad);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertConformsToSchema(child, sample.RootElement, key));
        }
    }

    /// <summary>
    /// Recursive JSON Schema validator ensuring data conforms to declared schema (types, required, additionalProperties, items).
    /// Built without external dependencies.
    /// </summary>
    internal static void AssertConformsToSchema(JsonElement schema, JsonElement data, string path)
    {
        if (schema.TryGetProperty("type", out JsonElement typeElem))
        {
            if (typeElem.ValueKind == JsonValueKind.String)
            {
                AssertType(typeElem.GetString()!, data, path);
            }
            else if (typeElem.ValueKind == JsonValueKind.Array)
            {
                var allowedTypes = typeElem.EnumerateArray().Select(e => e.GetString()!).ToList();
                bool matchesAny = allowedTypes.Any(t => IsTypeMatch(t, data));
                Assert.True(matchesAny, $"At {path}: expected one of [{string.Join(", ", allowedTypes)}], but got {data.ValueKind}.");
            }
        }

        if (data.ValueKind == JsonValueKind.Number)
        {
            if (schema.TryGetProperty("minimum", out JsonElement minimum))
                Assert.True(data.GetDecimal() >= minimum.GetDecimal(), $"At {path}: number is below minimum.");
            if (schema.TryGetProperty("maximum", out JsonElement maximum))
                Assert.True(data.GetDecimal() <= maximum.GetDecimal(), $"At {path}: number exceeds maximum.");
        }

        if (data.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out JsonElement reqElem))
            {
                foreach (JsonElement req in reqElem.EnumerateArray())
                {
                    string propName = req.GetString()!;
                    Assert.True(data.TryGetProperty(propName, out _), $"At {path}: missing required property '{propName}'.");
                }
            }

            bool additionalAllowed = true;
            if (schema.TryGetProperty("additionalProperties", out JsonElement addlElem) && addlElem.ValueKind == JsonValueKind.False)
            {
                additionalAllowed = false;
            }

            schema.TryGetProperty("properties", out JsonElement propsElem);

            foreach (JsonProperty prop in data.EnumerateObject())
            {
                if (propsElem.ValueKind == JsonValueKind.Object && propsElem.TryGetProperty(prop.Name, out JsonElement propSchema))
                {
                    AssertConformsToSchema(propSchema, prop.Value, $"{path}.{prop.Name}");
                }
                else
                {
                    Assert.True(additionalAllowed, $"At {path}: unexpected property '{prop.Name}' when additionalProperties is false.");
                }
            }
        }
        else if (data.ValueKind == JsonValueKind.Array)
        {
            if (schema.TryGetProperty("items", out JsonElement itemsSchema))
            {
                int index = 0;
                foreach (JsonElement item in data.EnumerateArray())
                {
                    AssertConformsToSchema(itemsSchema, item, $"{path}[{index}]");
                    index++;
                }
            }
        }
    }

    private static bool IsTypeMatch(string typeName, JsonElement data) => typeName switch
    {
        "object" => data.ValueKind == JsonValueKind.Object,
        "array" => data.ValueKind == JsonValueKind.Array,
        "string" => data.ValueKind == JsonValueKind.String,
        "number" => data.ValueKind == JsonValueKind.Number,
        "integer" => data.ValueKind == JsonValueKind.Number && data.TryGetInt64(out _),
        "boolean" => data.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => data.ValueKind == JsonValueKind.Null,
        _ => false,
    };

    private static void AssertType(string expectedType, JsonElement data, string path)
    {
        Assert.True(IsTypeMatch(expectedType, data), $"At {path}: expected {expectedType}, got {data.ValueKind}.");
    }
}

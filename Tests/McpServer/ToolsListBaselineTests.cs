using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StockAnalyzer.McpServer;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// The tools/list the server reported BEFORE the discussion board was added (recorded as the first step of task T3, before any shared code changed), kept as a
/// byte-level baseline: the SHA-256 of every tool entry exactly as it is written to the client, for the default tool set and for <c>--enable-execution</c>.
/// Adding the discussion defaults to <c>IMcpTool</c>, the executor and the dispatcher must not change a single byte of either list; a later tool added on purpose
/// extends the baseline file in the same change.
/// </summary>
public sealed class ToolsListBaselineTests
{
    private const string BaselineRelativePath = "Tests/McpServer/Golden/tools_list_before_discussion.txt";
    private const string DefaultHeader = "[default]";
    private const string ExecutionHeader = "[execution]";
    private const string RebalanceName = "sa_run_rebalance_backtest";
    private const string ResponseKey = "response";

    private readonly string _emptyRoot = Path.Combine(Path.GetTempPath(), "dhub-baseline-" + Guid.NewGuid().ToString("N"));

    private static Dictionary<string, Dictionary<string, string>> ReadBaseline()
    {
        string path = Path.Combine(TestRepositoryRoot.Find(), BaselineRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        Dictionary<string, string>? current = null;
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('['))
            {
                current = new Dictionary<string, string>(StringComparer.Ordinal);
                sections[line] = current;
                continue;
            }

            string[] parts = line.Split('\t');
            Assert.Equal(2, parts.Length);
            current!.Add(parts[0], parts[1]);
        }

        return sections;
    }

    private async Task<string> ReadWireAsync(bool enableExecution)
    {
        using McpServerRuntime runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(_emptyRoot), new LogSink(new StringWriter()), enableExecution: enableExecution);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
    }

    private async Task<(Dictionary<string, string> Entries, string ResponseHash)> CurrentAsync(bool enableExecution)
    {
        string response = await ReadWireAsync(enableExecution);
        // CMT06 authorizes exactly two typed properties on the named chart tools in this test-only copy.
        response = McpCatalogContractTests.ProjectLegacyChartCatalog(McpCatalogContractTests.ProjectComparisonCatalog(response), expectRender: true, expectExport: false);
        // CPS02 authorizes exactly these two optional capability properties, not a blanket baseline regeneration.
        // Project them out to prove the original wire contract for every remaining byte/tool is still intact.
        JsonNode projection = JsonNode.Parse(response)!;
        using (JsonDocument wire = JsonDocument.Parse(response))
        {
            JsonArray tools = projection["result"]!["tools"]!.AsArray();
            int index = tools.IndexOf(tools.Single(t => t!["name"]!.GetValue<string>() == RebalanceName));
            tools[index] = ProjectRebalanceGolden(wire.RootElement.GetProperty("result").GetProperty("tools")[index]);
        }
        JsonNode capability = projection["result"]!["tools"]!.AsArray()
            .Single(t => t!["name"]!.GetValue<string>() == "sa_get_capabilities")!;
        JsonObject input = capability["inputSchema"]!["properties"]!.AsObject();
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"type":"boolean","description":"Execution contracts; default false."}"""),
            input["includeExecutionContracts"]));
        Assert.DoesNotContain("includeExecutionContracts",
            (capability["inputSchema"]!["required"]?.AsArray() ?? []).Select(node => node!.GetValue<string>()));
        Assert.True(input.Remove("includeExecutionContracts"));
        JsonObject output = capability["outputSchema"]!["properties"]!.AsObject();
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"type":"object","additionalProperties":true}"""), output["executionContracts"]));
        Assert.DoesNotContain("executionContracts",
            (capability["outputSchema"]!["required"]?.AsArray() ?? []).Select(node => node!.GetValue<string>()));
        Assert.True(output.Remove("executionContracts"));
        response = projection.ToJsonString();
        using JsonDocument document = JsonDocument.Parse(response);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonElement tool in document.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray())
        {
            entries.Add(tool.GetProperty("name").GetString()!, Sha256(tool.GetRawText()));
        }

        return (entries, Sha256(response));
    }

    // LR05/06 wire receipts, not a regenerated golden. The separate 32-mask semantic/budget
    // projection must not lengthen today's real wire with historical description text.
    private static readonly (string Name, string Current, string Original)[] RebalanceDescriptions =
    [
        ("symbols", "1..500; exclusive.", "Universe symbols (1..500). Excludes groupId, symbolsFromResultId."),
        ("groupId", "GUID.", "Workspace ticker group guid. Excludes symbols, symbolsFromResultId."),
        ("symbolsFromResultId", "Handle.", "Handle from sa_run_screener/sa_filter_tickers. Excludes symbols, groupId."),
        ("resultOffset", "0-based.", "0-based offset in symbolsFromResultId."),
        ("resultLimit", "Count.", "Max symbols from symbolsFromResultId."),
        ("filter", "PIT tree.", "Screener conditionTree evaluated point-in-time at each rebalance date (snapshot columns refused)."),
        ("rankBy", "1..4 ordered sides.", "1..4 rank keys: {column|indicator|price side, direction: Ascending|Descending}."),
        ("holdings", "Count.", "Target holdings N."),
        ("frequency", "Default Annual.", "Rebalance schedule. Default Annual."),
        ("month", "Anchor.", "Anchor month for Annual/Quarterly."),
        ("startDate", "yyyy-MM-dd.", "Start date (yyyy-MM-dd, inclusive)."),
        ("endDate", "yyyy-MM-dd.", "End date (yyyy-MM-dd, inclusive)."),
        ("account", "Capital/costs.", "{initialCapital, commissionFlat, commissionPerUnit, slippageRatio}."),
        ("includeEquityCurve", "Default None.", "Equity curve granularity. Default None."),
        ("allowUnregistered", "Off-list D1.", "Accept symbols not in ticker list that have stored D1 bars. Default false."),
    ];

    private static readonly (string Name, string Wire)[] RebalanceAdditions =
    [
        ("rankMode", """{"type":"string","description":"Default CompetitionRank.","enum":["CompetitionRank","MidrankPercentile"]}"""),
        ("includeRankDetails", """{"type":"boolean","description":"Default false."}"""),
        ("policy", """{"type":["object","null"],"properties":{"shortfallMode":{"type":"string","description":"Default KeepCash.","enum":["KeepCash","RedistributeSelected"]},"bufferRanks":{"type":"integer","description":"Ranks.","minimum":0,"maximum":500}},"additionalProperties":false}"""),
        ("includePolicyDetails", """{"type":"boolean","description":"Default false."}"""),
    ];

    private static JsonObject ProjectRebalanceGolden(JsonElement raw)
    {
        Assert.Equal(RebalanceName, raw.GetProperty("name").GetString());
        JsonObject tool = JsonNode.Parse(raw.GetRawText())!.AsObject();
        // Refuse wire-only drift (whitespace, escaping, etc.) before the existing JsonNode projection.
        Assert.Equal(raw.GetRawText(), tool.ToJsonString());
        JsonObject schema = tool["inputSchema"]!.AsObject();
        JsonObject properties = schema["properties"]!.AsObject();
        string[] keys = properties.Select(p => p.Key).ToArray();
        Assert.Equal(new[] { "rankBy", "rankMode", "includeRankDetails", "policy", "includePolicyDetails", "holdings" },
            keys.SkipWhile(k => k != "rankBy").Take(6));
        foreach (var (name, expectedWire) in RebalanceAdditions)
        {
            Assert.Equal(expectedWire, properties[name]?.ToJsonString());
            Assert.DoesNotContain(schema["required"]!.AsArray(), value => value!.GetValue<string>() == name);
            Assert.True(properties.Remove(name));
        }
        foreach (var (name, current, original) in RebalanceDescriptions)
        {
            JsonObject property = properties[name]!.AsObject();
            Assert.Equal(current, property["description"]?.GetValue<string>());
            property["description"] = original;
        }
        return tool;
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("description")]
    [InlineData("unknown-in-policy")]
    [InlineData("required")]
    [InlineData("order")]
    [InlineData("unknown-outside")]
    public async Task RebalanceGoldenDoesNotMaskUnapprovedChanges(string mutation)
    {
        using JsonDocument response = JsonDocument.Parse(await ReadWireAsync(false));
        JsonElement raw = response.RootElement.GetProperty("result").GetProperty("tools")
            .EnumerateArray().Single(t => t.GetProperty("name").GetString() == RebalanceName);
        JsonObject tool = JsonNode.Parse(raw.GetRawText())!.AsObject();
        JsonObject schema = tool["inputSchema"]!.AsObject();
        JsonObject properties = schema["properties"]!.AsObject();
        switch (mutation)
        {
            case "schema": properties["policy"]!["properties"]!["bufferRanks"]!["maximum"] = 501; break;
            case "description": properties["symbols"]!["description"] = "Different universe."; break;
            case "unknown-in-policy": properties["policy"]!["unknown"] = true; break;
            case "required": schema["required"]!.AsArray().Add("rankMode"); break;
            case "order":
                JsonNode mode = properties["rankMode"]!;
                properties.Remove("rankMode");
                properties.Add("rankMode", mode);
                break;
            case "unknown-outside": properties["rankBy"]!["unknown"] = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
        using JsonDocument changed = JsonDocument.Parse(tool.ToJsonString());
        if (mutation == "unknown-outside")
        {
            JsonObject projected = ProjectRebalanceGolden(changed.RootElement);
            Assert.True(projected["inputSchema"]!["properties"]!["rankBy"]!["unknown"]!.GetValue<bool>());
            Assert.NotEqual(ReadBaseline()[DefaultHeader][RebalanceName], Sha256(projected.ToJsonString()));
        }
        else
        {
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectRebalanceGolden(changed.RootElement));
        }
    }

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    [Theory]
    [InlineData(false, DefaultHeader)]
    [InlineData(true, ExecutionHeader)]
    public async Task EveryToolEntryAndLegacyCapabilitiesProjectionMatchTheBaseline(bool enableExecution, string header)
    {
        Dictionary<string, string> baseline = ReadBaseline()[header];
        (Dictionary<string, string> entries, string responseHash) = await CurrentAsync(enableExecution);

        Assert.Equal(baseline.Keys.Where(name => name != ResponseKey).OrderBy(name => name, StringComparer.Ordinal), entries.Keys.OrderBy(name => name, StringComparer.Ordinal));
        var differences = new List<string>();
        foreach ((string name, string hash) in entries)
        {
            if (!string.Equals(baseline[name], hash, StringComparison.Ordinal))
            {
                differences.Add($"{name}: expected {baseline[name]}, actual {hash}");
            }
        }

        if (!string.Equals(baseline[ResponseKey], responseHash, StringComparison.Ordinal))
        {
            differences.Add($"{ResponseKey}: expected {baseline[ResponseKey]}, actual {responseHash}");
        }

        Assert.True(differences.Count == 0, $"The tools/list baseline {header} differs:{Environment.NewLine}{string.Join(Environment.NewLine, differences)}");
    }

    [Fact]
    public void TheBaselineHoldsBothToolSetsAndTheExecutionSetIsTheLargerOne()
    {
        Dictionary<string, Dictionary<string, string>> baseline = ReadBaseline();

        Assert.Contains(DefaultHeader, baseline.Keys);
        Assert.Contains(ExecutionHeader, baseline.Keys);
        Assert.True(baseline[ExecutionHeader].Count > baseline[DefaultHeader].Count);
        Assert.All(baseline.Values, section => Assert.Contains(ResponseKey, section.Keys));
    }
}

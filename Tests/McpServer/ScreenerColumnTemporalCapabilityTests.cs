using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer;
using StockAnalyzer.TestSupport;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Tools;
using Xunit.Abstractions;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>Column capability is admission metadata, not a promise of values or historical membership.</summary>
public sealed class ScreenerColumnTemporalCapabilityTests : IDisposable
{
    private static readonly IndicatorFactory Factory = new();
    private static readonly ScreenerCatalogProvider Provider = new();
    private static readonly ScreenerCatalog Catalog = new(Provider, Factory);
    private static readonly IndicatorCatalog Indicators = new(Factory, Provider);
    private readonly ServiceProvider _services;
    private readonly ScreenerConditionBinder _binder;
    private readonly ITestOutputHelper _output;

    public ScreenerColumnTemporalCapabilityTests(ITestOutputHelper output)
    {
        _output = output;
        IConfiguration configuration = new ConfigurationBuilder().Build();
        _services = new ServiceCollection().AddSingleton(configuration)
            .AddStockAnalyzerSettingsOptions(configuration)
            .AddSingleton<IStockAnalyzerSettings, StockAnalyzerSettings>().BuildServiceProvider();
        _binder = new(Indicators, new IndicatorSettingsBinder(Provider, Factory), Catalog,
            _services.GetRequiredService<IStockAnalyzerSettings>());
    }

    public void Dispose() => _services.Dispose();

    private static GetCapabilitiesTool Tool() => new(Indicators, Catalog);

    private static async Task<string> Call(string arguments)
    {
        using JsonDocument args = JsonDocument.Parse(arguments);
        var dispatcher = await McpTestSupport.InitializedAsync(new IMcpTool[] { Tool() });
        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", arguments))!;
        Assert.False(McpTestSupport.IsError(response));
        return McpTestSupport.Structured(response).GetRawText();
    }

    private static string ExpectedKind(ScreenerIndicatorSideConfig side)
        => ScreenerCatalog.ReadsFromBars(side) ? "barSeries"
            : ScreenerValueExtractor.IsFiledColumn(side) ? "filedPointInTime" : "currentContext";

    private static bool LegacyAccepts(ScreenerIndicatorSideConfig side)
        => ScreenerCatalog.ReadsFromBars(side) || ScreenerValueExtractor.IsFiledColumn(side);

    private static void AssertAdmission(bool expected, Action admission, string parameter)
    {
        if (expected)
        {
            admission();
        }
        else
        {
            ToolException error = Assert.Throws<ToolException>(admission);
            Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
            Assert.Equal(parameter, error.Parameter);
        }
    }

    [Fact]
    public async Task EveryEvaluableColumnHasOneClassificationWithLegacyOrderAndFields()
    {
        using JsonDocument response = JsonDocument.Parse(await Call("""{"includeIndicators":false,"includeScreenerCatalog":true}"""));
        JsonElement[] columns = response.RootElement.GetProperty("screener").GetProperty("columns").EnumerateArray().ToArray();
        Assert.Equal(Catalog.Columns.Select(c => c.Name), columns.Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(columns.Length, columns.Select(c => c.GetProperty("name").GetString()).Distinct().Count());
        var counts = new Dictionary<string, int>();
        foreach ((ScreenerCatalogName item, JsonElement column) in Catalog.Columns.Zip(columns))
        {
            ScreenerIndicatorSideConfig side = ScreenerCatalog.ColumnSide(Catalog.FindColumn(item.Name)!, 0);
            string kind = column.GetProperty("temporalKind").GetString()!;
            Assert.Equal(ExpectedKind(side), kind);
            Assert.Equal(LegacyAccepts(side), column.GetProperty("supportsAsOfDate").GetBoolean());
            Assert.Equal(item.Group, column.GetProperty("group").GetString());
            Assert.Equal(item.Description, column.GetProperty("description").GetString());
            string[] expectedProperties = item.IsText
                ? new[] { "name", "group", "description", "isText", "temporalKind", "supportsAsOfDate" }
                : new[] { "name", "group", "description", "temporalKind", "supportsAsOfDate" };
            Assert.Equal(expectedProperties, column.EnumerateObject().Select(p => p.Name));
            counts[kind] = counts.GetValueOrDefault(kind) + 1;
        }
        Assert.Equal(new[] { "barSeries", "currentContext", "filedPointInTime" }, counts.Keys.OrderBy(k => k, StringComparer.Ordinal));
        _output.WriteLine(JsonSerializer.Serialize(counts));
    }

    [Fact]
    public async Task CapabilitiesAgreeWithActualConditionAndRankAdmissionForEveryColumnAndCaseAlias()
    {
        using JsonDocument response = JsonDocument.Parse(await Call("""{"includeIndicators":false,"includeScreenerCatalog":true}"""));
        int checkedConditions = 0;
        int checkedRanks = 0;
        foreach (JsonElement column in response.RootElement.GetProperty("screener").GetProperty("columns").EnumerateArray())
        {
            string name = column.GetProperty("name").GetString()!;
            bool expected = column.GetProperty("supportsAsOfDate").GetBoolean();
            bool text = column.TryGetProperty("isText", out JsonElement textFlag) && textFlag.GetBoolean();
            foreach (string alias in new[] { name, "  " + name.ToLowerInvariant() + "  " })
            {
                string leaf = JsonSerializer.Serialize(new { left = new { column = alias }, comparison = "Equal", right = text ? (object)"x" : 0m });
                using JsonDocument tree = JsonDocument.Parse(leaf);
                BoundScreenerCondition bound = _binder.BindForRunScreener(tree.RootElement, "conditionTree");
                AssertAdmission(expected, () => _binder.RequireAsOfCompatible(bound.Leaves, false, "asOfDate"), "conditionTree.left.column");
                checkedConditions++;
                using JsonDocument sort = JsonDocument.Parse(JsonSerializer.Serialize(new { column = alias }));
                if (text || ScreenerCrossSectionalColumns.TryResolve(bound.Leaves[0].Entry.LeftHand, out _))
                {
                    ToolException error = Assert.Throws<ToolException>(() => _binder.BindSortSideForRunScreener(sort.RootElement, "sortBy"));
                    Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
                    Assert.False(expected);
                }
                else
                {
                    BoundSortSide ranked = _binder.BindSortSideForRunScreener(sort.RootElement, "sortBy");
                    AssertAdmission(expected, () => _binder.RequireAsOfCompatible(ranked, "asOfDate"), "sortBy.column");
                }
                checkedRanks++;
            }
        }
        _output.WriteLine($"Condition admission checks={checkedConditions}; rank admission checks={checkedRanks}; mismatch=0");
    }

    [Fact]
    public void TemplateSidesAndFiledMemberAliasesPreserveTheOriginalAdmissionPredicate()
    {
        // Template names use stored names and their derived DisplayName. Pin the old predicates, including conflicting names.
        string[] names = Catalog.Columns.Select(c => c.Name).Concat(ScreenerFiledColumns.All.Select(c => c.MemberName)).Distinct().ToArray();
        int checkedSides = 0;
        foreach (string name in names)
        {
            foreach (int slot in new[] { 0, 1, 2 })
            {
                var side = new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, Offset = 1 };
                string alias = " " + name.ToLowerInvariant() + " ";
                if (slot == 0) side.OutputName = alias;
                if (slot == 1) side.CustomDisplayName = alias;
                if (slot == 2) { side.CustomDisplayName = alias; side.OutputName = "Close"; }
                bool expected = LegacyAccepts(side);
                var leftEntry = new ScreenerIndicatorEntry { LeftHand = side, TargetMode = RightHandTargetMode.NumericValue, IsEnabled = true };
                var left = new[] { new ScreenerLeaf("L0", "entries[0]", leftEntry) };
                AssertAdmission(expected, () => _binder.RequireAsOfCompatible(left, true, "asOfDate"), "entries[0].leftHand");
                var rightEntry = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig(), RightHand = side, TargetMode = RightHandTargetMode.Indicator, IsEnabled = true };
                var right = new[] { new ScreenerLeaf("L0", "entries[0]", rightEntry) };
                AssertAdmission(expected, () => _binder.RequireAsOfCompatible(right, true, "asOfDate"), "entries[0].rightHand");
                checkedSides += 2;
            }
        }
        _output.WriteLine($"Template side/alias checks={checkedSides}; mismatch=0");
    }

    [Fact]
    public async Task OnlyExistingColumnRecordsExposeTheFieldsIncludingTheCatalogResource()
    {
        using JsonDocument response = JsonDocument.Parse(await Call("""{"includeIndicators":false,"includeScreenerCatalog":true}"""));
        using JsonDocument resource = JsonDocument.Parse(Tool().ScreenerCatalogJson());
        JsonElement screener = response.RootElement.GetProperty("screener");
        Assert.Equal(screener.GetRawText(), resource.RootElement.GetRawText());
        foreach (JsonElement column in screener.GetProperty("columns").EnumerateArray())
        {
            Assert.True(column.TryGetProperty("temporalKind", out _));
            Assert.True(column.TryGetProperty("supportsAsOfDate", out _));
            Assert.False(column.TryGetProperty("effectiveDate", out _));
        }
        foreach (string array in new[] { "prices", "criteria" })
            foreach (JsonElement item in screener.GetProperty(array).EnumerateArray())
            {
                Assert.False(item.TryGetProperty("temporalKind", out _));
                Assert.False(item.TryGetProperty("supportsAsOfDate", out _));
            }
    }

    [Fact]
    public async Task OmittedNullAndFalseCatalogRemainByteIdenticalAndHaveNoColumnMetadata()
    {
        string omitted = await Call("{}");
        Assert.Equal(omitted, await Call("""{"includeScreenerCatalog":false}"""));
        Assert.Equal(omitted, await Call("""{"includeScreenerCatalog":null}"""));
        Assert.DoesNotContain("temporalKind", omitted, StringComparison.Ordinal);
        Assert.DoesNotContain("supportsAsOfDate", omitted, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(omitted);
        Assert.False(document.RootElement.TryGetProperty("screener", out _));
    }

    [Fact]
    public async Task FiledConditionAliasAndRankRetainExactPointInTimeValues()
    {
        using ReadOnlyDataTreeFixture fixture = ReadOnlyDataTreeFixture.Create(400, "MSFT");
        string directory = Path.Combine(fixture.Root, "Fundamentals");
        Directory.CreateDirectory(directory);
        McpTestSupport.WriteParquet(Path.Combine(directory, "MSFT.facts.parquet"), """
            SELECT 1::INTEGER AS schema_version, 1::INTEGER AS mapping_version, 'MSFT' AS symbol,
                item, DATE '2023-01-01' AS period_start, DATE '2023-12-31' AS period_end,
                DATE '2023-12-31' AS split_basis_date, value::DECIMAL(28,4) AS value,
                'USD' AS unit, 'Consolidated' AS consolidation, 'USGAAP' AS standard,
                'EDGAR' AS source, doc_id, '10-K' AS form, 'us-gaap:' || item AS element,
                filed_date, TIMESTAMP '2024-04-02 00:00:00' AS ingested_at
            FROM (VALUES
                ('Revenue',400,'ORIGINAL',DATE '2024-02-15'),
                ('TotalAssets',1000,'ORIGINAL',DATE '2024-02-15'),
                ('Revenue',600,'RESTATED',DATE '2024-04-01'),
                ('TotalAssets',1200,'RESTATED',DATE '2024-04-01')
            ) AS t(item,value,doc_id,filed_date)
            """);
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build();
        using var log = new StringWriter();
        using McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(log));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        foreach ((string date, decimal expected) in new[] { ("2024-03-01", 400m), ("2024-05-01", 600m) })
        {
            string arguments = $$"""{"symbols":["MSFT"],"asOfDate":"{{date}}","conditionTree":{"left":{"column":"FiledRevenue"},"comparison":"GreaterThan","right":0},"sortBy":{"column":"Filed Revenue"},"includeMatchedValues":true}""";
            using JsonDocument response = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_run_screener", arguments))!;
            Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
            JsonElement result = McpTestSupport.Structured(response);
            _output.WriteLine(result.GetRawText());
            Assert.Equal(1, result.GetProperty("matchedSymbolCount").GetInt32());
            decimal condition = result.GetProperty("matchedValues").GetProperty("MSFT").GetProperty("L0").GetProperty("left").GetDecimal();
            decimal rank = result.GetProperty("ranking")[0].GetProperty("sortValue").GetDecimal();
            Assert.Equal(expected, condition);
            Assert.Equal(expected, rank);
            _output.WriteLine($"asOf={date}; expected={expected}; condition={condition}; rank={rank}; tolerance=0");
        }
    }

    [Theory]
    [InlineData("NotARealColumn")]
    [InlineData("Exchange Timezone")]
    public void UnknownAndUnevaluableColumnsRemainRejectedBeforeAdmission(string name)
    {
        using JsonDocument tree = JsonDocument.Parse(JsonSerializer.Serialize(new { left = new { column = name }, comparison = "Equal", right = 0 }));
        ToolException error = Assert.Throws<ToolException>(() => _binder.Bind(tree.RootElement, "conditionTree"));
        Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
        using JsonDocument sort = JsonDocument.Parse(JsonSerializer.Serialize(new { column = name }));
        Assert.Throws<ToolException>(() => _binder.BindSortSide(sort.RootElement, "sortBy"));
    }
}

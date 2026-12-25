using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>sa_get_capabilities and sa_get_settings: catalogue content against the registry, filters, errors, and the settings allow-list.</summary>
public sealed class CatalogToolsTests
{
    private static readonly IndicatorFactory Factory = new();
    private static readonly IndicatorCatalog Catalog = new(Factory, new ScreenerCatalogProvider());
    private static readonly ScreenerCatalog ScreenerCatalogForTests = new(new ScreenerCatalogProvider(), Factory);

    private static async Task<JsonDocument> CallCapabilitiesAsync(string argumentsJson = "{}", McpLimits? limits = null, bool compactDefaults = false)
    {
        McpMessageDispatcher dispatcher = await McpTestSupport.InitializedAsync(new IMcpTool[] { new GetCapabilitiesTool(Catalog, ScreenerCatalogForTests, compactDefaults: compactDefaults) }, limits);
        return (await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", argumentsJson))!;
    }

    private static JsonElement Indicator(JsonDocument response, string type)
        => McpTestSupport.Structured(response).GetProperty("indicators").EnumerateArray().Single(i => i.GetProperty("type").GetString() == type);

    private static JsonElement Parameter(JsonElement indicator, string name)
        => indicator.GetProperty("parameters").EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);

    // ---- sa_get_capabilities --------------------------------------------------------------------------------------

    [Fact]
    public async Task WithoutArgumentsTheListIsCompactAndOrderedByTypeName()
    {
        using var response = await CallCapabilitiesAsync();

        JsonElement result = McpTestSupport.Structured(response);
        JsonElement[] indicators = result.GetProperty("indicators").EnumerateArray().ToArray();
        Assert.Equal(indicators.Length, result.GetProperty("indicatorCount").GetInt32());
        Assert.Equal(Enum.GetValues<IndicatorType>().Distinct().Count(), indicators.Length);
        string[] names = indicators.Select(i => i.GetProperty("type").GetString()!).ToArray();
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), names);
        Assert.All(indicators, i =>
        {
            Assert.False(i.TryGetProperty("parameters", out _));
            Assert.False(i.TryGetProperty("outputSeriesNames", out _));
        });
        Assert.Equal("bars", result.GetProperty("periodUnit").GetString());
        Assert.False(result.GetProperty("compactDefaults").GetBoolean());
        Assert.Equal(new[] { "D1", "W1", "MN1" }, result.GetProperty("supportedTimeFrames").EnumerateArray().Select(t => t.GetString()).ToArray());
        Assert.Equal("Oscillator", Indicator(response, "RSI").GetProperty("category").GetString());
    }

    [Fact]
    public async Task CompactDefaultsDisclosureReflectsServerMode()
    {
        using var off = await CallCapabilitiesAsync(compactDefaults: false);
        using var on = await CallCapabilitiesAsync(compactDefaults: true);

        Assert.False(McpTestSupport.Structured(off).GetProperty("compactDefaults").GetBoolean());
        Assert.True(McpTestSupport.Structured(on).GetProperty("compactDefaults").GetBoolean());
    }

    [Fact]
    public async Task TheRegisteredFlagFollowsTheIndicatorRegistryExactly()
    {
        using var response = await CallCapabilitiesAsync();

        var registered = Factory.GetRegisteredTypes().Select(t => t.ToString()).ToHashSet(StringComparer.Ordinal);
        foreach (JsonElement indicator in McpTestSupport.Structured(response).GetProperty("indicators").EnumerateArray())
        {
            string type = indicator.GetProperty("type").GetString()!;
            Assert.Equal(registered.Contains(type), indicator.GetProperty("isRegistered").GetBoolean());
            if (!registered.Contains(type))
            {
                Assert.False(indicator.TryGetProperty("category", out _));
            }
        }

        Assert.NotEmpty(registered);
    }

    [Fact]
    public async Task AFilterIsCaseInsensitiveAndTurnsTheDetailsOn()
    {
        using var response = await CallCapabilitiesAsync("""{"indicatorTypeFilter":["rsi","MACD"]}""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(2, result.GetProperty("indicatorCount").GetInt32());

        JsonElement rsi = Indicator(response, "RSI");
        JsonElement period = Parameter(rsi, "Period");
        Assert.Equal("integer", period.GetProperty("type").GetString());
        Assert.Equal(14, period.GetProperty("default").GetInt32());
        Assert.Equal(1, period.GetProperty("min").GetInt32());
        Assert.Equal(10000, period.GetProperty("max").GetInt32());
        Assert.Equal(1000, period.GetProperty("guiMax").GetInt32());
        Assert.DoesNotContain("Simple Moving Average", period.GetProperty("description").GetString()); // the shared Period text must stay generic
        Assert.Equal(new[] { "RSI" }, rsi.GetProperty("outputSeriesNames").EnumerateArray().Select(n => n.GetString()).ToArray());
        Assert.Equal("percent_0_100", rsi.GetProperty("unit").GetString());
        Assert.Equal("percent_0_100", rsi.GetProperty("seriesUnits").GetProperty("RSI").GetString());
        Assert.False(rsi.GetProperty("isCrossTicker").GetBoolean());
        Assert.Equal("Allowed", rsi.GetProperty("backtestEligibility").GetString());

        JsonElement macd = Indicator(response, "MACD");
        Assert.Equal(new[] { "MacdLine", "Signal", "Histogram" }, macd.GetProperty("outputSeriesNames").EnumerateArray().Select(n => n.GetString()).ToArray());
        Assert.Equal("same_as_input", macd.GetProperty("unit").GetString());
        Assert.Equal("same_as_input", macd.GetProperty("seriesUnits").GetProperty("MacdLine").GetString());
        Assert.Equal("same_as_input", macd.GetProperty("seriesUnits").GetProperty("Signal").GetString());
        Assert.Equal("same_as_input", macd.GetProperty("seriesUnits").GetProperty("Histogram").GetString());
        Assert.Equal(new[] { 12, 26, 9 }, new[] { "ShortPeriod", "LongPeriod", "SignalPeriod" }.Select(n => Parameter(macd, n).GetProperty("default").GetInt32()).ToArray());
        JsonElement shortPeriod = Parameter(macd, "ShortPeriod");
        Assert.Equal(10000, shortPeriod.GetProperty("max").GetInt32());
        Assert.Equal(1000, shortPeriod.GetProperty("guiMax").GetInt32()); // the chart input is narrower than the hard range

        Assert.Empty(result.GetProperty("unitUndefined").EnumerateArray());
    }

    [Fact]
    public async Task IncludeDetailsFalseKeepsAFilteredListCompact()
    {
        using var response = await CallCapabilitiesAsync("""{"indicatorTypeFilter":["RSI"],"includeDetails":false}""");

        Assert.False(Indicator(response, "RSI").TryGetProperty("parameters", out _));
        Assert.False(Indicator(response, "RSI").TryGetProperty("defaultPriceSource", out _));
    }

    [Fact]
    public async Task Capabilities_IncludesDefaultPriceSourceOnlyInDetails_AndMatchesScreenerDefault()
    {
        using var compactResponse = await CallCapabilitiesAsync();
        foreach (JsonElement indicator in McpTestSupport.Structured(compactResponse).GetProperty("indicators").EnumerateArray())
        {
            Assert.False(indicator.TryGetProperty("defaultPriceSource", out _));
        }

        using var detailsResponse = await CallCapabilitiesAsync("""{"includeDetails":true}""");
        var provider = new ScreenerCatalogProvider();
        int nonCloseCount = 0;
        foreach (JsonElement indicator in McpTestSupport.Structured(detailsResponse).GetProperty("indicators").EnumerateArray())
        {
            string typeName = indicator.GetProperty("type").GetString()!;
            bool isRegistered = indicator.GetProperty("isRegistered").GetBoolean();
            if (!isRegistered)
            {
                Assert.False(indicator.TryGetProperty("defaultPriceSource", out _));
                continue;
            }

            IndicatorType type = Enum.Parse<IndicatorType>(typeName);
            CoreIndicatorSettings? expectedSettings = provider.GetDefaultSettings(type, Factory);
            Assert.NotNull(expectedSettings);
            string expectedSource = expectedSettings!.PriceSource.ToString();
            Assert.Equal(expectedSource, indicator.GetProperty("defaultPriceSource").GetString());
            if (!string.Equals(expectedSource, nameof(PriceType.Close), StringComparison.Ordinal))
            {
                nonCloseCount++;
            }
        }

        Assert.True(nonCloseCount > 0, "Expected at least one registered indicator with a non-Close defaultPriceSource.");
        Assert.Equal("Close", Indicator(detailsResponse, "SMA").GetProperty("defaultPriceSource").GetString());
    }

    [Fact]
    public async Task ACategoryKeepsOnlyThatCategory()
    {
        using var response = await CallCapabilitiesAsync("""{"category":"Oscillator"}""");

        JsonElement[] indicators = McpTestSupport.Structured(response).GetProperty("indicators").EnumerateArray().ToArray();
        Assert.All(indicators, i => Assert.Equal("Oscillator", i.GetProperty("category").GetString()));
        Assert.Contains(indicators, i => i.GetProperty("type").GetString() == "RSI");
        Assert.DoesNotContain(indicators, i => i.GetProperty("type").GetString() == "SMA");
    }

    [Theory]
    [InlineData("""{"indicatorTypeFilter":["RSI","NotAnIndicator"]}""", "indicatorTypeFilter[1]")]
    [InlineData("""{"indicatorTypeFilter":["5"]}""", "indicatorTypeFilter[0]")]
    public async Task AnUnknownTypeNameIsUnknownIndicatorNamingTheEntry(string argumentsJson, string parameter)
    {
        using var response = await CallCapabilitiesAsync(argumentsJson);

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(ToolErrorCodes.UnknownIndicator, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, McpTestSupport.Structured(response).GetProperty("param").GetString());
    }

    [Theory]
    [InlineData("""{"category":"Nonsense"}""", "category")]
    [InlineData("""{"indicatorTypeFilter":[]}""", "indicatorTypeFilter")]
    [InlineData("""{"surprise":1}""", "surprise")]
    public async Task ABadShapeIsInvalidArgument(string argumentsJson, string parameter)
    {
        using var response = await CallCapabilitiesAsync(argumentsJson);

        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, McpTestSupport.Structured(response).GetProperty("param").GetString());
    }

    [Fact]
    public async Task NonCausalAndUnsupportedIndicatorsAreFlaggedFromTheBacktestRules()
    {
        // Several types the backtest rule names are not registered; the check needs one that is.
        IndicatorType unsupported = BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes.First(Factory.IsRegistered);
        using var response = await CallCapabilitiesAsync($$"""{"indicatorTypeFilter":["Ichimoku","ZigZag","{{unsupported}}"]}""");

        JsonElement ichimoku = Indicator(response, "Ichimoku");
        Assert.Equal("Allowed", ichimoku.GetProperty("backtestEligibility").GetString());
        Assert.Equal(new[] { "ChikouSpan" }, ichimoku.GetProperty("nonCausalSeries").EnumerateArray().Select(n => n.GetString()).ToArray());

        JsonElement zigZag = Indicator(response, "ZigZag");
        Assert.Equal("NonCausal", zigZag.GetProperty("backtestEligibility").GetString());
        Assert.Equal(
            zigZag.GetProperty("outputSeriesNames").EnumerateArray().Select(n => n.GetString()).ToArray(),
            zigZag.GetProperty("nonCausalSeries").EnumerateArray().Select(n => n.GetString()).ToArray());
        Assert.NotEmpty(zigZag.GetProperty("outputSeriesNames").EnumerateArray());

        Assert.Equal("SynchronousCalculationUnsupported", Indicator(response, unsupported.ToString()).GetProperty("backtestEligibility").GetString());
    }

    [Fact]
    public async Task ScreenerEligibilityIsReportedBesideBacktestEligibility_AndBothAllowTheTwoSymbolTypes()
    {
        // G-1 / G1-T4b: the new field follows the Screener's rule. Two-symbol backtests (D-1): the Backtest runs these types too.
        IndicatorType[] twoSymbol = BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes
            .Where(type => Factory.IsRegistered(type) && Factory.Create(type) is ICrossTickerIndicator)
            .ToArray();
        Assert.Equal(15, twoSymbol.Length); // 11 earlier + the four two-symbol statistics of the DSL expansion run I-2

        string filter = string.Join(",", twoSymbol.Concat(new[] { IndicatorType.RSI, IndicatorType.Correlation, IndicatorType.CrossCorrelation, IndicatorType.RankCorrelation, IndicatorType.ZigZag }).Select(type => $"\"{type}\""));
        using var response = await CallCapabilitiesAsync($$"""{"indicatorTypeFilter":[{{filter}}]}""");

        foreach (IndicatorType type in twoSymbol)
        {
            JsonElement entry = Indicator(response, type.ToString());
            Assert.Equal("Allowed", entry.GetProperty("backtestEligibility").GetString());
            Assert.Equal("Allowed", entry.GetProperty("screenerEligibility").GetString());
            Assert.True(entry.GetProperty("isCrossTicker").GetBoolean());
        }

        foreach (IndicatorType type in BacktestIndicatorEligibility.CrossTickerUnsupportedTypes)
        {
            JsonElement entry = Indicator(response, type.ToString());
            Assert.Equal("Allowed", entry.GetProperty("backtestEligibility").GetString());
            Assert.Equal("Allowed", entry.GetProperty("screenerEligibility").GetString());
            Assert.True(entry.GetProperty("isCrossTicker").GetBoolean());
        }

        Assert.Equal("NonCausal", Indicator(response, "ZigZag").GetProperty("screenerEligibility").GetString());
        JsonElement rsiEntry = Indicator(response, "RSI");
        Assert.Equal("Allowed", rsiEntry.GetProperty("screenerEligibility").GetString());
        Assert.Equal(rsiEntry.GetProperty("backtestEligibility").GetString(), rsiEntry.GetProperty("screenerEligibility").GetString());
    }

    [Fact]
    public async Task TheCompactListKeepsItsFields_TheScreenerEligibilityIsADetail()
    {
        using var response = await CallCapabilitiesAsync();

        JsonElement rsi = Indicator(response, "RSI");
        Assert.True(rsi.TryGetProperty("backtestEligibility", out _));
        Assert.False(rsi.TryGetProperty("screenerEligibility", out _));
        Assert.False(rsi.TryGetProperty("unit", out _));
        Assert.False(rsi.TryGetProperty("seriesUnits", out _));
    }

    [Fact]
    public async Task DetailsEmitCanonicalUnitAndSeriesUnits_AndLeaveUnitUndefinedEmpty()
    {
        using var response = await CallCapabilitiesAsync("""{"includeDetails":true}""");
        JsonElement result = McpTestSupport.Structured(response);
        Assert.Empty(result.GetProperty("unitUndefined").EnumerateArray());

        foreach (JsonElement indicator in result.GetProperty("indicators").EnumerateArray())
        {
            bool isRegistered = indicator.GetProperty("isRegistered").GetBoolean();
            if (!isRegistered)
            {
                Assert.False(indicator.TryGetProperty("unit", out _));
                Assert.False(indicator.TryGetProperty("seriesUnits", out _));
                continue;
            }

            string unit = indicator.GetProperty("unit").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(unit));
            string[] seriesNames = indicator.GetProperty("outputSeriesNames").EnumerateArray().Select(s => s.GetString()!).ToArray();
            JsonElement seriesUnits = indicator.GetProperty("seriesUnits");
            Assert.Equal(JsonValueKind.Object, seriesUnits.ValueKind);

            string[] unitKeys = seriesUnits.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(seriesNames, unitKeys);
            string[] unitValues = seriesUnits.EnumerateObject().Select(p => p.Value.GetString()!).ToArray();
            Assert.All(unitValues, v =>
            {
                Assert.False(string.IsNullOrWhiteSpace(v));
                Assert.NotEqual(IndicatorOutputUnitCatalog.MixedUnitToken, v);
            });

            string[] distinct = unitValues.Distinct(StringComparer.Ordinal).ToArray();
            Assert.Equal(distinct.Length >= 2 ? IndicatorOutputUnitCatalog.MixedUnitToken : distinct[0], unit);
        }

        JsonElement map = Indicator(response, "LiquidityMap");
        Assert.Equal("mixed", map.GetProperty("unit").GetString());
        Assert.Equal(new[] { "BuyLevel:price", "SellLevel:price", "EqualHigh:boolean", "EqualLow:boolean", "Illiquidity:inverse_traded_value" },
            map.GetProperty("seriesUnits").EnumerateObject().Select(p => p.Name + ":" + p.Value.GetString()));
        Assert.Equal("dimensionless", Indicator(response, "AmihudIlliquidity").GetProperty("unit").GetString());

        JsonElement ssaCycle = Indicator(response, "SSACycle");
        Assert.Equal(IndicatorOutputUnitCatalog.MixedUnitToken, ssaCycle.GetProperty("unit").GetString());
        Assert.Equal("same_as_input", ssaCycle.GetProperty("seriesUnits").GetProperty("Cycle").GetString());
        Assert.Equal("same_as_input", ssaCycle.GetProperty("seriesUnits").GetProperty("InPhase").GetString());
        Assert.Equal("same_as_input", ssaCycle.GetProperty("seriesUnits").GetProperty("Quadrature").GetString());
        Assert.Equal("radians", ssaCycle.GetProperty("seriesUnits").GetProperty("Phase").GetString());
        Assert.Equal("bars", ssaCycle.GetProperty("seriesUnits").GetProperty("DominantPeriod").GetString());
    }

    [Fact]
    public async Task IncludeIndicatorsFalse_EmitsEmptyIndicatorArraysAndRejectsConflictingFilters()
    {
        using var omitted = await CallCapabilitiesAsync("{}");
        using var explicitTrue = await CallCapabilitiesAsync("""{"includeIndicators":true}""");
        Assert.Equal(McpTestSupport.Structured(omitted).GetRawText(), McpTestSupport.Structured(explicitTrue).GetRawText());

        using var suppressed = await CallCapabilitiesAsync("""{"includeIndicators":false,"includeScreenerCatalog":true}""");
        JsonElement result = McpTestSupport.Structured(suppressed);
        Assert.Equal(0, result.GetProperty("indicatorCount").GetInt32());
        Assert.Empty(result.GetProperty("indicators").EnumerateArray());
        Assert.Empty(result.GetProperty("unitUndefined").EnumerateArray());
        Assert.True(result.TryGetProperty("screener", out _));
        Assert.True(result.TryGetProperty("backtestOptimization", out _));
        Assert.True(result.TryGetProperty("execution", out _));

        foreach ((string args, string expectedParam) in new[]
        {
            ("""{"includeIndicators":false,"category":"Oscillator"}""", "category"),
            ("""{"includeIndicators":false,"indicatorTypeFilter":["RSI"]}""", "indicatorTypeFilter"),
            ("""{"includeIndicators":false,"includeDetails":true}""", "includeDetails"),
            ("""{"includeIndicators":false,"registeredOnly":true}""", "registeredOnly"),
        })
        {
            using var err = await CallCapabilitiesAsync(args);
            Assert.True(McpTestSupport.IsError(err));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(err));
            Assert.Equal(expectedParam, McpTestSupport.Structured(err).GetProperty("param").GetString());
        }
    }

    [Theory]
    [InlineData("MarketBreadth")]
    [InlineData("McClellanOscillator")]
    public async Task UniverseBreadthIndicators_AreAllowedInScreenerEligibilityWhileUnsupportedInBacktest(string typeName)
    {
        using var response = await CallCapabilitiesAsync($$"""{"indicatorTypeFilter":["{{typeName}}"]}""");

        JsonElement entry = Indicator(response, typeName);
        Assert.Equal("SynchronousCalculationUnsupported", entry.GetProperty("backtestEligibility").GetString());
        Assert.Equal("Allowed", entry.GetProperty("screenerEligibility").GetString());
        Assert.Contains("stockanalyzer://docs/tools/sa_get_capabilities", new GetCapabilitiesTool(Catalog, ScreenerCatalogForTests).Description, StringComparison.Ordinal);
        string doc = System.IO.File.ReadAllText(System.IO.Path.Combine(StockAnalyzer.TestSupport.TestRepositoryRoot.Find(), "docs", "MCP", "tools", "sa_get_capabilities.md"));
        Assert.Contains("universe breadth", doc, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EveryRegisteredIndicatorHasSeriesAndWellFormedParameters()
    {
        var knownTypes = new[]
        {
            IndicatorParameterReader.IntegerType, IndicatorParameterReader.NumberType, IndicatorParameterReader.BooleanType,
            IndicatorParameterReader.StringType, IndicatorParameterReader.EnumType, IndicatorParameterReader.ColorType,
        };

        foreach (IndicatorCatalogEntry entry in Catalog.Entries.Where(e => e.IsRegistered))
        {
            Assert.NotEmpty(entry.OutputSeriesNames);
            Assert.NotNull(entry.Category);
            Assert.False(string.IsNullOrWhiteSpace(entry.Unit));
            Assert.NotNull(entry.SeriesUnits);
            Assert.Equal(entry.OutputSeriesNames.Count, entry.SeriesUnits!.Count);
            Assert.Equal(entry.Parameters.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count(), entry.Parameters.Count);
            foreach (IndicatorParameterDescriptor parameter in entry.Parameters)
            {
                string where = $"{entry.Type}.{parameter.Name}";
                Assert.True(knownTypes.Contains(parameter.Type), $"{where} has the unhandled type {parameter.Type}.");
                if (parameter.Type is IndicatorParameterReader.IntegerType or IndicatorParameterReader.NumberType)
                {
                    Assert.True(parameter.Min is not null && parameter.Max is not null, $"{where} has no [CoreParameterRange].");
                    Assert.True(parameter.Min <= parameter.Max, $"{where} has an inverted range.");
                }

                if (parameter.Type == IndicatorParameterReader.EnumType)
                {
                    Assert.NotEmpty(parameter.AllowedValues!);
                    Assert.Contains(parameter.Default as string, parameter.AllowedValues!);
                }
            }
        }
    }

    [Fact]
    public void TheParameterReaderUsesTheSelectionRuleOfTheChartForm()
    {
        IReadOnlyList<IndicatorParameterDescriptor> parameters = IndicatorParameterReader.Read(new CoreMacdParameter());

        Assert.Equal(new[] { "ShortPeriod", "LongPeriod", "SignalPeriod" }, parameters.Select(p => p.Name).ToArray());
        Assert.All(parameters, p => Assert.NotNull(p.Description));
    }

    [Fact]
    public async Task AParameterlessIndicatorListsNoParameters()
    {
        using var response = await CallCapabilitiesAsync("""{"indicatorTypeFilter":["OBV"]}""");

        JsonElement obv = Indicator(response, "OBV");
        Assert.Equal(0, obv.GetProperty("parameters").GetArrayLength());
    }

    [Fact]
    public async Task TheFullDetailedCatalogueFitsTheResponseLimit()
    {
        using var response = await CallCapabilitiesAsync("""{"includeDetails":true}""");

        Assert.False(McpTestSupport.IsError(response));
        int bytes = JsonSerializer.SerializeToUtf8Bytes(McpTestSupport.Structured(response)).Length;
        Assert.True(bytes < new McpLimits().MaxResponseBytes, $"{bytes} bytes");
    }

    // ---- sa_get_settings ------------------------------------------------------------------------------------------

    private static IStockAnalyzerSettings CreateSettings(params (string Key, string Value)[] overrides)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(overrides.ToDictionary(o => o.Key, o => (string?)o.Value))
            .Build();
        return new ServiceCollection()
            .AddSingleton(configuration)
            .AddStockAnalyzerSettingsOptions(configuration)
            .AddSingleton<IStockAnalyzerSettings, StockAnalyzerSettings>()
            .BuildServiceProvider()
            .GetRequiredService<IStockAnalyzerSettings>();
    }

    private static async Task<JsonDocument> CallSettingsAsync(IStockAnalyzerSettings settings, string argumentsJson = "{}")
    {
        McpMessageDispatcher dispatcher = await McpTestSupport.InitializedAsync(new IMcpTool[] { new GetSettingsTool(settings) });
        return (await McpTestSupport.CallAsync(dispatcher, "sa_get_settings", argumentsJson))!;
    }

    [Fact]
    public void EverySettingIsEitherAllowedOrIntentionallyOmittedNeverBoth()
    {
        string[] all = McpSettingsExposure.InterfaceProperties.Select(p => p.Name).ToArray();
        string[] allowed = McpSettingsExposure.Allowed.Select(e => e.Property).ToArray();
        string[] omitted = McpSettingsExposure.IntentionallyOmitted.ToArray();

        Assert.Empty(allowed.Intersect(omitted, StringComparer.Ordinal));
        Assert.Equal(all.Order(StringComparer.Ordinal), allowed.Concat(omitted).Order(StringComparer.Ordinal));
        Assert.Equal(allowed.Length, allowed.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void NoAllowedSettingIsAStringWhoseNameSuggestsALocationOrACredential()
    {
        foreach (McpSettingsExposure.Entry entry in McpSettingsExposure.Allowed)
        {
            var property = typeof(IStockAnalyzerSettings).GetProperty(entry.Property)!;
            Assert.False(
                property.PropertyType == typeof(string) && McpSettingsExposure.ForbiddenNameRule.IsMatch(entry.Property),
                $"{entry.Property} is a string that looks like a path or a secret.");
        }

        // The rule really catches the names it exists for.
        string[] flagged = McpSettingsExposure.InterfaceProperties
            .Where(p => p.PropertyType == typeof(string) && McpSettingsExposure.ForbiddenNameRule.IsMatch(p.Name))
            .Select(p => p.Name)
            .ToArray();
        Assert.Contains(nameof(IStockAnalyzerSettings.PythonPath), flagged);
        Assert.Contains(nameof(IStockAnalyzerSettings.PredictionModelPath), flagged);
    }

    [Fact]
    public async Task TheReturnedValuesAreTheLiveSettingValues()
    {
        IStockAnalyzerSettings settings = CreateSettings();
        using var response = await CallSettingsAsync(settings);

        JsonElement sections = McpTestSupport.Structured(response).GetProperty("settings");
        Assert.Equal(McpSettingsExposure.Sections, sections.EnumerateObject().Select(s => s.Name).ToArray());
        Assert.Equal(settings.DefaultSymbol, sections.GetProperty("chart").GetProperty("defaultSymbol").GetString());
        Assert.Equal(settings.ScreenerMaxParallelism, sections.GetProperty("screener").GetProperty("maxParallelism").GetInt32());
        Assert.Equal(settings.ScreenerMaxConditionOffset, sections.GetProperty("screener").GetProperty("maxConditionOffset").GetInt32());
        Assert.Equal(settings.BacktestMaxConditionTreeDepth, sections.GetProperty("backtest").GetProperty("maxConditionTreeDepth").GetInt32());
        Assert.Equal(settings.BacktestMaxConditionTreeNodes, sections.GetProperty("backtest").GetProperty("maxConditionTreeNodes").GetInt32());
        Assert.Equal(settings.ZigzagThresholdPercent, sections.GetProperty("marketStructure").GetProperty("zigzagThresholdPercent").GetDecimal());
        Assert.Equal(settings.PredictionWindowSize, sections.GetProperty("prediction").GetProperty("windowSize").GetInt32());
        Assert.Equal(settings.PredictionFeatureMode.ToString(), sections.GetProperty("prediction").GetProperty("featureMode").GetString());
    }

    [Fact]
    public async Task AConfiguredValueReachesTheClient()
    {
        IStockAnalyzerSettings settings = CreateSettings(("Chart:DefaultSymbol", "7203.T"));
        using var response = await CallSettingsAsync(settings, """{"section":"chart"}""");

        Assert.Equal("7203.T", McpTestSupport.Structured(response).GetProperty("settings").GetProperty("chart").GetProperty("defaultSymbol").GetString());
    }

    [Fact]
    public async Task ASectionArgumentReturnsOnlyThatSectionAndAnUnknownOneIsRejected()
    {
        IStockAnalyzerSettings settings = CreateSettings();
        using var only = await CallSettingsAsync(settings, """{"section":"backtest"}""");
        using var unknown = await CallSettingsAsync(settings, """{"section":"python"}""");

        Assert.Equal(new[] { "backtest" }, McpTestSupport.Structured(only).GetProperty("settings").EnumerateObject().Select(s => s.Name).ToArray());
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(unknown));
        Assert.Equal("section", McpTestSupport.Structured(unknown).GetProperty("param").GetString());
    }

    [Fact]
    public async Task NothingThatLooksLikeALocationOrACredentialIsReturned()
    {
        IStockAnalyzerSettings settings = CreateSettings();
        using var response = await CallSettingsAsync(settings);

        string text = McpTestSupport.Structured(response).GetRawText();
        foreach (string omitted in McpSettingsExposure.IntentionallyOmitted)
        {
            Assert.DoesNotContain($"\"{TickerMetadataJson.JsonName(omitted)}\"", text);
        }

        Assert.DoesNotContain(":\\", text);
        Assert.DoesNotContain(AppContext.BaseDirectory, text, StringComparison.OrdinalIgnoreCase);
    }
}

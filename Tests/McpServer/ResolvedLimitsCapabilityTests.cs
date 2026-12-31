using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

public sealed class ResolvedLimitsCapabilityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExecutionDisclosureIsIndependentAndDoesNotChangeConfiguredLimitBytes(bool includeLimits, bool includeExecutionContracts)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        var configuration = McpTestSupport.DataTreeConfiguration(fixture);
        configuration["AiIntegration:MaxCalculatorExpressions"] = "7";
        configuration["AiIntegration:MaxCalculatorVariables"] = "9";
        configuration["AiIntegration:HostMemoryShareRatio"] = "0.25";
        using McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(configuration).Build(), new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument legacy = await InvokeAsync(runtime, """{"includeIndicators":false,"includeLimits":true}""");
        using JsonDocument result = await InvokeAsync(runtime, JsonSerializer.Serialize(new { includeIndicators = false, includeLimits, includeExecutionContracts }));
        JsonElement body = McpTestSupport.Structured(result);
        Assert.Equal(includeLimits, body.TryGetProperty("limits", out JsonElement limits));
        Assert.Equal(includeLimits, body.TryGetProperty("crossTickerAlignment", out JsonElement alignment));
        if (includeLimits) Assert.Equal("""{"maxGapBars":30}""", alignment.GetRawText());
        Assert.Equal(includeExecutionContracts, body.TryGetProperty("executionContracts", out JsonElement contracts));
        if (includeLimits) Assert.Equal(McpTestSupport.Structured(legacy).GetProperty("limits").GetRawText(), limits.GetRawText());
        if (includeExecutionContracts)
        {
            var profile = (StockAnalyzer.Core.Services.IPerformanceProfileService)runtime.Services.GetService(typeof(StockAnalyzer.Core.Services.IPerformanceProfileService))!;
            var coordinator = (StockAnalyzer.Core.Services.IResourceBudgetCoordinator)runtime.Services.GetService(typeof(StockAnalyzer.Core.Services.IResourceBudgetCoordinator))!;
            JsonElement host = contracts.GetProperty("readOnlyHost");
            var resources = profile.ResolveEffectiveResources();
            Assert.Equal(resources.MaxWorkingMemoryBudgetBytes.Value, host.GetProperty("workingMemoryBudgetBytes").GetInt64());
            Assert.Equal(resources.EffectiveParallelism.Value, host.GetProperty("effectiveParallelism").GetInt32());
            Assert.Equal(coordinator.EffectiveCeilingBytes, host.GetProperty("reservationCeilingBytes").GetInt64());
            Assert.Equal(0.25, host.GetProperty("hostMemoryShareRatio").GetDouble());
            Assert.Equal(0, coordinator.CurrentReservedBytes);
            Assert.Null(runtime.Services.GetService(typeof(StockAnalyzer.Core.Services.IDslExecutionService)));
        }
    }

    [Fact]
    public async Task OptInUsesLogicalSourcesAndAuthoritativeRangesWithoutExportingPaths()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        string appPath = Path.Combine(fixture.Root, McpServerComposition.ConfigurationFileName);
        string userPath = Path.Combine(fixture.Root, "user-overlay.json");
        await File.WriteAllTextAsync(appPath, JsonSerializer.Serialize(new
        {
            MarketDataSettings = fixture.Settings,
            AiIntegration = new
            {
                MaxReturnedMatches = 300,
                MaxScreenerSymbols = 850,
                MaxCandlesPerRequest = 6400,
                DefaultCandleCount = 500,
                HostMemoryShareRatio = 1.0,
                ChartImageFontFamily = "internal-font-name",
            },
        }));
        await File.WriteAllTextAsync(userPath, """
            {
              "AiIntegration": {
                "MaxReturnedMatches": 400,
                "HostMemoryShareRatio": 0.1
              }
            }
            """);
        IConfiguration configuration = McpServerComposition.LoadConfiguration(fixture.Root, userPath);
        using McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument omitted = await InvokeAsync(runtime, """{"includeIndicators":false}""");
        using JsonDocument explicitFalse = await InvokeAsync(runtime, """{"includeIndicators":false,"includeLimits":false}""");
        using JsonDocument explicitNull = await InvokeAsync(runtime, """{"includeIndicators":false,"includeLimits":null}""");
        JsonElement legacy = McpTestSupport.Structured(omitted);
        Assert.False(legacy.TryGetProperty("limits", out _));
        Assert.False(legacy.TryGetProperty("crossTickerAlignment", out _));
        Assert.Equal(legacy.GetRawText(), McpTestSupport.Structured(explicitFalse).GetRawText());
        Assert.Equal(legacy.GetRawText(), McpTestSupport.Structured(explicitNull).GetRawText());

        using JsonDocument response = await InvokeAsync(runtime, """{"includeIndicators":false,"includeLimits":true}""");
        JsonElement body = McpTestSupport.Structured(response);
        Assert.Equal(0, body.GetProperty("indicators").GetArrayLength());
        Assert.Equal(0, body.GetProperty("unitUndefined").GetArrayLength());
        JsonElement limits = body.GetProperty("limits");
        Assert.Equal(400, limits.GetProperty("MaxReturnedMatches").GetProperty("effectiveValue").GetInt32());
        Assert.Equal(200, limits.GetProperty("MaxReturnedMatches").GetProperty("default").GetInt32());
        Assert.Equal("userSettings", limits.GetProperty("MaxReturnedMatches").GetProperty("source").GetString());
        Assert.Equal(850, limits.GetProperty("MaxScreenerSymbols").GetProperty("effectiveValue").GetInt32());
        Assert.Equal("appsettings", limits.GetProperty("MaxScreenerSymbols").GetProperty("source").GetString());
        Assert.Equal("default", limits.GetProperty("MaxBreadthSymbols").GetProperty("source").GetString());
        Assert.Equal(6400, limits.GetProperty("DefaultCandleCount").GetProperty("max").GetInt32());

        JsonElement host = limits.GetProperty("HostMemoryShareRatio");
        Assert.Equal(1.0, host.GetProperty("effectiveValue").GetDouble());
        Assert.Equal(1.0, host.GetProperty("max").GetDouble());
        Assert.Equal(0.1, host.GetProperty("min").GetDouble());
        Assert.Equal(0.5, host.GetProperty("default").GetDouble());
        Assert.Equal("ratio", host.GetProperty("unit").GetString());
        Assert.Equal("appsettingsOnly", host.GetProperty("scope").GetString());
        Assert.Equal("appsettings", host.GetProperty("source").GetString());
        Assert.DoesNotContain("internal-font-name", body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("user-overlay.json", body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("DailyDataPath", body.GetRawText(), StringComparison.Ordinal);

        string[] actual = limits.EnumerateObject().Select(entry => entry.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(actual.Length, actual.Distinct(StringComparer.Ordinal).Count());
        string[] expected = typeof(McpLimits).GetProperties().Select(property => property.Name)
            .Where(name => !McpLimitsSnapshot.NonNumericKeys.Contains(name)).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, actual);
        Assert.All(McpLimitsSnapshot.NonNumericKeys, name => Assert.False(limits.TryGetProperty(name, out _)));
    }

    [Fact]
    public async Task AnExplicitZeroIsReportedAsOverrideAndRelatedRangesFollowValidatedInputs()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        Dictionary<string, string?> configuration = McpTestSupport.DataTreeConfiguration(fixture);
        configuration["AiIntegration:MaxReturnedWarnings"] = "0";
        configuration["AiIntegration:DefaultNormalizationBars"] = "22";
        configuration["AiIntegration:MinBarsToRenderNormalized"] = "12";
        using McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(configuration).Build(), new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument response = await InvokeAsync(runtime, """{"includeIndicators":false,"includeLimits":true}""");
        JsonElement limits = McpTestSupport.Structured(response).GetProperty("limits");
        JsonElement warnings = limits.GetProperty("MaxReturnedWarnings");
        Assert.Equal(0, warnings.GetProperty("effectiveValue").GetInt32());
        Assert.Equal("override", warnings.GetProperty("source").GetString());
        Assert.Equal(22, limits.GetProperty("MinBarsToRenderNormalized").GetProperty("max").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishedPeerRangesMatchStartupValidationWithOtherKeysFixed(bool customize)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        var input = McpTestSupport.DataTreeConfiguration(fixture);
        if (customize)
        {
            (string Key, int Value)[] overrides =
            [
                (nameof(McpLimits.MaxCandlesPerRequest), 1200),
                (nameof(McpLimits.DefaultCandleCount), 510),
                (nameof(McpLimits.MaxOutputTailBars), 700),
                (nameof(McpLimits.DefaultOutputTailBars), 205),
                (nameof(McpLimits.ToolTimeoutSeconds), 8),
                (nameof(McpLimits.HeavyToolTimeoutSeconds), 12),
                (nameof(McpLimits.MaxTickersPerPage), 650),
                (nameof(McpLimits.DefaultTickerPageSize), 123),
                (nameof(McpLimits.MaxChartImageWidth), 320),
                (nameof(McpLimits.DefaultChartImageWidth), 320),
                (nameof(McpLimits.MinCompactImageWidthPx), 320),
                (nameof(McpLimits.MaxChartImageHeight), 240),
                (nameof(McpLimits.DefaultChartImageHeight), 240),
                (nameof(McpLimits.MinCompactImageHeightPx), 240),
                // This valid maximum exceeds MaxCandlesPerRequest: the image's runtime clipping is not a startup relation.
                (nameof(McpLimits.MaxChartImageBars), 1600),
                (nameof(McpLimits.DefaultChartImageBars), 1100),
                (nameof(McpLimits.MaxPairSpreadSeriesBars), 330),
                (nameof(McpLimits.DefaultPairSpreadSeriesBars), 315),
                (nameof(McpLimits.MinBarsToRenderNormalized), 35),
                (nameof(McpLimits.DefaultNormalizationBars), 35),
            ];
            foreach ((string key, int value) in overrides)
            {
                input[$"{McpLimits.SectionName}:{key}"] = value.ToString(CultureInfo.InvariantCulture);
            }
        }

        IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(input).Build();
        using McpServerRuntime runtime = McpServerComposition.Create(config, new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument response = await InvokeAsync(runtime, """{"includeIndicators":false,"includeLimits":true}""");
        JsonElement limits = McpTestSupport.Structured(response).GetProperty("limits");
        string[] coupled =
        [
            nameof(McpLimits.MaxCandlesPerRequest), nameof(McpLimits.DefaultCandleCount),
            nameof(McpLimits.MaxOutputTailBars), nameof(McpLimits.DefaultOutputTailBars),
            nameof(McpLimits.ToolTimeoutSeconds), nameof(McpLimits.HeavyToolTimeoutSeconds),
            nameof(McpLimits.MaxTickersPerPage), nameof(McpLimits.DefaultTickerPageSize),
            nameof(McpLimits.MaxChartImageWidth), nameof(McpLimits.DefaultChartImageWidth), nameof(McpLimits.MinCompactImageWidthPx),
            nameof(McpLimits.MaxChartImageHeight), nameof(McpLimits.DefaultChartImageHeight), nameof(McpLimits.MinCompactImageHeightPx),
            nameof(McpLimits.MaxChartImageBars), nameof(McpLimits.DefaultChartImageBars),
            nameof(McpLimits.MaxPairSpreadSeriesBars), nameof(McpLimits.DefaultPairSpreadSeriesBars),
            nameof(McpLimits.MinBarsToRenderNormalized), nameof(McpLimits.DefaultNormalizationBars),
        ];

        var mismatches = new List<string>();
        var standard = new McpLimits();
        foreach (string key in coupled)
        {
            var property = typeof(McpLimits).GetProperty(key)!;
            bool Accepts(int value)
            {
                var candidate = config.GetSection(McpLimits.SectionName).Get<McpLimits>() ?? new McpLimits();
                property.SetValue(candidate, value);
                try
                {
                    McpLimitsContract.Validate(candidate);
                    return true;
                }
                catch (McpLimitsException)
                {
                    return false;
                }
            }

            JsonElement entry = limits.GetProperty(key);
            int minimum = entry.GetProperty("min").GetInt32();
            int maximum = entry.GetProperty("max").GetInt32();
            int value = entry.GetProperty("effectiveValue").GetInt32();
            Assert.Equal((int)property.GetValue(standard)!, entry.GetProperty("default").GetInt32());
            Assert.InRange(value, minimum, maximum);
            foreach ((string side, int trial, bool expected) in new[]
            {
                ("minimum - 1", checked(minimum - 1), false), ("minimum", minimum, true),
                ("maximum", maximum, true), ("maximum + 1", checked(maximum + 1), false),
            })
            {
                bool accepted = Accepts(trial);
                if (accepted != expected)
                {
                    mismatches.Add($"{key} {side} ({trial}): the startup validator accepted={accepted}, expected={expected}.");
                }
            }
        }

        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches));
        if (customize)
        {
            JsonElement lightTime = limits.GetProperty(nameof(McpLimits.ToolTimeoutSeconds));
            Assert.Equal(60, lightTime.GetProperty("default").GetInt32());
            Assert.Equal(12, lightTime.GetProperty("max").GetInt32());
            JsonElement configuredWidth = limits.GetProperty(nameof(McpLimits.DefaultChartImageWidth));
            Assert.Equal(320, configuredWidth.GetProperty("min").GetInt32());
            Assert.Equal(320, configuredWidth.GetProperty("max").GetInt32());
            Assert.Equal(1600, limits.GetProperty(nameof(McpLimits.MaxChartImageBars)).GetProperty("effectiveValue").GetInt32());
        }
    }


    [Fact]
    public async Task LookbackOffsetListCountIsNotABarDistance()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        var input = McpTestSupport.DataTreeConfiguration(fixture);
        using McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(input).Build(), new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument response = await InvokeAsync(runtime, """{"includeIndicators":false,"includeLimits":true}""");
        JsonElement limits = McpTestSupport.Structured(response).GetProperty("limits");
        Assert.Equal("count", limits.GetProperty(nameof(McpLimits.MaxLookbackOffsets)).GetProperty("unit").GetString());
        Assert.Equal("bars", limits.GetProperty(nameof(McpLimits.MaxForwardBars)).GetProperty("unit").GetString());
    }

    [Theory]
    [InlineData(0.099)]
    [InlineData(1.001)]
    public void OutOfBandHostShareStillFailsAtStartup(double ratio)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(fixture);
        values["AiIntegration:HostMemoryShareRatio"] = FormattableString.Invariant($"{ratio}");
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        McpLimitsException failure = Assert.Throws<McpLimitsException>(
            () => McpServerComposition.Create(config, new LogSink(new StringWriter())));
        Assert.Equal("HostMemoryShareRatio", failure.Key);
    }

    [Fact]
    public async Task NumericJsonNullInUserOverlayPreservesThePinnedBindingFailure()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        string appPath = Path.Combine(fixture.Root, McpServerComposition.ConfigurationFileName);
        string userPath = Path.Combine(fixture.Root, "user-overlay.json");
        await File.WriteAllTextAsync(appPath, """{"AiIntegration":{"MaxScreenerSymbols":850}}""");
        await File.WriteAllTextAsync(userPath, """{"AiIntegration":{"MaxScreenerSymbols":null}}""");
        IConfiguration configuration = McpServerComposition.LoadConfiguration(fixture.Root, userPath);

        // The pinned .NET 8 JSON provider exposes this leaf as empty, unlike an absent key.
        Assert.Equal(string.Empty, configuration["AiIntegration:MaxScreenerSymbols"]);
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(
            () => McpServerComposition.Create(configuration, new LogSink(new StringWriter())));
        Assert.Contains("AiIntegration:MaxScreenerSymbols", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HostAlignmentSettingsAffectOnlyTheOptInSibling()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        var values = McpTestSupport.DataTreeConfiguration(fixture);
        using var standard = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new LogSink(TextWriter.Null));
        values["CrossTickerAlignment:MaxGapBars"] = "1";
        using var configured = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new LogSink(TextWriter.Null));
        await standard.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        await configured.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using var omitted = await InvokeAsync(standard, """{"includeIndicators":false}""");
        foreach (string args in new[] { """{"includeIndicators":false}""", """{"includeIndicators":false,"includeLimits":false}""" })
        {
            using var same = await InvokeAsync(configured, args);
            Assert.Equal(omitted.RootElement.GetRawText(), same.RootElement.GetRawText());
        }
        const string requested = """{"includeIndicators":false,"includeLimits":true}""";
        using var a = await InvokeAsync(standard, requested);
        using var b = await InvokeAsync(configured, requested);
        var first = McpTestSupport.Structured(a);
        var second = McpTestSupport.Structured(b);
        Assert.Equal("""{"maxGapBars":30}""", first.GetProperty("crossTickerAlignment").GetRawText());
        Assert.Equal("""{"maxGapBars":1}""", second.GetProperty("crossTickerAlignment").GetRawText());
        Assert.Equal(first.GetProperty("limits").GetRawText(), second.GetProperty("limits").GetRawText());
    }

    [Fact]
    public async Task FullDetailedCatalogWithOptInAlignmentStaysWithinTheConfiguredResponseBudget()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(3, "AAPL");
        using var runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build(),
            new LogSink(TextWriter.Null));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using var response = await InvokeAsync(runtime, """{"includeDetails":true,"includeLimits":true}""");
        var body = McpTestSupport.Structured(response);
        Assert.Equal(30, body.GetProperty("crossTickerAlignment").GetProperty("maxGapBars").GetInt32());
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(response.RootElement.GetRawText()) < new McpLimits().MaxResponseBytes);
    }

    private static async Task<JsonDocument> InvokeAsync(McpServerRuntime runtime, string args)
    {
        JsonDocument? response = await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_get_capabilities", args);
        Assert.NotNull(response);
        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        return response;
    }
}

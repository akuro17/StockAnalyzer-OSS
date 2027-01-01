using System.IO;
using System.Text.Json;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

public sealed class ExecutionContractCapabilityTests
{
    private static GetCapabilitiesTool Tool(Func<McpExecutionContractSnapshot>? source = null)
    {
        var factory = new IndicatorFactory();
        var provider = new ScreenerCatalogProvider();
        return new GetCapabilitiesTool(new IndicatorCatalog(factory, provider), new ScreenerCatalog(provider, factory),
            null, false, null, source);
    }

    private static async Task<string> Invoke(GetCapabilitiesTool tool, string args)
    {
        using var json = JsonDocument.Parse(args);
        return await tool.InvokeAsync(json.RootElement, CancellationToken.None);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OmittedFalseAndNullDoNotResolveDisclosureOrChangeLegacyBytes(bool indicators)
    {
        string indicatorFlag = indicators ? "true" : "false";
        string legacy = await Invoke(Tool(), $$"""{"includeIndicators":{{indicatorFlag}}}""");
        var tool = Tool(() => throw new InvalidOperationException("Disclosure must remain lazy."));
        Assert.Equal(legacy, await Invoke(tool, $$"""{"includeIndicators":{{indicatorFlag}}}"""));
        foreach (string value in new[] { "false", "null" })
        {
            Assert.Equal(legacy, await Invoke(tool,
                $$"""{"includeIndicators":{{indicatorFlag}},"includeExecutionContracts":{{value}}}"""));
        }
        Assert.Equal(Tool().IndicatorCatalogJson(), tool.IndicatorCatalogJson());
        Assert.Equal(Tool().ScreenerCatalogJson(), tool.ScreenerCatalogJson());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("\"true\"")]
    [InlineData("[]")]
    [InlineData("{}")]
    public async Task InvalidFlagIsRefusedBeforeResolvingHost(string value)
    {
        var tool = Tool(() => throw new InvalidOperationException("Must not be resolved."));
        var dispatcher = await McpTestSupport.InitializedAsync(new[] { tool });
        using var response = (await McpTestSupport.CallAsync(dispatcher, tool.Name,
            $$"""{"includeExecutionContracts":{{value}}}"""))!;
        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
    }

    [Fact]
    public async Task LegacyConstructorRefusesUnavailableDisclosureRatherThanInventingResources()
    {
        ToolException error = await Assert.ThrowsAsync<ToolException>(() => Invoke(Tool(),
            """{"includeIndicators":false,"includeExecutionContracts":true}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, error.Code);
        Assert.Contains("did not supply", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportsExactOwnersScaledHostAndExplicitCeilingWithoutExpandingEvaluator(bool expanded)
    {
        var profile = new ObservedProfile(expanded);
        var host = new ReadOnlyPerformanceProfileService(profile, 0.25);
        var limits = new McpLimits { MaxCalculatorExpressions = 7, MaxCalculatorVariables = 9, HostMemoryShareRatio = 0.25 };
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 1234567);
        var tool = Tool(() => new McpExecutionContractSnapshot(limits, host, coordinator));
        using var json = JsonDocument.Parse(await Invoke(tool, """{"includeIndicators":false,"includeExecutionContracts":true}"""));
        Assert.Equal(1, profile.Resolutions);
        Assert.Equal(0, coordinator.CurrentReservedBytes);
        JsonElement contract = json.RootElement.GetProperty("executionContracts");
        Keys(contract, "schemaVersion", "dsl", "readOnlyHost");
        Assert.Equal(1, contract.GetProperty("schemaVersion").GetInt32());
        JsonElement dsl = contract.GetProperty("dsl");
        Keys(dsl, "tool", "mode", "profileExpandedSupported", "profileSettingsApplied", "arithmetic", "limits");
        Assert.Equal("sa_evaluate_expressions", dsl.GetProperty("tool").GetString());
        Assert.Equal("StandardContract", dsl.GetProperty("mode").GetString());
        Assert.False(dsl.GetProperty("profileExpandedSupported").GetBoolean());
        Assert.False(dsl.GetProperty("profileSettingsApplied").GetBoolean());
        Assert.Equal(EvaluateExpressionsTool.ArithmeticContract, dsl.GetProperty("arithmetic").GetString());
        Assert.Contains("System.Decimal", dsl.GetProperty("arithmetic").GetString(), StringComparison.Ordinal);
        Assert.Contains("ToDecimalOrNull", dsl.GetProperty("arithmetic").GetString(), StringComparison.Ordinal);
        CalculatorLimits standard = CalculatorLimits.Default;
        var expected = new Dictionary<string, int>
        {
            ["maxExpressionsPerCall"] = limits.MaxCalculatorExpressions,
            ["maxCombinedInputVariables"] = limits.MaxCalculatorVariables,
            ["maxInputElementsPerArray"] = DslArrayArena.MaxArrayLength,
            ["maxTotalInputArrayElements"] = EvaluateExpressionsTool.TotalInputArrayElementsLimit,
            ["maxExpressionChars"] = standard.MaxExpressionChars,
            ["maxTokens"] = standard.MaxTokens,
            ["maxNestingDepth"] = standard.MaxNestingDepth,
            ["maxIntegerExponent"] = standard.MaxIntegerExponent,
            ["maxFunctionArguments"] = standard.MaxFunctionArguments,
            ["maxStatisticalFunctionArguments"] = standard.MaxStatisticalFunctionArguments,
            ["maxVariadicFunctionArguments"] = standard.MaxVariadicFunctionArguments,
            ["maxArrayLiteralElements"] = standard.MaxArrayLiteralElements,
            ["maxArrayLength"] = standard.MaxArrayLength,
            ["maxArenaElements"] = standard.MaxArenaElements,
            ["maxExecutionOps"] = standard.MaxExecutionOps,
            ["maxStandardMatrixDimension"] = DslLinearAlgebraMath.MaxMatrixDim,
            ["maxStandardMonteCarloSamples"] = DslMonteCarloMath.MaxSamples,
        };
        JsonElement actual = dsl.GetProperty("limits");
        Keys(actual, expected.Keys.ToArray());
        var shape = standard.GetGeneralMatrixShapeLimits();
        int axis = actual.GetProperty("maxStandardMatrixDimension").GetInt32();
        int length = actual.GetProperty("maxArrayLength").GetInt32();
        int derived = Math.Min(axis, (int)Math.Sqrt(length));
        Assert.Equal((shape.EffectiveMaxArrayLength, shape.MaxAxisLength, shape.MaxSquareDimension, 256L),
            (length, axis, derived, (long)derived * derived));
        foreach (var (name, value) in expected)
        {
            Assert.Equal(value, actual.GetProperty(name).GetInt32());
            Assert.Contains(name, McpExecutionContractSnapshot.SchemaDescription, StringComparison.Ordinal);
        }
        JsonElement resource = contract.GetProperty("readOnlyHost");
        Keys(resource, "appliesTo", "profileResourceSettingsApplied", "workingMemoryBudgetBytes", "reservationCeilingBytes",
            "effectiveParallelism", "hostMemoryShareRatio", "reservationScope", "availabilityGuaranteed");
        Assert.Equal("profileAwareReadOnlyCoreOperationsExcludingMcpExpressionEvaluator", resource.GetProperty("appliesTo").GetString());
        Assert.True(resource.GetProperty("profileResourceSettingsApplied").GetBoolean());
        Assert.Equal(256L * 1024 * 1024, resource.GetProperty("workingMemoryBudgetBytes").GetInt64());
        Assert.Equal(1234567, resource.GetProperty("reservationCeilingBytes").GetInt64());
        Assert.Equal(2, resource.GetProperty("effectiveParallelism").GetInt32());
        Assert.Equal(0.25, resource.GetProperty("hostMemoryShareRatio").GetDouble());
        Assert.Equal("processLocalEstimatedWorkingMemory", resource.GetProperty("reservationScope").GetString());
        Assert.False(resource.GetProperty("availabilityGuaranteed").GetBoolean());
        Assert.DoesNotContain("DO_NOT_DISCLOSE", contract.GetRawText(), StringComparison.Ordinal);
        foreach (JsonProperty field in resource.EnumerateObject())
            Assert.Contains(field.Name, McpExecutionContractSnapshot.SchemaDescription, StringComparison.Ordinal);

        var evaluator = new EvaluateExpressionsTool(limits);
        using var args = JsonDocument.Parse("""{"expressions":[{"name":"value","expression":"0.1+0.2"}]}""");
        using var result = JsonDocument.Parse(await evaluator.InvokeAsync(args.RootElement, CancellationToken.None));
        Assert.Equal(0.3m, result.RootElement.GetProperty("results")[0].GetProperty("value").GetDecimal());
        Assert.Equal(1, profile.Resolutions); // neither evaluator nor discovery schedules or resolves additional work
    }

    [Fact]
    public async Task SuccessiveObservationsReflectChangesWithoutGuaranteeingAdmission()
    {
        var profile = new ObservedProfile(false);
        var host = new ReadOnlyPerformanceProfileService(profile, 0.25);
        var coordinator = new ObservedCoordinator(() => Assert.Equal(1, profile.Resolutions));
        var tool = Tool(() => new McpExecutionContractSnapshot(new McpLimits { HostMemoryShareRatio = 0.25 }, host, coordinator));
        using var first = JsonDocument.Parse(await Invoke(tool, """{"includeExecutionContracts":true}"""));
        Assert.Equal(1, coordinator.Reads);
        profile.Resolutions = 0;
        profile.BudgetBytes = 65L * 1024 * 1024 + 123;
        coordinator.Ceiling = 55;
        using var second = JsonDocument.Parse(await Invoke(tool, """{"includeExecutionContracts":true}"""));
        JsonElement resources = second.RootElement.GetProperty("executionContracts").GetProperty("readOnlyHost");
        Assert.Equal(DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes, resources.GetProperty("workingMemoryBudgetBytes").GetInt64());
        Assert.Equal(55, resources.GetProperty("reservationCeilingBytes").GetInt64());
        Assert.Equal(2, coordinator.Reads);
    }

    [Fact]
    public async Task CorruptSyntheticProfileIsNeverBackedUpOrMutatedByDiscovery()
    {
        string root = Path.Combine(Path.GetTempPath(), "cps02-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, PerformanceProfile.ConfigFileName);
        try
        {
            await File.WriteAllTextAsync(path, "{broken");
            var profile = PerformanceProfileService.CreateForReadOnlyHost(path);
            var host = new ReadOnlyPerformanceProfileService(profile, 0.25);
            using var coordinator = new ResourceBudgetCoordinator(host);
            var tool = Tool(() => new McpExecutionContractSnapshot(new McpLimits { HostMemoryShareRatio = 0.25 }, host, coordinator));
            await Invoke(tool, """{"includeIndicators":false,"includeExecutionContracts":true}""");
            Assert.Equal("{broken", await File.ReadAllTextAsync(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetDirectories(root));
            Assert.Equal(0, coordinator.CurrentReservedBytes);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task PersistedSyntheticProfileToggleLeavesDslAndArithmeticBytesIdentical()
    {
        string root = Path.Combine(Path.GetTempPath(), "cps02-profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, PerformanceProfile.ConfigFileName);
        try
        {
            var writer = PerformanceProfileService.CreateFromConfigPath(path);
            string? previousDsl = null;
            string? previousResult = null;
            foreach (bool expanded in new[] { false, true })
            {
                await writer.CreateCustomProfileAsync("synthetic-only", null,
                    writer.ActiveProfile.Parameters with { ExpandedDslEnabled = expanded }, setActive: true);
                string before = await File.ReadAllTextAsync(path);
                var reader = PerformanceProfileService.CreateForReadOnlyHost(path);
                var host = new ReadOnlyPerformanceProfileService(reader, 0.25);
                Assert.Equal(expanded, host.ResolveEffectiveResources().ExpandedDslEnabled.Value);
                using var coordinator = new ResourceBudgetCoordinator(host);
                var limits = new McpLimits { HostMemoryShareRatio = 0.25 };
                var tool = Tool(() => new McpExecutionContractSnapshot(limits, host, coordinator));
                using var result = JsonDocument.Parse(await Invoke(tool, """{"includeExecutionContracts":true}"""));
                string dsl = result.RootElement.GetProperty("executionContracts").GetProperty("dsl").GetRawText();
                using var args = JsonDocument.Parse("""{"expressions":[{"name":"value","expression":"0.1+0.2"}]}""");
                string arithmetic = await new EvaluateExpressionsTool(limits).InvokeAsync(args.RootElement, CancellationToken.None);
                if (previousDsl is not null) Assert.Equal(previousDsl, dsl);
                if (previousResult is not null) Assert.Equal(previousResult, arithmetic);
                previousDsl = dsl;
                previousResult = arithmetic;
                Assert.Equal(before, await File.ReadAllTextAsync(path));
                Assert.Equal(0, coordinator.CurrentReservedBytes);
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("expressions")]
    [InlineData("variables")]
    [InlineData("perArray")]
    [InlineData("totalArrays")]
    [InlineData("characters")]
    public async Task DisclosedInputBoundsAcceptExactAndRejectOneOverBeforeEvaluation(string boundary)
    {
        var limits = new McpLimits { MaxCalculatorExpressions = 3, MaxCalculatorVariables = 5 };
        var evaluator = new EvaluateExpressionsTool(limits);
        foreach (bool over in new[] { false, true })
        {
            var expressions = new[] { new { name = "resultValue", expression = "1" } };
            var vars = new Dictionary<string, decimal>();
            var arrays = new Dictionary<string, decimal[]>();
            int extra = over ? 1 : 0;
            switch (boundary)
            {
                case "expressions": expressions = Enumerable.Range(0, limits.MaxCalculatorExpressions + extra).Select(i => new { name = "e" + i, expression = over ? "unknownName" : "1" }).ToArray(); break;
                case "variables":
                    vars = Enumerable.Range(0, limits.MaxCalculatorVariables - 1 + extra).ToDictionary(i => "v" + i, _ => 1m);
                    arrays["a"] = [];
                    break;
                case "perArray": arrays["a"] = new decimal[DslArrayArena.MaxArrayLength + extra]; break;
                case "totalArrays":
                    for (int i = 0; i < EvaluateExpressionsTool.TotalInputArrayElementsLimit / DslArrayArena.MaxArrayLength; i++) arrays["a" + i] = new decimal[DslArrayArena.MaxArrayLength];
                    arrays["tail"] = new decimal[extra];
                    break;
                case "characters": expressions = [new { name = "resultValue", expression = "1" + new string(' ', CalculatorLimits.Default.MaxExpressionChars - 1 + extra) }]; break;
            }
            using var request = JsonDocument.Parse(JsonSerializer.Serialize(new { expressions, variables = vars, arrayVariables = arrays }));
            if (over)
            {
                ToolException error = await Assert.ThrowsAsync<ToolException>(() => evaluator.InvokeAsync(request.RootElement, CancellationToken.None));
                Assert.Equal(ToolErrorCodes.LimitExceeded, error.Code);
            }
            else
            {
                using var result = JsonDocument.Parse(await evaluator.InvokeAsync(request.RootElement, CancellationToken.None));
                Assert.Equal(expressions.Length, result.RootElement.GetProperty("okCount").GetInt32());
                Assert.Equal(0, result.RootElement.GetProperty("errorCount").GetInt32());
            }
        }
    }

    [Theory]
    [InlineData(null, "1")]
    [InlineData(null, "2")]
    [InlineData(null, "null")]
    [InlineData("false", "1")]
    [InlineData("false", "2")]
    [InlineData("false", "null")]
    [InlineData("null", "1")]
    [InlineData("true", "0")]
    [InlineData("true", "3")]
    [InlineData("true", "1.5")]
    [InlineData("true", "2.0")]
    [InlineData("true", "\"2\"")]
    [InlineData("true", "null")]
    [InlineData("true", "false")]
    public async Task TypedVersionRejectsExplicitUnsupportedCombinationsBeforeHostResolution(string? include, string version)
    {
        var tool = Tool(() => throw new InvalidOperationException("Invalid input must not resolve host."));
        var dispatcher = await McpTestSupport.InitializedAsync(new[] { tool });
        string flag = include is null ? "" : $"\"includeExecutionContracts\":{include},";
        string args = $$"""{"includeIndicators":false,{{flag}}"executionContractsSchemaVersion":{{version}}}""";
        using var response = (await McpTestSupport.CallAsync(dispatcher, tool.Name, args))!;
        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
    }

    [Fact]
    public async Task ExplicitVersionOnePreservesOmittedVersionBytesAndLegacySecondRead()
    {
        var profile = new ObservedProfile(false);
        var host = new ReadOnlyPerformanceProfileService(profile, 0.25);
        using var coordinator = new ResourceBudgetCoordinator(host);
        var tool = Tool(() => new McpExecutionContractSnapshot(new McpLimits { HostMemoryShareRatio = 0.25 }, host, coordinator));
        string before = await Invoke(tool, """{"includeExecutionContracts":true,"includeIndicators":false}""");
        string explicitOne = await Invoke(tool, """{"includeExecutionContracts":true,"includeIndicators":false,"executionContractsSchemaVersion":1}""");
        Assert.Equal(before, explicitOne);
        Assert.Equal(4, profile.Resolutions);
        using var args = JsonDocument.Parse(tool.InputSchemaJson);
        JsonElement version = args.RootElement.GetProperty("properties").GetProperty("executionContractsSchemaVersion");
        Assert.Equal("integer", version.GetProperty("type").GetString());
        Assert.False(version.TryGetProperty("default", out _));
        Assert.Equal(1, version.GetProperty("minimum").GetInt32());
        Assert.Equal(2, version.GetProperty("maximum").GetInt32());
    }

    [Fact]
    public async Task TypedObservationUsesActualRatioAndUnclampedExplicitCeilingOnce()
    {
        var profile = new ObservedProfile(true);
        var host = new ReadOnlyPerformanceProfileService(profile, 0.25);
        const long ceiling = 900_000_000;
        using var coordinator = new ResourceBudgetCoordinator(host, explicitCeilingBytes: ceiling);
        Assert.True(coordinator.TryAcquire(43, out var lease));
        using (lease!)
        {
            var limits = new McpLimits { HostMemoryShareRatio = 0.75 };
            var tool = Tool(() => new McpExecutionContractSnapshot(limits, host, coordinator));
            using var json = JsonDocument.Parse(await Invoke(tool, TypedCall));
            var typed = json.RootElement.GetProperty("executionContractsV2");
            Assert.False(json.RootElement.TryGetProperty("executionContracts", out _));
            Keys(typed, "schemaVersion", "observationId", "dsl", "readOnlyHost");
            Assert.Equal(2, typed.GetProperty("schemaVersion").GetInt32());
            Assert.Matches("^obs-[0-9a-f]{12}-[1-9][0-9]*$", typed.GetProperty("observationId").GetString()!);
            var resource = typed.GetProperty("readOnlyHost");
            Assert.Equal(256 * 1024 * 1024, resource.GetProperty("workingMemoryBudgetBytes").GetInt64());
            Assert.Equal(ceiling, resource.GetProperty("reservationCeilingBytes").GetInt64());
            Assert.Equal(2, resource.GetProperty("effectiveParallelism").GetInt32());
            Assert.Equal(0.25, resource.GetProperty("hostMemoryShareRatio").GetDouble());
            Assert.True(resource.GetProperty("profileResourceSettingsApplied").GetBoolean());
            Assert.False(resource.GetProperty("availabilityGuaranteed").GetBoolean());
            Assert.Equal(1, profile.Resolutions);
            Assert.Equal(43, coordinator.CurrentReservedBytes);

            using var legacy = JsonDocument.Parse(await Invoke(tool, """{"includeIndicators":false,"includeExecutionContracts":true}"""));
            Assert.Equal(legacy.RootElement.GetProperty("executionContracts").GetProperty("dsl").GetRawText(),
                typed.GetProperty("dsl").GetRawText());
        }
    }

    [Fact]
    public async Task TypedObservationDoesNotReadReplacementGettersOrAnyUnrelatedProfile()
    {
        var inner = new ObservedProfile(false);
        var host = new ReadOnlyPerformanceProfileService(inner);
        var replacement = new ObservedCoordinator(() => throw new InvalidOperationException("Independently read ceiling."));
        using var mismatch = new ResourceBudgetCoordinator(new ReadOnlyPerformanceProfileService(inner));
        var unavailable = new[]
        {
            Tool(),
            Tool(() => new McpExecutionContractSnapshot(new McpLimits(), host, replacement)),
            Tool(() => new McpExecutionContractSnapshot(new McpLimits(), inner, mismatch)),
            Tool(() => new McpExecutionContractSnapshot(new McpLimits(), host, mismatch))
        };
        foreach (var tool in unavailable)
        {
            ToolException error = await Assert.ThrowsAsync<ToolException>(() => Invoke(tool, TypedCall));
            Assert.Equal(ToolErrorCodes.DataUnavailable, error.Code);
        }
        Assert.Equal(0, replacement.Reads);
        Assert.Equal(0, inner.Resolutions);
    }

    [Fact]
    public async Task ConcurrentObservationIdsNeverRepeatAndEachCallResolvesOnce()
    {
        var profile = new ObservedProfile(false);
        var host = new ReadOnlyPerformanceProfileService(profile);
        using var coordinator = new ResourceBudgetCoordinator(host);
        var tool = Tool(() => new McpExecutionContractSnapshot(new McpLimits(), host, coordinator));
        var observations = await Task.WhenAll(Enumerable.Range(0, 96).Select(_ => Task.Run(async () =>
        {
            using var result = JsonDocument.Parse(await Invoke(tool, TypedCall));
            var body = result.RootElement.GetProperty("executionContractsV2");
            var hostJson = body.GetProperty("readOnlyHost");
            Assert.Equal(ResourceBudgetCoordinator.CeilingFor(hostJson.GetProperty("workingMemoryBudgetBytes").GetInt64()),
                hostJson.GetProperty("reservationCeilingBytes").GetInt64());
            return body.GetProperty("observationId").GetString()!;
        })));
        Assert.Equal(96, observations.Distinct(StringComparer.Ordinal).Count());
        Assert.Single(observations.Select(id => id[..id.LastIndexOf('-')]).Distinct(StringComparer.Ordinal));
        Assert.Equal(96, profile.Resolutions);
        Assert.Equal(0, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public void SequenceExhaustionDoesNotWrapOrReuseAnIdentifier()
    {
        long sequence = long.MaxValue - 1;
        Assert.Equal(long.MaxValue, McpExecutionContractSnapshot.AdvanceObservationSequence(ref sequence));
        var refusal = Assert.Throws<ToolException>(() => McpExecutionContractSnapshot.AdvanceObservationSequence(ref sequence));
        Assert.Equal(ToolErrorCodes.DataUnavailable, refusal.Code);
        Assert.Equal(long.MaxValue, sequence);
    }

    [Fact]
    public async Task GeneralMatrixFailuresRemainIsolatedAndDocumented()
    {
        using var args = JsonDocument.Parse("""
            {"expressions":[{"name":"badmul","expression":"mat_mul([1],17,1,[1],1,1)"},
             {"name":"badtranspose","expression":"mat_transpose([1],17,1)"},{"name":"ok","expression":"2+3"}]}
            """);
        using var json = JsonDocument.Parse(await new EvaluateExpressionsTool(new McpLimits()).InvokeAsync(args.RootElement, CancellationToken.None));
        var rows = json.RootElement.GetProperty("results");
        const string suffix = "requested=17x1, elements=17, maxAxis=16, maxArrayElements=512, maxSquare=16, maxSquareElements=256";
        foreach (int i in new[] { 0, 1 })
        {
            Assert.Equal("DOMAIN_ERROR", rows[i].GetProperty("errorCode").GetString());
            Assert.EndsWith(suffix, rows[i].GetProperty("errorMessage").GetString());
        }
        Assert.Equal(5m, rows[2].GetProperty("value").GetDecimal());

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "StockAnalyzer.sln"))) root = root.Parent;
        Assert.NotNull(root);
        string reference = File.ReadAllText(Path.Combine(root!.FullName, "docs", "MCP", "tools", "sa_evaluate_expressions.md"));
        string common = reference.Split("## Common Errors")[1].Split("\n## ")[0];
        Assert.Contains(suffix, common, StringComparison.Ordinal);
        Assert.Contains("General matrix functions", common, StringComparison.Ordinal);
        Assert.DoesNotContain("Only `mat_mul`", common, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("future consideration", common, StringComparison.OrdinalIgnoreCase);
    }

    private const string TypedCall =
        """{"includeIndicators":false,"includeExecutionContracts":true,"executionContractsSchemaVersion":2}""";

    private static void Keys(JsonElement obj, params string[] keys)
        => Assert.Equal(keys.OrderBy(x => x, StringComparer.Ordinal), obj.EnumerateObject().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal));

    private sealed class ObservedCoordinator(Action onRead) : IResourceBudgetCoordinator
    {
        public long Ceiling = 123;
        public int Reads;
        public long EffectiveCeilingBytes { get { onRead(); Reads++; return Ceiling; } }
        public long CurrentReservedBytes => throw new InvalidOperationException("Discovery cannot read active reservations.");
        public bool TryAcquire(long estimatedBytes, out IDisposable? lease) => throw new InvalidOperationException("No admission during discovery.");
        public ValueTask<IDisposable> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken = default) => throw new InvalidOperationException("No work during discovery.");
    }

    private sealed class ObservedProfile(bool expanded) : IPerformanceProfileService
    {
        public int Resolutions;
        public long BudgetBytes = 1024L * 1024 * 1024 + 123;
        public ResolvedPerformanceResources ResolveEffectiveResources(PerformanceExecutionOverrides? overrides = null)
        {
            Resolutions++;
            return new("DO_NOT_DISCLOSE_ID", "DO_NOT_DISCLOSE_NAME", new(8, EffectiveResourceSource.PerformanceProfile),
                new(BudgetBytes, EffectiveResourceSource.PerformanceProfile), new(0, EffectiveResourceSource.PerformanceProfile),
                new(expanded, EffectiveResourceSource.PerformanceProfile), new(90000, EffectiveResourceSource.PerformanceProfile),
                new(32, EffectiveResourceSource.PerformanceProfile), new(32768, EffectiveResourceSource.PerformanceProfile),
                new(8192, EffectiveResourceSource.PerformanceProfile), new(2000, EffectiveResourceSource.PerformanceProfile),
                new(10000, EffectiveResourceSource.PerformanceProfile), new(1024, EffectiveResourceSource.PerformanceProfile));
        }
        public HardwareCapabilitySnapshot CapabilitySnapshot => throw new NotSupportedException();
        public DynamicResourceBoundsSet Bounds => throw new NotSupportedException();
        public IReadOnlyList<PerformanceProfile> BuiltInPresets => throw new NotSupportedException();
        public IReadOnlyList<PerformanceProfile> CustomProfiles => throw new NotSupportedException();
        public IReadOnlyList<PerformanceProfile> AllProfiles => throw new NotSupportedException();
        public PerformanceProfile ActiveProfile => throw new NotSupportedException();
        public string? LastLoadError => throw new NotSupportedException();
        public long StartupGpuResourceSizeBytes => throw new NotSupportedException();
        public bool RequiresRestartForGpuChange => throw new NotSupportedException();
        public event EventHandler<PerformanceProfile>? ActiveProfileChanged { add { } remove { } }
        public PerformanceValidationResult Validate(PerformanceProfileParameters parameters) => throw new NotSupportedException();
        public Task SelectProfileAsync(string profileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PerformanceProfile> CreateCustomProfileAsync(string displayName, string? basePresetId, PerformanceProfileParameters parameters, bool setActive = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PerformanceProfile> UpdateCustomProfileAsync(string profileId, string displayName, PerformanceProfileParameters parameters, bool setActive = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteCustomProfileAsync(string profileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PerformanceProfile> SaveDraftAsync(string sourceProfileId, string? customDisplayName, PerformanceProfileParameters draftParameters, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ResetToStandardPresetAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}

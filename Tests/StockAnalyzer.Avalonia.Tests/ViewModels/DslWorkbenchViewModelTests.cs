using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Moq;
using StockAnalyzer.Avalonia.Converters;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Avalonia.Views.Controls;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.ReadOnly.Search;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("LocalizationSharedState")]
public sealed class DslWorkbenchViewModelTests
{
    [Fact]
    public async Task EffectiveDate_IsOptInAndExportsDatesAndCaveatOnlyWithBoundResults()
    {
        var provider = new WorkbenchExternalProvider();
        using var vm = EffectiveDateWorkbench(provider);
        Assert.True(vm.CanUseEffectiveDate);
        Assert.False(vm.EffectiveDateEnabled);
        vm.ExpressionRows[0].ExpressionText = "2+2";
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.Equal(4m, vm.ExpressionRows[0].ScalarValue);
        Assert.Equal(0, provider.Calls);
        Assert.False(vm.HasEffectiveDateResults);

        AddEffectiveDate(vm, "relation");
        Assert.Single(vm.EffectiveDateBindings);
        Assert.Equal(0, provider.Calls);
        vm.ExpressionRows[0].ExpressionText = "relation * 2";
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.Equal(0.5m, vm.ExpressionRows[0].ScalarValue);
        Assert.True(vm.HasEffectiveDateResults);
        Assert.Contains("ratio", vm.EffectiveDateResultSummary, StringComparison.Ordinal);
        Assert.Contains("2026-04-01", vm.EffectiveDateResultSummary, StringComparison.Ordinal);
        Assert.Contains("2026-03-31", vm.EffectiveDateResultSummary, StringComparison.Ordinal);
        Assert.Equal(1, provider.Calls);

        string dir = Path.Combine(Path.GetTempPath(), $"sa_pit_exp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string csv = Path.Combine(dir, "result.csv");
            string json = Path.Combine(dir, "result.json");
            Assert.False(await vm.ExportResultsToFileAsync(csv));
            Assert.False(File.Exists(csv));
            Assert.True(await vm.ExportResultsToFileAsync(json), vm.ImportExportMessage);
            using (JsonDocument result = JsonDocument.Parse(await File.ReadAllTextAsync(json)))
            {
                JsonElement provenance = result.RootElement.GetProperty("effectiveDatePit");
                Assert.Equal("Effective-Date PIT", provenance.GetProperty("classification").GetString());
                Assert.Contains("March 31 but published May 15", provenance.GetProperty("availabilityCaveat").GetString()!, StringComparison.Ordinal);
                JsonElement binding = Assert.Single(provenance.GetProperty("bindings").EnumerateArray());
                Assert.Equal("2026-04-01", binding.GetProperty("requestedEffectiveDate").GetString());
                Assert.Equal("2026-03-31", binding.GetProperty("selectedEffectiveDate").GetString());
                Assert.False(binding.TryGetProperty("publicationDate", out _));
                JsonElement row = Assert.Single(result.RootElement.GetProperty("results").EnumerateArray());
                Assert.Equal("relation * 2", row.GetProperty("expression").GetString());
                Assert.Equal(0.5m, row.GetProperty("scalarValue").GetDecimal());
            }

            vm.EffectiveDateEnabled = false;
            vm.ExpressionRows[0].ExpressionText = "3+3";
            await vm.RunBatchCommand.ExecuteAsync(null);
            Assert.Equal(6m, vm.ExpressionRows[0].ScalarValue);
            Assert.False(vm.HasEffectiveDateResults);
            Assert.Equal(1, provider.Calls);
            Assert.True(await vm.ExportResultsToFileAsync(csv), vm.ImportExportMessage);
            Assert.True(await vm.ExportResultsToFileAsync(json), vm.ImportExportMessage);
            using JsonDocument legacy = JsonDocument.Parse(await File.ReadAllTextAsync(json));
            Assert.False(legacy.RootElement.TryGetProperty("effectiveDatePit", out _));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task EffectiveDate_UsesCoreVariableAdmissionBeforeAnyExternalReads()
    {
        var provider = new WorkbenchExternalProvider();
        using var vm = EffectiveDateWorkbench(provider);
        AddEffectiveDate(vm, "external");
        for (int i = 0; i < CalculatorLimits.DefaultMaxInputVariables; i++)
        {
            vm.ScalarVariables.Add(new DslScalarVariableItem { Name = $"v{i}", ValueText = "0" });
        }

        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.True(vm.HasBudgetExceededWarning);
        Assert.Contains("51", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("50", vm.StatusMessage, StringComparison.Ordinal);
        Assert.False(vm.HasEffectiveDateResults);

        vm.ScalarVariables.Clear();
        vm.ScalarVariables.Add(new DslScalarVariableItem { Name = "external", ValueText = "0" });
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.False(vm.HasBudgetExceededWarning);
        Assert.Contains("duplicate", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task EffectiveDate_UsesStandalonePurposeAndExistingCancellation()
    {
        var blocked = new BlockingEffectiveDateService();
        using var vm = new DslWorkbenchViewModel(new DslExecutionService(), effectiveDateExecutionService: blocked);
        AddEffectiveDate(vm, "external");
        Task run = vm.RunBatchCommand.ExecuteAsync(null);
        var request = await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DslEffectiveDatePurpose.StandaloneWorkbench, request.Purpose);
        Assert.Single(request.Bindings);
        vm.CancelBatchCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.IsRunning);
        Assert.Contains("cancelled", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.HasEffectiveDateResults);
    }

    [Theory]
    [InlineData("expression")]
    [InlineData("scalar")]
    [InlineData("array")]
    [InlineData("date")]
    [InlineData("dateForm")]
    [InlineData("toggle")]
    public async Task EffectiveDate_StaleResultCannotBeDisplayedOrExportedAfterInputChanges(string edit)
    {
        var provider = new WorkbenchExternalProvider();
        using var vm = EffectiveDateWorkbench(provider);
        AddEffectiveDate(vm, "external");
        vm.ScalarVariables.Add(new DslScalarVariableItem { Name = "amount", ValueText = "2" });
        vm.ExpressionRows[0].ExpressionText = "external+amount";
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.Equal(2.25m, vm.ExpressionRows[0].ScalarValue);
        Assert.True(vm.HasEffectiveDateResults);

        switch (edit)
        {
            case "expression": vm.ExpressionRows[0].ExpressionText = "external+amount+1"; break;
            case "scalar": vm.ScalarVariables[0].ValueText = "3"; break;
            case "array": vm.ArrayVariables.Add(new DslArrayVariableItem("seq", new[] { 1m, 2m })); break;
            case "date":
                vm.EffectiveDateAsOfText = "2026-04-09";
                var binding = vm.EffectiveDateBindings[0];
                vm.EffectiveDateBindings[0] = binding with { Lookup = binding.Lookup with { AsOf = new(2026, 4, 9) } };
                break;
            case "dateForm": vm.EffectiveDateAsOfText = "2026-04-09"; break;
            case "toggle": vm.EffectiveDateEnabled = false; break;
            default: throw new InvalidOperationException(edit);
        }

        Assert.False(vm.HasEffectiveDateResults);
        Assert.False(vm.ExpressionRows[0].HasEvaluated);
        string path = Path.Combine(Path.GetTempPath(), $"sa_pit_stale_{Guid.NewGuid():N}.json");
        try
        {
            Assert.False(await vm.ExportResultsToFileAsync(path));
            Assert.False(File.Exists(path));
            Assert.Contains("run", vm.ImportExportMessage, StringComparison.OrdinalIgnoreCase);
            if (edit == "toggle") vm.ExpressionRows[0].ExpressionText = "3+3";
            await vm.RunBatchCommand.ExecuteAsync(null);
            Assert.True(await vm.ExportResultsToFileAsync(path), vm.ImportExportMessage);
            using var exported = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.Equal(edit != "toggle", exported.RootElement.TryGetProperty("effectiveDatePit", out var pit));
            JsonElement row = Assert.Single(exported.RootElement.GetProperty("results").EnumerateArray());
            Assert.Equal(vm.ExpressionRows[0].ExpressionText, row.GetProperty("expression").GetString());
            Assert.Equal(edit switch { "expression" or "scalar" => 3.25m, "toggle" => 6m, _ => 2.25m },
                row.GetProperty("scalarValue").GetDecimal());
            if (edit != "toggle")
            {
                string requestedDate = edit == "date" ? "2026-04-09" : "2026-04-01";
                Assert.Equal(requestedDate, Assert.Single(pit.GetProperty("bindings").EnumerateArray())
                    .GetProperty("requestedEffectiveDate").GetString());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EffectiveDate_StaleInflightResultIsRejectedEvenWhenTheInputWasRestored()
    {
        var provider = new WorkbenchExternalProvider();
        using var vm = EffectiveDateWorkbench(provider);
        AddEffectiveDate(vm, "external");
        var item = new DslScalarVariableItem { Name = "amount", ValueText = "2" };
        vm.ScalarVariables.Add(item);
        vm.ExpressionRows[0].ExpressionText = "external+amount";
        await vm.RunBatchCommand.ExecuteAsync(null);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Override = async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return WorkbenchExternalProvider.VerifiedResult;
        };

        Task run = vm.RunBatchCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            item.ValueText = "3";
            item.ValueText = "2";
        }
        finally
        {
            release.TrySetResult();
        }

        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.HasEffectiveDateResults);
        Assert.False(vm.ExpressionRows[0].HasEvaluated);
        Assert.Contains("again", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        provider.Override = null;
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.Equal(2.25m, vm.ExpressionRows[0].ScalarValue);
        Assert.True(vm.HasEffectiveDateResults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EffectiveDate_StalePreviousSuccessIsNotExportableAfterFailureOrCancellation(bool cancel)
    {
        var provider = new WorkbenchExternalProvider();
        using var vm = EffectiveDateWorkbench(provider);
        AddEffectiveDate(vm, "external");
        vm.ExpressionRows[0].ExpressionText = "external";
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.True(vm.HasEffectiveDateResults);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Override = async (_, ct) =>
        {
            entered.TrySetResult();
            if (cancel) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new ExternalSearchDatasetLookupResult(ExternalDatasetLookupStatus.DataSourceUnreadable, ExternalDatasetValueKind.None);
        };

        Task run = vm.RunBatchCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cancel) vm.CancelBatchCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.HasEffectiveDateResults);
        Assert.False(vm.ExpressionRows[0].HasEvaluated);
        string path = Path.Combine(Path.GetTempPath(), $"sa_pit_failed_{Guid.NewGuid():N}.json");
        try
        {
            Assert.False(await vm.ExportResultsToFileAsync(path));
            Assert.False(File.Exists(path));
            provider.Override = null;
            await vm.RunBatchCommand.ExecuteAsync(null);
            Assert.True(await vm.ExportResultsToFileAsync(path), vm.ImportExportMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EffectiveDate_ExpressionFailureCannotExportPriorEvidence()
    {
        var provider = new WorkbenchExternalProvider();
        using var vm = EffectiveDateWorkbench(provider);
        AddEffectiveDate(vm, "external");
        vm.ExpressionRows[0].ExpressionText = "external";
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.True(vm.HasEffectiveDateResults);

        vm.ExpressionRows[0].ExpressionText = "external/0";
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.True(vm.ExpressionRows[0].HasEvaluated);
        Assert.False(vm.ExpressionRows[0].IsOk);
        Assert.False(vm.HasEffectiveDateResults);
        string path = Path.Combine(Path.GetTempPath(), $"sa_pit_row_error_{Guid.NewGuid():N}.json");
        try
        {
            Assert.False(await vm.ExportResultsToFileAsync(path));
            Assert.False(File.Exists(path));
            vm.ExpressionRows[0].ExpressionText = "external+1";
            await vm.RunBatchCommand.ExecuteAsync(null);
            Assert.Equal(1.25m, vm.ExpressionRows[0].ScalarValue);
            Assert.True(await vm.ExportResultsToFileAsync(path), vm.ImportExportMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static DslWorkbenchViewModel EffectiveDateWorkbench(WorkbenchExternalProvider provider)
    {
        var source = new Mock<IReadOnlyMarketDataSource>(MockBehavior.Strict);
        source.Setup(api => api.GetVerifiedRegisteredTickersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "7203-T" });
        return new DslWorkbenchViewModel(new DslExecutionService(externalDatasetProvider: provider, registeredTickerSource: source.Object));
    }

    private static void AddEffectiveDate(DslWorkbenchViewModel vm, string name)
    {
        vm.EffectiveDateEnabled = true;
        vm.EffectiveDateVariableName = name;
        vm.EffectiveDateSymbol = "7203.T";
        vm.EffectiveDateDataset = KnowledgeExternalDatasetProvider.SearchRelationsDataset;
        vm.EffectiveDateField = "outbound_max:supplier:ratio";
        vm.EffectiveDateAsOfText = "2026-04-01";
        vm.AddEffectiveDateBindingCommand.Execute(null);
    }

    private sealed class BlockingEffectiveDateService : IDslEffectiveDateExecutionService
    {
        public TaskCompletionSource<DslEffectiveDateExecutionRequest> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<DslEffectiveDateExecutionResult> EvaluateWithEffectiveDateAsync(
            DslEffectiveDateExecutionRequest request, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult(request);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Expected cancellation");
        }
    }

    private sealed class WorkbenchExternalProvider : IExternalSearchDatasetProvider
    {
        public static ExternalSearchDatasetLookupResult VerifiedResult => new(
            ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal, 0.25m, "ratio",
            EffectiveAsOf: new DateOnly(2026, 3, 31));

        public int Calls { get; private set; }
        public Func<ExternalSearchDatasetLookupRequest, CancellationToken, ValueTask<ExternalSearchDatasetLookupResult>>? Override { get; set; }

        public ValueTask<ExternalSearchDatasetLookupResult> TryGetValueAsync(
            in ExternalSearchDatasetLookupRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Override is { } read ? read(request, cancellationToken) : ValueTask.FromResult(VerifiedResult);
        }
    }

    private sealed class StubDataService : IDataService
    {
        private readonly Func<string, IReadOnlyList<CandleData>> _factory;

        public StubDataService(Func<string, IReadOnlyList<CandleData>> factory) => _factory = factory;

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => LoadCandlesAsync(symbol, timeFrame, count, includePartialBar: false, CancellationToken.None);

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count, bool includePartialBar, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_factory(symbol));
        }
    }

    private sealed class LowMemoryStubProfileService : IPerformanceProfileService
    {
        private readonly long _budgetBytes;
        private readonly ResolvedPerformanceResources _resources;

        public LowMemoryStubProfileService(long budgetBytes)
        {
            _budgetBytes = budgetBytes;
            _resources = new ResolvedPerformanceResources(
                ActiveProfileId: "low-mem",
                ActiveProfileName: "LowMem",
                EffectiveParallelism: new ResourceValueWithSource<int>(1, EffectiveResourceSource.PerformanceProfile),
                MaxWorkingMemoryBudgetBytes: new ResourceValueWithSource<long>(budgetBytes, EffectiveResourceSource.PerformanceProfile),
                MaxGpuResourceSizeBytes: new ResourceValueWithSource<long>(budgetBytes, EffectiveResourceSource.PerformanceProfile),
                ExpandedDslEnabled: new ResourceValueWithSource<bool>(false, EffectiveResourceSource.PerformanceProfile),
                DslMaxExecutionOps: new ResourceValueWithSource<int>(10_000, EffectiveResourceSource.PerformanceProfile),
                DslMaxNestingDepth: new ResourceValueWithSource<int>(64, EffectiveResourceSource.PerformanceProfile),
                DslMaxArenaElements: new ResourceValueWithSource<int>(4_096, EffectiveResourceSource.PerformanceProfile),
                DslMaxArrayLength: new ResourceValueWithSource<int>(512, EffectiveResourceSource.PerformanceProfile),
                HeavyIndicatorSoftWarningPeriod: new ResourceValueWithSource<int>(2_000, EffectiveResourceSource.PerformanceProfile),
                MaxIndicatorPeriod: new ResourceValueWithSource<int>(10_000, EffectiveResourceSource.PerformanceProfile),
                AsyncOffloadThresholdElements: new ResourceValueWithSource<int>(1_024, EffectiveResourceSource.PerformanceProfile));
        }

        public HardwareCapabilitySnapshot CapabilitySnapshot => new(1, _budgetBytes, true);
        public DynamicResourceBoundsSet Bounds => DynamicResourceBoundsCalculator.CreateBounds(CapabilitySnapshot);
        public IReadOnlyList<PerformanceProfile> BuiltInPresets => Array.Empty<PerformanceProfile>();
        public IReadOnlyList<PerformanceProfile> CustomProfiles => Array.Empty<PerformanceProfile>();
        public IReadOnlyList<PerformanceProfile> AllProfiles => Array.Empty<PerformanceProfile>();
        public PerformanceProfile ActiveProfile => null!;
        public string? LastLoadError => null;
        public long StartupGpuResourceSizeBytes => _budgetBytes;
        public bool RequiresRestartForGpuChange => false;
#pragma warning disable CS0067
        public event EventHandler<PerformanceProfile>? ActiveProfileChanged;
#pragma warning restore CS0067
        public PerformanceValidationResult Validate(PerformanceProfileParameters parameters) =>
            new(Array.Empty<PerformanceValidationIssue>(), Array.Empty<PerformanceValidationIssue>(), Array.Empty<string>());
        public ResolvedPerformanceResources ResolveEffectiveResources(PerformanceExecutionOverrides? overrides = null) => _resources;
        public Task SelectProfileAsync(string profileId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<PerformanceProfile> CreateCustomProfileAsync(string displayName, string? basePresetId, PerformanceProfileParameters parameters, bool setActive = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PerformanceProfile> UpdateCustomProfileAsync(string profileId, string displayName, PerformanceProfileParameters parameters, bool setActive = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteCustomProfileAsync(string profileId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<PerformanceProfile> SaveDraftAsync(string sourceProfileId, string? customDisplayName, PerformanceProfileParameters draftParameters, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ResetToStandardPresetAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class BlockingDelayDslExecutionService : IDslExecutionService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CalculatorLimits GetActiveLimits() => CalculatorLimits.Default;

        public DslExecutionResult EvaluateBatch(DslExecutionRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public async Task<DslExecutionResult> EvaluateBatchAsync(DslExecutionRequest request, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new DslExecutionResult(CalculatorLimits.Default, Array.Empty<ExpressionCalculator.CalculatorBatchResult>());
        }
    }

    private sealed class AsyncDelegateMarketDataProvider : IMarketDataProvider
    {
        private readonly Func<Task<IReadOnlyList<string>>> _getTickers;

        public AsyncDelegateMarketDataProvider(Func<Task<IReadOnlyList<string>>> getTickers)
            => _getTickers = getTickers;

        public Task<IReadOnlyList<string>> GetAvailableTickersAsync() => _getTickers();
        public Task<IReadOnlyList<CandleData>> GetTickersDataAsync(string symbol, TimeFrame timeFrame) => Task.FromResult<IReadOnlyList<CandleData>>(Array.Empty<CandleData>());
        public Task<IReadOnlyList<string>> ScreenAsync(ScreeningCriteria criteria) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyDictionary<string, decimal>> GetLatestPricesAsync(IEnumerable<string> symbols) => Task.FromResult<IReadOnlyDictionary<string, decimal>>(new Dictionary<string, decimal>());
        public ValueTask<TickerMetadata> GetMetadataAsync(string ticker) => ValueTask.FromResult(TickerMetadata.Unknown);
        public Task<TickerMetadata> FetchMetadataFromPythonAsync(string ticker) => Task.FromResult(TickerMetadata.Unknown);
        public Task SaveMetadataAsync(string ticker, TickerMetadata meta) => Task.CompletedTask;
        public Task AddTickerAsync(string symbol) => Task.CompletedTask;
        public Task AddTickersAsync(IEnumerable<string> symbols) => Task.CompletedTask;
        public Task RemoveTickerAsync(string symbol) => Task.CompletedTask;
        public Task RemoveTickersAsync(IEnumerable<string> symbols) => Task.CompletedTask;
        public void InvalidateMetadataCache(string ticker) { }
        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string symbol) => Task.FromResult<DateTimeOffset?>(null);
        public Task<int> DeleteTickerDataFromDateAsync(string symbol, DateTime cutoffDate) => Task.FromResult(0);
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dsl-workbench-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task FunctionCatalogAndActiveLimitsMirrorCoreSingleSourceOfTruth()
    {
        string dir = CreateTempDir();
        try
        {
            string profilePath = Path.Combine(dir, PerformanceProfile.ConfigFileName);
            PerformanceProfileService profileService = PerformanceProfileService.CreateFromConfigPath(profilePath);
            using var coordinator = new ResourceBudgetCoordinator(profileService);
            var execService = new DslExecutionService(profileService, resourceBudgetCoordinator: coordinator);

            using var vm = new DslWorkbenchViewModel(execService, profileService);

            Assert.Equal(ExpressionCalculator.Functions.Count, vm.FilteredFunctions.Count);
            Assert.Equal(DslExpansionMode.StandardContract, vm.EffectiveLimits.ExpansionMode);
            Assert.Contains("StandardContract", vm.LimitsSummaryText, StringComparison.Ordinal);
            AssertDisplayedShape(vm);

            vm.FunctionSearchText = "mat_cov_cols";
            Assert.Contains(vm.FilteredFunctions, f => f.Name == "mat_cov_cols");
            vm.InsertFunctionCommand.Execute(vm.FilteredFunctions.First(f => f.Name == "mat_cov_cols"));
            Assert.Contains("mat_cov_cols(", vm.SelectedExpressionRow!.ExpressionText, StringComparison.Ordinal);

            await profileService.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);
            Assert.Equal(DslExpansionMode.ProfileExpanded, vm.EffectiveLimits.ExpansionMode);
            Assert.Contains("ProfileExpanded", vm.LimitsSummaryText, StringComparison.Ordinal);
            AssertDisplayedShape(vm);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void AssertDisplayedShape(DslWorkbenchViewModel vm)
    {
        var limits = vm.EffectiveLimits.GetGeneralMatrixShapeLimits();
        Assert.Contains(FormattableString.Invariant($"{limits.EffectiveMaxArrayLength:N0}"), vm.LimitsSummaryText);
        Assert.Contains(FormattableString.Invariant($"{limits.MaxAxisLength:N0} |"), vm.LimitsSummaryText);
        Assert.Contains(FormattableString.Invariant($"{limits.MaxSquareDimension:N0} × {limits.MaxSquareDimension:N0}"), vm.LimitsSummaryText);
        Assert.Contains(FormattableString.Invariant($"{(long)limits.MaxSquareDimension * limits.MaxSquareDimension:N0}"), vm.LimitsSummaryText);
    }

    [Fact]
    public async Task MatrixSizeRefusalIsVisibleAlongsideSuccessfulRow()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService());
        vm.ExpressionRows.Clear();
        vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "bad", ExpressionText = "mat_transpose([1],17,1)" });
        vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "good", ExpressionText = "2+3" });
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.False(vm.ExpressionRows[0].IsOk);
        Assert.EndsWith("requested=17x1, elements=17, maxAxis=16, maxArrayElements=512, maxSquare=16, maxSquareElements=256", vm.ExpressionRows[0].DetailText);
        Assert.Equal(5m, vm.ExpressionRows[1].ScalarValue);
    }

    [Fact]
    public async Task RunBatchAsync_EvaluatesHighVolumeAndSymbolBindingsAndExportsBeyondMcpLimit()
    {
        string dir = CreateTempDir();
        try
        {
            string profilePath = Path.Combine(dir, PerformanceProfile.ConfigFileName);
            PerformanceProfileService profileService = PerformanceProfileService.CreateFromConfigPath(profilePath);
            await profileService.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);

            var dataService = new StubDataService(_ =>
            {
                var baseDate = new DateTime(2026, 1, 1);
                return Enumerable.Range(0, 600)
                    .Select(i => new CandleData(baseDate.AddDays(i), 100m, 105m, 95m, 100m + i, 1000L))
                    .ToList();
            });

            using var coordinator = new ResourceBudgetCoordinator(profileService);
            var execService = new DslExecutionService(profileService, dataService, coordinator);
            using var vm = new DslWorkbenchViewModel(execService, profileService);

            vm.ScalarVariables.Add(new DslScalarVariableItem { Name = "offset", ValueText = "10" });
            vm.NewBindingVariableName = "close_px";
            vm.NewBindingSymbol = "7203.T";
            vm.NewBindingBarCountText = "";
            vm.AddSymbolBindingCommand.Execute(null);
            Assert.Empty(vm.SymbolBindings);
            Assert.Contains("Bar count", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);

            vm.NewBindingBarCountText = "600";
            vm.AddSymbolBindingCommand.Execute(null);
            Assert.Single(vm.SymbolBindings);

            vm.ExpressionRows.Clear();
            vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "mean_px", ExpressionText = "avg_val = sum(close_px) / 600" });
            vm.ExpressionRows[0].ExpressionText = "sum(close_px) / 600 + offset";
            vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "big_vec", ExpressionText = "arange(0, 200000)" });

            await vm.RunBatchCommand.ExecuteAsync(null);

            Assert.True(vm.ExpressionRows[0].IsOk, vm.ExpressionRows[0].DetailText);
            Assert.Equal(409.5m, vm.ExpressionRows[0].ScalarValue);
            Assert.True(vm.ExpressionRows[1].IsOk, vm.ExpressionRows[1].DetailText);
            Assert.Equal(200_000, vm.ExpressionRows[1].ArrayValues!.Count);
            Assert.Equal(0L, coordinator.CurrentReservedBytes);

            // Export local JSON directly without 4 MiB MCP cap.
            string exportPath = Path.Combine(dir, "export_large.json");
            bool exported = await vm.ExportResultsToFileAsync(exportPath);
            Assert.True(exported, vm.ImportExportMessage);
            Assert.True(File.Exists(exportPath));

            using JsonDocument doc = JsonDocument.Parse(await File.ReadAllTextAsync(exportPath));
            JsonElement results = doc.RootElement.GetProperty("results");
            Assert.Equal(2, results.GetArrayLength());
            Assert.Equal(200_000, results[1].GetProperty("arrayValues").GetArrayLength());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CancelBatchCommand_CancelsActiveEvaluation()
    {
        var blocking = new BlockingDelayDslExecutionService();
        using var vm = new DslWorkbenchViewModel(blocking);

        Task runTask = vm.RunBatchCommand.ExecuteAsync(null);
        await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsRunning);

        vm.CancelBatchCommand.Execute(null);
        await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsRunning);
        Assert.Contains("cancelled", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ImportArraysFromFileAsync_EnforcesWorkingMemoryPreCheckCapsAndStrictDecimalWithLineNumbers()
    {
        string dir = CreateTempDir();
        try
        {
            string profilePath = Path.Combine(dir, PerformanceProfile.ConfigFileName);
            PerformanceProfileService profileService = PerformanceProfileService.CreateFromConfigPath(profilePath);
            using var coordinator = new ResourceBudgetCoordinator(profileService);
            var execService = new DslExecutionService(profileService, resourceBudgetCoordinator: coordinator);
            using var vm = new DslWorkbenchViewModel(execService, profileService);

            // 1. Pre-check rejects file larger than WorkingMemoryBudgetBytes / 4 BEFORE read.
            var lowMemProfile = new LowMemoryStubProfileService(512L * 1024L);
            using var lowMemVm = new DslWorkbenchViewModel(new DslExecutionService(lowMemProfile), lowMemProfile);
            Assert.Equal(128L * 1024L, lowMemVm.MaxImportFileBytes);

            string oversizedPath = Path.Combine(dir, "oversized.csv");
            await File.WriteAllBytesAsync(oversizedPath, new byte[140 * 1024]);

            Assert.False(await lowMemVm.ImportArraysFromFileAsync(oversizedPath));
            Assert.Contains("before read", lowMemVm.ImportExportMessage, StringComparison.OrdinalIgnoreCase);

            // 2. CSV exceeding StandardContract MaxArrayLength (512) rejects during streaming with line number.
            string overLenCsv = Path.Combine(dir, "over_len.csv");
            await File.WriteAllLinesAsync(overLenCsv, new[] { "series" }.Concat(Enumerable.Range(0, 513).Select(i => i.ToString())));
            Assert.False(await vm.ImportArraysFromFileAsync(overLenCsv));
            Assert.Contains("Line 514", vm.ImportExportMessage, StringComparison.Ordinal);
            Assert.Contains("MaxArrayLength", vm.ImportExportMessage, StringComparison.Ordinal);

            // 3. Cumulative CSV exceeding MaxArenaElements (4,096) rejects during streaming with line number.
            string overArenaCsv = Path.Combine(dir, "over_arena.csv");
            var header = string.Join(",", Enumerable.Range(1, 9).Select(i => $"c{i}"));
            var row = string.Join(",", Enumerable.Range(1, 9).Select(i => i.ToString()));
            await File.WriteAllLinesAsync(overArenaCsv, new[] { header }.Concat(Enumerable.Repeat(row, 460))); // 9 * 460 = 4,140 > 4,096
            Assert.False(await lowMemVm.ImportArraysFromFileAsync(overArenaCsv));
            Assert.Contains("MaxArenaElements", lowMemVm.ImportExportMessage, StringComparison.Ordinal);

            // 4. Rejects NaN, Infinity, empty cell, and decimal overflow in CSV with exact 1-based line number & column.
            string nanCsv = Path.Combine(dir, "nan.csv");
            await File.WriteAllLinesAsync(nanCsv, new[] { "a,b", "1.0,2.0", "3.0,NaN" });
            Assert.False(await vm.ImportArraysFromFileAsync(nanCsv));
            Assert.Contains("Line 3, column 2", vm.ImportExportMessage, StringComparison.Ordinal);

            string emptyCellCsv = Path.Combine(dir, "empty_cell.csv");
            await File.WriteAllLinesAsync(emptyCellCsv, new[] { "a,b", "1.0,", "3.0,4.0" });
            Assert.False(await vm.ImportArraysFromFileAsync(emptyCellCsv));
            Assert.Contains("Line 2, column 2", vm.ImportExportMessage, StringComparison.Ordinal);

            string overflowCsv = Path.Combine(dir, "overflow.csv");
            await File.WriteAllLinesAsync(overflowCsv, new[] { "a", "10", "1e100" });
            Assert.False(await vm.ImportArraysFromFileAsync(overflowCsv));
            Assert.Contains("Line 3, column 1", vm.ImportExportMessage, StringComparison.Ordinal);

            // 5. Rejects NaN string / Infinity / overflow in JSON with 1-based line number.
            string badJson = Path.Combine(dir, "bad.json");
            await File.WriteAllTextAsync(badJson, "{\n  \"arr\": [\n    1.5,\n    \"Infinity\"\n  ]\n}");
            Assert.False(await vm.ImportArraysFromFileAsync(badJson));
            Assert.Contains("Line 4", vm.ImportExportMessage, StringComparison.Ordinal);

            // 6. Valid CSV & JSON import succeed cleanly.
            string goodCsv = Path.Combine(dir, "good.csv");
            await File.WriteAllLinesAsync(goodCsv, new[] { "series_a,series_b", "1.25,2.5", "3.75,4.5" });
            Assert.True(await vm.ImportArraysFromFileAsync(goodCsv), vm.ImportExportMessage);
            Assert.Contains(vm.ArrayVariables, v => v.Name == "series_a" && v.Count == 2);
            Assert.Contains(vm.ArrayVariables, v => v.Name == "series_b" && v.Count == 2);

            string goodJson = Path.Combine(dir, "good.json");
            await File.WriteAllTextAsync(goodJson, "{ \"series_c\": [10, 20, 30] }");
            Assert.True(await vm.ImportArraysFromFileAsync(goodJson), vm.ImportExportMessage);
            Assert.Contains(vm.ArrayVariables, v => v.Name == "series_c" && v.Count == 3);

            // 7. Sequential multi-file import enforces cumulative MaxArenaElements across existing non-replaced variables.
            lowMemVm.ArrayVariables.Clear();
            string part1Csv = Path.Combine(dir, "part1.csv");
            var c8Hdr = string.Join(",", Enumerable.Range(1, 8).Select(i => $"p{i}"));
            var c8Row = string.Join(",", Enumerable.Range(1, 8).Select(i => i.ToString()));
            await File.WriteAllLinesAsync(part1Csv, new[] { c8Hdr }.Concat(Enumerable.Repeat(c8Row, 375))); // 8 * 375 = 3,000 <= 4,096
            Assert.True(await lowMemVm.ImportArraysFromFileAsync(part1Csv), lowMemVm.ImportExportMessage);

            // Re-importing the exact same keys replaces them cleanly (still 3,000 <= 4,096).
            Assert.True(await lowMemVm.ImportArraysFromFileAsync(part1Csv), lowMemVm.ImportExportMessage);

            // Importing distinct keys that push combined elements over 4,096 rejects cleanly.
            string part2Csv = Path.Combine(dir, "part2.csv");
            var c8OtherHdr = string.Join(",", Enumerable.Range(1, 8).Select(i => $"q{i}"));
            await File.WriteAllLinesAsync(part2Csv, new[] { c8OtherHdr }.Concat(Enumerable.Repeat(c8Row, 200))); // +1,600 => 4,600 > 4,096
            Assert.False(await lowMemVm.ImportArraysFromFileAsync(part2Csv));
            Assert.Contains("MaxArenaElements", lowMemVm.ImportExportMessage, StringComparison.Ordinal);

            // 8. Atomic CSV export writes LF (\n), BOM-free UTF-8, overwrites safely, and leaves no .tmp artifacts.
            await vm.RunBatchCommand.ExecuteAsync(null);
            string csvExportPath = Path.Combine(dir, "out.csv");
            await File.WriteAllTextAsync(csvExportPath, "stale");
            Assert.True(await vm.ExportResultsToFileAsync(csvExportPath), vm.ImportExportMessage);
            byte[] csvBytes = await File.ReadAllBytesAsync(csvExportPath);
            Assert.False(csvBytes.Length >= 3 && csvBytes[0] == 0xEF && csvBytes[1] == 0xBB && csvBytes[2] == 0xBF);
            string csvText = System.Text.Encoding.UTF8.GetString(csvBytes);
            Assert.DoesNotContain("\r\n", csvText, StringComparison.Ordinal);
            Assert.Contains("result1,OK,Scalar,1,55\n", csvText, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static readonly string[] ExpectedArrayImportExtensions = [".csv", ".txt", ".json"];

    [Theory]
    [InlineData("en", false)]
    [InlineData("ja", false)]
    [InlineData("ja", true)]
    public async Task ArrayImportPickerUsesExactlyTheCoreCatalogAndLoadsAnUppercaseTxt(string language, bool fallback)
    {
        const string titleKey = "DslWorkbench_ImportDialog_Title";
        string displayNames = string.Join(", ", ExpectedArrayImportExtensions.Select(static ext => ext[1..].ToUpperInvariant()));
        string expectedTitle = LocalizedImportExpectation(fallback ? "en" : language, () =>
            string.Format(WorkbenchImportResource(titleKey), displayNames));
        using var locale = new UiLanguage(language);
        if (fallback)
        {
            Assert.NotEqual(expectedTitle, string.Format(WorkbenchImportResource(titleKey), displayNames));
        }

        string directory = CreateTempDir();
        try
        {
            string fixture = Path.Combine(directory, "picked.TXT");
            await File.WriteAllTextAsync(fixture, "series\r\n1.25\r\n-0.025\r\n");
            var dialog = new Mock<IDialogService>(MockBehavior.Strict);
            string? observedTitle = null;
            string[]? observedFilters = null;
            dialog.Setup(d => d.ShowOpenFileDialogAsync(It.IsAny<string>(), It.IsAny<string[]?>()))
                .Callback((string title, string[]? filters) => { observedTitle = title; observedFilters = filters; })
                .ReturnsAsync(fixture);
            ILocalizationService localization = fallback ? new MissingSentinelLocalizationService() : new LocalizationService();
            using var vm = new DslWorkbenchViewModel(new DslExecutionService(), dialogService: dialog.Object, localizationService: localization);

            await vm.ImportDataFileCommand.ExecuteAsync(null);

            Assert.Equal(expectedTitle, observedTitle);
            Assert.Equal(ExpectedArrayImportExtensions, DslWorkbenchFileService.SupportedImportExtensions.ToArray());
            Assert.Equal(ExpectedArrayImportExtensions, observedFilters);
            var variable = Assert.Single(vm.ArrayVariables);
            Assert.Equal("series", variable.Name);
            Assert.Equal(new[] { 1.25m, -0.025m }, variable.Values);
            dialog.Verify(d => d.ShowOpenFileDialogAsync(It.IsAny<string>(), It.IsAny<string[]?>()), Times.Once);
            dialog.VerifyNoOtherCalls();
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("en", false, ".tsv")]
    [InlineData("ja", false, ".tsv")]
    [InlineData("ja", true, ".tsv")]
    [InlineData("en", false, null)]
    [InlineData("ja", false, null)]
    [InlineData("ja", true, null)]
    public async Task ArrayImportRefusalListsOnlySupportedExtensionsInCatalogOrder(string language, bool fallback, string? unexpectedExtension)
    {
        string expected = LocalizedImportExpectation(fallback ? "en" : language, ExpectedRefusal);
        using var locale = new UiLanguage(language);
        if (fallback)
        {
            Assert.NotEqual(expected, ExpectedRefusal());
        }

        string directory = CreateTempDir();
        try
        {
            string fixture = Path.Combine(directory, "picked" + unexpectedExtension?.ToUpperInvariant());
            await File.WriteAllTextAsync(fixture, "series\r\n1\r\n");
            ILocalizationService localization = fallback ? new MissingSentinelLocalizationService() : new LocalizationService();
            using var vm = new DslWorkbenchViewModel(new DslExecutionService(), localizationService: localization);
            vm.ArrayVariables.Add(new DslArrayVariableItem("kept", new[] { 17.5m }));

            Assert.False(await vm.ImportArraysFromFileAsync(fixture));
            Assert.Equal(expected, vm.ImportExportMessage);
            Assert.Contains(string.Join(", ", ExpectedArrayImportExtensions), vm.ImportExportMessage, StringComparison.Ordinal);
            var now = Assert.Single(vm.ArrayVariables);
            Assert.Equal("kept", now.Name);
            Assert.Equal(new[] { 17.5m }, now.Values);
        }
        finally { Directory.Delete(directory, recursive: true); }

        string ExpectedRefusal()
        {
            string list = string.Join(", ", ExpectedArrayImportExtensions);
            string detail = unexpectedExtension is null
                ? string.Format(WorkbenchImportResource("DslWorkbench_Import_MissingExtensionFormat"), list)
                : string.Format(WorkbenchImportResource("DslWorkbench_Import_UnsupportedExtensionFormat"), unexpectedExtension, list);
            return string.Format(WorkbenchImportResource("DslWorkbench_Import_RejectedFormat"), detail);
        }
    }

    private static string LocalizedImportExpectation(string language, Func<string> format)
    {
        using var locale = new UiLanguage(language);
        return format();
    }

    private static string WorkbenchImportResource(string key)
    {
        var manager = LocalizationManager.Instance;
        Assert.True(manager.ContainsKey(key), key);
        return manager.Get(key);
    }

    private sealed class MissingSentinelLocalizationService : ILocalizationService
    {
        public string GetString(string key) => $"[{key}]";
    }

    [Fact]
    public void GetLocalizedOrDefault_FallsBackWhenSentinelReturned()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService(), localizationService: new MissingSentinelLocalizationService());
        vm.ExpressionRows.Clear();
        vm.RunBatchCommand.Execute(null);
        Assert.Equal("Add at least one expression to evaluate.", vm.StatusMessage);
    }

    private sealed class RecordingBackgroundDispatcherService : IDispatcherService
    {
        public int PostWithStateCount { get; private set; }
        private readonly Queue<Action> _pending = new();

        public void Post(Action action) => _pending.Enqueue(action);
        public void Post<T>(Action<T> action, T state)
        {
            PostWithStateCount++;
            _pending.Enqueue(() => action(state));
        }
        public Task PostAsync(Func<Task> action) => action();
        public Task PostAsync<TState>(Func<TState, Task> action, TState state) => action(state);
        public bool CheckAccess() => false;
        public void VerifyAccess() => throw new InvalidOperationException("Not on UI thread.");

        public void Drain()
        {
            while (_pending.Count > 0)
            {
                _pending.Dequeue().Invoke();
            }
        }
    }

    [Fact]
    public async Task OnActiveProfileChanged_OffUiThread_DispatchesStatefullyWithoutDirectCrossThreadMutation()
    {
        string dir = CreateTempDir();
        try
        {
            string profilePath = Path.Combine(dir, PerformanceProfile.ConfigFileName);
            PerformanceProfileService profileService = PerformanceProfileService.CreateFromConfigPath(profilePath);
            using var coordinator = new ResourceBudgetCoordinator(profileService);
            var execService = new DslExecutionService(profileService, resourceBudgetCoordinator: coordinator);
            var dispatcher = new RecordingBackgroundDispatcherService();

            using var vm = new DslWorkbenchViewModel(execService, profileService, dispatcherService: dispatcher);
            Assert.Equal(DslExpansionMode.StandardContract, vm.EffectiveLimits.ExpansionMode);

            await profileService.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);

            Assert.Equal(1, dispatcher.PostWithStateCount);
            Assert.Equal(DslExpansionMode.StandardContract, vm.EffectiveLimits.ExpansionMode);

            dispatcher.Drain();
            Assert.Equal(DslExpansionMode.ProfileExpanded, vm.EffectiveLimits.ExpansionMode);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public void DslWorkbenchWindow_InstantiatesWithVisibleButtonsCaptionClearanceAndDoubleClickInsert()
    {
        LocalizationManager.Instance.Initialize("en");
        using var vm = new DslWorkbenchViewModel(new DslExecutionService());
        var window = new DslWorkbenchWindow { DataContext = vm };

        Assert.Equal("DslWorkbench_Window", AutomationProperties.GetAutomationId(window));
        Assert.Equal("DSL Workbench", window.Title);

        var controls = window.GetLogicalDescendants().OfType<Control>().ToList();
        var headerActions = controls.OfType<StackPanel>().Single(c => AutomationProperties.GetAutomationId(c) == "DslWorkbench_HeaderActions");
        Assert.True(headerActions.Margin.Right >= 140);

        var limitsButton = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_LimitsButton");
        Assert.Null(ToolTip.GetTip(limitsButton));
        Assert.NotNull(limitsButton.Flyout);
        Assert.Empty(controls.OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_LoadSampleButton"));
        var helpTips = controls.OfType<HelpTip>().ToList();
        Assert.Equal(5, helpTips.Count);
        Assert.All(helpTips, tip => Assert.False(string.IsNullOrWhiteSpace(tip.Text)));
        Assert.Single(controls.OfType<AutoCompleteBox>().Where(a => AutomationProperties.GetAutomationId(a) == "DslWorkbench_BindingSymbolBox"));
        Assert.Single(controls.OfType<Border>().Where(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_RegisteredBindingsContainer"));
        Assert.Single(controls.OfType<TextBlock>().Where(t => AutomationProperties.GetAutomationId(t) == "DslWorkbench_PendingBindingHint"));
        Assert.Single(controls.OfType<Border>().Where(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_ArraySummaryBar"));
        Assert.Single(controls.OfType<TextBlock>().Where(t => AutomationProperties.GetAutomationId(t) == "DslWorkbench_ErrorDetailHeader"));
        Assert.Single(controls.OfType<Border>().Where(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_ResultDetailEmpty"));
        Assert.Single(controls.OfType<ComboBox>().Where(c => AutomationProperties.GetAutomationId(c) == "DslWorkbench_FunctionCategoryCombo"));
        Assert.Single(controls.OfType<TextBox>().Where(t => AutomationProperties.GetAutomationId(t) == "DslWorkbench_FunctionSearchBox"));
        Assert.Single(controls.OfType<Border>().Where(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_FunctionDetailCard"));
        Assert.Single(controls.OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_InsertExampleButton"));

        var addBindingBtn = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_AddBindingButton");
        var moveUpBtn = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_MoveUpButton");
        var moveDownBtn = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_MoveDownButton");

        Assert.Equal("Add", addBindingBtn.Content?.ToString());
        Assert.Equal("↑", moveUpBtn.Content?.ToString());
        Assert.Equal("↓", moveDownBtn.Content?.ToString());
        Assert.Equal(0, moveUpBtn.Padding.Left);
        Assert.Equal(0, moveDownBtn.Padding.Left);

        var fnList = controls.OfType<ListBox>().Single(l => AutomationProperties.GetAutomationId(l) == "DslWorkbench_FunctionsList");
        vm.SelectedFunction = vm.FilteredFunctions.First(f => f.Name == "abs");
        vm.SelectedExpressionRow!.ExpressionText = string.Empty;

        fnList.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
        Assert.Equal("abs(x)", vm.SelectedExpressionRow.ExpressionText);

        // Supported timeframes strictly match D/W/M only (M1..H4 excluded).
        Assert.Equal(new[] { TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1 }, vm.AvailableTimeFrames);

        // Focusing/selecting via an inner TextBox inside an expression row updates SelectedExpressionRow.
        vm.AddExpressionRowCommand.Execute(null);
        Assert.Equal(2, vm.ExpressionRows.Count);
        vm.SelectedExpressionRow = vm.ExpressionRows[0];
        var exprList = controls.OfType<ListBox>().Single(l => AutomationProperties.GetAutomationId(l) == "DslWorkbench_ExpressionsList");
        Assert.NotNull(fnList.Background);
        Assert.Equal(fnList.Background, exprList.Background);
        var clearBtn = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "DslWorkbench_ClearVariablesButton");
        Assert.False(vm.ClearVariablesCommand.CanExecute(null));
        Assert.Single(controls.OfType<CheckBox>().Where(c => AutomationProperties.GetAutomationId(c) == "DslWorkbench_IncludePartialBarCheckBox"));

        window.Show();
        try
        {
            var symbolBox = controls.OfType<AutoCompleteBox>().Single(a => AutomationProperties.GetAutomationId(a) == "DslWorkbench_BindingSymbolBox");
            Assert.Equal(AutoCompleteFilterMode.StartsWith, symbolBox.FilterMode);
            Assert.Same(vm.AvailableTickers, symbolBox.ItemsSource);
            Assert.False(clearBtn.IsEffectivelyEnabled);
            vm.AddScalarVariableCommand.Execute(null);
            Assert.True(clearBtn.IsEffectivelyEnabled);
            vm.ClearVariablesCommand.Execute(null);
            Assert.False(clearBtn.IsEffectivelyEnabled);

            int closingCount = 0;
            window.Closing += (_, _) => closingCount++;
            var escapeBinding = Assert.Single(window.KeyBindings, kb => kb.Gesture is KeyGesture kg && kg.Key == Key.Escape);
            helpTips[0].TriggerButton.Flyout!.ShowAt(helpTips[0].TriggerButton);
            Assert.True(helpTips[0].IsFlyoutOpen);
            escapeBinding.Command!.Execute(escapeBinding.CommandParameter);
            Assert.False(helpTips[0].IsFlyoutOpen);
            Assert.Equal(0, closingCount);
            var secondRowTextBoxes = exprList.GetLogicalDescendants().OfType<TextBox>()
                .Where(tb => ReferenceEquals(tb.DataContext, vm.ExpressionRows[1]))
                .ToList();
            Assert.NotEmpty(secondRowTextBoxes);
            secondRowTextBoxes[0].RaiseEvent(new GotFocusEventArgs { RoutedEvent = InputElement.GotFocusEvent });
            Assert.Same(vm.ExpressionRows[1], vm.SelectedExpressionRow);

            window.UpdateLayout();
            var selectedContainer = exprList.ContainerFromIndex(1) as ListBoxItem;
            Assert.NotNull(selectedContainer);
            Assert.True(selectedContainer!.IsSelected);
            var selectedPresenter = selectedContainer.GetVisualDescendants()
                .OfType<ContentPresenter>()
                .FirstOrDefault(p => p.Name == "PART_ContentPresenter");
            Assert.NotNull(selectedPresenter);
            Assert.True(selectedPresenter!.Background is null || (selectedPresenter.Background is ISolidColorBrush bgBrush && bgBrush.Color.A == 0));
            Assert.True(selectedPresenter.BorderBrush is null || (selectedPresenter.BorderBrush is ISolidColorBrush selectedBorderBrush && selectedBorderBrush.Color.A == 0));

            var unselectedContainer = exprList.ContainerFromIndex(0) as ListBoxItem;
            Assert.NotNull(unselectedContainer);
            Assert.False(unselectedContainer!.IsSelected);
            var unselectedPresenter = unselectedContainer.GetVisualDescendants()
                .OfType<ContentPresenter>()
                .FirstOrDefault(p => p.Name == "PART_ContentPresenter");
            Assert.NotNull(unselectedPresenter);
            Assert.True(unselectedPresenter!.BorderBrush is null || (unselectedPresenter.BorderBrush is ISolidColorBrush borderBrush && borderBrush.Color.A == 0));

            Assert.False(ScrollViewer.GetAllowAutoHide(fnList));
            Assert.False(ScrollViewer.GetAllowAutoHide(exprList));
            foreach (var sv in window.GetLogicalDescendants().OfType<ScrollViewer>())
            {
                Assert.False(sv.AllowAutoHide);
            }

            var statusText = controls.OfType<TextBlock>().Single(c => AutomationProperties.GetAutomationId(c) == "DslWorkbench_StatusText");
            var ioStatusText = controls.OfType<TextBlock>().Single(c => AutomationProperties.GetAutomationId(c) == "DslWorkbench_ImportExportStatusText");
            var partialBarCheckBox = controls.OfType<CheckBox>().Single(c => AutomationProperties.GetAutomationId(c) == "DslWorkbench_IncludePartialBarCheckBox");

            Assert.True(window.TryFindResource("HelperFontSize", window.ActualThemeVariant, out var helperSizeObj));
            Assert.True(window.TryFindResource("BaseFontSize", window.ActualThemeVariant, out var baseSizeObj));
            double helperFontSize = Assert.IsType<double>(helperSizeObj);
            double baseFontSize = Assert.IsType<double>(baseSizeObj);
            Assert.Equal(helperFontSize, statusText.FontSize);
            Assert.Equal(helperFontSize, ioStatusText.FontSize);
            Assert.Equal(baseFontSize, partialBarCheckBox.FontSize);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void ClearVariablesCommand_TracksCanExecuteClearsScalarsAndArraysAndUpdatesStatusMessage()
    {
        LocalizationManager.Instance.Initialize("en");
        using var vm = new DslWorkbenchViewModel(new DslExecutionService());

        Assert.False(vm.ClearVariablesCommand.CanExecute(null));

        vm.ScalarVariables.Add(new DslScalarVariableItem
        {
            Name = "alpha",
            ValueText = "bad",
            NameError = "Err",
            ValueError = "Err",
        });
        Assert.True(vm.ClearVariablesCommand.CanExecute(null));

        vm.ArrayVariables.Add(new DslArrayVariableItem("arr1", new[] { 1m, 2m, 3m }) { NameError = "Err" });
        Assert.True(vm.ClearVariablesCommand.CanExecute(null));

        vm.StatusMessage = "Previous error";
        vm.ClearVariablesCommand.Execute(null);

        Assert.Empty(vm.ScalarVariables);
        Assert.Empty(vm.ArrayVariables);
        Assert.False(vm.ClearVariablesCommand.CanExecute(null));
        Assert.Contains("1", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("Cleared 1 scalar and 1 array variable(s).", vm.StatusMessage);

        // Scalar-only and array-only states also enable ClearVariablesCommand cleanly.
        vm.ScalarVariables.Add(new DslScalarVariableItem { Name = "s1", ValueText = "5" });
        Assert.True(vm.ClearVariablesCommand.CanExecute(null));
        vm.ClearVariablesCommand.Execute(null);
        Assert.False(vm.ClearVariablesCommand.CanExecute(null));
        Assert.Equal("Cleared 1 scalar and 0 array variable(s).", vm.StatusMessage);
    }

    [Fact]
    public void InitialSymbol_SuppressesPendingWarningUntilUserEdits_AndAllowsDirectAdd()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService());
        vm.InitializeInitialSymbol(" aapl ");

        Assert.Equal("AAPL", vm.NewBindingSymbol);
        Assert.False(vm.HasPendingSymbolBindingInput);
        Assert.Equal(string.Empty, vm.PendingSymbolBindingHintText);

        // Clicking Add immediately without touching inputs registers the seeded symbol cleanly.
        vm.AddSymbolBindingCommand.Execute(null);
        Assert.Single(vm.SymbolBindings);
        Assert.Equal("AAPL", vm.SymbolBindings[0].Symbol);
        Assert.Equal("px", vm.SymbolBindings[0].VariableName);
        Assert.Equal(string.Empty, vm.NewBindingSymbol);
        Assert.False(vm.HasPendingSymbolBindingInput);

        // Re-seed: editing NewBindingVariableName activates the unregistered highlight right away.
        vm.InitializeInitialSymbol("7203.T");
        Assert.False(vm.HasPendingSymbolBindingInput);
        vm.NewBindingVariableName = "close_7203";
        Assert.True(vm.HasPendingSymbolBindingInput);
        Assert.Contains("7203.T", vm.PendingSymbolBindingHintText, StringComparison.Ordinal);

        // Re-seed: editing NewBindingSymbol activates the unregistered highlight right away.
        vm.InitializeInitialSymbol("7203.T");
        Assert.False(vm.HasPendingSymbolBindingInput);
        vm.NewBindingSymbol = "6758.T";
        Assert.True(vm.HasPendingSymbolBindingInput);
        Assert.Contains("6758.T", vm.PendingSymbolBindingHintText, StringComparison.Ordinal);

        // Confirming seeded symbol with trailing whitespace/lowercase normalizes displayed text while staying unedited.
        vm.InitializeInitialSymbol("AAPL");
        vm.ApplyUserBindingSymbol(" aapl ");
        Assert.Equal("AAPL", vm.NewBindingSymbol);
        Assert.False(vm.HasPendingSymbolBindingInput);

        // Direct Add without pressing Enter also normalizes ticker symbol to trimmed uppercase.
        vm.NewBindingVariableName = "msft_px";
        vm.NewBindingSymbol = " msft ";
        vm.AddSymbolBindingCommand.Execute(null);
        Assert.Contains(vm.SymbolBindings, b => b.VariableName == "msft_px" && b.Symbol == "MSFT");
    }

    [AvaloniaTheory]
    [InlineData("AAPL,MSFT,NVDA")]
    [InlineData("MSFT,NVDA")]
    public async Task InitialSymbol_PreservedAcrossDelayedAsyncAvailableTickersLoad(string tickersCsv)
    {
        string[] returnedTickers = tickersCsv.Split(',');
        LocalizationManager.Instance.Initialize("en");
        var tcs = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new AsyncDelegateMarketDataProvider(() => tcs.Task);
        using var vm = new DslWorkbenchViewModel(new DslExecutionService(), marketDataProvider: provider);
        vm.InitializeInitialSymbol("AAPL");

        var window = new DslWorkbenchWindow { DataContext = vm };
        var symbolBox = window.GetLogicalDescendants().OfType<AutoCompleteBox>()
            .Single(a => AutomationProperties.GetAutomationId(a) == "DslWorkbench_BindingSymbolBox");

        window.Show();
        try
        {
            Assert.Equal("AAPL", vm.NewBindingSymbol);
            Assert.Equal("AAPL", symbolBox.Text);
            Assert.False(vm.HasPendingSymbolBindingInput);

            // Delayed completion after AutoCompleteBox is bound and shown.
            tcs.SetResult(returnedTickers);
            await Task.Delay(50);
            window.UpdateLayout();

            Assert.Equal(returnedTickers, vm.AvailableTickers.ToArray());
            Assert.Equal("AAPL", vm.NewBindingSymbol);
            Assert.Equal("AAPL", symbolBox.Text);
            Assert.False(vm.HasPendingSymbolBindingInput);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task AvailableTickersLoad_HandlesExceptionAndDisposeCancellationSafely()
    {
        var failingProvider = new AsyncDelegateMarketDataProvider(() => Task.FromException<IReadOnlyList<string>>(new InvalidOperationException("DB unavailable")));
        using var failingVm = new DslWorkbenchViewModel(new DslExecutionService(), marketDataProvider: failingProvider);
        failingVm.InitializeInitialSymbol("7203.T");
        await Task.Delay(25);
        Assert.Empty(failingVm.AvailableTickers);
        Assert.Equal("7203.T", failingVm.NewBindingSymbol);

        var tcs = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayedProvider = new AsyncDelegateMarketDataProvider(() => tcs.Task);
        var dispatcher = new RecordingBackgroundDispatcherService();
        var disposedVm = new DslWorkbenchViewModel(new DslExecutionService(), dispatcherService: dispatcher, marketDataProvider: delayedProvider);
        tcs.SetResult(new[] { "AAPL", "MSFT" });
        await Task.Delay(25);
        disposedVm.Dispose();
        dispatcher.Drain();
        Assert.Empty(disposedVm.AvailableTickers);
    }

    [Fact]
    public void ReturnKindBadge_UsesLocalizedConverterInsteadOfHardcodedCoreString()
    {
        LocalizationManager.Instance.Initialize("en");
        Assert.Equal("Scalar", EnumToLocalizedDisplayNameConverter.ResolveDisplayText(DslFunctionReturnKind.Scalar));
        Assert.Equal("Array", EnumToLocalizedDisplayNameConverter.ResolveDisplayText(DslFunctionReturnKind.Array));
        Assert.Equal("S/A", EnumToLocalizedDisplayNameConverter.ResolveDisplayText(DslFunctionReturnKind.ScalarOrArray));

        LocalizationManager.Instance.Initialize("ja");
        Assert.Equal("\u30B9\u30AB\u30E9\u30FC", EnumToLocalizedDisplayNameConverter.ResolveDisplayText(DslFunctionReturnKind.Scalar));
        Assert.Equal("\u914D\u5217", EnumToLocalizedDisplayNameConverter.ResolveDisplayText(DslFunctionReturnKind.Array));
        Assert.Equal("\u30B9\u30AB\u30E9\u30FC/\u914D\u5217", EnumToLocalizedDisplayNameConverter.ResolveDisplayText(DslFunctionReturnKind.ScalarOrArray));

        LocalizationManager.Instance.Initialize("en");
    }

    [Fact]
    public void SymbolBinding_NonModalPendingStateAndEmptyFlagsTrackCollections()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService());

        Assert.False(vm.HasScalarVariables);
        Assert.False(vm.HasArrayVariables);
        Assert.False(vm.HasSymbolBindings);
        Assert.True(vm.HasExpressionRows);
        Assert.False(vm.HasPendingSymbolBindingInput);

        vm.NewBindingSymbol = "7203.T";
        Assert.True(vm.HasPendingSymbolBindingInput);
        Assert.Contains("7203.T", vm.PendingSymbolBindingHintText, StringComparison.Ordinal);

        vm.AddSymbolBindingCommand.Execute(null);
        Assert.True(vm.HasSymbolBindings);
        Assert.Equal(string.Empty, vm.NewBindingSymbol);
        Assert.False(vm.HasPendingSymbolBindingInput);
        Assert.Contains("7203.T", vm.SymbolBindings[0].SummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunBatchAsync_FlagsBudgetExceededWarningOnLimitsButton()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService());
        vm.ExpressionRows[0].ExpressionText = "quad2d_gk(1 / ((x + y + 0.05)^2), x, y, 0, 1, 0, 1)";

        await vm.RunBatchCommand.ExecuteAsync(null);

        Assert.False(vm.ExpressionRows[0].IsOk);
        Assert.Equal("BudgetExceeded", vm.ExpressionRows[0].StatusText);
        Assert.True(vm.HasBudgetExceededWarning);
    }

    [Fact]
    public async Task SelectedResultDetail_UpdatesEmptyStateArraySummaryAndErrorHeader()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService());

        // Before evaluation: empty state active.
        Assert.False(vm.HasSelectedResult);
        Assert.False(vm.HasSelectedArraySummary);
        Assert.False(vm.HasSelectedError);

        vm.ExpressionRows.Clear();
        vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "arr_ok", ExpressionText = "[10, 20, 30]" });
        vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "arr_empty", ExpressionText = "arr_filter(x > 999, x, [1, 2])" });
        vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "err_row", ExpressionText = "1 / 0" });
        vm.SelectedExpressionRow = vm.ExpressionRows[0];

        await vm.RunBatchCommand.ExecuteAsync(null);

        Assert.True(vm.HasSelectedResult);
        Assert.True(vm.HasSelectedArraySummary);
        Assert.False(vm.HasSelectedError);
        Assert.Equal("3", vm.ExpressionRows[0].SummaryCountText);
        Assert.Equal("10", vm.ExpressionRows[0].SummaryMinText);
        Assert.Equal("30", vm.ExpressionRows[0].SummaryMaxText);
        Assert.Equal("20", vm.ExpressionRows[0].SummaryMeanText);
        Assert.Equal("30", vm.ExpressionRows[0].SummaryLatestText);

        vm.SelectedExpressionRow = vm.ExpressionRows[1];
        Assert.True(vm.HasSelectedArraySummary);
        Assert.Equal("0", vm.ExpressionRows[1].SummaryCountText);
        Assert.Equal("—", vm.ExpressionRows[1].SummaryMinText);
        Assert.Equal("—", vm.ExpressionRows[1].SummaryLatestText);

        vm.SelectedExpressionRow = vm.ExpressionRows[2];
        Assert.True(vm.HasSelectedResult);
        Assert.False(vm.HasSelectedArraySummary);
        Assert.True(vm.HasSelectedError);
        Assert.Contains("DivisionByZero", vm.ExpressionRows[2].ErrorHeaderText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validation_FlagsAllCollidingAndInvalidFieldsAndClearsOnEdit()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService());
        vm.ScalarVariables.Add(new DslScalarVariableItem { Name = "dup_id", ValueText = "not_a_number" });
        vm.ExpressionRows.Clear();
        vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "dup_id", ExpressionText = "1" });
        vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "123bad", ExpressionText = "1" });

        await vm.RunBatchCommand.ExecuteAsync(null);

        // Both colliding entries + invalid decimal + invalid expr name must all be flagged simultaneously.
        Assert.True(vm.ScalarVariables[0].HasNameError);
        Assert.True(vm.ScalarVariables[0].HasValueError);
        Assert.True(vm.ExpressionRows[0].HasNameError);
        Assert.True(vm.ExpressionRows[1].HasNameError);

        vm.ScalarVariables[0].Name = "ok_scalar";
        Assert.False(vm.ScalarVariables[0].HasNameError);
        vm.ScalarVariables[0].ValueText = "5";
        Assert.False(vm.ScalarVariables[0].HasValueError);
        vm.ExpressionRows[0].Name = "ok_expr";
        Assert.False(vm.ExpressionRows[0].HasNameError);

        // Binding form validation flags all offending fields at once and clears individually.
        vm.NewBindingVariableName = "1bad";
        vm.NewBindingSymbol = "";
        vm.NewBindingBarCountText = "0";
        vm.AddSymbolBindingCommand.Execute(null);
        Assert.True(vm.HasNewBindingVariableNameError);
        Assert.True(vm.HasNewBindingSymbolError);
        Assert.True(vm.HasNewBindingBarCountError);

        vm.NewBindingVariableName = "px";
        Assert.False(vm.HasNewBindingVariableNameError);
        vm.NewBindingSymbol = "AAPL";
        Assert.False(vm.HasNewBindingSymbolError);
        vm.NewBindingBarCountText = "100";
        Assert.False(vm.HasNewBindingBarCountError);

        // Evaluation error highlights expression field and clears on edit.
        vm.ScalarVariables.Clear();
        vm.ExpressionRows.Clear();
        vm.ExpressionRows.Add(new DslExpressionRowItem { Name = "e1", ExpressionText = "1 / 0" });
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.True(vm.ExpressionRows[0].HasExpressionError);

        vm.ExpressionRows[0].ExpressionText = "1 + 1";
        Assert.False(vm.ExpressionRows[0].HasExpressionError);
    }

    private sealed class PartialFunctionSummaryLocalizationService : ILocalizationService
    {
        public string GetString(string key) => key switch
        {
            "DslFunc_Summary_ind_sma" => "Custom SMA Summary",
            _ => $"[{key}]",
        };
    }

    [Fact]
    public void FunctionCatalog_CategoryFilterSummarySearchDetailAndLocalizationFallback()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService(), localizationService: new PartialFunctionSummaryLocalizationService());

        Assert.Equal(ExpressionCalculator.Functions.Count, vm.FilteredFunctions.Count);
        Assert.False(vm.HasSelectedFunction);

        // Category filter narrows dynamically to all Functions cataloged under Indicators without hardcoding a fixed count.
        int expectedIndicatorCount = ExpressionCalculator.Functions.Count(
            f => DslFunctionMetadataCatalog.TryGetMetadata(f.Name, out DslFunctionMetadata meta) &&
                 meta.Category == DslFunctionCategory.Indicators);
        Assert.True(expectedIndicatorCount > 0);
        DslFunctionCategoryOption indicatorsOption = vm.AvailableFunctionCategories.Single(c => c.Category == DslFunctionCategory.Indicators);
        Assert.Contains($"({expectedIndicatorCount})", indicatorsOption.DisplayName, StringComparison.Ordinal);

        vm.SelectedFunctionCategory = DslFunctionCategory.Indicators;
        Assert.Equal(expectedIndicatorCount, vm.FilteredFunctions.Count);
        Assert.All(vm.FilteredFunctions, f => Assert.StartsWith("ind_", f.Name, StringComparison.Ordinal));

        // Selecting ind_sma exposes return kind, example, arg count, and partial localization override.
        vm.SelectedFunction = vm.FilteredFunctions.First(f => f.Name == "ind_sma");
        Assert.True(vm.HasSelectedFunction);
        Assert.Equal("Array", vm.SelectedFunctionReturnKindLabel);
        Assert.Equal("ind_sma(px, px[0], 20)", vm.SelectedFunctionExample);
        Assert.Equal("Custom SMA Summary", vm.SelectedFunctionSummary);
        Assert.Equal("2..3 args", vm.SelectedFunctionArgCountText);

        // InsertFunctionExample inserts the concrete example into the active expression row.
        vm.SelectedExpressionRow!.ExpressionText = string.Empty;
        vm.InsertFunctionExampleCommand.Execute(null);
        Assert.Equal("ind_sma(px, px[0], 20)", vm.SelectedExpressionRow.ExpressionText);

        // Reset category and search by English summary keyword; un-overridden functions fall back to Core SSoT summary.
        vm.SelectedFunctionCategory = DslFunctionCategory.All;
        Assert.Equal(ExpressionCalculator.Functions.Count, vm.FilteredFunctions.Count);

        vm.FunctionSearchText = "Black-Scholes";
        Assert.Contains(vm.FilteredFunctions, f => f.Name == "bs_price");

        vm.FunctionSearchText = string.Empty;
        vm.SelectedFunction = vm.FilteredFunctions.First(f => f.Name == "abs");
        Assert.Equal("Scalar", vm.SelectedFunctionReturnKindLabel);
        Assert.Equal("Absolute value of x.", vm.SelectedFunctionSummary);
    }

    [AvaloniaFact]
    public void CatalogLocaleControlsApplyOnlyToWorkbenchAndInsertCanonicalCode()
    {
        var manager = LocalizationManager.Instance;
        string originalUi = manager.CurrentLanguage;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var uiCulture = System.Globalization.CultureInfo.CurrentUICulture;
        manager.Initialize("en");
        try
        {
            using var fixture = StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create(readOnly: false);
            using var scope = fixture.UseAsBaseDirectory();
            var packs = Directory.CreateDirectory(Path.Combine(fixture.Root, "Resources", "DslCatalog"));
            File.WriteAllText(Path.Combine(packs.FullName, "fr.json"),
                """{"DslFunc_Summary_abs":"Valeur absolue.","DslFunc_Example_abs":"presentation-only"}""");
            File.WriteAllText(Path.Combine(packs.FullName, "de.json"), """{"bad":true}""");
            using var vm = new DslWorkbenchViewModel(new DslExecutionService(), localizationService: new LocalizationService());
            var window = new DslWorkbenchWindow { DataContext = vm };
            window.Show();
            try
            {
                T Find<T>(string suffix) where T : Control => window.GetLogicalDescendants().OfType<T>().Single(
                    c => AutomationProperties.GetAutomationId(c) == "DslWorkbench_" + suffix);
                void Render() { global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
                void Press(Button b)
                {
                    ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(b)).Invoke();
                    Render();
                }
                var input = Find<TextBox>("CatalogLocaleInput");
                var apply = Find<Button>("CatalogLocaleApply");
                var message = Find<TextBlock>("CatalogLocaleMessage");
                var list = Find<ListBox>("FunctionsList");
                var summary = Find<TextBlock>("FunctionSummaryText");
                var example = Find<TextBlock>("FunctionExampleText");
                var search = Find<TextBox>("FunctionSearchBox");
                var abs = ExpressionCalculator.Functions.Single(f => f.Name == "abs");
                void SelectAbs() { list.SetCurrentValue(ListBox.SelectedItemProperty, abs); Render(); }
                void Apply(string tag) { input.SetCurrentValue(TextBox.TextProperty, tag); Press(apply); }

                Assert.True(input.Focusable && apply.Focusable);
                Assert.Equal("en", input.Text);
                Assert.Equal("Catalog language (en / ja / \u2026)", AutomationProperties.GetName(input));
                SelectAbs();
                Assert.Equal("Absolute value of x.", summary.Text);
                input.SetCurrentValue(TextBox.TextProperty, "ja");
                Assert.Equal("Absolute value of x.", summary.Text); // No reads on keystrokes.
                Press(apply);
                Assert.Equal(abs, list.SelectedItem);
                Assert.Contains("\u7D76\u5BFE\u5024", summary.Text);
                Assert.NotEqual("abs(-12.5)", example.Text);
                vm.SelectedExpressionRow!.ExpressionText = string.Empty;
                Press(Find<Button>("InsertExampleButton"));
                Assert.Equal("abs(-12.5)", vm.SelectedExpressionRow.ExpressionText);
                search.SetCurrentValue(TextBox.TextProperty, "\u7D76\u5BFE\u5024");
                Render();
                Assert.Contains(abs, list.Items.Cast<CalculatorFunctionInfo>());
                search.SetCurrentValue(TextBox.TextProperty, "");
                Apply("en");
                Assert.Equal("Absolute value of x.", summary.Text);
                Assert.False(message.IsVisible);
                Apply("qzz");
                Assert.Equal("Absolute value of x.", summary.Text);
                Assert.Equal("abs(-12.5)", example.Text);
                Assert.Equal($"{ExpressionCalculator.Functions.Count * 2} catalog fields use English fallback.", message.Text);
                Apply("ja");
                Assert.Contains("\u7D76\u5BFE\u5024", summary.Text);
                Apply("fr");
                Assert.Equal("Valeur absolue.", summary.Text);
                Assert.Equal("presentation-only", example.Text);
                Assert.True(message.IsVisible);
                search.SetCurrentValue(TextBox.TextProperty, "presentation-only");
                Render();
                Assert.Equal(abs, Assert.Single(list.Items.Cast<CalculatorFunctionInfo>()));
                var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
                Assert.Contains(item.GetVisualDescendants().OfType<Grid>(),
                    g => (ToolTip.GetTip(g) as string) == "Valeur absolue." + Environment.NewLine + "presentation-only");
                search.SetCurrentValue(TextBox.TextProperty, "");
                foreach (string bad in new[] { "", "../ja", "de" })
                {
                    Apply(bad);
                    Assert.True(message.IsVisible);
                    Assert.Equal(bad == "de" ? "The catalog language pack is invalid or cannot be read."
                        : "Enter a valid catalog language tag.", message.Text);
                    Assert.Empty(list.Items);
                    Assert.True(string.IsNullOrEmpty(summary.Text) && string.IsNullOrEmpty(example.Text));
                }
                Apply("ja"); SelectAbs();
                Assert.Contains("\u7D76\u5BFE\u5024", summary.Text);
                Assert.False(message.IsVisible);
                Assert.Equal("DSL Workbench", window.Title);
                Assert.Equal("en", manager.CurrentLanguage);
                Assert.Equal(culture, System.Globalization.CultureInfo.CurrentCulture);
                Assert.Equal(uiCulture, System.Globalization.CultureInfo.CurrentUICulture);
            }
            finally { window.Close(); }
        }
        finally { manager.Initialize(originalUi); }
    }

    [Fact]
    public async Task ExcelAliasSearchWarningAndErrorHints_SurfaceViaPureClrPropertiesAndTooltip()
    {
        using var vm = new DslWorkbenchViewModel(new DslExecutionService(), localizationService: new LocalizationService());

        vm.FunctionSearchText = "STDEV.S";
        Assert.NotEmpty(vm.FilteredFunctions);
        Assert.Equal("stdev_s", vm.FilteredFunctions[0].Name);

        vm.FunctionSearchText = string.Empty;
        CalculatorFunctionInfo rankEq = vm.FilteredFunctions.First(f => f.Name == "arr_rank_eq");
        vm.SelectedFunction = rankEq;
        Assert.True(vm.SelectedFunctionHasExcelWarning);
        Assert.False(string.IsNullOrWhiteSpace(vm.SelectedFunctionExcelWarningText));
        Assert.True(vm.ExcelWarningTextsByFunction.ContainsKey("arr_rank_eq"));

        CalculatorFunctionInfo absFn = vm.FilteredFunctions.First(f => f.Name == "abs");
        vm.SelectedFunction = absFn;
        Assert.False(vm.SelectedFunctionHasExcelWarning);
        Assert.Null(vm.SelectedFunctionExcelWarningText);

        // Verify 2-arg compatibility and 3-arg warning injection on DslCatalogRowTipConverter.
        object? tip2 = DslCatalogRowTipConverter.Instance.Convert(
            new object?[] { rankEq, vm.DisplayCatalog },
            typeof(string),
            null,
            System.Globalization.CultureInfo.InvariantCulture);
        object? tip3 = DslCatalogRowTipConverter.Instance.Convert(
            new object?[] { rankEq, vm.DisplayCatalog, vm.ExcelWarningTextsByFunction },
            typeof(string),
            null,
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.IsType<string>(tip2);
        Assert.IsType<string>(tip3);
        Assert.Contains(vm.ExcelWarningTextsByFunction["arr_rank_eq"], (string)tip3!, StringComparison.Ordinal);
        Assert.DoesNotContain(vm.ExcelWarningTextsByFunction["arr_rank_eq"], (string)tip2!, StringComparison.Ordinal);

        // Verify UnexpectedCharacter Excel error hint on STDEV.S([1, 2, 3]).
        vm.SelectedExpressionRow!.ExpressionText = "STDEV.S([1, 2, 3])";
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.False(vm.SelectedExpressionRow.IsOk);
        Assert.True(vm.SelectedExpressionRow.HasExcelHint);
        Assert.Contains("stdev_s", vm.SelectedExpressionRow.ExcelHintText, StringComparison.Ordinal);

        // Verify live UI LocaleChanged updates warning and error hint texts.
        var manager = LocalizationManager.Instance;
        string originalLang = manager.CurrentLanguage;
        try
        {
            manager.Initialize("en");
            vm.SelectedFunction = rankEq;
            string enWarn = vm.SelectedFunctionExcelWarningText!;
            string enHint = vm.SelectedExpressionRow.ExcelHintText!;

            manager.Initialize("ja");
            Assert.NotEqual(enWarn, vm.SelectedFunctionExcelWarningText);
            Assert.NotEqual(enHint, vm.SelectedExpressionRow.ExcelHintText);
        }
        finally
        {
            manager.Initialize(originalLang);
        }
    }

}

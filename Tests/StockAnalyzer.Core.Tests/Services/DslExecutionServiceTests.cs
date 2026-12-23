using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.ReadOnly.Search;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class DslExecutionServiceTests
{
    [Fact]
    public void GetActiveLimits_WithoutProfileService_ReturnsStandardContract()
    {
        var service = new DslExecutionService();

        CalculatorLimits limits = service.GetActiveLimits();

        Assert.Equal(DslExpansionMode.StandardContract, limits.ExpansionMode);
        Assert.Equal(CalculatorLimits.Default.MaxArrayLength, limits.MaxArrayLength);
        Assert.Equal(CalculatorLimits.Default.MaxArenaElements, limits.MaxArenaElements);
        Assert.Equal(CalculatorLimits.Default.MaxExecutionOps, limits.MaxExecutionOps);
    }

    [Fact]
    public async Task EvaluateBatchAsync_WithHighPerformanceProfile_ExpandsBeyondStandardContract()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "dsl-exec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string profilePath = Path.Combine(tempDir, PerformanceProfile.ConfigFileName);
            PerformanceProfileService profileService = PerformanceProfileService.CreateFromConfigPath(profilePath);
            await profileService.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);

            using var coordinator = new ResourceBudgetCoordinator(profileService);
            var service = new DslExecutionService(profileService, resourceBudgetCoordinator: coordinator);

            CalculatorLimits active = service.GetActiveLimits();
            Assert.Equal(DslExpansionMode.ProfileExpanded, active.ExpansionMode);
            Assert.True(active.MaxArrayLength > CalculatorLimits.Default.MaxArrayLength);
            Assert.True(active.MaxExecutionOps > CalculatorLimits.Default.MaxExecutionOps);

            int sampleCount = Math.Min(300_000, Math.Min(active.MaxArrayLength, active.MaxArenaElements / 2));
            Assert.True(sampleCount > 2_048);

            var request = new DslExecutionRequest(
                ScalarVariables: new Dictionary<string, decimal>(StringComparer.Ordinal),
                ArrayVariables: null,
                Expressions: new[]
                {
                    new ExpressionCalculator.CalculatorBatchItem("series", $"arange(0, {sampleCount})"),
                    new ExpressionCalculator.CalculatorBatchItem("total", "sum(series)"),
                });

            DslExecutionResult result = await service.EvaluateBatchAsync(request);

            Assert.Equal(DslExpansionMode.ProfileExpanded, result.EffectiveLimits.ExpansionMode);
            Assert.Equal(2, result.Results.Count);
            Assert.True(result.Results[0].IsOk, result.Results[0].Error?.Message);
            Assert.Equal(sampleCount, result.Results[0].ArrayValues!.Count);
            Assert.True(result.Results[1].IsOk, result.Results[1].Error?.Message);
            decimal expectedSum = (decimal)(sampleCount - 1) * sampleCount / 2m;
            Assert.Equal(expectedSum, result.Results[1].ScalarValue);
            Assert.Equal(0L, coordinator.CurrentReservedBytes);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void EvaluateBatch_WithSymbolBindings_ThrowsInvalidOperationException()
    {
        var service = new DslExecutionService();
        var request = new DslExecutionRequest(
            ScalarVariables: new Dictionary<string, decimal>(StringComparer.Ordinal),
            ArrayVariables: null,
            Expressions: new[] { new ExpressionCalculator.CalculatorBatchItem("r", "sum(px)") },
            SymbolBindings: new[] { new DslSymbolSeriesBinding("px", "7203.T", BarCount: 10) });

        var ex = Assert.Throws<InvalidOperationException>(() => service.EvaluateBatch(request));
        Assert.Contains("EvaluateBatchAsync", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluateBatchAsync_WithSymbolBindings_LoadsChronologicalOhlcvSeries()
    {
        var dataService = new RecordingStubDataService(symbol =>
        {
            var baseDate = new DateTime(2026, 1, 1);
            return Enumerable.Range(0, 6)
                .Select(i => new CandleData(
                    Timestamp: baseDate.AddDays(i),
                    Open: 100m + i,
                    High: 110m + i,
                    Low: 90m + i,
                    Close: 100m + (i * 10m),
                    Volume: 1_000L + i))
                .ToArray();
        });

        var service = new DslExecutionService(dataService: dataService);
        var request = new DslExecutionRequest(
            ScalarVariables: new Dictionary<string, decimal>(StringComparer.Ordinal) { ["k"] = 2m },
            ArrayVariables: null,
            Expressions: new[]
            {
                // Tail 3 of 6 bars -> closes [130, 140, 150] (avg = 140), volumes [1003, 1004, 1005]
                new ExpressionCalculator.CalculatorBatchItem("avg_close", "sum(px) / 3 + k"),
                new ExpressionCalculator.CalculatorBatchItem("last_vol", "vol[2]"),
                new ExpressionCalculator.CalculatorBatchItem("first_vol", "vol[0]"),
            },
            SymbolBindings: new[]
            {
                new DslSymbolSeriesBinding("px", "7203.T", TimeFrame.W1, BarCount: 3, Field: DslSymbolSeriesField.Close, IncludePartialBar: true),
                new DslSymbolSeriesBinding("vol", "7203.T", TimeFrame.W1, BarCount: 3, Field: DslSymbolSeriesField.Volume, IncludePartialBar: true),
            });

        DslExecutionResult result = await service.EvaluateBatchAsync(request);

        Assert.Equal(2, dataService.Requests.Count);
        Assert.Equal(("7203.T", TimeFrame.W1, 3, true), dataService.Requests[0]);
        Assert.True(result.Results[0].IsOk, result.Results[0].Error?.Message);
        Assert.Equal(142m, result.Results[0].ScalarValue);
        Assert.Equal(1_005m, result.Results[1].ScalarValue);
        Assert.Equal(1_003m, result.Results[2].ScalarValue);
    }

    [Fact]
    public async Task EvaluateBatchAsync_ValidationGuards_RejectInvalidBindings()
    {
        var serviceWithoutData = new DslExecutionService();
        var missingDataReq = new DslExecutionRequest(
            ScalarVariables: new Dictionary<string, decimal>(StringComparer.Ordinal),
            ArrayVariables: null,
            Expressions: new[] { new ExpressionCalculator.CalculatorBatchItem("r", "sum(px)") },
            SymbolBindings: new[] { new DslSymbolSeriesBinding("px", "AAPL", BarCount: 5) });

        await Assert.ThrowsAsync<InvalidOperationException>(() => serviceWithoutData.EvaluateBatchAsync(missingDataReq));

        var dataService = new RecordingStubDataService(_ => Array.Empty<CandleData>());
        var service = new DslExecutionService(dataService: dataService);

        var invalidIdReq = missingDataReq with
        {
            SymbolBindings = new[] { new DslSymbolSeriesBinding("sum", "AAPL", BarCount: 5) },
        };
        await Assert.ThrowsAsync<ArgumentException>(() => service.EvaluateBatchAsync(invalidIdReq));

        var outOfRangeBarCountReq = missingDataReq with
        {
            SymbolBindings = new[] { new DslSymbolSeriesBinding("px", "AAPL", BarCount: CalculatorLimits.Default.MaxArrayLength + 1) },
        };
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.EvaluateBatchAsync(outOfRangeBarCountReq));

        var duplicateScalarReq = missingDataReq with
        {
            ScalarVariables = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["px"] = 1m },
        };
        await Assert.ThrowsAsync<ArgumentException>(() => service.EvaluateBatchAsync(duplicateScalarReq));

        var duplicateBindingReq = missingDataReq with
        {
            SymbolBindings = new[]
            {
                new DslSymbolSeriesBinding("px", "AAPL", BarCount: 5),
                new DslSymbolSeriesBinding("px", "MSFT", BarCount: 5),
            },
        };
        await Assert.ThrowsAsync<ArgumentException>(() => service.EvaluateBatchAsync(duplicateBindingReq));
    }

    [Fact]
    public async Task EvaluateBatch_And_Async_CoordinateBudgetAndCancellation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "dsl-budget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string profilePath = Path.Combine(tempDir, PerformanceProfile.ConfigFileName);
            PerformanceProfileService profileService = PerformanceProfileService.CreateFromConfigPath(profilePath);
            await profileService.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);

            using var tinyCoordinator = new ResourceBudgetCoordinator(profileService, explicitCeilingBytes: 1_024);
            var deniedService = new DslExecutionService(profileService, resourceBudgetCoordinator: tinyCoordinator);

            var simpleReq = new DslExecutionRequest(
                ScalarVariables: new Dictionary<string, decimal>(StringComparer.Ordinal),
                ArrayVariables: null,
                Expressions: new[] { new ExpressionCalculator.CalculatorBatchItem("v", "1+2") });

            Assert.Throws<InvalidOperationException>(() => deniedService.EvaluateBatch(simpleReq));

            using var coordinator = new ResourceBudgetCoordinator(profileService);
            var service = new DslExecutionService(profileService, resourceBudgetCoordinator: coordinator);

            DslExecutionResult syncResult = service.EvaluateBatch(simpleReq);
            Assert.True(syncResult.Results[0].IsOk);
            Assert.Equal(3m, syncResult.Results[0].ScalarValue);
            Assert.Equal(0L, coordinator.CurrentReservedBytes);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.EvaluateBatchAsync(simpleReq, cts.Token));
            Assert.Equal(0L, coordinator.CurrentReservedBytes);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData(49, 50, true)]
    [InlineData(50, 50, true)]
    [InlineData(51, 50, false)]
    [InlineData(199, 200, true)]
    [InlineData(200, 200, true)]
    [InlineData(201, 200, false)]
    public async Task EffectiveDate_CombinedLimitUsesDeclaredInputsNotElementsAndRunsBeforeIo(int total, int cap, bool allowed)
    {
        var provider = new RecordingExternalProvider(new(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal, 0.25m, "ratio",
            EffectiveAsOf: new DateOnly(2026, 3, 31)));
        var registry = RegisteredTickerSource();
        var service = new DslExecutionService(externalDatasetProvider: provider, registeredTickerSource: registry.Object);
        var variables = Enumerable.Range(0, total - 2).ToDictionary(i => $"v{i}", _ => 1m, StringComparer.Ordinal);
        var legacy = new DslExecutionRequest(variables, new Dictionary<string, IReadOnlyList<decimal>>
        {
            ["arr"] = new decimal[60],
        }, new[] { new ExpressionCalculator.CalculatorBatchItem("result", "e + v0") });
        var request = new DslEffectiveDateExecutionRequest(legacy, new[] { ExternalBinding("e") }, cap);
        if (allowed)
        {
            var result = await service.EvaluateWithEffectiveDateAsync(request);
            Assert.Equal(1.25m, Assert.Single(result.Evaluation.Results).ScalarValue);
            Assert.Single(result.Bindings);
            Assert.Equal(1, provider.Calls);
        }
        else
        {
            var exception = await Assert.ThrowsAsync<DslEffectiveDateBindingException>(() => service.EvaluateWithEffectiveDateAsync(request));
            Assert.Equal(DslEffectiveDateBindingError.LimitExceeded, exception.Code);
            Assert.Equal(0, provider.Calls);
            registry.VerifyNoOtherCalls();
        }

        DslExecutionResult unmodified = service.EvaluateBatch(legacy with
        {
            Expressions = new[] { new ExpressionCalculator.CalculatorBatchItem("result", "v0 + 2") },
        });
        Assert.Equal(3m, Assert.Single(unmodified.Results).ScalarValue);
    }

    [Theory]
    [InlineData("existing", DslEffectiveDateBindingError.InvalidArgument)]
    [InlineData("array", DslEffectiveDateBindingError.InvalidArgument)]
    [InlineData("ohlcv", DslEffectiveDateBindingError.InvalidArgument)]
    [InlineData("expression", DslEffectiveDateBindingError.InvalidArgument)]
    [InlineData("duplicate", DslEffectiveDateBindingError.InvalidArgument)]
    [InlineData("sum", DslEffectiveDateBindingError.InvalidArgument)]
    [InlineData("has", DslEffectiveDateBindingError.NonDecimalValue)]
    [InlineData("unknown", DslEffectiveDateBindingError.UnknownDatasetOrField)]
    public async Task EffectiveDate_RejectsNameCollisionsAndNonNumericSelectorsBeforeAnyRead(string name, DslEffectiveDateBindingError error)
    {
        var provider = new RecordingExternalProvider(default);
        var registry = RegisteredTickerSource();
        var service = new DslExecutionService(externalDatasetProvider: provider, registeredTickerSource: registry.Object);
        var calculator = new DslExecutionRequest(
            new Dictionary<string, decimal> { ["existing"] = 1m },
            new Dictionary<string, IReadOnlyList<decimal>> { ["array"] = new decimal[10] },
            new[] { new ExpressionCalculator.CalculatorBatchItem("expression", "existing") },
            new[] { new DslSymbolSeriesBinding("ohlcv", "7203-T") });
        var binding = name switch
        {
            "has" => new DslEffectiveDateScalarBinding("e", new("search_tags", "has:theme:abc", "7203-T", new(2026, 4, 1))),
            "unknown" => new DslEffectiveDateScalarBinding("e", new("search_relations", "outbound_max:supplier:percent", "7203-T", new(2026, 4, 1))),
            _ => ExternalBinding(name),
        };
        var exception = await Assert.ThrowsAsync<DslEffectiveDateBindingException>(() =>
            service.EvaluateWithEffectiveDateAsync(new(calculator, name == "duplicate" ? new[] { binding, binding } : new[] { binding })));
        Assert.Equal(error, exception.Code);
        Assert.Equal(0, provider.Calls);
        registry.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(DslEffectiveDatePurpose.HistoricalBacktest)]
    [InlineData(DslEffectiveDatePurpose.StrategySimulation)]
    [InlineData(DslEffectiveDatePurpose.HistoricalFeatureGeneration)]
    public async Task EffectiveDate_RejectsHistoricalUseWithoutProviderRead(DslEffectiveDatePurpose purpose)
    {
        var provider = new RecordingExternalProvider(default);
        var registry = RegisteredTickerSource();
        var service = new DslExecutionService(externalDatasetProvider: provider, registeredTickerSource: registry.Object);
        var exception = await Assert.ThrowsAsync<DslEffectiveDateBindingException>(() =>
            service.EvaluateWithEffectiveDateAsync(new(EffectiveDateCalculator("e"), new[] { ExternalBinding("e") }, Purpose: purpose)));
        Assert.Equal(DslEffectiveDateBindingError.HistoricalUseNotSupported, exception.Code);
        Assert.Equal(0, provider.Calls);
        registry.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EffectiveDate_BindsZeroAndDeduplicatesLookupsWithoutClaimingPublicationDate()
    {
        var provider = new RecordingExternalProvider(new(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal, 0m, "count"));
        var registry = RegisteredTickerSource();
        var service = new DslExecutionService(externalDatasetProvider: provider, registeredTickerSource: registry.Object);
        var first = new DslEffectiveDateScalarBinding("e", new("search_relations", "outbound_count:supplier", "7203.T", new(2026, 4, 1)));
        var second = new DslEffectiveDateScalarBinding("f", first.Lookup with { CanonicalSymbol = "7203-T" });
        var result = await service.EvaluateWithEffectiveDateAsync(new(EffectiveDateCalculator("e+f"), new[] { first, second }));
        Assert.Equal(0m, Assert.Single(result.Evaluation.Results).ScalarValue);
        Assert.Equal(1, provider.Calls);
        Assert.Equal("Effective-Date PIT", result.Classification);
        Assert.Contains("March 31 but published May 15", result.AvailabilityCaveat, StringComparison.Ordinal);
        Assert.All(result.Bindings, item =>
        {
            Assert.Equal("7203-T", item.CanonicalSymbol);
            Assert.Equal(new DateOnly(2026, 4, 1), item.RequestedEffectiveDate);
            Assert.Null(item.SelectedEffectiveDate);
            Assert.Equal("count", item.UnitOrCurrency);
        });
    }

    [Theory]
    [InlineData(ExternalDatasetLookupStatus.NoStore, ExternalDatasetValueKind.None, null, 0, DslEffectiveDateBindingError.NoStore)]
    [InlineData(ExternalDatasetLookupStatus.NoDataAsOf, ExternalDatasetValueKind.None, null, 0, DslEffectiveDateBindingError.NoDataAsOf)]
    [InlineData(ExternalDatasetLookupStatus.DataSourceUnreadable, ExternalDatasetValueKind.None, null, 0, DslEffectiveDateBindingError.DataSourceUnreadable)]
    [InlineData(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Bool, "ratio", 1, DslEffectiveDateBindingError.NonDecimalValue)]
    [InlineData(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.String, "ratio", 1, DslEffectiveDateBindingError.NonDecimalValue)]
    [InlineData(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Date, "ratio", 1, DslEffectiveDateBindingError.NonDecimalValue)]
    [InlineData(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal, "percent", 1, DslEffectiveDateBindingError.InvalidSourceEvidence)]
    [InlineData(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal, "ratio", 2, DslEffectiveDateBindingError.InvalidSourceEvidence)]
    public async Task EffectiveDate_DoesNotCoerceMissingWrongTypeUnitOrFutureEvidence(
        ExternalDatasetLookupStatus status, ExternalDatasetValueKind kind, string? unit, int dateDay, DslEffectiveDateBindingError error)
    {
        DateOnly? selectedDate = dateDay == 0 ? null : new DateOnly(2026, 4, dateDay);
        var provider = new RecordingExternalProvider(new(status, kind, 0.1m, unit, EffectiveAsOf: selectedDate));
        var service = new DslExecutionService(externalDatasetProvider: provider, registeredTickerSource: RegisteredTickerSource().Object);
        var exception = await Assert.ThrowsAsync<DslEffectiveDateBindingException>(() =>
            service.EvaluateWithEffectiveDateAsync(new(EffectiveDateCalculator("e"), new[] { ExternalBinding("e") })));
        Assert.Equal(error, exception.Code);
        Assert.Equal("e", exception.VariableName);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task EffectiveDate_RequiresAnActuallyRegisteredTickerAndHonorsCancellation()
    {
        var provider = new RecordingExternalProvider(default);
        var registry = RegisteredTickerSource();
        var service = new DslExecutionService(externalDatasetProvider: provider, registeredTickerSource: registry.Object);
        var missing = new DslEffectiveDateScalarBinding("e", ExternalBinding("e").Lookup with { CanonicalSymbol = "MSFT" });
        var request = new DslEffectiveDateExecutionRequest(EffectiveDateCalculator("e"), new[] { missing });
        Assert.Equal(DslEffectiveDateBindingError.UnregisteredSymbol,
            (await Assert.ThrowsAsync<DslEffectiveDateBindingException>(() => service.EvaluateWithEffectiveDateAsync(request))).Code);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.EvaluateWithEffectiveDateAsync(request, canceled.Token));
        Assert.Equal(0, provider.Calls);
    }

    private static DslExecutionRequest EffectiveDateCalculator(string expression) =>
        new(new Dictionary<string, decimal>(), null, new[] { new ExpressionCalculator.CalculatorBatchItem("result", expression) });

    private static DslEffectiveDateScalarBinding ExternalBinding(string name) =>
        new(name, new("search_relations", "outbound_max:supplier:ratio", "7203.T", new(2026, 4, 1)));

    [Fact]
    public async Task EffectiveDate_FailsClosedOnUnavailableMasterEvenIfDailyAvailabilityCanReturnTheTicker()
    {
        var provider = new RecordingExternalProvider(default);
        var source = new Mock<IReadOnlyMarketDataSource>(MockBehavior.Strict);
        source.Setup(api => api.GetVerifiedRegisteredTickersAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DataUnavailableException("The master is unavailable."));
        source.Setup(api => api.GetAvailableTickersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "7203-T" });

        var service = new DslExecutionService(externalDatasetProvider: provider, registeredTickerSource: source.Object);
        var request = new DslEffectiveDateExecutionRequest(EffectiveDateCalculator("e"), new[] { ExternalBinding("e") });
        var error = await Assert.ThrowsAsync<DslEffectiveDateBindingException>(() => service.EvaluateWithEffectiveDateAsync(request));
        Assert.Equal(DslEffectiveDateBindingError.DataSourceUnreadable, error.Code);
        Assert.Equal(0, provider.Calls);
        source.Verify(api => api.GetAvailableTickersAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private static Mock<IReadOnlyMarketDataSource> RegisteredTickerSource()
    {
        var source = new Mock<IReadOnlyMarketDataSource>(MockBehavior.Strict);
        source.Setup(api => api.GetVerifiedRegisteredTickersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "7203-T" });
        return source;
    }

    private sealed class RecordingExternalProvider(ExternalSearchDatasetLookupResult value) : IExternalSearchDatasetProvider
    {
        public int Calls { get; private set; }

        public ValueTask<ExternalSearchDatasetLookupResult> TryGetValueAsync(
            in ExternalSearchDatasetLookupRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(value);
        }
    }

    private sealed class RecordingStubDataService : IDataService
    {
        private readonly Func<string, IReadOnlyList<CandleData>> _loader;

        public RecordingStubDataService(Func<string, IReadOnlyList<CandleData>> loader)
        {
            _loader = loader;
        }

        public List<(string Symbol, TimeFrame TimeFrame, int Count, bool IncludePartialBar)> Requests { get; } = new();

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => LoadCandlesAsync(symbol, timeFrame, count, includePartialBar: false, CancellationToken.None);

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(
            string symbol,
            TimeFrame timeFrame,
            int count,
            bool includePartialBar,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add((symbol, timeFrame, count, includePartialBar));
            return Task.FromResult(_loader(symbol));
        }
    }
}

[Collection(nameof(StockAnalyzer.Core.Tests.Calculator.DslMatrixCancellationCollection))]
public sealed class DslProfileMatrixLeaseTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task MatMul_ExpandedServiceCancelsAfterKernelRentAndPublishesNoBatch()
    {
        using var fixture = StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create(readOnly: false);
        var profile = PerformanceProfileService.CreateFromConfigPath(Path.Combine(fixture.Root, PerformanceProfile.ConfigFileName));
        await profile.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);
        using var coordinator = new ResourceBudgetCoordinator(profile);
        var service = new DslExecutionService(profile, resourceBudgetCoordinator: coordinator);
        var limits = service.GetActiveLimits();
        Assert.Equal(DslExpansionMode.ProfileExpanded, limits.ExpansionMode);

        const int n = 256;
        int Entry(int i, int j) => (i + 2 * j) % 5 - 2;
        decimal[] input = Enumerable.Range(0, n * n).Select(k => (decimal)Entry(k / n, k % n)).ToArray();
        var request = new DslExecutionRequest(new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["a"] = input },
            new[] { new ExpressionCalculator.CalculatorBatchItem("first", "1"),
                    new ExpressionCalculator.CalculatorBatchItem("product", $"mat_mul(a,{n},{n},a,{n},{n})") });

        string CheckProduct()
        {
            var batch = service.EvaluateBatch(request);
            Assert.Equal(limits, batch.EffectiveLimits);
            Assert.Equal(2, batch.Results.Count);
            Assert.Equal(1m, batch.Results[0].ScalarValue);
            Assert.True(batch.Results[1].IsOk, batch.Results[1].Error?.Message);
            var actual = batch.Results[1].ArrayValues!;
            Assert.Equal(input.Length, actual.Count);
            int[,] expected = new int[5, 5];
            for (int i = 0; i < 5; ++i)
                for (int j = 0; j < 5; ++j)
                    for (int k = 0; k < n; ++k) expected[i, j] += Entry(i, k) * Entry(k, j);
            var bytes = new byte[sizeof(int) * actual.Count];
            for (int k = 0; k < actual.Count; ++k)
            {
                Assert.Equal((decimal)expected[k / n % 5, k % n % 5], actual[k]);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(k * sizeof(int)), (int)actual[k]);
            }
            Assert.Equal(0L, coordinator.CurrentReservedBytes);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        }

        string normalHash = CheckProduct();
        // The expanded guard is not the standard guard, even when the caller exceeds it.
        var rejected = service.EvaluateBatch(request with { Expressions = new[] {
            new ExpressionCalculator.CalculatorBatchItem("x", $"mat_mul(a,{limits.MaxArrayLength + 1L},1,a,1,1)") } });
        Assert.Equal(CalculatorErrorCode.DomainError, rejected.Results[0].Error!.Code);
        Assert.Equal("Domain error in 'mat_mul' at position 0.", rejected.Results[0].Error!.Message);
        var doubleBefore = LargeBufferPool<double>.GetSnapshot();
        var decimalBefore = LargeBufferPool<decimal>.GetSnapshot();
        using var cancel = new CancellationTokenSource();
        DslExecutionResult? published = null;
        Task task = Task.Factory.StartNew(() => { published = service.EvaluateBatch(request, cancel.Token); },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        // Snapshot from this non-parallel collection: one outer conversion buffer plus one kernel buffer.
        LargeBufferPoolSnapshot observed = default;
        bool reached;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            reached = SpinWait.SpinUntil(() =>
                (observed = LargeBufferPool<double>.GetSnapshot()).ActiveLargeLeases >= doubleBefore.ActiveLargeLeases + 2
                || task.IsCompleted, TimeSpan.FromSeconds(10));
        }
        finally { cancel.Cancel(); }
        var cancelAt = clock.Elapsed;
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(20)));
        clock.Stop();
        Assert.True(reached);
        Assert.True(observed.ActiveLargeLeases >= doubleBefore.ActiveLargeLeases + 2);
        Assert.Equal(cancel.Token, exception.CancellationToken);
        Assert.Null(published); // Even "first", which ran before mat_mul, must not be published.
        Assert.Equal(0L, coordinator.CurrentReservedBytes);
        void CheckPool(string type, LargeBufferPoolSnapshot before, LargeBufferPoolSnapshot after)
        {
            Assert.Equal(before.ActiveLargeLeases, after.ActiveLargeLeases);
            Assert.Equal(after.SharedRents - before.SharedRents, after.SharedReturns - before.SharedReturns);
            Assert.Equal(after.LargeRents - before.LargeRents, after.LargeReturns - before.LargeReturns);
            output.WriteLine($"{type}|shared={after.SharedRents-before.SharedRents}/{after.SharedReturns-before.SharedReturns}|large={after.LargeRents-before.LargeRents}/{after.LargeReturns-before.LargeReturns}|active={before.ActiveLargeLeases}/{after.ActiveLargeLeases}");
        }
        CheckPool("double", doubleBefore, LargeBufferPool<double>.GetSnapshot());
        CheckPool("decimal", decimalBefore, LargeBufferPool<decimal>.GetSnapshot());
        Assert.Equal(normalHash, CheckProduct());
        output.WriteLine($"LC03|profile={limits.ExpansionMode}|maxArray={limits.MaxArrayLength}|maxArena={limits.MaxArenaElements}|maxOps={limits.MaxExecutionOps}|n={n}|i32le={normalHash}|sameToken=true|published=0|observedLeases={observed.ActiveLargeLeases-doubleBefore.ActiveLargeLeases}|cancelReturnedMs={cancelAt.TotalMilliseconds:F3}|afterCancelMs={(clock.Elapsed-cancelAt).TotalMilliseconds:F3}|recovered=true");
    }
}

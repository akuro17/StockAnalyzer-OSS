using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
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

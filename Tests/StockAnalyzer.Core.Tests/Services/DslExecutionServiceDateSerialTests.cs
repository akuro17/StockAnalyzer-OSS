#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class DslExecutionServiceDateSerialTests
{
    private sealed class StubCandleDataService(IReadOnlyList<CandleData> candles) : IDataService
    {
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => Task.FromResult(candles);

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(
            string symbol,
            TimeFrame timeFrame,
            int count,
            bool includePartialBar,
            CancellationToken cancellationToken = default)
            => Task.FromResult(candles);
    }

    [Fact]
    public async Task EvaluateBatchAsync_DateSerial_SuppliesDailyAndIntradaySeriesMatchingCloseLength()
    {
        // Intraday bars across 2026-01-15 (UTC & Local/Unspecified kinds) and 2026-01-16:
        // must extract calendar dates without timezone shift and match OHLCV array lengths.
        var candles = new CandleData[]
        {
            new(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 100m, 102m, 99m, 101m, 1000L),
            new(new DateTime(2026, 1, 15, 23, 30, 0, DateTimeKind.Local), 101m, 103m, 100m, 102m, 1200L),
            new(new DateTime(2026, 1, 16, 9, 0, 0, DateTimeKind.Unspecified), 102m, 105m, 101m, 104m, 1500L),
        };

        var service = new DslExecutionService(dataService: new StubCandleDataService(candles));
        var request = new DslExecutionRequest(
            ScalarVariables: new Dictionary<string, decimal>(StringComparer.Ordinal),
            ArrayVariables: null,
            Expressions: new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("len_match", "arr_len(dt) == arr_len(px) ? 1 : 0"),
                new ExpressionCalculator.CalculatorBatchItem("same_day", "dt[0] == dt[1] ? 1 : 0"),
                new ExpressionCalculator.CalculatorBatchItem("d0_year", "date_year(dt[0])"),
                new ExpressionCalculator.CalculatorBatchItem("d0_day", "date_day(dt[0])"),
                new ExpressionCalculator.CalculatorBatchItem("d2_diff", "days_between(dt[0], dt[2])"),
            },
            SymbolBindings: new[]
            {
                new DslSymbolSeriesBinding("px", "7203.T", TimeFrame.D1, BarCount: 10, Field: DslSymbolSeriesField.Close),
                new DslSymbolSeriesBinding("dt", "7203.T", TimeFrame.D1, BarCount: 10, Field: DslSymbolSeriesField.DateSerial),
            });

        DslExecutionResult result = await service.EvaluateBatchAsync(request);

        Assert.Equal(5, result.Results.Count);
        Assert.All(result.Results, r => Assert.True(r.IsOk, r.Error?.Message));
        Assert.Equal(1m, result.Results[0].ScalarValue);
        Assert.Equal(1m, result.Results[1].ScalarValue);
        Assert.Equal(2026m, result.Results[2].ScalarValue);
        Assert.Equal(15m, result.Results[3].ScalarValue);
        Assert.Equal(1m, result.Results[4].ScalarValue);
    }

    [Fact]
    public void ExtractChronologicalSeries_HandlesEmptyNonPositiveMaxBarsMinDateAndInvalidEnum()
    {
        var single = new[]
        {
            new CandleData(DateTime.MinValue, 10m, 10m, 10m, 10m, 0L),
        };

        Assert.Empty(DslExecutionService.ExtractChronologicalSeries(Array.Empty<CandleData>(), 10, DslSymbolSeriesField.DateSerial));
        Assert.Empty(DslExecutionService.ExtractChronologicalSeries(single, 0, DslSymbolSeriesField.DateSerial));
        Assert.Empty(DslExecutionService.ExtractChronologicalSeries(single, -5, DslSymbolSeriesField.Close));

        decimal[] minDateSerial = DslExecutionService.ExtractChronologicalSeries(single, 1, DslSymbolSeriesField.DateSerial);
        Assert.Equal(new[] { -719162m }, minDateSerial);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DslExecutionService.ExtractChronologicalSeries(single, 1, (DslSymbolSeriesField)99));
    }
}

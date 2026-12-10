using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Analysis;

/// <summary>
/// The Screener path of a two-symbol indicator when the two calendars differ: bars are paired by date, never by position.
/// </summary>
public sealed class CrossTickerScreenerCommonDateTests
{
    private const string Comparison = "OTHER";
    private const int Bars = 40;
    private const int HolidayIndex = 10;

    private static readonly DateTime Start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>A zig-zag with a drift, so a pairing shifted by one bar does not correlate at 1.</summary>
    private static decimal Close(int day) => 100m + (day * 37 % 17) + day * 0.3m;

    private static IReadOnlyList<CandleData> Primary()
        => Enumerable.Range(0, Bars).Select(i => new CandleData(Start.AddDays(i), Close(i), Close(i), Close(i), Close(i), 1000 + i)).ToList();

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void CrossCorrelationPairsByDateWhenTheComparisonSymbolHasAHoliday(int offset)
    {
        // The comparison close is an exact linear function of the primary close of the SAME date, with one date missing.
        List<CoreCandleData?> other = Enumerable.Range(0, Bars)
            .Where(i => i != HolidayIndex)
            .Select(i =>
            {
                decimal close = 2m * Close(i) + 5m;
                return (CoreCandleData?)new CoreCandleData(Start.AddDays(i), close, close, close, close, 1000);
            })
            .ToList();
        var secondary = new ScreenerSecondaryCandles(new Dictionary<string, IReadOnlyList<CoreCandleData?>>(StringComparer.OrdinalIgnoreCase) { [Comparison] = other });
        var side = new ScreenerIndicatorSideConfig
        {
            IndicatorType = IndicatorType.CrossCorrelation,
            OutputName = "Main",
            Parameters = new Dictionary<string, object>
            {
                ["ComparisonSymbol"] = Comparison,
                ["Period"] = 8,
                ["Lag"] = 0,
                ["EnableDynamicLag"] = false,
                ["CalculationMode"] = CorrelationCalculationMode.PriceLevel,
            },
            Offset = offset,
        };

        decimal? value = new ScreenerValueExtractor().ExtractValueNullable(side, Primary(), default, secondary);

        Assert.NotNull(value);
        Assert.InRange(value!.Value, 0.999999m, 1.000001m);
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Backtest.Engine;
using Xunit;

namespace StockAnalyzer.Core.Tests.Backtest;

/// <summary>
/// Integration-level proof (through the real, public <see cref="BacktestEngine.Run"/> entry point) for
/// Task 6a of docs/sa_implementation_plan_BacktestOutputNameSupport: <see cref="StrategyIndicatorRequest.OutputName"/>
/// must select the named series of a multi-series indicator's <see cref="IIndicatorResult"/>, in both the
/// same-Frame and foreign-Frame branches of <c>BacktestEngine.PrepareIndicators</c>, and a request that
/// omits it (or that names a series the result does not have) must fall back to the Main series exactly as
/// before this field existed (existing-behavior-preservation regression guard).
/// </summary>
public class BacktestEngineOutputNameTests
{
    private static readonly DateTime DailyStart = new(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc); // Monday

    private static CandleData DailyBar(int dayOffset, decimal close)
        => new(DailyStart.AddDays(dayOffset), close, close, close, close, 1000);

    private static CandleData WeeklyBar(int weekOffset, decimal close)
        => new(DailyStart.AddDays(weekOffset * 7), close, close, close, close, 1000);

    // For period 1, Main = Close and Upper = Close * 1.10 from the very first bar.
    private static CoreEnvelopeParameter EnvelopeParameters() => new() { Period = 1, Deviation = 0.10m };

    /// <summary>Never trades; only records each bar's indicator reading so the test can assert on which series was read.</summary>
    private sealed class RecordingStrategy : IBacktestStrategy
    {
        private readonly IReadOnlyList<StrategyIndicatorRequest> _requests;
        public string Name => "Recording";
        public List<decimal?> Recorded { get; } = new();

        public RecordingStrategy(IReadOnlyList<StrategyIndicatorRequest> requests) => _requests = requests;

        public IReadOnlyList<StrategyIndicatorRequest> GetRequiredIndicators() => _requests;

        public StrategyOrderRequest? Evaluate(StrategyContext context)
        {
            Recorded.Add(context.Indicators.ValueAt(_requests[0].Key, context.BarIndex));
            return null;
        }
    }

    private static BacktestConfiguration MakeConfig() => new()
    {
        InitialCapital = 1000m,
        SizingModel = PositionSizingModel.FixedQuantity,
        SizingParameter = 1m,
        InitialMarginRatio = 1m,
        MaintenanceMarginRatio = 0.5m,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameFrameRequest_OutputNameOmittedOrUnknown_MatchesMainSeriesExactly(bool unknownOutput)
    {
        ImmutableArray<CandleData> dailyBars = ImmutableArray.Create(DailyBar(0, 10m), DailyBar(1, 20m));
        var input = new BacktestInput(dailyBars, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion,
            DailyStart, DailyStart.AddDays(10), 0, 0);

        var requests = new[] { unknownOutput
            ? new StrategyIndicatorRequest("envelope", IndicatorType.Envelope, EnvelopeParameters(), OutputName: "Unknown")
            : new StrategyIndicatorRequest("envelope", IndicatorType.Envelope, EnvelopeParameters()) };
        var strategy = new RecordingStrategy(requests);

        new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), strategy);

        Assert.Equal(new decimal?[] { 10m, 20m }, strategy.Recorded);
    }

    [Fact]
    public void SameFrameRequest_OutputNameUpper_ExtractsUpperSeriesNotMain()
    {
        ImmutableArray<CandleData> dailyBars = ImmutableArray.Create(DailyBar(0, 10m), DailyBar(1, 20m));
        var input = new BacktestInput(dailyBars, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion,
            DailyStart, DailyStart.AddDays(10), 0, 0);

        var requests = new[] { new StrategyIndicatorRequest("envelope-upper", IndicatorType.Envelope, EnvelopeParameters(), null, "Upper") };
        var strategy = new RecordingStrategy(requests);

        new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), strategy);

        Assert.Equal(new decimal?[] { 11m, 22m }, strategy.Recorded);
    }

    [Fact]
    public void ForeignFrameRequest_OutputNameUpper_ExtractsUpperSeriesBeforeAlignment()
    {
        ImmutableArray<CandleData> dailyBars = ImmutableArray.Create(
            DailyBar(0, 1m), DailyBar(1, 1m), DailyBar(6, 1m), // still inside week 1
            DailyBar(7, 1m));                                   // week 2 -> week 1 now closed

        // Two weekly bars needed: TimeframeAlignment only treats week 1 as "closed" once week 2's own
        // bar exists (it steps back one index from the period containing the current base bar).
        ImmutableArray<CandleData> weeklyBars = ImmutableArray.Create(WeeklyBar(0, 50m), WeeklyBar(1, 999m));

        var input = new BacktestInput(
            dailyBars, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion,
            DailyStart, DailyStart.AddDays(30), 0, 0,
            additionalTimeframeBars: new Dictionary<TimeFrame, ImmutableArray<CandleData>> { [TimeFrame.W1] = weeklyBars });

        var requests = new[] { new StrategyIndicatorRequest("weekly-envelope-upper", IndicatorType.Envelope, EnvelopeParameters(), TimeFrame.W1, "Upper") };
        var strategy = new RecordingStrategy(requests);

        new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), strategy);

        // Week 1 has Close = 50: Upper = 50 * 1.10, visible only once the weekly bar closes.
        Assert.Equal(new decimal?[] { null, null, null, 55m }, strategy.Recorded);
    }
}

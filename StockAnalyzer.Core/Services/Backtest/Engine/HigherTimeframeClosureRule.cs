namespace StockAnalyzer.Core.Services.Backtest.Engine;

/// <summary>
/// Controls when a higher-timeframe period bar is considered closed and visible to a base-timeframe bar.
/// </summary>
public enum HigherTimeframeClosureRule
{
    /// <summary>
    /// Legacy rule: a higher-timeframe period is visible only once the next higher-timeframe period bar has started.
    /// </summary>
    StrictNextPeriodStart = 0,

    /// <summary>
    /// Calendar closure rule matching Screener <see cref="TimeFrameAggregator.IsPartialPeriod"/>: a higher-timeframe
    /// period is visible once its calendar period end is on or before the base bar's period end.
    /// </summary>
    CalendarPeriodEnd = 1,
}

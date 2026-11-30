namespace StockAnalyzer.Core.Models.Backtest.Engine;

/// <summary>
/// Defines the bar unit used for <see cref="BacktestConditionSide.Offset"/> and the higher-timeframe
/// closure rule applied when evaluating that side.
/// </summary>
public enum BacktestOffsetUnit
{
    /// <summary>
    /// Legacy behavior: offsets count base-timeframe bars after strict next-period-start alignment.
    /// </summary>
    BaseBar = 0,

    /// <summary>
    /// Screener-equivalent higher-frame read: offsets count periods of the side's own frame AND
    /// selects the <c>CalendarPeriodEnd</c> closure rule. Even when <c>Offset == 0</c>, <c>CalendarPeriodEnd</c>
    /// differs from <see cref="BaseBar"/> on a base bar whose date is the last calendar day of the higher
    /// period (e.g., a month-end trading day for MN1); do NOT optimize <c>SideFrameBar &amp;&amp; Offset == 0</c>
    /// into the <see cref="BaseBar"/> path.
    /// </summary>
    SideFrameBar = 1,
}

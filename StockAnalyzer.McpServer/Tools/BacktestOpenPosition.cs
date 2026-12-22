using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Reporting;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>How a run ended: flat, with one open position the tool could describe, or with an open position whose entry fill could not be identified.</summary>
internal enum OpenPositionStatus
{
    /// <summary>The run ended flat (or evaluated no bar).</summary>
    None,

    /// <summary>The run ended with exactly one open position and <see cref="OpenPositionReading.Position"/> describes it.</summary>
    Resolved,

    /// <summary>The run ended in the market but the entry could not be matched to the position; nothing is guessed.</summary>
    Unresolved,
}

/// <summary>
/// The position still open at the end of a backtest. <see cref="UnrealizedNet"/> is everything of the report's total result that no closed trade carries:
/// the mark-to-market of the position at the last evaluated close, minus the entry fee already paid, minus (only when shortBorrowAnnualRate is above 0)
/// the borrow fees charged so far, which the engine debits to cash without putting them into any trade's closedNet.
/// </summary>
internal sealed record OpenPositionView(
    TradeSide Side,
    DateTime EntryTime,
    decimal EntryPrice,
    decimal Quantity,
    decimal EntryFee,
    DateTime ValuationTime,
    decimal UnrealizedNet);

internal readonly record struct OpenPositionReading(OpenPositionStatus Status, OpenPositionView? Position, string? UnresolvedReason = null);

/// <summary>
/// Derives the open position of a finished run from the engine's own records (the equity curve, the fills and the closed trades); the engine is not
/// changed. Used by sa_run_backtest (which describes the position) and by the sweep tools (which only count runs that end open), so that "open at the end"
/// has one definition: <see cref="ExposureMetricsCalculator.IsInMarket"/> on the last equity point.
/// </summary>
internal static class BacktestOpenPosition
{
    internal const string UnmatchedEntryCount = "UNMATCHED_ENTRY_COUNT";
    internal const string EntrySideMarketValueMismatch = "ENTRY_SIDE_MARKET_VALUE_MISMATCH";

    /// <summary>True when the last equity point of the run shows a position (the single definition of "open at the end").</summary>
    public static bool IsOpenAtEnd(BacktestResult result)
        => !result.EquityPoints.IsEmpty && ExposureMetricsCalculator.IsInMarket(result.EquityPoints[^1]);

    /// <summary>
    /// The engine holds at most one position, closes it with exactly one exit fill per trade and opens it with one entry fill, so a run that ends open
    /// has <c>Fills.Length - 2 * Trades.Length == 1</c> and the unmatched entry fill is the last fill (a same-bar reversal records the exit before the entry).
    /// Any other combination is reported as <see cref="OpenPositionStatus.Unresolved"/>.
    /// </summary>
    public static OpenPositionReading Read(BacktestResult result)
    {
        if (!IsOpenAtEnd(result))
        {
            return new OpenPositionReading(OpenPositionStatus.None, null);
        }

        if (result.Fills.Length - (2 * result.Trades.Length) != 1)
        {
            return new OpenPositionReading(OpenPositionStatus.Unresolved, null, UnmatchedEntryCount);
        }

        EquityPoint last = result.EquityPoints[^1];
        BacktestFill entry = result.Fills[^1];
        TradeSide side = entry.Side == OrderSide.Buy ? TradeSide.Long : TradeSide.Short;
        bool sideMatchesBook = side == TradeSide.Long ? last.MarketValue > 0m : last.MarketValue < 0m;
        if (!sideMatchesBook)
        {
            return new OpenPositionReading(OpenPositionStatus.Unresolved, null, EntrySideMarketValueMismatch);
        }

        decimal closedNet = 0m;
        foreach (BacktestTrade trade in result.Trades)
        {
            closedNet += trade.ClosedNet;
        }

        decimal unrealizedNet = (last.Equity - result.Configuration.InitialCapital) - closedNet;
        return new OpenPositionReading(
            OpenPositionStatus.Resolved,
            new OpenPositionView(side, entry.FillTime, entry.Price, entry.Quantity, entry.Commission, last.Timestamp, unrealizedNet));
    }
}

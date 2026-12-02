namespace StockAnalyzer.Core.Models.Backtest.Engine;

/// <summary>
/// The <see cref="BacktestTrade.ExitReason"/> texts the condition-based strategy gives to its risk and time exits: the single definition for the strategy that
/// writes them and for every reader that tests them. Changing a value changes the reason text a client sees.
/// </summary>
public static class BacktestExitReasons
{
    public const string StopLoss = "Stop-Loss breach";
    public const string TakeProfit = "Take-Profit breach";
    public const string AtrStop = "ATR Stop";
    public const string AtrTarget = "ATR Target";
    public const string TrailingStop = "Trailing Stop";
    public const string TimeStop = "Time Stop";
}

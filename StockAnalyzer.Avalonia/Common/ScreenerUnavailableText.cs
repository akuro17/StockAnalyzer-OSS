using System;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Services.Screener;

namespace StockAnalyzer.Avalonia.Common;

/// <summary>The localized message of a <see cref="ScreenerUnavailableReason"/>, shared by the Screener tab's status line and the Ticker Dashboard signals.</summary>
internal static class ScreenerUnavailableText
{
    public static string KeyOf(ScreenerUnavailableReason reason) => reason switch
    {
        ScreenerUnavailableReason.NoDailyBars => "Signal_Unavailable_NoDailyBars",
        ScreenerUnavailableReason.ConditionLimit => "Signal_Unavailable_Limit",
        ScreenerUnavailableReason.TwoTickerOffDaily => "Screener_Status_TwoTickerOnlyDaily",
        ScreenerUnavailableReason.ComparisonSymbolRequired => "Screener_Status_TwoTickerNeedsSymbol",
        ScreenerUnavailableReason.ComparisonWithOtherFrames => "Screener_Status_TwoTickerWithOtherFrames",
        ScreenerUnavailableReason.TooManyComparisonSymbols => "Screener_Status_TwoTickerTooManySymbols",
        ScreenerUnavailableReason.ComparisonSymbolMissing => "Screener_Status_ComparisonSymbolMissing",
        ScreenerUnavailableReason.UniverseUnavailable => "Signal_Unavailable_Universe",
        ScreenerUnavailableReason.EvaluationFailed => "Signal_Unavailable_Error",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown reason.")
    };

    public static string Format(ScreenerUnavailableReason reason, string? argument)
        => string.Format(LocalizationManager.Instance[KeyOf(reason)], argument);
}

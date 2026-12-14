using System;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Compatibility forwarding wrapper delegating to <see cref="HexColorParser"/>.
/// Preserves the public <c>ChartColorParser</c> API for existing callers in <c>StockAnalyzer.Core.Rendering</c>.
/// </summary>
public static class ChartColorParser
{
    /// <summary>Maximum allowed raw input length before trimming (DoS guard).</summary>
    public const int MaxInputLength = HexColorParser.MaxInputLength;

    /// <summary>Parses a nullable string into an <see cref="IndicatorColor"/>.</summary>
    public static bool TryParse(string? input, out IndicatorColor color, out string errorReason)
        => HexColorParser.TryParse(input, out color, out errorReason);

    /// <summary>Parses a character span into an <see cref="IndicatorColor"/> without heap allocation.</summary>
    public static bool TryParse(ReadOnlySpan<char> input, out IndicatorColor color, out string errorReason)
        => HexColorParser.TryParse(input, out color, out errorReason);
}

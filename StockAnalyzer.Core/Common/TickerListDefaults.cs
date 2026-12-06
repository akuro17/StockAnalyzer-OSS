using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Common;

/// <summary>
/// Single source of truth for the default master ticker list used when initializing a fresh installation.
/// </summary>
public static class TickerListDefaults
{
    /// <summary>Default benchmark symbol seeded into a newly created <c>tickers.json</c> (S&amp;P 500 index).</summary>
    public const string DefaultTickerSymbol = "^GSPC";

    /// <summary>Immutable read-only default symbol sequence for newly created <c>tickers.json</c> files.</summary>
    public static IReadOnlyList<string> DefaultSymbols { get; } = Array.AsReadOnly(new[] { DefaultTickerSymbol });

    /// <summary>Creates a mutable list seeded with <see cref="DefaultSymbols"/>.</summary>
    public static List<string> CreateDefaultList() => new() { DefaultTickerSymbol };
}

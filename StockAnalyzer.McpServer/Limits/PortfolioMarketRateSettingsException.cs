using System;

namespace StockAnalyzer.McpServer.Limits;

/// <summary>A value of the portfolio market FX rate settings cannot be bound or is invalid; the message names the configuration key.</summary>
public sealed class PortfolioMarketRateSettingsException : Exception
{
    public PortfolioMarketRateSettingsException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

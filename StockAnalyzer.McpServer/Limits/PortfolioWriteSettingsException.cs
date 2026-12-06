using System;

namespace StockAnalyzer.McpServer.Limits;

/// <summary>A value of the portfolio write settings cannot be read; the message names the configuration key and holds no value and no path.</summary>
public sealed class PortfolioWriteSettingsException : Exception
{
    public PortfolioWriteSettingsException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

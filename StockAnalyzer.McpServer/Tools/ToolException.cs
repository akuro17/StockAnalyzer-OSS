using StockAnalyzer.Core.Services.Backtest.Rebalance;
using StockAnalyzer.Core.Services.Export;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>Closed portfolio failure classifications; no user-provided text determines wire values.</summary>
internal enum PortfolioFailureDetail { LedgerInvalid, NotReady, Busy, Unavailable }

/// <summary>A failure a tool reports to the client as an isError result: a catalogue code, a message, and optionally the argument and a hint.</summary>
internal sealed class ToolException : Exception
{
    public ToolException(
        string code,
        string message,
        string? parameter = null,
        string? hint = null,
        ChartDerivedFromEvidence? derivedFrom = null,
        string? missingReason = null,
        PortfolioFailureDetail? portfolioFailure = null) : base(message)
    {
        Code = code;
        Parameter = parameter;
        Hint = hint;
        DerivedFrom = derivedFrom;
        MissingReason = missingReason;
        PortfolioFailure = portfolioFailure;
    }

    public string Code { get; }

    public string? Parameter { get; }

    public string? Hint { get; }

    public ChartDerivedFromEvidence? DerivedFrom { get; }

    public string? MissingReason { get; }

    public PortfolioFailureDetail? PortfolioFailure { get; }

    public RebalanceDelistingDataException? DelistingFailure { get; init; }

    /// <summary>Present only for a chart run that finished its workers but could not publish its manifest.</summary>
    public ChartExportBatchResult? ChartBatchEvidence { get; init; }
}

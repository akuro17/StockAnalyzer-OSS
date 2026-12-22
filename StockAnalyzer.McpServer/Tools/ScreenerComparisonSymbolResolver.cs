using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// The one definition of how the comparison symbols a condition names are checked (shared by sa_run_screener, sa_filter_tickers and the backtest tools):
/// each must be a stored symbol, there are at most <see cref="McpLimits.MaxSecondarySymbolsPerCall"/> different ones, and a symbol that is also
/// evaluated is allowed (it is compared with itself). With allowUnregistered a symbol that is not in the ticker list is accepted when it has stored daily bars.
/// </summary>
internal sealed class ScreenerComparisonSymbolResolver
{
    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly SymbolResolver _symbols;
    private readonly McpLimits _limits;

    public ScreenerComparisonSymbolResolver(IReadOnlyStockAnalyzerGateway gateway, SymbolResolver symbols, McpLimits limits)
    {
        _gateway = gateway;
        _symbols = symbols;
        _limits = limits;
    }

    /// <summary>
    /// The comparison symbols, canonical and distinct. SYMBOL_NOT_FOUND names the parameter that holds the symbol. Symbols used through
    /// <paramref name="allowUnregistered"/> are added to <paramref name="warnings"/> as one warning.
    /// </summary>
    public async Task<IReadOnlyList<string>> ResolveAsync(
        IReadOnlyList<ScreenerComparisonSymbol> named, string argument, bool allowUnregistered, ICollection<string> warnings, CancellationToken cancellationToken)
    {
        if (named.Count == 0)
        {
            return Array.Empty<string>();
        }

        SymbolLookupSnapshot snapshot = await _symbols.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        using IDisposable snapshotScope = SymbolLookupSnapshotScope.Enter(snapshot);
        var symbols = new List<string>();
        var offList = new List<string>();
        foreach (ScreenerComparisonSymbol item in named)
        {
            _ = SymbolResolver.ValidateShapePreservingAmbiguous(item.Symbol, item.Path);
            SymbolClassification classified = snapshot.Classify(item.Symbol);
            string canonical = classified.CanonicalSymbol;
            item.ApplyResolved?.Invoke(canonical);
            if (classified.Kind != SymbolClassificationKind.LiteralAvailable)
            {
                if (!allowUnregistered)
                {
                    throw new ToolException(ToolErrorCodes.SymbolNotFound, $"Symbol '{canonical}' is not available.", item.Path, "Call sa_list_tickers to see the available symbols.");
                }

                await _symbols.RequireStoredBarsAsync(canonical, item.Path, cancellationToken).ConfigureAwait(false);
                if (!offList.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                {
                    offList.Add(canonical);
                }
            }

            if (!symbols.Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                symbols.Add(canonical);
            }
        }

        if (symbols.Count > _limits.MaxSecondarySymbolsPerCall)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {_limits.MaxSecondarySymbolsPerCall} different comparison symbols per call.",
                argument,
                "Use fewer different ComparisonSymbol values.");
        }

        if (offList.Count > 0)
        {
            warnings.Add(SymbolResolver.OffListWarning(offList));
        }

        return symbols;
    }
}

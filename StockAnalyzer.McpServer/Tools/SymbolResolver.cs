using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>A resolved symbol in canonical form and whether the ticker list holds it (false only for a symbol used through allowUnregistered).</summary>
internal readonly record struct ResolvedSymbol(string Symbol, bool IsRegistered);

/// <summary>Registration classification of a canonical symbol without performing any Parquet read.</summary>
internal readonly record struct SymbolRegistrationStatus(string CanonicalSymbol, bool IsRegistered, SyntheticSymbolExpression? SyntheticExpression);

/// <summary>
/// The one definition of symbol input handling for tools: a symbol must be well formed (checked before any lookup), is
/// canonicalised, and must be one of the available tickers. Responses always carry the canonical form.
/// </summary>
internal sealed class SymbolResolver
{
    /// <summary>The name of the argument that lets a call use symbols that are not in the ticker list but have stored daily bars.</summary>
    public const string AllowUnregisteredArgument = "allowUnregistered";
    public const string TickerDescription = "Ticker; dot and hyphen equivalent (7203.T=7203-T).";
    public const string AllowUnregisteredStoredBarsDescription = "Allow unregistered symbols with stored bars. Default false.";

    /// <summary>The most symbol names a warning spells out; the rest is counted.</summary>
    private const int MaxNamesListed = 10;

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly ReadOnlyDataTree? _dataTree;

    public SymbolResolver(IReadOnlyStockAnalyzerGateway gateway, ReadOnlyDataTree? dataTree = null)
    {
        _gateway = gateway;
        _dataTree = dataTree;
    }

    private void EnsureDataDirectoriesComplete()
    {
        if (_dataTree is { AreDataDirectoriesComplete: false })
        {
            string missing = string.Join(", ", _dataTree.MissingRequiredDataDirectoryItems);
            throw new ToolException(
                ToolErrorCodes.DataUnavailable,
                $"The data folder is incomplete (missing: {missing}). Market data tools cannot read stored data until all required folders exist.",
                hint: "Ensure DailyDataPath, WeeklyDataPath, MonthlyDataPath, and MetadataPath exist in MarketDataSettings, then restart the server.");
        }
    }

    /// <summary>Validates the shape of the symbol and returns its canonical form, without a lookup.</summary>
    public static string Canonical(string symbol, string parameter, bool allowSynthetic = true)
    {
        if (allowSynthetic && SyntheticSymbolParser.TryParse(symbol, out var expr))
        {
            if (!expr.IsOperatorSupported)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Operator '{expr.OperatorChar}' is not supported for custom formula symbols.",
                    parameter,
                    "Supported operators are '+', '-', '*', '/'.");
            }

            return expr.CanonicalExpression;
        }

        if (!TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string canonical))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "The symbol is not well formed.",
                parameter,
                $"Use at most {TickerSymbol.MaxLength} characters without path separators, ':' or control characters.");
        }

        return canonical;
    }

    /// <summary>
    /// Validates the shape of <paramref name="symbol"/> while preserving unspaced multi-hyphen literal candidates
    /// (such as <c>DX-Y.NYB</c> or <c>7203-7267</c>) without inserting synthetic spaces before registration lookup.
    /// </summary>
    public static string ValidateShapePreservingAmbiguous(string symbol, string parameter, bool allowSynthetic = true)
    {
        if (allowSynthetic && SymbolLookupSnapshot.IsAmbiguousHyphenatedCandidate(symbol))
        {
            TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string literalCanonical);
            return literalCanonical;
        }

        return Canonical(symbol, parameter, allowSynthetic);
    }

    /// <summary>Obtains the active operation-scoped snapshot or builds one from the gateway.</summary>
    public async Task<SymbolLookupSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        if (SymbolLookupSnapshotScope.Current is { } scoped)
        {
            return scoped;
        }

        EnsureDataDirectoriesComplete();
        IReadOnlyList<string> available = await _gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);
        return new SymbolLookupSnapshot(available);
    }

    /// <summary>Canonical symbol that is also in the ticker list; otherwise SYMBOL_NOT_FOUND.</summary>
    public async Task<string> ResolveAsync(string symbol, string parameter, CancellationToken cancellationToken, bool allowSynthetic = true)
    {
        EnsureDataDirectoriesComplete();
        string validated = ValidateShapePreservingAmbiguous(symbol, parameter, allowSynthetic);
        SymbolLookupSnapshot snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        SymbolClassification classification = allowSynthetic
            ? snapshot.Classify(symbol)
            : ClassifyPhysicalOnly(validated, snapshot);

        if (classification.IsSynthetic && classification.ParsedExpression is { } expr)
        {
            if (!expr.IsOperatorSupported)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Operator '{expr.OperatorChar}' is not supported for custom formula symbols.",
                    parameter,
                    "Supported operators are '+', '-', '*', '/'.");
            }

            if (!snapshot.ContainsRegistered(expr.LeftSymbol))
            {
                throw new ToolException(
                    ToolErrorCodes.SymbolNotFound,
                    $"Constituent symbol '{expr.LeftSymbol}' of formula '{classification.CanonicalSymbol}' is not available.",
                    parameter,
                    "Call sa_list_tickers to see the available symbols.");
            }

            if (!snapshot.ContainsRegistered(expr.RightSymbol))
            {
                throw new ToolException(
                    ToolErrorCodes.SymbolNotFound,
                    $"Constituent symbol '{expr.RightSymbol}' of formula '{classification.CanonicalSymbol}' is not available.",
                    parameter,
                    "Call sa_list_tickers to see the available symbols.");
            }

            return classification.CanonicalSymbol;
        }

        if (classification.Kind != SymbolClassificationKind.LiteralAvailable)
        {
            throw new ToolException(ToolErrorCodes.SymbolNotFound, $"Symbol '{classification.CanonicalSymbol}' is not available.", parameter, "Call sa_list_tickers to see the available symbols.");
        }

        return classification.CanonicalSymbol;
    }

    /// <summary>
    /// <see cref="ResolveAsync(string, string, CancellationToken, bool)"/> when <paramref name="allowUnregistered"/> is false (the default of every tool);
    /// <see cref="ResolveStoredAsync"/> when it is true.
    /// </summary>
    public async Task<ResolvedSymbol> ResolveAsync(string symbol, string parameter, bool allowUnregistered, CancellationToken cancellationToken, bool allowSynthetic = true)
        => allowUnregistered
            ? await ResolveStoredAsync(symbol, parameter, cancellationToken, allowSynthetic).ConfigureAwait(false)
            : new ResolvedSymbol(await ResolveAsync(symbol, parameter, cancellationToken, allowSynthetic).ConfigureAwait(false), true);

    /// <summary>
    /// A symbol in the ticker list, or one that is not listed but has stored daily bars. A symbol that is in neither case is SYMBOL_NOT_FOUND.
    /// Nothing is fetched: only bars already stored are looked at.
    /// </summary>
    public async Task<ResolvedSymbol> ResolveStoredAsync(string symbol, string parameter, CancellationToken cancellationToken, bool allowSynthetic = true)
    {
        EnsureDataDirectoriesComplete();
        string validated = ValidateShapePreservingAmbiguous(symbol, parameter, allowSynthetic);
        SymbolLookupSnapshot snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        SymbolClassification classification = allowSynthetic
            ? snapshot.Classify(symbol)
            : ClassifyPhysicalOnly(validated, snapshot);

        if (classification.IsSynthetic && classification.ParsedExpression is { } expr)
        {
            if (!expr.IsOperatorSupported)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Operator '{expr.OperatorChar}' is not supported for custom formula symbols.",
                    parameter,
                    "Supported operators are '+', '-', '*', '/'.");
            }

            using IDisposable scopeGuard = SymbolLookupSnapshotScope.Enter(snapshot);

            bool leftRegistered = snapshot.ContainsRegistered(expr.LeftSymbol);
            if (!leftRegistered)
            {
                await RequireStoredBarsAsync(expr.LeftSymbol, parameter, cancellationToken).ConfigureAwait(false);
            }

            bool rightRegistered = snapshot.ContainsRegistered(expr.RightSymbol);
            if (!rightRegistered)
            {
                await RequireStoredBarsAsync(expr.RightSymbol, parameter, cancellationToken).ConfigureAwait(false);
            }

            await RequireStoredBarsAsync(classification.CanonicalSymbol, parameter, cancellationToken).ConfigureAwait(false);
            return new ResolvedSymbol(classification.CanonicalSymbol, leftRegistered && rightRegistered);
        }

        if (classification.Kind == SymbolClassificationKind.LiteralAvailable)
        {
            return new ResolvedSymbol(classification.CanonicalSymbol, true);
        }

        using (SymbolLookupSnapshotScope.Enter(snapshot))
        {
            await RequireStoredBarsAsync(classification.CanonicalSymbol, parameter, cancellationToken).ConfigureAwait(false);
        }

        return new ResolvedSymbol(classification.CanonicalSymbol, false);
    }

    /// <summary>
    /// Validates and canonicalizes <paramref name="symbol"/>, and checks registration in the ticker list once
    /// without reading any stored Parquet bars (for <c>allowUnregistered</c> callers that perform their own bar load).
    /// </summary>
    public async Task<SymbolRegistrationStatus> ClassifyRegistrationAsync(
        string symbol, string parameter, CancellationToken cancellationToken)
    {
        EnsureDataDirectoriesComplete();
        _ = ValidateShapePreservingAmbiguous(symbol, parameter, allowSynthetic: true);
        SymbolLookupSnapshot snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        SymbolClassification classification = snapshot.Classify(symbol);

        if (classification.IsSynthetic && classification.ParsedExpression is { } expr)
        {
            return new SymbolRegistrationStatus(classification.CanonicalSymbol, false, expr);
        }

        return new SymbolRegistrationStatus(
            classification.CanonicalSymbol,
            classification.Kind == SymbolClassificationKind.LiteralAvailable,
            null);
    }

    private static SymbolClassification ClassifyPhysicalOnly(string validatedCanonical, SymbolLookupSnapshot snapshot)
        => snapshot.ContainsRegistered(validatedCanonical)
            ? new SymbolClassification(SymbolClassificationKind.LiteralAvailable, validatedCanonical, null)
            : new SymbolClassification(SymbolClassificationKind.LiteralStored, validatedCanonical, null);

    /// <summary>True when at least one daily bar of the (canonical) symbol is stored.</summary>
    public async Task<bool> HasStoredBarsAsync(string canonicalSymbol, CancellationToken cancellationToken)
    {
        if ((await _gateway.GetCandlesAsync(canonicalSymbol, TimeFrame.D1, 1, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return true;
        }

        if (SyntheticSymbolParser.IsSyntheticExpression(canonicalSymbol))
        {
            SyntheticCandleComputationResult? diag = await _gateway
                .GetSyntheticDiagnosticsAsync(canonicalSymbol, TimeFrame.D1, count: 0, endDate: null, cancellationToken)
                .ConfigureAwait(false);
            return diag is { Candles.Count: > 0 };
        }

        return false;
    }

    /// <summary>SYMBOL_NOT_FOUND unless the (canonical) symbol has stored daily bars.</summary>
    public async Task RequireStoredBarsAsync(string canonicalSymbol, string parameter, CancellationToken cancellationToken)
    {
        EnsureDataDirectoriesComplete();
        if (!await HasStoredBarsAsync(canonicalSymbol, cancellationToken).ConfigureAwait(false))
        {
            throw NotStored(canonicalSymbol, parameter);
        }
    }

    /// <summary>The SYMBOL_NOT_FOUND of a symbol that is neither in the ticker list nor has stored daily bars.</summary>
    public static ToolException NotStored(string canonicalSymbol, string parameter) => new(
        ToolErrorCodes.SymbolNotFound,
        $"Symbol '{canonicalSymbol}' is not in the ticker list and has no stored daily bars.",
        parameter,
        "Check the symbol; allowUnregistered only reads bars that are already stored, it never fetches data.");

    /// <summary>The warning that names the symbols a call used although the ticker list does not hold them.</summary>
    public static string OffListWarning(IReadOnlyCollection<string> symbols)
        => $"{symbols.Count} symbol(s) are not in the ticker list and were used from their stored daily bars because {AllowUnregisteredArgument} is true: {NameList(symbols)}.";

    /// <summary>The names in ordinal order, at most <see cref="MaxNamesListed"/> of them, then the count of the rest.</summary>
    public static string NameList(IEnumerable<string> symbols)
    {
        List<string> sorted = symbols.OrderBy(s => s, StringComparer.Ordinal).ToList();
        string listed = string.Join(", ", sorted.Take(MaxNamesListed));
        return sorted.Count > MaxNamesListed ? $"{listed}, and {sorted.Count - MaxNamesListed} more" : listed;
    }
}

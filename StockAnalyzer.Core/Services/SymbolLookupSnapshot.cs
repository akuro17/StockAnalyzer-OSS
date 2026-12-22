using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Authoritative classification of a symbol input under literal-first registration precedence.
/// </summary>
public enum SymbolClassificationKind
{
    /// <summary>Well-formed literal symbol present in the registered ticker snapshot.</summary>
    LiteralAvailable = 0,

    /// <summary>Well-formed literal symbol absent from the registered ticker snapshot and not a synthetic formula.</summary>
    LiteralStored = 1,

    /// <summary>Synthetic binary formula expression parsed after registered-literal lookup missed.</summary>
    Synthetic = 2,

    /// <summary>Malformed, empty, or unsafe input that is neither a well-formed literal nor a synthetic expression.</summary>
    Unresolved = 3,
}

/// <summary>
/// Discriminated result of classifying a symbol input against a <see cref="SymbolLookupSnapshot"/>.
/// </summary>
public readonly record struct SymbolClassification(
    SymbolClassificationKind Kind,
    string CanonicalSymbol,
    SyntheticSymbolExpression? ParsedExpression)
{
    /// <summary>True when the classification represents a physical literal ticker (registered or off-list candidate).</summary>
    public bool IsLiteral => Kind is SymbolClassificationKind.LiteralAvailable or SymbolClassificationKind.LiteralStored;

    /// <summary>True when the classification represents a binary synthetic expression.</summary>
    public bool IsSynthetic => Kind == SymbolClassificationKind.Synthetic;
}

/// <summary>
/// Immutable point-in-time membership snapshot of canonical registered ticker symbols used to resolve
/// multi-hyphen and colliding literal symbols before synthetic formula parsing.
/// </summary>
public sealed class SymbolLookupSnapshot
{
    /// <summary>Empty snapshot containing zero registered symbols.</summary>
    public static SymbolLookupSnapshot Empty { get; } = new(Array.Empty<string>());

    private readonly HashSet<string> _registeredCanonical;

    public SymbolLookupSnapshot(IEnumerable<string>? registeredSymbols)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (registeredSymbols is not null)
        {
            foreach (string? raw in registeredSymbols)
            {
                if (TickerSymbol.TryCanonicalizeNonSynthetic(raw, out string canonical))
                {
                    set.Add(canonical);
                }
            }
        }

        _registeredCanonical = set;
    }

    /// <summary>Canonical registered symbols in this snapshot (case-insensitive ordinal comparison).</summary>
    public IReadOnlySet<string> RegisteredCanonicalSymbols => _registeredCanonical;

    /// <summary>Returns true when <paramref name="canonicalSymbol"/> is present in this snapshot.</summary>
    public bool ContainsRegistered(string? canonicalSymbol)
        => !string.IsNullOrEmpty(canonicalSymbol) && _registeredCanonical.Contains(canonicalSymbol);

    /// <summary>
    /// True when <paramref name="input"/> is both a well-formed non-synthetic literal shape (no operators '+', '/', '*'
    /// and no internal whitespace) AND syntactically parseable as a hyphenated synthetic subtraction expression.
    /// Only these inputs require consulting the registered ticker list to disambiguate literal vs. synthetic.
    /// </summary>
    public static bool IsAmbiguousHyphenatedCandidate(string? input)
        => TickerSymbol.TryCanonicalizeNonSynthetic(input, out string canonical) &&
           (SyntheticSymbolParser.TryParse(input, out _) ||
            SyntheticSymbolParser.TryParse(canonical, out _));

    /// <summary>
    /// Classifies <paramref name="input"/> with registered-literal precedence:
    /// 1. LiteralAvailable (well-formed literal present in snapshot),
    /// 2. Synthetic (binary expression; explicit whitespace expressions never collapse into literals),
    /// 3. LiteralStored (well-formed literal absent from snapshot),
    /// 4. Unresolved.
    /// </summary>
    public SymbolClassification Classify(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new SymbolClassification(SymbolClassificationKind.Unresolved, string.Empty, null);
        }

        string trimmed = input.Trim();
        bool isLiteralShape = TickerSymbol.TryCanonicalizeNonSynthetic(trimmed, out string literalCanonical);
        if (isLiteralShape && _registeredCanonical.Contains(literalCanonical))
        {
            return new SymbolClassification(SymbolClassificationKind.LiteralAvailable, literalCanonical, null);
        }

        if (SyntheticSymbolParser.TryParse(trimmed, out SyntheticSymbolExpression expr) ||
            (isLiteralShape &&
             !string.Equals(literalCanonical, trimmed, StringComparison.Ordinal) &&
             SyntheticSymbolParser.TryParse(literalCanonical, out expr)))
        {
            return new SymbolClassification(SymbolClassificationKind.Synthetic, expr.CanonicalExpression, expr);
        }

        if (isLiteralShape)
        {
            return new SymbolClassification(SymbolClassificationKind.LiteralStored, literalCanonical, null);
        }

        return new SymbolClassification(SymbolClassificationKind.Unresolved, string.Empty, null);
    }
}

/// <summary>
/// Provides an operation-fresh <see cref="SymbolLookupSnapshot"/> without calling back into <see cref="IDataService"/>.
/// </summary>
public interface ISymbolLookupSnapshotProvider
{
    /// <summary>Builds or returns the current <see cref="SymbolLookupSnapshot"/> for an operation.</summary>
    Task<SymbolLookupSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Async-local ambient scope allowing one logical request or batch to share a single <see cref="SymbolLookupSnapshot"/>
/// across layered services without provider-wide stale caching.
/// </summary>
public static class SymbolLookupSnapshotScope
{
    private sealed class ScopeHolder
    {
        public SymbolLookupSnapshot? Snapshot;
    }

    private static readonly AsyncLocal<ScopeHolder?> CurrentHolder = new();

    /// <summary>Currently active operation-scoped snapshot, or <see langword="null"/> outside a scope or before lazy publication.</summary>
    public static SymbolLookupSnapshot? Current => CurrentHolder.Value?.Snapshot;

    /// <summary>Enters an ambient scope bound to <paramref name="snapshot"/> until disposed.</summary>
    public static IDisposable Enter(SymbolLookupSnapshot? snapshot)
    {
        ScopeHolder? prior = CurrentHolder.Value;
        CurrentHolder.Value = new ScopeHolder { Snapshot = snapshot };
        return new ScopeGuard(prior);
    }

    /// <summary>Enters a lazy ambient scope whose snapshot slot is populated on first lookup via <see cref="TryPublish"/>.</summary>
    public static IDisposable EnterLazy()
    {
        ScopeHolder? prior = CurrentHolder.Value;
        CurrentHolder.Value = new ScopeHolder();
        return new ScopeGuard(prior);
    }

    /// <summary>Populates the current lazy scope if one is active and has not yet been populated.</summary>
    public static void TryPublish(SymbolLookupSnapshot snapshot)
    {
        if (snapshot is not null && CurrentHolder.Value is { Snapshot: null } holder)
        {
            holder.Snapshot = snapshot;
        }
    }

    private sealed class ScopeGuard : IDisposable
    {
        private readonly ScopeHolder? _prior;
        private bool _disposed;

        public ScopeGuard(ScopeHolder? prior) => _prior = prior;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                CurrentHolder.Value = _prior;
            }
        }
    }
}

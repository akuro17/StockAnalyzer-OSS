using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Watchlist;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>Source kinds a symbol list can be built from. The ordinal order is the canonical processing order.</summary>
public enum RlSourceKind
{
    AllTickers = 0,
    Watchlist = 1,
    Portfolio = 2,
    Tag = 3,
    SavedFilter = 4,
    CustomCategory = 5,
    ListFolder = 6,
}

/// <summary>
/// One selectable source. <see cref="Id"/> is the profile id (Watchlist/Portfolio; null = every profile of that kind),
/// the saved-filter id, the custom-category id or the list-folder id; <see cref="TagName"/> is only used by Tag.
/// </summary>
public sealed record RlSourceDescriptor
{
    public RlSourceKind Kind { get; }
    public Guid? Id { get; }
    public string? TagName { get; }

    private RlSourceDescriptor(RlSourceKind kind, Guid? id, string? tagName) { Kind = kind; Id = id; TagName = tagName; }

    public static RlSourceDescriptor AllTickers() => new(RlSourceKind.AllTickers, null, null);
    public static RlSourceDescriptor Watchlist(Guid? profileId = null) => new(RlSourceKind.Watchlist, RequireNonEmpty(profileId, nameof(profileId)), null);
    public static RlSourceDescriptor Portfolio(Guid? profileId = null) => new(RlSourceKind.Portfolio, RequireNonEmpty(profileId, nameof(profileId)), null);
    public static RlSourceDescriptor Tag(string tagName)
    {
        ArgumentNullException.ThrowIfNull(tagName);
        string trimmed = tagName.Trim();
        if (trimmed.Length == 0) throw new ArgumentException("A tag name is required.", nameof(tagName));
        return new(RlSourceKind.Tag, null, trimmed);
    }
    public static RlSourceDescriptor SavedFilter(Guid filterId) => new(RlSourceKind.SavedFilter, RequireId(filterId, nameof(filterId)), null);
    public static RlSourceDescriptor CustomCategory(Guid categoryId) => new(RlSourceKind.CustomCategory, RequireId(categoryId, nameof(categoryId)), null);
    public static RlSourceDescriptor ListFolder(Guid folderId) => new(RlSourceKind.ListFolder, RequireId(folderId, nameof(folderId)), null);

    private static Guid RequireId(Guid id, string name) => id != Guid.Empty ? id : throw new ArgumentException("A non-empty id is required.", name);
    private static Guid? RequireNonEmpty(Guid? id, string name) => id is { } value && value == Guid.Empty ? throw new ArgumentException("An empty id is not a profile.", name) : id;
}

public enum RlSourceDiagnosticCode { SourceNotFound, InvalidSavedFilter }

/// <summary>A source that could not be resolved; it contributes no symbols and never throws.</summary>
public sealed record RlSourceDiagnostic(RlSourceDiagnosticCode Code, RlSourceDescriptor Source)
{
    public SavedFilterRefusal? Refusal { get; init; }
}

public sealed record RlSourceResolution(ImmutableArray<string> Symbols, ImmutableArray<RlSourceDiagnostic> Diagnostics);

/// <summary>The seam the portfolio dialog depends on, so its tests can fix the resolved symbols exactly.</summary>
public interface ITickerSourceResolver
{
    Task<RlSourceResolution> ResolveAsync(IReadOnlyList<RlSourceDescriptor> sources, IReadOnlyCollection<string>? excluded = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Turns selected sources (All Tickers, watchlists, portfolios, tags, saved filters, user-created categories and their list folders)
/// into one de-duplicated, canonically ordered symbol list. UI-independent: it reads the ticker tree through
/// <see cref="ITickerStateStore"/>, profiles through <see cref="IWatchlistManager"/> and metadata through <see cref="IMarketDataProvider"/>
/// (local reads only; the explicit network fetch of the provider is never called).
/// Call it from the context that owns the ticker tree (the UI thread): node lookups read UI-owned collections.
/// </summary>
public sealed class TickerSourceResolver : ITickerSourceResolver
{
    private readonly IMarketDataProvider _market;
    private readonly IWatchlistManager _watchlists;
    private readonly ITickerStateStore _store;
    private readonly IMetadataSearchSnapshotProvider? _snapshotProvider;
    private readonly WatchlistFilterEngine _filters = new();

    public TickerSourceResolver(
        IMarketDataProvider market,
        IWatchlistManager watchlists,
        ITickerStateStore store,
        IMetadataSearchSnapshotProvider? snapshotProvider = null)
    {
        _market = market ?? throw new ArgumentNullException(nameof(market));
        _watchlists = watchlists ?? throw new ArgumentNullException(nameof(watchlists));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _snapshotProvider = snapshotProvider;
    }

    /// <summary>
    /// Sources are processed in canonical order (kind, then id or tag) so the same selection always yields the same list and spelling.
    /// Symbols are trimmed, empty ones dropped, de-duplicated case-insensitively keeping the first spelling, the explicit exclusions
    /// removed (same comparison) and the result sorted ascending by ordinal comparison. An unknown id yields a diagnostic, not an exception.
    /// </summary>
    public async Task<RlSourceResolution> ResolveAsync(IReadOnlyList<RlSourceDescriptor> sources,
        IReadOnlyCollection<string>? excluded = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var ordered = sources.Distinct().OrderBy(s => s.Kind).ThenBy(s => s.Id ?? Guid.Empty)
            .ThenBy(s => s.TagName, StringComparer.OrdinalIgnoreCase).ToArray();
        var diagnostics = ImmutableArray.CreateBuilder<RlSourceDiagnostic>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>();
        foreach (var source in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<string>? symbols;
            if (source.Kind == RlSourceKind.SavedFilter)
            {
                var filter = FindNode<FilterNode>(_store.Groups, source.Id!.Value);
                if (filter is null) symbols = null;
                else
                {
                    var admitted = new Dictionary<Guid, FilterSettings>();
                    if (AdmitSourceFilterChain(filter.Settings, _store, admitted, out var structuralParent, cancellationToken: cancellationToken) is { } refusal)
                    {
                        diagnostics.Add(new(RlSourceDiagnosticCode.InvalidSavedFilter, source) { Refusal = refusal });
                        continue;
                    }
                    symbols = await ResolveFilterAsync(filter.Settings, structuralParent, admitted, cancellationToken);
                }
            }
            else symbols = await ResolveOneAsync(source, cancellationToken);
            if (symbols is null) { diagnostics.Add(new(RlSourceDiagnosticCode.SourceNotFound, source)); continue; }
            foreach (string raw in symbols)
            {
                string symbol = raw?.Trim() ?? "";
                if (symbol.Length > 0 && seen.Add(symbol)) kept.Add(symbol);
            }
        }
        if (excluded is not null)
        {
            var removed = new HashSet<string>(excluded.Where(e => e is not null).Select(e => e.Trim()), StringComparer.OrdinalIgnoreCase);
            kept.RemoveAll(removed.Contains);
        }
        kept.Sort(StringComparer.Ordinal);
        return new(kept.ToImmutableArray(), diagnostics.ToImmutable());
    }

    /// <summary>Null means the source does not exist; an empty list means it exists and holds nothing.</summary>
    private async Task<IReadOnlyList<string>?> ResolveOneAsync(RlSourceDescriptor source, CancellationToken ct)
    {
        switch (source.Kind)
        {
            case RlSourceKind.AllTickers:
                return (await _market.GetAvailableTickersAsync()).ToList();
            case RlSourceKind.Watchlist:
            case RlSourceKind.Portfolio:
                return ResolveProfiles(source);
            case RlSourceKind.Tag:
                return await ResolveTagAsync(source.TagName!, ct);
            case RlSourceKind.CustomCategory:
                return FindNode<CustomCategoryNode>(_store.Groups, source.Id!.Value) is { } category ? _store.GetTickersForNode(category) : null;
            case RlSourceKind.ListFolder:
                return FindNode<TickerListFolderNode>(_store.Groups, source.Id!.Value) is { } folder ? _store.GetTickersForNode(folder) : null;
            default:
                throw new ArgumentOutOfRangeException(nameof(source));
        }
    }

    private IReadOnlyList<string>? ResolveProfiles(RlSourceDescriptor source)
    {
        bool portfolio = source.Kind == RlSourceKind.Portfolio;
        if (source.Id is { } id)
        {
            var profile = _watchlists.GetProfileById(id);
            return profile is not null && (portfolio ? profile.IsPortfolio : profile.IsWatchlist) ? profile.Items.Select(i => i.Ticker).ToList() : null;
        }
        return _watchlists.GetAllProfiles().Where(p => portfolio ? p.IsPortfolio : p.IsWatchlist).SelectMany(p => p.Items.Select(i => i.Ticker)).ToList();
    }

    /// <summary>The Screener's tag candidate set: provider tickers, every profile's tickers and the displayed rows; a live row tag wins over stored metadata.</summary>
    private async Task<IReadOnlyList<string>> ResolveTagAsync(string tag, CancellationToken ct)
    {
        var display = DisplayBySymbol();
        if (_snapshotProvider is not null)
        {
            var authoritativeLiveTags = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IFilterableSymbol> entry in display)
            {
                if (entry.Key.StartsWith("USR-", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry.Value is WatchlistItemViewModel vm ? vm.HasAuthoritativeTag : !string.IsNullOrEmpty(entry.Value.Tag))
                {
                    authoritativeLiveTags[entry.Key] = entry.Value.Tag;
                }
            }

            MetadataSearchSnapshot snapshot = await _snapshotProvider.GetSnapshotAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (snapshot.TagToSymbols.TryGetValue(tag, out ImmutableHashSet<string>? indexedSymbols))
            {
                foreach (string symbol in indexedSymbols)
                {
                    if (authoritativeLiveTags.TryGetValue(symbol, out string? liveTag))
                    {
                        if (!string.IsNullOrWhiteSpace(liveTag) && WatchlistFilterEngine.ContainsTag(liveTag, tag))
                        {
                            matched.Add(symbol);
                        }
                    }
                    else
                    {
                        matched.Add(symbol);
                    }
                }
            }

            foreach (KeyValuePair<string, string?> entry in authoritativeLiveTags)
            {
                if (!string.IsNullOrWhiteSpace(entry.Value) && WatchlistFilterEngine.ContainsTag(entry.Value, tag))
                {
                    matched.Add(entry.Key);
                }
            }

            return matched.ToList();
        }

        var result = new List<string>();
        foreach (string ticker in await CandidatesAsync())
        {
            ct.ThrowIfCancellationRequested();
            string? live = display.TryGetValue(ticker, out var row) ? row.Tag : null;
            string? final = !string.IsNullOrEmpty(live) ? live : (await _market.GetMetadataAsync(ticker)).Tag;
            if (!string.IsNullOrEmpty(final) && WatchlistFilterEngine.ContainsTag(final, tag)) result.Add(ticker);
        }
        return result;
    }

    /// <summary>
    /// Candidate set of a saved filter: its parent profile; else the parent node's tickers (custom category, list folder, category);
    /// else every known ticker. (The Screener silently widens a filter under a custom category to every ticker; the Tickers tab does not.)
    /// </summary>
    private async Task<IReadOnlyList<string>> ResolveFilterAsync(FilterSettings settings, TickerGroupNode? structuralParent,
        IReadOnlyDictionary<Guid, FilterSettings> admitted, CancellationToken ct)
    {
        FilterSettings snapshot = admitted[settings.Id];
        IEnumerable<string> candidates;
        Guid parentId = structuralParent?.Id ?? settings.ParentId;
        bool hasExplicitParent = parentId != Guid.Empty && parentId != AllTickersNode.StaticId;
        var parentProfile = hasExplicitParent && structuralParent is not FilterNode ? _watchlists.GetProfileById(parentId) : null;
        var parentNode = parentProfile is null && hasExplicitParent
            ? structuralParent ?? FindNode<TickerGroupNode>(_store.Groups, parentId) : null;
        if (parentProfile is not null) candidates = parentProfile.Items.Select(i => i.Ticker).ToList();
        else if (parentNode is not null)
        {
            if (parentNode is FilterNode)
            {
                await _store.LoadFilterRowsAsync(parentNode, admitted, ct);
                candidates = _store.GetTickersForNode(parentNode, admitted);
            }
            else
            {
                await _store.LoadFilterRowsAsync(parentNode, ct);
                candidates = _store.GetTickersForNode(parentNode);
            }
        }
        else candidates = await CandidatesAsync();
        var candidateSet = new HashSet<string>(candidates, StringComparer.OrdinalIgnoreCase);
        IReadOnlyDictionary<string, decimal>? latest = null;
        try { latest = await _market.GetLatestPricesAsync(candidateSet); }
        catch (Exception ex) when (ex is not OperationCanceledException) { latest = null; }
        var display = DisplayBySymbol();
        var result = new List<string>();
        foreach (string ticker in candidateSet)
        {
            ct.ThrowIfCancellationRequested();
            var meta = await _market.GetMetadataAsync(ticker);
            // Rules are always evaluated on stored metadata and latest prices, never on a displayed row: a row whose
            // asynchronous hydration has not finished would silently fail every rule. Only a live, non-empty row tag overrides the stored one.
            string? liveTag = display.TryGetValue(ticker, out var row) ? row.Tag : null;
            var item = new WatchlistItemViewModel(ticker, meta.ShortName ?? ticker, meta.Sector ?? "", meta.Industry ?? "", 0, 0, 0, 0, 0, 0, 0);
            if (latest is not null && latest.TryGetValue(ticker, out decimal price) && price > 0) item.Close = price;
            // The same stored columns as a grid row; the stored tag wins in the applier, so the live tag of a shown row is set after it.
            item.ApplyStoredMetadata(meta);
            if (!string.IsNullOrEmpty(liveTag)) item.Tag = liveTag;
            var evaluated = await WatchlistFilterEngine.WithDailyBarsAsync(item, meta, _market, snapshot.Rules);
            if (_filters.EvaluateSettings(evaluated, snapshot)) result.Add(ticker);
        }
        return result;
    }

    private async Task<IEnumerable<string>> CandidatesAsync()
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string ticker in await _market.GetAvailableTickersAsync()) all.Add(ticker);
        foreach (var profile in _watchlists.GetAllProfiles())
            foreach (var item in profile.Items) all.Add(item.Ticker);
        foreach (var row in _store.DisplayItems) all.Add(row.Symbol);
        return all;
    }

    private Dictionary<string, IFilterableSymbol> DisplayBySymbol()
    {
        var map = new Dictionary<string, IFilterableSymbol>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _store.DisplayItems) map.TryAdd(row.Symbol, row);
        return map;
    }

    internal static SavedFilterRefusal? AdmitSourceFilterChain(FilterSettings settings, ITickerStateStore? store,
        Dictionary<Guid, FilterSettings> admitted, out TickerGroupNode? structuralParent, Guid? selectedParent = null,
        CancellationToken cancellationToken = default)
    {
        var placements = CaptureFilterPlacements(store?.Groups, cancellationToken);
        structuralParent = placements.TryGetValue(settings.Id, out var selected) ? selected.Parent : null;
        for (FilterSettings? cursor = settings; cursor is not null;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool located = placements.TryGetValue(cursor.Id, out var placement);
            if (located) cursor = placement.Node.Settings;
            if (admitted.ContainsKey(cursor.Id) || (located && placement.Ambiguous))
                return FilterRuleValidator.RefuseSavedAncestry(cursor.Id, cursor.Name);
            var result = FilterRuleValidator.AdmitSaved(cursor.Id, cursor.Name, cursor.Rules);
            if (result.Refusal is { } refusal) return refusal;
            admitted.Add(cursor.Id, result.Snapshot!);

            // An imported child is owned by its tree parent even if the deserialized ParentId is stale or omitted.
            // Detached legacy roots have no structural parent and continue to use the explicit or persisted id.
            if (located && placement.Parent is not null)
                cursor = (placement.Parent as FilterNode)?.Settings;
            else
            {
                Guid rawParentId = (cursor.Id == settings.Id ? selectedParent : null) ?? cursor.ParentId;
                cursor = rawParentId != Guid.Empty && placements.TryGetValue(rawParentId, out var rawParent)
                    ? rawParent.Node.Settings : null;
            }
        }
        return null;
    }

    private readonly record struct FilterPlacement(FilterNode Node, TickerGroupNode? Parent, bool Ambiguous = false);

    private static Dictionary<Guid, FilterPlacement> CaptureFilterPlacements(IEnumerable<TickerGroupNode>? groups, CancellationToken ct)
    {
        var placements = new Dictionary<Guid, FilterPlacement>();
        if (groups is null) return placements;
        var pending = new Stack<(TickerGroupNode Node, TickerGroupNode? Parent)>();
        foreach (var root in groups.Reverse()) pending.Push((root, null));
        var visited = new HashSet<TickerGroupNode>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var entry))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Node is FilterNode filter &&
                !placements.TryAdd(filter.Id, new FilterPlacement(filter, entry.Parent)))
                placements[filter.Id] = placements[filter.Id] with { Ambiguous = true };
            if (!visited.Add(entry.Node) || entry.Node.Children is not { } children) continue;
            for (int i = children.Count - 1; i >= 0; i--)
                pending.Push((children[i], entry.Node));
        }
        return placements;
    }

    internal static string FormatSavedRefusal(SavedFilterRefusal refusal, Func<string, string> localize)
    {
        if (refusal.Part == FilterRuleProblemPart.Ancestry)
            return string.Format(CultureInfo.CurrentCulture, localize("SavedFilter_InvalidAncestry"), refusal.FilterName);

        object[] arguments = refusal.Reason switch
        {
            FilterRuleProblemReason.UnknownField => new object[] { refusal.Field },
            FilterRuleProblemReason.OperatorNotValid => new object[] { refusal.Operator, refusal.Field },
            FilterRuleProblemReason.ValueNotNumber => new object[] { refusal.Value, refusal.Field },
            FilterRuleProblemReason.TargetFieldUnknown => new object[] { refusal.Value },
            FilterRuleProblemReason.TargetFieldKindMismatch => new object[] { refusal.Field, refusal.Value },
            FilterRuleProblemReason.NullRule => Array.Empty<object>(),
            _ => new object[] { refusal.Operator }
        };
        string reason = string.Format(CultureInfo.CurrentCulture, localize($"FilterSettings_Problem_{refusal.Reason}"), arguments);
        return string.Format(CultureInfo.CurrentCulture, localize("SavedFilter_Refused"), refusal.FilterName, refusal.RuleIndex, reason);
    }

    private static T? FindNode<T>(IEnumerable<TickerGroupNode> groups, Guid id) where T : TickerGroupNode
    {
        var pending = new Stack<TickerGroupNode>(groups.Reverse());
        var visited = new HashSet<TickerGroupNode>(ReferenceEqualityComparer.Instance);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (!visited.Add(node)) continue;
            if (node.Id == id && node is T match) return match;
            if (node.Children is not null)
                foreach (var child in node.Children.Reverse()) pending.Push(child);
        }
        return null;
    }
}

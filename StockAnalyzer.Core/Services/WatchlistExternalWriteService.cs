using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.UserSeries;

namespace StockAnalyzer.Core.Services;

internal sealed class WatchlistExternalWriteService(WatchlistWorkspaceStore store, IReadOnlyMarketDataSource source,
    IReadOnlyStockAnalyzerGateway gateway, TimeProvider clock) : IWatchlistExternalWriteService
{
    private const int LargeBatchThreshold = 5000;
    private static readonly StringComparer Keys = StringComparer.OrdinalIgnoreCase;

    public async Task<PreparedWatchlistWrite> PrepareAsync(WatchlistRequest request, CancellationToken token)
    {
        store.CheckPaths();
        WorkspaceWriteLease? lease = null;
        try
        {
            if (!request.DryRun)
                lease = await WorkspaceWriteLease.AcquireAsync(store.PathName, true, clock, token).ConfigureAwait(false);
            var snapshot = await store.LoadAsync(token).ConfigureAwait(false);
            var registry = await RegistryAsync(token).ConfigureAwait(false);
            if (!registry.SetEquals((await gateway.GetAvailableTickersAsync(token).ConfigureAwait(false)).Select(TickerSymbol.Canonicalize)))
                throw new WatchlistFailureException(WatchlistFailure.Unavailable);
            var (result, target, create) = Plan(snapshot, request, registry, token);
            byte[]? staged = target == null ? null : WatchlistWorkspaceStore.Stage(snapshot, target, create);
            if (request.DryRun) store.EnsureUnchanged(snapshot.Bytes);
            if (!result.Committed) return new(result);
            if (staged == null || lease == null) throw new InvalidOperationException();
            if (!registry.SetEquals(await RegistryAsync(token).ConfigureAwait(false)))
                throw new WatchlistFailureException(WatchlistFailure.Busy);
            token.ThrowIfCancellationRequested();
            var prepared = new PreparedWatchlistWrite(result, lease, ct => store.Publish(snapshot.Bytes, staged, ct), token);
            lease = null; // Cancellation now owns abandonment, even when Complete is never called.
            return prepared;
        }
        finally { lease?.Dispose(); }
    }

    private async Task<HashSet<string>> RegistryAsync(CancellationToken token) =>
        (await source.GetVerifiedRegisteredTickersAsync(token).ConfigureAwait(false))
        .Select(TickerSymbol.Canonicalize).ToHashSet(Keys);

    private static WatchlistProfile? Resolve(List<WatchlistProfile> profiles, WatchlistRequest request)
    {
        if (request.Id is Guid id)
        {
            var profile = profiles.Find(p => p.Id == id) ?? throw new WatchlistFailureException(WatchlistFailure.GroupNotFound);
            return profile.IsWatchlist ? profile : throw new WatchlistFailureException(WatchlistFailure.InvalidArgument);
        }
        var named = profiles.Where(p => Keys.Equals(p.Name, request.Name)).ToList();
        var eligible = named.Where(p => p.IsWatchlist).ToList();
        if (eligible.Count > 1) throw new WatchlistFailureException(WatchlistFailure.Conflict);
        if (eligible.Count == 0)
        {
            if (named.Count != 0) throw new WatchlistFailureException(WatchlistFailure.InvalidArgument);
            if (request.Operation != WatchlistOperation.Create) throw new WatchlistFailureException(WatchlistFailure.GroupNotFound);
            return null;
        }
        if (request.Reuse && request.Color is IndicatorColor supplied && supplied != eligible[0].Color)
            throw new WatchlistFailureException(WatchlistFailure.Conflict);
        return eligible[0];
    }

    private (WatchlistResult Result, WatchlistProfile? Target, bool Create) Plan(
        WatchlistWorkspaceStore.Snapshot snapshot, WatchlistRequest request, HashSet<string> registry, CancellationToken token)
    {
        var profiles = snapshot.Settings.WatchlistProfiles;
        var existing = Resolve(profiles, request);
        if (existing != null) WatchlistWorkspaceStore.CheckMembership(snapshot, existing);
        bool create = existing == null;
        bool collision = !create && request.Operation == WatchlistOperation.Create && !request.Reuse;
        bool remove = request.Operation == WatchlistOperation.Remove;
        var before = existing?.Items ?? [];
        var members = before.Select(i => TickerSymbol.Canonicalize(i.Ticker)).ToHashSet(Keys);
        int unknownBefore = members.Count(s => !registry.Contains(s));
        var seen = new HashSet<string>(Keys);
        var additions = new List<WatchlistItem>();
        var rows = new List<WatchlistItemResult>();
        int removed = 0, duplicates = 0, missing = 0, rejected = 0, failed = 0, blocked = 0;
        var now = clock.GetUtcNow();
        for (int i = 0; i < request.Tickers.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var raw = request.Tickers[i];
            string? key = null;
            bool? registered = null;
            string status;
            string? code = null;
            if (collision)
            {
                blocked++;
                status = "blocked";
                code = "CONFLICT";
            }
            else if (!TickerSymbol.IsWellFormed(raw) ||
                !TickerSymbol.IsAcceptedSymbolFormat(raw.Trim(), TickerSymbolLimits.FileSafetyMaxLength) ||
                (!remove && UserSeriesSymbolPolicy.IsReserved(TickerSymbol.Canonicalize(raw))))
            {
                failed++;
                status = "failed";
                code = "INVALID_ARGUMENT";
            }
            else
            {
                key = TickerSymbol.Canonicalize(raw);
                registered = registry.Contains(key);
                if (!seen.Add(key) || (!remove && members.Contains(key)))
                {
                    duplicates++;
                    status = "duplicateSkipped";
                }
                else if (remove)
                {
                    if (members.Remove(key)) { removed++; status = "removed"; }
                    else { missing++; status = "missingSkipped"; }
                }
                else if (registered == false && !request.AllowUnregistered)
                {
                    rejected++;
                    status = "unregisteredRejected";
                    code = "SYMBOL_NOT_FOUND";
                }
                else
                {
                    members.Add(key);
                    additions.Add(new(key, now));
                    status = "added";
                }
            }
            if (request.ItemsMode == "all" || (request.ItemsMode == "errorsOnly" && code != null))
                rows.Add(new(i, key, registered, status, code));
        }

        int requested = request.Tickers.Count;
        bool errors = failed + rejected > 0;
        bool changed = create || additions.Count + removed > 0;
        string outcome = collision ? "nameConflict"
            : errors && (request.Atomic || !changed || (create && additions.Count == 0)) ? "rejected"
            : !changed ? "unchanged" : request.DryRun ? "preview" : "committed";
        bool commit = outcome == "committed";
        WatchlistProfile? target = null;
        if (commit || outcome == "preview")
        {
            if (existing == null)
            {
                var manager = new WatchlistManager();
                manager.Initialize(profiles);
                target = manager.CreateProfile(request.Name!, request.Color ?? IndicatorColor.Gray);
                if (profiles.Any(p => p.Id == target.Id) || snapshot.Tree.Nodes.Any(n => n.Id == target.Id))
                    throw new InvalidDataException();
            }
            else target = existing;
            target = target with { Items = before.Where(i => members.Contains(TickerSymbol.Canonicalize(i.Ticker)))
                .Concat(additions).ToArray() };
        }

        int unknownPlanned = members.Count(s => !registry.Contains(s));
        var warnings = new List<string>();
        if (requested > LargeBatchThreshold) warnings.Add("LARGE_BATCH");
        if (request.DryRun && !WorkspaceWriteLease.CheckMarker(store.PathName)) warnings.Add("INITIALIZE_GUI_ONCE");
        var counts = new WatchlistCounts(requested, additions.Count, removed, duplicates, missing, rejected, failed, blocked);
        var result = new WatchlistResult(outcome, request.DryRun, request.Atomic ? "atomic" : "bestEffort",
            commit, existing?.Id ?? (commit ? target?.Id : null), existing?.Name ?? request.Name!, commit && create,
            counts, request.ItemsMode, rows, before.Count, members.Count, commit ? members.Count : before.Count,
            commit ? unknownPlanned : unknownBefore, unknownPlanned, warnings);
        return (result, target, create);
    }
}

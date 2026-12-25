using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Interfaces;

internal enum WatchlistOperation { Create, Add, Remove }
internal enum WatchlistFailure { InvalidArgument, Conflict, GroupNotFound, Busy, Uninitialized, Unavailable, UnknownOutcome }

internal sealed class WatchlistFailureException(WatchlistFailure reason) : Exception(reason.ToString())
{
    public WatchlistFailure Reason { get; } = reason;
}

internal sealed record WatchlistRequest(WatchlistOperation Operation, string? Name, Guid? Id,
    IndicatorColor? Color, IReadOnlyList<string> Tickers, bool Reuse, bool AllowUnregistered,
    bool DryRun, bool Atomic, string ItemsMode);

internal sealed record WatchlistItemResult(int Index, string? Symbol, bool? Registered, string Status, string? Code);
internal sealed record WatchlistCounts(int Requested, int Added, int Removed, int DuplicateSkipped,
    int MissingSkipped, int UnregisteredRejected, int Failed, int Blocked);

internal sealed record WatchlistResult(string Outcome, bool DryRun, string Mode, bool Committed, Guid? WatchlistId,
    string Name, bool Created, WatchlistCounts Counts, string ItemsMode, IReadOnlyList<WatchlistItemResult> Items,
    int MemberCountBefore, int MemberCountPlanned, int MemberCountAfter, int UnregisteredMemberCountAfter,
    int UnregisteredMemberCountPlanned, IReadOnlyList<string> Warnings, bool RequiresGuiClosedForWrite = true);

internal interface IWatchlistExternalWriteService
{
    Task<PreparedWatchlistWrite> PrepareAsync(WatchlistRequest request, CancellationToken token);
}

/// <summary>Exclusive lease ownership passes from preparation to cancellation or the winning executor.</summary>
internal sealed class PreparedWatchlistWrite : IDisposable
{
    private IDisposable? _lease;
    private readonly Action<CancellationToken>? _publish;
    private readonly CancellationTokenRegistration _abandon;

    public WatchlistResult Result { get; }

    public PreparedWatchlistWrite(WatchlistResult result, IDisposable? lease = null,
        Action<CancellationToken>? publish = null, CancellationToken token = default)
    {
        Result = result;
        _publish = publish;
        _lease = lease;
        if (lease != null)
            _abandon = token.Register(static state => ((PreparedWatchlistWrite)state!).Release(), this);
    }

    private void Release() => Interlocked.Exchange(ref _lease, null)?.Dispose();

    public string Complete(Func<(string Response, bool Accepted)> admit, CancellationToken token)
    {
        using var owned = Interlocked.Exchange(ref _lease, null);
        token.ThrowIfCancellationRequested();
        if (owned == null || _publish == null) throw new InvalidOperationException("No pending write.");
        var result = admit();
        if (result.Accepted) _publish(token);
        return result.Response;
    }

    public void Dispose()
    {
        _abandon.Dispose();
        Release();
    }
}

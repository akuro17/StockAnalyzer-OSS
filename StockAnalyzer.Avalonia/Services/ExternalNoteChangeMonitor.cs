using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>
/// Looks for Notes written by another process: applies the pending journal rows (<see cref="ExternalNoteChangeApplier"/>) once at start
/// and then at every interval, and tells the open views once per new change. Register as a singleton; disposing the container ends the loop.
/// </summary>
public sealed class ExternalNoteChangeMonitor : IAsyncDisposable
{
    private readonly ExternalChangePollLoop _loop;

    public ExternalNoteChangeMonitor(
        ExternalNoteChangeApplier applier,
        IDispatcherService dispatcherService,
        IMessenger messenger,
        IOptions<NotesExternalSyncSettings> settings,
        ILogger<ExternalNoteChangeMonitor>? logger = null)
        : this(
            applier.ApplyPendingAsync,
            dispatcherService,
            messenger,
            ExternalChangePollLoop.ResolvePollInterval(settings, NotesExternalSyncSettings.SectionName, s => s.PollSeconds, logger),
            logger)
    {
    }

    internal ExternalNoteChangeMonitor(
        Func<CancellationToken, Task<long>> applyPendingAsync,
        IDispatcherService dispatcherService,
        IMessenger messenger,
        int pollSeconds,
        ILogger? logger = null)
        : this(
            applyPendingAsync,
            dispatcherService,
            messenger,
            ExternalChangePollLoop.ResolvePollInterval(pollSeconds, NotesExternalSyncSettings.SectionName, logger),
            logger)
    {
    }

    private ExternalNoteChangeMonitor(
        Func<CancellationToken, Task<long>> applyPendingAsync,
        IDispatcherService dispatcherService,
        IMessenger messenger,
        TimeSpan pollInterval,
        ILogger? logger)
    {
        _loop = new ExternalChangePollLoop(
            applyPendingAsync,
            () => dispatcherService.Post(static m => m.Send(new NotesChangedExternallyMessage()), messenger),
            pollInterval,
            logger,
            "External note changes could not be applied; trying again.");
    }

    internal TimeSpan PollInterval => _loop.PollInterval;

    /// <summary>Starts the loop; does nothing when it already runs or the monitor was disposed.</summary>
    public void Start() => _loop.Start();

    /// <summary>One look: applies what is pending and announces a change newer than the last announced one.</summary>
    internal Task ApplyOnceAsync(CancellationToken ct) => _loop.PollOnceAsync(ct);

    public ValueTask DisposeAsync() => _loop.DisposeAsync();
}

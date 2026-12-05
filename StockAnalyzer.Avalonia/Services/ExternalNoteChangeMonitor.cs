using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
    private readonly Func<CancellationToken, Task<long>> _applyPendingAsync;
    private readonly IDispatcherService _dispatcherService;
    private readonly IMessenger _messenger;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _cancellation;
    private Task? _loop;
    private bool _disposed;
    private bool _failing;
    private long _lastNotifiedSeq;

    public ExternalNoteChangeMonitor(
        ExternalNoteChangeApplier applier,
        IDispatcherService dispatcherService,
        IMessenger messenger,
        IOptions<NotesExternalSyncSettings> settings,
        ILogger<ExternalNoteChangeMonitor>? logger = null)
        : this(applier.ApplyPendingAsync, dispatcherService, messenger, ReadPollSeconds(settings, logger), logger)
    {
    }

    /// <summary>The configured seconds. The settings are bound on this first read, which throws for a value that is not an integer.</summary>
    private static int ReadPollSeconds(IOptions<NotesExternalSyncSettings> settings, ILogger? logger)
    {
        try
        {
            return settings.Value.PollSeconds;
        }
        catch (InvalidOperationException error)
        {
            logger?.LogWarning(error, "{Section}:PollSeconds is not an integer; {Default} is used.",
                NotesExternalSyncSettings.SectionName, NotesExternalSyncSettings.DefaultPollSeconds);
            return NotesExternalSyncSettings.DefaultPollSeconds;
        }
    }

    internal ExternalNoteChangeMonitor(
        Func<CancellationToken, Task<long>> applyPendingAsync,
        IDispatcherService dispatcherService,
        IMessenger messenger,
        int pollSeconds,
        ILogger? logger = null)
    {
        _applyPendingAsync = applyPendingAsync;
        _dispatcherService = dispatcherService;
        _messenger = messenger;
        _logger = logger ?? NullLogger.Instance;

        if (pollSeconds is < NotesExternalSyncSettings.MinPollSeconds or > NotesExternalSyncSettings.MaxPollSeconds)
        {
            _logger.LogWarning("{Section}:PollSeconds {Value} is outside {Min}..{Max}; {Default} is used.",
                NotesExternalSyncSettings.SectionName, pollSeconds, NotesExternalSyncSettings.MinPollSeconds,
                NotesExternalSyncSettings.MaxPollSeconds, NotesExternalSyncSettings.DefaultPollSeconds);
            pollSeconds = NotesExternalSyncSettings.DefaultPollSeconds;
        }

        PollInterval = TimeSpan.FromSeconds(pollSeconds);
    }

    internal TimeSpan PollInterval { get; }

    /// <summary>Starts the loop; does nothing when it already runs or the monitor was disposed.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _loop is not null)
            {
                return;
            }

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _loop = Task.Run(() => RunAsync(token));
        }
    }

    /// <summary>One look: applies what is pending and announces a change newer than the last announced one.</summary>
    internal async Task ApplyOnceAsync(CancellationToken ct)
    {
        long highest = await _applyPendingAsync(ct).ConfigureAwait(false);

        // A row that keeps failing stays pending with the same Seq, so it causes one refresh, not one per interval.
        if (highest > _lastNotifiedSeq)
        {
            _lastNotifiedSeq = highest;
            _dispatcherService.Post(static messenger => messenger.Send(new NotesChangedExternallyMessage()), _messenger);
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            do
            {
                try
                {
                    await ApplyOnceAsync(ct).ConfigureAwait(false);
                    _failing = false;
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    // Warned once per run of failures, so a lasting problem does not fill the log at every interval.
                    _logger.Log(_failing ? LogLevel.Debug : LogLevel.Warning, error, "External note changes could not be applied; trying again.");
                    _failing = true;
                }
            }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? cancellation;
        Task? loop;
        lock (_gate)
        {
            _disposed = true;
            cancellation = _cancellation;
            _cancellation = null;
            loop = _loop;
        }

        cancellation?.Cancel();
        if (loop is not null)
        {
            await loop.ConfigureAwait(false);
        }

        cancellation?.Dispose();
    }
}

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>
/// Shared periodic polling loop and settings validation for external-change monitors (Notes and Portfolios).
/// </summary>
internal sealed class ExternalChangePollLoop : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<long>> _pollOnceAsync;
    private readonly Action _onIncrease;
    private readonly ILogger _logger;
    private readonly string _failureLogMessage;
    private readonly object _gate = new();
    private CancellationTokenSource? _cancellation;
    private Task? _loop;
    private bool _disposed;
    private bool _failing;
    private long _lastNotifiedSeq;

    public ExternalChangePollLoop(
        Func<CancellationToken, Task<long>> pollOnceAsync,
        Action onIncrease,
        TimeSpan pollInterval,
        ILogger? logger,
        string failureLogMessage)
    {
        _pollOnceAsync = pollOnceAsync ?? throw new ArgumentNullException(nameof(pollOnceAsync));
        _onIncrease = onIncrease ?? throw new ArgumentNullException(nameof(onIncrease));
        PollInterval = pollInterval;
        _logger = logger ?? NullLogger.Instance;
        _failureLogMessage = failureLogMessage;
    }

    public TimeSpan PollInterval { get; }

    public static TimeSpan ResolvePollInterval<TSettings>(
        IOptions<TSettings> settings,
        string sectionName,
        Func<TSettings, int> selectPollSeconds,
        ILogger? logger) where TSettings : class
    {
        int raw;
        try
        {
            raw = selectPollSeconds(settings.Value);
        }
        catch (InvalidOperationException error)
        {
            logger?.LogWarning(error, "{Section}:PollSeconds is not an integer; {Default} is used.",
                sectionName, NotesExternalSyncSettings.DefaultPollSeconds);
            raw = NotesExternalSyncSettings.DefaultPollSeconds;
        }

        return ResolvePollInterval(raw, sectionName, logger);
    }

    public static TimeSpan ResolvePollInterval(int pollSeconds, string sectionName, ILogger? logger)
    {
        if (pollSeconds is < NotesExternalSyncSettings.MinPollSeconds or > NotesExternalSyncSettings.MaxPollSeconds)
        {
            logger?.LogWarning("{Section}:PollSeconds {Value} is outside {Min}..{Max}; {Default} is used.",
                sectionName, pollSeconds, NotesExternalSyncSettings.MinPollSeconds,
                NotesExternalSyncSettings.MaxPollSeconds, NotesExternalSyncSettings.DefaultPollSeconds);
            pollSeconds = NotesExternalSyncSettings.DefaultPollSeconds;
        }

        return TimeSpan.FromSeconds(pollSeconds);
    }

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

    public async Task PollOnceAsync(CancellationToken ct)
    {
        long highest = await _pollOnceAsync(ct).ConfigureAwait(false);
        if (highest > _lastNotifiedSeq)
        {
            _lastNotifiedSeq = highest;
            _onIncrease();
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
                    await PollOnceAsync(ct).ConfigureAwait(false);
                    _failing = false;
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    _logger.Log(_failing ? LogLevel.Debug : LogLevel.Warning, error, _failureLogMessage);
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

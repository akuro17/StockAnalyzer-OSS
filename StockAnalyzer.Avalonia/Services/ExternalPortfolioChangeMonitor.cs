using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>
/// Polls <c>Portfolios/external_changes.json</c> for transactions written by another process and notifies open
/// portfolio views via <see cref="PortfolioChangedExternallyMessage"/> once per new sequence number.
/// </summary>
public sealed class ExternalPortfolioChangeMonitor : IAsyncDisposable
{
    private readonly string _journalPath;
    private readonly ExternalChangePollLoop _loop;
    private bool _hasCachedStamp;
    private long _cachedLength;
    private DateTime _cachedLastWriteUtc;
    private long _cachedMaxSeq;

    public ExternalPortfolioChangeMonitor(
        PortfoliosLocation location,
        IDispatcherService dispatcherService,
        IMessenger messenger,
        IOptions<PortfoliosExternalSyncSettings> settings,
        ILogger<ExternalPortfolioChangeMonitor>? logger = null)
        : this(
            location,
            dispatcherService,
            messenger,
            ExternalChangePollLoop.ResolvePollInterval(settings, PortfoliosExternalSyncSettings.SectionName, s => s.PollSeconds, logger),
            logger)
    {
    }

    internal ExternalPortfolioChangeMonitor(
        PortfoliosLocation location,
        IDispatcherService dispatcherService,
        IMessenger messenger,
        int pollSeconds,
        ILogger? logger = null)
        : this(
            location,
            dispatcherService,
            messenger,
            ExternalChangePollLoop.ResolvePollInterval(pollSeconds, PortfoliosExternalSyncSettings.SectionName, logger),
            logger)
    {
    }

    internal ExternalPortfolioChangeMonitor(
        PortfoliosLocation location,
        IDispatcherService dispatcherService,
        IMessenger messenger,
        TimeSpan pollInterval,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(dispatcherService);
        ArgumentNullException.ThrowIfNull(messenger);

        _journalPath = Path.Combine(location.PortfolioDirectory, UserPortfolioRepository.ExternalChangesFileName);
        _loop = new ExternalChangePollLoop(
            ReadHighestSeqAsync,
            () => dispatcherService.Post(static m => m.Send(new PortfolioChangedExternallyMessage()), messenger),
            pollInterval,
            logger,
            "External portfolio change journal could not be read; trying again.");
    }

    internal TimeSpan PollInterval => _loop.PollInterval;

    public void Start() => _loop.Start();

    internal Task PollOnceAsync(CancellationToken ct) => _loop.PollOnceAsync(ct);

    public ValueTask DisposeAsync() => _loop.DisposeAsync();

    private async Task<long> ReadHighestSeqAsync(CancellationToken ct)
    {
        var info = new FileInfo(_journalPath);
        if (!info.Exists)
        {
            _hasCachedStamp = false;
            _cachedLength = 0;
            _cachedLastWriteUtc = default;
            _cachedMaxSeq = 0;
            return 0;
        }

        long length = info.Length;
        DateTime lastWriteUtc = info.LastWriteTimeUtc;
        if (_hasCachedStamp && length == _cachedLength && lastWriteUtc == _cachedLastWriteUtc)
        {
            return _cachedMaxSeq;
        }

        await using var stream = new FileStream(
            _journalPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);

        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("version", out JsonElement versionElem) ||
            !versionElem.TryGetInt32(out int version) ||
            version != 1 ||
            !root.TryGetProperty("entries", out JsonElement entriesElem) ||
            entriesElem.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("External portfolio change journal has an invalid header or version.");
        }

        long maxSeq = 0;
        foreach (JsonElement entry in entriesElem.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object ||
                !entry.TryGetProperty("seq", out JsonElement seqElem) ||
                !seqElem.TryGetInt64(out long seq))
            {
                throw new InvalidDataException("External portfolio change journal entry is missing an integer seq.");
            }

            if (seq > maxSeq)
            {
                maxSeq = seq;
            }
        }

        _hasCachedStamp = true;
        _cachedLength = length;
        _cachedLastWriteUtc = lastWriteUtc;
        _cachedMaxSeq = maxSeq;
        return maxSeq;
    }
}

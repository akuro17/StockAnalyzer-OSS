using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Brings the derived Notes cache of the tickers up to date after writes made outside the application. A journal row is marked applied only
/// when nothing is left to do for it: the cache stored on disk was verified current, or none of its tickers can hold a cache. Register as a
/// singleton: the attempts of a failing row are counted in this instance, so a new application start tries it again.
/// </summary>
/// <remarks>
/// One call of <see cref="ApplyPendingAsync"/> is a pass. A change that needs a cache write takes two passes (write, then verify), and the
/// last pass of a row only verifies, so no write is left unverified. Tickers are processed by canonical form, because every spelling of a
/// ticker shares one cache file. A cache repaired by hand after the cap is picked up at the next application start.
/// </remarks>
public sealed class ExternalNoteChangeApplier
{
    /// <summary>Passes after which a failing row is left alone until the next start (about one minute at the default 5 s polling).</summary>
    public const int DefaultMaxApplyAttempts = 12;

    /// <summary>With a single pass no change could ever complete: pass 1 writes, pass 2 verifies.</summary>
    public const int MinApplyAttempts = 2;

    /// <summary>Retention window in days for applied non-create journal rows.</summary>
    public const int ExternalChangesRetentionDays = 30;

    private readonly NoteDatabaseConnectionManager _connectionManager;
    private readonly TickerMetadataNotesCacheSynchronizer _synchronizer;
    private readonly ILogger<ExternalNoteChangeApplier> _logger;
    private readonly int _maxApplyAttempts;
    private readonly Dictionary<long, int> _attempts = new();
    private readonly HashSet<string> _reportedUnsupported = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _passLock = new(1, 1);

    public ExternalNoteChangeApplier(
        NoteDatabaseConnectionManager connectionManager,
        TickerMetadataNotesCacheSynchronizer synchronizer,
        ILogger<ExternalNoteChangeApplier>? logger = null,
        int maxApplyAttempts = DefaultMaxApplyAttempts)
    {
        if (maxApplyAttempts < MinApplyAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(maxApplyAttempts), maxApplyAttempts, $"At least {MinApplyAttempts} attempts are needed.");
        }

        _connectionManager = connectionManager;
        _synchronizer = synchronizer;
        _logger = logger ?? NullLogger<ExternalNoteChangeApplier>.Instance;
        _maxApplyAttempts = maxApplyAttempts;
    }

    private sealed record PendingChange(long Seq, Guid NoteId, string[] Keys);

    /// <summary>Runs one pass over the pending journal rows.</summary>
    /// <returns>The highest pending <c>Seq</c> read, or 0 when nothing was pending.</returns>
    public async Task<long> ApplyPendingAsync(CancellationToken ct = default)
    {
        await _passLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pending = await ReadPendingAsync(ct).ConfigureAwait(false);
            if (pending.Count == 0)
            {
                await PurgeExpiredAppliedRowsAsync(ct).ConfigureAwait(false);
                return 0;
            }

            long highest = pending[^1].Seq;
            if (UserStrategyMetadataRepository.MarketDataProvider is null)
            {
                return highest; // nothing can be read or written yet: no row is judged and no attempt is counted
            }

            var evaluated = pending.Where(change => Attempts(change.Seq) < _maxApplyAttempts).ToList();
            var done = new HashSet<string>(StringComparer.Ordinal);
            var keysToCheck = evaluated
                .SelectMany(change => change.Keys)
                .Distinct(StringComparer.Ordinal)
                .Where(UserStrategyMetadataRepository.CanStoreNotes)
                .ToArray();

            // The checks of this pass share one batched read of the affected tickers, made only when a ticker needs a check.
            // A write reads the ticker again: an edit in the application leaves no journal row, so a write from this copy
            // could put back an older text.
            IReadOnlyDictionary<string, string?>? copy = null;
            async Task<IReadOnlyDictionary<string, string?>> DesiredForChecksAsync()
                => copy ??= await _synchronizer.ReadLatestDesiredCacheTextByKeysAsync(keysToCheck, ct).ConfigureAwait(false);

            foreach (var key in evaluated.SelectMany(change => change.Keys).Distinct(StringComparer.Ordinal))
            {
                bool mayStillVerify = evaluated.Any(change => change.Keys.Contains(key) && Attempts(change.Seq) + 1 < _maxApplyAttempts);
                if (await ProcessKeyAsync(key, mayStillVerify, DesiredForChecksAsync, ct).ConfigureAwait(false))
                {
                    done.Add(key);
                }
            }

            var applied = evaluated.Where(change => change.Keys.All(done.Contains)).ToList();
            await MarkAppliedAsync(applied, ct).ConfigureAwait(false);
            foreach (var change in applied)
            {
                _attempts.Remove(change.Seq);
            }

            foreach (var change in evaluated.Except(applied))
            {
                int attempts = Attempts(change.Seq) + 1;
                _attempts[change.Seq] = attempts;
                if (attempts == _maxApplyAttempts)
                {
                    _logger.LogWarning(
                        "External note change {Seq} could not be applied to the Notes cache of {Tickers} after {Attempts} attempts; it is tried again at the next start.",
                        change.Seq, string.Join(", ", change.Keys.Where(key => !done.Contains(key))), attempts);
                }
            }

            await PurgeExpiredAppliedRowsAsync(ct).ConfigureAwait(false);
            return highest;
        }
        finally
        {
            _passLock.Release();
        }
    }

    private int Attempts(long seq) => _attempts.GetValueOrDefault(seq);

    /// <summary>True when nothing is left to do for the ticker. A write made here is verified by a later pass.</summary>
    private async Task<bool> ProcessKeyAsync(string key, bool mayStillVerify, Func<Task<IReadOnlyDictionary<string, string?>>> desiredForChecks, CancellationToken ct)
    {
        if (!UserStrategyMetadataRepository.CanStoreNotes(key))
        {
            if (_reportedUnsupported.Add(key))
            {
                _logger.LogDebug("The ticker {Ticker} cannot hold a Notes cache.", key);
            }

            return true;
        }

        try
        {
            if (await _synchronizer.IsNotesCacheCurrentForKeyAsync(key, desiredForChecks, ct).ConfigureAwait(false))
            {
                return true;
            }

            if (mayStillVerify)
            {
                await _synchronizer.RecalculateNotesCacheForKeyAsync(key, ct).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogDebug(error, "The Notes cache of {Ticker} could not be checked or written.", key);
        }

        return false;
    }

    private async Task<IReadOnlyList<PendingChange>> ReadPendingAsync(CancellationToken ct)
    {
        using var connection = await _connectionManager.OpenConnectionAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Seq, TickerBefore, TickerAfter, NoteId FROM NoteExternalChanges WHERE IsApplied = 0 ORDER BY Seq;";

        using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var pending = new List<PendingChange>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var keys = new[] { 1, 2 }
                .Where(ordinal => !reader.IsDBNull(ordinal) && !string.IsNullOrWhiteSpace(reader.GetString(ordinal)))
                .Select(ordinal => TickerSymbol.Canonicalize(reader.GetString(ordinal)))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            pending.Add(new PendingChange(reader.GetInt64(0), Guid.Parse(reader.GetString(3)), keys));
        }

        return pending;
    }

    private async Task MarkAppliedAsync(IReadOnlyList<PendingChange> applied, CancellationToken ct)
    {
        if (applied.Count == 0)
        {
            return;
        }

        using var connection = await _connectionManager.OpenConnectionAsync(ct).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var change in applied)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE NoteExternalChanges SET IsApplied = 1, RowBeforeJson = NULL WHERE Seq = $seq;";
            command.Parameters.AddWithValue("$seq", change.Seq);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // A Note deleted for good while its rows were pending: now that they are finished, only the create record may stay.
        foreach (var noteId in applied.Select(change => change.NoteId).Distinct())
        {
            if (await NoteRepository.ReadByIdAsync(connection, transaction, noteId, ct).ConfigureAwait(false) is null)
            {
                await NoteRepository.ScrubExternalChangesAsync(connection, transaction, noteId, ct).ConfigureAwait(false);
            }
        }

        transaction.Commit();
    }

    internal async Task<int> PurgeExpiredAppliedRowsAsync(CancellationToken ct = default)
        => await PurgeExpiredAppliedRowsAsync(DateTime.UtcNow.AddDays(-ExternalChangesRetentionDays), ct).ConfigureAwait(false);

    internal async Task<int> PurgeExpiredAppliedRowsAsync(DateTime cutoffUtc, CancellationToken ct = default)
    {
        using var connection = await _connectionManager.OpenConnectionAsync(ct).ConfigureAwait(false);
        var expiredSeqs = new List<long>();

        using (var selectCommand = connection.CreateCommand())
        {
            selectCommand.CommandText = "SELECT Seq, ChangedAt FROM NoteExternalChanges WHERE IsApplied = 1 AND Operation <> $create;";
            selectCommand.Parameters.AddWithValue("$create", NoteExternalWriteService.CreateOperation);

            using var reader = await selectCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var seq = reader.GetInt64(0);
                var changedAt = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                if (!DateTime.TryParse(
                        changedAt,
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind,
                        out var parsedChangedAt))
                {
                    _logger.LogWarning("Skipped malformed ChangedAt timestamp on NoteExternalChanges Seq={Seq} during retention purge.", seq);
                    continue;
                }

                if (parsedChangedAt.ToUniversalTime() < cutoffUtc)
                {
                    expiredSeqs.Add(seq);
                }
            }
        }

        if (expiredSeqs.Count == 0)
        {
            return 0;
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        using var deleteCommand = connection.CreateCommand();
        deleteCommand.Transaction = transaction;
        deleteCommand.CommandText = "DELETE FROM NoteExternalChanges WHERE Seq IN (SELECT value FROM json_each($seqsJson));";
        deleteCommand.Parameters.AddWithValue("$seqsJson", JsonSerializer.Serialize(expiredSeqs));
        var deleted = await deleteCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return deleted;
    }
}

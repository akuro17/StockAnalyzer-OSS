using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Validates and executes S5 on-demand W1/MN1 regeneration via either the dedicated broker (Class B)
/// or staged local <see cref="ITimeFrameParquetGenerator.GenerateForSymbolAsync"/> when unmigrated and writable.
/// Never downloads from vendor providers, never mutates D1, and never triggers implicit quarantine healing.
/// </summary>
public sealed class HistoryTimeFrameRegenerationService : IHistoryTimeFrameRegenerationService
{
    private readonly IHistorySourceReader _sourceReader;
    private readonly ITimeFrameParquetGenerator _timeFrameGenerator;
    private readonly MarketDataSettings _marketSettings;
    private readonly IUserSeriesRegistryReader? _userRegistryReader;
    private readonly IUserSeriesGuard? _userSeriesGuard;
    private readonly IOhlcQuarantineStore? _quarantineStore;
    private readonly IDataStorageState? _dataStorageState;
    private readonly StorageBrokerOptions? _brokerOptions;
    private readonly StorageAuthorityDetector? _authorityDetector;
    private readonly IStorageBrokerClient? _storageBrokerClient;

    public HistoryTimeFrameRegenerationService(
        IHistorySourceReader sourceReader,
        ITimeFrameParquetGenerator timeFrameGenerator,
        IOptions<MarketDataSettings> marketSettings,
        IUserSeriesRegistryReader? userRegistryReader = null,
        IUserSeriesGuard? userSeriesGuard = null,
        IOhlcQuarantineStore? quarantineStore = null,
        IDataStorageState? dataStorageState = null,
        IOptions<StorageBrokerOptions>? brokerOptions = null,
        StorageAuthorityDetector? authorityDetector = null,
        IStorageBrokerClient? storageBrokerClient = null)
    {
        _sourceReader = sourceReader ?? throw new ArgumentNullException(nameof(sourceReader));
        _timeFrameGenerator = timeFrameGenerator ?? throw new ArgumentNullException(nameof(timeFrameGenerator));
        _marketSettings = marketSettings?.Value ?? new MarketDataSettings();
        _userRegistryReader = userRegistryReader;
        _userSeriesGuard = userSeriesGuard;
        _quarantineStore = quarantineStore;
        _dataStorageState = dataStorageState;
        _brokerOptions = brokerOptions?.Value;
        _authorityDetector = authorityDetector;
        _storageBrokerClient = storageBrokerClient;
    }

    public bool HasSupportedWriteAuthority()
    {
        StorageAuthorityDetection authority = DetectAuthority();
        return authority.Mode switch
        {
            StorageAuthorityMode.ManagedAvailable => _storageBrokerClient is not null,
            StorageAuthorityMode.ManagedUnavailable => false,
            _ => DataStorageGuard.IsWritable(_dataStorageState),
        };
    }

    public async Task<HistoryRegenerationResult> RegenerateAsync(
        string symbol,
        string? expectedSourceSha256 = null,
        CancellationToken cancellationToken = default)
    {
        if (!TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string canonical) || !AttestedFileNames.IsPlain(canonical))
        {
            return Fail(HistoryRegenerationStatus.InvalidSymbol, symbol ?? string.Empty, "Invalid or unsupported ticker symbol.");
        }

        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
        {
            return Fail(HistoryRegenerationStatus.AuthorityUnavailable, canonical, "AuthorityUnavailable: managed storage broker is unavailable.");
        }

        if (authority.Mode == StorageAuthorityMode.Unmigrated && !DataStorageGuard.IsWritable(_dataStorageState))
        {
            return Fail(HistoryRegenerationStatus.AuthorityUnavailable, canonical, "Data root is read-only.");
        }

        if (authority.Mode == StorageAuthorityMode.ManagedAvailable && _storageBrokerClient is null)
        {
            return Fail(HistoryRegenerationStatus.AuthorityUnavailable, canonical, "AuthorityUnavailable: storage broker client is not configured.");
        }

        // Recheck ownership without allowing unregistered reserved symbols (USR-*).
        if (!await IsKnownOwnerAsync(canonical, cancellationToken).ConfigureAwait(false))
        {
            return Fail(HistoryRegenerationStatus.BlockedOwnership, canonical, $"Symbol '{canonical}' does not have an eligible Vendor or UserOwned owner.");
        }

        // Inspect quarantine manifest strictly read-only without implicit self-healing.
        if (_quarantineStore is not null)
        {
            try
            {
                IReadOnlyDictionary<string, OhlcQuarantineEntry> entries = await _quarantineStore.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
                if (entries.ContainsKey(canonical))
                {
                    return Fail(
                        HistoryRegenerationStatus.QuarantineBlocked,
                        canonical,
                        $"Symbol '{canonical}' has an unresolved or stale quarantine manifest entry; resolve or reconcile before regenerating.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (QuarantineManifestCorruptException ex)
            {
                return Fail(HistoryRegenerationStatus.QuarantineBlocked, canonical, $"Quarantine manifest is corrupt: {ex.Message}");
            }
        }

        HistorySourceLoadResult load = await _sourceReader.LoadDailySnapshotAsync(canonical, cancellationToken).ConfigureAwait(false);
        if (load.Status != HistorySourceLoadStatus.Loaded || load.Snapshot is null || load.Snapshot.Rows.Count == 0)
        {
            return Fail(HistoryRegenerationStatus.EmptyOrInvalidSource, canonical, $"Valid non-empty stored D1 data is required ({load.Status}).");
        }

        HistorySourceSnapshot snapshot = load.Snapshot;
        if (!string.IsNullOrWhiteSpace(expectedSourceSha256)
            && !string.Equals(expectedSourceSha256, snapshot.Sha256Digest, StringComparison.OrdinalIgnoreCase))
        {
            return Fail(HistoryRegenerationStatus.SourceChanged, canonical, "Stored D1 snapshot changed before regeneration; reload and try again.");
        }

        if (!TryBuildValidatedAscendingBars(canonical, snapshot, out List<CandleData> dailyBars, out string? validationError))
        {
            return Fail(HistoryRegenerationStatus.EmptyOrInvalidSource, canonical, validationError);
        }

        if (authority.Mode == StorageAuthorityMode.ManagedAvailable)
        {
            StorageBrokerSnapshotInfo snapInfo = await _storageBrokerClient!.GetSnapshotInfoAsync(cancellationToken).ConfigureAwait(false);
            if (!snapInfo.Success)
            {
                return Fail(
                    HistoryRegenerationStatus.AuthorityUnavailable,
                    canonical,
                    $"Broker unavailable or recovery-fenced ({snapInfo.ErrorCode}).");
            }

            if (snapInfo.IsRecoveryRequired)
            {
                return Fail(HistoryRegenerationStatus.AuthorityUnavailable, canonical, "Broker is fenced pending operator recovery.");
            }

            StorageBrokerTransactionResult tx = await _storageBrokerClient.ExecuteClassBOperationAsync(
                new StorageBrokerClassBRequest(
                    StorageBrokerOperationKind.RegenerateTimeFrames,
                    authority.LogicalRootId ?? _brokerOptions?.LogicalRootId ?? "default",
                    canonical,
                    Guid.NewGuid().ToString("N"),
                    SourceSha256: snapshot.Sha256Digest,
                    ExpectedGeneration: snapInfo.Generation),
                cancellationToken).ConfigureAwait(false);

            if (!tx.Success)
            {
                HistoryRegenerationStatus status = tx.ErrorCode switch
                {
                    StorageBrokerErrorCode.Busy => HistoryRegenerationStatus.Busy,
                    StorageBrokerErrorCode.SourceChanged => HistoryRegenerationStatus.SourceChanged,
                    StorageBrokerErrorCode.AuthorityUnavailable or StorageBrokerErrorCode.RecoveryRequired or StorageBrokerErrorCode.UntrustedServer or StorageBrokerErrorCode.UnauthorizedClient => HistoryRegenerationStatus.AuthorityUnavailable,
                    _ => HistoryRegenerationStatus.GenerationFailed,
                };
                return Fail(status, canonical, tx.Message ?? tx.ErrorCode.ToString());
            }

            return new HistoryRegenerationResult(true, HistoryRegenerationStatus.Succeeded, canonical, null, snapshot.Sha256Digest, tx.ResultingGeneration);
        }

        bool generated = await _timeFrameGenerator.GenerateForSymbolAsync(canonical, dailyBars, cancellationToken).ConfigureAwait(false);
        return generated
            ? new HistoryRegenerationResult(true, HistoryRegenerationStatus.Succeeded, canonical, null, snapshot.Sha256Digest)
            : Fail(HistoryRegenerationStatus.GenerationFailed, canonical, "Weekly/monthly Parquet generation or verification failed; previous files were preserved.");
    }

    internal static bool TryBuildValidatedAscendingBars(
        string canonical,
        HistorySourceSnapshot snapshot,
        out List<CandleData> dailyBars,
        out string? errorMessage)
    {
        dailyBars = new List<CandleData>(snapshot.Rows.Count);
        if (snapshot.AbnormalRowCount > 0 || snapshot.InvalidBarCount > 0 || snapshot.NonMonotonicBarCount > 0 || snapshot.HasAmbiguousDays)
        {
            errorMessage = "Stored D1 contains invalid, non-monotonic, or ambiguous rows.";
            return false;
        }

        bool strictFutures = TickerSymbol.IsContinuousFuturesFormat(canonical.AsSpan(), TickerSymbolLimits.FileSafetyMaxLength);
        DateOnly? previousDay = null;
        foreach (HistorySourceRow row in snapshot.Rows)
        {
            if (!row.Day.HasValue
                || row.Open.State != HistoryCellState.Valid || !row.Open.DecimalValue.HasValue
                || row.High.State != HistoryCellState.Valid || !row.High.DecimalValue.HasValue
                || row.Low.State != HistoryCellState.Valid || !row.Low.DecimalValue.HasValue
                || row.Close.State != HistoryCellState.Valid || !row.Close.DecimalValue.HasValue
                || row.Volume.State != HistoryCellState.Valid || !row.Volume.Int64Value.HasValue)
            {
                errorMessage = "Stored D1 contains missing or non-finite OHLCV values.";
                return false;
            }

            if (previousDay.HasValue && row.Day.Value <= previousDay.Value)
            {
                errorMessage = "Stored D1 dates are not strictly ascending.";
                return false;
            }
            previousDay = row.Day.Value;

            var bar = new CandleData(
                row.Day.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                row.Open.DecimalValue.Value,
                row.High.DecimalValue.Value,
                row.Low.DecimalValue.Value,
                row.Close.DecimalValue.Value,
                row.Volume.Int64Value.Value);

            if (!bar.IsValid() || (!strictFutures && !CandleInvariant.IsValidBar(bar)))
            {
                errorMessage = "Stored D1 row violates OHLCV validity invariants.";
                return false;
            }

            dailyBars.Add(bar);
        }

        var diagnostics = CandleInvariant.DiagnoseSeries(canonical, dailyBars);
        if (diagnostics.HasIssues)
        {
            errorMessage = diagnostics.FirstViolationDetail ?? "Stored D1 failed series diagnostics.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    private async Task<bool> IsKnownOwnerAsync(string canonical, CancellationToken cancellationToken)
    {
        bool reserved = UserSeriesSymbolPolicy.IsReserved(canonical);
        if (_userRegistryReader is not null)
        {
            try
            {
                IReadOnlyList<UserSeriesRegistryEntry> entries = await _userRegistryReader.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
                bool registered = entries.Any(e => string.Equals(e.Symbol, canonical, StringComparison.OrdinalIgnoreCase));
                return registered || !reserved;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        if (_userSeriesGuard is not null)
        {
            bool isUser = await _userSeriesGuard.IsUserSeriesAsync(canonical, cancellationToken).ConfigureAwait(false);
            return isUser || !reserved;
        }

        return !reserved;
    }

    private StorageAuthorityDetection DetectAuthority()
    {
        string dailyDir = PathDiscovery.ResolveDataPathWithoutCreating(_marketSettings.DailyDataPath, MarketDataSettings.DefaultDailyDataPath);
        string dataRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dailyDir))) ?? dailyDir;
        StorageAuthorityDetector detector = _authorityDetector ?? new StorageAuthorityDetector();
        return detector.Detect(dataRoot, _brokerOptions ?? new StorageBrokerOptions(), _dataStorageState);
    }

    private static HistoryRegenerationResult Fail(HistoryRegenerationStatus status, string symbol, string? message) =>
        new(false, status, symbol, message, null);
}

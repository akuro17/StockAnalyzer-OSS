using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;

namespace StockAnalyzer.Core.Services;

/// <summary>The result of <see cref="PortfolioLedgerInitializer.InitializeAsync"/>.</summary>
public enum PortfolioInitializeStatus
{
    /// <summary>The protocol marker was created.</summary>
    Initialized,

    /// <summary>A marker of the supported protocol already exists; nothing was changed.</summary>
    AlreadyInitialized,

    /// <summary>The data folder does not exist; nothing was created.</summary>
    DataRootMissing,

    /// <summary>Portfolio files already exist without a marker (the application owns them); nothing was changed.</summary>
    LedgerExists,

    /// <summary>A marker exists but names another protocol or is unreadable JSON; it was not changed.</summary>
    MarkerUnsupported,

    /// <summary>The ledger lock is held by another process.</summary>
    Busy,

    /// <summary>The data folder cannot be read or written.</summary>
    Unavailable,
}

/// <summary>
/// Headless creation of the portfolio protocol marker (<c>portfolio.protocol.json</c>) for a data folder that has no saved portfolio, so that the external
/// ledger tools no longer answer NotReady when the application has never run there. Run by a human through the MCP server command line only.
/// Creates nothing but the marker (and the lock file, as every ledger writer does): no <c>Portfolios</c> folder and no ledger file. An existing marker is never overwritten.
/// </summary>
public static class PortfolioLedgerInitializer
{
    /// <summary>The data folder that holds the marker and the lock file for <paramref name="location"/> (the parent of the portfolios folder). Creates nothing.</summary>
    public static string GetDataRoot(PortfoliosLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return UserPortfolioRepository.GetDataRootDirectory(location.PortfolioDirectory);
    }

    public static async Task<PortfolioInitializeStatus> InitializeAsync(PortfoliosLocation location, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(location);

        string dataRoot = GetDataRoot(location);
        if (!Directory.Exists(dataRoot))
        {
            return PortfolioInitializeStatus.DataRootMissing;
        }

        IDisposable? lease;
        try
        {
            (lease, _) = await UserPortfolioRepository.TryAcquireStoreLockAsync(
                dataRoot,
                PortfolioStorageLimits.ExternalLockTimeout,
                allowReadOnlyBypass: false,
                createDataRootIfMissing: false,
                dataStorageState: null,
                ct).ConfigureAwait(false);
        }
        catch (PortfolioLockTimeoutException)
        {
            return PortfolioInitializeStatus.Busy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PortfolioInitializeStatus.Unavailable;
        }

        if (lease is null)
        {
            return PortfolioInitializeStatus.Unavailable;
        }

        using (lease)
        {
            string markerPath = Path.Combine(dataRoot, PortfolioStorageLimits.ProtocolMarkerFileName);
            if (File.Exists(markerPath))
            {
                PortfolioWriteStatus? check = await PortfolioExternalWriteService.CheckProtocolMarkerAsync(dataRoot, ct).ConfigureAwait(false);
                return check switch
                {
                    null => PortfolioInitializeStatus.AlreadyInitialized,
                    PortfolioWriteStatus.NotReady => PortfolioInitializeStatus.MarkerUnsupported,
                    _ => PortfolioInitializeStatus.Unavailable,
                };
            }

            if (LedgerFileExists(location.PortfolioDirectory))
            {
                return PortfolioInitializeStatus.LedgerExists;
            }

            try
            {
                await AtomicJsonFile.SaveAsync(markerPath, new PortfolioProtocolMarker(PortfolioStorageLimits.ProtocolVersion), preserveBackup: true).ConfigureAwait(false);
                return PortfolioInitializeStatus.Initialized;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return PortfolioInitializeStatus.Unavailable;
            }
        }
    }

    private static bool LedgerFileExists(string portfolioDirectory)
    {
        string[] names =
        {
            UserPortfolioRepository.PositionsFileName,
            UserPortfolioRepository.TransactionsFileName,
            UserPortfolioRepository.CashFileName,
            UserPortfolioRepository.CashBalancesFileName,
            UserPortfolioRepository.ExternalChangesFileName,
            UserPortfolioRepository.SwapMarkerFileName,
        };

        foreach (string name in names)
        {
            if (File.Exists(Path.Combine(portfolioDirectory, name)))
            {
                return true;
            }
        }

        return false;
    }
}

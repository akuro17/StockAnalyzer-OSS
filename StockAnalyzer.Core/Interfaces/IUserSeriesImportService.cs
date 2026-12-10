using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>
/// Stores user time series: the first import of a series, bars added to it at any position, and its metadata. It owns the order of the writes, the locks and the
/// rollback; it never writes the master ticker list and never starts Python.
/// </summary>
public interface IUserSeriesImportService
{
    /// <summary>
    /// What <see cref="ImportAsync"/> would do with the same request. Reads the registry and the stored daily file, writes nothing, and takes no lock.
    /// The plan carries the fingerprint of the stored file for the later import.
    /// </summary>
    Task<UserSeriesImportPlan> PreviewAsync(UserSeriesImportRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the import. Refusals come back as <see cref="UserSeriesImportStatus.Rejected"/> with a code and change no file.
    /// </summary>
    /// <exception cref="Common.DataStorageReadOnlyException">The data folder is read-only (checked before anything else).</exception>
    /// <exception cref="OperationCanceledException">Cancelled before the daily file was replaced; after that point the import always runs to its end.</exception>
    Task<UserSeriesImportResult> ImportAsync(UserSeriesImportRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes only the metadata of a registered user series (fields that are null keep the stored value).
    /// </summary>
    /// <exception cref="Common.DataStorageReadOnlyException">The data folder is read-only.</exception>
    Task<UserSeriesMetadataSaveResult> SaveMetadataAsync(string symbolInput, UserSeriesMetadataInput metadata, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes one registered user series: the registry entry first (so a failure leaves nothing half-registered), then the daily, weekly and monthly files and the metadata file.
    /// A file that cannot be deleted is reported as <see cref="UserSeriesDeleteStatus.DeletedWithLeftovers"/>; the reserved prefix still protects it. A symbol that is not registered
    /// is refused (<see cref="UserSeriesErrorCode.NotUserOwnedSeries"/>) and nothing is touched. It never changes the master ticker list or any watchlist.
    /// </summary>
    /// <exception cref="Common.DataStorageReadOnlyException">The data folder is read-only.</exception>
    /// <exception cref="OperationCanceledException">Cancelled before the registry entry was removed; after that point the deletion always runs to its end.</exception>
    Task<UserSeriesDeleteResult> DeleteSeriesAsync(string symbolInput, CancellationToken cancellationToken = default);
}

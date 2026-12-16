using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// The only view of the ticker list and the stored ticker metadata that the read-only gateway uses.
/// It has no member that writes, deletes or fetches from an external source.
/// </summary>
public interface IReadOnlyMarketDataSource
{
    /// <summary>Canonical symbols of all available tickers.</summary>
    Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default);

    /// <summary>Verifies the configured master list without falling back to stored files.</summary>
    /// <exception cref="DataUnavailableException">The master list is unavailable, unusable, or unverified.</exception>
    Task<IReadOnlyList<string>> GetVerifiedRegisteredTickersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException<IReadOnlyList<string>>(new DataUnavailableException("The master ticker list is unavailable."));
    }

    /// <summary>Metadata exactly as stored on disk, or null when nothing is stored. Never fetches.</summary>
    /// <exception cref="DataUnavailableException">The stored file exists but could not be read.</exception>
    Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default);

    /// <summary>Latest stored bar timestamp (e.g. DuckDB <c>MAX(date)</c>) of <paramref name="canonicalSymbol"/>, or null when nothing is stored.</summary>
    Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default);
}

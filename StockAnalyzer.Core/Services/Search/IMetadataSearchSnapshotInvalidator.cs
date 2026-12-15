namespace StockAnalyzer.Core.Services.Search;

/// <summary>
/// Notifies the metadata search snapshot provider that one or more on-disk metadata
/// Parquet files have changed so subsequent reads refresh from disk.
/// </summary>
public interface IMetadataSearchSnapshotInvalidator
{
    void Invalidate();
}

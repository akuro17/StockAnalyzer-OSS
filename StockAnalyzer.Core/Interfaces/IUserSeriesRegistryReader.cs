using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>
/// The read side of the user-series registry (<c>Data/Config/user_series_registry.json</c>). It never creates a file or a folder, so a host that must not write
/// (the read-only gateway) may register it. A missing file is an empty registry; a file that cannot be used is never treated as empty.
/// </summary>
public interface IUserSeriesRegistryReader
{
    /// <summary>The registry file (it may not exist).</summary>
    string FilePath { get; }

    /// <summary>The registered series, in ordinal order of the symbol.</summary>
    /// <exception cref="UserSeriesRegistryUnreadableException">The file exists but cannot be used.</exception>
    Task<IReadOnlyList<UserSeriesRegistryEntry>> GetEntriesAsync(CancellationToken cancellationToken = default);

    /// <summary>The registered symbols, in ordinal order.</summary>
    /// <exception cref="UserSeriesRegistryUnreadableException">The file exists but cannot be used.</exception>
    Task<IReadOnlyList<string>> GetSymbolsAsync(CancellationToken cancellationToken = default);
}

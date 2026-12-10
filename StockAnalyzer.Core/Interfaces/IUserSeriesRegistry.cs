using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>
/// The write side of the registry. <see cref="SaveEntriesAsync"/> takes no lock of its own: the caller (the import service) holds the
/// <c>SerializedPathGate</c> of <see cref="IUserSeriesRegistryReader.FilePath"/> for the whole read, check and write, and never calls a method that takes the same gate.
/// </summary>
public interface IUserSeriesRegistry : IUserSeriesRegistryReader
{
    /// <summary>
    /// Replaces the registry by <paramref name="entries"/> (written in ordinal order of the symbol, through a temporary file and an atomic replace).
    /// </summary>
    /// <exception cref="ArgumentException">A symbol is not a user-series symbol, a symbol occurs twice, or there are more than <see cref="UserSeriesImportLimits.MaxUserSeriesCount"/> entries.</exception>
    Task SaveEntriesAsync(IReadOnlyList<UserSeriesRegistryEntry> entries, CancellationToken cancellationToken = default);
}

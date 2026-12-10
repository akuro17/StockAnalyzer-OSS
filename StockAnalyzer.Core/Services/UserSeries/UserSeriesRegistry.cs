using System.Text.Json;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// The registry of user series: <c>Data/Config/user_series_registry.json</c>, <c>{ "schemaVersion": 1, "series": [ { symbol, createdUtc, updatedUtc, rowCount, firstDate, lastDate, provisionalDates } ] }</c>
/// in ordinal order of the symbol (UTF-8 without a byte order mark, written through <see cref="AtomicJsonFile"/>).
/// Reading never creates a file or a folder and takes no lock: a save replaces the file atomically, so a reader sees the old or the new file, never half of one.
/// </summary>
public sealed class UserSeriesRegistry : IUserSeriesRegistry
{
    /// <summary>The file name inside the Config folder. <c>StockAnalyzer.Python/user_series_contract.json</c> names the same relative path.</summary>
    public const string FileName = "user_series_registry.json";

    /// <summary>The only schema version this code reads and writes.</summary>
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public UserSeriesRegistry(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
    }

    /// <summary>The registry of the running application: the Config folder of the data root, resolved without creating it (the first save creates it).</summary>
    public static UserSeriesRegistry CreateDefault() => new(PathDiscovery.ResolveConfigPathWithoutCreating(FileName));

    public string FilePath { get; }

    public async Task<IReadOnlyList<UserSeriesRegistryEntry>> GetEntriesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(FilePath))
        {
            return Array.Empty<UserSeriesRegistryEntry>();
        }

        RegistryFile? file;
        try
        {
            file = await AtomicJsonFile.LoadAsync<RegistryFile>(FilePath, JsonOptions).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Deleted between the existence check and the read: the same as a missing file.
            return Array.Empty<UserSeriesRegistryEntry>();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new UserSeriesRegistryUnreadableException($"The user-series registry cannot be read: {ex.Message}", ex);
        }

        return Validate(file);
    }

    public async Task<IReadOnlyList<string>> GetSymbolsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<UserSeriesRegistryEntry> entries = await GetEntriesAsync(cancellationToken).ConfigureAwait(false);
        return entries.Select(entry => entry.Symbol).ToArray();
    }

    public Task SaveEntriesAsync(IReadOnlyList<UserSeriesRegistryEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        cancellationToken.ThrowIfCancellationRequested();

        if (entries.Count > UserSeriesImportLimits.MaxUserSeriesCount)
        {
            throw new ArgumentException($"The registry holds at most {UserSeriesImportLimits.MaxUserSeriesCount} series.", nameof(entries));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (UserSeriesRegistryEntry entry in entries)
        {
            if (!IsUserSeriesSymbol(entry.Symbol))
            {
                throw new ArgumentException($"'{entry.Symbol}' is not a user-series symbol.", nameof(entries));
            }

            if (!seen.Add(entry.Symbol))
            {
                throw new ArgumentException($"'{entry.Symbol}' occurs twice.", nameof(entries));
            }
        }

        var file = new RegistryFile
        {
            SchemaVersion = CurrentSchemaVersion,
            Series = entries
                .OrderBy(entry => entry.Symbol, StringComparer.Ordinal)
                .Select(entry => new RegistryRow
                {
                    Symbol = entry.Symbol,
                    CreatedUtc = entry.CreatedUtc,
                    UpdatedUtc = entry.UpdatedUtc,
                    RowCount = entry.RowCount,
                    FirstDate = entry.FirstDate,
                    LastDate = entry.LastDate,
                    ProvisionalDates = entry.ProvisionalDates,
                })
                .ToList(),
        };
        return AtomicJsonFile.SaveAsync(FilePath, file, JsonOptions);
    }

    private static IReadOnlyList<UserSeriesRegistryEntry> Validate(RegistryFile? file)
    {
        if (file is null)
        {
            throw new UserSeriesRegistryUnreadableException("The user-series registry is empty or is not an object.");
        }

        if (file.SchemaVersion != CurrentSchemaVersion)
        {
            throw new UserSeriesRegistryUnreadableException($"The user-series registry has schema version {file.SchemaVersion}; this program reads version {CurrentSchemaVersion}.");
        }

        var entries = new List<UserSeriesRegistryEntry>(file.Series?.Count ?? 0);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (RegistryRow row in file.Series ?? new List<RegistryRow>())
        {
            if (row is null || !IsUserSeriesSymbol(row.Symbol))
            {
                throw new UserSeriesRegistryUnreadableException($"The user-series registry lists '{row?.Symbol}', which is not a user-series symbol.");
            }

            if (!seen.Add(row.Symbol!))
            {
                throw new UserSeriesRegistryUnreadableException($"The user-series registry lists '{row.Symbol}' twice.");
            }

            if (row.RowCount < 0)
            {
                throw new UserSeriesRegistryUnreadableException($"The user-series registry gives '{row.Symbol}' a negative row count.");
            }

            entries.Add(new UserSeriesRegistryEntry(row.Symbol!, row.CreatedUtc, row.UpdatedUtc, row.RowCount, row.FirstDate, row.LastDate, row.ProvisionalDates));
        }

        entries.Sort((left, right) => string.CompareOrdinal(left.Symbol, right.Symbol));
        return entries;
    }

    private static bool IsUserSeriesSymbol(string? symbol) =>
        symbol is not null && UserSeriesSymbolPolicy.TryNormalize(symbol, out string normalized) && string.Equals(normalized, symbol, StringComparison.Ordinal);

    private sealed class RegistryFile
    {
        public int SchemaVersion { get; set; }

        public List<RegistryRow>? Series { get; set; }
    }

    private sealed class RegistryRow
    {
        public string? Symbol { get; set; }

        public DateTime CreatedUtc { get; set; }

        public DateTime UpdatedUtc { get; set; }

        public int RowCount { get; set; }

        public DateOnly FirstDate { get; set; }

        public DateOnly LastDate { get; set; }

        // Missing in a file written before the field existed: reads as false. Always written.
        public bool ProvisionalDates { get; set; }
    }
}

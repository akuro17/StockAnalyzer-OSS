using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Core.Tests.Services.Notes;

/// <summary>
/// A real <see cref="ParquetMarketDataProvider"/> and a real notes database, both below a temporary folder. Activating it assigns the
/// process-wide <see cref="UserStrategyMetadataRepository.MarketDataProvider"/>, so every test class that uses it belongs to the
/// "UserStrategyMetadataRepository MarketDataProvider" collection.
/// </summary>
internal sealed class NotesCacheFixture : IDisposable
{
    /// <summary>Upper bound for a background metadata write to reach the disk; polling ends the moment the condition holds.</summary>
    private static readonly TimeSpan PersistenceCeiling = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_notes_cache_fixture_" + Guid.NewGuid().ToString("N"));
    private readonly ParquetMarketDataProvider? _previousProvider = UserStrategyMetadataRepository.MarketDataProvider;

    private NotesCacheFixture(ILogger<ParquetMarketDataProvider>? providerLogger)
    {
        MetadataDirectory = Path.Combine(_root, "metadata");
        NotesDirectory = Path.Combine(_root, "notes");
        Directory.CreateDirectory(MetadataDirectory);
        Directory.CreateDirectory(NotesDirectory);
        var settings = Options.Create(new MarketDataSettings
        {
            DailyDataPath = Path.Combine(_root, "daily"),
            WeeklyDataPath = Path.Combine(_root, "weekly"),
            MonthlyDataPath = Path.Combine(_root, "monthly"),
            MetadataPath = MetadataDirectory,
        });
        DbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        Provider = new ParquetMarketDataProvider(DbManager, new Mock<IPythonService>().Object, settings, providerLogger);
        Connections = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, NotesDirectory);
        Notes = new NoteRepository(Connections, NullLogger<NoteRepository>.Instance);
        Synchronizer = new TickerMetadataNotesCacheSynchronizer(Notes, UserStrategyMetadataRepository.Instance);
    }

    public string MetadataDirectory { get; }
    public string NotesDirectory { get; }
    public DuckDBConnectionManager DbManager { get; }
    public ParquetMarketDataProvider Provider { get; }
    public NoteDatabaseConnectionManager Connections { get; }
    public NoteRepository Notes { get; }
    public TickerMetadataNotesCacheSynchronizer Synchronizer { get; }

    public static async Task<NotesCacheFixture> CreateAsync(bool activate = true, ILogger<ParquetMarketDataProvider>? providerLogger = null)
    {
        var fixture = new NotesCacheFixture(providerLogger);
        await new NoteSchemaInitializer(fixture.Connections, NullLogger<NoteSchemaInitializer>.Instance).InitializeAsync();
        if (activate)
        {
            fixture.Activate();
        }

        return fixture;
    }

    public static string UniqueTicker() => "NC" + Guid.NewGuid().ToString("N").ToUpperInvariant();

    public void Activate() => UserStrategyMetadataRepository.MarketDataProvider = Provider;

    public string MetadataFilePath(string ticker) => Path.Combine(MetadataDirectory, ticker + ".meta.parquet");

    public async Task<Note> AddNoteAsync(string body, string? ticker, DateTime? createdAt = null)
    {
        var created = createdAt ?? DateTime.Now;
        var note = new Note(Guid.NewGuid(), body, created, created) { RelatedTicker = ticker };
        await Notes.CreateAsync(note);
        return note;
    }

    public async Task<MetadataDiskLoad> LoadStoredAsync(string ticker)
    {
        Provider.InvalidateMetadataCache(ticker);
        return await Provider.TryLoadStoredMetadataAsync(ticker);
    }

    /// <summary>Waits until the Notes cache on disk equals <paramref name="expected"/> in a file that exists.</summary>
    public async Task<bool> WaitForStoredNotesAsync(string ticker, string? expected)
    {
        var deadline = DateTime.UtcNow + PersistenceCeiling;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(MetadataFilePath(ticker)))
            {
                var load = await LoadStoredAsync(ticker);
                if (!load.ReadFailed && string.Equals(load.Meta.Notes, expected, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            await Task.Delay(PollInterval);
        }

        return false;
    }

    public void Dispose()
    {
        UserStrategyMetadataRepository.MarketDataProvider = _previousProvider;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }
}

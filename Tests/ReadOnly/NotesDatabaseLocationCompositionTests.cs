using System.IO;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Tests.ReadOnly;

/// <summary>One registration of the notes database location serves the read-only source and the opt-in writer.</summary>
public sealed class NotesDatabaseLocationCompositionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_notes_location_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_directory, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    private static IServiceCollection Compose(IServiceCollection services)
        => services.AddStockAnalyzerReadOnlyCore(new ConfigurationBuilder().Build()).AddStockAnalyzerNoteWriting();

    [Fact]
    public async Task TheReaderAndTheWriterOfOneComposition_UseTheSameDatabase()
    {
        var connections = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _directory);
        await new NoteSchemaInitializer(connections).InitializeAsync();
        var services = new ServiceCollection();
        services.AddSingleton(NotesDatabaseLocation.FromDirectory(_directory));
        using var provider = Compose(services).BuildServiceProvider();

        var created = await provider.GetRequiredService<INoteExternalWriteService>().CreateAsync(new NoteCreateRequest(null, "shared", null, null, null, null), null);
        var read = await provider.GetRequiredService<IReadOnlyNoteSource>().GetByIdsAsync(new[] { created.Note!.Id });

        Assert.Equal("shared", read[created.Note.Id].Body);
    }

    // The attempt cap is an optional constructor argument: the container has to build the applier without a registration for it.
    [Fact]
    public void TheContainerBuildsTheExternalChangeApplier_AsOneInstance()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _directory));
        services.AddSingleton<NoteRepository>();
        services.AddSingleton(StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance);
        services.AddSingleton<TickerMetadataNotesCacheSynchronizer>();
        services.AddSingleton<ExternalNoteChangeApplier>();
        using var provider = services.BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<ExternalNoteChangeApplier>(), provider.GetRequiredService<ExternalNoteChangeApplier>());
    }

    [Fact]
    public void TheDefaultLocationOfATestRun_IsBelowTheTemporaryFolder()
    {
        using var provider = Compose(new ServiceCollection()).BuildServiceProvider();

        Assert.StartsWith(Path.GetTempPath(), provider.GetRequiredService<NotesDatabaseLocation>().DatabasePath, StringComparison.OrdinalIgnoreCase);
    }
}

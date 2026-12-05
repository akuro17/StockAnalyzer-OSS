using System.IO;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Where notes.db is: one definition for the application (<see cref="NoteDatabaseConnectionManager"/>), the read-only note source and
/// the external writer, so they cannot point at different files. It is resolved from the data root, not from the market data settings.
/// </summary>
public sealed record NotesDatabaseLocation(string DatabasePath)
{
    /// <summary>Test isolation only: replaces the default notes folder, so no test reaches the real database.</summary>
    public static string? DefaultDirectoryOverride { get; set; }

    public static NotesDatabaseLocation FromDirectory(string notesDirectory)
        => new(Path.Combine(notesDirectory, NoteDatabaseConnectionManager.DatabaseFileName));

    /// <summary>The application's notes database. Resolving it creates nothing.</summary>
    public static NotesDatabaseLocation Default() => FromDirectory(DefaultDirectory());

    /// <summary>The folder of <see cref="Default"/>. Resolving it creates nothing.</summary>
    internal static string DefaultDirectory()
        => DefaultDirectoryOverride ?? Path.Combine(PathDiscovery.ResolveDataRootWithoutCreating(), PathDiscovery.NotesFolderName);
}

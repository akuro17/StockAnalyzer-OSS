using System;
using System.IO;
using System.Runtime.CompilerServices;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.TestSupport;

/// <summary>
/// Points the default notes database location (<see cref="NotesDatabaseLocation"/>, which <see cref="NoteDatabaseConnectionManager"/>
/// uses too) at a temporary folder, so an in-process test that names no notes folder does not reach the real notes.db. A test that swaps
/// the application base directory gets the <c>Data</c> folder below it instead (<c>ReadOnlyDataRootFixture</c>). Child processes are not
/// covered.
/// Also points the signal-bundle files of <see cref="UserStrategyMetadataRepository"/> at a temporary folder. Tests
/// that save signal bundles through the singleton (the repository test, the ticker dialog, the watchlist item) used to write
/// <c>{ticker}.signals.json</c> into the user's real Data/Metadata, replacing real files such as <c>MSFT.signals.json</c>.
/// This one file is compiled into every test assembly (linked from the test projects), and it is the single place that names the
/// test scratch folders below the OS temp folder.
/// </summary>
internal static class TestDataIsolationBootstrap
{
    internal const string SignalBundlesFolderName = "TestSignalBundles";
    internal const string MetadataFolderName = "TestMetadata";
    internal const string NotesFolderName = "TestNotes";
    internal const string PortfoliosFolderName = "TestPortfolios";

    /// <summary>A new, unique, not yet created folder <c>%TEMP%/StockAnalyzer/&lt;purpose&gt;/&lt;guid&gt;</c>; never inside the Data folder.</summary>
    internal static string NewTempDirectory(string purpose)
        => Path.Combine(Path.GetTempPath(), PathDiscovery.TempFolderName, purpose, Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void IsolateSignalBundles()
    {
        // Not created here: only a notes connection manager / portfolio repository built without a folder creates it.
        string notes = NewTempDirectory(NotesFolderName);
        NotesDatabaseLocation.DefaultDirectoryOverride = notes;

        string portfolios = NewTempDirectory(PortfoliosFolderName);
        PortfoliosLocation.DefaultDirectoryOverride = portfolios;

        string directory = NewTempDirectory(SignalBundlesFolderName);
        Directory.CreateDirectory(directory);
        UserStrategyMetadataRepository.SignalBundlesDirectory = directory;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            DeleteAtExit(notes);
            DeleteAtExit(portfolios);
            DeleteAtExit(directory);
        };
    }

    private static void DeleteAtExit(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* absent or in use: the OS temp cleaner removes the rest */ }
    }
}

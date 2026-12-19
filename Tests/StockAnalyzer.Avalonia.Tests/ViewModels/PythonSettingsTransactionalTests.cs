using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class PythonSettingsTransactionalTests : IDisposable
{
    private readonly string _root;
    private string Config => Path.Combine(_root, "appsettings.json");
    private string Python => Path.Combine(_root, "python fixture.exe");
    public PythonSettingsTransactionalTests()
    {
        _root = Directory.CreateTempSubdirectory("sa_ir02_page_").FullName;
        try
        {
            File.WriteAllText(Python, "not executed");
            LocalizationManager.Instance.Initialize("en");
        }
        catch
        {
            try { Dispose(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Preserve the setup error. */ }
            throw;
        }
    }
    public void Dispose() => Directory.Delete(_root, true);
    private PythonSettingsViewModel Page(Preferences? prefs = null, IApplicationPythonPathSettingsStore? store = null, string? applied = null) =>
        new(prefs ?? new Preferences(), pathStore: store ?? new ApplicationPythonPathSettingsStore(Config), pythonOptions: Options.Create(new PythonSettings { PythonPath = applied }));

    [Fact]
    public async Task PathOnlySaveDoesNotWritePreferencesAndReopeningPreservesStartupDistinction()
    {
        var prefs = new Preferences(); using var page = Page(prefs); page.DraftPythonPath = Python;
        Assert.True(await page.TrySaveChangesAsync()); Assert.Equal(0, prefs.Saves); Assert.False(page.IsModified);
        Assert.Null(page.AppliedPythonPath); Assert.Equal(Python, page.SavedPythonPath); Assert.True(page.RequiresRestart);
        using var reopened = Page(); Assert.Equal(Python, reopened.DraftPythonPath); Assert.True(reopened.RequiresRestart); Assert.Null(reopened.AppliedPythonPath);
    }
    [Fact]
    public async Task ValidationFailureRetainsExactDraftAndDoesNotSavePreference()
    {
        var prefs = new Preferences(); using var page = Page(prefs); page.DraftPythonPath = " relative "; page.SelectedShowUpdateConfirmationDialog = false;
        Assert.False(await page.TrySaveChangesAsync()); Assert.Equal(" relative ", page.DraftPythonPath);
        Assert.False(page.SelectedShowUpdateConfirmationDialog); Assert.True(page.IsModified); Assert.Equal(0, prefs.Saves); Assert.False(File.Exists(Config));
        await Assert.ThrowsAsync<InvalidOperationException>(() => page.SaveChangesAsync());
    }
    [Fact]
    public async Task PartialCommitRetryDoesNotRewritePathAndCancelRestoresOnlyUnsavedPreference()
    {
        var prefs = new Preferences { Fail = true }; using var page = Page(prefs); page.DraftPythonPath = Python; page.SelectedShowUpdateConfirmationDialog = false;
        Assert.False(await page.TrySaveChangesAsync()); Assert.Equal(Python, page.SavedPythonPath); Assert.True(page.IsModified);
        Assert.Contains("Python path saved", page.PathStatusMessage); var written = File.GetLastWriteTimeUtc(Config);
        prefs.Fail = false; Assert.True(await page.TrySaveChangesAsync()); Assert.Equal(written, File.GetLastWriteTimeUtc(Config)); Assert.False(page.IsModified);
        page.SelectedShowUpdateConfirmationDialog = true; page.DraftPythonPath = "discard me"; page.RestoreSavedPreviewOnClose();
        Assert.False(page.SelectedShowUpdateConfirmationDialog); Assert.Equal(Python, page.DraftPythonPath); Assert.Equal(Python, new ApplicationPythonPathSettingsStore(Config).Read().PythonPath);
    }
    [Fact]
    public async Task PartialPreferenceFailureSanitizesDiagnosticButKeepsPathReceiptAndDraft()
    {
        char sep = Path.DirectorySeparatorChar;
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string applied = profile + sep + "Python" + sep + "python.exe";
        var prefs = new Preferences
        {
            Failure = new IOException("Preference write denied at " + profile + sep + "AppData" + sep + "prefs.json")
        };
        using var page = Page(prefs, applied: applied);
        page.DraftPythonPath = Python;
        page.SelectedShowUpdateConfirmationDialog = false;

        Assert.False(await page.TrySaveChangesAsync());

        Assert.Contains("Python path saved", page.PathStatusMessage);
        Assert.Contains("Preference write denied at <USER_DIR>" + sep + "AppData" + sep + "prefs.json", page.PathStatusMessage);
        Assert.DoesNotContain(profile, page.PathStatusMessage);
        Assert.Equal(applied, page.AppliedPythonPath);
        Assert.Equal(Python, page.DraftPythonPath);
        Assert.Equal(Python, page.SavedPythonPath);
        Assert.Equal(Python, new ApplicationPythonPathSettingsStore(Config).Read().PythonPath);
        Assert.True(page.IsModified);
        Assert.True(page.RequiresRestart);
        Assert.False(page.SelectedShowUpdateConfirmationDialog);
        Assert.Equal(1, prefs.Saves);
    }

    [Fact]
    public async Task CancelDirectlyAfterPartialCommitDoesNotUndoCommittedPath()
    {
        var prefs = new Preferences { Fail = true }; using var page = Page(prefs); page.DraftPythonPath = Python; page.SelectedShowUpdateConfirmationDialog = false;
        Assert.False(await page.TrySaveChangesAsync()); page.RevertChanges();
        Assert.True(prefs.ShowUpdateConfirmationDialog); Assert.Equal(Python, page.SavedPythonPath); Assert.False(page.IsModified); Assert.True(page.RequiresRestart);
    }
    [Fact]
    public void ResetAndCancelDoNotWrite()
    {
        using var page = Page(); page.DraftPythonPath = Python; page.SelectedShowUpdateConfirmationDialog = false; page.ResetToDefault();
        Assert.Equal("", page.DraftPythonPath); Assert.True(page.SelectedShowUpdateConfirmationDialog); Assert.False(File.Exists(Config));
    }
    [Fact]
    public async Task BusyBlocksEditsRepeatedSaveAndCloseThenCancellationReleases()
    {
        var blocker = new BlockedStore(); var prefs = new Preferences(); using var page = Page(prefs, blocker);
        using var settings = Settings(page); page.DraftPythonPath = Python;
        using var cancel = new CancellationTokenSource(); var save = page.TrySaveChangesAsync(cancel.Token);
        Assert.True(page.IsSaveInProgress); Assert.False(settings.OnClosing()); page.DraftPythonPath = "ignored"; page.SelectedShowUpdateConfirmationDialog = false;
        Assert.Equal(Python, page.DraftPythonPath); Assert.True(page.SelectedShowUpdateConfirmationDialog); Assert.False(await page.TrySaveChangesAsync());
        cancel.Cancel(); Assert.False(await save); Assert.False(page.IsSaveInProgress); Assert.True(page.IsModified); Assert.Equal(0, prefs.Saves);
    }
    [Fact]
    public async Task DisposeDuringSaveCancelsWithoutPublishingStaleStatus()
    {
        var page = Page(store: new BlockedStore()); page.DraftPythonPath = Python; var save = page.TrySaveChangesAsync(); page.Dispose();
        Assert.False(await save); Assert.False(page.IsSaveInProgress); Assert.Null(page.PathStatusMessage);
    }
    [Fact]
    public async Task ActualSettingsOkDoesNotCloseAfterFailureAndClosesAfterSuccess()
    {
        using var page = Page(); using var settings = Settings(page); int closed = 0; settings.RequestClose += () => closed++;
        page.DraftPythonPath = "invalid"; await settings.SaveAndCloseCommand.ExecuteAsync(null); Assert.Equal(0, closed);
        page.DraftPythonPath = Python; await settings.SaveAndCloseCommand.ExecuteAsync(null); Assert.Equal(1, closed);
    }
    [Fact]
    public async Task MissingCheckedCapabilityFailsExplicitly()
    {
        using var page = new PythonSettingsViewModel(new LegacyPreferences(), pathStore: new ApplicationPythonPathSettingsStore(Config));
        page.DraftPythonPath = Python; Assert.False(await page.TrySaveChangesAsync()); Assert.False(File.Exists(Config));
    }
    [Fact]
    public async Task MalformedOriginalRemainsSpecificAndNeverSavesPreference()
    {
        File.WriteAllText(Config, "broken JSON"); var prefs = new Preferences(); using var page = Page(prefs); page.DraftPythonPath = Python; page.SelectedShowUpdateConfirmationDialog = false;
        Assert.False(await page.TrySaveChangesAsync()); Assert.Contains("JSON", page.PathStatusMessage); Assert.Equal(0, prefs.Saves); Assert.Equal("broken JSON", File.ReadAllText(Config));
    }
    [Fact]
    public async Task CancelledPreferenceAfterPathCommitReportsPartialAndKeepsReceipt()
    {
        using var cts = new CancellationTokenSource(); var prefs = new Preferences { Cancel = cts }; using var page = Page(prefs); page.DraftPythonPath = Python; page.SelectedShowUpdateConfirmationDialog = false;
        Assert.False(await page.TrySaveChangesAsync(cts.Token)); Assert.Equal(Python, page.SavedPythonPath); Assert.Contains("path was committed", page.PathStatusMessage); Assert.True(page.IsModified);
    }

    [Fact]
    public async Task PathOnlyCancellationAfterCommitReturnsFalseWithoutClaimingNothingSaved()
    {
        using var cts = new CancellationTokenSource();
        using var page = Page(store: new CancelAfterCommitStore(new ApplicationPythonPathSettingsStore(Config), cts)); page.DraftPythonPath = Python;
        Assert.False(await page.TrySaveChangesAsync(cts.Token)); Assert.Equal(Python, page.SavedPythonPath); Assert.False(page.IsModified);
        Assert.Contains("path was committed", page.PathStatusMessage); Assert.True(page.RequiresRestart);
    }
    private sealed class CancelAfterCommitStore(IApplicationPythonPathSettingsStore inner, CancellationTokenSource cancel) : IApplicationPythonPathSettingsStore
    {
        public ApplicationPythonPathSnapshot Read() => inner.Read();
        public async Task<ApplicationPythonPathSnapshot> SaveAsync(string? path, ApplicationPythonPathSnapshot expected, CancellationToken ct = default)
        { var result = await inner.SaveAsync(path, expected, ct); cancel.Cancel(); return result; }
    }

    [Theory]
    [InlineData("{}")] [InlineData("{\"Python\":{}}")]
    [InlineData("{\"Python\":{\"PythonPath\":\"\"}}")]
    [InlineData("{\"Python\":{\"PythonPath\":\"  \"}}")]
    public async Task ExplicitResetPersistsJsonNullWithoutSemanticRestart(string original)
    {
        File.WriteAllText(Config, original); var prefs = new Preferences(); using var page = Page(prefs);
        Assert.False(page.IsModified); page.ResetToDefault(); Assert.True(page.IsModified); Assert.False(page.RequiresRestart);
        Assert.Equal(original, File.ReadAllText(Config)); Assert.True(await page.TrySaveChangesAsync());
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Config));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, document.RootElement.GetProperty("Python").GetProperty("PythonPath").ValueKind);
        Assert.False(page.IsModified); Assert.False(page.RequiresRestart); Assert.Equal(0, prefs.Saves);
        page.ResetToDefault(); Assert.False(page.IsModified);
    }
    [Fact]
    public async Task DeletingLegacyWhitespacePersistsExplicitNullWithoutRestart()
    {
        File.WriteAllText(Config, """{"Python":{"PythonPath":"  \t ","Keep":7}}""");
        var prefs = new Preferences();
        using var page = Page(prefs);
        Assert.Equal("  \t ", page.DraftPythonPath);
        Assert.False(page.IsModified);

        page.DraftPythonPath = "";

        Assert.True(page.IsModified);
        Assert.False(page.RequiresRestart);
        Assert.True(await page.TrySaveChangesAsync());
        Assert.Equal("""{"Python":{"PythonPath":null,"Keep":7}}""", File.ReadAllText(Config));
        Assert.False(page.IsModified);
        Assert.False(page.RequiresRestart);
        Assert.Equal(0, prefs.Saves);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"Python":{}}""")]
    [InlineData("""{"Python":{"Other":1}}""")]
    [InlineData("""{"Python":{"PythonPath":""}}""")]
    [InlineData("""{"Python":{"PythonPath":"  \t "},"Keep":5}""")]
    [InlineData("""{"Python:PythonPath":null}""")]
    public async Task ToggleOnlyPreservesUntouchedPathBytes(string original)
    {
        File.WriteAllText(Config, original);
        byte[] before = File.ReadAllBytes(Config);
        var prefs = new Preferences();
        using var page = Page(prefs);
        string originalDraft = page.DraftPythonPath;
        page.SelectedShowUpdateConfirmationDialog = false;

        Assert.True(await page.TrySaveChangesAsync());
        Assert.Equal(before, File.ReadAllBytes(Config));
        Assert.Equal(originalDraft, page.DraftPythonPath);
        Assert.Equal(1, prefs.Saves);
        Assert.False(page.IsModified);
        Assert.False(page.RequiresRestart);
    }

    [Fact]
    public async Task ToggleOnlyReadsLatestWithoutClaimingAPathCommit()
    {
        File.WriteAllText(Config, "{}");
        var prefs = new Preferences { Fail = true };
        using var page = Page(prefs);
        string external = "{\"Python\":{\"PythonPath\":" + System.Text.Json.JsonSerializer.Serialize(Python) + "}}";
        File.WriteAllText(Config, external);
        page.SelectedShowUpdateConfirmationDialog = false;

        Assert.False(await page.TrySaveChangesAsync());
        Assert.DoesNotContain("Python path saved", page.PathStatusMessage);
        Assert.Equal(1, prefs.Saves);
        Assert.Equal(external, File.ReadAllText(Config));

        prefs.Fail = false;
        Assert.True(await page.TrySaveChangesAsync());
        Assert.Equal(Python, page.SavedPythonPath);
        Assert.Equal(Python, page.DraftPythonPath);
        Assert.True(page.RequiresRestart);
        Assert.False(page.IsModified);
        Assert.Equal(external, File.ReadAllText(Config));
    }

    [Fact]
    public async Task ToggleOnlyStillRejectsUnreadableLatestConfiguration()
    {
        File.WriteAllText(Config, "{}");
        var prefs = new Preferences();
        using var page = Page(prefs);
        File.WriteAllText(Config, "invalid json");
        page.SelectedShowUpdateConfirmationDialog = false;

        Assert.False(await page.TrySaveChangesAsync());
        Assert.Equal(0, prefs.Saves);
        Assert.True(page.IsModified);
        Assert.Equal("invalid json", File.ReadAllText(Config));
    }

    [Fact]
    public void CancelClearsExplicitResetIntentWithoutWriting()
    {
        File.WriteAllText(Config, "{}"); using var page = Page(); page.ResetToDefault(); Assert.True(page.IsModified);
        page.RevertChanges(); Assert.False(page.IsModified); Assert.Equal("{}", File.ReadAllText(Config));
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task CancellationAfterPreferenceCommitDoesNotUndoOrHideKnownCommits(bool alsoPath)
    {
        using var cts = new CancellationTokenSource(); var prefs = new Preferences { CancelAfterSave = cts }; using var page = Page(prefs);
        if (alsoPath) page.DraftPythonPath = Python;
        page.SelectedShowUpdateConfirmationDialog = false;
        Assert.False(await page.TrySaveChangesAsync(cts.Token)); Assert.Equal(1, prefs.Saves); Assert.False(page.IsModified);
        Assert.Contains(alsoPath ? "both the Python path" : "preference was committed", page.PathStatusMessage);
        Assert.Equal(alsoPath, File.Exists(Config)); page.RevertChanges(); Assert.False(prefs.ShowUpdateConfirmationDialog);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreferenceWriteDenialUsesPreferenceStatusForToggleOnlyAndPartialRetry(bool pathCommittedFirst)
    {
        const string profile = "/home/fixture-profile";
        var prefs = new Preferences { Failure = new UnauthorizedAccessException("Denied at " + profile + "/user_python_settings.json") };
        using var page = Page(prefs);
        if (pathCommittedFirst) page.DraftPythonPath = Python;
        page.SelectedShowUpdateConfirmationDialog = false;
        if (pathCommittedFirst)
        {
            Assert.False(await page.TrySaveChangesAsync());
            Assert.Contains("Python path saved for next restart", page.PathStatusMessage);
            Assert.Equal(Python, page.SavedPythonPath);
        }
        byte[]? expectedBytes = pathCommittedFirst ? File.ReadAllBytes(Config) : null;

        Assert.False(await page.TrySaveChangesAsync());
        Assert.Contains("The update-confirmation preference was not saved", page.PathStatusMessage);
        Assert.Contains("Denied at <USER_DIR>/user_python_settings.json", page.PathStatusMessage);
        Assert.DoesNotContain(profile, page.PathStatusMessage);
        Assert.DoesNotContain("application configuration was denied", page.PathStatusMessage);
        Assert.DoesNotContain("Python path saved for next restart", page.PathStatusMessage);
        Assert.Equal(pathCommittedFirst ? Python : null, page.SavedPythonPath);
        Assert.Equal(pathCommittedFirst ? Python : "", page.DraftPythonPath);
        Assert.Equal(pathCommittedFirst, page.RequiresRestart);
        Assert.Equal(pathCommittedFirst ? 2 : 1, prefs.Saves);
        Assert.False(page.SelectedShowUpdateConfirmationDialog);
        Assert.True(page.IsModified);
        Assert.False(page.IsSaveInProgress);

        prefs.Failure = null;
        Assert.True(await page.TrySaveChangesAsync());
        Assert.False(page.IsModified);
        if (expectedBytes is not null)
            Assert.Equal(expectedBytes, File.ReadAllBytes(Config));
        else
            Assert.False(File.Exists(Config));
    }

    [Fact]
    public async Task ConfigurationReadDenialRemainsAPathErrorAndDoesNotSavePreference()
    {
        var prefs = new Preferences();
        var store = new Mock<IApplicationPythonPathSettingsStore>(MockBehavior.Strict);
        store.SetupSequence(x => x.Read())
            .Returns(new ApplicationPythonPathSnapshot(null, false, ""))
            .Throws(new UnauthorizedAccessException("Configuration read denied"));
        using var page = Page(prefs, store.Object);
        page.SelectedShowUpdateConfirmationDialog = false;

        Assert.False(await page.TrySaveChangesAsync());
        Assert.Contains("Access to the application configuration was denied", page.PathStatusMessage);
        Assert.DoesNotContain("update-confirmation preference was not saved", page.PathStatusMessage);
        Assert.True(page.IsModified);
        Assert.Equal(0, prefs.Saves);
        Assert.False(File.Exists(Config));
        store.Verify(x => x.Read(), Times.Exactly(2));
        store.VerifyNoOtherCalls();
    }

    private static SettingsViewModel Settings(PythonSettingsViewModel page)
    {
        var services = new ServiceCollection().AddSingleton(page).AddSingleton(new ThemeSettingsViewModel()).BuildServiceProvider();
        var settings = new SettingsViewModel(services);
        settings.SelectedCategory = new SettingsCategory(SettingsConstants.Keys.Python, "Settings_Python", "SettingsPythonIcon");
        return settings;
    }
    private sealed class BlockedStore : IApplicationPythonPathSettingsStore
    {
        public ApplicationPythonPathSnapshot Read() => new(null, false, "");
        public async Task<ApplicationPythonPathSnapshot> SaveAsync(string? path, ApplicationPythonPathSnapshot expected, CancellationToken ct = default)
        { await Task.Delay(Timeout.Infinite, ct); return expected; }
    }
    private class LegacyPreferences : IPythonSettingsManager
    {
        public bool ShowUpdateConfirmationDialog { get; private set; } = true;
        public void SetShowUpdateConfirmationDialog(bool value) => ShowUpdateConfirmationDialog = value;
        public Task SaveAsync() => Task.CompletedTask;
        public Task LoadAsync() => Task.CompletedTask;
        public event PropertyChangedEventHandler? PropertyChanged;
    }
    private sealed class Preferences : LegacyPreferences, IPythonSettingsPersistence
    {
        public int Saves; public bool Fail; public CancellationTokenSource? Cancel, CancelAfterSave;
        public Exception? Failure { get; set; }
        public Task SaveCheckedAsync(CancellationToken ct = default)
        { Cancel?.Cancel(); ct.ThrowIfCancellationRequested(); Saves++; if (Failure is not null) throw Failure; if (Fail) throw new IOException("fixture preference failure"); CancelAfterSave?.Cancel(); return Task.CompletedTask; }
    }
}

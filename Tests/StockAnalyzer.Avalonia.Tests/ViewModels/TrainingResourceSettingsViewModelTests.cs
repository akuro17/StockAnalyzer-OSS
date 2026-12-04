using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("LocalizationSharedState")]
public sealed class TrainingResourceSettingsViewModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_training_page_" + Guid.NewGuid().ToString("N"));
    private string PathName => Path.Combine(_directory, TrainingResourceSettings.FileName);

    public TrainingResourceSettingsViewModelTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task ValidPreview_InvalidEntries_ResetAndSave()
    {
        var service = new TrainingResourceSettings(PathName);
        using var page = new TrainingResourceSettingsViewModel(service);
        page.ChannelsEnabled = true;
        Assert.Equal(TrainingResourceOverrides.MaximumChannels, service.Snapshot.MaxChannels);
        page.ChannelsValue = 7;
        Assert.Equal(7, service.Snapshot.MaxChannels);

        page.ChannelsValue = null;
        Assert.NotNull(page.ValidationMessage);
        Assert.Equal(7, service.Snapshot.MaxChannels);
        Assert.False(await page.TrySaveChangesAsync());
        page.ChannelsValue = 1.5m;
        Assert.False(await page.TrySaveChangesAsync());
        Assert.Equal(7, service.Snapshot.MaxChannels);
        page.ChannelsValue = 1;
        page.TensorEnabled = true;
        page.TensorValue = TrainingResourceOverrides.LegacyTensorSizeMiB;
        page.SamplesEnabled = true;
        page.SamplesValue = TrainingResourceOverrides.LegacyCap;
        Assert.True(await page.TrySaveChangesAsync());
        Assert.False(page.IsModified);
        Assert.Equal(new TrainingResourceOverrides(1, 256, 10_000), service.SavedSnapshot);

        page.ResetToDefault();
        Assert.Equal(new TrainingResourceOverrides(), service.Snapshot);
        Assert.True(page.IsModified);
        page.RevertChanges();
        Assert.Equal(service.SavedSnapshot, service.Snapshot);
    }

    [Fact]
    public async Task EnablingAnItemPrefillsTheLegacyValue_AndAValueAboveItIsSaved()
    {
        var service = new TrainingResourceSettings(PathName);
        using var page = new TrainingResourceSettingsViewModel(service);
        page.TensorEnabled = true;
        page.SamplesEnabled = true;
        Assert.Equal((TrainingResourceOverrides.LegacyTensorSizeMiB, TrainingResourceOverrides.LegacyCap), ((int)page.TensorValue!, (int)page.SamplesValue!));

        page.SamplesValue = 50_000;
        page.TensorValue = 1_024;
        Assert.True(await page.TrySaveChangesAsync());
        Assert.Equal(new TrainingResourceOverrides(MaxTensorSizeMiB: 1_024, MaxSamples: 50_000), service.SavedSnapshot);
        Assert.False(page.HasSampleGuide);
        Assert.Empty(page.AutomaticSamplesText);
    }

    [Theory]
    [InlineData(4, "Automatic value on this PC: about 10,000 (for 60 bars x 5 features; memory budget ")]
    [InlineData(32, "Automatic value on this PC: 40,000 (limited by the ceiling of the automatic value;")]
    public void TheSampleGuideFollowsTheMemoryOfTheMachine(int gib, string expectedStart)
    {
        string language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("en");
        try
        {
            var service = new TrainingResourceSettings(PathName);
            var profile = new PerformanceProfileService(Path.Combine(_directory, PerformanceProfile.ConfigFileName),
                new HardwareCapabilitySnapshot(8, gib * 1024L * 1024 * 1024, true));
            using var page = new TrainingResourceSettingsViewModel(service, profile, null, new ProfileTrainingLimitSource(service, profile));

            Assert.True(page.HasSampleGuide);
            Assert.StartsWith(expectedStart, page.AutomaticSamplesText);
            Assert.StartsWith("Safe upper limit for the reference shape (60 bars x 5 features): about ", page.HardCapGuideText);
        }
        finally
        {
            LocalizationManager.Instance.Initialize(language);
        }
    }

    [Fact]
    public void SecondPage_IsReadOnlyUntilTheFirstPageReleasesPreview()
    {
        var service = new TrainingResourceSettings(PathName);
        var first = new TrainingResourceSettingsViewModel(service);
        using var second = new TrainingResourceSettingsViewModel(service);
        Assert.True(second.HasOwnershipWarning);
        Assert.False(second.IsEditable);
        second.ChannelsEnabled = true;
        Assert.Equal(new TrainingResourceOverrides(), service.Snapshot);
        first.Dispose();
        second.Activate();
        Assert.True(second.IsEditable);
        second.ChannelsEnabled = true;
        Assert.Equal(TrainingResourceOverrides.MaximumChannels, service.Snapshot.MaxChannels);
    }

    [Fact]
    public async Task Shell_SaveThenEditThenClose_RestoresLastSavedPreview()
    {
        var service = new TrainingResourceSettings(PathName);
        using var shell = CreateShell(service);
        var page = Navigate(shell);
        page.ChannelsEnabled = true;
        page.ChannelsValue = 9;
        await shell.SaveAllChangesCommand.ExecuteAsync(null);
        Assert.Equal(9, service.SavedSnapshot.MaxChannels);
        page.ChannelsValue = 10;
        Assert.Equal(10, service.Snapshot.MaxChannels);
        Assert.True(shell.OnClosing());
        Assert.Equal(9, service.Snapshot.MaxChannels);
    }

    [Fact]
    public async Task Shell_CorruptFileSaveFailure_LeavesDialogOpenAndPreservesFile()
    {
        const string invalid = "{invalid";
        File.WriteAllText(PathName, invalid);
        var service = new TrainingResourceSettings(PathName);
        using var shell = CreateShell(service);
        var page = Navigate(shell);
        page.ChannelsEnabled = true;
        var closed = false;
        shell.RequestClose += () => closed = true;
        await shell.SaveAndCloseCommand.ExecuteAsync(null);
        Assert.False(closed);
        Assert.True(page.IsModified);
        Assert.NotNull(page.ValidationMessage);
        Assert.Equal(invalid, File.ReadAllText(PathName));
        Assert.True(shell.OnClosing());
        Assert.Equal(new TrainingResourceOverrides(), service.Snapshot);
    }

    [Fact]
    public async Task Shell_RejectsEditAndCloseWhileSaveIsInProgress()
    {
        var service = new PausedSaveSettings(new TrainingResourceSettings(PathName));
        using var shell = CreateShell(service);
        var page = Navigate(shell);
        page.ChannelsEnabled = true;
        page.ChannelsValue = 9;

        var saving = shell.SaveAllChangesCommand.ExecuteAsync(null);
        Assert.True(page.IsSaveInProgress);
        Assert.False(shell.OnClosing());
        page.ChannelsValue = 10;
        Assert.Equal(9, service.Snapshot.MaxChannels);
        service.ReleaseSave();
        await saving;
        Assert.Equal(9, service.SavedSnapshot.MaxChannels);
    }

    [Fact]
    public async Task InheritanceStatusAndResetCommand_TrackPerformanceProfileAndLocalOverrides()
    {
        var service = new TrainingResourceSettings(PathName);
        var profilePath = Path.Combine(_directory, PerformanceProfile.ConfigFileName);
        var snapshot = new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, true);
        var profileService = new PerformanceProfileService(profilePath, snapshot);

        using var vm = new TrainingResourceSettingsViewModel(service, profileService);
        Assert.False(vm.IsUsingLocalOverrides);
        Assert.False(vm.CanResetToInherited);
        Assert.Contains(profileService.ActiveProfile.DisplayName, vm.InheritanceStatusText);

        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
        Assert.Contains(profileService.ActiveProfile.DisplayName, vm.InheritanceStatusText);

        vm.ChannelsEnabled = true;
        Assert.True(vm.IsUsingLocalOverrides);
        Assert.True(vm.CanResetToInherited);
        Assert.True(vm.ResetToInheritedCommand.CanExecute(null));
        Assert.Contains(profileService.ActiveProfile.DisplayName, vm.InheritanceStatusText);

        vm.ResetToInheritedCommand.Execute(null);
        Assert.False(vm.IsUsingLocalOverrides);
        Assert.False(vm.CanResetToInherited);
        Assert.Equal(new TrainingResourceOverrides(), service.Snapshot);
    }

    [Fact]
    public async Task ActiveProfileChanged_OffUiThread_MarshalsViaDispatcher()
    {
        var service = new TrainingResourceSettings(PathName);
        var profilePath = Path.Combine(_directory, PerformanceProfile.ConfigFileName);
        var snapshot = new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, true);
        var profileService = new PerformanceProfileService(profilePath, snapshot);
        var dispatcher = new RecordingDispatcherService { OnUiThread = false };

        using var vm = new TrainingResourceSettingsViewModel(service, profileService, dispatcher);

        await Task.Run(() => profileService.SelectProfileAsync(PerformanceProfile.BuiltInEcoId));

        Assert.Equal(1, dispatcher.PostCount);
        Assert.Contains(profileService.ActiveProfile.DisplayName, vm.InheritanceStatusText);
    }

    private sealed class RecordingDispatcherService : IDispatcherService
    {
        public bool OnUiThread { get; set; } = true;
        public int PostCount { get; private set; }

        public bool CheckAccess() => OnUiThread;
        public void VerifyAccess()
        {
            if (!OnUiThread) throw new InvalidOperationException("Not on UI thread.");
        }

        public void Post(Action action)
        {
            PostCount++;
            action();
        }

        public void Post<T>(Action<T> action, T state)
        {
            PostCount++;
            action(state);
        }

        public Task PostAsync(Func<Task> action)
        {
            PostCount++;
            return action();
        }

        public Task PostAsync<TState>(Func<TState, Task> action, TState state)
        {
            PostCount++;
            return action(state);
        }
    }

    private sealed class PausedSaveSettings : ITrainingResourceSettings
    {
        private readonly ITrainingResourceSettings _inner;
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public PausedSaveSettings(ITrainingResourceSettings inner) => _inner = inner;
        public TrainingResourceOverrides Snapshot => _inner.Snapshot;
        public TrainingResourceOverrides SavedSnapshot => _inner.SavedSnapshot;
        public string? LoadError => _inner.LoadError;
        public bool IsSaving => _inner.IsSaving;
        public bool TryAcquirePreview(object owner) => _inner.TryAcquirePreview(owner);
        public void SetPreview(object owner, TrainingResourceOverrides value) => _inner.SetPreview(owner, value);
        public void ReleasePreview(object owner) => _inner.ReleasePreview(owner);
        public async Task SaveAsync(object owner)
        {
            await _release.Task;
            await _inner.SaveAsync(owner);
        }
        public void ReleaseSave() => _release.SetResult();
    }

    private static SettingsViewModel CreateShell(ITrainingResourceSettings service)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IThemeManager>(new ThemeManager());
        services.AddTransient<ThemeSettingsViewModel>();
        services.AddSingleton(service);
        services.AddTransient<TrainingResourceSettingsViewModel>();
        return new SettingsViewModel(services.BuildServiceProvider());
    }

    private static TrainingResourceSettingsViewModel Navigate(SettingsViewModel shell)
    {
        var category = SettingsConstants.Categories.Single(c => c.Key == SettingsConstants.Keys.TrainingWizard);
        // Tickers sits immediately above Notes (sa_implement Tickers settings category), so Training Wizard is now immediately above Tickers.
        var tickersIndex = SettingsConstants.Categories.ToList().FindIndex(c => c.Key == SettingsConstants.Keys.Tickers);
        Assert.Equal(tickersIndex - 1, SettingsConstants.Categories.ToList().IndexOf(category));
        shell.SelectedCategory = category;
        return Assert.IsType<TrainingResourceSettingsViewModel>(shell.CurrentPage);
    }
}

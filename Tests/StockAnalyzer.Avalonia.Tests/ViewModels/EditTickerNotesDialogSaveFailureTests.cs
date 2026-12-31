using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// M01 (T-AT-05): the editor's Save/Apply await the disk. A failed signal-bundle save keeps the dialog open and the edit, shows a localized
/// reason with a Retry action, and only a later committed save clears the dirty state.
/// </summary>
[Collection("MessengerSharedState")]
public sealed class EditTickerNotesDialogSaveFailureTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_editor_save_" + Guid.NewGuid().ToString("N"));
    private readonly string? _previous = UserStrategyMetadataRepository.SignalBundlesDirectory;

    public EditTickerNotesDialogSaveFailureTests()
    {
        Directory.CreateDirectory(_directory);
        UserStrategyMetadataRepository.SignalBundlesDirectory = _directory;
    }

    public void Dispose()
    {
        UserStrategyMetadataRepository.SignalBundlesDirectory = _previous;
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private (EditTickerNotesDialogViewModel Vm, string Path) Create()
    {
        string ticker = $"SIG{Guid.NewGuid():N}".ToUpperInvariant()[..10];
        var vm = new EditTickerNotesDialogViewModel(ticker);
        vm.BundledConditions.Add(new BundledSignalCondition("Edit", SignalTargetType.Long, new[] { new ScreenerIndicatorEntry() }));
        return (vm, Path.Combine(_directory, $"{ticker}.signals.json"));
    }

    [Fact]
    public async Task AFailedSave_KeepsTheDialogOpenAndTheEdit_ShowsRetry_AndARetryAfterTheCauseIsGoneClearsTheDirtyState()
    {
        var (vm, path) = Create();
        File.WriteAllBytes(path, Array.Empty<byte>());   // a damaged stored file refuses the overwrite
        bool? closed = null;
        int applied = 0;
        vm.CloseAction = result => closed = result;
        vm.OnApplyCallback = () => applied++;

        await vm.SaveCommand.ExecuteAsync(null).WaitAsync(Patience);

        Assert.Null(closed);
        Assert.Equal(0, applied);
        Assert.True(vm.IsBundlesSaveFailed);
        Assert.False(string.IsNullOrWhiteSpace(vm.BundlesSaveFailedText));
        Assert.True(vm.RetrySaveCommand.CanExecute(null));
        Assert.Equal("Edit", UserStrategyMetadataRepository.Instance.GetSignalBundles(vm.Symbol).Single().Name);

        File.Delete(path);
        await vm.RetrySaveCommand.ExecuteAsync(null).WaitAsync(Patience);

        Assert.False(vm.IsBundlesSaveFailed);
        Assert.Equal(string.Empty, vm.BundlesSaveFailedText);
        Assert.False(vm.RetrySaveCommand.CanExecute(null));
        Assert.Equal(1, applied);
        Assert.Contains("\"Edit\"", File.ReadAllText(path));
        Assert.Null(closed);   // Retry saves; OK closes
    }

    [Fact]
    public async Task ASuccessfulSave_ReturnsAfterTheFileIsPublished_AndClosesTheDialog()
    {
        var (vm, path) = Create();
        bool? closed = null;
        vm.CloseAction = result => closed = result;

        await vm.SaveCommand.ExecuteAsync(null).WaitAsync(Patience);

        Assert.True(closed);
        Assert.False(vm.IsBundlesSaveFailed);
        Assert.Contains("\"Edit\"", File.ReadAllText(path));
    }

    [Fact]
    public async Task ApplyOnAFailedSave_DoesNotInvokeTheApplyCallback()
    {
        var (vm, path) = Create();
        File.WriteAllText(path, "{\"truncat");
        int applied = 0;
        vm.OnApplyCallback = () => applied++;

        await vm.ApplyCommand.ExecuteAsync(null).WaitAsync(Patience);

        Assert.Equal(0, applied);
        Assert.True(vm.IsBundlesSaveFailed);
        Assert.Equal("{\"truncat", File.ReadAllText(path));
    }
}

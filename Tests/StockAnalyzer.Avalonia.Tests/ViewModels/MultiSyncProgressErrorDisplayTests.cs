using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class MultiSyncProgressErrorDisplayTests
{
    [Fact]
    public void MultiSyncProgressViewModel_SurfacesSelectedAndLatestErrorDetail()
    {
        var tickerListVm = CreateTickerListViewModel(new Mock<IPythonService>().Object, new Mock<IDialogService>().Object);
        var vm = new MultiSyncProgressViewModel(tickerListVm);

        Assert.False(vm.HasErrorDetail);
        Assert.Null(vm.DisplayedErrorDetail);

        var m1 = new SyncItemModel("AAPL", "D1");
        var ivm1 = new SyncItemViewModel(m1);
        vm.AddItem(ivm1);

        var m2 = new SyncItemModel("^GSPC", "D1");
        var ivm2 = new SyncItemViewModel(m2);
        vm.AddItem(ivm2);

        m1.MarkError("First failure detail");
        ivm1.UpdateFromModel();
        Assert.True(vm.HasErrorDetail);
        Assert.Equal("First failure detail", vm.DisplayedErrorDetail);
        Assert.True(ivm1.HasError);

        m2.MarkError("Second failure detail");
        ivm2.UpdateFromModel();
        Assert.Equal("Second failure detail", vm.DisplayedErrorDetail);

        vm.SelectedItem = ivm1;
        Assert.Equal("First failure detail", vm.DisplayedErrorDetail);

        ivm1.MarkWaiting();
        Assert.False(ivm1.HasError);
        Assert.Null(ivm1.ErrorTooltip);
        Assert.Equal("Second failure detail", vm.DisplayedErrorDetail);

        m2.MarkComplete();
        ivm2.UpdateFromModel();
        Assert.False(vm.HasErrorDetail);
        Assert.Null(vm.DisplayedErrorDetail);
    }

    [Fact]
    public async Task TickerSyncService_PreflightFails_ShowsGuidanceWithoutOpeningSyncProgress()
    {
        var status = new PythonSyncEnvironmentStatus(
            PythonSyncEnvironmentState.MissingRequiredPackages,
            null,
            null,
            new[] { "yfinance", "polars", "pyarrow" },
            "Missing required Python packages (yfinance, polars, pyarrow).");

        var python = new Mock<IPythonService>();
        python.Setup(p => p.CheckUpdatePipelineEnvironmentAsync(It.IsAny<CancellationToken>())).ReturnsAsync(status);

        var dialog = new Mock<IDialogService>();
        bool? registeredFlagSeen = null;
        dialog.Setup(d => d.ShowPythonSyncGuidanceAsync(status, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Callback<PythonSyncEnvironmentStatus, bool, CancellationToken>((_, reg, _) => registeredFlagSeen = reg)
            .Returns(Task.CompletedTask);

        var service = new TickerSyncService(python.Object, dialog.Object, new SynchronousDispatcherService());

        await service.SyncSingleTickerAsync("AAPL");

        dialog.Verify(d => d.ShowPythonSyncGuidanceAsync(status, false, It.IsAny<CancellationToken>()), Times.Once);
        dialog.Verify(d => d.CreateMultiSyncProgressSession(), Times.Never);
        Assert.False(registeredFlagSeen);
    }

    [Fact]
    public async Task TickerSyncService_PreflightCanceled_RethrowsWithoutShowingGuidance()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var python = new Mock<IPythonService>();
        var dialog = new Mock<IDialogService>();
        var service = new TickerSyncService(python.Object, dialog.Object, new SynchronousDispatcherService());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.SyncSingleTickerAsync("AAPL", null, cts.Token));

        dialog.Verify(d => d.ShowPythonSyncGuidanceAsync(It.IsAny<PythonSyncEnvironmentStatus>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        dialog.Verify(d => d.CreateMultiSyncProgressSession(), Times.Never);
    }

    [Fact]
    public async Task SyncPreflightHelper_AddTickerContext_PassesTickerAlreadyRegisteredTrue()
    {
        var status = new PythonSyncEnvironmentStatus(
            PythonSyncEnvironmentState.ConfiguredPythonPathInvalid,
            null,
            "/bad/python3",
            Array.Empty<string>(),
            "Configured Python:PythonPath '/bad/python3' is invalid.");

        var python = new Mock<IPythonService>();
        python.Setup(p => p.CheckUpdatePipelineEnvironmentAsync(It.IsAny<CancellationToken>())).ReturnsAsync(status);

        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.ShowPythonSyncGuidanceAsync(status, true, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        bool ready = await SyncPreflightHelper.EnsureSyncEnvironmentOrGuideAsync(
            python.Object,
            dialog.Object,
            tickerAlreadyRegistered: true);

        Assert.False(ready);
        dialog.Verify(d => d.ShowPythonSyncGuidanceAsync(status, true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PythonSyncGuidanceViewModel_CopyCommands_UsesClipboardAndSetsFeedback()
    {
        var status = new PythonSyncEnvironmentStatus(
            PythonSyncEnvironmentState.MissingRequiredPackages,
            null,
            null,
            new[] { "yfinance" },
            "Missing yfinance");
        var clipboard = new Mock<IClipboardService>();
        var vm = new PythonSyncGuidanceViewModel(status, tickerAlreadyRegistered: true, clipboard.Object, isWindows: false);

        Assert.True(vm.IsTickerAlreadyRegistered);
        Assert.False(vm.HasCopyFeedback);
        Assert.Equal(PythonSyncGuidanceViewModel.DefaultVenvSetupCommands, vm.SetupCommandsText);
        Assert.Equal(PythonSyncGuidanceViewModel.DefaultAppSettingsSnippet, vm.AppSettingsSnippetText);

        await vm.CopyCommandsCommand.ExecuteAsync(null);

        clipboard.Verify(c => c.SetTextAsync(PythonSyncGuidanceViewModel.DefaultVenvSetupCommands), Times.Once);
        Assert.True(vm.HasCopyFeedback);
    }

    [Fact]
    public void PythonSyncGuidanceViewModel_WindowsFlag_ShowsPowerShellAndNullPythonPathGuidance()
    {
        var status = new PythonSyncEnvironmentStatus(
            PythonSyncEnvironmentState.ConfiguredPythonPathInvalid,
            null,
            @"C:\bad\python.exe",
            Array.Empty<string>(),
            "Invalid path");

        var vm = new PythonSyncGuidanceViewModel(status, isWindows: true);

        Assert.Equal(PythonSyncGuidanceViewModel.WindowsVenvSetupCommands, vm.SetupCommandsText);
        Assert.Equal(PythonSyncGuidanceViewModel.WindowsAppSettingsSnippet, vm.AppSettingsSnippetText);
    }

    [Fact]
    public void SyncItemViewModel_UpdateFromModel_UpdatesErrorMessageBeforeStatusNotificationFires()
    {
        var model = new SyncItemModel("AAPL", "D1");
        var ivm = new SyncItemViewModel(model);
        string? observedErrorOnStatusChanged = null;

        ivm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SyncItemViewModel.Status) && ivm.Status == SyncStatus.Error)
            {
                observedErrorOnStatusChanged = ivm.ErrorMessage;
            }
        };

        model.MarkError("Boom");
        ivm.UpdateFromModel();

        Assert.Equal("Boom", observedErrorOnStatusChanged);
        Assert.True(ivm.HasError);
    }

    private static TickerListViewModel CreateTickerListViewModel(IPythonService python, IDialogService dialog)
    {
        var watchlist = new Mock<IWatchlistManager>();
        watchlist.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var provider = new Mock<IMarketDataProvider>();

        return new TickerListViewModel(
            marketDataProvider: provider.Object,
            pythonService: python,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: watchlist.Object,
            portfolioManager: null!,
            dialogService: dialog,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);
    }
}

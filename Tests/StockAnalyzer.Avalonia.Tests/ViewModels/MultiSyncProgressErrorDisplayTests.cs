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

    [Theory]
    [InlineData("en", "2022-05-17 | LowAboveClose | 1 | 9531-T", "2003-03-27 | HighBelowOpen | 5 | 4838-T", "2009-07-31 | symbol reasons: HighBelowClose, LowAboveClose | 4 | 4307-T", "unknown date | LowAboveClose | 1 | 9531-T")]
    [InlineData("ja", "2022-05-17 | LowAboveClose | 1 | 9531-T", "2003-03-27 | HighBelowOpen | 5 | 4838-T", "2009-07-31 | 銘柄全体: HighBelowClose, LowAboveClose | 4 | 4307-T", "日付不明 | LowAboveClose | 1 | 9531-T")]
    public void SyncItemViewModel_ConfirmedQuarantine_FormatsLocalizedSummaryAndPreservesDetailPanel(
        string locale,
        string expected9531,
        string expected4838,
        string expected4307,
        string expectedUnknownDate)
    {
        string previousLocale = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.Initialize(locale);

            var tickerListVm = CreateTickerListViewModel(new Mock<IPythonService>().Object, new Mock<IDialogService>().Object);
            var progressVm = new MultiSyncProgressViewModel(tickerListVm);

            var entry9531 = new OhlcQuarantineEntry("9531-T", 1, 1, 1, 0, "2022-05-17", new[] { "LowAboveClose" }, DateTimeOffset.UnixEpoch);
            var entry4838 = new OhlcQuarantineEntry("4838-T", 1, 1, 5, 0, "2003-03-27", new[] { "HighBelowOpen" }, DateTimeOffset.UnixEpoch);
            var entry4307 = new OhlcQuarantineEntry("4307-T", 1, 1, 4, 0, "2009-07-31", new[] { "HighBelowClose", "LowAboveClose" }, DateTimeOffset.UnixEpoch);
            var entryUnknown = new OhlcQuarantineEntry("9531-T", 1, 1, 1, 0, null, new[] { "LowAboveClose" }, DateTimeOffset.UnixEpoch);

            const string full9531Message =
                "Weekly and monthly file generation failed for 1 ticker(s) (9531-T). The daily data were updated. " +
                "QuarantinedInvalidOhlc: Symbol '9531-T' is quarantined due to invalid stored OHLCV bars " +
                "(invalid=1, nonMonotonic=0, first=2022-05-17, reasons=[LowAboveClose]). Re-fetch or replace the daily data before evaluating.";

            var m9531 = new SyncItemModel("9531-T", "D1");
            var ivm9531 = new SyncItemViewModel(m9531);
            progressVm.AddItem(ivm9531);
            m9531.MarkError(full9531Message, entry9531);
            ivm9531.UpdateFromModel();

            Assert.Equal(expected9531, ivm9531.ErrorSummary);
            Assert.Equal(expected9531, ivm9531.ProgressText);
            Assert.Equal(full9531Message, ivm9531.ErrorMessage);
            Assert.Equal(full9531Message, progressVm.DisplayedErrorDetail);

            var m4838 = new SyncItemModel("4838-T", "D1");
            var ivm4838 = new SyncItemViewModel(m4838);
            progressVm.AddItem(ivm4838);
            m4838.MarkError("4838 failure", entry4838);
            ivm4838.UpdateFromModel();
            Assert.Equal(expected4838, ivm4838.ProgressText);

            var m4307 = new SyncItemModel("4307-T", "D1");
            var ivm4307 = new SyncItemViewModel(m4307);
            progressVm.AddItem(ivm4307);
            m4307.MarkError("4307 failure", entry4307);
            ivm4307.UpdateFromModel();
            Assert.Equal(expected4307, ivm4307.ProgressText);
            // Concurrent item 9531-T retains its own summary and detail when selected.
            progressVm.SelectedItem = ivm9531;
            Assert.Equal(expected9531, ivm9531.ProgressText);
            Assert.Equal(full9531Message, progressVm.DisplayedErrorDetail);

            var mUnknown = new SyncItemModel("9531-T", "D1");
            var ivmUnknown = new SyncItemViewModel(mUnknown);
            mUnknown.MarkError("Unknown date failure", entryUnknown);
            ivmUnknown.UpdateFromModel();
            Assert.Equal(expectedUnknownDate, ivmUnknown.ProgressText);

            // Live locale switch updates active quarantine summary without mutating ErrorMessage.
            if (locale == "en")
            {
                LocalizationManager.Instance.Initialize("ja");
                Assert.Equal("2009-07-31 | 銘柄全体: HighBelowClose, LowAboveClose | 4 | 4307-T", ivm4307.ProgressText);
                Assert.Equal("日付不明 | LowAboveClose | 1 | 9531-T", ivmUnknown.ProgressText);
            }

            // Plain error & retry reset clear structured summary cleanly.
            m9531.MarkError("Plain network failure");
            ivm9531.UpdateFromModel();
            Assert.Equal("Plain network failure", ivm9531.ProgressText);
            Assert.Null(m9531.QuarantinedEntry);

            ivm4307.MarkWaiting();
            Assert.Equal("Waiting", ivm4307.ProgressText);
            Assert.Null(ivm4307.ErrorSummary);
            Assert.Null(m4307.QuarantinedEntry);
        }
        finally
        {
            LocalizationManager.Instance.Initialize(string.IsNullOrWhiteSpace(previousLocale) ? "en" : previousLocale);
        }
    }

    [Fact]
    public void SyncItemViewModel_LocaleChanged_MarshalsSummaryUpdateToDispatcherWhenOffUiThread()
    {
        string previousLocale = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.Initialize("en");
            var dispatcher = new Mock<IDispatcherService>();
            dispatcher.Setup(d => d.CheckAccess()).Returns(false);
            Action? queued = null;
            dispatcher.Setup(d => d.Post(It.IsAny<Action<SyncItemViewModel>>(), It.IsAny<SyncItemViewModel>()))
                .Callback<Action<SyncItemViewModel>, SyncItemViewModel>((action, state) => queued = () => action(state));

            var entry = new OhlcQuarantineEntry("9531-T", 1, 1, 1, 0, null, new[] { "LowAboveClose" }, DateTimeOffset.UnixEpoch);
            var model = new SyncItemModel("9531-T", "D1");
            model.MarkError("Failure", entry);
            var ivm = new SyncItemViewModel(model, dispatcher.Object);

            Assert.Equal("unknown date | LowAboveClose | 1 | 9531-T", ivm.ProgressText);

            LocalizationManager.Instance.Initialize("ja");
            Assert.Equal("unknown date | LowAboveClose | 1 | 9531-T", ivm.ProgressText);
            Assert.NotNull(queued);

            queued!();
            Assert.Equal("日付不明 | LowAboveClose | 1 | 9531-T", ivm.ProgressText);
        }
        finally
        {
            LocalizationManager.Instance.Initialize(string.IsNullOrWhiteSpace(previousLocale) ? "en" : previousLocale);
        }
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

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("MessengerSharedState")]
public sealed class HistoryCorrectionInspectionViewModelTests
{
    private static HistorySourceRow ValidRow(int ordinal, DateOnly day, decimal close = 102m)
    {
        var ts = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        return new HistorySourceRow(
            ordinal,
            day,
            ts,
            false,
            new HistoryPriceCell(HistoryCellState.Valid, close - 1m),
            new HistoryPriceCell(HistoryCellState.Valid, close + 2m),
            new HistoryPriceCell(HistoryCellState.Valid, close - 2m),
            new HistoryPriceCell(HistoryCellState.Valid, close),
            new HistoryVolumeCell(HistoryCellState.Valid, 1000L),
            IsInvalid: false,
            IsNonMonotonic: false,
            IsAmbiguousDay: false,
            ReasonCodes: Array.Empty<string>());
    }

    private static HistorySourceSnapshot BuildSnapshot(string symbol, params HistorySourceRow[] rows)
    {
        int invalid = rows.Count(r => r.IsInvalid);
        int nonMono = rows.Count(r => r.IsNonMonotonic);
        int ambig = rows.Count(r => r.IsAmbiguousDay);
        int abnormal = rows.Count(r => r.IsAbnormal);
        return new HistorySourceSnapshot(
            "root",
            symbol,
            $"Daily/{symbol}.parquet",
            128,
            100,
            "sha256",
            "schema",
            1,
            ["date", "open", "high", "low", "close", "volume"],
            rows,
            invalid,
            nonMono,
            ambig,
            ambig > 0 ? 1 : 0,
            abnormal,
            Array.Empty<string>());
    }

    private static IMarketDataProvider CreateProvider(IReadOnlyList<CandleData>? candles = null, bool throwOnLoad = false)
    {
        var mock = new Mock<IMarketDataProvider>();
        if (throwOnLoad)
        {
            mock.Setup(p => p.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<TimeFrame>()))
                .ThrowsAsync(new InvalidOperationException("legacy conversion failed"));
        }
        else
        {
            mock.Setup(p => p.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<TimeFrame>()))
                .ReturnsAsync(candles ?? Array.Empty<CandleData>());
        }
        mock.Setup(p => p.GetMetadataAsync(It.IsAny<string>())).Returns(ValueTask.FromResult(TickerMetadata.Unknown));
        mock.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(Array.Empty<string>());
        mock.Setup(p => p.DeleteTickerDataFromDateAsync(It.IsAny<string>(), It.IsAny<DateTime>())).ReturnsAsync(1);
        return mock.Object;
    }

    [Fact]
    public async Task FilterToggle_UnionOnce_ClearsHiddenSelection_PerformsNoExtraReads_AndKeepsSignalsUnfiltered()
    {
        var day1 = new DateOnly(2024, 1, 2);
        var day2 = new DateOnly(2024, 1, 3);
        var day3 = new DateOnly(2024, 1, 4);

        var rowValid = ValidRow(0, day1, 100m);
        var rowInvalidAndNonMono = new HistorySourceRow(
            1, day2, day2.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), false,
            new HistoryPriceCell(HistoryCellState.Valid, 10m),
            new HistoryPriceCell(HistoryCellState.Valid, 9m),
            new HistoryPriceCell(HistoryCellState.Valid, 8m),
            new HistoryPriceCell(HistoryCellState.Valid, 11m),
            new HistoryVolumeCell(HistoryCellState.Valid, 100L),
            IsInvalid: true,
            IsNonMonotonic: true,
            IsAmbiguousDay: false,
            ReasonCodes: new[] { "NonMonotonicTimestamp", "HighBelowOpen", "HighBelowClose" });
        var rowValidNewest = ValidRow(2, day3, 105m);

        var snapshot = BuildSnapshot("AAPL", rowValid, rowInvalidAndNonMono, rowValidNewest);
        int readCalls = 0;
        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("AAPL", It.IsAny<CancellationToken>()))
            .Callback(() => readCalls++)
            .ReturnsAsync(HistorySourceLoadResult.Loaded(snapshot));

        var evaluator = new Mock<ISignalBundleEvaluator>();
        evaluator.Setup(e => e.EvaluateAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<IScreeningCondition>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<SignalOutcome>());

        var candles = new[]
        {
            new CandleData(day1.ToDateTime(TimeOnly.MinValue), 99m, 102m, 98m, 100m, 1000L),
            new CandleData(day2.ToDateTime(TimeOnly.MinValue), 10m, 9m, 8m, 11m, 100L),
            new CandleData(day3.ToDateTime(TimeOnly.MinValue), 104m, 107m, 103m, 105m, 1000L),
        };

        var vm = new EditTickerNotesDialogViewModel(
            "AAPL",
            marketDataProvider: CreateProvider(candles),
            signalEvaluator: evaluator.Object,
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService());

        try
        {
            await vm.PendingHistoryLoad;
            Assert.False(vm.IsAbnormalBarsFilterEnabled);
            Assert.Equal(3, vm.RawHistoryRows.Count);
            Assert.Equal(day3, vm.RawHistoryRows[0].Day);
            Assert.Equal(day1, vm.RawHistoryRows[2].Day);
            Assert.Equal(1, readCalls);

            // Select valid row (day3) then toggle filter ON: valid row is hidden, selection must clear.
            vm.SelectedRawHistoryRow = vm.RawHistoryRows[0];
            Assert.NotNull(vm.SelectedHistoryRow);

            vm.IsAbnormalBarsFilterEnabled = true;
            Assert.Single(vm.RawHistoryRows);
            Assert.Equal(day2, vm.RawHistoryRows[0].Day);
            Assert.Null(vm.SelectedRawHistoryRow);
            Assert.Null(vm.SelectedHistoryRow);
            Assert.False(vm.DeleteHistoryFromSelectedCommand.CanExecute(null));

            // Select abnormal row while filtered: Delete stays disabled while filtered.
            vm.SelectedRawHistoryRow = vm.RawHistoryRows[0];
            Assert.False(vm.DeleteHistoryFromSelectedCommand.CanExecute(null));

            // Repeated toggle OFF -> ON -> OFF makes zero extra I/O reads and keeps HistoryRows unfiltered.
            vm.IsAbnormalBarsFilterEnabled = false;
            vm.IsAbnormalBarsFilterEnabled = true;
            vm.IsAbnormalBarsFilterEnabled = false;
            Assert.Equal(1, readCalls);
            Assert.Equal(3, vm.HistoryRows.Count);
            Assert.Equal(3, vm.RawHistoryRows.Count);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task OverlayStates_DistinguishNoData_ZeroAbnormalMatches_ReadError_Blocked_AndUnavailable()
    {
        LocalizationManager.Instance.Initialize("en");

        var validSnap = BuildSnapshot("VALID", ValidRow(0, new DateOnly(2024, 1, 2)));
        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("VALID", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(validSnap));
        reader.Setup(r => r.LoadDailySnapshotAsync("NODATA", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.NoData());
        reader.Setup(r => r.LoadDailySnapshotAsync("ERR", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Error("MalformedColumns"));
        reader.Setup(r => r.LoadDailySnapshotAsync("BLK", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Blocked("Reparse point"));

        var vm = new EditTickerNotesDialogViewModel(
            "VALID",
            marketDataProvider: CreateProvider(),
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService());

        try
        {
            await vm.PendingHistoryLoad;
            Assert.False(vm.IsHistoryOverlayVisible);

            vm.IsAbnormalBarsFilterEnabled = true;
            await Task.Yield();
            Assert.True(vm.IsHistoryOverlayVisible);
            string zeroMatchText = vm.HistoryStatusMessage;
            Assert.Equal(LocalizationManager.Instance["History_NoAbnormalMatchesMessage"], zeroMatchText);

            vm.Symbol = "NODATA";
            await vm.PendingHistoryLoad;
            Assert.False(vm.IsAbnormalBarsFilterEnabled); // Symbol change resets filter OFF
            Assert.True(vm.IsHistoryOverlayVisible);
            Assert.Equal(LocalizationManager.Instance["History_NoDataMessage"], vm.HistoryStatusMessage);
            Assert.NotEqual(zeroMatchText, vm.HistoryStatusMessage);

            vm.Symbol = "ERR";
            await vm.PendingHistoryLoad;
            Assert.True(vm.IsHistoryOverlayVisible);
            Assert.Equal(LocalizationManager.Instance["History_ReadErrorMessage"], vm.HistoryStatusMessage);

            vm.Symbol = "BLK";
            await vm.PendingHistoryLoad;
            Assert.True(vm.IsHistoryOverlayVisible);
            Assert.Equal(LocalizationManager.Instance["History_BlockedMessage"], vm.HistoryStatusMessage);
        }
        finally
        {
            vm.Dispose();
        }

        // Null reader => Unavailable.
        var unavailableVm = new EditTickerNotesDialogViewModel("AAPL");
        try
        {
            await unavailableVm.PendingHistoryLoad;
            Assert.True(unavailableVm.IsHistoryOverlayVisible);
            Assert.Equal(LocalizationManager.Instance["History_UnavailableMessage"], unavailableVm.HistoryStatusMessage);
        }
        finally
        {
            unavailableVm.Dispose();
        }
    }

    [Fact]
    public async Task NullCloseRow_RemainsVisibleWhenLegacyProviderThrows_AndBlocksDeleteDueToMismatch()
    {
        var day1 = new DateOnly(2024, 1, 2);
        var nullClose = new HistorySourceRow(
            0, day1, day1.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), false,
            new HistoryPriceCell(HistoryCellState.Valid, 100m),
            new HistoryPriceCell(HistoryCellState.Valid, 105m),
            new HistoryPriceCell(HistoryCellState.Valid, 95m),
            new HistoryPriceCell(HistoryCellState.Missing, null),
            new HistoryVolumeCell(HistoryCellState.Valid, 1000L),
            IsInvalid: true,
            IsNonMonotonic: false,
            IsAmbiguousDay: false,
            ReasonCodes: new[] { "NonFiniteOrMissing" });

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("BROKEN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(BuildSnapshot("BROKEN", nullClose)));

        var vm = new EditTickerNotesDialogViewModel(
            "BROKEN",
            marketDataProvider: CreateProvider(throwOnLoad: true),
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService());

        try
        {
            await vm.PendingHistoryLoad;
            Assert.Single(vm.RawHistoryRows);
            Assert.Equal(HistorySourceLoadStatus.Loaded, vm.HistoryLoadStatus);
            vm.SelectedRawHistoryRow = vm.RawHistoryRows[0];
            Assert.False(vm.DeleteHistoryFromSelectedCommand.CanExecute(null));
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task DeleteBlockedForAmbiguousIdentity_AndAllowedWhenUnfilteredUnambiguousWithInclusiveCount()
    {
        var day1 = new DateOnly(2024, 1, 2);
        var day2 = new DateOnly(2024, 1, 3);

        var dup1 = ValidRow(0, day1) with { IsAmbiguousDay = true, ReasonCodes = new[] { "DuplicateCalendarDay" } };
        var dup2 = ValidRow(1, day1) with { IsAmbiguousDay = true, IsNonMonotonic = true, ReasonCodes = new[] { "NonMonotonicTimestamp", "DuplicateCalendarDay" } };
        var ambigSnap = BuildSnapshot("AMBIG", dup1, dup2);

        var cleanSnap = BuildSnapshot("CLEAN", ValidRow(0, day1), ValidRow(1, day2));
        var cleanCandles = new[]
        {
            new CandleData(day1.ToDateTime(TimeOnly.MinValue), 101m, 104m, 100m, 102m, 1000L),
            new CandleData(day2.ToDateTime(TimeOnly.MinValue), 101m, 104m, 100m, 102m, 1000L),
        };

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("AMBIG", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(ambigSnap));
        reader.Setup(r => r.LoadDailySnapshotAsync("CLEAN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(cleanSnap));

        var dialog = new FakeDialogService { ConfirmationResult = true };
        var provider = new Mock<IMarketDataProvider>();
        provider.Setup(p => p.GetTickersDataAsync("AMBIG", TimeFrame.D1)).ReturnsAsync(Array.Empty<CandleData>());
        provider.Setup(p => p.GetTickersDataAsync("CLEAN", TimeFrame.D1)).ReturnsAsync(cleanCandles);
        provider.Setup(p => p.GetMetadataAsync(It.IsAny<string>())).Returns(ValueTask.FromResult(TickerMetadata.Unknown));
        provider.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(Array.Empty<string>());
        provider.Setup(p => p.DeleteTickerDataFromDateAsync("CLEAN", It.IsAny<DateTime>())).ReturnsAsync(2);

        var vm = new EditTickerNotesDialogViewModel(
            "AMBIG",
            marketDataProvider: provider.Object,
            dialogService: dialog,
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService());

        try
        {
            await vm.PendingHistoryLoad;
            Assert.True(vm.HasAmbiguousHistoryIdentity);
            Assert.Equal(2, vm.HistoryAmbiguousDayRowCount);
            vm.SelectedRawHistoryRow = vm.RawHistoryRows[0];
            Assert.False(vm.DeleteHistoryFromSelectedCommand.CanExecute(null));

            vm.Symbol = "CLEAN";
            await vm.PendingHistoryLoad;
            Assert.False(vm.HasAmbiguousHistoryIdentity);
            vm.SelectedRawHistoryRow = vm.RawHistoryRows[1]; // day1 (oldest) -> inclusive count = 2
            Assert.True(vm.DeleteHistoryFromSelectedCommand.CanExecute(null));

            await vm.DeleteHistoryFromSelectedCommand.ExecuteAsync(null);
            Assert.Equal(1, dialog.ConfirmationCallCount);
            Assert.Contains("2", dialog.LastConfirmationMessage);
            provider.Verify(p => p.DeleteTickerDataFromDateAsync("CLEAN", It.IsAny<DateTime>()), Times.Once);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task UserOwnedAndReservedSync_DisabledAtCommandAndUiBoundaries_AndSameSymbolReloadRetainsFilter()
    {
        var day1 = new DateOnly(2024, 1, 2);
        var badRow = new HistorySourceRow(
            0, day1, day1.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), false,
            new HistoryPriceCell(HistoryCellState.Valid, 10m),
            new HistoryPriceCell(HistoryCellState.Valid, 9m),
            new HistoryPriceCell(HistoryCellState.Valid, 8m),
            new HistoryPriceCell(HistoryCellState.Valid, 11m),
            new HistoryVolumeCell(HistoryCellState.Valid, 100L),
            IsInvalid: true, IsNonMonotonic: false, IsAmbiguousDay: false, ReasonCodes: new[] { "HighBelowOpen" });

        var registry = new Mock<IUserSeriesRegistryReader>();
        registry.Setup(r => r.GetEntriesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new UserSeriesRegistryEntry("USR-MYDATA", DateTime.UtcNow, DateTime.UtcNow, 1, new DateOnly(2024, 1, 2), new DateOnly(2024, 1, 2))
            });
        registry.Setup(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { "USR-MYDATA" });
        var guard = new UserSeriesGuard(registry.Object);

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("USR-MYDATA", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(BuildSnapshot("USR-MYDATA", badRow)));
        reader.Setup(r => r.LoadDailySnapshotAsync("USR-ORPHAN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.NoData());
        reader.Setup(r => r.LoadDailySnapshotAsync("MSFT", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(BuildSnapshot("MSFT", badRow)));

        var syncService = new Mock<ITickerSyncService>();
        Func<Task>? capturedCallback = null;
        syncService.Setup(s => s.SyncSingleTickerAsync("MSFT", It.IsAny<Func<Task>?>()))
            .Callback<string, Func<Task>?>((_, cb) => capturedCallback = cb)
            .Returns(Task.CompletedTask);

        var vm = new EditTickerNotesDialogViewModel(
            "USR-MYDATA",
            marketDataProvider: CreateProvider(),
            tickerSyncService: syncService.Object,
            userSeriesGuard: guard,
            userSeriesRegistryReader: registry.Object,
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService());

        try
        {
            await vm.PendingHistoryLoad;
            Assert.Equal(HistoryOwnershipClass.UserOwned, vm.HistoryOwnership);
            Assert.False(vm.SyncHistoryCommand.CanExecute(null));
            Assert.False(vm.IsDeleteButtonEnabled);

            vm.Symbol = "USR-ORPHAN";
            await vm.PendingHistoryLoad;
            Assert.Equal(HistoryOwnershipClass.Blocked, vm.HistoryOwnership);
            Assert.False(vm.SyncHistoryCommand.CanExecute(null));
            Assert.False(vm.IsDeleteButtonEnabled);

            vm.Symbol = "MSFT";
            await vm.PendingHistoryLoad;
            Assert.Equal(HistoryOwnershipClass.Vendor, vm.HistoryOwnership);
            Assert.True(vm.SyncHistoryCommand.CanExecute(null));
            Assert.True(vm.IsDeleteButtonEnabled);

            vm.IsAbnormalBarsFilterEnabled = true;
            await vm.SyncHistoryCommand.ExecuteAsync(null);
            Assert.NotNull(capturedCallback);

            // Same-symbol reload via callback retains filter ON.
            await capturedCallback!.Invoke();
            Assert.True(vm.IsAbnormalBarsFilterEnabled);

            // Callback after Dispose must be ignored without throwing or broadcasting.
            vm.Dispose();
            await capturedCallback.Invoke();
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task StaleSymbolLoadCompletion_IsDiscarded_AndDisposeCancelsActiveLoad()
    {
        var firstTcs = new TaskCompletionSource<HistorySourceLoadResult>();
        var firstStarted = new TaskCompletionSource();
        var cancelObserved = new TaskCompletionSource();

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("SLOW", It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken ct) =>
            {
                ct.Register(() => cancelObserved.TrySetResult());
                firstStarted.TrySetResult();
                return firstTcs.Task;
            });
        reader.Setup(r => r.LoadDailySnapshotAsync("FAST", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(BuildSnapshot("FAST", ValidRow(0, new DateOnly(2024, 1, 5)))));

        var vm = new EditTickerNotesDialogViewModel(
            "SLOW",
            marketDataProvider: CreateProvider(),
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService());

        await firstStarted.Task;
        vm.Symbol = "FAST";
        await vm.PendingHistoryLoad;
        Assert.Single(vm.RawHistoryRows);
        Assert.Equal("FAST", vm.CurrentRawSnapshot!.CanonicalSymbol);

        // Even if the slow task completes late, it must be discarded.
        firstTcs.TrySetResult(HistorySourceLoadResult.Loaded(BuildSnapshot("SLOW", ValidRow(0, new DateOnly(2020, 1, 1)))));
        await Task.Yield();
        Assert.Equal("FAST", vm.CurrentRawSnapshot!.CanonicalSymbol);
        Assert.True(cancelObserved.Task.IsCompleted);

        vm.Dispose();
    }

    [Fact]
    public async Task RegenerateHistory_EnforcesConfirmationInFlightExclusivityFilterIndependenceAndSingleRefresh()
    {
        var row1 = ValidRow(0, new DateOnly(2024, 12, 30), 100m);
        var row2 = ValidRow(1, new DateOnly(2025, 1, 3), 105m);
        var snap = BuildSnapshot("7203-T", row1, row2);

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("7203-T", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(snap));

        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(false);

        var regenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var regenGate = new TaskCompletionSource<HistoryRegenerationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var regenService = new Mock<IHistoryTimeFrameRegenerationService>();
        regenService.Setup(r => r.HasSupportedWriteAuthority()).Returns(true);
        regenService.Setup(r => r.RegenerateAsync("7203-T", snap.Sha256Digest, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                regenStarted.TrySetResult();
                return regenGate.Task;
            });

        var refreshedSymbols = new List<string>();
        var token = new object();
        WeakReferenceMessenger.Default.Register<TickerDataRefreshedMessage>(token, (_, m) => refreshedSymbols.Add(m.Value));

        var vm = new EditTickerNotesDialogViewModel(
            "7203-T",
            marketDataProvider: CreateProvider(new[] { new CandleData(new DateTime(2024, 12, 30), 99m, 102m, 98m, 100m, 1000L), new CandleData(new DateTime(2025, 1, 3), 104m, 107m, 103m, 105m, 1000L) }),
            dialogService: dialog.Object,
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService(),
            historyRegenerationService: regenService.Object);

        try
        {
            await vm.PendingHistoryLoad;

            // Abnormal-only filter ON (0 displayed rows) and null selection never disable Regenerate.
            vm.IsAbnormalBarsFilterEnabled = true;
            Assert.Empty(vm.RawHistoryRows);
            Assert.Null(vm.SelectedRawHistoryRow);
            Assert.True(vm.RegenerateHistoryCommand.CanExecute(null));

            // 1. Cancel confirmation -> no service call, no notification.
            await vm.RegenerateHistoryCommand.ExecuteAsync(null);
            regenService.Verify(r => r.RegenerateAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.Empty(refreshedSymbols);

            // 2. Confirm -> single in-flight execution blocks Sync, Delete, and duplicate Regenerate until finished.
            dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(true);

            Task execTask = vm.RegenerateHistoryCommand.ExecuteAsync(null);
            await regenStarted.Task;

            Assert.True(vm.IsHistoryRegenerating);
            Assert.False(vm.RegenerateHistoryCommand.CanExecute(null));
            Assert.False(vm.SyncHistoryCommand.CanExecute(null));
            Assert.False(vm.DeleteHistoryFromSelectedCommand.CanExecute(null));

            regenGate.SetResult(new HistoryRegenerationResult(true, HistoryRegenerationStatus.Succeeded, "7203-T", null, snap.Sha256Digest, 2L));
            await execTask;

            Assert.False(vm.IsHistoryRegenerating);
            Assert.True(vm.RegenerateHistoryCommand.CanExecute(null));
            Assert.Single(refreshedSymbols);
            Assert.Equal("7203-T", refreshedSymbols[0]);
            regenService.Verify(r => r.RegenerateAsync("7203-T", snap.Sha256Digest, It.IsAny<CancellationToken>()), Times.Once);

            // 3. Unsupported write authority disables Regenerate cleanly.
            regenService.Setup(r => r.HasSupportedWriteAuthority()).Returns(false);
            Assert.False(vm.RegenerateHistoryCommand.CanExecute(null));
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(token);
            vm.Dispose();
        }
    }

    [Fact]
    public async Task InlineHistoryEditAndInsert_SupportsDirectGridSaveAndRestore_WithoutModalOrAuthorityBlock()
    {
        var day1 = new DateOnly(2024, 1, 2);
        var row = ValidRow(0, day1, 100m);
        var snap = BuildSnapshot("7203-T", row);

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("7203-T", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(snap));

        bool hasBackup = false;
        var txService = new Mock<IHistoryCorrectionTransactionService>();
        txService.Setup(t => t.CanSaveLocallyOrManaged()).Returns(true);
        txService.Setup(t => t.HasUndoBackup("7203-T")).Returns(() => hasBackup);
        txService.Setup(t => t.SaveInlineEditsAsync("7203-T", It.IsAny<IReadOnlyList<HistoryInlineRowEdit>>(), It.IsAny<CancellationToken>()))
            .Callback(() => hasBackup = true)
            .ReturnsAsync(new HistoryCorrectionSaveResult(true, StorageBrokerErrorCode.None, null, null, null, "newsha"));
        txService.Setup(t => t.RestoreBackupAsync("7203-T", It.IsAny<CancellationToken>()))
            .Callback(() => hasBackup = false)
            .ReturnsAsync(new HistoryCorrectionSaveResult(true, StorageBrokerErrorCode.None, "Restored", null, null, "oldsha"));

        var refreshed = new List<string>();
        var msgToken = new object();
        WeakReferenceMessenger.Default.Register<TickerDataRefreshedMessage>(msgToken, (_, m) => refreshed.Add(m.Value));

        var vm = new EditTickerNotesDialogViewModel(
            "7203-T",
            marketDataProvider: CreateProvider(new[] { new CandleData(day1.ToDateTime(TimeOnly.MinValue), 99m, 102m, 98m, 100m, 1000L) }),
            dialogService: new Mock<IDialogService>().Object,
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService(),
            historyCorrectionTransactionService: txService.Object);

        try
        {
            await vm.PendingHistoryLoad;
            Assert.False(vm.HasUnsavedHistoryChanges);
            Assert.False(vm.SaveHistoryChangesCommand.CanExecute(null));
            Assert.False(vm.RestoreHistoryCommand.CanExecute(null));

            // 1. Direct cell edit marks row dirty; Restore while dirty discards unsaved edit cleanly without disk write.
            vm.RawHistoryRows[0].CloseInput = "125.5";
            Assert.True(vm.HasUnsavedHistoryChanges);
            Assert.True(vm.SaveHistoryChangesCommand.CanExecute(null));
            Assert.True(vm.RestoreHistoryCommand.CanExecute(null));

            await vm.RestoreHistoryCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnsavedHistoryChanges);
            txService.Verify(t => t.RestoreBackupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

            // 2. Enter Date + OHLCV in inline insert strip and click Save directly -> submits edit and enables backup Restore!
            vm.InsertDateText = "2024-01-03";
            vm.InsertOpenText = "101";
            vm.InsertHighText = "106";
            vm.InsertLowText = "100";
            vm.InsertCloseText = "105";
            vm.InsertVolumeText = "2000";
            Assert.True(vm.SaveHistoryChangesCommand.CanExecute(null));

            await vm.SaveHistoryChangesCommand.ExecuteAsync(null);
            txService.Verify(t => t.SaveInlineEditsAsync(
                "7203-T",
                It.Is<IReadOnlyList<HistoryInlineRowEdit>>(edits =>
                    edits.Count == 1
                    && edits[0].Day == new DateOnly(2024, 1, 3)
                    && edits[0].IsInsert
                    && edits[0].Close == 105m
                    && edits[0].Volume == 2000L),
                It.IsAny<CancellationToken>()), Times.Once);
            Assert.Single(refreshed);
            Assert.True(vm.HasSavedHistoryBackup);
            Assert.True(vm.RestoreHistoryCommand.CanExecute(null));

            // 3. Clicking Restore when clean restores pre-save backup!
            await vm.RestoreHistoryCommand.ExecuteAsync(null);
            txService.Verify(t => t.RestoreBackupAsync("7203-T", It.IsAny<CancellationToken>()), Times.Once);
            Assert.False(vm.HasSavedHistoryBackup);
            Assert.Equal(2, refreshed.Count);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(msgToken);
            vm.Dispose();
        }
    }

    [Fact]
    public async Task DeleteHistoryFromSelected_WorksForUnsavedUserInsertedRows_OnBothVendorAndUserOwnedSeries()
    {
        var day1 = new DateOnly(2024, 1, 2);
        var row = ValidRow(0, day1, 100m);
        var snap = BuildSnapshot("7203-T", row);

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("7203-T", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(snap));

        var provider = new Mock<IMarketDataProvider>();
        provider.Setup(p => p.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<TimeFrame>()))
            .ReturnsAsync(new[] { new CandleData(day1.ToDateTime(TimeOnly.MinValue), 99m, 102m, 98m, 100m, 1000L) });
        provider.Setup(p => p.GetMetadataAsync(It.IsAny<string>())).Returns(ValueTask.FromResult(TickerMetadata.Unknown));
        provider.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(Array.Empty<string>());

        var txService = new Mock<IHistoryCorrectionTransactionService>();
        txService.Setup(t => t.CanSaveLocallyOrManaged()).Returns(true);

        var vm = new EditTickerNotesDialogViewModel(
            "7203-T",
            marketDataProvider: provider.Object,
            dialogService: new Mock<IDialogService>().Object,
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService(),
            historyCorrectionTransactionService: txService.Object);

        try
        {
            await vm.PendingHistoryLoad;

            // Insert a newer date row via user Insert inputs and select it
            vm.InsertDateText = "2024-01-05";
            vm.InsertOpenText = "110";
            vm.InsertHighText = "115";
            vm.InsertLowText = "108";
            vm.InsertCloseText = "112";
            vm.InsertVolumeText = "500";
            vm.InsertHistoryRowCommand.Execute(null);

            var inserted = vm.RawHistoryRows.Single(r => r.IsInsertedRow);
            vm.SelectedRawHistoryRow = inserted;

            Assert.True(vm.IsDeleteButtonEnabled);
            Assert.True(vm.DeleteHistoryFromSelectedCommand.CanExecute(null));

            await vm.DeleteHistoryFromSelectedCommand.ExecuteAsync(null);

            Assert.DoesNotContain(vm.RawHistoryRows, r => r.IsInsertedRow);
            Assert.Single(vm.RawHistoryRows);
            Assert.False(vm.HasUnsavedHistoryChanges);
            provider.Verify(p => p.DeleteTickerDataFromDateAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);

            // Also verify deleting a user-inserted row works when HistoryOwnership is UserOwned
            vm.HistoryOwnership = HistoryOwnershipClass.UserOwned;
            vm.InsertDateText = "2024-01-06";
            vm.InsertOpenText = "120";
            vm.InsertHighText = "125";
            vm.InsertLowText = "118";
            vm.InsertCloseText = "122";
            vm.InsertHistoryRowCommand.Execute(null);

            var insertedUser = vm.RawHistoryRows.Single(r => r.IsInsertedRow);
            vm.SelectedRawHistoryRow = insertedUser;

            Assert.True(vm.IsDeleteButtonEnabled);
            Assert.True(vm.DeleteHistoryFromSelectedCommand.CanExecute(null));

            await vm.DeleteHistoryFromSelectedCommand.ExecuteAsync(null);
            Assert.DoesNotContain(vm.RawHistoryRows, r => r.IsInsertedRow);
            Assert.False(vm.IsDeleteButtonEnabled);
        }
        finally
        {
            vm.Dispose();
        }
    }
}

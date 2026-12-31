#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

[Collection("LocalizationSharedState")]
public sealed class HistoryCorrectionDialogViewTests
{
    private static T ById<T>(Window window, string automationId) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == automationId);

    [AvaloniaTheory]
    [InlineData("en", "Abnormal bars", "Regenerate", 900, 600)]
    [InlineData("ja", "異常バー", "再生成", 1200, 700)]
    public async Task HistoryTab_LayoutActionOrderCheckboxLabelAndScrollRules_MatchContract(
        string language, string expectedCheckboxLabel, string expectedRegenerateLabel, double width, double height)
    {
        LocalizationManager.Instance.Initialize(language);

        var day = new DateOnly(2024, 1, 5);
        var row = new HistorySourceRow(
            0, day, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), false,
            new HistoryPriceCell(HistoryCellState.Valid, 100m),
            new HistoryPriceCell(HistoryCellState.Valid, 105m),
            new HistoryPriceCell(HistoryCellState.Valid, 95m),
            new HistoryPriceCell(HistoryCellState.Missing, null),
            new HistoryVolumeCell(HistoryCellState.Valid, 1000L),
            IsInvalid: true, IsNonMonotonic: false, IsAmbiguousDay: false, ReasonCodes: new[] { "NonFiniteOrMissing" });
        var snap = new HistorySourceSnapshot(
            "root", "AAPL", "Daily/AAPL.parquet", 64, 1, "sha", "schema", 1,
            ["date", "open", "high", "low", "close", "volume"],
            new[] { row }, 1, 0, 0, 0, 1, new[] { "NonFiniteOrMissing" });

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("AAPL", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(snap));

        var provider = new Mock<IMarketDataProvider>();
        provider.Setup(p => p.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<TimeFrame>())).ReturnsAsync(Array.Empty<CandleData>());
        provider.Setup(p => p.GetMetadataAsync(It.IsAny<string>())).Returns(ValueTask.FromResult(TickerMetadata.Unknown));
        provider.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(Array.Empty<string>());

        var vm = new EditTickerNotesDialogViewModel(
            "AAPL",
            marketDataProvider: provider.Object,
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService());

        var window = new EditTickerNotesDialog
        {
            DataContext = vm,
            Width = width,
            Height = height,
        };

        try
        {
            window.Show();
            await vm.PendingHistoryLoad;

            var tabs = window.GetLogicalDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 2; // History tab
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var checkBox = ById<CheckBox>(window, "HistoryAbnormalBarsCheckBox");
            var syncBtn = ById<Button>(window, "HistorySyncButton");
            var regenerateBtn = ById<Button>(window, "HistoryRegenerate");
            var saveBtn = ById<Button>(window, "HistorySaveButton");
            var restoreBtn = ById<Button>(window, "HistoryRestoreButton");
            var deleteBtn = ById<Button>(window, "HistoryDeleteButton");
            var insertRowBtn = ById<Button>(window, "HistoryInsertRowButton");
            var insertDateBox = ById<TextBox>(window, "HistoryInsertDateTextBox");
            var scrollViewer = ById<ScrollViewer>(window, "HistoryActionScrollViewer");
            var grid = ById<DataGrid>(window, "HistoryDataGrid");

            Assert.Equal(expectedCheckboxLabel, checkBox.Content?.ToString());
            Assert.False(checkBox.IsChecked ?? true);
            Assert.Null(ToolTip.GetTip(checkBox));

            var panel = Assert.IsType<StackPanel>(scrollViewer.Content);
            Assert.Equal(Orientation.Horizontal, panel.Orientation);
            Assert.Equal(new Control[] { checkBox, syncBtn, regenerateBtn, saveBtn, restoreBtn, deleteBtn }, panel.Children.ToArray());

            Assert.False(ScrollViewer.GetAllowAutoHide(scrollViewer));
            Assert.Equal(ScrollBarVisibility.Auto, ScrollViewer.GetHorizontalScrollBarVisibility(scrollViewer));
            Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetVerticalScrollBarVisibility(scrollViewer));

            Assert.Equal(100, syncBtn.MinWidth);
            Assert.Equal(36, syncBtn.MinHeight);
            Assert.Equal(100, regenerateBtn.MinWidth);
            Assert.Equal(36, regenerateBtn.MinHeight);
            Assert.Equal(expectedRegenerateLabel, AutomationProperties.GetName(regenerateBtn));
            Assert.Null(ToolTip.GetTip(regenerateBtn));
            Assert.Equal(100, saveBtn.MinWidth);
            Assert.Equal(36, saveBtn.MinHeight);
            Assert.Equal(100, restoreBtn.MinWidth);
            Assert.Equal(36, restoreBtn.MinHeight);
            Assert.Equal(100, deleteBtn.MinWidth);
            Assert.Equal(36, deleteBtn.MinHeight);
            Assert.NotNull(insertRowBtn);
            Assert.Equal(syncBtn.Theme, insertRowBtn.Theme);
            Assert.NotNull(insertDateBox);
            Assert.False(grid.IsReadOnly);
            Assert.Equal(DataGridSelectionMode.Single, grid.SelectionMode);
            Assert.Equal(6, grid.Columns.Count);
            Assert.True(grid.Columns[0].IsReadOnly);
            Assert.False(grid.Columns[1].IsReadOnly);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HistoryTab_DisablesSyncAndDeleteButtonsInUi_ForUserOwnedSymbol()
    {
        LocalizationManager.Instance.Initialize("en");

        var day = new DateOnly(2024, 1, 5);
        var row = new HistorySourceRow(
            0, day, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), false,
            new HistoryPriceCell(HistoryCellState.Valid, 100m),
            new HistoryPriceCell(HistoryCellState.Valid, 105m),
            new HistoryPriceCell(HistoryCellState.Valid, 95m),
            new HistoryPriceCell(HistoryCellState.Valid, 102m),
            new HistoryVolumeCell(HistoryCellState.Valid, 1000L),
            IsInvalid: false, IsNonMonotonic: false, IsAmbiguousDay: false, ReasonCodes: Array.Empty<string>());
        var snap = new HistorySourceSnapshot(
            "root", "USR-TEST", "Daily/USR-TEST.parquet", 64, 1, "sha", "schema", 1,
            ["date", "open", "high", "low", "close", "volume"],
            new[] { row }, 0, 0, 0, 0, 0, Array.Empty<string>());

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("USR-TEST", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(snap));

        var registry = new Mock<IUserSeriesRegistryReader>();
        registry.Setup(r => r.GetEntriesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new UserSeriesRegistryEntry("USR-TEST", DateTime.UtcNow, DateTime.UtcNow, 1, new DateOnly(2024, 1, 5), new DateOnly(2024, 1, 5)) });
        registry.Setup(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { "USR-TEST" });

        var regenService = new Mock<IHistoryTimeFrameRegenerationService>();
        regenService.Setup(r => r.HasSupportedWriteAuthority()).Returns(true);

        var vm = new EditTickerNotesDialogViewModel(
            "USR-TEST",
            userSeriesGuard: new UserSeriesGuard(registry.Object),
            userSeriesRegistryReader: registry.Object,
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService(),
            historyRegenerationService: regenService.Object);

        var window = new EditTickerNotesDialog { DataContext = vm };

        try
        {
            window.Show();
            await vm.PendingHistoryLoad;

            var tabs = window.GetLogicalDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 2;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var syncBtn = ById<Button>(window, "HistorySyncButton");
            var regenerateBtn = ById<Button>(window, "HistoryRegenerate");
            var deleteBtn = ById<Button>(window, "HistoryDeleteButton");

            Assert.False(syncBtn.IsEffectivelyEnabled);
            Assert.True(regenerateBtn.IsEffectivelyEnabled);
            Assert.False(deleteBtn.IsEffectivelyEnabled);

            vm.SelectedRawHistoryRow = vm.RawHistoryRows[0];
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(deleteBtn.IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HistoryTab_InsertRowBar_MatchesDataGridRowHeightAndBalancedVerticalSpacing()
    {
        LocalizationManager.Instance.Initialize("en");

        var day = new DateOnly(2024, 1, 5);
        var row = new HistorySourceRow(
            0, day, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), false,
            new HistoryPriceCell(HistoryCellState.Valid, 100m),
            new HistoryPriceCell(HistoryCellState.Valid, 105m),
            new HistoryPriceCell(HistoryCellState.Valid, 95m),
            new HistoryPriceCell(HistoryCellState.Valid, 102m),
            new HistoryVolumeCell(HistoryCellState.Valid, 1000L),
            IsInvalid: false, IsNonMonotonic: false, IsAmbiguousDay: false, ReasonCodes: Array.Empty<string>());
        var snap = new HistorySourceSnapshot(
            "root", "AAPL", "Daily/AAPL.parquet", 64, 1, "sha", "schema", 1,
            ["date", "open", "high", "low", "close", "volume"],
            new[] { row }, 0, 0, 0, 0, 0, Array.Empty<string>());

        var reader = new Mock<IHistorySourceReader>();
        reader.Setup(r => r.LoadDailySnapshotAsync("AAPL", It.IsAny<CancellationToken>()))
            .ReturnsAsync(HistorySourceLoadResult.Loaded(snap));

        var vm = new EditTickerNotesDialogViewModel(
            "AAPL",
            historySourceReader: reader.Object,
            dispatcherService: new SynchronousDispatcherService());

        var window = new EditTickerNotesDialog { DataContext = vm, Width = 1200, Height = 700 };

        try
        {
            window.Show();
            await vm.PendingHistoryLoad;

            var tabs = window.GetLogicalDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 2;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var grid = ById<DataGrid>(window, "HistoryDataGrid");
            var gridBorder = Assert.IsType<Border>(grid.GetVisualParent()?.GetVisualParent());
            var dataGridRow = grid.GetVisualDescendants().OfType<DataGridRow>().First();
            var colHeader = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First();
            var insertDateBox = ById<TextBox>(window, "HistoryInsertDateTextBox");
            var insertOpenBox = ById<TextBox>(window, "HistoryInsertOpenTextBox");
            var insertRowBtn = ById<Button>(window, "HistoryInsertRowButton");
            var scrollViewer = ById<ScrollViewer>(window, "HistoryActionScrollViewer");
            var syncBtn = ById<Button>(window, "HistorySyncButton");
            var rootGrid = Assert.IsType<Grid>(gridBorder.GetVisualParent());

            double borderBottom = gridBorder.TranslatePoint(new global::Avalonia.Point(0, gridBorder.Bounds.Height), rootGrid)!.Value.Y;
            double insertBoxTop = insertDateBox.TranslatePoint(new global::Avalonia.Point(0, 0), rootGrid)!.Value.Y;
            double insertBoxBottom = insertDateBox.TranslatePoint(new global::Avalonia.Point(0, insertDateBox.Bounds.Height), rootGrid)!.Value.Y;
            double scrollTop = scrollViewer.TranslatePoint(new global::Avalonia.Point(0, 0), rootGrid)!.Value.Y;
            double syncBtnTop = syncBtn.TranslatePoint(new global::Avalonia.Point(0, 0), rootGrid)!.Value.Y;

            double topGap = insertBoxTop - borderBottom;
            double bottomGapToScroll = scrollTop - insertBoxBottom;
            double bottomGapToSync = syncBtnTop - insertBoxBottom;

            string diag = $"RowH={dataGridRow.Bounds.Height:F2}, HeaderH={colHeader.Bounds.Height:F2}, BoxH={insertDateBox.Bounds.Height:F2}, OpenBoxH={insertOpenBox.Bounds.Height:F2}, BtnH={insertRowBtn.Bounds.Height:F2}, TopGap={topGap:F2}, BottomGapScroll={bottomGapToScroll:F2}, BottomGapSync={bottomGapToSync:F2}";

            Assert.True(Math.Abs(insertDateBox.Bounds.Height - dataGridRow.Bounds.Height) <= 1.0, diag);
            Assert.True(Math.Abs(insertOpenBox.Bounds.Height - dataGridRow.Bounds.Height) <= 1.0, diag);
            Assert.True(Math.Abs(insertRowBtn.Bounds.Height - dataGridRow.Bounds.Height) <= 1.0, diag);
            Assert.True(Math.Abs(topGap - bottomGapToScroll) <= 1.0 && Math.Abs(topGap - bottomGapToSync) <= 1.0, diag);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task InlineValidationErrors_UseJapaneseLocaleStrings_WhenJapaneseInitialized()
    {
        LocalizationManager.Instance.Initialize("ja");
        try
        {
            var tx = new Mock<IHistoryCorrectionTransactionService>();
            tx.Setup(t => t.CanSaveLocallyOrManaged()).Returns(true);
            var vm = new EditTickerNotesDialogViewModel(
                "AAPL",
                dispatcherService: new SynchronousDispatcherService(),
                historyCorrectionTransactionService: tx.Object);

            try
            {
                await vm.PendingHistoryLoad;
                vm.InsertDateText = "bad-date";
                vm.InsertHistoryRowCommand.Execute(null);
                Assert.Contains("yyyy-MM-dd 形式", vm.HistoryEditMessage, StringComparison.Ordinal);

                vm.InsertDateText = "2024-01-05";
                vm.InsertOpenText = "";
                vm.InsertHistoryRowCommand.Execute(null);
                Assert.Contains("値が空です", vm.HistoryEditMessage, StringComparison.Ordinal);

                tx.Setup(t => t.SaveInlineEditsAsync("AAPL", It.IsAny<IReadOnlyList<HistoryInlineRowEdit>>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HistoryCorrectionSaveResult(false, StorageBrokerErrorCode.AuthorityUnavailable, "Broker unavailable", null, null, null));
                vm.InsertOpenText = "100";
                vm.InsertHighText = "105";
                vm.InsertLowText = "95";
                vm.InsertCloseText = "102";
                await vm.SaveHistoryChangesCommand.ExecuteAsync(null);
                Assert.Contains("保存権限が利用できません", vm.HistoryEditMessage, StringComparison.Ordinal);
            }
            finally
            {
                vm.Dispose();
            }
        }
        finally
        {
            LocalizationManager.Instance.Initialize("en");
        }
    }
}

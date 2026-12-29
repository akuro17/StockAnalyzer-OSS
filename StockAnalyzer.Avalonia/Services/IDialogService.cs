using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Models;

namespace StockAnalyzer.Avalonia.Services;

public interface IMultiSyncProgressSession : System.IDisposable
{
    void Show(object? owner = null);
    void Close();
    MultiSyncProgressViewModel ViewModel { get; }
}



public interface IDialogService
{
    Task ShowAlertAsync(string title, string message);
    Task<bool> ShowConfirmationAsync(string title, string message);
    Task<string?> ShowInputAsync(string title, string message, string defaultValue = "");
    Task<AddTickerResult> ShowAddTickerDialogAsync(Guid targetProfileId);

    /// <summary>
    /// Opens the Import Time Series dialog, modal to the main window; it creates a new series. <paramref name="preselectedSymbol"/> is kept for compatibility and is ignored
    /// (adding bars to an existing series is not part of this dialog). Returns the outcome after a stored import, or null when the dialog was cancelled or could not be opened.
    /// </summary>
    Task<StockAnalyzer.Avalonia.ViewModels.Dialogs.UserSeriesImportDialogResult?> ShowUserTimeSeriesImportDialogAsync(string? preselectedSymbol = null)
        => Task.FromResult<StockAnalyzer.Avalonia.ViewModels.Dialogs.UserSeriesImportDialogResult?>(null);
    Task<Transaction?> ShowEditTransactionDialogAsync(EditTransactionDialogViewModel viewModel);
    Task<(string Text, double FontSize)?> ShowTextDialogAsync(string title, string defaultText = "", double defaultFontSize = 12);
    Task<DrawingSettingsResult> ShowDrawingSettingsDialogAsync(StockAnalyzer.Avalonia.Drawing.IChartObject drawing, Action<StockAnalyzer.Avalonia.Drawing.IChartObject>? onApply = null, StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator = null, IReadOnlyList<CoreCandleData>? candles = null);
    Task<DrawingSettingsResult> ShowDrawingSettingsDialogAsync(
        StockAnalyzer.Avalonia.Drawing.IChartObject drawing,
        Action<StockAnalyzer.Avalonia.Drawing.IChartObject>? onApply,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator,
        IReadOnlyList<CoreCandleData>? candles,
        Func<int, StockAnalyzer.Avalonia.Drawing.ICoordinateTransform?>? transformResolver,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService)
        => ShowDrawingSettingsDialogAsync(drawing, onApply, coordinator, candles);
    Task<DrawingSettingsResult> ShowDrawingSettingsWithPreviewAsync(
        StockAnalyzer.Avalonia.Drawing.IChartObject drawing,
        Action<StockAnalyzer.Avalonia.Drawing.IChartObject>? onApply,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator,
        IReadOnlyList<CoreCandleData>? candles,
        Func<int, StockAnalyzer.Avalonia.Drawing.ICoordinateTransform?>? transformResolver,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService,
        StockAnalyzer.Avalonia.Drawing.DrawingViewportEligibilityContext? eligibilityContext,
        Action? redrawPreview = null,
        Func<Guid, StockAnalyzer.Avalonia.Drawing.IChartObject?>? resolveTarget = null)
        => ShowDrawingSettingsDialogAsync(drawing, onApply, coordinator, candles, transformResolver, layerService, eligibilityContext);

    Task<DrawingSettingsResult> ShowDrawingSettingsDialogAsync(
        StockAnalyzer.Avalonia.Drawing.IChartObject drawing,
        Action<StockAnalyzer.Avalonia.Drawing.IChartObject>? onApply,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator,
        IReadOnlyList<CoreCandleData>? candles,
        Func<int, StockAnalyzer.Avalonia.Drawing.ICoordinateTransform?>? transformResolver,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService,
        StockAnalyzer.Avalonia.Drawing.DrawingViewportEligibilityContext? eligibilityContext)
        => ShowDrawingSettingsDialogAsync(drawing, onApply, coordinator, candles, transformResolver, layerService);
    Task<Color?> ShowColorPickerAsync(Color initialColor);
    Task ShowIndicatorSettingsDialogAsync(IEnumerable<CoreIndicatorSettings> currentIndicators, Action<IEnumerable<CoreIndicatorSettings>>? onApply = null);
    Task ShowIndicatorPropertiesDialogAsync(CoreIndicatorSettings indicator, Action<CoreIndicatorSettings>? onApply = null, IEnumerable<CoreIndicatorSettings>? allIndicators = null);
    Task ShowSourceIndicatorRegistrationDialogAsync();

    /// <summary>
    /// Opens the scatter metric registration window as a modal dialog; completes when it closes. True when the user pressed OK and the changed list
    /// was saved, false for Cancel or when nothing was changed.
    /// </summary>
    Task<bool> ShowScatterMetricRegistrationDialogAsync() => Task.FromResult(false);
    Task ShowDynamicPeriodDriverRegistrationDialogAsync();
    Task ShowThemeSettingsDialogAsync();
    Task ShowSettingsDialogAsync(string? initialCategoryKey = null);
    Task<List<string>?> ShowColumnChooserDialogAsync(IEnumerable<WatchlistColumnMetadata> allColumns, IEnumerable<string> activeColumns, Action<List<string>>? onApply = null);
    Task<List<string>?> ShowBacktestTradeHistoryColumnChooserDialogAsync(IEnumerable<string> activeColumns, Action<List<string>>? onApply = null) => Task.FromResult<List<string>?>(null);
    Task<List<string>?> ShowBacktestMetricsColumnChooserDialogAsync(IEnumerable<string> activeMetricNames, Action<List<string>>? onApply = null) => Task.FromResult<List<string>?>(null);
    Task<StockAnalyzer.Core.Models.Settings.FilterSettings?> ShowFilterSettingsDialogAsync(
        StockAnalyzer.Core.Models.Settings.FilterSettings initialSettings,
        Action<StockAnalyzer.Core.Models.Settings.FilterSettings>? onApply = null);
    Task ShowFilterTemplatePickerDialogAsync(
        StockAnalyzer.Avalonia.ViewModels.TickerListViewModel owner,
        StockAnalyzer.Avalonia.ViewModels.TickerList.FilterNode targetNode);
    Task ShowFilterTemplatePickerForNewFilterDialogAsync(
        StockAnalyzer.Avalonia.ViewModels.TickerListViewModel owner,
        StockAnalyzer.Avalonia.ViewModels.TickerList.TickerGroupNode parentNode);
    Task ShowScreenerDialogAsync();
    Task ShowBacktestWindowAsync();
    Task ShowDslWorkbenchAsync(string? initialSymbol = null) => Task.CompletedTask;
    Task ShowTrainingWizardDialogAsync();
    Task ShowRlTrainingDialogAsync(ChartViewModel chart) => Task.CompletedTask;
    Task ShowPortfolioRlDialogAsync() => Task.CompletedTask;
    /// <summary>Opens the RL Playback window, or brings the open one to the front (one instance); completes when the window is shown, not when it closes.</summary>
    Task ShowRlPlaybackWindowAsync() => Task.CompletedTask;
    /// <summary>Opens the Prediction Models window, or brings the open one to the front (one instance); completes when the window is shown, not when it closes.</summary>
    Task ShowPredictionModelsWindowAsync() => Task.CompletedTask;
    Task<BulkTagEditResult?> ShowBulkTagEditDialogAsync(IEnumerable<string> existingTags);

    /// <summary>Modal Add/Edit Group dialog of the backtest condition tree editor; null when cancelled.</summary>
    Task<StockAnalyzer.Avalonia.ViewModels.Backtest.ConditionGroupEditResult?> ShowConditionGroupEditDialogAsync(StockAnalyzer.Avalonia.ViewModels.Dialogs.ConditionGroupEditDialogViewModel viewModel);
    Task<bool> ShowEditTickerNotesDialogAsync(string ticker, decimal? longVal = null, decimal? exitLong = null, decimal? stopLossLong = null, decimal? shortVal = null, decimal? exitShort = null, decimal? stopLossShort = null, string? reminder = null, Action? onSave = null);
    Task ShowNoteTrashDialogAsync(StockAnalyzer.Avalonia.ViewModels.Notes.NoteTrashInitialTab initialTab = StockAnalyzer.Avalonia.ViewModels.Notes.NoteTrashInitialTab.Deleted);
    IMultiSyncProgressSession CreateMultiSyncProgressSession();

    Task<StockAnalyzer.Core.Services.PythonSetupDecision> ShowPythonSetupConfirmationAsync();
    Task ShowManualSetupInstructionsAsync();
    Task<StockAnalyzer.Core.Services.PythonSetupDecision> ShowPythonUpdateConfirmationAsync();
    Task ShowPythonManualUpdateInstructionsAsync();
    Task ShowPythonSyncGuidanceAsync(
        PythonSyncEnvironmentStatus status,
        bool tickerAlreadyRegistered = false,
        CancellationToken ct = default) => Task.CompletedTask;
    Task RunWithProgressAsync(string title, System.Func<System.IProgress<string>, Task> action);

    object? GetMainWindowOwner();
    Task ShowLogViewerAsync();

    // File dialogs
    Task<string?> ShowOpenFileDialogAsync(string title, string[]? filters = null);

    /// <summary>The same dialog, opened in <paramref name="startDirectory"/> when that folder exists (otherwise where the system puts it).</summary>
    Task<string?> ShowOpenFileDialogAsync(string title, string[]? filters, string? startDirectory) => ShowOpenFileDialogAsync(title, filters);
    Task<string?> ShowSaveFileDialogAsync(string title, string defaultExtension = "", string defaultFilename = "", string[]? filters = null, string? initialDirectory = null);
    Task<string?> ShowOpenFolderDialogAsync(string title, string? initialDirectory = null);
    Task<bool> ShowExportChartImageDialogAsync(ChartViewModel chartViewModel);
    void Shutdown();
    void ActivateMainWindow();
}

public enum DrawingSettingsResult
{
    None,
    Changed,
    Deleted
}

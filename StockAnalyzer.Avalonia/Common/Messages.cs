using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.Messaging.Messages;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Avalonia.Common;

public class IndicatorSettingsChangedMessage : ValueChangedMessage<List<CoreIndicatorSettings>>
{
    public IndicatorSettingsChangedMessage(List<CoreIndicatorSettings> value) : base(value)
    {
    }
}

/// <summary>
/// Published when a single indicator's settings are changed via the Properties dialog.
/// The Value contains the updated CoreIndicatorSettings with the same Id as the original.
/// </summary>
public class SingleIndicatorSettingsChangedMessage : ValueChangedMessage<CoreIndicatorSettings>
{
    public SingleIndicatorSettingsChangedMessage(CoreIndicatorSettings value) : base(value)
    {
    }
}

/// <summary>
/// Published when the mouse cursor moves over the chart, carrying the hovered candle data.
/// Subscribers (e.g., future Data Window) can react to crosshair position changes
/// without direct coupling to ChartBaseControl.
/// </summary>
public class CrosshairPositionChangedMessage : ValueChangedMessage<CrosshairPositionData>
{
    public CrosshairPositionChangedMessage(CrosshairPositionData value) : base(value)
    {
    }
}

/// <summary>
/// Data payload for crosshair position events.
/// This is a mutable class to support ZeroAllocation object pooling, preventing per-frame GC spikes on pointer move.
/// </summary>
public class CrosshairPositionData
{
    public int CandleIndex { get; set; }
    public CoreCandleData? HoveredCandle { get; set; }
    public string ChartSymbol { get; set; } = string.Empty;
    public int? ThreeLineBreakCount { get; set; }
    public StockAnalyzer.Core.Models.Analysis.ReverseWatchCurvePoint? ReverseWatchPoint { get; set; }
    public double? MouseY { get; set; }

    /// <summary>
    /// Screen X coordinate of the mouse pointer (relative to ChartCanvasBorder).
    /// Used by floating tooltip for position tracking.
    /// </summary>
    public double? ScreenX { get; set; }

    /// <summary>
    /// Screen Y coordinate of the mouse pointer (relative to ChartCanvasBorder).
    /// Used by floating tooltip for position tracking.
    /// </summary>
    public double? ScreenY { get; set; }
}

/// <summary>
/// Published when a chart display setting changes (e.g., ShowHeaderInfo, ShowPriceLabels).
/// Subscribers can react to rendering-relevant setting changes.
/// </summary>
public class ChartSettingsChangedMessage : ValueChangedMessage<ChartSettingChange>
{
    public ChartSettingsChangedMessage(ChartSettingChange value) : base(value)
    {
    }
}

/// <summary>
/// Data payload for chart setting change events.
/// </summary>
public record ChartSettingChange(
    string SettingName,
    object? NewValue
);

/// <summary>
/// Published when a ticker is selected in the Ticker List panel.
/// </summary>
public class TickerSelectedMessage : CommunityToolkit.Mvvm.Messaging.Messages.ValueChangedMessage<string>
{
    public TickerSelectedMessage(string value) : base(value)
    {
    }
}

/// <summary>
/// Published by TickerListViewModel when a bulk sync (MultiSync) completes for a specific symbol.
/// ChartViewModel subscribes to this to refresh the chart when the currently displayed symbol's data is updated.
/// This is distinct from TickerSelectedMessage (user selection) — it signals data availability.
/// </summary>
public class TickerDataRefreshedMessage : CommunityToolkit.Mvvm.Messaging.Messages.ValueChangedMessage<string>
{
    public TickerDataRefreshedMessage(string symbol) : base(symbol)
    {
    }
}

/// <summary>
/// Published when the model, the ensemble or the window the predictions use has changed (activate / deactivate / restore, ensemble save,
/// window size saved, a model deployed from the training wizard). The charts predict again for the data they already hold, so the owner sees the
/// change at once instead of after the next symbol or timeframe change.
/// </summary>
public class PredictionConfigurationChangedMessage
{
}

/// <summary>
/// Published when indicator calculations are completed in ChartViewModel.
/// </summary>
public class IndicatorResultsUpdatedMessage
{
}

/// <summary>
/// Published when a request to open indicator properties dialog is made.
/// </summary>
public class OpenIndicatorPropertiesMessage : ValueChangedMessage<CoreIndicatorSettings>
{
    public OpenIndicatorPropertiesMessage(CoreIndicatorSettings value) : base(value)
    {
    }
}
/// <summary>
/// Published when a layout or global preference has changed and requires persistence.
/// </summary>
public class LayoutChangedMessage { }

/// <summary>
/// Published by TearOffService to request removal of a tab from MainWindow panels.
/// Response indicates success.
/// </summary>
public class TearOffRequestMessage : RequestMessage<bool>
{
    public StockAnalyzer.Core.Models.UI.WorkspaceViewItem Item { get; }
    public TearOffRequestMessage(StockAnalyzer.Core.Models.UI.WorkspaceViewItem item) => Item = item;
}

/// <summary>
/// Published when a detached window is closing and requests restoration to the main window.
/// </summary>
public class RestoreRequestMessage : ValueChangedMessage<StockAnalyzer.Core.Models.UI.WorkspaceViewItem>
{
    public RestoreRequestMessage(StockAnalyzer.Core.Models.UI.WorkspaceViewItem value) : base(value) { }
}

public class CloseDetachedWindowMessage : ValueChangedMessage<string>
{
    public CloseDetachedWindowMessage(string containerId) : base(containerId) { }
}

/// <summary>
/// Request for the current active/main ticker symbol.
/// Used by sub-charts to synchronize state when sync is enabled.
/// </summary>
public class CurrentTickerRequestMessage : RequestMessage<string>
{
}

/// <summary>
/// Published when a new tab is added directly to a detached window.
/// Used to register the new tab in the global workspace manager for persistence.
/// </summary>
public class RegisterDetachedTabMessage : CommunityToolkit.Mvvm.Messaging.Messages.ValueChangedMessage<StockAnalyzer.Core.Models.UI.WorkspaceViewItem>
{
    public RegisterDetachedTabMessage(StockAnalyzer.Core.Models.UI.WorkspaceViewItem value) : base(value) { }
}

/// <summary>
/// Published by DetachedWindowViewModel after a tab was moved inside its container.
/// Consumed by MainWindowViewModel to mirror the order into the detached tab registry and request a debounced layout save.
/// <see cref="OrderedItems"/> is a snapshot of the container's items in their new order.
/// </summary>
public sealed class DetachedTabOrderChangedMessage
{
    public string ContainerId { get; }
    public IReadOnlyList<StockAnalyzer.Core.Models.UI.WorkspaceViewItem> OrderedItems { get; }

    public DetachedTabOrderChangedMessage(string containerId, IReadOnlyList<StockAnalyzer.Core.Models.UI.WorkspaceViewItem> orderedItems)
    {
        ContainerId = containerId ?? throw new System.ArgumentNullException(nameof(containerId));
        OrderedItems = orderedItems ?? throw new System.ArgumentNullException(nameof(orderedItems));
    }
}

/// <summary>
/// Published when a chart's symbol is changed.
/// Used for updating UI elements like tab headers or window titles in a decoupled manner.
/// </summary>
public class ChartSymbolChangedMessage : CommunityToolkit.Mvvm.Messaging.Messages.ValueChangedMessage<string>
{
    public object Sender { get; }
    public ChartSymbolChangedMessage(object sender, string value) : base(value)
    {
        Sender = sender;
    }
}

/// <summary>
/// Published when a panel tab (WorkspaceViewItem) is permanently removed and its ViewModel
/// disposed. ViewSwitcher listens for this to evict the matching cached view from its
/// Zero-Object-Recreation cache, since a disposed ViewModel's view is otherwise held forever.
/// </summary>
public class WorkspaceViewItemRemovedMessage : CommunityToolkit.Mvvm.Messaging.Messages.ValueChangedMessage<object>
{
    public WorkspaceViewItemRemovedMessage(object viewModel) : base(viewModel)
    {
    }
}

/// <summary>
/// Published when the Column Chooser selection is applied.
/// </summary>
public class ColumnChooserAppliedMessage
{
    public List<string> ActiveColumns { get; }
    public ColumnChooserAppliedMessage(List<string> activeColumns)
    {
        ActiveColumns = activeColumns;
    }
}

/// <summary>
/// Published by a Note card's "View Chart" action (spec §6.2). The main
/// chart should switch to <see cref="Ticker"/>, load <see cref="Timeframe"/>, and once data is
/// available, jump to and center on <see cref="AnchorDate"/> via
/// <c>ChartViewModel.JumpToAnchorDate</c>.
/// </summary>
public class NoteChartJumpRequestedMessage
{
    public string Ticker { get; }
    public System.DateTime AnchorDate { get; }
    public TimeFrame Timeframe { get; }

    public NoteChartJumpRequestedMessage(string ticker, System.DateTime anchorDate, TimeFrame timeframe)
    {
        Ticker = ticker;
        AnchorDate = anchorDate;
        Timeframe = timeframe;
    }
}

/// <summary>
/// Published when the user clicks a Tickers-tab "Notes" cell: requests that the Notes tab
/// (NoteTimeline) be brought to the front and filtered to <see cref="Ticker"/>. Replaces the
/// column's former behavior of opening the Ticker Dashboard's Note editor.
/// This message must only be published from an explicit user action (currently the Notes cell's
/// "+" button in NotesCellControl) - never as a side effect of settings/workspace restoration -
/// because MainWindowViewModel's handler does not gate on <c>_isApplyingSettings</c> (removed:
/// that guard silently dropped the click while startup's PauseAutoSave scope was still open).
/// Sending it from a settings-restore code path would reintroduce that exact race.
/// </summary>
public class NavigateToNoteTimelineRequestedMessage
{
    public string Ticker { get; }
    public string? ContainerId { get; }

    public NavigateToNoteTimelineRequestedMessage(string ticker, string? containerId = null)
    {
        Ticker = ticker;
        ContainerId = containerId;
    }
}

/// <summary>
/// Published when the user clicks a Tickers-tab "Reminder" cell's "+" button: requests that the
/// Ticker Dashboard's Edit dialog open for <see cref="Ticker"/>. Lets the View layer (a cell
/// control) request the dialog without resolving <c>IDialogService</c> itself via a service
/// locator, mirroring <see cref="NavigateToNoteTimelineRequestedMessage"/>.
/// </summary>
public class OpenReminderDialogRequestedMessage
{
    public string Ticker { get; }

    public OpenReminderDialogRequestedMessage(string ticker)
    {
        Ticker = ticker;
    }
}

/// <summary>
/// Published by the app-startup orphaned-attachment scan (spec section 4.5) once, only when at
/// least one orphaned file was found. <see cref="MainWindowViewModel"/> surfaces a dismissible
/// status-bar notice; the full file list lives in
/// <c>OrphanedAttachmentScanResultHolder</c> for the trash dialog's "Orphaned Files" tab to read.
/// </summary>
public class OrphanedAttachmentsDetectedMessage
{
    public int Count { get; }

    public OrphanedAttachmentsDetectedMessage(int count)
    {
        Count = count;
    }
}

/// <summary>
/// Published when a chart's max candle count (period) changes.
/// </summary>
public class ChartPeriodChangedMessage : CommunityToolkit.Mvvm.Messaging.Messages.ValueChangedMessage<int>
{
    public object Sender { get; }
    public ChartPeriodChangedMessage(object sender, int value) : base(value)
    {
        Sender = sender;
    }
}

/// <summary>
/// Published when a chart's timeframe changes.
/// </summary>
public class ChartTimeframeChangedMessage : CommunityToolkit.Mvvm.Messaging.Messages.ValueChangedMessage<StockAnalyzer.Core.Models.TimeframeType>
{
    public object Sender { get; }
    public ChartTimeframeChangedMessage(object sender, StockAnalyzer.Core.Models.TimeframeType value) : base(value)
    {
        Sender = sender;
    }
}

/// <summary>
/// Request for the current active/main chart period (MaxCandleCount).
/// </summary>
public class CurrentPeriodRequestMessage : RequestMessage<int>
{
}

/// <summary>
/// Request for the current active/main chart timeframe (TimeframeType).
/// </summary>
public class CurrentTimeframeRequestMessage : RequestMessage<StockAnalyzer.Core.Models.TimeframeType>
{
}


/// <summary>
/// Published by <see cref="TickerNotesDisplayContext"/> when Settings &gt; Notes "Read More Threshold"
/// (Max Characters or Max Lines) changes, so Tickers-tab rows re-derive their Notes cell/popup text.
/// </summary>
public class NotesReadMoreThresholdChangedMessage
{
}

/// <summary>
/// Published on the UI thread by <see cref="Services.ExternalNoteChangeMonitor"/> when another process wrote Notes, so open Note views reload.
/// </summary>
public sealed class NotesChangedExternallyMessage
{
}

/// <summary>
/// Identifies what kind of in-app Note mutation triggered a cross-tab synchronization message.
/// </summary>
public enum NoteInAppChangeKind
{
    Created = 0,
    Updated = 1,
    Deleted = 2,
    PinnedChanged = 3,
    Restored = 4,
    PermanentlyDeleted = 5,
    TrashEmptied = 6,
    ExternalSynced = 7,
}

/// <summary>
/// Published when a NoteTimelineViewModel tab completes a write so peer tabs refresh without echoing back to the sender.
/// </summary>
public sealed record NotesChangedInAppMessage(Guid SourceTabToken, NoteInAppChangeKind ChangeKind, Guid? NoteId = null);

/// <summary>
/// Published on the UI thread by <see cref="Services.ExternalPortfolioChangeMonitor"/> when another process wrote portfolio transactions, so open portfolio views reload.
/// </summary>
public sealed class PortfolioChangedExternallyMessage
{
}

/// <summary>
/// Published when the active ticker group or user-checked ticker subset changes.
/// Subscribed by ScatterPlotViewModel to synchronously update scatter and heatmap data.
/// </summary>
public sealed record ActiveTickerGroupChangedMessage(
    string GroupName,
    IReadOnlyList<string> Tickers,
    bool IsUserFilteredSubset
);

/// <summary>
/// Published when a user left-clicks a ticker record in the Tickers tab (<see cref="ViewModels.TickerListViewModel"/>),
/// including re-clicks on an already-selected row. Suppressed during programmatic selection sync.
/// </summary>
public sealed record TickerRowClickedMessage(
    string Symbol,
    Guid? SelectedNodeId,
    IReadOnlyList<Guid> ContainingGroupIds
);



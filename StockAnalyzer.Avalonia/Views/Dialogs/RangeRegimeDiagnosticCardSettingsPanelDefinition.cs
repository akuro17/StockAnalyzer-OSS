using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Drawing.Values;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

/// <summary>
/// Settings panel definition for <see cref="RangeRegimeDiagnosticCardObject"/>.
/// Wires per-metric visibility/D&amp;D reordering and Sync-style Advanced Statistics draft editing; only Apply/OK mutate the drawing.
/// </summary>
public sealed class RangeRegimeDiagnosticCardSettingsPanelDefinition : IDrawingSettingsPanelDefinition
{
    private const string MetricDragFormat = "StockAnalyzer.RegimeCardMetricLayout";

    private sealed class PanelSession
    {
        public ObservableCollection<MetricLayoutRowViewModel> MetricRows { get; } = new();
        public RangeStatsStyleControlsHelper.ColorSession ColorSession { get; } = new();
    }

    private readonly ConditionalWeakTable<Window, PanelSession> _sessions = new();

    public DrawingSettingsWindowHint? WindowHint => null;

    public bool CanHandle(IChartObject drawing) => drawing is RangeRegimeDiagnosticCardObject;

    public void Activate(Window dialogWindow)
    {
        var regimePanel = dialogWindow.FindControl<StackPanel>("RegimeCardPanel");
        var metricList = dialogWindow.FindControl<ItemsControl>("RegimeMetricLayoutList");
        var resetMetricsBtn = dialogWindow.FindControl<Button>("RegimeResetMetricsButton");
        var fontColorPicker = dialogWindow.FindControl<ColorPicker>("RegimeStatsFontColorPicker");
        var resetFontColorBtn = dialogWindow.FindControl<Button>("RegimeResetStatsFontColorButton");
        var bgColorPicker = dialogWindow.FindControl<ColorPicker>("RegimeStatsBgColorPicker");
        var resetBgColorBtn = dialogWindow.FindControl<Button>("RegimeResetStatsBgColorButton");

        var session = _sessions.GetOrCreateValue(dialogWindow);
        if (metricList != null)
        {
            metricList.ItemsSource = session.MetricRows;
        }

        if (regimePanel != null && regimePanel.Tag is not string)
        {
            regimePanel.Tag = "wired";

            if (dialogWindow.DataContext is DrawingObjectSettingsViewModel { RegimeDraft: { } draft })
            {
                RangeStatsStyleControlsHelper.Attach(
                    session.ColorSession,
                    fontColorPicker,
                    resetFontColorBtn,
                    bgColorPicker,
                    resetBgColorBtn,
                    argb => draft.StatsFontColorArgb = argb,
                    argb => draft.StatsBackgroundColorArgb = argb);
                draft.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is null
                        or nameof(RegimeSettingsDraft.Normality)
                        or nameof(RegimeSettingsDraft.Serial)
                        or nameof(RegimeSettingsDraft.Risk)
                        or nameof(RegimeSettingsDraft.PresetIndex))
                    {
                        MetricLayoutListHelper.RefreshAvailability(
                            session.MetricRows,
                            RangeRegimeDiagnosticCardValues.CanvasCatalog,
                            desc => IsMetricAvailable(desc, draft));
                    }
                };
            }

            if (metricList != null)
            {
                MetricLayoutListHelper.Attach(metricList, session.MetricRows, MetricDragFormat, () => SyncDraftMetrics(dialogWindow, session));
            }

            if (resetMetricsBtn != null)
            {
                resetMetricsBtn.Click += (_, _) =>
                {
                    if (dialogWindow.DataContext is DrawingObjectSettingsViewModel { RegimeDraft: { } draft })
                    {
                        var defaults = CanvasMetricLayoutHelper.CreateDefaultLayout(RangeRegimeDiagnosticCardValues.CanvasCatalog);
                        MetricLayoutListHelper.PopulateRows(
                            session.MetricRows,
                            defaults,
                            RangeRegimeDiagnosticCardValues.CanvasCatalog,
                            desc => IsMetricAvailable(desc, draft),
                            () => SyncDraftMetrics(dialogWindow, session));
                        SyncDraftMetrics(dialogWindow, session);
                    }
                };
            }
        }
    }

    public void Populate(Window dialogWindow, IChartObject drawing)
    {
        if (drawing is not RangeRegimeDiagnosticCardObject card) return;
        var session = _sessions.GetOrCreateValue(dialogWindow);
        var draft = (dialogWindow.DataContext as DrawingObjectSettingsViewModel)?.RegimeDraft;
        RangeStatsStyleControlsHelper.Populate(
            session.ColorSession,
            dialogWindow.FindControl<ColorPicker>("RegimeStatsFontColorPicker"),
            dialogWindow.FindControl<Button>("RegimeResetStatsFontColorButton"),
            dialogWindow.FindControl<ColorPicker>("RegimeStatsBgColorPicker"),
            dialogWindow.FindControl<Button>("RegimeResetStatsBgColorButton"),
            draft?.StatsFontColorArgb ?? card.StatsFontColorArgb,
            draft?.StatsBackgroundColorArgb ?? card.StatsBackgroundColorArgb);

        MetricLayoutListHelper.PopulateRows(
            session.MetricRows,
            card.MetricLayout,
            RangeRegimeDiagnosticCardValues.CanvasCatalog,
            desc => draft != null ? IsMetricAvailable(desc, draft) : (!desc.IsExtended || (card.VisibleSections & desc.RequiredSection) != 0),
            () => SyncDraftMetrics(dialogWindow, session));
    }

    public void Commit(Window dialogWindow, IChartObject drawing)
    {
        if (drawing is RangeRegimeDiagnosticCardObject card && dialogWindow.DataContext is DrawingObjectSettingsViewModel vm)
        {
            if (_sessions.TryGetValue(dialogWindow, out var session))
            {
                SyncDraftMetrics(dialogWindow, session);
            }
            vm.RegimeDraft?.Commit(card);
        }
    }

    private static bool IsMetricAvailable(CanvasMetricDescriptor desc, RegimeSettingsDraft draft)
    {
        if (!desc.IsExtended) return true;
        return desc.RequiredSection switch
        {
            RegimeCardSection.NormalityAndMean => draft.Normality,
            RegimeCardSection.Autocorrelation => draft.Serial,
            RegimeCardSection.RiskAndJumps => draft.Risk,
            _ => false
        };
    }

    private static void SyncDraftMetrics(Window dialogWindow, PanelSession session)
    {
        if (dialogWindow.DataContext is DrawingObjectSettingsViewModel { RegimeDraft: { } draft })
        {
            draft.SetMetricLayout(MetricLayoutListHelper.ExportRecords(session.MetricRows));
        }
    }
}

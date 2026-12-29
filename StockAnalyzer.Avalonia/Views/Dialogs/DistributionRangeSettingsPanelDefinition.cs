using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

/// <summary>
/// Settings panel definition for <see cref="DistributionRangeObject"/>.
/// Enforces <c>D-3=A</c> (HorizontalPriceProfile restricted to Price mode),
/// <c>D-7=A</c> (Student-t DF override gating &amp; [2.1, 1000] / GEV [-0.5, 0.45] bounds),
/// categorized sidebar sub-panels, box placement/colors, statistical reference line selection,
/// and per-metric visibility/D&amp;D ordering.
/// </summary>
public sealed class DistributionRangeSettingsPanelDefinition : IDrawingSettingsPanelDefinition
{
    private const string MetricDragFormat = "StockAnalyzer.DistributionMetricLayout";

    private static readonly IReadOnlyList<DrawingSettingsSubCategory> SubCategories = new[]
    {
        new DrawingSettingsSubCategory("Category_Specific", "DistSubPanel_DataAndBinning"),
        new DrawingSettingsSubCategory("Category_Dist_PlotAndColors", "DistSubPanel_PlotAndColors"),
        new DrawingSettingsSubCategory("Category_Dist_CardMetrics", "DistSubPanel_Metrics")
    };

    private sealed class PanelSession
    {
        public ObservableCollection<MetricLayoutRowViewModel> MetricRows { get; } = new();
        public RangeStatsStyleControlsHelper.ColorSession ColorSession { get; } = new();
    }

    private readonly ConditionalWeakTable<Window, PanelSession> _sessions = new();

    public DrawingSettingsWindowHint? WindowHint => null;

    public IReadOnlyList<DrawingSettingsSubCategory> SpecificSubCategories => SubCategories;

    public bool CanHandle(IChartObject drawing) => drawing is DistributionRangeObject;

    public void Activate(Window dialogWindow)
    {
        var genericColorPanel = dialogWindow.FindControl<StackPanel>("GenericColorPanel");
        var thicknessPanel = dialogWindow.FindControl<StackPanel>("ThicknessPanel");
        var distPanel = dialogWindow.FindControl<StackPanel>("DistributionRangePanel");

        if (genericColorPanel != null) genericColorPanel.IsVisible = true;
        if (thicknessPanel != null) thicknessPanel.IsVisible = true;
        if (distPanel != null) distPanel.IsVisible = true;

        var dataModeCombo = dialogWindow.FindControl<ComboBox>("DistDataModeCombo");
        var displayStyleCombo = dialogWindow.FindControl<ComboBox>("DistDisplayStyleCombo");
        var binningRuleCombo = dialogWindow.FindControl<ComboBox>("DistBinningRuleCombo");
        var refDistCombo = dialogWindow.FindControl<ComboBox>("DistReferenceDistCombo");
        var overrideDfCheck = dialogWindow.FindControl<CheckBox>("DistOverrideStudentTCheck");
        var metricList = dialogWindow.FindControl<ItemsControl>("DistMetricLayoutList");
        var resetMetricsBtn = dialogWindow.FindControl<Button>("DistResetMetricsButton");
        var fontColorPicker = dialogWindow.FindControl<ColorPicker>("DistStatsFontColorPicker");
        var resetFontColorBtn = dialogWindow.FindControl<Button>("DistResetStatsFontColorButton");
        var bgColorPicker = dialogWindow.FindControl<ColorPicker>("DistStatsBgColorPicker");
        var resetBgColorBtn = dialogWindow.FindControl<Button>("DistResetStatsBgColorButton");

        var session = _sessions.GetOrCreateValue(dialogWindow);
        if (metricList != null)
        {
            metricList.ItemsSource = session.MetricRows;
        }

        if (distPanel != null && distPanel.Tag is not string)
        {
            distPanel.Tag = "wired";
            ApplyDomainBounds(dialogWindow);
            if (dialogWindow.DataContext is DrawingObjectSettingsViewModel { DistributionDraft: { } draft })
            {
                RangeStatsStyleControlsHelper.Attach(
                    session.ColorSession,
                    fontColorPicker,
                    resetFontColorBtn,
                    bgColorPicker,
                    resetBgColorBtn,
                    argb => draft.StatsFontColorArgb = argb,
                    argb => draft.StatsBackgroundColorArgb = argb);
                // Reset only the preset selector; the manual value and all other draft controls survive.
                distPanel.AddHandler(ComboBox.SelectionChangedEvent, (_, e) =>
                {
                    if (e.Source is ComboBox { Name: "DistPriceSourceCombo" or "DistBinningRuleCombo" or "DistDisplayStyleCombo" or "DistReferenceDistCombo" })
                        draft.ManualChange();
                });
                distPanel.AddHandler(NumericUpDown.ValueChangedEvent, (_, e) =>
                {
                    if (e.Source is NumericUpDown { Name: "DistFixedBinCountSpin" or "DistStudentTDfSpin" or "DistGevShapeSpin" or "DistBandwidthMultSpin" })
                        draft.ManualChange();
                });
                if (overrideDfCheck != null) overrideDfCheck.IsCheckedChanged += (_, _) => draft.ManualChange();

                draft.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is null or nameof(DistributionSettingsDraft.Details) or nameof(DistributionSettingsDraft.PresetIndex))
                    {
                        MetricLayoutListHelper.RefreshAvailability(
                            session.MetricRows,
                            DistributionRangeValues.CanvasCatalog,
                            desc => !desc.IsExtended || draft.Details);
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
                    if (dialogWindow.DataContext is DrawingObjectSettingsViewModel { DistributionDraft: { } draft })
                    {
                        var defaults = CanvasMetricLayoutHelper.CreateDefaultLayout(DistributionRangeValues.CanvasCatalog);
                        MetricLayoutListHelper.PopulateRows(
                            session.MetricRows,
                            defaults,
                            DistributionRangeValues.CanvasCatalog,
                            desc => !desc.IsExtended || draft.Details,
                            () => SyncDraftMetrics(dialogWindow, session));
                        SyncDraftMetrics(dialogWindow, session);
                    }
                };
            }

            if (dataModeCombo != null)
            {
                dataModeCombo.SelectionChanged += (_, _) => UpdateControlStates(dialogWindow);
            }
            if (displayStyleCombo != null)
            {
                displayStyleCombo.SelectionChanged += (_, _) => UpdateControlStates(dialogWindow);
            }
            if (binningRuleCombo != null)
            {
                binningRuleCombo.SelectionChanged += (_, _) => UpdateControlStates(dialogWindow);
            }
            if (refDistCombo != null)
            {
                refDistCombo.SelectionChanged += (_, _) => UpdateControlStates(dialogWindow);
            }
            if (overrideDfCheck != null)
            {
                overrideDfCheck.IsCheckedChanged += (_, _) => UpdateControlStates(dialogWindow);
            }
        }
    }

    public void Populate(Window dialogWindow, IChartObject drawing)
    {
        if (drawing is not DistributionRangeObject dist) return;

        var dataModeCombo = dialogWindow.FindControl<ComboBox>("DistDataModeCombo");
        var priceSourceCombo = dialogWindow.FindControl<ComboBox>("DistPriceSourceCombo");
        var displayStyleCombo = dialogWindow.FindControl<ComboBox>("DistDisplayStyleCombo");
        var binningRuleCombo = dialogWindow.FindControl<ComboBox>("DistBinningRuleCombo");
        var fixedBinSpin = dialogWindow.FindControl<NumericUpDown>("DistFixedBinCountSpin");
        var refDistCombo = dialogWindow.FindControl<ComboBox>("DistReferenceDistCombo");
        var overrideDfCheck = dialogWindow.FindControl<CheckBox>("DistOverrideStudentTCheck");
        var studentTDfSpin = dialogWindow.FindControl<NumericUpDown>("DistStudentTDfSpin");
        var gevShapeSpin = dialogWindow.FindControl<NumericUpDown>("DistGevShapeSpin");
        var bwMultSpin = dialogWindow.FindControl<NumericUpDown>("DistBandwidthMultSpin");
        var includeKdeCheck = dialogWindow.FindControl<CheckBox>("DistIncludeKdeCheck");
        var showStatsCheck = dialogWindow.FindControl<CheckBox>("DistShowStatsLabelCheck");
        var refLineCombo = dialogWindow.FindControl<ComboBox>("DistReferenceLineModeCombo");
        var plotRatioSpin = dialogWindow.FindControl<NumericUpDown>("DistPlotHeightRatioSpin");
        var barColorPicker = dialogWindow.FindControl<ColorPicker>("DistBarColorPicker");
        var barOpacitySpin = dialogWindow.FindControl<NumericUpDown>("DistBarOpacitySpin");
        var kdeColorPicker = dialogWindow.FindControl<ColorPicker>("DistKdeColorPicker");
        var refColorPicker = dialogWindow.FindControl<ColorPicker>("DistRefColorPicker");
        var fillColorPicker = dialogWindow.FindControl<ColorPicker>("DistFillColorPicker");
        var fillOpacitySpin = dialogWindow.FindControl<NumericUpDown>("DistFillOpacitySpin");
        var rtlCheck = dialogWindow.FindControl<CheckBox>("DistRightToLeftCheck");
        var lockRangeCheck = dialogWindow.FindControl<CheckBox>("DistLockRangeCheck");
        var rangeBarsSpin = dialogWindow.FindControl<NumericUpDown>("DistRangeBarsSpin");

        if (dataModeCombo != null) dataModeCombo.SelectedIndex = (int)dist.DataMode;
        if (priceSourceCombo != null) priceSourceCombo.SelectedIndex = PriceDataHelper.GetPriceTypeIndex(dist.PriceSource);
        if (displayStyleCombo != null) displayStyleCombo.SelectedIndex = (int)dist.DisplayStyle;
        if (binningRuleCombo != null) binningRuleCombo.SelectedIndex = (int)dist.BinningRule;
        if (fixedBinSpin != null) fixedBinSpin.Value = Math.Clamp(dist.FixedBinCount, DistributionRangeParameters.MinFixedBinCount, DistributionRangeParameters.MaxFixedBinCount);
        if (refDistCombo != null) refDistCombo.SelectedIndex = (int)dist.ReferenceDistribution;
        if (overrideDfCheck != null) overrideDfCheck.IsChecked = dist.OverrideStudentTDegreesOfFreedom;
        if (studentTDfSpin != null) studentTDfSpin.Value = DistributionRangeParameters.ClampStudentTDegreesOfFreedom(dist.StudentTDegreesOfFreedom);
        if (gevShapeSpin != null) gevShapeSpin.Value = DistributionRangeParameters.ClampGevShapeParameter(dist.GevShapeParameter);
        if (bwMultSpin != null) bwMultSpin.Value = IndicatorCalculationHelper.ToDecimalOrNull(Math.Clamp(dist.BandwidthMultiplier, DistributionRangeParameters.MinBandwidthMultiplier, DistributionRangeParameters.MaxBandwidthMultiplier)) ?? IndicatorCalculationHelper.ToDecimalOrNull(DistributionRangeParameters.DefaultBandwidthMultiplier) ?? 1.0m;
        if (includeKdeCheck != null) includeKdeCheck.IsChecked = dist.IncludeKde;
        if (showStatsCheck != null) showStatsCheck.IsChecked = dist.ShowStatsLabel;
        if (refLineCombo != null) refLineCombo.SelectedIndex = (int)dist.ReferenceLineMode;
        if (plotRatioSpin != null) plotRatioSpin.Value = IndicatorCalculationHelper.ToDecimalOrNull(Math.Clamp(dist.PlotHeightRatio, DistributionRangeObject.MinPlotHeightRatio, DistributionRangeObject.MaxPlotHeightRatio)) ?? IndicatorCalculationHelper.ToDecimalOrNull(DistributionRangeObject.DefaultPlotHeightRatio) ?? 0.45m;
        if (barColorPicker != null) barColorPicker.Color = dist.BarColor;
        if (barOpacitySpin != null) barOpacitySpin.Value = IndicatorCalculationHelper.ToDecimalOrNull(Math.Clamp(dist.BarOpacity * DistributionRangeObject.MaxOpacityPercent, DistributionRangeObject.MinOpacityPercent, DistributionRangeObject.MaxOpacityPercent)) ?? DistributionRangeObject.DefaultBarOpacityPercent;
        if (kdeColorPicker != null) kdeColorPicker.Color = dist.KdeColor;
        if (refColorPicker != null) refColorPicker.Color = dist.ReferenceCurveColor;
        if (fillColorPicker != null) fillColorPicker.Color = dist.FillColor;
        if (fillOpacitySpin != null) fillOpacitySpin.Value = Math.Clamp(dist.FillOpacity, DistributionRangeObject.MinOpacityPercent, DistributionRangeObject.MaxOpacityPercent);
        if (rtlCheck != null) rtlCheck.IsChecked = dist.RightToLeft;
        if (lockRangeCheck != null) lockRangeCheck.IsChecked = dist.LockRange;
        if (rangeBarsSpin != null && dist.RangeBars > 0) rangeBarsSpin.Value = dist.RangeBars;

        var session = _sessions.GetOrCreateValue(dialogWindow);
        var draft = (dialogWindow.DataContext as DrawingObjectSettingsViewModel)?.DistributionDraft;
        RangeStatsStyleControlsHelper.Populate(
            session.ColorSession,
            dialogWindow.FindControl<ColorPicker>("DistStatsFontColorPicker"),
            dialogWindow.FindControl<Button>("DistResetStatsFontColorButton"),
            dialogWindow.FindControl<ColorPicker>("DistStatsBgColorPicker"),
            dialogWindow.FindControl<Button>("DistResetStatsBgColorButton"),
            draft?.StatsFontColorArgb ?? dist.StatsFontColorArgb,
            draft?.StatsBackgroundColorArgb ?? dist.StatsBackgroundColorArgb);

        bool showExtended = draft?.Details ?? dist.ShowExtendedStatistics;
        MetricLayoutListHelper.PopulateRows(
            session.MetricRows,
            dist.MetricLayout,
            DistributionRangeValues.CanvasCatalog,
            desc => !desc.IsExtended || showExtended,
            () => SyncDraftMetrics(dialogWindow, session));

        UpdateControlStates(dialogWindow);
    }

    public void Commit(Window dialogWindow, IChartObject drawing)
    {
        if (drawing is not DistributionRangeObject dist) return;

        var dataModeCombo = dialogWindow.FindControl<ComboBox>("DistDataModeCombo");
        var priceSourceCombo = dialogWindow.FindControl<ComboBox>("DistPriceSourceCombo");
        var displayStyleCombo = dialogWindow.FindControl<ComboBox>("DistDisplayStyleCombo");
        var binningRuleCombo = dialogWindow.FindControl<ComboBox>("DistBinningRuleCombo");
        var fixedBinSpin = dialogWindow.FindControl<NumericUpDown>("DistFixedBinCountSpin");
        var refDistCombo = dialogWindow.FindControl<ComboBox>("DistReferenceDistCombo");
        var overrideDfCheck = dialogWindow.FindControl<CheckBox>("DistOverrideStudentTCheck");
        var studentTDfSpin = dialogWindow.FindControl<NumericUpDown>("DistStudentTDfSpin");
        var gevShapeSpin = dialogWindow.FindControl<NumericUpDown>("DistGevShapeSpin");
        var bwMultSpin = dialogWindow.FindControl<NumericUpDown>("DistBandwidthMultSpin");
        var includeKdeCheck = dialogWindow.FindControl<CheckBox>("DistIncludeKdeCheck");
        var showStatsCheck = dialogWindow.FindControl<CheckBox>("DistShowStatsLabelCheck");
        var refLineCombo = dialogWindow.FindControl<ComboBox>("DistReferenceLineModeCombo");
        var plotRatioSpin = dialogWindow.FindControl<NumericUpDown>("DistPlotHeightRatioSpin");
        var barColorPicker = dialogWindow.FindControl<ColorPicker>("DistBarColorPicker");
        var barOpacitySpin = dialogWindow.FindControl<NumericUpDown>("DistBarOpacitySpin");
        var kdeColorPicker = dialogWindow.FindControl<ColorPicker>("DistKdeColorPicker");
        var refColorPicker = dialogWindow.FindControl<ColorPicker>("DistRefColorPicker");
        var fillColorPicker = dialogWindow.FindControl<ColorPicker>("DistFillColorPicker");
        var fillOpacitySpin = dialogWindow.FindControl<NumericUpDown>("DistFillOpacitySpin");
        var rtlCheck = dialogWindow.FindControl<CheckBox>("DistRightToLeftCheck");
        var lockRangeCheck = dialogWindow.FindControl<CheckBox>("DistLockRangeCheck");
        var rangeBarsSpin = dialogWindow.FindControl<NumericUpDown>("DistRangeBarsSpin");

        var parameters = dist.GetParameters();
        if (dataModeCombo != null && dataModeCombo.SelectedIndex >= 0 && Enum.IsDefined(typeof(DistributionDataMode), dataModeCombo.SelectedIndex))
        {
            parameters = parameters with { DataMode = (DistributionDataMode)dataModeCombo.SelectedIndex };
        }
        if (priceSourceCombo != null && priceSourceCombo.SelectedIndex >= 0)
        {
            parameters = parameters with { PriceSource = PriceDataHelper.GetPriceTypeByIndex(priceSourceCombo.SelectedIndex) };
        }
        if (displayStyleCombo != null && displayStyleCombo.SelectedIndex >= 0 && Enum.IsDefined(typeof(DistributionDisplayStyle), displayStyleCombo.SelectedIndex))
        {
            dist.DisplayStyle = (DistributionDisplayStyle)displayStyleCombo.SelectedIndex;
        }
        if (binningRuleCombo != null && binningRuleCombo.SelectedIndex >= 0 && Enum.IsDefined(typeof(DistributionBinningRule), binningRuleCombo.SelectedIndex))
        {
            parameters = parameters with { BinningRule = (DistributionBinningRule)binningRuleCombo.SelectedIndex };
        }
        if (fixedBinSpin?.Value != null)
        {
            parameters = parameters with { FixedBinCount = Math.Clamp((int)fixedBinSpin.Value, DistributionRangeParameters.MinFixedBinCount, DistributionRangeParameters.MaxFixedBinCount) };
        }
        if (refDistCombo != null && refDistCombo.SelectedIndex >= 0 && Enum.IsDefined(typeof(ReferenceDistributionType), refDistCombo.SelectedIndex))
        {
            parameters = parameters with { ReferenceDistribution = (ReferenceDistributionType)refDistCombo.SelectedIndex };
        }
        if (overrideDfCheck?.IsChecked != null)
        {
            parameters = parameters with { OverrideStudentTDegreesOfFreedom = overrideDfCheck.IsChecked.Value };
        }
        if (studentTDfSpin?.Value is decimal dfValue)
        {
            parameters = parameters with { StudentTDegreesOfFreedom = DistributionRangeParameters.ClampStudentTDegreesOfFreedom(dfValue) };
        }
        if (gevShapeSpin?.Value is decimal xiValue)
        {
            parameters = parameters with { GevShapeParameter = DistributionRangeParameters.ClampGevShapeParameter(xiValue) };
        }
        if (bwMultSpin?.Value != null)
        {
            parameters = parameters with { BandwidthMultiplier = Math.Clamp((double)bwMultSpin.Value, DistributionRangeParameters.MinBandwidthMultiplier, DistributionRangeParameters.MaxBandwidthMultiplier) };
        }
        if (includeKdeCheck?.IsChecked != null) parameters = parameters with { IncludeKde = includeKdeCheck.IsChecked.Value };
        bool showStatsLabel = showStatsCheck?.IsChecked ?? dist.ShowStatsLabel;
        DistributionReferenceLineMode refLineMode = refLineCombo != null && refLineCombo.SelectedIndex >= 0 && Enum.IsDefined(typeof(DistributionReferenceLineMode), refLineCombo.SelectedIndex)
            ? (DistributionReferenceLineMode)refLineCombo.SelectedIndex
            : dist.ReferenceLineMode;

        if (plotRatioSpin?.Value != null) dist.PlotHeightRatio = Math.Clamp((double)plotRatioSpin.Value, DistributionRangeObject.MinPlotHeightRatio, DistributionRangeObject.MaxPlotHeightRatio);
        if (barColorPicker != null) dist.BarColor = barColorPicker.Color;
        if (barOpacitySpin?.Value != null) dist.BarOpacity = Math.Clamp((double)barOpacitySpin.Value / DistributionRangeObject.MaxOpacityPercent, 0.0, 1.0);
        if (kdeColorPicker != null) dist.KdeColor = kdeColorPicker.Color;
        if (refColorPicker != null) dist.ReferenceCurveColor = refColorPicker.Color;
        if (fillColorPicker != null) dist.FillColor = fillColorPicker.Color;
        if (fillOpacitySpin?.Value != null) dist.FillOpacity = Math.Clamp((int)fillOpacitySpin.Value, DistributionRangeObject.MinOpacityPercent, DistributionRangeObject.MaxOpacityPercent);
        if (rtlCheck?.IsChecked != null) dist.RightToLeft = rtlCheck.IsChecked.Value;
        if (lockRangeCheck?.IsChecked != null) dist.LockRange = lockRangeCheck.IsChecked.Value;
        int? targetRangeBars = rangeBarsSpin?.Value is decimal rangeBars ? (int)rangeBars : null;

        if (_sessions.TryGetValue(dialogWindow, out var session))
        {
            SyncDraftMetrics(dialogWindow, session);
        }

        if (dialogWindow.DataContext is DrawingObjectSettingsViewModel { DistributionDraft: { } draft })
        {
            draft.ReferenceLineMode = refLineMode;
            draft.Commit(dist, parameters, targetRangeBars);
        }
        else
        {
            dist.ApplySettings(parameters, showStatsLabel, targetRangeBars, refLineMode);
        }
    }

    private static void SyncDraftMetrics(Window dialogWindow, PanelSession session)
    {
        if (dialogWindow.DataContext is DrawingObjectSettingsViewModel { DistributionDraft: { } draft })
        {
            draft.SetMetricLayout(MetricLayoutListHelper.ExportRecords(session.MetricRows));
        }
    }

    internal static void UpdateControlStates(Window dialogWindow)
    {
        var dataModeCombo = dialogWindow.FindControl<ComboBox>("DistDataModeCombo");
        var priceSourceCombo = dialogWindow.FindControl<ComboBox>("DistPriceSourceCombo");
        var displayStyleCombo = dialogWindow.FindControl<ComboBox>("DistDisplayStyleCombo");
        var horizontalItem = dialogWindow.FindControl<ComboBoxItem>("DistHorizontalProfileItem");
        var styleHintText = dialogWindow.FindControl<TextBlock>("DistDisplayStyleHintText");
        var binningRuleCombo = dialogWindow.FindControl<ComboBox>("DistBinningRuleCombo");
        var fixedBinSpin = dialogWindow.FindControl<NumericUpDown>("DistFixedBinCountSpin");
        var refDistCombo = dialogWindow.FindControl<ComboBox>("DistReferenceDistCombo");
        var overrideDfCheck = dialogWindow.FindControl<CheckBox>("DistOverrideStudentTCheck");
        var studentTDfSpin = dialogWindow.FindControl<NumericUpDown>("DistStudentTDfSpin");
        var gevShapeSpin = dialogWindow.FindControl<NumericUpDown>("DistGevShapeSpin");
        var rtlCheck = dialogWindow.FindControl<CheckBox>("DistRightToLeftCheck");
        var refLineCombo = dialogWindow.FindControl<ComboBox>("DistReferenceLineModeCombo");

        bool isPriceMode = dataModeCombo?.SelectedIndex == (int)DistributionDataMode.Price;
        bool isHorizontalStyle = displayStyleCombo?.SelectedIndex == (int)DistributionDisplayStyle.HorizontalPriceProfile;

        if (priceSourceCombo != null) priceSourceCombo.IsEnabled = isPriceMode;
        if (horizontalItem != null) horizontalItem.IsEnabled = isPriceMode;
        if (styleHintText != null) styleHintText.IsVisible = !isPriceMode && (isHorizontalStyle || horizontalItem != null);
        if (rtlCheck != null) rtlCheck.IsEnabled = isHorizontalStyle && isPriceMode;
        if (refLineCombo != null) refLineCombo.IsEnabled = !isHorizontalStyle;

        if (fixedBinSpin != null)
        {
            fixedBinSpin.IsEnabled = binningRuleCombo?.SelectedIndex == (int)DistributionBinningRule.FixedCount;
        }

        int refIdx = refDistCombo?.SelectedIndex ?? -1;
        bool isStudentT = refIdx == (int)ReferenceDistributionType.StudentT;
        bool isGev = refIdx == (int)ReferenceDistributionType.Gev;
        bool overrideDf = overrideDfCheck?.IsChecked == true;

        if (overrideDfCheck != null) overrideDfCheck.IsEnabled = isStudentT;
        if (studentTDfSpin != null) studentTDfSpin.IsEnabled = isStudentT && overrideDf;
        if (gevShapeSpin != null) gevShapeSpin.IsEnabled = isGev;
    }

    private static void ApplyDomainBounds(Window dialogWindow)
    {
        ConfigureDecimalSpin(dialogWindow.FindControl<NumericUpDown>("DistFixedBinCountSpin"), DistributionRangeParameters.MinFixedBinCount, DistributionRangeParameters.MaxFixedBinCount);
        ConfigureDecimalSpin(dialogWindow.FindControl<NumericUpDown>("DistStudentTDfSpin"), DistributionRangeParameters.MinStudentTDegreesOfFreedom, DistributionRangeParameters.MaxStudentTDegreesOfFreedom);
        ConfigureDecimalSpin(dialogWindow.FindControl<NumericUpDown>("DistGevShapeSpin"), DistributionRangeParameters.MinGevShapeParameter, DistributionRangeParameters.MaxGevShapeParameter);
        ConfigureDecimalSpin(
            dialogWindow.FindControl<NumericUpDown>("DistBandwidthMultSpin"),
            IndicatorCalculationHelper.ToDecimalOrNull(DistributionRangeParameters.MinBandwidthMultiplier) ?? 0.25m,
            IndicatorCalculationHelper.ToDecimalOrNull(DistributionRangeParameters.MaxBandwidthMultiplier) ?? 4.0m);
        ConfigureDecimalSpin(
            dialogWindow.FindControl<NumericUpDown>("DistPlotHeightRatioSpin"),
            IndicatorCalculationHelper.ToDecimalOrNull(DistributionRangeObject.MinPlotHeightRatio) ?? 0.15m,
            IndicatorCalculationHelper.ToDecimalOrNull(DistributionRangeObject.MaxPlotHeightRatio) ?? 0.90m);
        ConfigureDecimalSpin(dialogWindow.FindControl<NumericUpDown>("DistBarOpacitySpin"), DistributionRangeObject.MinOpacityPercent, DistributionRangeObject.MaxOpacityPercent);
        ConfigureDecimalSpin(dialogWindow.FindControl<NumericUpDown>("DistFillOpacitySpin"), DistributionRangeObject.MinOpacityPercent, DistributionRangeObject.MaxOpacityPercent);
    }

    private static void ConfigureDecimalSpin(NumericUpDown? spin, decimal min, decimal max)
    {
        if (spin == null) return;
        spin.Minimum = min;
        spin.Maximum = max;
    }
}

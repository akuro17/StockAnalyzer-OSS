using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Tests.Drawing;
using SkiaSharp;
using VectorPathObject = StockAnalyzer.Avalonia.Drawing.Objects.VectorPathObject;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using InformationObject = StockAnalyzer.Avalonia.Drawing.Objects.InformationObject;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// Regression coverage for the narrow-ColorPicker fix request: ThicknessPanel (and thus
/// ThicknessSpin) is hidden for CalloutObject/TextObject, so the width-sync handler must not
/// depend on ThicknessSpin's Bounds to stretch ColorPickers to the dialog's full content width.
/// </summary>
public class DrawingSettingsDialogTests
{
    // Mirrors the production DI wiring in ServiceCollectionExtensions.AddCommonServices, so these
    // tests exercise the same registry-driven path production code uses for each migrated tool.
    private static IDrawingSettingsPanelRegistry CreateRegistry()
    {
        var registry = new DrawingSettingsPanelRegistry();
        registry.Register(new LineTextSettingsPanelDefinition());
        registry.Register(new TextSettingsPanelDefinition());
        registry.Register(new PriceLabelSettingsPanelDefinition());
        registry.Register(new HorizontalLineSettingsPanelDefinition());
        registry.Register(new TrendLineSettingsPanelDefinition());
        registry.Register(new NurbsTrendCurveSettingsPanelDefinition());
        registry.Register(new NurbsConicShapeSettingsPanelDefinition());
        registry.Register(new NurbsWeightedCurveSettingsPanelDefinition());
        registry.Register(new FixedRangeVolumeProfileSettingsPanelDefinition());
        registry.Register(new DistributionRangeSettingsPanelDefinition());
        registry.Register(new RangeRegimeDiagnosticCardSettingsPanelDefinition());
        registry.Register(new AnchoredVwapSettingsPanelDefinition());
        registry.Register(new BarPatternSettingsPanelDefinition());
        registry.Register(new GeometricPatternSettingsPanelDefinition());
        registry.Register(new HarmonicPatternSettingsPanelDefinition());
        registry.Register(new AutoElliottWaveSettingsPanelDefinition());
        registry.Register(new LongShortPositionSettingsPanelDefinition());
        registry.Register(new PolylineSettingsPanelDefinition());
        registry.Register(new RangeSplineSettingsPanelDefinition());
        registry.Register(new DtwProjectionSettingsPanelDefinition());
        registry.Register(new KalmanFilterProjectionSettingsPanelDefinition());
        registry.Register(new ClothoidCurveProjectionSettingsPanelDefinition());
        registry.Register(new ClothoidArrowSettingsPanelDefinition());
        registry.Register(new ClothoidZoneSettingsPanelDefinition());
        registry.Register(new FftProjectionSettingsPanelDefinition());
        registry.Register(new HmmProjectionSettingsPanelDefinition());
        registry.Register(new PearsonProjectionSettingsPanelDefinition());
        registry.Register(new FrechetProjectionSettingsPanelDefinition());
        registry.Register(new SsaProjectionSettingsPanelDefinition());
        registry.Register(new CatenaryCurveSettingsPanelDefinition());
        registry.Register(new EllipseSettingsPanelDefinition());
        registry.Register(new EllipseAnnulusSettingsPanelDefinition());
        registry.Register(new IconSettingsPanelDefinition());
        registry.Register(new InformationSettingsPanelDefinition());
        return registry;
    }

    [AvaloniaFact]
    public void ColorPickers_StretchToFullContentWidth_ForCalloutObject_WithThicknessPanelHidden()
    {
        var callout = new CalloutObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now, 110m));

        var dialog = new DrawingSettingsDialog(callout, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var borderColorPicker = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var backgroundColorPicker = dialog.FindControl<ColorPicker>("TextBackgroundColorPicker");

            Assert.NotNull(contentPanel);
            Assert.NotNull(borderColorPicker);
            Assert.NotNull(backgroundColorPicker);
            Assert.True(contentPanel!.Bounds.Width > 0);

            Assert.Equal(50, borderColorPicker!.Width);
            Assert.Equal(50, backgroundColorPicker!.Width);
            Assert.Equal(28, borderColorPicker.Height);
            Assert.Equal(28, backgroundColorPicker.Height);
        }
        finally
        {
            dialog.Close();
            callout.Dispose();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_DtwProjectionObject_OpenAndClose()
    {
        var dtw = new StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject();
        dtw.Points.Add(new ChartPoint(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m));
        dtw.Points.Add(new ChartPoint(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), 110m));
        dtw.ProjectedPath.Add(new StockAnalyzer.Core.Models.Point(1000, 105.0));
        dtw.MatchedStartTime = new DateTime(2024, 1, 3, 0, 0, 0, DateTimeKind.Utc);
        dtw.MatchedEndTime = new DateTime(2024, 1, 8, 0, 0, 0, DateTimeKind.Utc);

        var manager = new ChartObjectManager();
        manager.AddObject(dtw);
        var history = new StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        var session = new StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        using var coordinator = new StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(manager, history, session);

        var dialog = new DrawingSettingsDialog(dtw, CreateRegistry(), onApply: null, coordinator: coordinator);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            dialog.Close();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_FftProjectionObject_OpenAndClose()
    {
        var fft = new StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject();
        fft.Points.Add(new ChartPoint(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m));
        fft.Points.Add(new ChartPoint(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), 110m));

        var manager = new ChartObjectManager();
        manager.AddObject(fft);
        var history = new StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        var session = new StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        using var coordinator = new StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(manager, history, session);

        var dialog = new DrawingSettingsDialog(fft, CreateRegistry(), onApply: null, coordinator: coordinator);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            dialog.Close();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_HmmProjectionObject_OpenAndClose()
    {
        var hmm = new StockAnalyzer.Avalonia.Drawing.Objects.HmmProjectionObject();
        hmm.Points.Add(new ChartPoint(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m));
        hmm.Points.Add(new ChartPoint(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), 110m));

        var manager = new ChartObjectManager();
        manager.AddObject(hmm);
        var history = new StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        var session = new StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        using var coordinator = new StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(manager, history, session);

        var dialog = new DrawingSettingsDialog(hmm, CreateRegistry(), onApply: null, coordinator: coordinator);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            dialog.Close();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_PearsonProjectionObject_OpenAndClose()
    {
        var pearson = new StockAnalyzer.Avalonia.Drawing.Objects.PearsonProjectionObject();
        pearson.Points.Add(new ChartPoint(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m));
        pearson.Points.Add(new ChartPoint(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), 110m));

        var manager = new ChartObjectManager();
        manager.AddObject(pearson);
        var history = new StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        var session = new StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        using var coordinator = new StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(manager, history, session);

        var dialog = new DrawingSettingsDialog(pearson, CreateRegistry(), onApply: null, coordinator: coordinator);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            dialog.Close();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_SsaProjectionObject_OpenAndClose()
    {
        var ssa = new StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject();
        ssa.Points.Add(new ChartPoint(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m));
        ssa.Points.Add(new ChartPoint(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), 110m));

        var manager = new ChartObjectManager();
        manager.AddObject(ssa);
        var history = new StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        var session = new StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        using var coordinator = new StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(manager, history, session);

        var dialog = new DrawingSettingsDialog(ssa, CreateRegistry(), onApply: null, coordinator: coordinator);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            dialog.Close();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_Dtw_WithFftPresent_OpenAndClose()
    {
        var dtw = new StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject();
        dtw.Points.Add(new ChartPoint(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m));
        dtw.Points.Add(new ChartPoint(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), 110m));

        var fft = new StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject();
        fft.Points.Add(new ChartPoint(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m));
        fft.Points.Add(new ChartPoint(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), 110m));

        var manager = new ChartObjectManager();
        manager.AddObject(dtw);
        manager.AddObject(fft);

        var history = new StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        var session = new StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(new DrawingDocumentKey("TEST", TimeframeType.Daily));
        using var coordinator = new StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(manager, history, session);

        var dialog = new DrawingSettingsDialog(dtw, CreateRegistry(), onApply: null, coordinator: coordinator);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            dialog.Close();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void LineTextPanel_BindsTopAndBottomGroupsIndependently_ForLineTextObject()
    {
        var lineText = new LineTextObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m))
        {
            TopText = "Resistance",
            TopFontSize = 18,
            TopAlignment = TextHorizontalAlignment.Left,
            TopOffsetPx = 15,
            TopTextColor = Colors.Red,
            TopRotationMode = TextRotationMode.FollowLine,
            TopTextReverseOrder = true,
            TopTextOrientationOverride = TextManualOrientation.Rotate180,
            TopPositionFixed = true,
            TopPositionLocked = true,
            TopExtendBeyondLine = true,
            BottomText = "-2.5%",
            BottomFontSize = 9,
            BottomAlignment = TextHorizontalAlignment.Right,
            BottomOffsetPx = 4,
            BottomTextColor = Colors.Blue,
            BottomRotationMode = TextRotationMode.AlwaysUpright,
            BottomTextReverseOrder = false,
            BottomTextOrientationOverride = TextManualOrientation.Mirror,
            BottomPositionFixed = false,
            BottomPositionLocked = false,
            BottomExtendBeyondLine = false,
            IsTransparent = true
        };

        var dialog = new DrawingSettingsDialog(lineText, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var panel = dialog.FindControl<StackPanel>("LineTextPanel");
            Assert.NotNull(panel);
            Assert.True(panel!.IsVisible);

            var transparentCheck = dialog.FindControl<CheckBox>("LineTextTransparentCheck");
            var topTextBox = dialog.FindControl<TextBox>("LineTextTopTextBox");
            var topFontSizeSpin = dialog.FindControl<NumericUpDown>("LineTextTopFontSizeSpin");
            var topAlignmentCombo = dialog.FindControl<ComboBox>("LineTextTopAlignmentCombo");
            var topOffsetSpin = dialog.FindControl<NumericUpDown>("LineTextTopOffsetSpin");
            var topColorPicker = dialog.FindControl<ColorPicker>("LineTextTopColorPicker");
            var topRotationCombo = dialog.FindControl<ComboBox>("LineTextTopRotationCombo");
            var topReverseOrderCheck = dialog.FindControl<CheckBox>("LineTextTopReverseOrderCheck");
            var topOrientationCombo = dialog.FindControl<ComboBox>("LineTextTopOrientationCombo");
            var topPositionFixedCheck = dialog.FindControl<CheckBox>("LineTextTopPositionFixedCheck");
            var topPositionLockedCheck = dialog.FindControl<CheckBox>("LineTextTopPositionLockedCheck");
            var topExtendBeyondLineCheck = dialog.FindControl<CheckBox>("LineTextTopExtendBeyondLineCheck");
            var bottomTextBox = dialog.FindControl<TextBox>("LineTextBottomTextBox");
            var bottomFontSizeSpin = dialog.FindControl<NumericUpDown>("LineTextBottomFontSizeSpin");
            var bottomAlignmentCombo = dialog.FindControl<ComboBox>("LineTextBottomAlignmentCombo");
            var bottomOffsetSpin = dialog.FindControl<NumericUpDown>("LineTextBottomOffsetSpin");
            var bottomColorPicker = dialog.FindControl<ColorPicker>("LineTextBottomColorPicker");
            var bottomRotationCombo = dialog.FindControl<ComboBox>("LineTextBottomRotationCombo");
            var bottomReverseOrderCheck = dialog.FindControl<CheckBox>("LineTextBottomReverseOrderCheck");
            var bottomOrientationCombo = dialog.FindControl<ComboBox>("LineTextBottomOrientationCombo");
            var bottomPositionFixedCheck = dialog.FindControl<CheckBox>("LineTextBottomPositionFixedCheck");
            var bottomPositionLockedCheck = dialog.FindControl<CheckBox>("LineTextBottomPositionLockedCheck");
            var bottomExtendBeyondLineCheck = dialog.FindControl<CheckBox>("LineTextBottomExtendBeyondLineCheck");

            Assert.True(transparentCheck?.IsChecked);

            Assert.Equal("Resistance", topTextBox?.Text);
            Assert.Equal(18m, topFontSizeSpin?.Value);
            Assert.Equal((int)TextHorizontalAlignment.Left, topAlignmentCombo?.SelectedIndex);
            Assert.Equal(15m, topOffsetSpin?.Value);
            Assert.Equal(Colors.Red, topColorPicker?.Color);
            Assert.Equal((int)TextRotationMode.FollowLine, topRotationCombo?.SelectedIndex);
            Assert.True(topReverseOrderCheck?.IsChecked);
            Assert.Equal((int)TextManualOrientation.Rotate180, topOrientationCombo?.SelectedIndex);
            Assert.True(topPositionFixedCheck?.IsChecked);
            Assert.True(topPositionLockedCheck?.IsChecked);
            Assert.True(topExtendBeyondLineCheck?.IsChecked);

            Assert.Equal("-2.5%", bottomTextBox?.Text);
            Assert.Equal(9m, bottomFontSizeSpin?.Value);
            Assert.Equal((int)TextHorizontalAlignment.Right, bottomAlignmentCombo?.SelectedIndex);
            Assert.Equal(4m, bottomOffsetSpin?.Value);
            Assert.Equal(Colors.Blue, bottomColorPicker?.Color);
            Assert.Equal((int)TextRotationMode.AlwaysUpright, bottomRotationCombo?.SelectedIndex);
            Assert.False(bottomReverseOrderCheck?.IsChecked);
            Assert.Equal((int)TextManualOrientation.Mirror, bottomOrientationCombo?.SelectedIndex);
            Assert.False(bottomPositionFixedCheck?.IsChecked);
            Assert.False(bottomPositionLockedCheck?.IsChecked);
            Assert.False(bottomExtendBeyondLineCheck?.IsChecked);
        }
        finally
        {
            dialog.Close();
            lineText.Dispose();
        }
    }

    [AvaloniaFact]
    public void LineTextPanel_RotationCombos_OfferFollowLineAutoFlip_AsAThirdOption()
    {
        var lineText = new LineTextObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m))
        {
            TopRotationMode = TextRotationMode.FollowLineAutoFlip,
            BottomRotationMode = TextRotationMode.FollowLineAutoFlip
        };

        var dialog = new DrawingSettingsDialog(lineText, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var topRotationCombo = dialog.FindControl<ComboBox>("LineTextTopRotationCombo");
            var bottomRotationCombo = dialog.FindControl<ComboBox>("LineTextBottomRotationCombo");

            // The existing two options (Follow Line = 0, Always Upright = 1) must keep their index,
            // so saved shapes created before this option existed keep loading correctly.
            Assert.Equal(3, topRotationCombo?.Items.Count);
            Assert.Equal(3, bottomRotationCombo?.Items.Count);

            Assert.Equal((int)TextRotationMode.FollowLineAutoFlip, topRotationCombo?.SelectedIndex);
            Assert.Equal((int)TextRotationMode.FollowLineAutoFlip, bottomRotationCombo?.SelectedIndex);
        }
        finally
        {
            dialog.Close();
            lineText.Dispose();
        }
    }

    [AvaloniaFact]
    public void LineTextPanel_OrientationCombos_OfferThreeOptions_WithDefaultAtIndexZero()
    {
        var lineText = new LineTextObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m))
        {
            TopTextOrientationOverride = TextManualOrientation.Mirror,
            BottomTextOrientationOverride = TextManualOrientation.Rotate180
        };

        var dialog = new DrawingSettingsDialog(lineText, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var topOrientationCombo = dialog.FindControl<ComboBox>("LineTextTopOrientationCombo");
            var bottomOrientationCombo = dialog.FindControl<ComboBox>("LineTextBottomOrientationCombo");

            Assert.Equal(3, topOrientationCombo?.Items.Count);
            Assert.Equal(3, bottomOrientationCombo?.Items.Count);

            Assert.Equal((int)TextManualOrientation.Mirror, topOrientationCombo?.SelectedIndex);
            Assert.Equal((int)TextManualOrientation.Rotate180, bottomOrientationCombo?.SelectedIndex);
            Assert.Equal(0, (int)TextManualOrientation.Default);
        }
        finally
        {
            dialog.Close();
            lineText.Dispose();
        }
    }

    [AvaloniaFact]
    public void LineTextPanel_BindsTopAndBottomGroups_ForCurveLineTextObject_SharingTheSamePanel()
    {
        // CurveLineTextObject implements the same ILineTextAnnotatedObject contract as
        // LineTextObject, so it must reuse the identical LineTextPanel and controls (DRY) rather
        // than needing its own duplicate panel.
        var curve = new CurveLineTextObject(new[]
        {
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m),
            new ChartPoint(DateTime.Now.AddDays(2), 105m)
        })
        {
            TopText = "Breakout",
            TopFontSize = 20,
            BottomText = "Support",
            BottomFontSize = 11
        };

        var dialog = new DrawingSettingsDialog(curve, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var panel = dialog.FindControl<StackPanel>("LineTextPanel");
            Assert.NotNull(panel);
            Assert.True(panel!.IsVisible);

            var topTextBox = dialog.FindControl<TextBox>("LineTextTopTextBox");
            var topFontSizeSpin = dialog.FindControl<NumericUpDown>("LineTextTopFontSizeSpin");
            var bottomTextBox = dialog.FindControl<TextBox>("LineTextBottomTextBox");
            var bottomFontSizeSpin = dialog.FindControl<NumericUpDown>("LineTextBottomFontSizeSpin");

            Assert.Equal("Breakout", topTextBox?.Text);
            Assert.Equal(20m, topFontSizeSpin?.Value);
            Assert.Equal("Support", bottomTextBox?.Text);
            Assert.Equal(11m, bottomFontSizeSpin?.Value);
        }
        finally
        {
            dialog.Close();
            curve.Dispose();
        }
    }

    [AvaloniaFact]
    public void NurbsWeightedCurvePanel_BindsPerTypeLabelRangeAndValue_ForHyperbolaAndConicArc()
    {
        // NurbsHyperbolaObject and NurbsConicArcObject both implement INurbsWeightedCurveObject, so
        // they must reuse the identical NurbsWeightedCurvePanel/NurbsWeightedCurveWeightSpin
        // controls (DRY) while each still gets its own label text, Min/Max/Increment/FormatString,
        // and current Weight value populated dynamically from the concrete object.
        var start = new ChartPoint(DateTime.Now, 100m);
        var vertex = new ChartPoint(DateTime.Now.AddDays(1), 110m);
        var end = new ChartPoint(DateTime.Now.AddDays(2), 105m);

        var hyperbola = new NurbsHyperbolaObject(start, vertex, end) { Weight = 5.0 };
        var hyperbolaDialog = new DrawingSettingsDialog(hyperbola, CreateRegistry());
        try
        {
            hyperbolaDialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var panel = hyperbolaDialog.FindControl<StackPanel>("NurbsWeightedCurvePanel");
            var label = hyperbolaDialog.FindControl<TextBlock>("NurbsWeightedCurveWeightLabel");
            var weightSpin = hyperbolaDialog.FindControl<NumericUpDown>("NurbsWeightedCurveWeightSpin");

            Assert.NotNull(panel);
            Assert.True(panel!.IsVisible);
            Assert.Equal(LocalizationManager.Instance["Setting_Nurbs_HyperbolaWeight"], label?.Text);
            Assert.Equal(1.01m, weightSpin?.Minimum);
            Assert.Equal(20.0m, weightSpin?.Maximum);
            Assert.Equal(0.1m, weightSpin?.Increment);
            Assert.Equal("0.0", weightSpin?.FormatString);
            Assert.Equal(5.0m, weightSpin?.Value);
        }
        finally
        {
            hyperbolaDialog.Close();
            hyperbola.Dispose();
        }

        var conicArc = new NurbsConicArcObject(start, vertex, end) { Weight = 0.3 };
        var conicArcDialog = new DrawingSettingsDialog(conicArc, CreateRegistry());
        try
        {
            conicArcDialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var panel = conicArcDialog.FindControl<StackPanel>("NurbsWeightedCurvePanel");
            var label = conicArcDialog.FindControl<TextBlock>("NurbsWeightedCurveWeightLabel");
            var weightSpin = conicArcDialog.FindControl<NumericUpDown>("NurbsWeightedCurveWeightSpin");

            Assert.NotNull(panel);
            Assert.True(panel!.IsVisible);
            Assert.Equal(LocalizationManager.Instance["Setting_Nurbs_ConicArcWeight"], label?.Text);
            Assert.Equal(0.01m, weightSpin?.Minimum);
            Assert.Equal(0.99m, weightSpin?.Maximum);
            Assert.Equal(0.01m, weightSpin?.Increment);
            Assert.Equal("0.00", weightSpin?.FormatString);
            Assert.Equal(0.3m, weightSpin?.Value);
        }
        finally
        {
            conicArcDialog.Close();
            conicArc.Dispose();
        }
    }

    [AvaloniaFact]
    public void EllipseAnnulusPanel_BindsCircularCheckAndInnerRadiusSpinFromObject()
    {
        var p0 = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        var p1 = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var p2 = new ChartPoint(new DateTime(2025, 1, 6), 300m);
        var p3 = new ChartPoint(new DateTime(2025, 1, 6), 300m);
        var p4 = new ChartPoint(new DateTime(2025, 1, 11), 200m); // ratio ~0.98 (near outer edge)

        var ring = new EllipseAnnulusObject(p0, p1, p2, p3, p4) { IsCircular = true };
        var dialog = new DrawingSettingsDialog(ring, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var panel = dialog.FindControl<StackPanel>("EllipseAnnulusPanel");
            var circularCheck = dialog.FindControl<CheckBox>("EllipseAnnulusCircularCheck");
            var innerRadiusSpin = dialog.FindControl<NumericUpDown>("EllipseAnnulusInnerRadiusSpin");

            Assert.NotNull(panel);
            Assert.True(panel!.IsVisible);
            Assert.True(circularCheck?.IsChecked);
            Assert.Equal((decimal)ring.InnerRadiusRatio, innerRadiusSpin?.Value);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_Commit_MigratesLegacyTwoPointObject_ToBoundaryProjectedAngleHandles()
    {
        // Regression test for a bug where enabling Arc mode made the circumference control points
        // invisible: a raw copy of the corner point (Points[1]) sits outside the ellipse boundary
        // (distance sqrt(Rx^2+Ry^2) from center), so handles placed there render stacked exactly on
        // top of the corner handle instead of appearing on the circumference. Points[2]/[3] now always
        // exist from construction (see EllipseObject's constructor), but objects persisted before that
        // model existed can still round-trip through JSON with only 2 points — Commit must migrate
        // those up to 4 points using the same boundary projection.
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m); // rx=10 days, ry=100
        var ellipse = new EllipseObject(center, corner);
        ellipse.Points.RemoveRange(2, ellipse.Points.Count - 2); // simulate pre-migration legacy data

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.Equal(4, ellipse.Points.Count);
            Assert.NotEqual(corner, ellipse.Points[2]);
            Assert.NotEqual(corner, ellipse.Points[3]);
            Assert.Equal(ellipse.Points[2], ellipse.Points[3]); // still a degenerate zero-width start
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_PopulatesAndCommits_RadiusLinesAndChordLineIndependently()
    {
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { IsArcEnabled = true, ShowRadiusLines = true, ShowChordLine = false };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var arcEnabledCheck = dialog.FindControl<CheckBox>("EllipseArcEnabledCheck");
            var radiusLinesCheck = dialog.FindControl<CheckBox>("EllipseShowRadiusLinesCheck");
            var chordLineCheck = dialog.FindControl<CheckBox>("EllipseShowChordLineCheck");

            Assert.True(arcEnabledCheck?.IsChecked);
            Assert.True(radiusLinesCheck?.IsChecked);
            Assert.False(chordLineCheck?.IsChecked);

            // Toggle both independently: Radius Lines off, Chord Line on.
            radiusLinesCheck!.IsChecked = false;
            chordLineCheck!.IsChecked = true;

            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.True(ellipse.IsArcEnabled);
            Assert.False(ellipse.ShowRadiusLines);
            Assert.True(ellipse.ShowChordLine);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_PopulatesAndCommits_ShowTangentLines()
    {
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { ShowTangentLines = false };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var tangentLinesCheck = dialog.FindControl<CheckBox>("EllipseShowTangentLinesCheck");
            Assert.False(tangentLinesCheck?.IsChecked);

            tangentLinesCheck!.IsChecked = true;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.True(ellipse.ShowTangentLines);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_PopulatesAndCommits_ExtendTangentLinesToChart()
    {
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { ExtendTangentLinesToChart = false };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var extendCheck = dialog.FindControl<CheckBox>("EllipseExtendTangentLinesToChartCheck");
            Assert.False(extendCheck?.IsChecked);

            extendCheck!.IsChecked = true;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.True(ellipse.ExtendTangentLinesToChart);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_PopulatesAndCommits_AspectRatio()
    {
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { AspectRatio = 0.3 };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var aspectRatioSpin = dialog.FindControl<NumericUpDown>("EllipseAspectRatioSpin");
            Assert.Equal(0.3m, aspectRatioSpin?.Value);

            aspectRatioSpin!.Value = 0.7m;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.Equal(0.7, ellipse.AspectRatio);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_PopulatesAndCommits_ControlPointColor()
    {
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { ControlPointColor = Colors.Orange };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var controlPointColorPicker = dialog.FindControl<ColorPicker>("EllipseControlPointColorPicker");
            Assert.Equal(Colors.Orange, controlPointColorPicker?.Color);

            controlPointColorPicker!.Color = Colors.Magenta;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.Equal(Colors.Magenta, ellipse.ControlPointColor);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_CircularCheckbox_MeaningIsInverted_UncheckedIsDefaultCircle()
    {
        // The checkbox now represents "Ellipse mode" (independent aspect ratio) rather than "Circle
        // mode": a freshly-created EllipseObject defaults to IsCircular=true (Circle), which must show
        // up as UNCHECKED, and checking it must flip IsCircular to false (Ellipse).
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner);
        Assert.True(ellipse.IsCircular); // sanity check on the default this test relies on

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var circularCheck = dialog.FindControl<CheckBox>("EllipseCircularCheck");
            Assert.False(circularCheck?.IsChecked); // Circle (default) => unchecked

            circularCheck!.IsChecked = true; // switch to Ellipse mode
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.False(ellipse.IsCircular);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_DynamicAspectRatioCheckbox_VisibleOnlyInEllipseMode_AndCommitsIndependently()
    {
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { IsCircular = true, AspectRatio = 0.25 };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var circularCheck = dialog.FindControl<CheckBox>("EllipseCircularCheck");
            var dynamicAspectRatioCheck = dialog.FindControl<CheckBox>("EllipseDynamicAspectRatioCheck");
            Assert.NotNull(dynamicAspectRatioCheck);

            // Circle mode (default here): the checkbox is only meaningful in Ellipse mode, so it starts hidden.
            Assert.False(dynamicAspectRatioCheck!.IsVisible);

            // Switching to Ellipse mode reveals it.
            circularCheck!.IsChecked = true;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Assert.True(dynamicAspectRatioCheck.IsVisible);

            dynamicAspectRatioCheck.IsChecked = true;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.True(ellipse.DynamicAspectRatioByDistance);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_Commit_CapturesEquivalentAreaReferenceCorner_OnRisingEdgeOnly()
    {
        // Regression test: turning DynamicAspectRatioByDistance on must lock in a reference circle at
        // the EQUIVALENT-AREA radius (distance * sqrt(AspectRatio)), not a raw copy of the corner --
        // otherwise the shape would immediately snap to a circle (see the sibling AspectRatio=0.25 test
        // for the "does not visually jump" check). A second Commit (already on) must NOT re-capture --
        // otherwise dragging the corner while the feature is active would keep resetting its own
        // reference, defeating the "size stays fixed while dragging" point of the feature entirely.
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { IsCircular = false, AspectRatio = 0.5 };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var dynamicAspectRatioCheck = dialog.FindControl<CheckBox>("EllipseDynamicAspectRatioCheck");
            dynamicAspectRatioCheck!.IsChecked = true;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            var expectedReference = EllipseArcGeometry.ScaleCornerInChartSpace(center, corner, Math.Sqrt(0.5));
            Assert.Equal(expectedReference, ellipse.DynamicAspectRatioReferenceCorner);

            // Simulate the corner being dragged elsewhere (as ChartInteractionController would do),
            // then Commit firing again (e.g. re-opening the dialog and clicking OK) while still on.
            var draggedCorner = new ChartPoint(new DateTime(2025, 1, 21), 500m);
            ellipse.Points[1] = draggedCorner;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.Equal(expectedReference, ellipse.DynamicAspectRatioReferenceCorner); // unchanged, not re-captured
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_Commit_TogglingDynamicAspectRatioOn_DoesNotSnapShapeToCircle()
    {
        // Regression test for the reported bug: turning "Dynamic Aspect Ratio" on must continue from
        // the ellipse's CURRENT appearance, not reset it to a circle.
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { IsCircular = false, AspectRatio = 0.25 };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var dynamicAspectRatioCheck = dialog.FindControl<CheckBox>("EllipseDynamicAspectRatioCheck");
            dynamicAspectRatioCheck!.IsChecked = true;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.NotNull(ellipse.DynamicAspectRatioReferenceCorner);

            // The reference corner's offset from center must be scaled by sqrt(0.25) = 0.5 relative to
            // the raw corner -- NOT equal to the raw corner itself (scale 1.0), which would make Ry
            // snap to Rx (a circle) the instant this is turned on.
            var refCorner = ellipse.DynamicAspectRatioReferenceCorner!.Value;
            double originalOffsetTicks = corner.Time.Ticks - center.Time.Ticks;
            double originalOffsetPrice = (double)(corner.Price - center.Price);
            double actualTicksRatio = (refCorner.Time.Ticks - center.Time.Ticks) / originalOffsetTicks;
            double actualPriceRatio = (double)(refCorner.Price - center.Price) / originalOffsetPrice;

            Assert.Equal(0.5, actualTicksRatio, 2);
            Assert.Equal(0.5, actualPriceRatio, 2);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_PopulatesAndCommits_InnerRadiusRatio()
    {
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { InnerRadiusRatio = 0.3 };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var innerRadiusSpin = dialog.FindControl<NumericUpDown>("EllipseInnerRadiusSpin");
            Assert.Equal(0.3m, innerRadiusSpin?.Value);

            innerRadiusSpin!.Value = 0.6m;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.Equal(0.6, ellipse.InnerRadiusRatio);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void EllipseSettingsPanel_Commit_CapturesEllipticityActivationCorner_OnRisingEdgeOnly()
    {
        // Regression test for the reported bug: checking "Ellipse Mode" (EllipseCircularCheck) must not
        // itself turn the circle into an ellipse -- it must keep looking like the same circle until the
        // corner is later dragged. Commit captures the corner's CURRENT position into
        // EllipticityActivationCorner on the rising edge (Circle -> Ellipse) only, matching the same
        // "only re-capture on rising edge" convention as DynamicAspectRatioReferenceCorner.
        var center = new ChartPoint(new DateTime(2025, 1, 1), 200m);
        var corner = new ChartPoint(new DateTime(2025, 1, 11), 300m);
        var ellipse = new EllipseObject(center, corner) { IsCircular = true };

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var circularCheck = dialog.FindControl<CheckBox>("EllipseCircularCheck");
            circularCheck!.IsChecked = true; // Ellipse Mode ON (inverse of IsCircular)
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.False(ellipse.IsCircular);
            Assert.Equal(corner, ellipse.EllipticityActivationCorner);

            // Simulate the corner being dragged elsewhere, then Commit firing again (e.g. re-opening the
            // dialog and clicking OK) while Ellipse Mode is already on -- must NOT re-capture, otherwise
            // every subsequent Commit would keep resetting the activation point to wherever the corner
            // currently is, permanently masking AspectRatio.
            var draggedCorner = new ChartPoint(new DateTime(2025, 1, 21), 500m);
            ellipse.Points[1] = draggedCorner;
            new EllipseSettingsPanelDefinition().Commit(dialog, ellipse);

            Assert.Equal(corner, ellipse.EllipticityActivationCorner); // unchanged, not re-captured
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ColorPickers_StretchToFullContentWidth_ForKalmanFilterProjectionObject()
    {
        var kalman = new StockAnalyzer.Avalonia.Drawing.Objects.KalmanFilterProjectionObject();
        kalman.Points.Add(new ChartPoint(DateTime.Now, 100m));
        kalman.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(kalman, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var genericColorPicker = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var fillColorPicker = dialog.FindControl<ColorPicker>("KalmanFillColorPicker");

            Assert.NotNull(contentPanel);
            Assert.NotNull(genericColorPicker);
            Assert.NotNull(fillColorPicker);
            Assert.True(contentPanel!.Bounds.Width > 0);

            Assert.Equal(50, genericColorPicker!.Width);
            Assert.Equal(50, fillColorPicker!.Width);
            Assert.Equal(28, genericColorPicker.Height);
            Assert.Equal(28, fillColorPicker.Height);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ColorPickers_StretchToFullContentWidth_ForFftProjectionObject()
    {
        var fftObj = new StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject();
        fftObj.Points.Add(new ChartPoint(DateTime.Now, 100m));
        fftObj.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(fftObj, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var genericColorPicker = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var fillColorPicker = dialog.FindControl<ColorPicker>("FftFillColorPicker");

            Assert.NotNull(contentPanel);
            Assert.NotNull(genericColorPicker);
            Assert.NotNull(fillColorPicker);
            Assert.True(contentPanel!.Bounds.Width > 0);

            Assert.Equal(50, genericColorPicker!.Width);
            Assert.Equal(50, fillColorPicker!.Width);
            Assert.Equal(28, genericColorPicker.Height);
            Assert.Equal(28, fillColorPicker.Height);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ColorPickers_StretchToFullContentWidth_ForHmmProjectionObject()
    {
        var hmmObj = new StockAnalyzer.Avalonia.Drawing.Objects.HmmProjectionObject();
        hmmObj.Points.Add(new ChartPoint(DateTime.Now, 100m));
        hmmObj.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(hmmObj, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var genericColorPicker = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var fillColorPicker = dialog.FindControl<ColorPicker>("HmmFillColorPicker");

            Assert.NotNull(contentPanel);
            Assert.NotNull(genericColorPicker);
            Assert.NotNull(fillColorPicker);
            Assert.True(contentPanel!.Bounds.Width > 0);

            Assert.Equal(50, genericColorPicker!.Width);
            Assert.Equal(50, fillColorPicker!.Width);
            Assert.Equal(28, genericColorPicker.Height);
            Assert.Equal(28, fillColorPicker.Height);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void Footer_HasFourEquallyWidthedThemeBoundButtons_WithDeleteSeparateFromOkCancelApply()
    {
        var trend = new TrendLineObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(trend, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var deleteButton = dialog.FindControl<Button>("DeleteButton");
            var okButton = dialog.FindControl<Button>("OkButton");
            var cancelButton = dialog.FindControl<Button>("CancelButton");
            var applyButton = dialog.FindControl<Button>("ApplyButton");

            foreach (var button in new[] { deleteButton, okButton, cancelButton, applyButton })
            {
                Assert.NotNull(button);
                Assert.True(button!.Classes.Contains("FooterBtn"));
            }

            // Equal width, per the requirement (Delete included).
            Assert.Equal(deleteButton!.Width, okButton!.Width);
            Assert.Equal(okButton.Width, cancelButton!.Width);
            Assert.Equal(cancelButton.Width, applyButton!.Width);

            // Delete sits in a separate Grid column from the OK/Cancel/Apply group, i.e. it is not
            // inside the same parent Panel as the other three.
            Assert.NotSame(deleteButton.Parent, okButton.Parent);
            Assert.Same(okButton.Parent, cancelButton.Parent);
            Assert.Same(cancelButton.Parent, applyButton.Parent);
        }
        finally
        {
            dialog.Close();
            trend.Dispose();
        }
    }

    [AvaloniaFact]
    public void ApplyClick_CommitsSettingsAndInvokesCallback_WithoutClosingTheDialog()
    {
        var trend = new TrendLineObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m))
        {
            Thickness = 1.0
        };

        IChartObject? appliedTo = null;
        var applyCallCount = 0;
        var dialog = new DrawingSettingsDialog(trend, CreateRegistry(), onApply: obj =>
        {
            appliedTo = obj;
            applyCallCount++;
        });
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var thicknessSpin = dialog.FindControl<NumericUpDown>("ThicknessSpin");
            thicknessSpin!.Value = 5m;

            var applyButton = dialog.FindControl<Button>("ApplyButton");
            applyButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(5.0, trend.Thickness);
            Assert.Same(trend, appliedTo);
            Assert.Equal(1, applyCallCount);
            Assert.True(dialog.IsVisible); // Apply must not close the dialog.

            // A second Apply with a different value must fire the callback again, confirming the
            // dialog stays fully interactive (not a one-shot handler).
            thicknessSpin.Value = 8m;
            applyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(8.0, trend.Thickness);
            Assert.Equal(2, applyCallCount);
        }
        finally
        {
            dialog.Close();
            trend.Dispose();
        }
    }

    [AvaloniaFact]
    public void Title_ReflectsCustomName_WhenSet()
    {
        var trend = new TrendLineObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m))
        {
            CustomName = "Support Zone"
        };

        var dialog = new DrawingSettingsDialog(trend, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var headerTitleText = dialog.FindControl<TextBlock>("HeaderTitleText");

            Assert.Equal("Support Zone", dialog.Title);
            Assert.Equal("Support Zone", headerTitleText?.Text);
        }
        finally
        {
            dialog.Close();
            trend.Dispose();
        }
    }

    [AvaloniaFact]
    public void Title_FallsBackToLocalizedTypeName_WhenCustomNameNotSet()
    {
        var trend = new TrendLineObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m));
        Assert.Null(trend.CustomName); // sanity check on the default this test relies on

        var expectedName = LocalizationManager.Instance["DrawTool_TrendLine"] ?? trend.Type.ToString();

        var dialog = new DrawingSettingsDialog(trend, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var headerTitleText = dialog.FindControl<TextBlock>("HeaderTitleText");

            Assert.Equal(expectedName, dialog.Title);
            Assert.Equal(expectedName, headerTitleText?.Text);
        }
        finally
        {
            dialog.Close();
            trend.Dispose();
        }
    }

    [AvaloniaFact]
    public void ScrollViewer_UsesSidebarScrollViewerTheme_And_AllowAutoHideIsFalse()
    {
        var trend = new TrendLineObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(trend, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var scrollViewer = dialog.FindControl<StackPanel>("SettingsContentPanel")?
                .GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault()
                ?? dialog.GetVisualDescendants().OfType<ScrollViewer>().First();

            Assert.NotNull(scrollViewer);
            var expectedTheme = (ControlTheme)global::Avalonia.Application.Current!.FindResource("SidebarScrollViewerTheme")!;
            Assert.Same(expectedTheme, scrollViewer.Theme);
            Assert.False(scrollViewer.AllowAutoHide);
        }
        finally
        {
            dialog.Close();
            trend.Dispose();
        }
    }

    [AvaloniaFact]
    public void FftProjectionPanel_BindsPriceSource_UsingPriceTypeOptions()
    {
        var fftObj = new StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject
        {
            PriceSource = StockAnalyzer.Core.Models.PriceType.Typical
        };
        fftObj.Points.Add(new ChartPoint(DateTime.Now, 100m));
        fftObj.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(fftObj, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var priceCombo = dialog.FindControl<ComboBox>("FftProjectionPriceFieldCombo");
            Assert.NotNull(priceCombo);
            // PriceType.Typical index in PriceTypeOptions (Open=0, High=1, Low=2, Close=3, Median=4, Midpoint=5, Typical=6)
            Assert.Equal(6, priceCombo.SelectedIndex);

            // Change to Weighted (index 7) and simulate apply/commit
            priceCombo.SelectedIndex = 7;
            var definition = new FftProjectionSettingsPanelDefinition();
            definition.Commit(dialog, fftObj);

            Assert.Equal(StockAnalyzer.Core.Models.PriceType.Weighted, fftObj.PriceSource);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void RangeSplinePanel_BindsPriceSource_UsingPriceTypeOptions()
    {
        var spline = new RangeSplineObject
        {
            PriceSource = StockAnalyzer.Core.Models.PriceType.High
        };
        spline.Points.Add(new ChartPoint(DateTime.Now, 100m));
        spline.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var registry = CreateRegistry();
        registry.Register(new RangeSplineSettingsPanelDefinition());
        var dialog = new DrawingSettingsDialog(spline, registry);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var priceCombo = dialog.FindControl<ComboBox>("RangeSplinePriceFieldCombo");
            Assert.NotNull(priceCombo);
            // PriceType.High index in PriceTypeOptions (Open=0, High=1)
            Assert.Equal(1, priceCombo.SelectedIndex);

            // Change to Median (index 4) and simulate commit
            priceCombo.SelectedIndex = 4;
            var definition = new RangeSplineSettingsPanelDefinition();
            definition.Commit(dialog, spline);

            Assert.Equal(StockAnalyzer.Core.Models.PriceType.Median, spline.PriceSource);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void FftSpectrumPanel_BindsPriceSource_UsingPriceTypeOptions()
    {
        var fft = new FftSpectrumObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(1), 110m))
        {
            PriceSource = StockAnalyzer.Core.Models.PriceType.Low
        };

        var registry = CreateRegistry();
        registry.Register(new FftSpectrumSettingsPanelDefinition());
        var dialog = new DrawingSettingsDialog(fft, registry);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var priceCombo = dialog.FindControl<ComboBox>("FftPriceFieldCombo");
            Assert.NotNull(priceCombo);
            // PriceType.Low index in PriceTypeOptions (Open=0, High=1, Low=2)
            Assert.Equal(2, priceCombo.SelectedIndex);

            // Change to HeikinAshiClose (index 12) and simulate commit
            priceCombo.SelectedIndex = 12;
            var definition = new FftSpectrumSettingsPanelDefinition();
            definition.Commit(dialog, fft);
            Assert.Equal(StockAnalyzer.Core.Models.PriceType.HeikinAshiClose, fft.PriceSource);

            // Change to TrueHigh (index 13) and simulate commit
            priceCombo.SelectedIndex = 13;
            definition.Commit(dialog, fft);
            Assert.Equal(StockAnalyzer.Core.Models.PriceType.TrueHigh, fft.PriceSource);
        }
        finally
        {
            dialog.Close();
            fft.Dispose();
        }
    }

    [AvaloniaFact]
    public void ColorPickers_StretchToFullContentWidth_ForFrechetProjectionObject()
    {
        var frechet = new StockAnalyzer.Avalonia.Drawing.Objects.FrechetProjectionObject();
        frechet.Points.Add(new ChartPoint(DateTime.Now, 100m));
        frechet.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(frechet, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var genericColorPicker = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var unmatchedPicker = dialog.FindControl<ColorPicker>("FrechetUnmatchedColorPicker");
            var fillColorPicker = dialog.FindControl<ColorPicker>("FrechetFillColorPicker");

            Assert.NotNull(contentPanel);
            Assert.NotNull(genericColorPicker);
            Assert.NotNull(unmatchedPicker);
            Assert.NotNull(fillColorPicker);
            Assert.True(contentPanel!.Bounds.Width > 0);

            Assert.Equal(50, genericColorPicker!.Width);
            Assert.Equal(50, unmatchedPicker!.Width);
            Assert.Equal(50, fillColorPicker!.Width);
            Assert.Equal(28, genericColorPicker.Height);
            Assert.Equal(28, unmatchedPicker.Height);
            Assert.Equal(28, fillColorPicker.Height);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_BindsAndCommits_FrechetProjectionObject()
    {
        var frechet = new StockAnalyzer.Avalonia.Drawing.Objects.FrechetProjectionObject
        {
            PriceSource = StockAnalyzer.Core.Models.PriceType.Close,
            FutureSteps = 25,
            FillOpacity = 30,
            ShowConfidenceBand = true,
            ShowMatchHighlight = true
        };
        frechet.Points.Add(new ChartPoint(DateTime.Now, 100m));
        frechet.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(frechet, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var priceCombo = dialog.FindControl<ComboBox>("FrechetProjectionPriceFieldCombo");
            var maxDistanceSpin = dialog.FindControl<NumericUpDown>("FrechetMaxDistanceSpin");
            var futureStepsSpin = dialog.FindControl<NumericUpDown>("FrechetFutureStepsSpin");
            var fillOpacitySpin = dialog.FindControl<NumericUpDown>("FrechetFillOpacitySpin");
            var showConfidenceBandCheck = dialog.FindControl<CheckBox>("FrechetShowConfidenceBandCheck");
            var confidenceMultiplierSpin = dialog.FindControl<NumericUpDown>("FrechetConfidenceMultiplierSpin");
            var showMatchHighlightCheck = dialog.FindControl<CheckBox>("FrechetShowMatchHighlightCheck");

            Assert.NotNull(priceCombo);
            Assert.NotNull(maxDistanceSpin);
            Assert.NotNull(futureStepsSpin);
            Assert.NotNull(fillOpacitySpin);
            Assert.NotNull(showConfidenceBandCheck);
            Assert.NotNull(confidenceMultiplierSpin);
            Assert.NotNull(showMatchHighlightCheck);

            Assert.Equal(3, priceCombo.SelectedIndex); // Close is index 3
            Assert.Equal(0.00m, maxDistanceSpin.Value);
            Assert.Equal(25, futureStepsSpin.Value);
            Assert.Equal(30, fillOpacitySpin.Value);
            Assert.True(showConfidenceBandCheck.IsChecked);
            Assert.Equal(2.0m, confidenceMultiplierSpin.Value);
            Assert.True(showMatchHighlightCheck.IsChecked);

            // Modify values
            priceCombo.SelectedIndex = 1; // High
            maxDistanceSpin.Value = 1.50m;
            futureStepsSpin.Value = 35;
            fillOpacitySpin.Value = 50;
            showConfidenceBandCheck.IsChecked = false;
            confidenceMultiplierSpin.Value = 2.50m;
            showMatchHighlightCheck.IsChecked = false;

            var definition = new FrechetProjectionSettingsPanelDefinition();
            definition.Commit(dialog, frechet);

            Assert.Equal(StockAnalyzer.Core.Models.PriceType.High, frechet.PriceSource);
            Assert.Equal(1.50, frechet.MaxDistance);
            Assert.Equal(35, frechet.FutureSteps);
            Assert.Equal(50, frechet.FillOpacity);
            Assert.False(frechet.ShowConfidenceBand);
            Assert.Equal(2.50m, frechet.ConfidenceMultiplier);
            Assert.False(frechet.ShowMatchHighlight);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ColorPickers_StretchToFullContentWidth_ForSsaProjectionObject()
    {
        var ssa = new StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject();
        ssa.Points.Add(new ChartPoint(DateTime.Now, 100m));
        ssa.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(ssa, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var genericColorPicker = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var fillColorPicker = dialog.FindControl<ColorPicker>("SsaFillColorPicker");

            Assert.NotNull(contentPanel);
            Assert.NotNull(genericColorPicker);
            Assert.NotNull(fillColorPicker);
            Assert.True(contentPanel!.Bounds.Width > 0);

            Assert.Equal(50, genericColorPicker!.Width);
            Assert.Equal(50, fillColorPicker!.Width);
            Assert.Equal(28, genericColorPicker.Height);
            Assert.Equal(28, fillColorPicker.Height);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void SsaProjectionSettingsPanelDefinition_Populates_And_Commits_Correctly()
    {
        var ssa = new StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject
        {
            EmbeddingDimension = 15,
            NumComponents = 3,
            PriceSource = StockAnalyzer.Core.Models.PriceType.Median,
            DetrendMethod = StockAnalyzer.Core.Analysis.SsaDetrendMode.LeastSquaresLinear,
            ShowReconstructedPath = true,
            FutureSteps = 25,
            FillOpacity = 20,
            ShowConfidenceBand = true,
            ConfidenceMultiplier = 1.8m
        };
        ssa.Points.Add(new ChartPoint(DateTime.Now, 100m));
        ssa.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(ssa, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var ssaPanel = dialog.FindControl<StackPanel>("SsaProjectionPanel");
            var fillOpacityPanel = dialog.FindControl<StackPanel>("SsaFillOpacityPanel");
            var embeddingDimensionSpin = dialog.FindControl<NumericUpDown>("SsaEmbeddingDimensionSpin");
            var numComponentsSpin = dialog.FindControl<NumericUpDown>("SsaNumComponentsSpin");
            var priceCombo = dialog.FindControl<ComboBox>("SsaProjectionPriceFieldCombo");
            var detrendMethodCombo = dialog.FindControl<ComboBox>("SsaProjectionDetrendMethodCombo");
            var showReconstructedCheck = dialog.FindControl<CheckBox>("SsaShowReconstructedPathCheck");
            var futureStepsSpin = dialog.FindControl<NumericUpDown>("SsaFutureStepsSpin");
            var fillOpacitySpin = dialog.FindControl<NumericUpDown>("SsaFillOpacitySpin");
            var showConfidenceBandCheck = dialog.FindControl<CheckBox>("SsaShowConfidenceBandCheck");
            var confidenceMultiplierSpin = dialog.FindControl<NumericUpDown>("SsaConfidenceMultiplierSpin");

            Assert.NotNull(ssaPanel);
            Assert.NotNull(fillOpacityPanel);
            Assert.True(ssaPanel.IsVisible);
            Assert.True(fillOpacityPanel.IsVisible);

            Assert.NotNull(embeddingDimensionSpin);
            Assert.NotNull(numComponentsSpin);
            Assert.NotNull(priceCombo);
            Assert.NotNull(detrendMethodCombo);
            Assert.NotNull(showReconstructedCheck);
            Assert.NotNull(futureStepsSpin);
            Assert.NotNull(fillOpacitySpin);
            Assert.NotNull(showConfidenceBandCheck);
            Assert.NotNull(confidenceMultiplierSpin);

            Assert.Equal(15, (int)embeddingDimensionSpin.Value!);
            Assert.Equal(3, (int)numComponentsSpin.Value!);
            Assert.Equal(0, detrendMethodCombo.SelectedIndex);
            Assert.True(showReconstructedCheck.IsChecked);
            Assert.Equal(25, (int)futureStepsSpin.Value!);
            Assert.Equal(20, (int)fillOpacitySpin.Value!);
            Assert.True(showConfidenceBandCheck.IsChecked);
            Assert.Equal(1.8m, confidenceMultiplierSpin.Value);

            // Modify values
            embeddingDimensionSpin.Value = 20;
            numComponentsSpin.Value = 4;
            priceCombo.SelectedIndex = 3; // Close
            detrendMethodCombo.SelectedIndex = 2; // None
            showReconstructedCheck.IsChecked = false;
            futureStepsSpin.Value = 30;
            fillOpacitySpin.Value = 40;
            showConfidenceBandCheck.IsChecked = false;
            confidenceMultiplierSpin.Value = 2.5m;

            var definition = new SsaProjectionSettingsPanelDefinition();
            definition.Commit(dialog, ssa);

            Assert.Equal(20, ssa.EmbeddingDimension);
            Assert.Equal(4, ssa.NumComponents);
            Assert.Equal(StockAnalyzer.Core.Models.PriceType.Close, ssa.PriceSource);
            Assert.Equal(StockAnalyzer.Core.Analysis.SsaDetrendMode.None, ssa.DetrendMethod);
            Assert.False(ssa.ApplyDetrend);
            Assert.False(ssa.ShowReconstructedPath);
            Assert.Equal(30, ssa.FutureSteps);
            Assert.Equal(40, ssa.FillOpacity);
            Assert.False(ssa.ShowConfidenceBand);
            Assert.Equal(2.5m, ssa.ConfidenceMultiplier);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void Wheel_OverFocusedNumericUpDown_ScrollsTheForm_WithoutChangingTheValue()
    {
        // Regression test for the reported bug: Avalonia's NumericUpDown consumes PointerWheelChanged
        // for value stepping while focused, so the wheel never reached the dialog's ScrollViewer and
        // the form would not scroll (it would silently change the number instead) whenever the pointer
        // rested over a spin -- which, right after editing a field, is almost always the case.
        // WheelScrollRedirectBehavior on the root ScrollViewer must now scroll the form and leave the
        // NumericUpDown's value untouched.
        var ssa = new StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject
        {
            EmbeddingDimension = 15
        };
        ssa.Points.Add(new ChartPoint(DateTime.Now, 100m));
        ssa.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(ssa, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var categoryListBox = dialog.FindControl<ListBox>("CategoryListBox");
            if (categoryListBox != null)
            {
                categoryListBox.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
            }

            var scrollViewer = dialog.GetVisualDescendants().OfType<ScrollViewer>().First();
            // Sanity: the SSA projection panel overflows the fixed-height dialog, so there is
            // something to scroll.
            Assert.True(scrollViewer.Extent.Height > scrollViewer.Viewport.Height);

            var embeddingDimensionSpin = dialog.FindControl<NumericUpDown>("SsaEmbeddingDimensionSpin");
            Assert.NotNull(embeddingDimensionSpin);
            embeddingDimensionSpin!.Focus();
            Dispatcher.UIThread.RunJobs();

            var valueBefore = embeddingDimensionSpin.Value;
            var offsetBefore = scrollViewer.Offset.Y;

            var wheelPoint = embeddingDimensionSpin.TranslatePoint(
                new global::Avalonia.Point(
                    embeddingDimensionSpin.Bounds.Width / 2,
                    embeddingDimensionSpin.Bounds.Height / 2),
                dialog) ?? default;

            // Negative Delta.Y == wheel down == scroll toward the bottom (Offset.Y increases).
            dialog.MouseWheel(wheelPoint, new global::Avalonia.Vector(0, -3));
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.True(scrollViewer.Offset.Y > offsetBefore); // the form scrolled
            Assert.Equal(valueBefore, embeddingDimensionSpin.Value); // the spin did not step
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void Wheel_OverBlankGapBetweenControls_AlsoScrollsTheForm()
    {
        // Follow-up regression: the scoped SidebarScrollViewerTheme template used not to paint the
        // ScrollViewer's background, so a wheel over the blank spacing between controls routed
        // outside the ScrollViewer subtree entirely and scrolled nothing. The theme now binds
        // Background="{TemplateBinding Background}" (Transparent), making the whole ScrollViewer
        // hit-testable so WheelScrollRedirectBehavior sees the gesture over blank areas too.
        var ssa = new StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject();
        ssa.Points.Add(new ChartPoint(DateTime.Now, 100m));
        ssa.Points.Add(new ChartPoint(DateTime.Now.AddDays(1), 110m));

        var dialog = new DrawingSettingsDialog(ssa, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var categoryListBox = dialog.FindControl<ListBox>("CategoryListBox");
            if (categoryListBox != null)
            {
                categoryListBox.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
            }

            var scrollViewer = dialog.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(scrollViewer.Extent.Height > scrollViewer.Viewport.Height);

            var specificSection = dialog.FindControl<StackPanel>("SpecificSettingsSection")!;
            var firstChild = specificSection.Children
                .OfType<Control>()
                .First(c => c.IsVisible && c.Bounds.Height > 0);

            // A point squarely inside the 12px Spacing gap below the first control: no child sits here.
            var gapPoint = specificSection.TranslatePoint(
                new global::Avalonia.Point(firstChild.Bounds.X + 8, firstChild.Bounds.Bottom + 6),
                dialog) ?? default;

            var offsetBefore = scrollViewer.Offset.Y;
            dialog.MouseWheel(gapPoint, new global::Avalonia.Vector(0, -3));
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.True(scrollViewer.Offset.Y > offsetBefore);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("CyclicLines")]
    [InlineData("GannFan")]
    [InlineData("FibArc")]
    public void DrawingSettingsDialog_ShowsColorAndThickness_AndCommits_ForUnspecializedTools(string toolType)
    {
        var p1 = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        var p2 = new ChartPoint(new DateTime(2025, 1, 10), 200m);

        IChartObject drawing = toolType switch
        {
            "CyclicLines" => new CyclicLinesObject(p1, p2) { Color = Colors.Red, Thickness = 2.0 },
            "GannFan" => new GannFanObject(p1, p2) { Color = Colors.Green, Thickness = 3.0 },
            "FibArc" => new FibonacciArcObject(p1, p2) { Color = Colors.Blue, Thickness = 1.5 },
            _ => throw new ArgumentException($"Unknown tool type: {toolType}")
        };

        IChartObject? appliedTo = null;
        var dialog = new DrawingSettingsDialog(drawing, CreateRegistry(), obj => appliedTo = obj);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var colorPicker = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var thicknessSpin = dialog.FindControl<NumericUpDown>("ThicknessSpin");
            var applyButton = dialog.FindControl<Button>("ApplyButton");

            Assert.NotNull(genericColorPanel);
            Assert.True(genericColorPanel!.IsVisible);
            Assert.NotNull(thicknessPanel);
            Assert.True(thicknessPanel!.IsVisible);

            Assert.NotNull(colorPicker);
            Assert.Equal(drawing.Color, colorPicker!.Color);

            Assert.NotNull(thicknessSpin);
            Assert.Equal((decimal)drawing.Thickness, thicknessSpin!.Value);

            // Change values and apply
            colorPicker.Color = Colors.Yellow;
            thicknessSpin.Value = 7m;

            applyButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(Colors.Yellow, drawing.Color);
            Assert.Equal(7.0, drawing.Thickness);
            Assert.Same(drawing, appliedTo);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void AnchoredVwapSettingsPanel_PopulatesAndCommits_PriceSource()
    {
        var anchor = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        var vwap = new AnchoredVwapObject(anchor) { PriceSource = PriceType.Typical };

        var dialog = new DrawingSettingsDialog(vwap, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var panel = dialog.FindControl<StackPanel>("AnchoredVwapPanel");
            var priceCombo = dialog.FindControl<ComboBox>("AnchoredVwapPriceFieldCombo");

            Assert.NotNull(panel);
            Assert.True(panel!.IsVisible);
            Assert.NotNull(priceCombo);
            Assert.Equal(6, priceCombo!.SelectedIndex); // Typical is index 6

            // Change to Close (index 3)
            priceCombo.SelectedIndex = 3;
            new AnchoredVwapSettingsPanelDefinition().Commit(dialog, vwap);

            Assert.Equal(PriceType.Close, vwap.PriceSource);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_ActivatesAnchoredVwapPanel_AndPopulatesDynamicBandControls()
    {
        var anchor = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        var vwap = new AnchoredVwapObject(anchor);

        var dialog = new DrawingSettingsDialog(vwap, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var vwapPanel = dialog.FindControl<StackPanel>("AnchoredVwapPanel");
            Assert.NotNull(vwapPanel);
            Assert.True(vwapPanel!.IsVisible);

            var dynamicView = dialog.FindControl<StockAnalyzer.Avalonia.Views.Controls.DynamicDrawingSettingsView>("DynamicSettingsView");
            Assert.NotNull(dynamicView);
            Assert.True(dynamicView!.IsVisible);

            var stackPanel = Assert.IsType<StackPanel>(dynamicView.Content);
            var cards = stackPanel.Children.OfType<Border>().Where(b => b.Classes.Contains("SettingsCard")).ToList();
            Assert.NotEmpty(cards);

            var controls = cards
                .Select(b => b.Child)
                .OfType<StackPanel>()
                .SelectMany(p => p.Children)
                .ToList();

            var labels = controls
                .Select(c => c switch
                {
                    CheckBox cb => cb.Content?.ToString(),
                    Grid g => g.Children.OfType<TextBlock>().FirstOrDefault()?.Text,
                    _ => null
                })
                .Where(t => !string.IsNullOrEmpty(t))
                .ToList();

            Assert.Contains("Show Band 1", labels);
            Assert.Contains("Band 1 Multiplier", labels);
            Assert.Contains("Show Band 2", labels);
            Assert.Contains("Band 2 Multiplier", labels);
            Assert.DoesNotContain("Price Source", labels);
            Assert.DoesNotContain("Move Axis Mode", labels);

            var showBand1Check = Assert.Single(controls.OfType<CheckBox>(), cb => cb.Content?.ToString() == "Show Band 1");
            showBand1Check.IsChecked = true;
            Assert.True(vwap.ShowBand1);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void VolumeProfileSettingsPanel_PopulatesCommitsAndRetainsValues()
    {
        var p1 = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        var p2 = new ChartPoint(new DateTime(2025, 1, 10), 200m);
        var frvp = new FixedRangeVolumeProfileObject(p1, p2);

        var registry = CreateRegistry();
        var dialog = new DrawingSettingsDialog(frvp, registry);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var vpPanel = dialog.FindControl<StackPanel>("VolumeProfilePanel");
            Assert.NotNull(vpPanel);
            Assert.True(vpPanel!.IsVisible);

            Assert.Equal(Color.Parse("#FFEB3B"), frvp.ValueAreaColor);
            Assert.Equal(Color.Parse("#90A4AE"), frvp.ProfileColor);

            var colorPicker = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var thicknessSpin = dialog.FindControl<NumericUpDown>("ThicknessSpin");
            var vaColorPicker = dialog.FindControl<ColorPicker>("ValueAreaColorPicker");
            var profileColorPicker = dialog.FindControl<ColorPicker>("ProfileColorPicker");
            var opacitySpin = dialog.FindControl<NumericUpDown>("OpacitySpin");
            var fillColorPicker = dialog.FindControl<ColorPicker>("VpFillColorPicker");
            var fillOpacitySpin = dialog.FindControl<NumericUpDown>("VpFillOpacitySpin");
            var repeatModeCombo = dialog.FindControl<ComboBox>("VpRepeatModeCombo");
            var lockRangeCheck = dialog.FindControl<CheckBox>("VpLockRangeCheck");
            var rangeBarsSpin = dialog.FindControl<NumericUpDown>("VpRangeBarsSpin");
            var okButton = dialog.FindControl<Button>("OkButton");

            Assert.NotNull(colorPicker);
            Assert.NotNull(thicknessSpin);
            Assert.NotNull(vaColorPicker);
            Assert.NotNull(profileColorPicker);
            Assert.NotNull(opacitySpin);
            Assert.NotNull(fillColorPicker);
            Assert.NotNull(fillOpacitySpin);
            Assert.NotNull(repeatModeCombo);
            Assert.NotNull(lockRangeCheck);
            Assert.NotNull(rangeBarsSpin);
            Assert.NotNull(okButton);
            Assert.Equal(0, repeatModeCombo!.SelectedIndex);

            // Change values
            colorPicker!.Color = Colors.Red;
            thicknessSpin!.Value = 3m;
            vaColorPicker!.Color = Colors.Magenta;
            profileColorPicker!.Color = Colors.Cyan;
            opacitySpin!.Value = 70m;
            fillColorPicker!.Color = Colors.Yellow;
            fillOpacitySpin!.Value = 40m;
            repeatModeCombo.SelectedIndex = 1;
            lockRangeCheck!.IsChecked = true;
            rangeBarsSpin!.Value = 25m;

            okButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Colors.Red, frvp.Color);
            Assert.Equal(3.0, frvp.Thickness);
            Assert.Equal(Colors.Magenta, frvp.ValueAreaColor);
            Assert.Equal(Colors.Cyan, frvp.ProfileColor);
            Assert.Equal(0.7, frvp.Opacity);
            Assert.Equal(Colors.Yellow, frvp.FillColor);
            Assert.Equal(40, frvp.FillOpacity);
            Assert.Equal(VolumeProfileRepeatMode.RangeBar, frvp.RepeatMode);
            Assert.True(frvp.LockRange);
            Assert.Equal(25, frvp.RangeBars);
        }
        finally
        {
            dialog.Close();
            frvp.Dispose();
        }
    }

    // The shared test registry above has no Time at Price entry (production registers it in ServiceCollectionExtensions); this adds it for the TPOC colour tests.
    private static IDrawingSettingsPanelRegistry CreateRegistryWithTimeAtPrice()
    {
        var registry = (DrawingSettingsPanelRegistry)CreateRegistry();
        registry.Register(new TimeAtPriceSettingsPanelDefinition());
        return registry;
    }

    [AvaloniaFact]
    public void VolumeProfileSettingsPanel_PocColorPicker_ShowsTheDefaultRed_AndCommitsTheChosenColor()
    {
        var frvp = new FixedRangeVolumeProfileObject(new ChartPoint(new DateTime(2025, 1, 1), 100m), new ChartPoint(new DateTime(2025, 1, 10), 200m));
        var dialog = new DrawingSettingsDialog(frvp, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var pocPicker = dialog.FindControl<ColorPicker>("PocColorPicker");
            var vaPicker = dialog.FindControl<ColorPicker>("ValueAreaColorPicker");
            var okButton = dialog.FindControl<Button>("OkButton");
            Assert.NotNull(pocPicker);
            Assert.NotNull(vaPicker);
            Assert.NotNull(okButton);

            // The picker starts at the single red default; the Value Area picker is its own control.
            Assert.Equal(Color.FromArgb(255, 255, 0, 0), pocPicker!.Color);
            Assert.Equal(Color.Parse("#FFEB3B"), vaPicker!.Color);

            pocPicker.Color = Colors.Lime;
            okButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Colors.Lime, frvp.PocColor);
            Assert.Equal(Color.Parse("#FFEB3B"), frvp.ValueAreaColor); // the other colours are not touched
        }
        finally
        {
            dialog.Close();
            frvp.Dispose();
        }
    }

    [AvaloniaFact]
    public void TimeAtPriceSettingsPanel_TpocColorPicker_ShowsTheStoredColor_AndCommitsTheChosenColor()
    {
        var tap = new TimeAtPriceObject(new ChartPoint(new DateTime(2025, 1, 1), 100m), new ChartPoint(new DateTime(2025, 1, 10), 200m))
        {
            PocColor = Colors.Orange
        };
        var dialog = new DrawingSettingsDialog(tap, CreateRegistryWithTimeAtPrice());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var pocPicker = dialog.FindControl<ColorPicker>("TapPocColorPicker");
            var okButton = dialog.FindControl<Button>("OkButton");
            Assert.NotNull(pocPicker);
            Assert.NotNull(okButton);
            Assert.Equal(Colors.Orange, pocPicker!.Color);

            pocPicker.Color = Colors.Magenta;
            okButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Colors.Magenta, tap.PocColor);
            Assert.Equal(Colors.Magenta, tap.EffectivePocColor);
        }
        finally
        {
            dialog.Close();
            tap.Dispose();
        }
    }

    [AvaloniaFact]
    public void TimeAtPriceSettingsPanel_NullPocColor_ShowsTheRedDefaultInThePicker()
    {
        var tap = new TimeAtPriceObject(new ChartPoint(new DateTime(2025, 1, 1), 100m), new ChartPoint(new DateTime(2025, 1, 10), 200m)) { PocColor = null };
        var dialog = new DrawingSettingsDialog(tap, CreateRegistryWithTimeAtPrice());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Color.FromArgb(255, 255, 0, 0), dialog.FindControl<ColorPicker>("TapPocColorPicker")!.Color);
        }
        finally
        {
            dialog.Close();
            tap.Dispose();
        }
    }

    [AvaloniaFact]
    public void VolumeProfileSettingsPanel_WithCoordinator_CommitSucceeds()
    {
        var testKey = new StockAnalyzer.Core.Models.Drawing.DrawingDocumentKey("7203", TimeframeType.Daily);
        var manager = new ChartObjectManager();
        var history = new StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(testKey);
        var session = new StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(testKey);
        var coordinator = new StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(manager, history, session);

        using (coordinator)
        {
            var p1 = new ChartPoint(new DateTime(2025, 1, 1), 100m);
            var p2 = new ChartPoint(new DateTime(2025, 1, 10), 200m);
            var frvp = new FixedRangeVolumeProfileObject(p1, p2);
            manager.AddObject(frvp);

            var registry = CreateRegistry();
            var dialog = new DrawingSettingsDialog(frvp, registry, onApply: null, coordinator: coordinator);
            try
            {
                dialog.Show();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                var okButton = dialog.FindControl<Button>("OkButton");
                var vaColorPicker = dialog.FindControl<ColorPicker>("ValueAreaColorPicker");
                var profileColorPicker = dialog.FindControl<ColorPicker>("ProfileColorPicker");
                vaColorPicker!.Color = Colors.Magenta;
                profileColorPicker!.Color = Colors.Lime;

                okButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(Colors.Magenta, frvp.ValueAreaColor);
                Assert.Equal(Colors.Lime, frvp.ProfileColor);
            }
            finally
            {
                dialog.Close();
                frvp.Dispose();
            }
        }
    }

    /// <summary>
    /// F10 regression: previously, changing RangeBars moved Points only inside
    /// FixedRangeVolumeProfileObject.Recalculate(), which ran AFTER DrawingEditCoordinator.Commit()
    /// had already snapshotted the object's field values for history/session persistence -- so the
    /// persisted "after" state carried the new RangeBars paired with the still-stale (pre-move)
    /// Points. Passing `candles` into the dialog lets ApplyCurrentSettingsToModel() recalculate
    /// BEFORE TakeSnapshot()/Commit(), so the two stay consistent in whatever gets persisted. Undo
    /// then Redo restores the object purely from that persisted state (no live Recalculate call),
    /// so it directly exposes whether the persisted Points ever went stale.
    /// See sa_analysis_report_VolumeProfile_PostImplementation_StrictReview_20260914.md F10.
    /// </summary>
    [AvaloniaFact]
    public void VolumeProfileSettingsPanel_F10_RangeBarsChangeCommitsConsistentPoints()
    {
        var testKey = new StockAnalyzer.Core.Models.Drawing.DrawingDocumentKey("7203", TimeframeType.Daily);
        var manager = new ChartObjectManager();
        var history = new StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(testKey);
        var session = new StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(testKey);
        var coordinator = new StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(manager, history, session);

        using (coordinator)
        {
            var candles = new List<CoreCandleData>();
            for (int i = 0; i < 30; i++)
            {
                var t = new DateTime(2025, 1, 1).AddDays(i);
                candles.Add(new CoreCandleData(t, 100m, 110m, 90m, 105m, 1000 + i));
            }

            var p1 = new ChartPoint(candles[0].Timestamp, 100m);
            var p2 = new ChartPoint(candles[4].Timestamp, 200m);
            var frvp = new FixedRangeVolumeProfileObject(p1, p2);
            manager.AddObject(frvp);

            var registry = CreateRegistry();
            var dialog = new DrawingSettingsDialog(frvp, registry, onApply: null, coordinator: coordinator, candles: candles);
            try
            {
                dialog.Show();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                var rangeBarsSpin = dialog.FindControl<NumericUpDown>("VpRangeBarsSpin");
                var okButton = dialog.FindControl<Button>("OkButton");
                rangeBarsSpin!.Value = 10m;

                okButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(10, frvp.RangeBars);
                Assert.Equal(candles[9].Timestamp, frvp.Points[1].Time);

                var undoResult = coordinator.Undo();
                Assert.True(undoResult.IsSuccess);
                var redoResult = coordinator.Redo();
                Assert.True(redoResult.IsSuccess);

                var restored = manager.Objects.OfType<FixedRangeVolumeProfileObject>().Single();
                Assert.Equal(candles[0].Timestamp, restored.Points[0].Time);
                Assert.Equal(candles[9].Timestamp, restored.Points[1].Time);
                Assert.Equal(10, restored.RangeBars);
            }
            finally
            {
                dialog.Close();
                frvp.Dispose();
            }
        }
    }

    [AvaloniaFact]
    public void VolumeProfileSettingsPanel_RepeatMode_SelectWeeklyAndMonthlyCommitsCorrectly()
    {
        var p1 = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        var p2 = new ChartPoint(new DateTime(2025, 1, 5), 200m);
        var frvp = new FixedRangeVolumeProfileObject(p1, p2);

        var registry = CreateRegistry();
        var dialog = new DrawingSettingsDialog(frvp, registry, onApply: null);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var combo = dialog.FindControl<ComboBox>("VpRepeatModeCombo");
            var rangeBarsSpin = dialog.FindControl<NumericUpDown>("VpRangeBarsSpin");
            var lockRangeCheck = dialog.FindControl<CheckBox>("VpLockRangeCheck");
            var okButton = dialog.FindControl<Button>("OkButton");

            Assert.NotNull(combo);
            Assert.NotNull(rangeBarsSpin);
            Assert.NotNull(lockRangeCheck);
            Assert.Equal(4, combo!.ItemCount);
            Assert.Equal(0, combo.SelectedIndex); // Default
            Assert.True(rangeBarsSpin!.IsEnabled);
            Assert.True(lockRangeCheck!.IsEnabled);

            // Select Weekly (Index 2) -> RangeBars and LockRange should disable
            combo.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.False(rangeBarsSpin.IsEnabled);
            Assert.False(lockRangeCheck.IsEnabled);

            // Select RangeBar (Index 1) -> should re-enable
            combo.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.True(rangeBarsSpin.IsEnabled);
            Assert.True(lockRangeCheck.IsEnabled);

            // Select Weekly (Index 2) and Commit
            combo.SelectedIndex = 2;
            okButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(VolumeProfileRepeatMode.Weekly, frvp.RepeatMode);
        }
        finally
        {
            dialog.Close();
            frvp.Dispose();
        }

        // Now test Monthly (Index 3)
        var frvp2 = new FixedRangeVolumeProfileObject(p1, p2);
        var dialog2 = new DrawingSettingsDialog(frvp2, registry, onApply: null);
        try
        {
            dialog2.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var combo = dialog2.FindControl<ComboBox>("VpRepeatModeCombo");
            var rangeBarsSpin = dialog2.FindControl<NumericUpDown>("VpRangeBarsSpin");
            var lockRangeCheck = dialog2.FindControl<CheckBox>("VpLockRangeCheck");
            var okButton = dialog2.FindControl<Button>("OkButton");

            combo!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            Assert.False(rangeBarsSpin!.IsEnabled);
            Assert.False(lockRangeCheck!.IsEnabled);

            okButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(VolumeProfileRepeatMode.Monthly, frvp2.RepeatMode);
        }
        finally
        {
            dialog2.Close();
            frvp2.Dispose();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_OrdersCommonControlsAboveToolSpecificPanels_ForKalmanProjection()
    {
        var kalman = new StockAnalyzer.Avalonia.Drawing.Objects.KalmanFilterProjectionObject();
        kalman.Points.Add(new ChartPoint(DateTime.Now, 100m));
        kalman.Points.Add(new ChartPoint(DateTime.Now, 110m));

        var dialog = new DrawingSettingsDialog(kalman, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var generalSection = dialog.FindControl<StackPanel>("GeneralSettingsSection");
            var specificSection = dialog.FindControl<StackPanel>("SpecificSettingsSection");
            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var kalmanPanel = dialog.FindControl<StackPanel>("KalmanFilterProjectionPanel");
            var fillPanel = dialog.FindControl<StackPanel>("KalmanFillOpacityPanel");

            Assert.NotNull(contentPanel);
            Assert.NotNull(generalSection);
            Assert.NotNull(specificSection);
            Assert.NotNull(genericColorPanel);
            Assert.NotNull(thicknessPanel);
            Assert.NotNull(kalmanPanel);
            Assert.NotNull(fillPanel);

            Assert.True(genericColorPanel!.IsVisible);
            Assert.True(thicknessPanel!.IsVisible);
            Assert.True(kalmanPanel!.IsVisible);
            Assert.True(fillPanel!.IsVisible);

            int colorIndex = generalSection!.Children.IndexOf(genericColorPanel);
            int thicknessIndex = generalSection.Children.IndexOf(thicknessPanel);
            int kalmanIndex = specificSection!.Children.IndexOf(kalmanPanel);
            int fillIndex = specificSection.Children.IndexOf(fillPanel);

            // Common controls (Color and Thickness) appear consecutively in General, and tool settings in Specific
            Assert.True(colorIndex < thicknessIndex);
            Assert.True(kalmanIndex < fillIndex);
            int generalSectionIndex = contentPanel!.Children.IndexOf(generalSection);
            int specificSectionIndex = contentPanel.Children.IndexOf(specificSection);
            Assert.True(generalSectionIndex < specificSectionIndex);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_OrdersCommonControlsAboveToolSpecificPanels_ForClothoidProjection()
    {
        var clothoid = new StockAnalyzer.Avalonia.Drawing.Objects.ClothoidCurveProjectionObject();
        clothoid.Points.Add(new ChartPoint(DateTime.Now, 100m));
        clothoid.Points.Add(new ChartPoint(DateTime.Now, 110m));

        var dialog = new DrawingSettingsDialog(clothoid, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var generalSection = dialog.FindControl<StackPanel>("GeneralSettingsSection");
            var specificSection = dialog.FindControl<StackPanel>("SpecificSettingsSection");
            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var clothoidPanel = dialog.FindControl<StackPanel>("ClothoidCurveProjectionPanel");
            var fillPanel = dialog.FindControl<StackPanel>("ClothoidFillOpacityPanel");

            Assert.NotNull(contentPanel);
            Assert.NotNull(generalSection);
            Assert.NotNull(specificSection);
            Assert.NotNull(genericColorPanel);
            Assert.NotNull(thicknessPanel);
            Assert.NotNull(clothoidPanel);
            Assert.NotNull(fillPanel);

            Assert.True(genericColorPanel!.IsVisible);
            Assert.True(thicknessPanel!.IsVisible);
            Assert.True(clothoidPanel!.IsVisible);
            Assert.True(fillPanel!.IsVisible);

            int colorIndex = generalSection!.Children.IndexOf(genericColorPanel);
            int thicknessIndex = generalSection.Children.IndexOf(thicknessPanel);
            int clothoidIndex = specificSection!.Children.IndexOf(clothoidPanel);
            int fillIndex = specificSection.Children.IndexOf(fillPanel);

            Assert.True(colorIndex < thicknessIndex);
            Assert.True(clothoidIndex < fillIndex);
            int generalSectionIndex = contentPanel!.Children.IndexOf(generalSection);
            int specificSectionIndex = contentPanel.Children.IndexOf(specificSection);
            Assert.True(generalSectionIndex < specificSectionIndex);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_OrdersCommonControlsAboveDynamicSettings_ForFallbackTriangleObject()
    {
        var triangle = new TriangleObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now, 110m),
            new ChartPoint(DateTime.Now, 95m));

        var dialog = new DrawingSettingsDialog(triangle, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var contentPanel = dialog.FindControl<StackPanel>("SettingsContentPanel");
            var generalSection = dialog.FindControl<StackPanel>("GeneralSettingsSection");
            var specificSection = dialog.FindControl<StackPanel>("SpecificSettingsSection");
            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var dynamicView = dialog.FindControl<StockAnalyzer.Avalonia.Views.Controls.DynamicDrawingSettingsView>("DynamicSettingsView");

            Assert.NotNull(contentPanel);
            Assert.NotNull(generalSection);
            Assert.NotNull(specificSection);
            Assert.NotNull(genericColorPanel);
            Assert.NotNull(thicknessPanel);
            Assert.NotNull(dynamicView);

            Assert.True(genericColorPanel!.IsVisible);
            Assert.True(thicknessPanel!.IsVisible);
            Assert.True(dynamicView!.IsVisible);

            int colorIndex = generalSection!.Children.IndexOf(genericColorPanel);
            int thicknessIndex = generalSection.Children.IndexOf(thicknessPanel);
            int dynamicIndex = specificSection!.Children.IndexOf(dynamicView);

            // Common controls (Color and Thickness) appear in General, dynamic settings in Specific
            Assert.True(colorIndex < thicknessIndex);
            int generalSectionIndex = contentPanel!.Children.IndexOf(generalSection);
            int specificSectionIndex = contentPanel.Children.IndexOf(specificSection);
            Assert.True(generalSectionIndex < specificSectionIndex);
        }
        finally
        {
            dialog.Close();
            triangle.Dispose();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_RespectsSupportsStrokeColorAndThickness_ForIconObject()
    {
        var icon = new IconObject();

        var dialog = new DrawingSettingsDialog(icon, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var iconPanel = dialog.FindControl<StackPanel>("IconSettingsPanel");

            Assert.NotNull(genericColorPanel);
            Assert.NotNull(thicknessPanel);
            Assert.NotNull(iconPanel);

            Assert.False(genericColorPanel!.IsVisible);
            Assert.False(thicknessPanel!.IsVisible);
            Assert.True(iconPanel!.IsVisible);
        }
        finally
        {
            dialog.Close();
            icon.Dispose();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_RespectsSupportsStrokeColorAndThickness_ForGeometricPatternObject()
    {
        var geom = new StockAnalyzer.Avalonia.Drawing.Objects.GeometricPatternObject();

        var dialog = new DrawingSettingsDialog(geom, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var geomPanel = dialog.FindControl<StackPanel>("GeometricPatternPanel");

            Assert.NotNull(genericColorPanel);
            Assert.NotNull(thicknessPanel);
            Assert.NotNull(geomPanel);

            Assert.False(genericColorPanel!.IsVisible);
            Assert.False(thicknessPanel!.IsVisible);
            Assert.True(geomPanel!.IsVisible);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_RespectsSupportsStrokeColorAndThickness_ForLongShortPositionObject()
    {
        var ls = new LongShortPositionObject();

        var dialog = new DrawingSettingsDialog(ls, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var lsPanel = dialog.FindControl<StackPanel>("LongShortPanel");

            Assert.NotNull(genericColorPanel);
            Assert.NotNull(thicknessPanel);
            Assert.NotNull(lsPanel);

            Assert.False(genericColorPanel!.IsVisible);
            Assert.False(thicknessPanel!.IsVisible);
            Assert.True(lsPanel!.IsVisible);
        }
        finally
        {
            dialog.Close();
            ls.Dispose();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_CategorySelection_SwitchesBetweenGeneralAndSpecificSections()
    {
        var triangle = new TriangleObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now, 110m),
            new ChartPoint(DateTime.Now, 95m));

        var dialog = new DrawingSettingsDialog(triangle, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var categoryListBox = dialog.FindControl<ListBox>("CategoryListBox");
            var generalSection = dialog.FindControl<StackPanel>("GeneralSettingsSection");
            var specificSection = dialog.FindControl<StackPanel>("SpecificSettingsSection");

            Assert.NotNull(categoryListBox);
            Assert.NotNull(generalSection);
            Assert.NotNull(specificSection);

            // Default selection is General (index 0)
            Assert.Equal(0, categoryListBox!.SelectedIndex);
            Assert.True(generalSection!.IsVisible);
            Assert.False(specificSection!.IsVisible);

            // Switch to Specific (index 1)
            categoryListBox.SelectedIndex = 1;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.False(generalSection.IsVisible);
            Assert.True(specificSection.IsVisible);

            // Switch back to General (index 0)
            categoryListBox.SelectedIndex = 0;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.True(generalSection.IsVisible);
            Assert.False(specificSection.IsVisible);
        }
        finally
        {
            dialog.Close();
            triangle.Dispose();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_LineTextObject_SplitsGeneralAndSpecificPanelsCorrectly()
    {
        var lineText = new LineTextObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now, 110m));

        var dialog = new DrawingSettingsDialog(lineText, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var categoryListBox = dialog.FindControl<ListBox>("CategoryListBox");
            var generalSection = dialog.FindControl<StackPanel>("GeneralSettingsSection");
            var specificSection = dialog.FindControl<StackPanel>("SpecificSettingsSection");
            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var lineTextCommonPanel = dialog.FindControl<StackPanel>("LineTextCommonPanel");
            var lineTextPanel = dialog.FindControl<StackPanel>("LineTextPanel");
            var lineTextTopColumnPanel = dialog.FindControl<StackPanel>("LineTextTopColumnPanel");
            var lineTextBottomColumnPanel = dialog.FindControl<StackPanel>("LineTextBottomColumnPanel");

            Assert.NotNull(categoryListBox);
            Assert.NotNull(generalSection);
            Assert.NotNull(specificSection);
            Assert.NotNull(genericColorPanel);
            Assert.NotNull(thicknessPanel);
            Assert.NotNull(lineTextCommonPanel);
            Assert.NotNull(lineTextPanel);
            Assert.NotNull(lineTextTopColumnPanel);
            Assert.NotNull(lineTextBottomColumnPanel);

            // 1. In General view (index 0):
            Assert.Equal(0, categoryListBox!.SelectedIndex);
            Assert.True(generalSection!.IsVisible);
            Assert.False(specificSection!.IsVisible);

            // Common controls & transparent checkbox are visible
            Assert.True(genericColorPanel!.IsVisible);
            Assert.True(thicknessPanel!.IsVisible);
            Assert.True(lineTextCommonPanel!.IsVisible);

            // 2. Switch to Specific view (index 1):
            categoryListBox.SelectedIndex = 1;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.False(generalSection.IsVisible);
            Assert.True(specificSection.IsVisible);

            // Specific controls (Top and Bottom annotation cards) are visible
            Assert.True(lineTextPanel!.IsVisible);
            Assert.True(lineTextTopColumnPanel!.IsVisible);
            Assert.True(lineTextBottomColumnPanel!.IsVisible);
        }
        finally
        {
            dialog.Close();
            lineText.Dispose();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_CurveLineTextObject_SplitsGeneralAndSpecificPanelsCorrectly()
    {
        var curveLineText = new CurveLineTextObject();

        var dialog = new DrawingSettingsDialog(curveLineText, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var categoryListBox = dialog.FindControl<ListBox>("CategoryListBox");
            var generalSection = dialog.FindControl<StackPanel>("GeneralSettingsSection");
            var specificSection = dialog.FindControl<StackPanel>("SpecificSettingsSection");
            var genericColorPanel = dialog.FindControl<StackPanel>("GenericColorPanel");
            var thicknessPanel = dialog.FindControl<StackPanel>("ThicknessPanel");
            var lineTextCommonPanel = dialog.FindControl<StackPanel>("LineTextCommonPanel");
            var lineTextPanel = dialog.FindControl<StackPanel>("LineTextPanel");
            var lineTextTopColumnPanel = dialog.FindControl<StackPanel>("LineTextTopColumnPanel");
            var lineTextBottomColumnPanel = dialog.FindControl<StackPanel>("LineTextBottomColumnPanel");

            Assert.NotNull(categoryListBox);
            Assert.NotNull(generalSection);
            Assert.NotNull(specificSection);
            Assert.NotNull(genericColorPanel);
            Assert.NotNull(thicknessPanel);
            Assert.NotNull(lineTextCommonPanel);
            Assert.NotNull(lineTextPanel);
            Assert.NotNull(lineTextTopColumnPanel);
            Assert.NotNull(lineTextBottomColumnPanel);

            // 1. In General view (index 0):
            Assert.Equal(0, categoryListBox!.SelectedIndex);
            Assert.True(generalSection!.IsVisible);
            Assert.False(specificSection!.IsVisible);

            // Common controls & transparent checkbox are visible
            Assert.True(genericColorPanel!.IsVisible);
            Assert.True(thicknessPanel!.IsVisible);
            Assert.True(lineTextCommonPanel!.IsVisible);

            // 2. Switch to Specific view (index 1):
            categoryListBox.SelectedIndex = 1;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.False(generalSection.IsVisible);
            Assert.True(specificSection.IsVisible);

            // Specific controls (Top and Bottom annotation cards) are visible
            Assert.True(lineTextPanel!.IsVisible);
            Assert.True(lineTextTopColumnPanel!.IsVisible);
            Assert.True(lineTextBottomColumnPanel!.IsVisible);
        }
        finally
        {
            dialog.Close();
            curveLineText.Dispose();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_LayoutStandardization_WidthAndRowLayout_Verified()
    {
        var ellipse = new EllipseObject(
            new ChartPoint(DateTime.Now, 100m),
            new ChartPoint(DateTime.Now.AddDays(5), 120m));

        var dialog = new DrawingSettingsDialog(ellipse, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            // 1. Verify Transparent label is updated
            var transparentCheck = dialog.FindControl<CheckBox>("LineTextTransparentCheck");
            Assert.NotNull(transparentCheck);
            var transparentGrid = Assert.IsType<Grid>(transparentCheck.Parent);
            var transparentText = Assert.Single(transparentGrid.Children.OfType<TextBlock>());
            Assert.Equal("Transparent", transparentText.Text);

            // 2. Verify ThicknessSpin width is 120 (4+ digits)
            var thicknessSpin = dialog.FindControl<NumericUpDown>("ThicknessSpin");
            Assert.NotNull(thicknessSpin);
            Assert.Equal(120, thicknessSpin.Width);

            // 3. Verify Ellipse AspectRatioSpin width is 120 and in 1-row layout (*, Auto)
            var aspectRatioSpin = dialog.FindControl<NumericUpDown>("EllipseAspectRatioSpin");
            Assert.NotNull(aspectRatioSpin);
            Assert.Equal(120, aspectRatioSpin.Width);
            Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Right, aspectRatioSpin.HorizontalAlignment);

            var parentGrid = Assert.IsType<Grid>(aspectRatioSpin.Parent);
            Assert.Equal(2, parentGrid.ColumnDefinitions.Count);
            Assert.Equal(GridLength.Star, parentGrid.ColumnDefinitions[0].Width);
            Assert.Equal(GridLength.Auto, parentGrid.ColumnDefinitions[1].Width);
            Assert.Contains(parentGrid.Children, c => c is TextBlock);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_DynamicTargetPriceProjection_StandardizedLayout_Verified()
    {
        var targetProjection = new TargetPriceProjectionObject();

        var dialog = new DrawingSettingsDialog(targetProjection, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var dynamicView = dialog.FindControl<StockAnalyzer.Avalonia.Views.Controls.DynamicDrawingSettingsView>("DynamicSettingsView");
            Assert.NotNull(dynamicView);
            Assert.True(dynamicView.IsVisible);

            var stackPanel = Assert.IsType<StackPanel>(dynamicView.Content);
            var cards = stackPanel.Children.OfType<Border>().Where(b => b.Classes.Contains("SettingsCard")).ToList();
            Assert.Equal(2, cards.Count);

            // Verify no vertical cell divider borders or header borders exist
            var allDescendantBorders = cards
                .Select(b => b.Child)
                .OfType<StackPanel>()
                .SelectMany(p => p.Children)
                .OfType<Border>()
                .ToList();
            Assert.Empty(allDescendantBorders);

            // Checkboxes are unified
            var checkboxes = cards
                .Select(b => b.Child)
                .OfType<StackPanel>()
                .SelectMany(p => p.Children.OfType<CheckBox>())
                .ToList();
            Assert.Equal(5, checkboxes.Count);
        }
        finally
        {
            dialog.Close();
            targetProjection.Dispose();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_ColorPicker_RightEdgeAlignedWithNumericUpDown_AndMinWidthZero()
    {
        using var line = new TrendLineObject(
            new ChartPoint(new DateTime(2025, 1, 1), 100m),
            new ChartPoint(new DateTime(2025, 1, 2), 110m));
        var dialog = new DrawingSettingsDialog(line, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var cp = dialog.FindControl<ColorPicker>("ColorPickerControl");
            var nud = dialog.FindControl<NumericUpDown>("ThicknessSpin");

            Assert.NotNull(cp);
            Assert.NotNull(nud);

            // MinWidth must be 0 to prevent Fluent Theme's default MinWidth=64 from adding 14px extra invisible right gap
            Assert.Equal(0.0, cp.MinWidth);
            Assert.Equal(50.0, cp.Width);
            Assert.Equal(50.0, cp.Bounds.Width);

            // ColorPicker's right edge must match NumericUpDown's right edge
            Assert.Equal(nud.Bounds.Right, cp.Bounds.Right);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_ActivatesClothoidArrowPanel_AndPopulatesDynamicControls()
    {
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var arrow = new ClothoidArrowObject(new ChartPoint(t1, 100m), new ChartPoint(t2, 120m));

        var dialog = new DrawingSettingsDialog(arrow, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var dynamicView = dialog.FindControl<StockAnalyzer.Avalonia.Views.Controls.DynamicDrawingSettingsView>("DynamicSettingsView");
            Assert.NotNull(dynamicView);
            Assert.True(dynamicView.IsVisible);

            var stackPanel = Assert.IsType<StackPanel>(dynamicView.Content);
            var cards = stackPanel.Children.OfType<Border>().Where(b => b.Classes.Contains("SettingsCard")).ToList();
            Assert.NotEmpty(cards);

            var labels = cards
                .Select(b => b.Child)
                .OfType<StackPanel>()
                .SelectMany(p => p.Children)
                .Select(c => c switch
                {
                    CheckBox cb => cb.Content?.ToString(),
                    Grid g => g.Children.OfType<TextBlock>().FirstOrDefault()?.Text,
                    _ => null
                })
                .Where(t => !string.IsNullOrEmpty(t))
                .ToList();

            Assert.Contains("Curvature Intensity", labels);
            Assert.Contains("Arrow Head Size", labels);
            Assert.Contains("Arrow Head Angle", labels);
            Assert.Contains("Fill Head", labels);
            Assert.DoesNotContain("Stroke Style", labels);
            Assert.True(dialog.FindControl<StackPanel>("StrokeStylePanel")!.IsVisible);
            Assert.DoesNotContain("Move Axis Mode", labels);
            Assert.DoesNotContain("Panel Index", labels);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_ActivatesClothoidZonePanel_AndPopulatesDynamicControls()
    {
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var zone = new ClothoidZoneObject(new ChartPoint(t1, 100m), new ChartPoint(t2, 120m));

        var dialog = new DrawingSettingsDialog(zone, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var dynamicView = dialog.FindControl<StockAnalyzer.Avalonia.Views.Controls.DynamicDrawingSettingsView>("DynamicSettingsView");
            Assert.NotNull(dynamicView);
            Assert.True(dynamicView.IsVisible);

            var stackPanel = Assert.IsType<StackPanel>(dynamicView.Content);
            var cards = stackPanel.Children.OfType<Border>().Where(b => b.Classes.Contains("SettingsCard")).ToList();
            Assert.NotEmpty(cards);

            var labels = cards
                .Select(b => b.Child)
                .OfType<StackPanel>()
                .SelectMany(p => p.Children)
                .Select(c => c switch
                {
                    CheckBox cb => cb.Content?.ToString(),
                    Grid g => g.Children.OfType<TextBlock>().FirstOrDefault()?.Text,
                    _ => null
                })
                .Where(t => !string.IsNullOrEmpty(t))
                .ToList();

            Assert.Contains("Zone Strength", labels);
            Assert.Contains("Is Closed Zone", labels);
            Assert.DoesNotContain("Stroke Style", labels);
            Assert.True(dialog.FindControl<StackPanel>("StrokeStylePanel")!.IsVisible);
            Assert.True(labels.Contains("Is Filled") || labels.Contains(LocalizationManager.Instance.Get("Param_IsFilled")));
            Assert.Contains("Blend Mode", labels);
            Assert.Contains("Gradient Type", labels);
            Assert.Contains("Gradient End Color", labels);
            Assert.Contains("Fill Alpha", labels);
            Assert.Contains("Gradient End Alpha", labels);
            Assert.DoesNotContain("Move Axis Mode", labels);
            Assert.DoesNotContain("Panel Index", labels);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void DrawingSettingsDialog_ActivatesDistributionRangePanel_AndEnforcesConstraints()
    {
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 1, 30, 0, 0, 0, DateTimeKind.Utc);
        using var dist = new DistributionRangeObject(new ChartPoint(t1, 100m), new ChartPoint(t2, 120m))
        {
            DataMode = DistributionDataMode.LogReturn,
            ReferenceDistribution = ReferenceDistributionType.StudentT,
            OverrideStudentTDegreesOfFreedom = false,
            StudentTDegreesOfFreedom = 6.5m
        };

        var dialog = new DrawingSettingsDialog(dist, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var distPanel = dialog.FindControl<StackPanel>("DistributionRangePanel");
            var dataModeCombo = dialog.FindControl<ComboBox>("DistDataModeCombo");
            var priceSourceCombo = dialog.FindControl<ComboBox>("DistPriceSourceCombo");
            var horizontalItem = dialog.FindControl<ComboBoxItem>("DistHorizontalProfileItem");
            var hintText = dialog.FindControl<TextBlock>("DistDisplayStyleHintText");
            var overrideCheck = dialog.FindControl<CheckBox>("DistOverrideStudentTCheck");
            var studentTSpin = dialog.FindControl<NumericUpDown>("DistStudentTDfSpin");
            var okButton = dialog.FindControl<Button>("OkButton");

            Assert.NotNull(distPanel);
            Assert.True(distPanel!.IsVisible);
            Assert.False(priceSourceCombo!.IsEnabled);
            Assert.False(horizontalItem!.IsEnabled);
            Assert.True(hintText!.IsVisible);
            Assert.True(overrideCheck!.IsEnabled);
            Assert.False(studentTSpin!.IsEnabled);

            overrideCheck.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(studentTSpin.IsEnabled);

            dataModeCombo!.SelectedIndex = (int)DistributionDataMode.Price;
            Dispatcher.UIThread.RunJobs();
            Assert.True(priceSourceCombo.IsEnabled);
            Assert.True(horizontalItem.IsEnabled);
            Assert.False(hintText.IsVisible);

            studentTSpin.Value = 12.5m;
            okButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(DistributionDataMode.Price, dist.DataMode);
            Assert.True(dist.OverrideStudentTDegreesOfFreedom);
            Assert.Equal(12.5m, dist.StudentTDegreesOfFreedom);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_PinToChart_CancelDoesNotMutatePoints_And_ApplyConverts()
    {
        var chartTransform = new LinearCoordinateTransform(
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 11, 0, 0, 0, DateTimeKind.Utc),
            100m,
            200m,
            800,
            600);
        var originalPoint = new ChartPoint(new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc), 150m);
        var hline = new HorizontalLineObject(originalPoint);

        var layerService = new StockAnalyzer.Avalonia.Services.Drawing.DrawingLayerService();
        var defaultLayer = layerService.EnsureDefaultLayer(StockAnalyzer.Core.Models.Drawing.PanelKey.Main);
        layerService.AddObjectToLayer(hline.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main, defaultLayer.LayerId);

        // 1. Toggle Pin in UI then Cancel -> neither IsPinnedToChart nor Points may change
        var dialogCancel = new DrawingSettingsDialog(hline, CreateRegistry(), null, null, null, _ => chartTransform, layerService);
        try
        {
            dialogCancel.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var pinCheck = dialogCancel.FindControl<CheckBox>("PinToChartCheck");
            var cancelBtn = dialogCancel.FindControl<Button>("CancelButton");
            Assert.NotNull(pinCheck);
            Assert.True(pinCheck!.IsEnabled);
            Assert.False(pinCheck.IsChecked == true);

            pinCheck.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(originalPoint, hline.Points[0]); // Must not convert before Apply/OK!

            cancelBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(hline.IsPinnedToChart);
            Assert.Equal(originalPoint, hline.Points[0]);
        }
        finally
        {
            dialogCancel.Close();
        }

        // 2. Toggle Pin in UI then Apply -> converts Points and sets IsPinnedToChart
        var dialogApply = new DrawingSettingsDialog(hline, CreateRegistry(), null, null, null, _ => chartTransform, layerService);
        try
        {
            dialogApply.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var pinCheck = dialogApply.FindControl<CheckBox>("PinToChartCheck");
            var applyBtn = dialogApply.FindControl<Button>("ApplyButton");
            var cancelBtn = dialogApply.FindControl<Button>("CancelButton");

            var pinHelpTip = dialogApply.FindControl<StockAnalyzer.Avalonia.Views.Controls.HelpTip>("PinToChartHelpTip")!;
            Assert.True(pinHelpTip.IsVisible);
            Assert.False(string.IsNullOrWhiteSpace(pinHelpTip.Text));
            pinCheck!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            ((global::Avalonia.Automation.Provider.IInvokeProvider)global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(pinHelpTip.TriggerButton)).Invoke();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Assert.True(pinHelpTip.IsFlyoutOpen);

            applyBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.True(hline.IsPinnedToChart);
            Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, hline.Points[0].Time.Date);

            // Cancel after Apply keeps the Apply'd state intact
            cancelBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(hline.IsPinnedToChart);
            Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, hline.Points[0].Time.Date);
        }
        finally
        {
            dialogApply.Close();
            hline.Dispose();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_PinToChart_PresetKeepsPlaceholderAnchorsAndAppliesFlag()
    {
        var service = new DrawingToolPresetService();
        var preset = Assert.IsType<AnchoredVwapObject>(service.GetOrCreatePresetObject(DrawingTool.AnchoredVWAP));
        var original = preset.Points.Single();
        var dialog = new DrawingSettingsDialog(preset, CreateRegistry());
        try
        {
            dialog.Show();
            dialog.FindControl<CheckBox>("PinToChartCheck")!.IsChecked = true;
            ClickSetting(dialog, "OkButton");
            Assert.True(preset.IsPinnedToChart);
            Assert.Equal(original, preset.Points.Single());
            using var placed = new AnchoredVwapObject(new ChartPoint(ScreenSpaceCoordinateTransform.NormalizedTimeBase, 0.5m));
            service.ApplyPresetToNewObject(DrawingTool.AnchoredVWAP, placed);
            Assert.True(placed.IsPinnedToChart);
            Assert.Equal(0.5m, placed.Points[0].Price);
        }
        finally { dialog.Close(); preset.Dispose(); }
    }

    [AvaloniaFact]
    public void SettingsDialog_PinToChart_DisabledWhenContainingLayerIsScreenSpace()
    {
        var chartTransform = new LinearCoordinateTransform(
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 11, 0, 0, 0, DateTimeKind.Utc),
            100m,
            200m,
            800,
            600);
        var hline = new HorizontalLineObject(new ChartPoint(ScreenSpaceCoordinateTransform.NormalizedTimeBase, 0.5m));
        var layerService = new StockAnalyzer.Avalonia.Services.Drawing.DrawingLayerService();
        var screenLayerId = layerService.CreateLayer(StockAnalyzer.Core.Models.Drawing.PanelKey.Main, "Pinned Layer", isScreenSpace: true).TargetId!.Value;
        layerService.AddObjectToLayer(hline.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main, screenLayerId);

        var dialog = new DrawingSettingsDialog(hline, CreateRegistry(), null, null, null, _ => chartTransform, layerService);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var pinCheck = dialog.FindControl<CheckBox>("PinToChartCheck");
            var hint = dialog.FindControl<TextBlock>("PinToChartLayerHint");
            Assert.NotNull(pinCheck);
            Assert.NotNull(hint);
            Assert.True(pinCheck!.IsChecked == true);
            Assert.False(pinCheck.IsEnabled);
            Assert.True(hint!.IsVisible);
            Assert.False(hline.IsPinnedToChart);
        }
        finally
        {
            dialog.Close();
            hline.Dispose();
        }
    }

    [AvaloniaFact]
    public void RelativePerformanceCatalog_AtMinimumWidth_PreservesEqualColumnsAndGutter()
    {
        var registry = new DrawingSettingsPanelRegistry();
        registry.Register(new RelativePerformanceLineSettingsPanelDefinition());
        using var drawing = new RelativePerformanceLineObject(new ChartPoint(new DateTime(2026, 2, 1), 100m));
        var dialog = new DrawingSettingsDialog(drawing, registry);
        try
        {
            dialog.Width = dialog.MinWidth;
            dialog.Show();
            dialog.FindControl<ListBox>("CategoryListBox")!.SelectedIndex = 1;
            dialog.UpdateLayout();
            var left = (StackPanel)dialog.FindControl<ListBox>("RplSymbolListBox")!.Parent!;
            var right = (StackPanel)dialog.FindControl<ListBox>("RplSavedPresetsListBox")!.Parent!;
            Assert.True(left.Bounds.Width > 0);
            Assert.InRange(Math.Abs(left.Bounds.Width - right.Bounds.Width), 0, 1);
            Assert.Equal(20, right.Bounds.X - left.Bounds.Right);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void SettingsDialog_InformationPanel_LineFoldersDragDropAndCancelRollback()
    {
        using var info = new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject();
        int initialCount = info.LayoutItems.Count;
        var initialKeys = info.LayoutItems.Select(i => i.FieldKey).ToList();

        // 1. Add Line folder and drag a field into it, then Cancel -> original LayoutItems preserved
        var dialogCancel = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialogCancel.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var addLineBtn = dialogCancel.FindControl<Button>("InformationAddLineFolderButton");
            var cancelBtn = dialogCancel.FindControl<Button>("CancelButton");
            var list = dialogCancel.FindControl<ItemsControl>("InformationLayoutList");
            Assert.NotNull(addLineBtn);
            Assert.NotNull(list);

            var folders = Assert.IsAssignableFrom<IEnumerable<InformationLineFolderViewModel>>(list!.ItemsSource).ToList();
            int initialFolderCount = folders.Count;

            addLineBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(initialFolderCount + 1, Assert.IsAssignableFrom<IEnumerable<InformationLineFolderViewModel>>(list.ItemsSource).Count());

            cancelBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(initialKeys, info.LayoutItems.Select(i => i.FieldKey).ToList());
        }
        finally
        {
            dialogCancel.Close();
        }

        // 2. Add Line folder, drag Symbol onto Date (intra-folder reorder), drag Volume into new Line folder, then OK -> committed cleanly
        var dialogOk = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialogOk.Show();
            var categoryList = dialogOk.FindControl<ListBox>("CategoryListBox");
            if (categoryList != null && categoryList.ItemCount > 1)
            {
                categoryList.SelectedIndex = 1;
            }
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var addLineBtn = dialogOk.FindControl<Button>("InformationAddLineFolderButton");
            var okBtn = dialogOk.FindControl<Button>("OkButton");
            var list = dialogOk.FindControl<ItemsControl>("InformationLayoutList");
            Assert.NotNull(list);
            Assert.True(global::Avalonia.Input.DragDrop.GetAllowDrop(list!));

            addLineBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            dialogOk.UpdateLayout();

            var folders = Assert.IsAssignableFrom<IEnumerable<InformationLineFolderViewModel>>(list.ItemsSource).ToList();
            var line1 = folders[0];
            var symbolRow = line1.Items[0];
            var dateRow = line1.Items[1];
            var volumeRow = folders.SelectMany(f => f.Items).First(r => r.FieldKey == InformationFieldCatalog.Volume);
            var newFolder = folders[^1];

            var rowBorders = list.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Classes.Contains(StockAnalyzer.Avalonia.Views.Dialogs.IndicatorListDragGesture.RowClass))
                .ToList();
            var dateBorder = rowBorders.First(b => ReferenceEquals(b.DataContext, dateRow));
            var dateBottom = dateBorder.TranslatePoint(new global::Avalonia.Point(dateBorder.Bounds.Width / 2, Math.Max(1.0, dateBorder.Bounds.Height - 2)), list)!.Value;

#pragma warning disable CS0618
            var dragSymbol = new global::Avalonia.Input.DataObject();
            dragSymbol.Set(InformationSettingsPanelDefinition.InfoFieldDragFormat, symbolRow);
            var overRow = new global::Avalonia.Input.DragEventArgs(global::Avalonia.Input.DragDrop.DragOverEvent, dragSymbol, list, dateBottom, global::Avalonia.Input.KeyModifiers.None);
            var listSize = list.Bounds.Size;
            var rowContent = Assert.IsAssignableFrom<Control>(dateBorder.Child);
            var rowOrigin = rowContent.TranslatePoint(default, list)!.Value;
            var dateTop = dateBorder.TranslatePoint(new global::Avalonia.Point(dateBorder.Bounds.Width / 2, 1), list)!.Value;
            list.RaiseEvent(new global::Avalonia.Input.DragEventArgs(global::Avalonia.Input.DragDrop.DragOverEvent, dragSymbol, list, dateTop, global::Avalonia.Input.KeyModifiers.None));
            dialogOk.UpdateLayout();
            Assert.Contains(IndicatorListDragGesture.DropBeforeClass, dateBorder.Classes);
            Assert.Equal(listSize, list.Bounds.Size);
            Assert.Equal(rowOrigin, rowContent.TranslatePoint(default, list)!.Value);
            list.RaiseEvent(overRow);
            dialogOk.UpdateLayout();
            Assert.Contains(IndicatorListDragGesture.DropAfterClass, dateBorder.Classes);
            Assert.Equal(listSize, list.Bounds.Size);
            Assert.Equal(rowOrigin, rowContent.TranslatePoint(default, list)!.Value);
            Assert.Equal(global::Avalonia.Input.DragDropEffects.Move, overRow.DragEffects);
            list.RaiseEvent(new global::Avalonia.Input.DragEventArgs(global::Avalonia.Input.DragDrop.DropEvent, dragSymbol, list, dateBottom, global::Avalonia.Input.KeyModifiers.None));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new[] { InformationFieldCatalog.Date, InformationFieldCatalog.Symbol }, line1.Items.Select(r => r.FieldKey).ToArray());

            // Resolve the second drop target after the first reorder has laid out the cards.
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            dialogOk.UpdateLayout();
            var newFolderCard = list.GetVisualDescendants().OfType<Border>()
                .First(b => b.Classes.Contains("InfoFolderCard") && ReferenceEquals(b.DataContext, newFolder));
            var folderCenter = newFolderCard.TranslatePoint(new global::Avalonia.Point(newFolderCard.Bounds.Width / 2, newFolderCard.Bounds.Height / 2), list)!.Value;
            var dragVolume = new global::Avalonia.Input.DataObject();
            dragVolume.Set(InformationSettingsPanelDefinition.InfoFieldDragFormat, volumeRow);
            var folderSize = newFolderCard.Bounds.Size;
            var folderContent = Assert.IsAssignableFrom<Control>(newFolderCard.Child);
            var folderOrigin = folderContent.TranslatePoint(default, list)!.Value;
            list.RaiseEvent(new global::Avalonia.Input.DragEventArgs(global::Avalonia.Input.DragDrop.DragOverEvent, dragVolume, list, folderCenter, global::Avalonia.Input.KeyModifiers.None));
            dialogOk.UpdateLayout();
            Assert.Contains(StockAnalyzer.Avalonia.Views.Backtest.ConditionDragGesture.DropInsideClass, newFolderCard.Classes);
            Assert.Equal(folderSize, newFolderCard.Bounds.Size);
            Assert.Equal(folderOrigin, folderContent.TranslatePoint(default, list)!.Value);
            list.RaiseEvent(new global::Avalonia.Input.DragEventArgs(global::Avalonia.Input.DragDrop.DropEvent, dragVolume, list, folderCenter, global::Avalonia.Input.KeyModifiers.None));
            Dispatcher.UIThread.RunJobs();
#pragma warning restore CS0618

            Assert.Contains(newFolder.Items, r => r.FieldKey == InformationFieldCatalog.Volume);

            okBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            // Line 5 became empty when Volume moved to Line 8, so its break is omitted and hidden records follow Volume
            Assert.Equal(initialCount, info.LayoutItems.Count);
            Assert.Equal(InformationFieldCatalog.Date, info.LayoutItems[0].FieldKey);
            Assert.Equal(InformationFieldCatalog.Symbol, info.LayoutItems[1].FieldKey);
            int lastBreakIdx = info.LayoutItems.FindLastIndex(i => i.Kind == StockAnalyzer.Core.Models.Drawing.InformationItemKind.LineBreak);
            Assert.True(lastBreakIdx >= 0);
            Assert.Equal(InformationFieldCatalog.Volume, info.LayoutItems[lastBreakIdx + 1].FieldKey);
        }
        finally
        {
            dialogOk.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_InformationPanel_FiltersToDataTabFields_AndPreservesHiddenFields()
    {
        using var info = new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject();
        int initialCount = info.LayoutItems.Count;

        // 1. Standard Candlestick snapshot -> specialized Kagi/Renko/P&F/TLB/ReverseWatch fields are hidden from folder UI
        info.Snapshot = new ChartInformationSnapshot(
            DateTime.UtcNow,
            Candle: null,
            Indicators: Array.Empty<IndicatorInformationItem>(),
            Drawings: Array.Empty<DrawingInformationItem>(),
            Symbol: "7203",
            Specialized: null,
            ActiveChartType: ChartType.Candlestick);

        var dialogCandle = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialogCandle.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var list = dialogCandle.FindControl<ItemsControl>("InformationLayoutList");
            var okBtn = dialogCandle.FindControl<Button>("OkButton");
            Assert.NotNull(list);

            var folders = Assert.IsAssignableFrom<IEnumerable<InformationLineFolderViewModel>>(list!.ItemsSource).ToList();
            var rows = folders.SelectMany(f => f.Items).ToList();
            Assert.Contains(rows, r => r.FieldKey == InformationFieldCatalog.Open);
            Assert.Contains(rows, r => r.FieldKey == InformationFieldCatalog.Volume);
            Assert.DoesNotContain(rows, r => r.FieldKey == InformationFieldCatalog.KagiMove);
            Assert.DoesNotContain(rows, r => r.FieldKey == InformationFieldCatalog.RenkoCount);
            Assert.DoesNotContain(rows, r => r.FieldKey == InformationFieldCatalog.ThreeLineBreakCount);
            Assert.DoesNotContain(rows, r => r.FieldKey == InformationFieldCatalog.ReverseWatchValue);
            Assert.DoesNotContain(rows, r => r.FieldKey == InformationFieldCatalog.TrendDays);

            // Committing on Candlestick must preserve hidden chart-type entries
            okBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(initialCount, info.LayoutItems.Count);
        }
        finally
        {
            dialogCandle.Close();
        }

        // 2. Kagi snapshot -> shows KagiMove/ReversalPrice/Trend fields and hides High/Low/Volume/RenkoCount
        info.Snapshot = info.Snapshot with { ActiveChartType = ChartType.Kagi };
        var dialogKagi = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialogKagi.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var list = dialogKagi.FindControl<ItemsControl>("InformationLayoutList");
            var folders = Assert.IsAssignableFrom<IEnumerable<InformationLineFolderViewModel>>(list!.ItemsSource).ToList();
            var rows = folders.SelectMany(f => f.Items).ToList();
            Assert.Contains(rows, r => r.FieldKey == InformationFieldCatalog.KagiMove);
            Assert.Contains(rows, r => r.FieldKey == InformationFieldCatalog.ReversalPrice);
            Assert.Contains(rows, r => r.FieldKey == InformationFieldCatalog.TrendDays);
            Assert.DoesNotContain(rows, r => r.FieldKey == InformationFieldCatalog.High);
            Assert.DoesNotContain(rows, r => r.FieldKey == InformationFieldCatalog.Volume);
            Assert.DoesNotContain(rows, r => r.FieldKey == InformationFieldCatalog.RenkoCount);
        }
        finally
        {
            dialogKagi.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_InformationPanel_IndividualCatalog_AddRemoveAndDragFromCatalog()
    {
        using var info = new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject();
        info.Snapshot = new ChartInformationSnapshot(
            DateTime.UtcNow,
            Candle: null,
            Indicators: new[]
            {
                new IndicatorInformationItem("SMA(20)", "100.000", IndicatorColor.FromRgb(255, 0, 0)),
                new IndicatorInformationItem("RSI(14)", "55.000", IndicatorColor.FromRgb(0, 255, 0))
            },
            Drawings: new[]
            {
                new DrawingInformationItem("Horizontal Line", "Price", "105.000", IndicatorColor.FromRgb(0, 128, 255))
            },
            Symbol: "7203",
            Specialized: null,
            ActiveChartType: ChartType.Candlestick);

        var dialog = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialog.Show();
            var categoryList = dialog.FindControl<ListBox>("CategoryListBox");
            if (categoryList != null && categoryList.ItemCount > 1) categoryList.SelectedIndex = 1;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var layoutList = dialog.FindControl<ItemsControl>("InformationLayoutList");
            var catalogList = dialog.FindControl<ItemsControl>("InformationCatalogList");
            var okBtn = dialog.FindControl<Button>("OkButton");
            Assert.NotNull(layoutList);
            Assert.NotNull(catalogList);

            var lineFolders = Assert.IsAssignableFrom<IEnumerable<InformationLineFolderViewModel>>(layoutList!.ItemsSource).ToList();
            var catalogFolders = Assert.IsAssignableFrom<IEnumerable<InformationCatalogFolderViewModel>>(catalogList!.ItemsSource).ToList();
            Assert.Equal(3, catalogFolders.Count); // Market Data, Technical Indicators, Drawing Tools

            // Individual indicators and drawings start in catalog (not forced together in default Lines)
            Assert.Equal(2, catalogFolders[1].Items.Count);
            Assert.Single(catalogFolders[2].Items);
            Assert.Empty(catalogFolders[0].Items); // All Candlestick Market Data fields are in Lines 1..5 initially

            // 1. Remove 'High' from Line 2 -> appears in Market Data catalog folder
            var highRow = lineFolders.SelectMany(f => f.Items).First(r => r.FieldKey == InformationFieldCatalog.High);
            highRow.RemoveCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(catalogFolders[0].Items, c => c.FieldKey == InformationFieldCatalog.High);

            // 2. Click '+' on SMA(20) in Technical Indicators catalog -> added to last Line folder, removed from catalog
            var smaCatalog = catalogFolders[1].Items.First(c => c.FieldKey == InformationFieldCatalog.MakeIndicatorKey("SMA(20)"));
            smaCatalog.AddItemCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(lineFolders[^1].Items, r => r.FieldKey == smaCatalog.FieldKey);
            Assert.Single(catalogFolders[1].Items); // Only RSI(14) left

            // 3. Drag Horizontal Line from Drawing Tools catalog into Line 1 folder
            var hlineCatalog = catalogFolders[2].Items[0];
            var line1Card = layoutList.GetVisualDescendants().OfType<Border>()
                .First(b => b.Classes.Contains("InfoFolderCard") && ReferenceEquals(b.DataContext, lineFolders[0]));
            var line1DropPt = line1Card.TranslatePoint(new global::Avalonia.Point(line1Card.Bounds.Width / 2, line1Card.Bounds.Height - 2), layoutList)!.Value;

#pragma warning disable CS0618
            var dragCatalog = new global::Avalonia.Input.DataObject();
            dragCatalog.Set(InformationSettingsPanelDefinition.InfoCatalogDragFormat, hlineCatalog);
            layoutList.RaiseEvent(new global::Avalonia.Input.DragEventArgs(global::Avalonia.Input.DragDrop.DropEvent, dragCatalog, layoutList, line1DropPt, global::Avalonia.Input.KeyModifiers.None));
            Dispatcher.UIThread.RunJobs();
#pragma warning restore CS0618

            Assert.Contains(lineFolders[0].Items, r => r.FieldKey == hlineCatalog.FieldKey);
            Assert.Empty(catalogFolders[2].Items);

            okBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain(info.LayoutItems, r => r.FieldKey == InformationFieldCatalog.High);
            Assert.Contains(info.LayoutItems, r => r.FieldKey == smaCatalog.FieldKey);
            Assert.Contains(info.LayoutItems, r => r.FieldKey == hlineCatalog.FieldKey);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_InformationPanel_BorderOpacity_ZeroToHundred_CommitsAndRollbacks()
    {
        using var info = new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject();
        Assert.Equal(100, info.BorderOpacity);

        // 1. Change BorderOpacity to 0 then Cancel -> remains 100
        var dialogCancel = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialogCancel.Show();
            var categoryList = dialogCancel.FindControl<ListBox>("CategoryListBox");
            if (categoryList != null && categoryList.ItemCount > 1) categoryList.SelectedIndex = 1;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.Null(dialogCancel.FindControl<NumericUpDown>("InformationBorderOpacitySpin"));
            var borderOpacitySpin = dialogCancel.FindControl<NumericUpDown>("GenericOpacitySpin");
            var cancelBtn = dialogCancel.FindControl<Button>("CancelButton");
            Assert.NotNull(borderOpacitySpin);
            Assert.Equal(0m, borderOpacitySpin!.Minimum);
            Assert.Equal(100m, borderOpacitySpin.Maximum);

            borderOpacitySpin.Value = 0m;
            Dispatcher.UIThread.RunJobs();
            cancelBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(100, info.BorderOpacity);
        }
        finally
        {
            dialogCancel.Close();
        }

        // 2. Change BorderOpacity to 0 then OK -> commits 0
        var dialogOk = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialogOk.Show();
            var categoryList = dialogOk.FindControl<ListBox>("CategoryListBox");
            if (categoryList != null && categoryList.ItemCount > 1) categoryList.SelectedIndex = 1;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var borderOpacitySpin = dialogOk.FindControl<NumericUpDown>("GenericOpacitySpin");
            var okBtn = dialogOk.FindControl<Button>("OkButton");
            borderOpacitySpin!.Value = 0m;
            Dispatcher.UIThread.RunJobs();
            okBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, info.BorderOpacity);
            Assert.Equal(255, info.Color.A);
        }
        finally
        {
            dialogOk.Close();
        }
    }

    private static void ClickSetting(DrawingSettingsDialog dialog, string name)
    {
        dialog.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(128, 50, 25)]
    [InlineData(1, 100, 0)]
    [InlineData(5, 50, 1)]
    [InlineData(255, 99, 99)]
    public void InformationOpacity_PreservesLegacyPairUntilEdited(int alpha, int border, int expected)
    {
        using var info = new InformationObject { Color = Color.FromArgb((byte)alpha, 10, 20, 30), BorderOpacity = border };
        var dialog = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            var picker = dialog.FindControl<ColorPicker>("ColorPickerControl")!;
            Assert.False(picker.IsAlphaEnabled);
            Assert.True(dialog.FindControl<TextBlock>("InformationOpacityLabel")!.IsVisible);
            Assert.False(dialog.FindControl<TextBlock>("GenericOpacityLabel")!.IsVisible);
            Assert.Equal((decimal)expected, spin.Value);
            ClickSetting(dialog, "ApplyButton");
            Assert.Equal(Color.FromArgb((byte)alpha, 10, 20, 30), info.Color);
            Assert.Equal(border, info.BorderOpacity);
            picker.Color = Colors.Red;
            ClickSetting(dialog, "ApplyButton");
            Assert.Equal(Color.FromArgb((byte)alpha, 255, 0, 0), info.Color);
            Assert.Equal(border, info.BorderOpacity);
            spin.Value = 50;
            ClickSetting(dialog, "ApplyButton");
            Assert.Equal(Colors.Red, info.Color);
            Assert.Equal(50, info.BorderOpacity);
            ClickSetting(dialog, "ResetButton");
            Assert.Equal(100, info.BorderOpacity);
            Assert.Equal(255, info.Color.A);
            ClickSetting(dialog, "CancelButton");
            Assert.Equal(Colors.Red, info.Color);
            Assert.Equal(50, info.BorderOpacity);
            Assert.Equal(10, info.FillOpacity);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void InformationOpacity_ExplicitZeroNormalizesInvisibleLegacyAlpha(bool paste)
    {
        using var info = new InformationObject { Color = Color.FromArgb(1, 20, 30, 40) };
        var dialog = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            var editor = spin.GetVisualDescendants().OfType<TextBox>().Single();
            editor.Focus();
            ClickSetting(dialog, "ApplyButton");
            Assert.Equal(1, info.Color.A);
            editor.SelectAll();
            if (paste)
            {
                editor.RaiseEvent(new RoutedEventArgs(TextBox.PastingFromClipboardEvent));
                editor.SelectedText = "0";
            }
            else
            {
                editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "0" });
            }
            ClickSetting(dialog, "ApplyButton");
            Assert.Equal(0, info.BorderOpacity);
            Assert.Equal(255, info.Color.A);
            ClickSetting(dialog, "OkButton");
            using var restored = InformationObject.FromHudSettings(info.ToHudSettings());
            Assert.Equal(0, restored.BorderOpacity);
            Assert.Equal(Color.FromRgb(20, 30, 40), restored.Color);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async System.Threading.Tasks.Task GeneralStrokeOpacity_UsesProductionPanelsAndClassifiesEveryNewCandidate()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<IDrawingSettingsPanelRegistry>();
        // Consumers of General Color.A in normal, unselected rendering, including inherited strokes.
        HashSet<string> strokes = new(StringComparer.Ordinal)
        {
            "AnchoredVwapObject",
            "ArimaProjectionObject",
            "AutoTimeCycleObject",
            "BootstrapConfidenceBandObject",
            "CalloutObject",
            "ClassicPivotPointsObject",
            "ClothoidCurveProjectionObject",
            "CrossLineObject",
            "CubicSplineCurveObject",
            "CyclicLinesObject",
            "DatePriceRangeObject",
            "DisjointChannelObject",
            "DtwProjectionObject",
            "ElliottWaveObject",
            "EllipseAnnulusObject",
            "EllipseObject",
            "FftProjectionObject",
            "FibonacciArcObject",
            "FibonacciChannelObject",
            "FibonacciCircleObject",
            "FibonacciExpansionObject",
            "FibonacciFanObject",
            "FibonacciTimeZoneObject",
            "FrechetProjectionObject",
            "GannBoxObject",
            "GannFanObject",
            "GannGridObject",
            "GannSquare144Object",
            "GannSquareObject",
            "GannSquareOfNineObject",
            "GannWheelObject",
            "GarchVolatilityConeObject",
            "HmmProjectionObject",
            "HorizontalLineObject",
            "HoughAutoLinesObject",
            "HoughMagneticLineObject",
            "HoughParabolicCurveObject",
            "IchimokuTimeLinesObject",
            "KalmanFilterProjectionObject",
            "NonlinearRegressionCurveObject",
            "ParallelChannelObject",
            "PchipCurveObject",
            "PearsonProjectionObject",
            "PitchforkObject",
            "PolynomialRegressionProjectionObject",
            "PriceLabelObject",
            "RegressionTrendObject",
            "RegularPolygonObject",
            "RelativePerformanceLineObject",
            "RobustRegressionTrendObject",
            "SineLineObject",
            "SsaProjectionObject",
            "TargetPriceProjectionObject",
            "TextObject",
            "TimeCyclesObject",
            "TriangleObject",
            "VectorPathObject",
            "VerticalLineObject",
            "WeightedRegressionTrendObject",
        };
        HashSet<string> dedicatedOrFixed = new(StringComparer.Ordinal)
        {
            "AutoElliottWaveObject",
            "DistributionRangeObject",
            "FftSpectrumObject",
            "FixedRangeVolumeProfileObject",
            "GhostFeedObject",
            "HarmonicPatternObject",
            "HoughKeyLevelsObject",
            "HoughResonantFanObject",
            "RangeRegimeDiagnosticCardObject",
            "SsaAnomalyHighlightObject",
            "SsaMultiComponentObject",
            "SsaSupportResistanceObject",
            "SsaDynamicEnvelopesObject",
            "SsaProjectedTargetsObject",
            "SsaStructuralPivotsObject",
            "TimeAtPriceObject",
            "BarPatternObject",
            "GeometricPatternObject",
            "IconObject",
            "LongShortPositionObject",
        };
        foreach (var (name, type) in ChartObjectTypeRegistry.GetRegisteredTypes().OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (typeof(RelativeGeometricRenderer).IsAssignableFrom(type) || type.GetProperty("Alpha") != null) continue;
            bool expected = strokes.Remove(name);
            Assert.True(expected || dedicatedOrFixed.Remove(name), $"Unclassified drawing {name}");
            var drawing = ChartObjectInstanceFactory.Create(type);
            drawing.Color = Color.FromArgb(37, 10, 20, 30);
            var original = drawing.Color;
            if (drawing is VectorPathObject path) path.StrokeOpacity = 0.5;
            var dialog = new DrawingSettingsDialog(drawing, registry);
            try
            {
                var visible = dialog.FindControl<StackPanel>("GenericOpacityPanel")!.IsVisible;
                Assert.True(expected == visible, $"{name}: expected stroke editor={expected}, found {visible}");
                if (!expected)
                {
                    ClickSetting(dialog, "ApplyButton");
                    Assert.True(original == drawing.Color, $"{name}: hidden spin changed Color");
                    continue;
                }
                Assert.True(dialog.FindControl<StackPanel>("GenericColorPanel")!.IsVisible);
                Assert.True(dialog.FindControl<TextBlock>("InformationOpacityLabel")!.IsVisible);
                Assert.False(dialog.FindControl<TextBlock>("GenericOpacityLabel")!.IsVisible);
                Assert.False(dialog.FindControl<ColorPicker>("ColorPickerControl")!.IsAlphaEnabled);
                var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
                Assert.Equal(0m, spin.Minimum);
                Assert.Equal(100m, spin.Maximum);
                Assert.Equal(1m, spin.Increment);
                spin.Value = 50;
                ClickSetting(dialog, "ApplyButton");
                Assert.True(drawing.Color == Color.FromArgb(128, 10, 20, 30), $"{name}: {drawing.Color}");
                if (drawing is VectorPathObject vector)
                {
                    Assert.Equal(0.5, vector.StrokeOpacity);
                    Assert.Equal(64, StockAnalyzer.Core.Rendering.VectorPathSkiaBuilder.WithOpacity(
                        vector.Color.ToUInt32(), vector.StrokeOpacity).Alpha);
                }

                var manager = new ChartObjectManager();
                manager.AddObject(drawing);
                foreach (var color in new[] { drawing.Color, Color.FromUInt32(0) })
                {
                    drawing.Color = color;
                    var state = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("7203", TimeframeType.Daily), revision: 1);
                    using var restored = DrawingDocumentCodec.Materialize(state);
                    var copy = Assert.Single(restored.Objects[ChartDrawingContextType.Standard]);
                    Assert.True(copy.GetType() == type && copy.Color == color, $"{name}: codec changed {color} to {copy.Color}");
                }
            }
            finally
            {
                dialog.Close();
                (drawing as IDisposable)?.Dispose();
            }
        }
        Assert.Empty(strokes);
        Assert.Empty(dedicatedOrFixed);
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_CapacityRestoreRetiresOldDialog()
    {
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var manager = new ChartObjectManager();
        using var coordinator = new DrawingEditCoordinator(manager, new DrawingHistoryService(key, maxByteBudget: 1), new DrawingDocumentSession(key));
        var line = new HorizontalLineObject(new ChartPoint(DateTime.UnixEpoch, 10m)) { Color = Colors.Blue };
        manager.AddObject(line);
        var originalId = line.Id;
        int saves = 0;
        var dialog = new DrawingSettingsDialog(line, CreateRegistry(), _ => saves++, coordinator);
        try
        {
            dialog.Show();
            dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value = 50;
            ClickSetting(dialog, "ApplyButton");
            var live = Assert.Single(manager.Objects);
            Assert.NotSame(line, live);
            Assert.Equal(Colors.Blue, live.Color);
            Assert.False(dialog.IsVisible);
            Assert.True(dialog.RetryAfterRestore);
            Assert.False(coordinator.IsEditing);
            Assert.True(coordinator.TryResolveCurrentRuntimeId(originalId, out var id));
            Assert.Same(live, manager.GetObject(id));
            Assert.Equal(0, coordinator.UndoCount);
            Assert.Equal(0, saves);
            Assert.Null(DialogService.ResolveRestoredDrawing(line, originalId, coordinator, _ => null));
            Assert.Null(DialogService.ResolveRestoredDrawing(line, originalId, coordinator, _ => line));
            var target = DialogService.ResolveRestoredDrawing(line, originalId, coordinator, manager.GetObject);
            Assert.Same(live, target);

            // Retry with room for the operation, using the same restored manager.
            using var next = new DrawingEditCoordinator(manager, new DrawingHistoryService(key), new DrawingDocumentSession(key));
            IChartObject? saved = null;
            var retry = new DrawingSettingsDialog(target!, CreateRegistry(), obj => saved = obj, next);
            try
            {
                retry.Show();
                var spin = retry.FindControl<NumericUpDown>("GenericOpacitySpin")!;
                Assert.Equal(100m, spin.Value);
                spin.Value = 50;
                ClickSetting(retry, "ApplyButton");
                Assert.Same(Assert.Single(manager.Objects), saved);
                Assert.Equal(128, saved!.Color.A);
                Assert.Equal(1, next.UndoCount);
                ClickSetting(retry, "CancelButton");
                Assert.Equal(128, Assert.Single(manager.Objects).Color.A);
            }
            finally { retry.Close(); }
        }
        finally { dialog.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("initial", 255)]
    [InlineData("retry", 128)]
    [InlineData("begin-throws", 128)]
    [InlineData("commit-throws", 255)]
    public void GeneralStrokeOpacity_LostOwnershipBlocksResetAndSubmit(string failure, int expected)
    {
        using var line = new HorizontalLineObject(default) { Color = Colors.Blue };
        var coordinator = new Moq.Mock<IDrawingEditCoordinator>();
        int begins = 0, commits = 0, saves = 0;
        coordinator.Setup(c => c.BeginEdit(DrawingOperationKind.SettingsApply)).Returns(() =>
        {
            if (++begins == 1 && failure != "initial") return DrawingBeginResult.Succeeded(DrawingEditToken.NewToken());
            if (failure == "begin-throws") throw new InvalidOperationException("Reacquire failed");
            return DrawingBeginResult.Busy();
        });
        coordinator.Setup(c => c.Commit(Moq.It.IsAny<DrawingEditToken>())).Returns(() =>
        {
            commits++;
            if (failure == "commit-throws") throw new InvalidOperationException("Capture failed");
            return DrawingCommandResult.Success();
        });
        var dialog = new DrawingSettingsDialog(line, CreateRegistry(), _ => saves++, coordinator.Object);
        try
        {
            dialog.Show();
            dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value = 50;
            ClickSetting(dialog, "ApplyButton");
            Assert.False(dialog.FindControl<Button>("ResetButton")!.IsEnabled);
            ClickSetting(dialog, "ResetButton");
            ClickSetting(dialog, "ApplyButton");
            ClickSetting(dialog, "CancelButton");
            Assert.Equal(Color.FromArgb((byte)expected, 0, 0, 255), line.Color);
            Assert.Equal(expected == 128 ? 1 : 0, saves);
            Assert.Equal(failure == "initial" ? 0 : 1, commits);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void GeneralStrokeOpacity_PreviewNeverPersists(bool cancel)
    {
        using var line = new HorizontalLineObject(default) { Color = Colors.Blue, Thickness = 4 };
        var saves = new List<Color>();
        var paints = new List<Color>();
        var dialog = new DrawingSettingsDialog(line, CreateRegistry(), obj => saves.Add(obj.Color))
        {
            RedrawPreview = () => paints.Add(line.Color)
        };
        try
        {
            dialog.Show();
            dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value = 50;
            ClickSetting(dialog, "ApplyButton");
            var accepted = line.Color;
            ClickSetting(dialog, "ResetButton");
            Assert.Equal(255, line.Color.A);
            if (cancel) ClickSetting(dialog, "CancelButton");
            else dialog.Close();
            Assert.Equal(accepted, Assert.Single(saves));
            var configured = DrawingThemeContext.GetConfiguredDrawingColor();
            Assert.Equal(new[] { Color.FromRgb(configured.R, configured.G, configured.B), accepted }, paints);
            Assert.Equal(accepted, line.Color);
            Assert.Equal(4, line.Thickness);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("1.0")]
    [InlineData("1e1")]
    [InlineData("999999999999999")]
    [InlineData("")]
    public void GeneralStrokeOpacity_InvalidEnterCannotCommitPin(string text)
    {
        using var line = new HorizontalLineObject(default) { Color = Colors.Blue };
        var coordinator = new Moq.Mock<IDrawingEditCoordinator>();
        coordinator.Setup(c => c.BeginEdit(DrawingOperationKind.SettingsApply))
            .Returns(DrawingBeginResult.Succeeded(DrawingEditToken.NewToken()));
        int saves = 0;
        var dialog = new DrawingSettingsDialog(line, CreateRegistry(), _ => saves++, coordinator.Object);
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            dialog.FindControl<CheckBox>("PinToChartCheck")!.IsChecked = true;
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            var editor = spin.GetVisualDescendants().OfType<TextBox>().Single();
            editor.Focus();
            editor.Text = text;
            editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            ClickSetting(dialog, "ApplyButton");
            ClickSetting(dialog, "OkButton");
            Assert.True(dialog.IsVisible);
            Assert.Equal(text, spin.Text);
            Assert.False(line.IsPinnedToChart);
            Assert.Equal(Colors.Blue, line.Color);
            Assert.Equal(0, saves);
            coordinator.Verify(c => c.Commit(Moq.It.IsAny<DrawingEditToken>()), Moq.Times.Never);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_ReopenAndHighlighterRetainTheirOwnModes()
    {
        using var line = new HorizontalLineObject(default) { Color = Colors.Blue };
        var dialog = new DrawingSettingsDialog(line, CreateRegistry());
        dialog.Show();
        dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value = 30;
        ClickSetting(dialog, "OkButton");
        var reopened = new DrawingSettingsDialog(line, CreateRegistry());
        try
        {
            Assert.Equal(30m, reopened.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value);
            Assert.Equal(76, line.Color.A);
        }
        finally { reopened.Close(); }

        using var highlighter = new HighlighterObject();
        var generic = new DrawingSettingsDialog(highlighter, CreateRegistry());
        try
        {
            Assert.True(generic.FindControl<TextBlock>("GenericOpacityLabel")!.IsVisible);
            var spin = generic.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            spin.Value = 1;
            ClickSetting(generic, "ApplyButton");
            Assert.Equal(20, highlighter.Alpha);
            spin.Value = 100;
            ClickSetting(generic, "ApplyButton");
            Assert.Equal(200, highlighter.Alpha);
        }
        finally { generic.Close(); }
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_CaptureFailuresReleaseHistoryAndSession()
    {
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var session = new DrawingDocumentSession(key);
        var manager = new ChartObjectManager();
        var layers = new Moq.Mock<IDrawingLayerService>();
        layers.SetupSequence(s => s.GetAllLayers())
            .Throws(new InvalidOperationException("Before capture failed"))
            .Returns(Array.Empty<DrawingLayerRecord>())
            .Throws(new InvalidOperationException("After capture failed"));
        using var coordinator = new DrawingEditCoordinator(manager, new DrawingHistoryService(key), session, layers.Object);
        Assert.Throws<InvalidOperationException>(() => coordinator.BeginEdit(DrawingOperationKind.SettingsApply));
        Assert.True(session.TryAcquireEdit(out var first));
        session.ReleaseEdit(first);
        var begin = coordinator.BeginEdit(DrawingOperationKind.SettingsApply);
        Assert.True(begin.IsSuccess);
        Assert.Throws<InvalidOperationException>(() => coordinator.Commit(begin.Token));
        Assert.False(coordinator.IsEditing);
        Assert.True(session.TryAcquireEdit(out var second));
        session.ReleaseEdit(second);
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_FixedConnectorAndRollbackRepaint()
    {
        using var bitmap = new SKBitmap(120, 80);
        using var canvas = new SKCanvas(bitmap);
        // Center the one-pixel Reset stroke on the sampled pixel, avoiding half coverage.
        canvas.Translate(0, 0.5f);
        var transform = new PixelCoordinateTransform();
        var start = PixelCoordinateTransform.Chart(10, 40);
        using var target = new TargetPriceProjectionObject { Color = Colors.Blue, Thickness = 4 };
        target.Points.Add(start);
        target.Points.Add(PixelCoordinateTransform.Chart(100, 40));
        using var line = new HorizontalLineObject(start) { Color = Colors.Blue, Thickness = 4 };
        foreach (var drawing in new IChartObject[] { target, line })
        {
            byte Sample()
            {
                canvas.Clear(SKColors.Transparent);
                drawing.Render(canvas, transform);
                return bitmap.GetPixel(50, 40).Alpha;
            }

            var dialog = new DrawingSettingsDialog(drawing, CreateRegistry());
            try
            {
                dialog.Show();
                dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value = 0;
                ClickSetting(dialog, "ApplyButton");
                Assert.Equal(drawing == target ? 160 : 0, Sample());
                ClickSetting(dialog, "ResetButton");
                Assert.Equal(drawing == target ? 160 : 255, Sample());
                ClickSetting(dialog, "CancelButton");
                Assert.Equal(drawing == target ? 160 : 0, Sample());
            }
            finally { dialog.Close(); }
        }
    }

    [AvaloniaTheory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public void BorderAudit_RefreshRetiresTargetBeforeBinding(int refreshAt, bool replace)
    {
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var session = new DrawingDocumentSession(key);
        var manager = new ChartObjectManager();
        var original = new HorizontalLineObject(default) { Color = Colors.Blue };
        var id = original.Id;
        var persistent = Guid.NewGuid();
        session.RegisterIdMapping(id, persistent);
        manager.AddObject(original);
        int starts = 0;
        using var coordinator = new DrawingEditCoordinator(manager, new DrawingHistoryService(key), session, beforeMutation: () =>
        {
            if (++starts != refreshAt) return;
            manager.Clear();
            if (!replace) return;
            var live = new HorizontalLineObject(default) { Color = Colors.Green };
            session.RegisterIdMapping(live.Id, persistent);
            manager.AddObject(live);
        });
        IChartObject? saved = null;
        var dialog = new DrawingSettingsDialog(original, CreateRegistry(), obj => saved = manager.GetObject(obj.Id), coordinator);
        try
        {
            if (refreshAt == 2)
            {
                dialog.Show();
                dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value = 50;
                ClickSetting(dialog, "ApplyButton");
            }
            Assert.False(coordinator.IsEditing);
            Assert.True(dialog.RetryAfterRestore);
            Assert.Equal(refreshAt - 1, coordinator.UndoCount);
            if (refreshAt == 2) Assert.Same(original, saved);
            else Assert.Null(saved);
            var resolved = DialogService.ResolveRestoredDrawing(original, id, coordinator, manager.GetObject);
            if (replace) Assert.Equal(Colors.Green, resolved!.Color);
            else Assert.Null(resolved);
            Assert.True(session.TryAcquireEdit(out var owner));
            session.ReleaseEdit(owner);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void BorderAudit_OneCapturePerBoundaryAndObserverIsolation(bool throwingObservers)
    {
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var session = new DrawingDocumentSession(key);
        var manager = new ChartObjectManager();
        var line = new HorizontalLineObject(default) { Color = Colors.Blue };
        manager.AddObject(line);
        var layers = new Moq.Mock<IDrawingLayerService>();
        int captures = 0, saved = 0;
        layers.Setup(l => l.GetAllLayers()).Returns(() => ++captures > 2
            ? throw new InvalidOperationException("Unexpected third capture") : Array.Empty<DrawingLayerRecord>());
        using var history = new DrawingHistoryService(key);
        using var coordinator = new DrawingEditCoordinator(manager, history, session, layers.Object);
        if (throwingObservers)
        {
            history.HistoryChanged += (_, _) => throw new InvalidOperationException("History observer");
            session.DocumentChanged += (_, _) => throw new InvalidOperationException("Document observer");
            coordinator.CommitSucceeded += (_, _) => throw new InvalidOperationException("Save observer");
        }
        DrawingBeginResult? reentrant = null;
        session.DocumentChanged += (_, _) => reentrant = coordinator.BeginEdit(DrawingOperationKind.SettingsApply);
        coordinator.CommitSucceeded += (_, _) => saved++;
        var begin = coordinator.BeginEdit(DrawingOperationKind.SettingsApply);
        Assert.True(begin.IsSuccess);
        line.Color = Colors.Red;
        Assert.True(coordinator.Commit(begin.Token).IsSuccess);
        Assert.Equal(DrawingCommandStatus.Busy, reentrant?.Status);
        Assert.Equal(2, captures);
        Assert.Equal(1, saved);
        Assert.Equal(1, coordinator.UndoCount);
        Assert.Equal(0, coordinator.RedoCount);
        Assert.False(coordinator.IsEditing);
        using var restored = DrawingDocumentCodec.Materialize(session.CurrentDocument!.Value);
        Assert.Equal(Colors.Red, Assert.Single(restored.Objects[ChartDrawingContextType.Standard]).Color);
        Assert.True(session.TryAcquireEdit(out var owner));
        session.ReleaseEdit(owner);
    }

    [AvaloniaFact]
    public void BorderAudit_RejectionRestoresAllColorOwners()
    {
        using var info = new InformationObject { Color = Colors.Blue, BorderOpacity = 60 };
        using var highlighter = new HighlighterObject { Color = Colors.Blue, Alpha = 80 };
        using var arrow = new ArrowObject(default, default) { Color = Colors.Blue };
        foreach (var drawing in new IChartObject[] { info, highlighter, arrow })
        {
            var coordinator = new Moq.Mock<IDrawingEditCoordinator>();
            coordinator.Setup(c => c.BeginEdit(DrawingOperationKind.SettingsApply))
                .Returns(() => DrawingBeginResult.Succeeded(DrawingEditToken.NewToken()));
            coordinator.SetupSequence(c => c.Commit(Moq.It.IsAny<DrawingEditToken>()))
                .Returns(DrawingCommandResult.Fail(DrawingCommandStatus.InvalidArgument, "Rejected"))
                .Returns(DrawingCommandResult.Success());
            var dialog = new DrawingSettingsDialog(drawing, CreateRegistry(), null, coordinator.Object);
            try
            {
                dialog.Show();
                var picker = dialog.FindControl<ColorPicker>("ColorPickerControl")!;
                var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
                var before = spin.Value;
                picker.Color = Colors.Red;
                spin.Value = 10;
                ClickSetting(dialog, "ApplyButton");
                Assert.Equal(Colors.Blue, drawing.Color);
                Assert.Equal(Colors.Blue, picker.Color);
                Assert.Equal(before, spin.Value);
                if (drawing == highlighter) Assert.Equal(80, highlighter.Alpha);
                if (drawing == info) Assert.Equal(60, info.BorderOpacity);
                ClickSetting(dialog, "ApplyButton");
                Assert.Equal(Colors.Blue.B, drawing.Color.B);
                Assert.Equal(0, drawing.Color.R);
                // The existing generic conversion re-applies 31% as 79 after a successful submit.
                if (drawing == highlighter) Assert.Equal(79, highlighter.Alpha);
                if (drawing == info) Assert.Equal(60, info.BorderOpacity);
            }
            finally { dialog.Close(); }
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void BorderAudit_ResetLeavesPaletteUntouched(bool cancel)
    {
        var previous = DrawingThemeContext.DefaultSkColor;
        var picked = new SKColor(19, 34, 76, 82);
        using var line = new HorizontalLineObject(default) { Color = Colors.Blue };
        var dialog = new DrawingSettingsDialog(line, CreateRegistry());
        try
        {
            DrawingThemeContext.SetDefaultColor(picked);
            dialog.Show();
            ClickSetting(dialog, "ResetButton");
            var configured = DrawingThemeContext.GetConfiguredDrawingColor();
            Assert.Equal(Color.FromRgb(configured.R, configured.G, configured.B), line.Color);
            Assert.Equal(picked, DrawingThemeContext.DefaultSkColor);
            foreach (byte alpha in new byte[] { 0, 128, 255 })
            {
                dialog.PreviewReset(Color.FromArgb(alpha, 13, 14, 15));
                Assert.Equal(Color.FromRgb(13, 14, 15), line.Color);
                Assert.Equal(100m, dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value);
            }
            if (cancel) ClickSetting(dialog, "CancelButton");
            else dialog.Close();
            using var next = new HorizontalLineObject(default);
            Assert.Equal(Color.FromArgb(82, 19, 34, 76), next.Color);
            Assert.Equal(Colors.Blue, line.Color);
        }
        finally
        {
            dialog.Close();
            DrawingThemeContext.SetDefaultColor(previous);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void BorderAudit_RestoreExceptionReleasesOnlyOwnedToken(bool cancel)
    {
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var session = new DrawingDocumentSession(key);
        var manager = new ChartObjectManager();
        var line = new HorizontalLineObject(default) { Color = Colors.Blue };
        manager.AddObject(line);
        using var coordinator = new DrawingEditCoordinator(manager, new DrawingHistoryService(key, maxByteBudget: 1),
            session, candlesProvider: () => throw new InvalidOperationException("Restore failed"));
        var begin = coordinator.BeginEdit(DrawingOperationKind.SettingsApply);
        Assert.True(begin.IsSuccess);
        Assert.Equal(DrawingCommandStatus.InvalidArgument, coordinator.Commit(DrawingEditToken.NewToken()).Status);
        Assert.False(session.TryAcquireEdit(out _));
        line.Color = Colors.Red;
        Assert.Throws<InvalidOperationException>(() => cancel ? coordinator.Cancel(begin.Token) : coordinator.Commit(begin.Token));
        Assert.False(coordinator.IsEditing);
        Assert.Equal(0, coordinator.UndoCount);
        Assert.Equal(0, coordinator.RedoCount);
        Assert.True(session.TryAcquireEdit(out var next));
        session.ReleaseEdit(next);
    }

    [AvaloniaFact]
    public void BorderAudit_PanelAndUnregisteredToolCanOptOut()
    {
        using var line = new HorizontalLineObject(default) { Color = Colors.Red };
        var definition = new Moq.Mock<IDrawingSettingsPanelDefinition>();
        definition.Setup(p => p.CanHandle(line)).Returns(true);
        definition.SetupGet(p => p.SupportsStrokeColor).Returns(true);
        definition.SetupGet(p => p.SupportsStrokeOpacity).Returns(false);
        var registry = new DrawingSettingsPanelRegistry();
        registry.Register(definition.Object);
        var dialog = new DrawingSettingsDialog(line, registry);
        var fallback = new DrawingSettingsDialog(new GhostFeedObject(default, default));
        try
        {
            Assert.True(dialog.FindControl<StackPanel>("GenericColorPanel")!.IsVisible);
            Assert.False(dialog.FindControl<StackPanel>("GenericOpacityPanel")!.IsVisible);
            Assert.False(fallback.FindControl<StackPanel>("GenericOpacityPanel")!.IsVisible);
            dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value = 0;
            ClickSetting(dialog, "ApplyButton");
            Assert.Equal(Colors.Red, line.Color);
        }
        finally
        {
            dialog.Close();
            fallback.Close();
        }
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_PreservesRawAlphaAndRoundsEveryPercent()
    {
        using var line = new HorizontalLineObject(default);
        for (int a = 0; a <= byte.MaxValue; a++)
        {
            var original = Color.FromArgb((byte)a, 12, 34, 56);
            line.Color = original;
            var dialog = new DrawingSettingsDialog(line, CreateRegistry());
            try
            {
                var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
                Assert.Equal(Math.Round(a * 100m / 255m), spin.Value);
                ClickSetting(dialog, "ApplyButton");
                Assert.Equal(original, line.Color);
                dialog.FindControl<ColorPicker>("ColorPickerControl")!.Color = Colors.Red;
                ClickSetting(dialog, "OkButton");
                Assert.Equal(Color.FromArgb((byte)a, 255, 0, 0), line.Color);
            }
            finally { dialog.Close(); }
        }

        var edit = new DrawingSettingsDialog(line, CreateRegistry());
        try
        {
            edit.Show();
            var spin = edit.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            for (int p = 0; p <= 100; p++)
            {
                spin.Value = p;
                ClickSetting(edit, "ApplyButton");
                Assert.Equal((byte)Math.Round(255m * p / 100m), line.Color.A);
                Assert.Equal(p, spin.Value);
            }
            spin.Value = 50;
            ClickSetting(edit, "ApplyButton");
            ClickSetting(edit, "ResetButton");
            Assert.Equal(255, line.Color.A);
            ClickSetting(edit, "CancelButton");
            Assert.Equal(128, line.Color.A);
        }
        finally { edit.Close(); }
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_CommitFailureRetriesFromLastAcceptedColor()
    {
        using var line = new HorizontalLineObject(default) { Color = Colors.Blue };
        var coordinator = new Moq.Mock<IDrawingEditCoordinator>();
        coordinator.Setup(c => c.BeginEdit(DrawingOperationKind.SettingsApply))
            .Returns(() => DrawingBeginResult.Succeeded(DrawingEditToken.NewToken()));
        coordinator.SetupSequence(c => c.Commit(Moq.It.IsAny<DrawingEditToken>()))
            .Returns(DrawingCommandResult.Fail(DrawingCommandStatus.InvalidArgument, "Rejected"))
            .Returns(DrawingCommandResult.Success());
        var dialog = new DrawingSettingsDialog(line, CreateRegistry(), null, coordinator.Object);
        try
        {
            dialog.Show();
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            spin.Value = 10;
            ClickSetting(dialog, "ApplyButton");
            Assert.Equal(Colors.Blue, line.Color);
            Assert.Equal(100m, spin.Value);
            spin.Value = 30;
            ClickSetting(dialog, "ApplyButton");
            Assert.Equal(76, line.Color.A);
            ClickSetting(dialog, "ResetButton");
            dialog.Close();
            Assert.Equal(Color.FromArgb(76, 0, 0, 255), line.Color);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_CommitCanBeUndoneAndRedone()
    {
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var manager = new ChartObjectManager();
        using var coordinator = new DrawingEditCoordinator(manager, new DrawingHistoryService(key), new DrawingDocumentSession(key));
        var line = new HorizontalLineObject(new ChartPoint(DateTime.UnixEpoch, 10m)) { Color = Colors.Black };
        manager.AddObject(line);
        var dialog = new DrawingSettingsDialog(line, CreateRegistry(), null, coordinator);
        try
        {
            dialog.Show();
            dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!.Value = 0;
            ClickSetting(dialog, "OkButton");
            Assert.Equal(0u, line.Color.ToUInt32());
            Assert.True(coordinator.Undo().IsSuccess);
            Assert.Equal(Colors.Black, Assert.Single(manager.Objects).Color);
            Assert.True(coordinator.Redo().IsSuccess);
            Assert.Equal(0u, Assert.Single(manager.Objects).Color.ToUInt32());
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_RepaintsLinesAndCalloutLeaderOnApply()
    {
        using var bitmap = new SKBitmap(320, 120);
        using var canvas = new SKCanvas(bitmap);
        var transform = new PixelCoordinateTransform();
        var anchor = PixelCoordinateTransform.Chart(10, 60);
        using var horizontal = new HorizontalLineObject(anchor);
        using var cross = new CrossLineObject(anchor);
        using var callout = new CalloutObject(anchor, PixelCoordinateTransform.Chart(240, 60));
        foreach (var drawing in new IChartObject[] { horizontal, cross, callout })
        {
            drawing.Color = Colors.Red;
            drawing.Thickness = 4;
            var dialog = new DrawingSettingsDialog(drawing, CreateRegistry());
            try
            {
                dialog.Show();
                var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
                foreach (var (percent, alpha) in new[] { (0, 0), (50, 128), (100, 255) })
                {
                    spin.Value = percent;
                    ClickSetting(dialog, "ApplyButton");
                    canvas.Clear(SKColors.Transparent);
                    drawing.Render(canvas, transform);
                    Assert.Equal(alpha, bitmap.GetPixel(40, 60).Alpha);
                }
            }
            finally { dialog.Close(); }
        }
    }

    [AvaloniaTheory]
    [InlineData(1, "0", 0)]
    [InlineData(254, "100", 255)]
    public void GeneralStrokeOpacity_PastingDisplayedValueIsAnEdit(int alpha, string text, int expected)
    {
        using var line = new CrossLineObject(default) { Color = Color.FromArgb((byte)alpha, 12, 34, 56) };
        var dialog = new DrawingSettingsDialog(line, CreateRegistry());
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            var editor = spin.GetVisualDescendants().OfType<TextBox>().Single();
            editor.Focus();
            editor.SelectAll();
            editor.RaiseEvent(new RoutedEventArgs(TextBox.PastingFromClipboardEvent));
            editor.SelectedText = text;
            ClickSetting(dialog, "OkButton");
            Assert.Equal(Color.FromArgb((byte)expected, 12, 34, 56), line.Color);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void GeneralStrokeOpacity_InvalidBlurAndExplicitZeroAreDistinct()
    {
        using var line = new CrossLineObject(default) { Color = Color.FromArgb(1, 0, 0, 0) };
        var dialog = new DrawingSettingsDialog(line, CreateRegistry());
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            var editor = spin.GetVisualDescendants().OfType<TextBox>().Single();
            foreach (var text in new[] { "101", "-1", "1.0", "1e1", "999999999999999", "" })
            {
                editor.Focus();
                editor.RaiseEvent(new RoutedEventArgs(TextBox.PastingFromClipboardEvent));
                editor.Text = text;
                dialog.FindControl<Button>("ApplyButton")!.Focus();
                ClickSetting(dialog, "OkButton");
                Assert.True(dialog.IsVisible);
                Assert.Equal(text, editor.Text);
                Assert.Equal(1, line.Color.A);
            }
            editor.Focus();
            editor.SelectAll();
            editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "0" });
            ClickSetting(dialog, "OkButton");
            Assert.False(dialog.IsVisible);
            Assert.Equal(0u, line.Color.ToUInt32());
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void InformationOpacity_OtherToolsKeepGenericAlpha()
    {
        var arrow = new ArrowObject(default, default) { Color = Colors.Red };
        var dialog = new DrawingSettingsDialog(arrow, CreateRegistry());
        try
        {
            dialog.Show();
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            Assert.True(dialog.FindControl<TextBlock>("GenericOpacityLabel")!.IsVisible);
            Assert.False(dialog.FindControl<TextBlock>("InformationOpacityLabel")!.IsVisible);
            Assert.Equal(1m, spin.Minimum);
            spin.Value = 40;
            ClickSetting(dialog, "OkButton");
            Assert.Equal(Color.FromArgb(102, 255, 0, 0), arrow.Color);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void InformationOpacity_BlurCannotCommitAnInvalidEntry()
    {
        using var info = new InformationObject { Color = Colors.Blue };
        var dialog = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            var editor = spin.GetVisualDescendants().OfType<TextBox>().Single();
            editor.Focus();
            editor.Text = "101";
            dialog.FindControl<Button>("ApplyButton")!.Focus();
            ClickSetting(dialog, "OkButton");
            Assert.True(dialog.IsVisible);
            editor.Focus();
            editor.SelectAll();
            editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "25" });
            ClickSetting(dialog, "OkButton");
            Assert.False(dialog.IsVisible);
            Assert.Equal(25, info.BorderOpacity);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void InformationOpacity_BlackDoesNotCollideWithUnsetArgb()
    {
        using var info = new InformationObject { Color = Color.FromArgb(0, 12, 23, 34), BorderOpacity = 75 };
        var dialog = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialog.Show();
            dialog.FindControl<ColorPicker>("ColorPickerControl")!.Color = Colors.Black;
            ClickSetting(dialog, "OkButton");
            using var restored = InformationObject.FromHudSettings(info.ToHudSettings());
            Assert.Equal(Colors.Black, restored.Color);
            Assert.Equal(0, restored.BorderOpacity);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void InformationOpacity_InvalidTextDoesNotCommit()
    {
        using var info = new InformationObject { Color = Colors.Blue };
        var dialog = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialog.Show();
            var spin = dialog.FindControl<NumericUpDown>("GenericOpacitySpin")!;
            dialog.FindControl<ColorPicker>("ColorPickerControl")!.Color = Colors.Red;
            foreach (var text in new[] { "", "-1", "101", "1.5", "invalid" })
            {
                spin.Text = text;
                ClickSetting(dialog, "OkButton");
                Assert.True(dialog.IsVisible);
                Assert.Equal(Colors.Blue, info.Color);
            }
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void SettingsDialog_InformationPanel_HasNoAutoColorButtons_AndCancelPreservesDefaultFillColor()
    {
        using var info = new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject();
        Assert.False(info.HasCustomFillColor);
        Assert.False(info.HasCustomFontColor);

        var dialog = new DrawingSettingsDialog(info, CreateRegistry());
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.Null(dialog.FindControl<Button>("InformationFillColorResetButton"));
            Assert.Null(dialog.FindControl<Button>("InformationFontColorResetButton"));

            var cancelBtn = dialog.FindControl<Button>("CancelButton");
            cancelBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(info.HasCustomFillColor);
            Assert.False(info.HasCustomFontColor);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_MainVisibleStart_Visibility_Eligibility_Localization_And_Lifecycle()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var candles = Enumerable.Range(0, 40)
            .Select(i => new CoreCandleData(start.AddDays(i), 100m + i, 102m + i, 99m + i, 101m + i, 1000))
            .ToArray();
        var transform = new LinearCoordinateTransform(candles[5].Timestamp, candles[35].Timestamp, 80m, 160m, 800, 600);
        var layerService = new StockAnalyzer.Avalonia.Services.Drawing.DrawingLayerService();
        var defaultLayer = layerService.EnsureDefaultLayer(StockAnalyzer.Core.Models.Drawing.PanelKey.Main);

        // 1. Only the 5 target tools show MainVisibleStartPanel; non-target MarketAnchors & viewport shapes hide it!
        foreach (IChartObject unsupported in new IChartObject[]
        {
            new FreehandObject(),
            new RectangleObject(new ChartPoint(candles[1].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 105m)),
            new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject(),
            new TrendLineObject(new ChartPoint(candles[1].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 105m)),
            new ElliottWaveObject(),
            new BarPatternObject(new ChartPoint(candles[1].Timestamp, 100m)),
            new LongShortPositionObject()
        })
        {
            var d = new DrawingSettingsDialog(unsupported, CreateRegistry(), null, null, candles, _ => transform, layerService);
            try
            {
                d.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.False(d.FindControl<StackPanel>("MainVisibleStartPanel")!.IsVisible);
            }
            finally
            {
                d.Close();
                (unsupported as IDisposable)?.Dispose();
            }
        }

        // Frame 3 show EndTargetPanel; 1-Point 2 hide EndTargetPanel (while all 5 show MainVisibleStartPanel & OffsetSpin)
        foreach (IChartObject frameTool in new IChartObject[]
        {
            new FixedRangeVolumeProfileObject(new ChartPoint(candles[1].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 105m)),
            new TimeAtPriceObject(new ChartPoint(candles[1].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 105m)),
            new DistributionRangeObject(new ChartPoint(candles[1].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 105m))
        })
        {
            var d = new DrawingSettingsDialog(frameTool, CreateRegistry(), null, null, candles, _ => transform, layerService);
            try
            {
                d.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(d.FindControl<StackPanel>("MainVisibleStartPanel")!.IsVisible);
                Assert.True(d.FindControl<Grid>("MainVisibleStartOffsetPanel")!.IsVisible);
                Assert.True(d.FindControl<Grid>("MainVisibleStartEndTargetPanel")!.IsVisible);
            }
            finally
            {
                d.Close();
                (frameTool as IDisposable)?.Dispose();
            }
        }

        foreach (IChartObject onePtTool in new IChartObject[]
        {
            new AnchoredVwapObject(new ChartPoint(candles[5].Timestamp, 100m)),
            new StockAnalyzer.Avalonia.Drawing.Objects.GeometricPatternObject(new ChartPoint(candles[5].Timestamp, 100m))
        })
        {
            var d = new DrawingSettingsDialog(onePtTool, CreateRegistry(), null, null, candles, _ => transform, layerService);
            try
            {
                d.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(d.FindControl<StackPanel>("MainVisibleStartPanel")!.IsVisible);
                Assert.True(d.FindControl<Grid>("MainVisibleStartOffsetPanel")!.IsVisible);
                Assert.False(d.FindControl<Grid>("MainVisibleStartEndTargetPanel")!.IsVisible);
            }
            finally
            {
                d.Close();
                (onePtTool as IDisposable)?.Dispose();
            }
        }

        // Frame tool EndTarget & BarOffset Cancel rollback + Apply persistence
        using var distForOptions = new DistributionRangeObject(new ChartPoint(candles[5].Timestamp, 100m), new ChartPoint(candles[20].Timestamp, 120m));
        var dDistCancel = new DrawingSettingsDialog(distForOptions, CreateRegistry(), null, null, candles, _ => transform, layerService);
        try
        {
            dDistCancel.Show();
            Dispatcher.UIThread.RunJobs();
            dDistCancel.FindControl<CheckBox>("MainVisibleStartCheck")!.IsChecked = true;
            dDistCancel.FindControl<NumericUpDown>("MainVisibleStartOffsetSpin")!.Value = -15m;
            dDistCancel.FindControl<ComboBox>("MainVisibleStartEndTargetCombo")!.SelectedIndex = 1;
            ClickSetting(dDistCancel, "CancelButton");
            Assert.False(distForOptions.TrackMainVisibleStart);
            Assert.Equal(0, distForOptions.MainVisibleStartBarOffset);
            Assert.Equal(StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.StartBoundary, distForOptions.MainVisibleStartEndTarget);
        }
        finally { dDistCancel.Close(); }

        var dDistOk = new DrawingSettingsDialog(distForOptions, CreateRegistry(), null, null, candles, _ => transform, layerService);
        try
        {
            dDistOk.Show();
            Dispatcher.UIThread.RunJobs();
            dDistOk.FindControl<CheckBox>("MainVisibleStartCheck")!.IsChecked = true;
            dDistOk.FindControl<NumericUpDown>("MainVisibleStartOffsetSpin")!.Value = -15m;
            dDistOk.FindControl<ComboBox>("MainVisibleStartEndTargetCombo")!.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            var helpTip = dDistOk.FindControl<StockAnalyzer.Avalonia.Views.Controls.HelpTip>("MainVisibleStartHelpTip")!;
            Assert.True(helpTip.IsVisible);
            Assert.Contains("s - 15", helpTip.Text);
            ClickSetting(dDistOk, "OkButton");
            Assert.True(distForOptions.TrackMainVisibleStart);
            Assert.Equal(-15, distForOptions.MainVisibleStartBarOffset);
            Assert.Equal(StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary, distForOptions.MainVisibleStartEndTarget);
        }
        finally { dDistOk.Close(); }

        // Live UI validation updates MainVisibleStartReasonText before clicking Apply when offset resolves empty vs eligible
        var liveDialog = new DrawingSettingsDialog(distForOptions, CreateRegistry(), null, null, candles, _ => transform, layerService);
        try
        {
            liveDialog.Show();
            Dispatcher.UIThread.RunJobs();
            var reasonLive = liveDialog.FindControl<TextBlock>("MainVisibleStartReasonText")!;
            liveDialog.FindControl<NumericUpDown>("MainVisibleStartOffsetSpin")!.Value = 25m; // pushes s + 25 > t_right(20)
            Dispatcher.UIThread.RunJobs();
            Assert.True(reasonLive.IsVisible);
            liveDialog.FindControl<NumericUpDown>("MainVisibleStartOffsetSpin")!.Value = 0m;
            Dispatcher.UIThread.RunJobs();
            Assert.False(reasonLive.IsVisible);
        }
        finally { liveDialog.Close(); }

        // Tracked (0, 1) FixedRangeVolumeProfile RangeBars edit snaps Points[1] before commit (F10 parity) & ProfileData stays cleared on canonical
        using var frvpTrackedSnap = new FixedRangeVolumeProfileObject(new ChartPoint(candles[10].Timestamp, 95m), new ChartPoint(candles[14].Timestamp, 110m))
        {
            LockRange = true,
            RangeBars = 5,
            TrackMainVisibleStart = true
        };
        var dFrvpSnap = new DrawingSettingsDialog(frvpTrackedSnap, CreateRegistry(), null, null, candles, _ => transform, layerService);
        try
        {
            dFrvpSnap.Show();
            Dispatcher.UIThread.RunJobs();
            dFrvpSnap.FindControl<NumericUpDown>("VpRangeBarsSpin")!.Value = 12m;
            ClickSetting(dFrvpSnap, "OkButton");
            Assert.Equal(12, frvpTrackedSnap.RangeBars);
            Assert.Equal(candles[21].Timestamp, frvpTrackedSnap.Points[1].Time); // bar 10..21 = 12 bars inclusive!
            Assert.Empty(frvpTrackedSnap.ProfileData);
        }
        finally { dFrvpSnap.Close(); }

        // 2. Supported tool: composable (Pin=ON, Track=ON) Apply & OK succeed cleanly with mode summary & Cancel rollback
        using var vwap = new AnchoredVwapObject(new ChartPoint(candles[10].Timestamp, 102m));
        layerService.AddObjectToLayer(vwap.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main, defaultLayer.LayerId);

        var dCancel = new DrawingSettingsDialog(vwap, CreateRegistry(), null, null, candles, _ => transform, layerService);
        try
        {
            dCancel.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(dCancel.FindControl<StackPanel>("MainVisibleStartPanel")!.IsVisible);
            var check = dCancel.FindControl<CheckBox>("MainVisibleStartCheck")!;
            Assert.True(check.IsEnabled);
            check.IsChecked = true;
            ClickSetting(dCancel, "CancelButton");
            Assert.False(vwap.TrackMainVisibleStart);
        }
        finally { dCancel.Close(); }

        var dApply = new DrawingSettingsDialog(vwap, CreateRegistry(), null, null, candles, _ => transform, layerService);
        try
        {
            dApply.Show();
            Dispatcher.UIThread.RunJobs();
            var pinCheck = dApply.FindControl<CheckBox>("PinToChartCheck")!;
            var mainCheck = dApply.FindControl<CheckBox>("MainVisibleStartCheck")!;
            var reason = dApply.FindControl<TextBlock>("MainVisibleStartReasonText")!;
            var helpTip = dApply.FindControl<StockAnalyzer.Avalonia.Views.Controls.HelpTip>("MainVisibleStartHelpTip")!;

            // Composable (Pin=ON, Track=ON) is valid without conflict!
            pinCheck.IsChecked = true;
            mainCheck.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(reason.IsVisible);
            Assert.True(helpTip.IsVisible);
            Assert.False(string.IsNullOrWhiteSpace(helpTip.Text));
            ((global::Avalonia.Automation.Provider.IInvokeProvider)global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(helpTip.TriggerButton)).Invoke();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Assert.True(helpTip.IsFlyoutOpen);
            ClickSetting(dApply, "ApplyButton");
            Assert.True(vwap.TrackMainVisibleStart);
            Assert.True(vwap.IsPinnedToChart);
            Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, vwap.Points[0].Time.Date);

            // Uncheck Pin, keep MainVisibleStart -> converts back to market domain & stays tracked
            pinCheck.IsChecked = false;
            mainCheck.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(helpTip.IsVisible);
            ClickSetting(dApply, "ApplyButton");
            Assert.True(vwap.TrackMainVisibleStart);
            Assert.False(vwap.IsPinnedToChart);
            Assert.InRange(vwap.Points[0].Time, candles[9].Timestamp, candles[11].Timestamp);

            // Composable (Track=ON -> Pin=ON -> OK) closes window without sticking!
            pinCheck.IsChecked = true;
            ClickSetting(dApply, "OkButton");
            Assert.True(vwap.TrackMainVisibleStart);
            Assert.True(vwap.IsPinnedToChart);
            Assert.False(dApply.IsVisible);
        }
        finally { dApply.Close(); }

        // 3. Chart type exclusions (including Kagi) and localized reasons in both EN and JA
        var origLanguage = StockAnalyzer.Avalonia.Services.LocalizationManager.Instance.CurrentLanguage;
        try
        {
            foreach (var locale in new[] { "en", "ja" })
            {
                StockAnalyzer.Avalonia.Services.LocalizationManager.Instance.Initialize(locale);
                foreach (var badChart in new[]
                {
                    ChartType.Renko, ChartType.PointAndFigure, ChartType.ThreeLineBreak,
                    ChartType.Kagi, ChartType.ReverseWatch, ChartType.RelativePerformance
                })
                {
                    using var probe = new AnchoredVwapObject(new ChartPoint(candles[1].Timestamp, 101m));
                    var ctx = new DrawingViewportEligibilityContext(badChart, true, false, false);
                    var dBad = new DrawingSettingsDialog(probe, CreateRegistry(), null, null, candles, _ => transform, layerService, ctx);
                    try
                    {
                        dBad.Show();
                        Dispatcher.UIThread.RunJobs();
                        var mainCheck = dBad.FindControl<CheckBox>("MainVisibleStartCheck")!;
                        var reason = dBad.FindControl<TextBlock>("MainVisibleStartReasonText")!;
                        Assert.False(mainCheck.IsEnabled);
                        Assert.True(reason.IsVisible);
                        Assert.False(string.IsNullOrWhiteSpace(reason.Text));
                        Assert.DoesNotContain("[", reason.Text);
                    }
                    finally { dBad.Close(); }
                }

                // Imported (Pin=ON, Track=ON) on eligible chart: both enabled and no conflict reason shown
                using var bothObj = new AnchoredVwapObject(new ChartPoint(ScreenSpaceCoordinateTransform.NormalizedTimeBase, 0.5m))
                {
                    IsPinnedToChart = true,
                    TrackMainVisibleStart = true
                };
                var dBoth = new DrawingSettingsDialog(bothObj, CreateRegistry(), null, null, candles, _ => transform, layerService);
                try
                {
                    dBoth.Show();
                    Dispatcher.UIThread.RunJobs();
                    var mainCheck = dBoth.FindControl<CheckBox>("MainVisibleStartCheck")!;
                    var reason = dBoth.FindControl<TextBlock>("MainVisibleStartReasonText")!;
                    var helpTip = dBoth.FindControl<StockAnalyzer.Avalonia.Views.Controls.HelpTip>("MainVisibleStartHelpTip")!;
                    Assert.True(mainCheck.IsEnabled);
                    Assert.True(mainCheck.IsChecked == true);
                    Assert.False(reason.IsVisible);
                    Assert.True(helpTip.IsVisible);
                    Assert.DoesNotContain("[", helpTip.Text);
                }
                finally { dBoth.Close(); }
            }
        }
        finally
        {
            StockAnalyzer.Avalonia.Services.LocalizationManager.Instance.Initialize(origLanguage);
        }

        // 4. Preset prototype with TrackMainVisibleStart=true CAN place onto a screen-space layer on 1:1 Candlestick -> creates composable (1, 1)
        var presetService = new DrawingToolPresetService();
        var preset = Assert.IsType<AnchoredVwapObject>(presetService.GetOrCreatePresetObject(DrawingTool.AnchoredVWAP));
        var dPreset = new DrawingSettingsDialog(preset, CreateRegistry());
        try
        {
            dPreset.Show();
            Dispatcher.UIThread.RunJobs();
            dPreset.FindControl<CheckBox>("MainVisibleStartCheck")!.IsChecked = true;
            ClickSetting(dPreset, "OkButton");
            Assert.True(preset.TrackMainVisibleStart);

            var controller = new StockAnalyzer.Avalonia.Views.Chart.ChartInteractionController(
                new StockAnalyzer.Avalonia.Services.Drawing.MagnetSnapService(),
                new DialogService(),
                new StockAnalyzer.Avalonia.Services.Drawing.SmartGuideService(),
                presetService);
            var vm = new StockAnalyzer.Avalonia.ViewModels.ChartViewModel
            {
                Candles = candles,
                CurrentTool = DrawingTool.AnchoredVWAP
            };
            controller.RangeSnapCandlesProvider = () => vm.Candles;
            var screenLayer = vm.LayerService.CreateLayer(StockAnalyzer.Core.Models.Drawing.PanelKey.Main, "Screen", isScreenSpace: true).TargetId!.Value;
            vm.LayerService.SetActiveLayerId(StockAnalyzer.Core.Models.Drawing.PanelKey.Main, screenLayer);

            bool placedOnScreenLayer = controller.HandlePointerPressed(
                new global::Avalonia.Point(200, 300), new global::Avalonia.Point(200, 300), vm, transform, global::Avalonia.Input.KeyModifiers.None, 1);
            Assert.True(placedOnScreenLayer);
            var placed = Assert.Single(vm.ObjectManager.Objects);
            Assert.True(((IMainVisibleStartTrackable)placed).TrackMainVisibleStart);
        }
        finally
        {
            dPreset.Close();
            preset.Dispose();
        }
    }

    [AvaloniaFact]
    public void DistributionRangePanel_ReferenceLine_ExpanderCasing_AndMetricLayoutOrderAndRollback()
    {
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 1, 30, 0, 0, 0, DateTimeKind.Utc);
        using var dist = new DistributionRangeObject(new ChartPoint(t1, 100m), new ChartPoint(t2, 120m));

        var prevLang = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.Initialize("en");
            var dialogCancel = new DrawingSettingsDialog(dist, CreateRegistry());
            try
            {
                dialogCancel.Show();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                var expander = dialogCancel.FindControl<Expander>("DistAdvancedExpander")!;
                Assert.Equal("Advanced Statistics", expander.Header?.ToString());
                Assert.False(expander.IsExpanded);

                var refLineCombo = dialogCancel.FindControl<ComboBox>("DistReferenceLineModeCombo")!;
                Assert.Equal((int)DistributionReferenceLineMode.Zero, refLineCombo.SelectedIndex);
                refLineCombo.SelectedIndex = (int)DistributionReferenceLineMode.Mean;

                var list = dialogCancel.FindControl<ItemsControl>("DistMetricLayoutList")!;
                var rows = Assert.IsType<System.Collections.ObjectModel.ObservableCollection<MetricLayoutRowViewModel>>(list.ItemsSource);
                Assert.Equal(21, rows.Count);
                Assert.Equal(8, rows.Count(r => r.IsVisible));

                rows[0].IsVisible = false;
                Assert.True(MetricLayoutListHelper.MoveRow(rows, rows[2], rows[0], StockAnalyzer.Avalonia.ViewModels.Backtest.ConditionDropPlacement.Before));
                string movedKey = rows[0].Key;

                ClickSetting(dialogCancel, "CancelButton");
                Assert.Equal(DistributionReferenceLineMode.Zero, dist.ReferenceLineMode);
                Assert.Empty(dist.MetricLayout);

                // Re-open and commit
                var dialogOk = new DrawingSettingsDialog(dist, CreateRegistry());
                try
                {
                    dialogOk.Show();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();

                    var okRefCombo = dialogOk.FindControl<ComboBox>("DistReferenceLineModeCombo")!;
                    okRefCombo.SelectedIndex = (int)DistributionReferenceLineMode.Mean;
                    var okList = dialogOk.FindControl<ItemsControl>("DistMetricLayoutList")!;
                    var okRows = Assert.IsType<System.Collections.ObjectModel.ObservableCollection<MetricLayoutRowViewModel>>(okList.ItemsSource);
                    okRows[0].IsVisible = false;
                    Assert.True(MetricLayoutListHelper.MoveRow(okRows, okRows[2], okRows[0], StockAnalyzer.Avalonia.ViewModels.Backtest.ConditionDropPlacement.Before));
                    movedKey = okRows[0].Key;

                    ClickSetting(dialogOk, "OkButton");
                    Assert.Equal(DistributionReferenceLineMode.Mean, dist.ReferenceLineMode);
                    Assert.Equal(movedKey, dist.MetricLayout[0].Key);
                    Assert.False(dist.MetricLayout[1].IsVisible);
                }
                finally { dialogOk.Close(); }
            }
            finally { dialogCancel.Close(); }
        }
        finally { LocalizationManager.Instance.Initialize(prevLang); }
    }

    [AvaloniaFact]
    public void RegimeCardPanel_SyncStyleExpander_MetricVisibilityAndOrder_WithDataTabIndependence()
    {
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var candles = Enumerable.Range(0, 60)
            .Select(i => new CoreCandleData(t1.AddDays(i), 100m + i * 0.5m, 101m + i * 0.5m, 99m + i * 0.5m, 100m + i * 0.5m + (i % 3) * 0.2m, 1000L))
            .ToList();
        using var card = new StockAnalyzer.Avalonia.Drawing.Objects.RangeRegimeDiagnosticCardObject(
            new ChartPoint(candles[0].Timestamp, 100m),
            new ChartPoint(candles[^1].Timestamp, 120m));
        card.Recalculate(candles);

        var prevLang = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.Initialize("en");
            var dialog = new DrawingSettingsDialog(card, CreateRegistry());
            try
            {
                dialog.Show();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                var regimePanel = dialog.FindControl<StackPanel>("RegimeCardPanel")!;
                Assert.True(regimePanel.IsVisible);

                var expander = dialog.FindControl<Expander>("RegimeAdvancedExpander")!;
                Assert.Equal("Advanced Statistics", expander.Header?.ToString());
                Assert.False(expander.IsExpanded);

                var list = dialog.FindControl<ItemsControl>("RegimeMetricLayoutList")!;
                var rows = Assert.IsType<System.Collections.ObjectModel.ObservableCollection<MetricLayoutRowViewModel>>(list.ItemsSource);
                Assert.Equal(17, rows.Count);
                Assert.All(rows.Where(r => !r.IsExtended), r => Assert.True(r.IsAvailable));
                Assert.All(rows.Where(r => r.IsExtended), r => Assert.False(r.IsAvailable));

                rows[0].IsVisible = false;
                Assert.True(MetricLayoutListHelper.MoveRow(rows, rows[3], rows[0], StockAnalyzer.Avalonia.ViewModels.Backtest.ConditionDropPlacement.Before));
                string newFirstKey = rows[0].Key;

                ClickSetting(dialog, "OkButton");
                Assert.Equal(newFirstKey, card.MetricLayout[0].Key);
                Assert.False(card.MetricLayout[1].IsVisible);
                // Data-tab values still contain all 10 calculated metrics regardless of canvas toggles
                Assert.Equal(10, card.GetCalculatedValues(candles[^1].Timestamp).Count);
            }
            finally { dialog.Close(); }
        }
        finally { LocalizationManager.Instance.Initialize(prevLang); }
    }

    [AvaloniaFact]
    public void DistributionAndRegimePanels_UnclipMetricLists_SplitSidebar_UseHelpTips_AndCommitAppearanceColors()
    {
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 1, 30, 0, 0, 0, DateTimeKind.Utc);
        using var dist = new DistributionRangeObject(new ChartPoint(t1, 100m), new ChartPoint(t2, 120m));
        using var card = new StockAnalyzer.Avalonia.Drawing.Objects.RangeRegimeDiagnosticCardObject(
            new ChartPoint(t1, 100m),
            new ChartPoint(t2, 120m));

        static void VerifyHelpTip(Window win, string tipName)
        {
            var tip = win.FindControl<StockAnalyzer.Avalonia.Views.Controls.HelpTip>(tipName)!;
            Assert.False(string.IsNullOrWhiteSpace(tip.Text));
            Assert.False(tip.IsFlyoutOpen);
            ((global::Avalonia.Automation.Provider.IInvokeProvider)
                global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(tip.TriggerButton)).Invoke();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Assert.True(tip.IsFlyoutOpen);
            tip.TriggerButton.Flyout?.Hide();
            Dispatcher.UIThread.RunJobs();
        }

        var prevLang = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.Initialize("en");

            // 1. DistributionRange: sidebar sub-categories, HelpTips, unclipped 21 metrics, appearance colors + Cancel/OK/Reset
            var distDialog = new DrawingSettingsDialog(dist, CreateRegistry());
            try
            {
                distDialog.Show();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                var catList = distDialog.FindControl<ListBox>("CategoryListBox")!;
                Assert.Equal(4, catList.Items.Count);

                var subData = distDialog.FindControl<StackPanel>("DistSubPanel_DataAndBinning")!;
                var subPlot = distDialog.FindControl<StackPanel>("DistSubPanel_PlotAndColors")!;
                var subMetrics = distDialog.FindControl<StackPanel>("DistSubPanel_Metrics")!;

                catList.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                Assert.True(subData.IsVisible);
                Assert.False(subPlot.IsVisible);
                Assert.False(subMetrics.IsVisible);

                catList.SelectedIndex = 2;
                Dispatcher.UIThread.RunJobs();
                Assert.False(subData.IsVisible);
                Assert.True(subPlot.IsVisible);
                Assert.False(subMetrics.IsVisible);

                VerifyHelpTip(distDialog, "DistRefLineHelpTip");

                catList.SelectedIndex = 3;
                Dispatcher.UIThread.RunJobs();
                Assert.False(subData.IsVisible);
                Assert.False(subPlot.IsVisible);
                Assert.True(subMetrics.IsVisible);

                var distList = distDialog.FindControl<ItemsControl>("DistMetricLayoutList")!;
                Assert.True(double.IsPositiveInfinity(distList.MaxHeight));
                var rows = Assert.IsType<System.Collections.ObjectModel.ObservableCollection<MetricLayoutRowViewModel>>(distList.ItemsSource);
                Assert.Equal(21, rows.Count);
                Assert.Null(distDialog.FindControl<TextBlock>("DistExtendedMetricsHintText"));

                var distBgPicker = distDialog.FindControl<ColorPicker>("DistStatsBgColorPicker")!;
                Assert.False(distBgPicker.IsAlphaEnabled);
                Assert.False(distBgPicker.IsAlphaVisible);

                foreach (string tipName in new[] { "DistPlacementHelpTip", "DistStatsColorsHelpTip", "DistMetricsHelpTip" })
                {
                    VerifyHelpTip(distDialog, tipName);
                }

                var placementCombo = distDialog.FindControl<ComboBox>("DistStatsPlacementCombo")!;
                placementCombo.SelectedIndex = (int)StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideRightTop;
                var fontPicker = distDialog.FindControl<ColorPicker>("DistStatsFontColorPicker")!;
                fontPicker.Color = global::Avalonia.Media.Colors.Cyan;
                distBgPicker.Color = global::Avalonia.Media.Colors.Navy;
                Dispatcher.UIThread.RunJobs();

                ClickSetting(distDialog, "OkButton");
                Assert.Equal(StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideRightTop, dist.StatsPlacement);
                Assert.NotNull(dist.StatsFontColorArgb);
                Assert.NotNull(dist.StatsBackgroundColorArgb);
            }
            finally { distDialog.Close(); }

            // Re-open DistributionRange, reset both colors to Default, commit OK -> returns to null
            var distResetDialog = new DrawingSettingsDialog(dist, CreateRegistry());
            try
            {
                distResetDialog.Show();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                var resetFontBtn = distResetDialog.FindControl<Button>("DistResetStatsFontColorButton")!;
                var resetBgBtn = distResetDialog.FindControl<Button>("DistResetStatsBgColorButton")!;
                Assert.True(resetFontBtn.IsEnabled);
                Assert.True(resetBgBtn.IsEnabled);
                resetFontBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                resetBgBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                ClickSetting(distResetDialog, "OkButton");
                Assert.Null(dist.StatsFontColorArgb);
                Assert.Null(dist.StatsBackgroundColorArgb);
            }
            finally { distResetDialog.Close(); }

            // 2. RangeRegimeDiagnosticCard: unclipped 17 metrics, HelpTips, appearance Cancel rollback & OK commit
            var regimeCancelDialog = new DrawingSettingsDialog(card, CreateRegistry());
            try
            {
                regimeCancelDialog.Show();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                regimeCancelDialog.FindControl<ListBox>("CategoryListBox")!.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();

                regimeCancelDialog.FindControl<ComboBox>("RegimeStatsPlacementCombo")!.SelectedIndex =
                    (int)StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideRightBottom;
                regimeCancelDialog.FindControl<ColorPicker>("RegimeStatsFontColorPicker")!.Color = global::Avalonia.Media.Colors.Yellow;
                regimeCancelDialog.FindControl<ColorPicker>("RegimeStatsBgColorPicker")!.Color = global::Avalonia.Media.Colors.DarkSlateGray;
                Dispatcher.UIThread.RunJobs();

                ClickSetting(regimeCancelDialog, "CancelButton");
                Assert.Equal(StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.InsideTop, card.StatsPlacement);
                Assert.Null(card.StatsFontColorArgb);
                Assert.Null(card.StatsBackgroundColorArgb);
            }
            finally { regimeCancelDialog.Close(); }

            var regimeDialog = new DrawingSettingsDialog(card, CreateRegistry());
            try
            {
                regimeDialog.Show();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                var catList = regimeDialog.FindControl<ListBox>("CategoryListBox")!;
                Assert.Equal(2, catList.Items.Count); // General + Specific (no sub-categories)
                catList.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();

                var regimeList = regimeDialog.FindControl<ItemsControl>("RegimeMetricLayoutList")!;
                Assert.True(double.IsPositiveInfinity(regimeList.MaxHeight));
                var rows = Assert.IsType<System.Collections.ObjectModel.ObservableCollection<MetricLayoutRowViewModel>>(regimeList.ItemsSource);
                Assert.Equal(17, rows.Count);

                var regimeBgPicker = regimeDialog.FindControl<ColorPicker>("RegimeStatsBgColorPicker")!;
                Assert.False(regimeBgPicker.IsAlphaEnabled);

                foreach (string tipName in new[] { "RegimePlacementHelpTip", "RegimeStatsColorsHelpTip", "RegimeMetricsHelpTip" })
                {
                    VerifyHelpTip(regimeDialog, tipName);
                }

                regimeDialog.FindControl<ComboBox>("RegimeStatsPlacementCombo")!.SelectedIndex =
                    (int)StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideLeftBottom;
                regimeDialog.FindControl<ColorPicker>("RegimeStatsFontColorPicker")!.Color = global::Avalonia.Media.Colors.Yellow;
                regimeBgPicker.Color = global::Avalonia.Media.Colors.DarkSlateGray;
                Dispatcher.UIThread.RunJobs();

                ClickSetting(regimeDialog, "OkButton");
                Assert.Equal(StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideLeftBottom, card.StatsPlacement);
                Assert.NotNull(card.StatsFontColorArgb);
                Assert.NotNull(card.StatsBackgroundColorArgb);
            }
            finally { regimeDialog.Close(); }
        }
        finally { LocalizationManager.Instance.Initialize(prevLang); }
    }
}




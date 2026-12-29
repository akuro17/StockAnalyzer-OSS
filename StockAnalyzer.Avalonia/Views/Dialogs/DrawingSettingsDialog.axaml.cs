using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using System.Globalization;
using StockAnalyzer.Avalonia.Drawing.Objects;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using StockAnalyzer.Avalonia.Drawing;
using Avalonia.Media;
using System;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Controls;
using StockAnalyzer.Core.Constants;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

public partial class DrawingSettingsDialog : Window
{
    internal static readonly string[] FallbackHiddenTags = [DrawingParameterTags.Common, DrawingParameterTags.Geometry];

    private IChartObject? _drawing;
    private IDrawingSettingsPanelDefinition? _panelDefinition;
    private readonly Action<IChartObject>? _onApply;
    private readonly StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? _coordinator;
    private readonly System.Collections.Generic.IReadOnlyList<StockAnalyzer.Core.Models.CoreCandleData>? _candles;
    private readonly Func<int, ICoordinateTransform?>? _transformResolver;
    private readonly StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? _layerService;
    private StockAnalyzer.Core.Models.Drawing.DrawingEditToken? _activeToken;
    private bool _isBusyOrUnavailable;
    private bool _resetPending;
    private bool _restoredDuringCommit;
    internal bool RetryAfterRestore { get; private set; }
    internal Action? RedrawPreview { get; init; }
    private DrawingObjectSettingsViewModel? _viewModel;
    private string _toolDisplayName = "Drawing Settings";

    /// <summary>The period of a fixed-period range drawing when the dialog was opened (or last applied); the range is snapped only when the user changed it.</summary>
    private int _periodAtOpen = -1;

    /// <summary>Snapshot of IsPinnedToChart at dialog open (or last Apply), so Cancel never leaves converted Points behind.</summary>
    private bool _pinnedAtOpen;
    private bool _isPinnedByLayer;
    private Action? _restorePin;
    private bool _mainVisibleStartAtOpen;
    private int _mainVisibleStartOffsetAtOpen;
    private StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget _mainVisibleStartEndTargetAtOpen;
    private Action? _restoreMainVisibleStart;
    private long? _layerRevision;
    private readonly int _originalPanel;
    private readonly DrawingViewportEligibilityContext? _eligibilityContext;

    private void RestoreFailedPin()
    {
        if (_restorePin == null || _drawing == null) return;
        _restorePin();
        _restorePin = null;
        _drawing.IsPinnedToChart = _pinnedAtOpen;
        if (this.FindControl<CheckBox>("PinToChartCheck") is { } check) check.IsChecked = _pinnedAtOpen;
    }

    private void RestoreFailedMainVisibleStart()
    {
        if (_restoreMainVisibleStart == null || _drawing == null) return;
        _restoreMainVisibleStart();
        _restoreMainVisibleStart = null;
        if (this.FindControl<CheckBox>("MainVisibleStartCheck") is { } check) check.IsChecked = _mainVisibleStartAtOpen;
        if (this.FindControl<NumericUpDown>("MainVisibleStartOffsetSpin") is { } offsetSpin) offsetSpin.Value = _mainVisibleStartOffsetAtOpen;
        if (this.FindControl<ComboBox>("MainVisibleStartEndTargetCombo") is { } endTargetCombo)
        {
            endTargetCombo.SelectedIndex = _mainVisibleStartEndTargetAtOpen == StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary ? 1 : 0;
        }
        UpdateMainVisibleStartUiState();
    }
    private StrokeOpacityEditor? _strokeOpacity;
    private bool _usesGenericAlpha;



    public DrawingSettingsDialog() : this(null!, null, null, null) { }

    public DrawingSettingsDialog(IChartObject drawing) : this(drawing, null, null, null) { }

    public DrawingSettingsDialog(IChartObject drawing, IDrawingSettingsPanelRegistry? registry, Action<IChartObject>? onApply = null)
        : this(drawing, registry, onApply, null) { }

    public DrawingSettingsDialog(
        IChartObject drawing,
        IDrawingSettingsPanelRegistry? registry,
        Action<IChartObject>? onApply,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator,
        System.Collections.Generic.IReadOnlyList<StockAnalyzer.Core.Models.CoreCandleData>? candles = null,
        Func<int, ICoordinateTransform?>? transformResolver = null,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService = null,
        DrawingViewportEligibilityContext? eligibilityContext = null)
    {
        InitializeComponent();
        SubWindowKeys.BindEscape(this, Cancel);
        Opened += (_, _) => StockAnalyzer.Avalonia.Common.WindowWorkingAreaFit.ClampHeight(this);
        _drawing = drawing;
        _onApply = onApply;
        _coordinator = coordinator;
        _candles = candles;
        _transformResolver = transformResolver;
        _layerService = layerService;
        _eligibilityContext = eligibilityContext;
        BeginSettingsEdit();
        if (RetryAfterRestore) return;
        _layerRevision = layerService?.Revision;
        _originalPanel = drawing?.PanelIndex ?? -1;
        _periodAtOpen = (_drawing as IPeriodSnappedRange)?.Period ?? -1;
        _pinnedAtOpen = _drawing?.IsPinnedToChart ?? false;
        _isPinnedByLayer = _drawing != null && _layerService?.GetLayerForObject(_drawing.Id)?.IsScreenSpace == true;
        _mainVisibleStartAtOpen = (_drawing as IMainVisibleStartTrackable)?.TrackMainVisibleStart ?? false;
        _mainVisibleStartOffsetAtOpen = (_drawing as IMainVisibleStartTrackable)?.MainVisibleStartBarOffset ?? 0;
        _mainVisibleStartEndTargetAtOpen = (_drawing as IMainVisibleStartFrameTool)?.MainVisibleStartEndTarget
            ?? StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.StartBoundary;

        string displayName = "Drawing Settings";
        if (_drawing != null)
        {
            _viewModel = new DrawingObjectSettingsViewModel(_drawing, _onApply);
            DataContext = _viewModel;
            displayName = DrawingObjectDisplayNameHelper.GetDisplayName(_drawing);
        }

        Title = displayName;
        var headerTitleText = this.FindControl<TextBlock>("HeaderTitleText");
        if (headerTitleText != null)
        {
            headerTitleText.Text = displayName;
        }
        var sidebarTitleText = this.FindControl<TextBlock>("SidebarTitleText");
        if (sidebarTitleText != null)
        {
            sidebarTitleText.Text = displayName;
        }

        // Tool-specific window sizing (e.g. LineText/CurveLineText's wider 3-column layout) is
        // resolved via the registered IDrawingSettingsPanelDefinition instead of a hardcoded type
        // check here, so new tools can opt into a custom dialog size without editing this file.
        _panelDefinition = _drawing != null ? registry?.Resolve(_drawing) : null;
        if (_panelDefinition?.WindowHint is { } hint)
        {
            if (hint.Width.HasValue) Width = hint.Width.Value;
            if (hint.MinWidth.HasValue) MinWidth = hint.MinWidth.Value;
            CanResize = hint.CanResize;
        }

        if (_drawing != null)
        {
            // Initialize UI with drawing properties
            var thicknessSpin = this.FindControl<NumericUpDown>("ThicknessSpin");
            if (thicknessSpin != null)
            {
                thicknessSpin.Value = (decimal)_drawing.Thickness;
            }

            // Initialize generic color
            var colorPicker = this.FindControl<ColorPicker>("ColorPickerControl");
            if (colorPicker != null)
            {
                colorPicker.Color = _drawing.Color;
            }

            // Initialize Stroke Style
            var strokeProp = _drawing.GetType().GetProperty("StrokeStyle", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            var strokeStylePanel = this.FindControl<StackPanel>("StrokeStylePanel");
            var strokeStyleCombo = this.FindControl<ComboBox>("StrokeStyleCombo");
            if (strokeStylePanel != null)
            {
                strokeStylePanel.IsVisible = strokeProp != null;
            }
            if (strokeProp != null && strokeStyleCombo != null)
            {
                var currentStyle = (DrawingStrokeStyle)strokeProp.GetValue(_drawing)!;
                strokeStyleCombo.SelectedIndex = currentStyle switch
                {
                    DrawingStrokeStyle.Solid => 0,
                    DrawingStrokeStyle.Dash => 1,
                    DrawingStrokeStyle.Dot => 2,
                    _ => 0
                };
            }

            // Initialize Opacity / Alpha
            var opacityPanel = this.FindControl<StackPanel>("GenericOpacityPanel");
            var opacitySpin = this.FindControl<NumericUpDown>("GenericOpacitySpin");
            var alphaProp = _drawing.GetType().GetProperty("Alpha", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            bool supportsOpacity = alphaProp != null || _drawing is RelativeGeometricRenderer;
            _usesGenericAlpha = supportsOpacity && _drawing is not InformationObject;
            if (opacityPanel != null)
            {
                opacityPanel.IsVisible = supportsOpacity;
            }
            if (opacitySpin != null && supportsOpacity)
            {
                if (_drawing is InformationObject info && colorPicker != null)
                {
                    this.FindControl<TextBlock>("GenericOpacityLabel")!.IsVisible = false;
                    this.FindControl<TextBlock>("InformationOpacityLabel")!.IsVisible = true;
                    _strokeOpacity = new InformationOpacityEditor(info, opacitySpin, colorPicker);
                }
                else
                {
                    LoadGenericOpacity(opacitySpin, _drawing, alphaProp);
                }
            }

            // Initialize common Pin to Chart Position toggle
            var pinToChartCheck = this.FindControl<CheckBox>("PinToChartCheck");
            var pinToChartLayerHint = this.FindControl<TextBlock>("PinToChartLayerHint");
            var pinToChartHelpTip = this.FindControl<StockAnalyzer.Avalonia.Views.Controls.HelpTip>("PinToChartHelpTip");
            if (pinToChartHelpTip != null)
            {
                pinToChartHelpTip.Text = DrawingPinPolicy.NeedsProjection(_drawing)
                    ? Services.LocalizationManager.Instance.Get("Drawing_AnalyticalPinWarning")
                    : Services.LocalizationManager.Instance.Get("Drawing_PinToChart_Help");
            }
            if (pinToChartCheck != null)
            {
                if (_isPinnedByLayer)
                {
                    pinToChartCheck.IsChecked = true;
                    pinToChartCheck.IsEnabled = false;
                    if (pinToChartLayerHint != null) pinToChartLayerHint.IsVisible = true;
                }
                else
                {
                    pinToChartCheck.IsChecked = _drawing.IsPinnedToChart;
                    bool hasGeometry = _drawing.Points.Count > 0 || (_drawing is Drawing.Objects.VectorPathObject vp && vp.Commands.Count > 0);
                    bool canEditPin = !hasGeometry || (!_drawing.IsLocked && !Drawing.Serialization.DrawingDocumentCodec.IsGroupMember(_drawing));
                    pinToChartCheck.IsEnabled = canEditPin;
                    if (pinToChartLayerHint != null) pinToChartLayerHint.IsVisible = false;
                }
            }

            // Initialize MainVisibleStart tracking toggle, offset, and end-target controls for the 5 supported tools
            var mainVisibleStartPanel = this.FindControl<StackPanel>("MainVisibleStartPanel");
            var mainVisibleStartCheck = this.FindControl<CheckBox>("MainVisibleStartCheck");
            var mainVisibleStartOffsetSpin = this.FindControl<NumericUpDown>("MainVisibleStartOffsetSpin");
            var mainVisibleStartEndTargetPanel = this.FindControl<Grid>("MainVisibleStartEndTargetPanel");
            var mainVisibleStartEndTargetCombo = this.FindControl<ComboBox>("MainVisibleStartEndTargetCombo");
            if (mainVisibleStartPanel != null && mainVisibleStartCheck != null)
            {
                bool supported = DrawingPlacementPolicy.IsSupportedTool(_drawing);
                mainVisibleStartPanel.IsVisible = supported;
                if (supported)
                {
                    mainVisibleStartCheck.IsChecked = _mainVisibleStartAtOpen;
                    mainVisibleStartCheck.IsCheckedChanged += (_, _) => UpdateMainVisibleStartUiState();
                    if (mainVisibleStartOffsetSpin != null)
                    {
                        mainVisibleStartOffsetSpin.Minimum = StockAnalyzer.Core.Drawing.DrawingStoredOptions.MinMainVisibleStartBarOffset;
                        mainVisibleStartOffsetSpin.Maximum = StockAnalyzer.Core.Drawing.DrawingStoredOptions.MaxMainVisibleStartBarOffset;
                        mainVisibleStartOffsetSpin.Value = _mainVisibleStartOffsetAtOpen;
                        mainVisibleStartOffsetSpin.ValueChanged += (_, _) => UpdateMainVisibleStartUiState();
                    }
                    bool isFrameTool = _drawing is IMainVisibleStartFrameTool;
                    if (mainVisibleStartEndTargetPanel != null) mainVisibleStartEndTargetPanel.IsVisible = isFrameTool;
                    if (mainVisibleStartEndTargetCombo != null)
                    {
                        mainVisibleStartEndTargetCombo.SelectedIndex =
                            _mainVisibleStartEndTargetAtOpen == StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary ? 1 : 0;
                        mainVisibleStartEndTargetCombo.SelectionChanged += (_, _) => UpdateMainVisibleStartUiState();
                    }
                    if (pinToChartCheck != null)
                    {
                        pinToChartCheck.IsCheckedChanged += (_, _) => UpdateMainVisibleStartUiState();
                    }
                    UpdateMainVisibleStartUiState();
                }
            }
        }

        var settingsContentPanel = this.FindControl<StackPanel>("SettingsContentPanel");
        var dynamicSettingsView = this.FindControl<DynamicDrawingSettingsView>("DynamicSettingsView");
        var genericColorPanel = this.FindControl<StackPanel>("GenericColorPanel");
        var thicknessPanel = this.FindControl<StackPanel>("ThicknessPanel");

        if (_panelDefinition != null)
        {
            if (genericColorPanel != null) genericColorPanel.IsVisible = _panelDefinition.SupportsStrokeColor;
            if (thicknessPanel != null) thicknessPanel.IsVisible = _panelDefinition.SupportsStrokeThickness;

            if (dynamicSettingsView != null && _panelDefinition.UsesDynamicSettings && _drawing != null)
            {
                dynamicSettingsView.HiddenParameterTags = _panelDefinition.DynamicHiddenParameterTags;
                dynamicSettingsView.ParameterObject = _drawing;
                dynamicSettingsView.IsVisible = true;
            }
            _panelDefinition.Activate(this);
            if (dynamicSettingsView != null && !_panelDefinition.UsesDynamicSettings)
            {
                dynamicSettingsView.IsVisible = false;
            }
            if (_panelDefinition.SpecificSubCategories is { Count: > 1 } subCategories
                && this.FindControl<ListBox>("CategoryListBox") is { } subCategoryList)
            {
                for (int i = 1; i < subCategories.Count; i++)
                {
                    var sub = subCategories[i];
                    subCategoryList.Items.Add(new ListBoxItem
                    {
                        Name = $"SpecificSubCategoryItem_{i}",
                        Content = LocalizationManager.Instance[sub.TitleKey],
                        Padding = new global::Avalonia.Thickness(24, 8, 12, 8)
                    });
                }
            }
        }
        else
        {
            if (dynamicSettingsView != null && _drawing != null)
            {
                dynamicSettingsView.HiddenParameterTags = FallbackHiddenTags;
                dynamicSettingsView.ParameterObject = _drawing;
                dynamicSettingsView.IsVisible = true;
            }

            if (genericColorPanel != null) genericColorPanel.IsVisible = true;
            if (thicknessPanel != null) thicknessPanel.IsVisible = true;
        }

        // Panel activation can override the initial General Color visibility.
        if (_drawing != null && !_usesGenericAlpha && _strokeOpacity == null && _drawing is not InformationObject
            && (_panelDefinition?.SupportsStrokeColor ?? true) && genericColorPanel?.IsVisible == true
            && (_panelDefinition?.SupportsStrokeOpacity ?? true) && _drawing is not IIndependentStrokeAlpha
            && this.FindControl<ColorPicker>("ColorPickerControl") is { IsEnabled: true } picker)
        {
            this.FindControl<StackPanel>("GenericOpacityPanel")!.IsVisible = true;
            this.FindControl<TextBlock>("GenericOpacityLabel")!.IsVisible = false;
            this.FindControl<TextBlock>("InformationOpacityLabel")!.IsVisible = true;
            _strokeOpacity = new GeneralStrokeOpacityEditor(_drawing,
                this.FindControl<NumericUpDown>("GenericOpacitySpin")!, picker);
        }

        _toolDisplayName = displayName;

        if (_drawing != null)
        {
            _panelDefinition?.Populate(this, _drawing);
        }

        UpdateGeneralSettingsVisibility();
        UpdateSpecificSettingsVisibility();

        var categoryListBox = this.FindControl<ListBox>("CategoryListBox");
        if (categoryListBox != null)
        {
            categoryListBox.SelectionChanged += OnCategorySelectionChanged;
            UpdateCategoryView(categoryListBox.SelectedIndex >= 0 ? categoryListBox.SelectedIndex : 0);
        }
        else
        {
            UpdateCategoryView(0);
        }
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnHeaderPointerPressed(object? sender, global::Avalonia.Input.PointerPressedEventArgs e)
    {
        BeginMoveDrag(e);
    }

    private void OnCategorySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var listBox = sender as ListBox;
        if (listBox == null) return;
        UpdateCategoryView(listBox.SelectedIndex >= 0 ? listBox.SelectedIndex : 0);
    }

    private void UpdateCategoryView(int selectedIndex)
    {
        var generalSection = this.FindControl<StackPanel>("GeneralSettingsSection");
        var specificSection = this.FindControl<StackPanel>("SpecificSettingsSection");
        var scrollViewer = this.FindControl<ScrollViewer>("SettingsScrollViewer");
        var headerTitleText = this.FindControl<TextBlock>("HeaderTitleText");

        if (generalSection == null || specificSection == null) return;

        bool isGeneral = (selectedIndex == 0);
        generalSection.IsVisible = isGeneral;
        specificSection.IsVisible = !isGeneral;

        if (_panelDefinition?.SpecificSubCategories is { Count: > 0 } subCats)
        {
            int activeSubIdx = isGeneral ? 0 : Math.Clamp(selectedIndex - 1, 0, subCats.Count - 1);
            for (int i = 0; i < subCats.Count; i++)
            {
                if (this.FindControl<Control>(subCats[i].PanelControlName) is { } subPanel)
                {
                    subPanel.IsVisible = !isGeneral && i == activeSubIdx;
                }
            }
        }

        if (headerTitleText != null)
        {
            headerTitleText.Text = _toolDisplayName;
        }

        scrollViewer?.ScrollToHome();
    }

    private void UpdateGeneralSettingsVisibility()
    {
        var noGeneralCard = this.FindControl<Border>("NoGeneralSettingsCard");
        if (noGeneralCard == null) return;

        var genericColorPanel = this.FindControl<StackPanel>("GenericColorPanel");
        var thicknessPanel = this.FindControl<StackPanel>("ThicknessPanel");
        var lineTextCommonPanel = this.FindControl<StackPanel>("LineTextCommonPanel");
        var pinToChartPanel = this.FindControl<StackPanel>("PinToChartPanel");
        var mainVisibleStartPanel = this.FindControl<StackPanel>("MainVisibleStartPanel");

        bool hasGeneral = (genericColorPanel?.IsVisible == true) ||
                          (thicknessPanel?.IsVisible == true) ||
                          (lineTextCommonPanel?.IsVisible == true) ||
                          (pinToChartPanel?.IsVisible == true) ||
                          (mainVisibleStartPanel?.IsVisible == true);

        noGeneralCard.IsVisible = !hasGeneral;
    }

    private void UpdateSpecificSettingsVisibility()
    {
        var noSpecificCard = this.FindControl<Border>("NoSpecificSettingsCard");
        if (noSpecificCard == null) return;

        var specificSection = this.FindControl<StackPanel>("SpecificSettingsSection");
        var dynamicSettingsView = this.FindControl<DynamicDrawingSettingsView>("DynamicSettingsView");

        bool hasSpecific = false;
        if (dynamicSettingsView?.IsVisible == true)
        {
            hasSpecific = true;
        }
        else if (specificSection != null)
        {
            foreach (var child in specificSection.Children)
            {
                if (child is Control c && c.IsVisible)
                {
                    string? name = c.Name;
                    if (!string.IsNullOrEmpty(name) &&
                        name != "NoSpecificSettingsCard" &&
                        name != "DynamicSettingsView")
                    {
                        hasSpecific = true;
                        break;
                    }
                }
            }
        }

        noSpecificCard.IsVisible = !hasSpecific;
    }

    /// <summary>
    /// Commits every UI control's current value onto <see cref="_drawing"/>. Shared by OK (commit
    /// then close) and Apply (commit without closing, so the change previews live on the chart).
    /// </summary>
    private bool ApplyCurrentSettingsToModel()
    {
        if (_drawing == null) return false;
        int percent = 0;
        if (_strokeOpacity != null && !_strokeOpacity.TryRead(out percent)) return false;
        var pinCheck = this.FindControl<CheckBox>("PinToChartCheck");
        var mainCheck = this.FindControl<CheckBox>("MainVisibleStartCheck");
        var offsetSpin = this.FindControl<NumericUpDown>("MainVisibleStartOffsetSpin");
        var endTargetCombo = this.FindControl<ComboBox>("MainVisibleStartEndTargetCombo");
        bool wantPin = _isPinnedByLayer || (pinCheck?.IsChecked == true);
        bool isSupportedMain = _drawing is IMainVisibleStartTrackable && DrawingPlacementPolicy.IsSupportedTool(_drawing);
        bool wantMain = isSupportedMain && (mainCheck?.IsChecked == true);
        int wantOffset = offsetSpin?.Value is decimal decOffset
            ? StockAnalyzer.Core.Drawing.DrawingStoredOptions.ClampMainVisibleStartBarOffset((int)Math.Round(decOffset))
            : _mainVisibleStartOffsetAtOpen;
        var wantEndTarget = _drawing is IMainVisibleStartFrameTool && endTargetCombo?.SelectedIndex == 1
            ? StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary
            : StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.StartBoundary;
        bool changePin = !_isPinnedByLayer && pinCheck != null && (pinCheck.IsChecked == true) != _pinnedAtOpen;
        bool changeMain = isSupportedMain && mainCheck != null && wantMain != _mainVisibleStartAtOpen;
        bool changeOffset = isSupportedMain && offsetSpin != null && wantOffset != _mainVisibleStartOffsetAtOpen;
        bool changeEndTarget = isSupportedMain && _drawing is IMainVisibleStartFrameTool && endTargetCombo != null && wantEndTarget != _mainVisibleStartEndTargetAtOpen;
        bool changeMainOrParams = changeMain || changeOffset || changeEndTarget;

        Action? applyPin = null;
        if (changePin)
        {
            var layer = _layerService?.GetLayerForObject(_drawing.Id);
            bool hasGeometry = !DrawingToolPresetService.IsPrototype(_drawing) &&
                (_drawing.Points.Count > 0 || _drawing is VectorPathObject { Commands.Count: > 0 });
            if (_drawing.PanelIndex != _originalPanel || _layerService?.Revision != _layerRevision ||
                layer?.IsScreenSpace == true || layer?.IsEditLocked == true || _drawing.IsPinnedToChart != _pinnedAtOpen ||
                (!hasGeometry && layer.HasValue) ||
                (hasGeometry && !ScreenSpaceCoordinateConverter.TryStage(_drawing,
                    _transformResolver?.Invoke(_originalPanel), !_pinnedAtOpen, out applyPin)))
            {
                pinCheck!.IsChecked = layer?.IsScreenSpace == true || _drawing.IsPinnedToChart;
                _layerRevision = _layerService?.Revision;
                return false;
            }
        }

        bool isPrototype = DrawingToolPresetService.IsPrototype(_drawing);
        if (changeMainOrParams && _drawing is IMainVisibleStartTrackable trackable)
        {
            var layer = _layerService?.GetLayerForObject(_drawing.Id);
            bool targetDiverged = _drawing is IMainVisibleStartFrameTool currentFrame
                && currentFrame.MainVisibleStartEndTarget != _mainVisibleStartEndTargetAtOpen;
            if (_drawing.PanelIndex != _originalPanel || _layerService?.Revision != _layerRevision ||
                layer?.IsEditLocked == true || trackable.TrackMainVisibleStart != _mainVisibleStartAtOpen ||
                trackable.MainVisibleStartBarOffset != _mainVisibleStartOffsetAtOpen || targetDiverged)
            {
                mainCheck!.IsChecked = trackable.TrackMainVisibleStart;
                if (offsetSpin != null) offsetSpin.Value = trackable.MainVisibleStartBarOffset;
                if (endTargetCombo != null && _drawing is IMainVisibleStartFrameTool curFrame)
                {
                    endTargetCombo.SelectedIndex = curFrame.MainVisibleStartEndTarget == StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary ? 1 : 0;
                }
                _layerRevision = _layerService?.Revision;
                UpdateMainVisibleStartUiState();
                return false;
            }

            bool prevTrack = _mainVisibleStartAtOpen;
            int prevOffset = _mainVisibleStartOffsetAtOpen;
            var prevEndTarget = _mainVisibleStartEndTargetAtOpen;
            _restoreMainVisibleStart = () =>
            {
                trackable.TrackMainVisibleStart = prevTrack;
                trackable.MainVisibleStartBarOffset = prevOffset;
                if (trackable is IMainVisibleStartFrameTool restoreFrame)
                {
                    restoreFrame.MainVisibleStartEndTarget = prevEndTarget;
                }
                trackable.ClearDerivedState();
            };

            trackable.MainVisibleStartBarOffset = wantOffset;
            if (trackable is IMainVisibleStartFrameTool frameTool)
            {
                frameTool.MainVisibleStartEndTarget = wantEndTarget;
            }

            if (changeMain && wantMain)
            {
                if (!DrawingPlacementPolicy.TryActivate(
                    _drawing,
                    _candles,
                    wantPin,
                    _eligibilityContext,
                    _transformResolver?.Invoke(_originalPanel),
                    out var activationStatus,
                    isPrototype))
                {
                    _restoreMainVisibleStart();
                    _restoreMainVisibleStart = null;
                    mainCheck!.IsChecked = prevTrack;
                    SetMainVisibleStartReason(DrawingPlacementPolicy.GetLocalizedReason(activationStatus));
                    return false;
                }
            }
            else if (changeMain && !wantMain)
            {
                DrawingPlacementPolicy.DisableMainVisibleStart(_drawing, manager: null, candles: _candles);
            }
        }
        _strokeOpacity?.Apply(percent);

        // Apply generic color & opacity
        var colorPicker = this.FindControl<ColorPicker>("ColorPickerControl");
        var opacitySpin = this.FindControl<NumericUpDown>("GenericOpacitySpin");
        byte? appliedAlpha = null;
        if (_usesGenericAlpha && opacitySpin?.Value != null)
        {
            double pct = (double)opacitySpin.Value;
            appliedAlpha = (byte)Math.Clamp((int)Math.Round(pct * 2.55), 1, 255);

            var alphaProp = _drawing.GetType().GetProperty("Alpha", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (alphaProp != null && alphaProp.CanWrite)
            {
                if (alphaProp.PropertyType == typeof(byte))
                {
                    alphaProp.SetValue(_drawing, (byte)Math.Clamp((int)appliedAlpha.Value, 20, 200));
                }
                else if (alphaProp.PropertyType == typeof(int))
                {
                    alphaProp.SetValue(_drawing, (int)Math.Clamp((int)appliedAlpha.Value, 20, 200));
                }
            }
        }

        if (_strokeOpacity == null && colorPicker != null && (_panelDefinition?.SupportsStrokeColor ?? true))
        {
            var col = colorPicker.Color;
            if (appliedAlpha.HasValue)
            {
                _drawing.Color = global::Avalonia.Media.Color.FromArgb(appliedAlpha.Value, col.R, col.G, col.B);
            }
            else
            {
                _drawing.Color = col;
            }
        }

        var thicknessSpin = this.FindControl<NumericUpDown>("ThicknessSpin");
        if (thicknessSpin?.Value != null && (_panelDefinition?.SupportsStrokeThickness ?? true))
        {
            _drawing.Thickness = (double)thicknessSpin.Value;
        }

        // Apply Stroke Style
        var strokeProp = _drawing.GetType().GetProperty("StrokeStyle", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        var strokeStyleCombo = this.FindControl<ComboBox>("StrokeStyleCombo");
        if (strokeProp != null && strokeStyleCombo != null && strokeStyleCombo.SelectedIndex >= 0)
        {
            DrawingStrokeStyle selectedStyle = strokeStyleCombo.SelectedIndex switch
            {
                0 => DrawingStrokeStyle.Solid,
                1 => DrawingStrokeStyle.Dash,
                2 => DrawingStrokeStyle.Dot,
                _ => DrawingStrokeStyle.Solid
            };
            strokeProp.SetValue(_drawing, selectedStyle);
        }

        if (_panelDefinition != null)
        {
            _panelDefinition.Commit(this, _drawing);
        }

        // Points are excluded from the settings snapshot. Restore the exact originals on commit failure.
        if (changePin)
        {
            _restorePin = ScreenSpaceCoordinateConverter.CaptureGeometry(_drawing, _drawing, _pinnedAtOpen);
            applyPin?.Invoke();
            _drawing.IsPinnedToChart = !_pinnedAtOpen;
        }

        // End-point snap of a fixed-period range drawing: only when the user changed the period (a colour change must not move an anchor), before TakeSnapshot() so the period and the anchors
        // are captured together (the same reason and position as the F10 fix below). OK and Apply both come through here.
        if (!DrawingPinPolicy.IsViewport(_drawing) && _drawing is IPeriodSnappedRange periodRange && _candles != null && periodRange.Period != _periodAtOpen)
        {
            periodRange.SnapToPeriod(_candles, StockAnalyzer.Core.Drawing.RangeSnapKind.PeriodChange);
            _periodAtOpen = periodRange.Period;
            StockAnalyzer.Avalonia.Drawing.DeferredComputationRecalculator.TryRecalculate(_drawing, _candles);
        }

        // F10 fix: FixedRangeVolumeProfileObject's RangeBars setter only records a pending bar
        // count; the Points move (and profile recompute) is deferred to Recalculate(). Previously
        // that recalculation ran only after the coordinator had already Commit()-ed (which snapshots
        // the object's CURRENT field values for history/session persistence), so the persisted
        // state carried the new RangeBars paired with the still-stale Points. Recalculating here --
        // before TakeSnapshot()/Commit() -- guarantees RangeBars and Points are captured together in
        // a consistent state. See
        // sa_analysis_report_VolumeProfile_PostImplementation_StrictReview_20260914.md F10.
        if ((_drawing is FixedRangeVolumeProfileObject || _drawing is TimeAtPriceObject || _drawing is DistributionRangeObject)
            && _candles != null
            && !DrawingPinPolicy.IsViewport(_drawing))
        {
            if (_drawing is IMainVisibleStartFrameTool frameToolForSnap && DrawingPlacementPolicy.IsMainVisibleStartEnabled(_drawing))
            {
                frameToolForSnap.ApplyPendingRangeBarsSnap(_candles);
            }
            else
            {
                StockAnalyzer.Avalonia.Drawing.DeferredComputationRecalculator.TryRecalculate(_drawing, _candles);
            }
        }


        return true;
    }

    private static void LoadGenericOpacity(NumericUpDown spin, IChartObject drawing, System.Reflection.PropertyInfo? alpha)
    {
        var raw = alpha == null ? drawing.Color.A : Convert.ToDouble(alpha.GetValue(drawing));
        spin.Value = (decimal)Math.Clamp(Math.Round(raw / 2.55), 1.0, 100.0);
    }

    private void ReloadColorControls()
    {
        if (_drawing == null) return;
        if (_strokeOpacity != null)
        {
            _strokeOpacity.Accept();
        }
        else
        {
            if (this.FindControl<ColorPicker>("ColorPickerControl") is { } picker) picker.Color = _drawing.Color;
            if (_usesGenericAlpha && this.FindControl<NumericUpDown>("GenericOpacitySpin") is { } spin)
                LoadGenericOpacity(spin, _drawing, _drawing.GetType().GetProperty("Alpha",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
        }

        _panelDefinition?.Populate(this, _drawing);
    }

    private void DisableEditing()
    {
        _isBusyOrUnavailable = true;
        this.FindControl<Button>("ResetButton")!.IsEnabled = false;
        this.FindControl<Button>("ApplyButton")!.IsEnabled = false;
    }

    private void BeginSettingsEdit()
    {
        if (_coordinator == null) return;
        try
        {
            var begin = _drawing != null && !DrawingToolPresetService.IsPrototype(_drawing)
                && _coordinator is StockAnalyzer.Avalonia.Services.Drawing.IDrawingSettingsEditGuard guard
                ? guard.BeginSettingsEdit(_drawing)
                : _coordinator.BeginEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.SettingsApply);
            if (begin.Status == DrawingCommandStatus.NotFound)
            {
                RetryAfterRestore = true;
                _drawing = null;
            }
            if (begin.IsSuccess)
            {
                _activeToken = begin.Token;
                return;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Drawing settings edit unavailable: {ex}");
        }
        DisableEditing();
    }

    private bool CommitSettings(bool retry)
    {
        if (_coordinator == null) return true;
        if (_activeToken is not { } token) return false;
        _activeToken = null;
        void Restored(object? sender, EventArgs args) => _restoredDuringCommit = true;
        _coordinator.SnapshotRestored += Restored;
        try
        {
            var result = _coordinator.Commit(token);
            if (_restoredDuringCommit)
            {
                // Materialization retired the model and every panel bound to it.
                RetryAfterRestore = retry;
                _resetPending = false;
                DisableEditing();
                return false;
            }
            return result.IsSuccess || result.Status == DrawingCommandStatus.NoChange;
        }
        catch
        {
            DisableEditing();
            throw;
        }
        finally
        {
            _coordinator.SnapshotRestored -= Restored;
        }
    }

    private void RestoreSettings()
    {
        if (_restoredDuringCommit) return;
        RestoreFailedPin();
        RestoreFailedMainVisibleStart();
        _viewModel?.Rollback();
        if (_resetPending)
        {
            _resetPending = false;
            RedrawPreview?.Invoke();
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        if (_isBusyOrUnavailable)
        {
            Close((DrawingSettingsResult?)DrawingSettingsResult.None);
            return;
        }

        if (_drawing == null)
        {
            if (_coordinator != null && _activeToken.HasValue)
            {
                _coordinator.Cancel(_activeToken.Value);
                _activeToken = null;
            }
            Close((DrawingSettingsResult?)DrawingSettingsResult.None);
            return;
        }

        try
        {
            if (!ApplyCurrentSettingsToModel()) return;
            if (!CommitSettings(retry: false))
            {
                RestoreSettings();
                Close((DrawingSettingsResult?)DrawingSettingsResult.None);
                return;
            }
            _resetPending = false;
            Close((DrawingSettingsResult?)DrawingSettingsResult.Changed);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DrawingSettingsDialog commit error: {ex.Message}");
            RestoreSettings();
            Close((DrawingSettingsResult?)DrawingSettingsResult.None);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Cancel();

    private void Cancel()
    {
        if (!_isBusyOrUnavailable || _resetPending) RestoreSettings();
        if (_coordinator != null && _activeToken.HasValue)
        {
            _coordinator.Cancel(_activeToken.Value);
            _activeToken = null;
        }
        Close((DrawingSettingsResult?)DrawingSettingsResult.None);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_isBusyOrUnavailable)
        {
            Close((DrawingSettingsResult?)DrawingSettingsResult.None);
            return;
        }

        if (_resetPending) RestoreSettings();
        if (_coordinator != null && _activeToken.HasValue)
        {
            _coordinator.Cancel(_activeToken.Value);
            _activeToken = null;
        }
        Close((DrawingSettingsResult?)DrawingSettingsResult.Deleted);
    }

    private void OnResetClick(object sender, RoutedEventArgs e) =>
        PreviewReset(DrawingThemeContext.GetConfiguredDrawingColor());

    internal void PreviewReset(Color defaultColor)
    {
        if (_drawing == null || _isBusyOrUnavailable || (_coordinator != null && !_activeToken.HasValue)) return;

        var colorPicker = this.FindControl<ColorPicker>("ColorPickerControl");
        if (colorPicker != null)
        {
            colorPicker.Color = defaultColor;
        }

        var thicknessSpin = this.FindControl<NumericUpDown>("ThicknessSpin");
        if (thicknessSpin != null)
        {
            thicknessSpin.Value = (decimal)DrawingThemeContext.DefaultStrokeThickness;
        }

        var strokeProp = _drawing.GetType().GetProperty("StrokeStyle", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        var strokeStyleCombo = this.FindControl<ComboBox>("StrokeStyleCombo");
        if (strokeStyleCombo != null)
        {
            strokeStyleCombo.SelectedIndex = 0; // Solid
        }

        var opacitySpin = this.FindControl<NumericUpDown>("GenericOpacitySpin");
        var alphaProp = _drawing.GetType().GetProperty("Alpha", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

        _resetPending = true;
        if (_strokeOpacity == null && _drawing.Color != defaultColor) _drawing.Color = defaultColor;
        _drawing.Thickness = DrawingThemeContext.DefaultStrokeThickness;
        if (strokeProp != null && strokeProp.CanWrite)
        {
            strokeProp.SetValue(_drawing, DrawingStrokeStyle.Solid);
        }

        if (_strokeOpacity != null)
        {
            _strokeOpacity.Reset(defaultColor);
        }
        else if (alphaProp != null && alphaProp.CanWrite)
        {
            if (alphaProp.PropertyType == typeof(byte)) alphaProp.SetValue(_drawing, (byte)100);
            else if (alphaProp.PropertyType == typeof(int)) alphaProp.SetValue(_drawing, 100);

            if (opacitySpin != null)
            {
                opacitySpin.Value = (decimal)Math.Clamp(Math.Round(100.0 / 2.55), 1.0, 100.0);
            }
        }
        else if (opacitySpin != null)
        {
            opacitySpin.Value = 100m;
        }

        RedrawPreview?.Invoke();
    }

    /// <summary>
    /// Commits the current settings without closing the dialog, then notifies the caller (via
    /// <see cref="_onApply"/>) so it can persist and redraw -- the same effect OK has, minus the
    /// close, so the user can preview several changes on the live chart before deciding OK/Cancel.
    /// </summary>
    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        if (_drawing == null || _isBusyOrUnavailable) return;

        try
        {
            if (!ApplyCurrentSettingsToModel()) return;
            if (!CommitSettings(retry: true))
            {
                if (_restoredDuringCommit)
                {
                    Close((DrawingSettingsResult?)DrawingSettingsResult.None);
                    return;
                }
                RestoreSettings();
                ReloadColorControls();
                BeginSettingsEdit();
                if (RetryAfterRestore) Close((DrawingSettingsResult?)DrawingSettingsResult.None);
                return;
            }
            _resetPending = false;
            _layerRevision = _layerService?.Revision;
            if (_restorePin != null || _restoreMainVisibleStart != null || _strokeOpacity != null)
            {
                _restorePin = null;
                _restoreMainVisibleStart = null;
                _pinnedAtOpen = _drawing.IsPinnedToChart;
                if (_drawing is IMainVisibleStartTrackable appliedTrackable)
                {
                    _mainVisibleStartAtOpen = appliedTrackable.TrackMainVisibleStart;
                    _mainVisibleStartOffsetAtOpen = appliedTrackable.MainVisibleStartBarOffset;
                    if (appliedTrackable is IMainVisibleStartFrameTool appliedFrame)
                    {
                        _mainVisibleStartEndTargetAtOpen = appliedFrame.MainVisibleStartEndTarget;
                    }
                }
                else
                {
                    _mainVisibleStartAtOpen = false;
                }
                _strokeOpacity?.Accept();
            }
            _viewModel?.TakeSnapshot();
            // The accepted target may be replaced when the next transaction refreshes the tab.
            try
            {
                _onApply?.Invoke(_drawing);
            }
            finally
            {
                BeginSettingsEdit();
            }
            if (RetryAfterRestore)
            {
                Close((DrawingSettingsResult?)DrawingSettingsResult.None);
                return;
            }
            UpdateMainVisibleStartUiState();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DrawingSettingsDialog apply error: {ex.Message}");
            if (_restoredDuringCommit || RetryAfterRestore)
            {
                _resetPending = false;
                Close((DrawingSettingsResult?)DrawingSettingsResult.None);
                return;
            }
            RestoreSettings();
            ReloadColorControls();
        }
    }

    private abstract class StrokeOpacityEditor
    {
        protected const int FullPercent = 100;
        private readonly NumericUpDown _spin;
        protected readonly ColorPicker _picker;
        protected Color _stroke;
        protected decimal _display;
        protected bool _edited;
        private string? _invalidText;
        private TextBox? _textEditor;

        protected StrokeOpacityEditor(NumericUpDown spin, ColorPicker picker)
        {
            _spin = spin;
            _picker = picker;
            picker.IsAlphaEnabled = false;
            picker.IsAlphaVisible = false;
            spin.Minimum = 0;
            spin.Increment = 1;

            // ValueChanged alone cannot distinguish retyping a rounded zero from a no-op.
            spin.AddHandler(InputElement.TextInputEvent, (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Text)) MarkEdited();
            }, RoutingStrategies.Tunnel);
            spin.AddHandler(Spinner.SpinEvent, (_, _) => MarkEdited(), RoutingStrategies.Bubble, true);
            spin.TemplateApplied += (_, args) =>
            {
                if (args.NameScope.Find<TextBox>("PART_TextBox") is not { } editor) return;
                _textEditor = editor;
                editor.PastingFromClipboard += (_, _) => MarkEdited();
                editor.CuttingToClipboard += (_, _) => MarkEdited();
                editor.AddHandler(InputElement.KeyDownEvent, (_, e) =>
                {
                    if (e.Key is Key.Back or Key.Delete) MarkEdited();
                    if (e.Key == Key.Enter) RememberInvalid(editor.Text);
                }, RoutingStrategies.Tunnel);
                // NumericUpDown may restore the previous value when focus leaves its editor.
                editor.LostFocus += (_, _) => RememberInvalid(editor.Text);
            };
        }

        private void MarkEdited()
        {
            _edited = true;
            _invalidText = null;
        }

        private static bool TryPercent(string? text, out int value) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value)
            && value is >= 0 and <= FullPercent;

        private void RememberInvalid(string? text)
        {
            if (!TryPercent(text, out _)) _invalidText = text ?? string.Empty;
        }

        public abstract void Accept();
        public abstract void Reset(Color theme);
        public abstract void Apply(int percent);

        protected void Display(decimal alpha)
        {
            _display = Math.Round(alpha * FullPercent / byte.MaxValue, MidpointRounding.ToEven);
            _spin.Value = _display;
            _edited = false;
            _invalidText = null;
        }

        protected void ResetInput()
        {
            MarkEdited();
            _spin.Value = FullPercent;
            _spin.Text = FullPercent.ToString(CultureInfo.CurrentCulture);
        }

        public bool TryRead(out int percent)
        {
            percent = 0;
            if (_invalidText != null || !TryPercent(_spin.Text, out percent)
                || _spin.Value is not decimal value || value != percent)
            {
                // Focusing the spin can normalize Text. Restore the rejected input last.
                if (_textEditor != null) _textEditor.Focus();
                else _spin.Focus();
                if (_invalidText != null)
                {
                    _spin.Text = _invalidText;
                    if (_textEditor != null) _textEditor.Text = _invalidText;
                }
                return false;
            }
            return true;
        }
    }

    private sealed class GeneralStrokeOpacityEditor : StrokeOpacityEditor
    {
        private readonly IChartObject _drawing;

        public GeneralStrokeOpacityEditor(IChartObject drawing, NumericUpDown spin, ColorPicker picker)
            : base(spin, picker)
        {
            _drawing = drawing;
            Accept();
        }

        public override void Accept()
        {
            _stroke = _drawing.Color;
            _picker.Color = _stroke;
            Display(_stroke.A);
        }

        public override void Reset(Color theme)
        {
            var opaque = Color.FromRgb(theme.R, theme.G, theme.B);
            if (_drawing.Color != opaque) _drawing.Color = opaque;
            ResetInput();
        }

        public override void Apply(int percent)
        {
            var rgb = _picker.Color;
            byte alpha = _edited || percent != _display
                ? (byte)Math.Round((decimal)byte.MaxValue * percent / FullPercent, MidpointRounding.ToEven)
                : _stroke.A;
            var color = Color.FromArgb(alpha, rgb.R, rgb.G, rgb.B);
            if (_drawing.Color != color) _drawing.Color = color;
        }
    }

    private sealed class InformationOpacityEditor : StrokeOpacityEditor
    {
        private readonly InformationObject _info;
        private int _border;

        public InformationOpacityEditor(InformationObject info, NumericUpDown spin, ColorPicker picker)
            : base(spin, picker)
        {
            _info = info;
            Accept();
        }

        public override void Accept()
        {
            _stroke = _info.Color;
            _picker.Color = _stroke;
            _border = _info.BorderOpacity;
            Display(Math.Round((decimal)_stroke.A * _border / FullPercent, MidpointRounding.ToEven));
        }

        public override void Reset(Color theme)
        {
            _info.Color = Color.FromRgb(theme.R, theme.G, theme.B);
            _info.BorderOpacity = FullPercent;
            ResetInput();
        }

        public override void Apply(int percent)
        {
            var rgb = _picker.Color;
            var color = Color.FromArgb(_stroke.A, rgb.R, rgb.G, rgb.B);
            if (_edited || percent != _display)
            {
                _info.Color = Color.FromRgb(rgb.R, rgb.G, rgb.B);
                _info.BorderOpacity = percent;
            }
            else if (color.ToUInt32() == 0 && color != _stroke)
            {
                // A zero ARGB is the workspace's unset-color sentinel.
                _info.Color = Colors.Black;
                _info.BorderOpacity = 0;
            }
            else
            {
                _info.Color = color;
                _info.BorderOpacity = _border;
            }
        }
    }

    private void SetMainVisibleStartReason(string? reason)
    {
        if (this.FindControl<TextBlock>("MainVisibleStartReasonText") is not { } reasonText) return;
        reasonText.Text = reason ?? string.Empty;
        reasonText.IsVisible = !string.IsNullOrEmpty(reason);
    }

    private void UpdateMainVisibleStartUiState()
    {
        if (_drawing is not IMainVisibleStartTrackable trackable) return;
        var mainCheck = this.FindControl<CheckBox>("MainVisibleStartCheck");
        var pinCheck = this.FindControl<CheckBox>("PinToChartCheck");
        if (mainCheck == null) return;

        bool pendingScreen = _isPinnedByLayer || (pinCheck?.IsChecked == true);
        bool wantMain = mainCheck.IsChecked == true;
        bool isPrototype = DrawingToolPresetService.IsPrototype(_drawing);
        var panelTransform = _transformResolver?.Invoke(_originalPanel);

        var status = DrawingViewportRangeResolver.ValidateEligibility(
            _drawing, _candles, pendingScreen, _eligibilityContext, panelTransform, isPrototype, forActivation: !trackable.TrackMainVisibleStart);

        var offsetSpin = this.FindControl<NumericUpDown>("MainVisibleStartOffsetSpin");
        var endTargetCombo = this.FindControl<ComboBox>("MainVisibleStartEndTargetCombo");
        int currentOffset = offsetSpin?.Value is decimal decOffset
            ? StockAnalyzer.Core.Drawing.DrawingStoredOptions.ClampMainVisibleStartBarOffset((int)Math.Round(decOffset))
            : _mainVisibleStartOffsetAtOpen;
        var currentEndTarget = _drawing is IMainVisibleStartFrameTool && endTargetCombo?.SelectedIndex == 1
            ? StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary
            : StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.StartBoundary;

        if (status == MainVisibleStartStatus.Eligible
            && !isPrototype
            && (wantMain || trackable.TrackMainVisibleStart)
            && _candles != null
            && panelTransform != null)
        {
            DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(
                _drawing, _candles, panelTransform, _pinnedAtOpen || _isPinnedByLayer, null, out var liveWindow, _eligibilityContext,
                trackOverride: wantMain,
                barOffsetOverride: currentOffset,
                endTargetOverride: currentEndTarget);
            status = liveWindow.Status;
        }

        var layer = _layerService?.GetLayerForObject(_drawing.Id);
        bool editBlocked = _drawing.IsLocked || Drawing.Serialization.DrawingDocumentCodec.IsGroupMember(_drawing) || layer?.IsEditLocked == true;

        // Keep OFF available whenever tracking is active/checked (even if eligibility was lost), unless edit-locked or grouped.
        mainCheck.IsEnabled = !editBlocked && (wantMain || _mainVisibleStartAtOpen || status == MainVisibleStartStatus.Eligible);

        if (offsetSpin != null) offsetSpin.IsEnabled = !editBlocked;
        if (endTargetCombo != null) endTargetCombo.IsEnabled = !editBlocked;

        if (this.FindControl<StockAnalyzer.Avalonia.Views.Controls.HelpTip>("MainVisibleStartHelpTip") is { } helpTip)
        {
            if (wantMain)
            {
                string offsetLabel = currentOffset == 0
                    ? "s"
                    : currentOffset > 0
                        ? $"s + {currentOffset}"
                        : $"s - {Math.Abs(currentOffset)}";
                if (_drawing is IMainVisibleStartFrameTool)
                {
                    string frameKey = currentEndTarget == StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary
                        ? "Drawing_MainVisibleStart_Summary_On_Frame_EndBoundary"
                        : "Drawing_MainVisibleStart_Summary_On_Frame_StartBoundary";
                    helpTip.Text = string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        Services.LocalizationManager.Instance.Get(frameKey),
                        offsetLabel);
                }
                else
                {
                    helpTip.Text = string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        Services.LocalizationManager.Instance.Get("Drawing_MainVisibleStart_Summary_On_OnePoint"),
                        offsetLabel);
                }
            }
            else
            {
                string summaryKey = pendingScreen
                    ? "Drawing_MainVisibleStart_Summary_Off_Pinned"
                    : "Drawing_MainVisibleStart_Summary_Off_Unpinned";
                helpTip.Text = Services.LocalizationManager.Instance.Get(summaryKey);
            }
        }

        if (status != MainVisibleStartStatus.Eligible)
        {
            SetMainVisibleStartReason(DrawingPlacementPolicy.GetLocalizedReason(status));
        }
        else
        {
            SetMainVisibleStartReason(null);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_resetPending) RestoreSettings();
        if (_coordinator != null && _activeToken.HasValue)
        {
            _coordinator.Cancel(_activeToken.Value);
            _activeToken = null;
        }
        base.OnClosed(e);
    }
}

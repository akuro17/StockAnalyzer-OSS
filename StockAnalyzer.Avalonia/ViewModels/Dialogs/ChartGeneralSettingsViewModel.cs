using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Rendering;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>
/// ViewModel for the Global Chart Settings page.
/// Implements deterministic change management with Rx-based throttling.
/// </summary>
public partial class ChartGeneralSettingsViewModel : BaseChartSettingsViewModel
{
    public override string TitleKey => "Settings_Chart";
    public override string IconKey => "SettingsChartIcon";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private bool _crosshairLabelVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private float _ghostProjectionFontSize = 12.0f;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private bool _showGhostLabelsOnHoverOnly = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private bool _showFloatingTooltip = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private float _topMargin = 0f;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private float _bottomMargin = 30f;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private float _rightMargin = 65f;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private bool _isSubWindowVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private bool _enableExtendedLookbackForIndicators = false;

    public IReadOnlyList<ComparisonMemberEditor> ComparisonMembers { get; private set; } = Array.Empty<ComparisonMemberEditor>();

    private void OnComparisonChanged()
    {
        OnPropertyChanged(nameof(ComparisonMembers));
        OnPropertyChanged(nameof(IsModified));
    }

    public override bool IsModified
    {
        get
        {
            return !ComparisonMembers.Select(m => m.Value).SequenceEqual(Snapshot.ComparisonSeries) ||
                   CrosshairLabelVisible != Snapshot.CrosshairLabelVisible ||
                   Math.Abs(GhostProjectionFontSize - Snapshot.GhostProjectionFontSize) > 0.01f ||
                   ShowGhostLabelsOnHoverOnly != Snapshot.ShowGhostLabelsOnHoverOnly ||
                   ShowFloatingTooltip != Snapshot.ShowFloatingTooltip ||
                   Math.Abs(TopMargin - Snapshot.TopMargin) > 0.01f ||
                   Math.Abs(BottomMargin - Snapshot.BottomMargin) > 0.01f ||
                   Math.Abs(RightMargin - Snapshot.RightMargin) > 0.01f ||
                   IsSubWindowVisible != Snapshot.IsSubWindowVisible ||
                   EnableExtendedLookbackForIndicators != Snapshot.EnableExtendedLookbackForIndicators;
        }
    }

    public ChartGeneralSettingsViewModel(IChartSettingsManager settingsManager, ILogger<ChartGeneralSettingsViewModel>? logger = null)
        : base(settingsManager, logger)
    {
    }

    // Design-time constructor
    public ChartGeneralSettingsViewModel()
        : base(null!, null)
    {
        Snapshot = new GlobalChartSettings();
        LoadFromSettings(Snapshot);
    }

    protected override void LoadFromSettings(GlobalChartSettings settings)
    {
        ComparisonMembers = settings.ComparisonSeries.Select(item => new ComparisonMemberEditor(item, OnComparisonChanged)).ToArray();
        OnPropertyChanged(nameof(ComparisonMembers));
        _crosshairLabelVisible = settings.CrosshairLabelVisible;
        _ghostProjectionFontSize = settings.GhostProjectionFontSize;
        _showGhostLabelsOnHoverOnly = settings.ShowGhostLabelsOnHoverOnly;
        _showFloatingTooltip = settings.ShowFloatingTooltip;
        _topMargin = settings.TopMargin;
        _bottomMargin = settings.BottomMargin;
        _rightMargin = settings.RightMargin;
        _isSubWindowVisible = settings.IsSubWindowVisible;
        _enableExtendedLookbackForIndicators = settings.EnableExtendedLookbackForIndicators;

        OnPropertyChanged(nameof(CrosshairLabelVisible));
        OnPropertyChanged(nameof(GhostProjectionFontSize));
        OnPropertyChanged(nameof(ShowGhostLabelsOnHoverOnly));
        OnPropertyChanged(nameof(ShowFloatingTooltip));
        OnPropertyChanged(nameof(TopMargin));
        OnPropertyChanged(nameof(BottomMargin));
        OnPropertyChanged(nameof(RightMargin));
        OnPropertyChanged(nameof(IsSubWindowVisible));
        OnPropertyChanged(nameof(EnableExtendedLookbackForIndicators));
        OnPropertyChanged(nameof(IsModified));
    }

    protected override GlobalChartSettings CreateSettings()
    {
        return Snapshot with
        {
            ComparisonSeries = ComparisonMembers.Select(m => m.Value).ToList(),
            CrosshairLabelVisible = CrosshairLabelVisible,
            GhostProjectionFontSize = Math.Clamp(GhostProjectionFontSize, ChartSettingsConstants.MinDrawingFontSize, ChartSettingsConstants.MaxDrawingFontSize),
            ShowGhostLabelsOnHoverOnly = ShowGhostLabelsOnHoverOnly,
            ShowFloatingTooltip = ShowFloatingTooltip,
            TopMargin = (float)Math.Clamp(TopMargin, 0f, 200f),
            BottomMargin = (float)Math.Clamp(BottomMargin, 0f, 200f),
            RightMargin = (float)Math.Clamp(RightMargin, 0f, 200f),
            IsSubWindowVisible = IsSubWindowVisible,
            EnableExtendedLookbackForIndicators = EnableExtendedLookbackForIndicators
        };
    }
}

/// <summary>Keeps incomplete color edits in the editor; publishes only valid opaque RGB or the palette default.</summary>
public sealed class ComparisonMemberEditor : ObservableObject
{
    private readonly Action _changed;
    private string _draft;
    public ComparisonSeriesSettingItem Value { get; private set; }
    public string Symbol => Value.Symbol;
    public bool ColorInvalid { get; private set; }
    public ComparisonMemberEditor(ComparisonSeriesSettingItem value, Action changed)
    {
        Value = value;
        _draft = value.Color ?? string.Empty;
        _changed = changed;
    }
    public string Color
    {
        get => _draft;
        set
        {
            if (!SetProperty(ref _draft, value ?? string.Empty)) return;
            string? color = null;
            bool invalid = false;
            if (_draft.Length != 0)
            {
                if (ChartBackgroundSpec.TryParse(_draft, out var rgb) && rgb.IsCustomOpaqueHex) color = rgb.UppercaseHex;
                else invalid = true;
            }
            ColorInvalid = invalid;
            OnPropertyChanged(nameof(ColorInvalid));
            if (!invalid && Value.Color != color) { Value = Value with { Color = color }; _changed(); }
        }
    }
    public bool Visible
    {
        get => Value.Visible;
        set
        {
            if (value == Value.Visible) return;
            Value = Value with { Visible = value };
            OnPropertyChanged();
            _changed();
        }
    }
}

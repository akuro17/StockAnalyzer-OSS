using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>
/// ViewModel for the per-object Drawing Settings Dialog.
/// Manages property snapshotting, rollback on cancel, change tracking, and dialog commands.
/// Distinct from global DrawingSettingsViewModel (which configures chart-wide drawing defaults).
/// </summary>
public sealed class DistributionSettingsDraft : ObservableObject
{
    private DistributionOverlayFlags _flags;
    private bool _details, _kde, _stats;
    private decimal _trim, _confidence;
    private int _preset, _mode;
    private DistributionReferenceLineMode _referenceLineMode;
    private RangeStatsBoxPlacement _statsPlacement;
    private uint? _statsFontColorArgb;
    private uint? _statsBackgroundColorArgb;
    private List<StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord> _metricLayout;
    public DistributionSettingsDraft(DistributionRangeObject d) => ResetFrom(d);

    public void ResetFrom(DistributionRangeObject d)
    {
        (_flags, _details, _kde, _stats, _trim, _confidence, _mode, _referenceLineMode, _statsPlacement, _statsFontColorArgb, _statsBackgroundColorArgb) =
            (d.OverlayFlags, d.ShowExtendedStatistics, d.IncludeKde, d.ShowStatsLabel, d.TrimFraction, d.TailConfidence, (int)d.DataMode, d.ReferenceLineMode, d.StatsPlacement, d.StatsFontColorArgb, d.StatsBackgroundColorArgb);
        _preset = 0;
        _metricLayout = CanvasMetricLayoutHelper.NormalizeLayout(d.MetricLayout, DistributionRangeValues.CanvasCatalog);
        OnPropertyChanged(string.Empty);
    }
    public int PresetIndex
    {
        get => _preset;
        set
        {
            if (value == _preset || value < 0 || value > 3) return;
            _preset = value;
            if (value != 0)
                (_flags, _details, _kde, _stats) = value switch
                { 1 => (DistributionOverlayFlags.None, false, true, true), 2 => ((DistributionOverlayFlags)7, true, true, true),
                  _ => ((DistributionOverlayFlags)14, true, false, true) };
            OnPropertyChanged(string.Empty);
        }
    }
    public void ManualChange()
    {
        if (_preset == 0) return;
        _preset = 0; OnPropertyChanged(nameof(PresetIndex));
    }
    private void Edit<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name)) ManualChange();
    }
    private void Flag(DistributionOverlayFlags f, bool on, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        var next = on ? _flags | f : _flags & ~f;
        if (next == _flags) return; _flags = next; OnPropertyChanged(name); ManualChange();
    }
    public int ModeIndex { get => _mode; set { if (value != _mode) { Edit(ref _mode, value); OnPropertyChanged(nameof(ReturnMode)); } } }
    public bool ReturnMode => ModeIndex != (int)DistributionDataMode.Price;
    public bool IncludeKde { get => _kde; set => Edit(ref _kde, value); }
    public bool ShowStatsLabel { get => _stats; set => Edit(ref _stats, value); }
    public bool Details { get => _details; set => Edit(ref _details, value); }
    public decimal Trim { get => _trim; set => Edit(ref _trim, Math.Clamp(value, DistributionRangeParameters.MinTrimFraction, DistributionRangeParameters.MaxTrimFraction)); }
    public decimal Confidence { get => _confidence; set => Edit(ref _confidence, Math.Clamp(value, DistributionRangeParameters.MinTailConfidence, DistributionRangeParameters.MaxTailConfidence)); }
    public bool Robust { get => (_flags & DistributionOverlayFlags.RobustLocations) != 0; set => Flag(DistributionOverlayFlags.RobustLocations, value); }
    public bool Tails { get => (_flags & DistributionOverlayFlags.TailLines) != 0; set => Flag(DistributionOverlayFlags.TailLines, value); }
    public bool Marker { get => (_flags & DistributionOverlayFlags.ZScoreMarker) != 0; set => Flag(DistributionOverlayFlags.ZScoreMarker, value); }
    public bool Cdf { get => (_flags & DistributionOverlayFlags.CdfCurve) != 0; set => Flag(DistributionOverlayFlags.CdfCurve, value); }
    public DistributionReferenceLineMode ReferenceLineMode
    {
        get => _referenceLineMode;
        set
        {
            if (SetProperty(ref _referenceLineMode, value))
            {
                OnPropertyChanged(nameof(ReferenceLineModeIndex));
            }
        }
    }
    public int ReferenceLineModeIndex
    {
        get => (int)_referenceLineMode;
        set
        {
            if (Enum.IsDefined(typeof(DistributionReferenceLineMode), value))
            {
                ReferenceLineMode = (DistributionReferenceLineMode)value;
            }
        }
    }
    public RangeStatsBoxPlacement StatsPlacement
    {
        get => _statsPlacement;
        set
        {
            if (Enum.IsDefined(value) && SetProperty(ref _statsPlacement, value))
            {
                OnPropertyChanged(nameof(StatsPlacementIndex));
            }
        }
    }
    public int StatsPlacementIndex
    {
        get => (int)_statsPlacement;
        set
        {
            if (Enum.IsDefined(typeof(RangeStatsBoxPlacement), value))
            {
                StatsPlacement = (RangeStatsBoxPlacement)value;
            }
        }
    }
    public uint? StatsFontColorArgb
    {
        get => _statsFontColorArgb;
        set => SetProperty(ref _statsFontColorArgb, value);
    }
    public uint? StatsBackgroundColorArgb
    {
        get => _statsBackgroundColorArgb;
        set => SetProperty(ref _statsBackgroundColorArgb, value);
    }
    public IReadOnlyList<StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord> MetricLayout => _metricLayout;
    public void SetMetricLayout(IReadOnlyList<StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord> items)
        => _metricLayout = CanvasMetricLayoutHelper.NormalizeLayout(items, DistributionRangeValues.CanvasCatalog);
    public void Commit(DistributionRangeObject d) => Commit(d, d.GetParameters());

    internal void Commit(DistributionRangeObject d, DistributionRangeParameters parameters, int? targetRangeBars = null)
        => d.ApplySettings(parameters with { IncludeKde = _kde, OverlayFlags = _flags, ShowExtendedStatistics = _details,
            TrimFraction = _trim, TailConfidence = _confidence }, _stats, targetRangeBars, _referenceLineMode, _metricLayout,
            _statsPlacement, _statsFontColorArgb, _statsBackgroundColorArgb, applyStatsStyle: true);
}

public sealed class RegimeSettingsDraft : ObservableObject
{
    private RegimeCardSection _sections;
    private MultipleTestingMethod _method;
    private int _annual, _preset;
    private RangeStatsBoxPlacement _statsPlacement;
    private uint? _statsFontColorArgb;
    private uint? _statsBackgroundColorArgb;
    private List<StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord> _metricLayout;
    internal RegimeSettingsDraft(RangeRegimeDiagnosticCardObject card) => ResetFrom(card);

    internal void ResetFrom(RangeRegimeDiagnosticCardObject card)
    {
        (_sections, _method, _annual, _statsPlacement, _statsFontColorArgb, _statsBackgroundColorArgb) =
            (card.VisibleSections, card.PAdjustMethod, card.PeriodsPerYear, card.StatsPlacement, card.StatsFontColorArgb, card.StatsBackgroundColorArgb);
        _preset = 0;
        _metricLayout = CanvasMetricLayoutHelper.NormalizeLayout(card.MetricLayout, RangeRegimeDiagnosticCardValues.CanvasCatalog);
        OnPropertyChanged(string.Empty);
    }
    public decimal MinAnnual => RangeRegimeDiagnosticCardValues.MinPeriodsPerYear;
    public decimal MaxAnnual => RangeRegimeDiagnosticCardValues.MaxPeriodsPerYear;
    public int Annual { get => _annual; set { if (SetProperty(ref _annual, Math.Clamp(value, RangeRegimeDiagnosticCardValues.MinPeriodsPerYear, RangeRegimeDiagnosticCardValues.MaxPeriodsPerYear))) Manual(); } }
    public int MethodIndex
    {
        get => _method == MultipleTestingMethod.Holm ? 0 : 1;
        set { if (value is 0 or 1 && SetProperty(ref _method, value == 0 ? MultipleTestingMethod.Holm : MultipleTestingMethod.BenjaminiYekutieli)) Manual(); }
    }
    public bool Normality { get => (_sections & RegimeCardSection.NormalityAndMean) != 0; set => SetFlag(RegimeCardSection.NormalityAndMean, value); }
    public bool Serial { get => (_sections & RegimeCardSection.Autocorrelation) != 0; set => SetFlag(RegimeCardSection.Autocorrelation, value); }
    public bool Risk { get => (_sections & RegimeCardSection.RiskAndJumps) != 0; set => SetFlag(RegimeCardSection.RiskAndJumps, value); }
    public int PresetIndex
    {
        get => _preset;
        set
        {
            if (value is < 0 or > 3 || value == _preset) return;
            _preset = value;
            if (value != 0) _sections = value switch { 1 => 0, 2 => RegimeCardSection.NormalityAndMean | RegimeCardSection.Autocorrelation, _ => RangeRegimeDiagnosticCardValues.SectionMask };
            if (value > 1) _method = MultipleTestingMethod.Holm;
            OnPropertyChanged(string.Empty);
        }
    }
    public RangeStatsBoxPlacement StatsPlacement
    {
        get => _statsPlacement;
        set
        {
            if (Enum.IsDefined(value) && SetProperty(ref _statsPlacement, value))
            {
                OnPropertyChanged(nameof(StatsPlacementIndex));
            }
        }
    }
    public int StatsPlacementIndex
    {
        get => (int)_statsPlacement;
        set
        {
            if (Enum.IsDefined(typeof(RangeStatsBoxPlacement), value))
            {
                StatsPlacement = (RangeStatsBoxPlacement)value;
            }
        }
    }
    public uint? StatsFontColorArgb
    {
        get => _statsFontColorArgb;
        set => SetProperty(ref _statsFontColorArgb, value);
    }
    public uint? StatsBackgroundColorArgb
    {
        get => _statsBackgroundColorArgb;
        set => SetProperty(ref _statsBackgroundColorArgb, value);
    }
    public IReadOnlyList<StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord> MetricLayout => _metricLayout;
    public void SetMetricLayout(IReadOnlyList<StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord> items)
        => _metricLayout = CanvasMetricLayoutHelper.NormalizeLayout(items, RangeRegimeDiagnosticCardValues.CanvasCatalog);
    private void Manual() { if (_preset != 0) { _preset = 0; OnPropertyChanged(nameof(PresetIndex)); } }
    private void SetFlag(RegimeCardSection flag, bool selected, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (SetProperty(ref _sections, selected ? _sections | flag : _sections & ~flag, property)) Manual();
    }
    public void Commit(RangeRegimeDiagnosticCardObject card)
        => card.ApplySettings(_annual, _sections, _method, _metricLayout, _statsPlacement, _statsFontColorArgb, _statsBackgroundColorArgb, applyStatsStyle: true);
}

public partial class DrawingObjectSettingsViewModel : ObservableObject
{
    private readonly Action<IChartObject>? _onApply;
    private readonly Dictionary<string, object?> _snapshot = new();
    private readonly List<PropertyInfo> _trackableProperties = new();

    public IChartObject Drawing { get; }
    public DistributionSettingsDraft? DistributionDraft { get; }
    public RegimeSettingsDraft? RegimeDraft { get; }
    public bool IsRegimeCard => RegimeDraft != null;

    public string Title => DrawingObjectDisplayNameHelper.GetDisplayName(Drawing);

    [ObservableProperty]
    private IReadOnlyCollection<string> _hiddenParameterTags = Array.Empty<string>();

    [ObservableProperty]
    private bool _isModified;

    public event Action<DrawingSettingsResult>? CloseRequested;

    public DrawingObjectSettingsViewModel(IChartObject drawing, Action<IChartObject>? onApply = null)
    {
        Drawing = drawing ?? throw new ArgumentNullException(nameof(drawing));
        _onApply = onApply;
        if (drawing is DistributionRangeObject d) DistributionDraft = new(d);
        if (drawing is RangeRegimeDiagnosticCardObject card) RegimeDraft = new(card);

        InitializeTrackableProperties();
        TakeSnapshot();
    }

    private void InitializeTrackableProperties()
    {
        var type = Drawing.GetType();
        var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.CanRead && p.CanWrite)
                        .OrderBy(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyOrderAttribute>()?.Order ?? 0);

        foreach (var p in props)
        {
            if (DrawingParameterTags.IgnoredPropertyNames.Contains(p.Name))
            {
                continue;
            }
            if (p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() != null)
            {
                continue;
            }
            _trackableProperties.Add(p);
        }
    }

    public void TakeSnapshot()
    {
        _snapshot.Clear();
        foreach (var prop in _trackableProperties)
        {
            try
            {
                var val = prop.GetValue(Drawing);
                _snapshot[prop.Name] = CloneValue(val);
            }
            catch { }
        }
        UpdateIsModified();
    }

    public void Rollback()
    {
        foreach (var prop in _trackableProperties)
        {
            if (_snapshot.TryGetValue(prop.Name, out var originalValue))
            {
                try
                {
                    prop.SetValue(Drawing, CloneValue(originalValue));
                }
                catch { }
            }
        }
        ResetDraftsFromDrawing();
        UpdateIsModified();
    }

    internal void ResetDraftsFromDrawing()
    {
        if (Drawing is DistributionRangeObject d) DistributionDraft?.ResetFrom(d);
        if (Drawing is RangeRegimeDiagnosticCardObject card) RegimeDraft?.ResetFrom(card);
    }

    public void UpdateIsModified()
    {
        bool modified = false;
        foreach (var prop in _trackableProperties)
        {
            if (_snapshot.TryGetValue(prop.Name, out var originalValue))
            {
                var currentValue = prop.GetValue(Drawing);
                if (!AreValuesEqual(originalValue, currentValue))
                {
                    modified = true;
                    break;
                }
            }
        }
        IsModified = modified;
    }

    private static object? CloneValue(object? val)
    {
        if (val == null) return null;

        var type = val.GetType();
        if (type.IsValueType || type == typeof(string))
        {
            return val;
        }

        if (val is ICloneable cloneable)
        {
            return cloneable.Clone();
        }

        if (val is Array arr)
        {
            var copy = Array.CreateInstance(type.GetElementType()!, arr.Length);
            for (int i = 0; i < arr.Length; i++)
            {
                copy.SetValue(CloneValue(arr.GetValue(i)), i);
            }
            return copy;
        }

        if (val is System.Collections.IList list)
        {
            try
            {
                if (Activator.CreateInstance(type) is System.Collections.IList newList)
                {
                    foreach (var item in list)
                    {
                        newList.Add(CloneValue(item));
                    }
                    return newList;
                }
            }
            catch { }
        }

        return val;
    }

    private static bool AreValuesEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;

        if (a is Array arrA && b is Array arrB)
        {
            if (arrA.Length != arrB.Length) return false;
            for (int i = 0; i < arrA.Length; i++)
            {
                if (!AreValuesEqual(arrA.GetValue(i), arrB.GetValue(i))) return false;
            }
            return true;
        }

        if (a is System.Collections.IList listA && b is System.Collections.IList listB)
        {
            if (listA.Count != listB.Count) return false;
            for (int i = 0; i < listA.Count; i++)
            {
                if (!AreValuesEqual(listA[i], listB[i])) return false;
            }
            return true;
        }

        return Equals(a, b);
    }

    [RelayCommand]
    private void Apply()
    {
        UpdateIsModified();
        TakeSnapshot();
        _onApply?.Invoke(Drawing);
    }

    [RelayCommand]
    private void Ok()
    {
        UpdateIsModified();
        CloseRequested?.Invoke(DrawingSettingsResult.Changed);
    }

    [RelayCommand]
    private void Cancel()
    {
        Rollback();
        CloseRequested?.Invoke(DrawingSettingsResult.None);
    }

    [RelayCommand]
    private void Delete()
    {
        CloseRequested?.Invoke(DrawingSettingsResult.Deleted);
    }
}

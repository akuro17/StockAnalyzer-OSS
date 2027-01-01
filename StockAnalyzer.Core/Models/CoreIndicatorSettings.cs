using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.ObjectModel;

using StockAnalyzer.Core.Models.Confluence;
using StockAnalyzer.Core.Models.Rendering;

namespace StockAnalyzer.Core.Models;

public partial class CoreIndicatorSettings : ObservableObject
{
    /// <summary>
    /// Weight used for this indicator in the Signal Orchestrator (0.0 to 5.0).
    /// </summary>
    public double ConfluenceWeight { get; set; } = 1.0;
    public bool ShowSignals { get; set; } = false;

    /// <summary>
    /// Decorrelation group for this indicator to prevent multi-collinearity score inflation.
    /// </summary>
    public DecorrelationGroup ConfluenceGroup { get; set; } = DecorrelationGroup.None;

    public IndicatorType? TypeEnum { get; set; }
    public CoreIndicatorCategory Category { get; set; } = CoreIndicatorCategory.Other;
    [ObservableProperty]
    private bool _isEnabled = false;

    /// <summary>
    /// Specifies the price type to extract from candles when calculating from OHLCV data.
    /// Default is PriceType.Close.
    /// </summary>
    [ObservableProperty]
    private PriceType _priceSource = PriceType.Close;
    partial void OnPriceSourceChanged(PriceType value)
    {
        MathematicalVersion++;
        if (ParameterObject != null)
        {
            var prop = ParameterObject.GetType().GetProperty("PriceSource");
            if (prop != null && prop.CanWrite && prop.PropertyType == typeof(PriceType))
            {
                var curVal = (PriceType)prop.GetValue(ParameterObject)!;
                if (curVal != value)
                {
                    prop.SetValue(ParameterObject, value);
                }
            }
        }
        if (TypeEnum == IndicatorType.Price)
        {
            UpdateDisplayName();
        }
    }

    /// <summary>
    /// Optional upstream indicator ID whose output series is used as the input series for this indicator (Indicator on Indicator).
    /// If null or empty, the raw price series specified by PriceSource is used.
    /// </summary>
    [ObservableProperty]
    private string? _sourceIndicatorId;
    partial void OnSourceIndicatorIdChanged(string? value) => MathematicalVersion++;

    /// <summary>
    /// Optional per-edge output series name read from <see cref="SourceIndicatorId"/>.
    /// When null or empty, <see cref="Services.Analysis.AnalysisPipelineService"/> falls back to the upstream setting's <see cref="OutputSeriesName"/>.
    /// </summary>
    [ObservableProperty]
    private string? _sourceOutputSeriesName;
    partial void OnSourceOutputSeriesNameChanged(string? value) => MathematicalVersion++;

    /// <summary>
    /// Optional upstream indicator ID whose output series is used as dynamic periods/cycles for this indicator (Adaptive Modulation).
    /// </summary>
    [ObservableProperty]
    private string? _dynamicPeriodIndicatorId;
    partial void OnDynamicPeriodIndicatorIdChanged(string? value) => MathematicalVersion++;

    /// <summary>
    /// Optional per-edge output series name read from <see cref="DynamicPeriodIndicatorId"/>.
    /// When null or empty, <see cref="Services.Analysis.AnalysisPipelineService"/> falls back to the upstream setting's <see cref="OutputSeriesName"/>.
    /// </summary>
    [ObservableProperty]
    private string? _dynamicPeriodOutputSeriesName;
    partial void OnDynamicPeriodOutputSeriesNameChanged(string? value) => MathematicalVersion++;

    /// <summary>
    /// The time frame the indicator is calculated on (Same as Chart / Weekly / Monthly). Persisted as an integer; a workspace saved before this
    /// setting existed has no value and keeps <see cref="IndicatorTimeframe.SameAsChart"/>. Applies only where
    /// <see cref="Indicators.IndicatorTimeframePolicy.SupportsIndicatorTimeframe"/> is true; elsewhere it is reset by the normalisation.
    /// </summary>
    [ObservableProperty]
    private IndicatorTimeframe _timeframe = IndicatorTimeframe.SameAsChart;
    partial void OnTimeframeChanged(IndicatorTimeframe value)
    {
        MathematicalVersion++;
        UpdateDisplayName();
    }

    /// <summary>
    /// Selected output series name when this indicator produces multiple series (e.g. "Signal", "Histogram", "UpperBand").
    /// Defaults to IndicatorResult.MainSeriesName ("Main").
    /// </summary>
    [ObservableProperty]
    private string _outputSeriesName = Indicators.IndicatorResult.MainSeriesName;
    partial void OnOutputSeriesNameChanged(string value) => MathematicalVersion++;

    private CoreIndicatorParameterBase? _parameterObject;
    public CoreIndicatorParameterBase? ParameterObject
    {
        get => _parameterObject;
        set
        {
            if (_parameterObject != value)
            {
                if (_parameterObject != null)
                {
                    _parameterObject.PropertyChanged -= OnParameterChanged;
                }
                _parameterObject = value;
                if (_parameterObject != null)
                {
                    _parameterObject.PropertyChanged += OnParameterChanged;
                    var prop = _parameterObject.GetType().GetProperty("PriceSource");
                    if (prop != null && prop.PropertyType == typeof(PriceType))
                    {
                        var val = (PriceType)prop.GetValue(_parameterObject)!;
                        if (_priceSource != val)
                        {
                            _priceSource = val;
                            OnPropertyChanged(nameof(PriceSource));
                        }
                    }
                }
                OnPropertyChanged(nameof(ParameterObject));
                UpdateDisplayName();
            }
        }
    }

    private void OnParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "PriceSource" && sender != null)
        {
            var prop = sender.GetType().GetProperty("PriceSource");
            if (prop != null && prop.PropertyType == typeof(PriceType))
            {
                var val = (PriceType)prop.GetValue(sender)!;
                if (_priceSource != val)
                {
                    _priceSource = val;
                    OnPropertyChanged(nameof(PriceSource));
                }
            }
        }

        // Propagate change
        OnPropertyChanged(nameof(ParameterObject));
        UpdateDisplayName();
        MathematicalVersion++;
    }

    [ObservableProperty]
    private IndicatorColor _color = new(255, 255, 0, 0); // Red
    [ObservableProperty]
    private double _thickness = 1.5;
    /// <summary>
    /// Diameter in pixels of the dots an indicator draws besides its line (the Reversal / Update dots of the block chart overlays; no other indicator reads it).
    /// A visual-only setting: it never triggers a recalculation. A file saved before this setting existed has no value and keeps the default.
    /// </summary>
    [ObservableProperty]
    private double _dotSize = IndicatorDefaultConstants.BlockChartOverlayDefaultDotSize;
    [ObservableProperty]
    private CoreLineStyle _style = CoreLineStyle.Solid;

    /// <summary>
    /// Whether the primary series is visible when <see cref="SeriesColors"/> is empty (visual-only).
    /// </summary>
    [ObservableProperty]
    private bool _isMainSeriesVisible = true;

    /// <summary>
    /// Optional rendering primitive override for single-series indicators when <see cref="SeriesColors"/> is empty (visual-only).
    /// Null resolves to the indicator's legacy default style.
    /// </summary>
    [ObservableProperty]
    private SeriesPrimitiveType? _mainRenderPrimitive;

    [ObservableProperty]
    private int _offset = 0;
    partial void OnOffsetChanged(int value) => MathematicalVersion++;

    [ObservableProperty]
    private bool _useUpDownColors = false;
    [ObservableProperty]
    private IndicatorColor _upColor = new(255, 0, 255, 0); // Lime
    [ObservableProperty]
    private IndicatorColor _downColor = new(255, 255, 0, 0); // Red
    [ObservableProperty]
    private bool _isOverlay = true;

    [ObservableProperty]
    private string _id = Guid.NewGuid().ToString();

    /// <summary>
    /// Tracking version for mathematical parameters (Period, Offset, etc.).
    /// Incremented whenever a change occurs that requires a full re-calculation.
    /// Visual-only changes (Color, Thickness) do NOT increment this version.
    /// </summary>
    [ObservableProperty]
    private long _mathematicalVersion = 0;

    [ObservableProperty]
    private bool _useShortName = false;
    partial void OnUseShortNameChanged(bool value)
    {
        UpdateDisplayName();
    }

    [ObservableProperty]
    private string _displayName = string.Empty;
    public string ShortDisplayName { get; private set; } = string.Empty;

    /// <summary>
    /// Optional fixed minimum value for the indicator's vertical scale (e.g., 0 for RSI).
    /// If null, scaling is automatic based on data.
    /// </summary>
    [ObservableProperty]
    private decimal? _minValue;

    /// <summary>
    /// Optional fixed maximum value for the indicator's vertical scale (e.g., 100 for RSI).
    /// If null, scaling is automatic based on data.
    /// </summary>
    [ObservableProperty]
    private decimal? _maxValue;

    /// <summary>
    /// Optional panel group identifier for multi-oscillator overlay.
    /// When set, indicators with the same OverlayPanelId share a single sub-window panel.
    /// When null or empty, the indicator occupies its own independent panel.
    /// </summary>
    [ObservableProperty]
    private string? _overlayPanelId;

    /// <summary>
    /// When true, renders visual markers (triangles) at golden cross and dead cross
    /// points between the indicator's line series.
    /// </summary>
    [ObservableProperty]
    private bool _showCrossMarkers = false;

    /// <summary>
    /// When true, projects the indicator's latest value onto the Y-axis
    /// as a label rendered by the AxisLabelRenderer.
    /// </summary>
    [ObservableProperty]
    private bool _showAxisLabel = false;

    /// <summary>
    /// When true, sub-panel vertical auto-range calculations guarantee that zero (0.0) is included
    /// in the visible range (e.g. for histogram and center-line oscillators).
    /// </summary>
    [ObservableProperty]
    private bool _includeZeroBaseline = false;

    /// <summary>
    /// Configuration for individual series colors.
    /// If empty, the indicator uses the single 'Color' property and defaults.
    /// </summary>
    public ObservableCollection<SeriesColorConfig> SeriesColors { get; set; } = new();

    [property: System.Text.Json.Serialization.JsonIgnore]
    [ObservableProperty]
    private string? _errorMessage;

    public void UpdateDisplayName()
    {
        if (TypeEnum == IndicatorType.Price)
        {
            ShortDisplayName = PriceSource.ToString();
            OnPropertyChanged(nameof(ShortDisplayName));
            DisplayName = UseShortName ? PriceSource.ToString() : Indicators.PriceDataHelper.FormatPriceTypeLabel(PriceSource);
            return;
        }

        string shortName = TypeEnum.HasValue ? TypeEnum.Value.ToString() : "Unknown";
        string longName = TypeEnum.HasValue ? TypeEnum.Value.GetDescription() : "Unknown";

        // The frame label (" [W1]" / " [MN1]") is appended last, after the " (" -> "(" rewrite, so that rewrite never touches it.
        string frameLabel = TimeframeLabel();
        if (ParameterObject != null)
        {
            // ParameterObject.GetDisplayName(shortName) returns "SMA (20)"
            // Strict Version: Remove the space to get "SMA(20)"
            ShortDisplayName = ParameterObject.GetDisplayName(shortName).Replace(" (", "(") + frameLabel;
            DisplayName = UseShortName ? ShortDisplayName : ParameterObject.GetDisplayName(longName) + frameLabel;
        }
        else
        {
            ShortDisplayName = shortName + frameLabel;
            DisplayName = UseShortName ? ShortDisplayName : longName + frameLabel;
        }

        OnPropertyChanged(nameof(ShortDisplayName));
    }

    /// <summary>
    /// The legend suffix of a non-default indicator time frame: " [W1]" / " [MN1]", empty for Same as Chart or where the setting does not apply.
    /// The label text itself comes from the one shared definition (<see cref="Screener.ScreenerIndicatorSideConfig.FrameLabel"/>).
    /// </summary>
    private string TimeframeLabel()
    {
        if (Timeframe == IndicatorTimeframe.SameAsChart
            || TypeEnum is not { } type
            || !Indicators.IndicatorTimeframePolicy.SupportsIndicatorTimeframe(type, ParameterObject))
        {
            return string.Empty;
        }

        // The chart frame is irrelevant here: Weekly/Monthly map to W1/MN1 on their own.
        return Screener.ScreenerIndicatorSideConfig.FrameLabel(Timeframe.ToTimeFrame(TimeFrame.D1));
    }

    /// <summary>
    /// Gets the formatted display name honoring <see cref="UseShortName"/> (e.g. "SMA(20)" vs "Simple Moving Average (20)").
    /// </summary>
    public string GetFormattedDisplayName()
    {
        if (TypeEnum == IndicatorType.Price)
        {
            return UseShortName ? PriceSource.ToString() : Indicators.PriceDataHelper.FormatPriceTypeLabel(PriceSource);
        }

        if (UseShortName)
        {
            return !string.IsNullOrEmpty(ShortDisplayName) ? ShortDisplayName : (TypeEnum?.ToString() ?? "Unknown");
        }

        if (!string.IsNullOrEmpty(DisplayName) && DisplayName != TypeEnum?.ToString() && DisplayName != TypeEnum?.GetDescription())
        {
            return DisplayName;
        }

        string baseName = TypeEnum?.GetDescription() ?? (TypeEnum?.ToString() ?? "Unknown");
        return (ParameterObject != null ? ParameterObject.GetDisplayName(baseName) : baseName) + TimeframeLabel();
    }

    private static readonly System.Reflection.FieldInfo?[] SubscriberFields =
    {
        typeof(ObservableObject).GetField(nameof(PropertyChanged), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic),
        typeof(ObservableObject).GetField(nameof(PropertyChanging), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
    };

    /// <summary>
    /// MemberwiseClone copies the event delegate fields of <see cref="ObservableObject"/>, so a fresh copy would notify the subscribers of the
    /// original (e.g. the chart, which recalculates on every change) whenever the copy is edited. The fields are private to the base class and
    /// field-like events cannot be reset from a derived class, hence the reflection; a test guards that the fields still exist.
    /// </summary>
    private void DetachInheritedSubscribers()
    {
        foreach (var field in SubscriberFields)
        {
            field?.SetValue(this, null);
        }
    }

    public CoreIndicatorSettings Clone()
    {
        var savedDisplayName = DisplayName;
        var clone = (CoreIndicatorSettings)MemberwiseClone();
        clone.DetachInheritedSubscribers();
        clone.Id = Guid.NewGuid().ToString(); // Prevent duplicate ID crashes
        if (ParameterObject != null)
        {
            clone.ParameterObject = ParameterObject.Clone();
        }

        // OverlayPanelId is a string (immutable), so MemberwiseClone already copies it correctly.

        clone.SeriesColors = new ObservableCollection<SeriesColorConfig>();
        foreach (var sc in SeriesColors)
        {
            clone.SeriesColors.Add(sc.Duplicate());
        }

        clone.DisplayName = savedDisplayName;
        return clone;
    }

    /// <summary>
    /// Creates a deep-copy of the settings but PRESERVES the same Id and MathematicalVersion.
    /// Used for internal state caching/comparison where identity must be maintained.
    /// </summary>
    public CoreIndicatorSettings Snapshot()
    {
        var savedDisplayName = DisplayName;
        var snapshot = (CoreIndicatorSettings)MemberwiseClone();
        snapshot.DetachInheritedSubscribers();
        if (ParameterObject != null)
        {
            snapshot.ParameterObject = ParameterObject.Clone();
        }

        snapshot.SeriesColors = new ObservableCollection<SeriesColorConfig>();
        foreach (var sc in SeriesColors)
        {
            snapshot.SeriesColors.Add(sc.Duplicate());
        }

        snapshot.DisplayName = savedDisplayName;
        return snapshot;
    }
}

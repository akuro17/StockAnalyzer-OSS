using System;
using System.ComponentModel;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Parameters of the SMC Market Structure Shift (MSS with Displacement) flag indicator.
/// NEVER rename or move: the class name is the JSON type discriminator of the workspace.
/// </summary>
public class CoreSmcMssParameter : CoreIndicatorParameterBase
{
    private PatternDirectionMode _directionMode = PatternDirectionMode.Both;
    private decimal _zigZagThresholdPercent = PatternFlagParameterLimits.SmcZigZagDefault;
    private int _atrPeriod = PatternFlagParameterLimits.SmcAtrPeriodDefault;
    private decimal _displacementAtrMultiplier = PatternFlagParameterLimits.SmcDisplacementAtrMultiplierDefault;
    private decimal _displacementMinBodyRatio = PatternFlagParameterLimits.SmcDisplacementMinBodyRatioDefault;
    private bool _requireFvgForDisplacement = PatternFlagParameterLimits.SmcMssRequireFvgDefault;
    private bool _requireVolumeConfirmation = PatternFlagParameterLimits.SmcMssRequireVolumeDefault;
    private decimal _volumeMultiplier = PatternFlagParameterLimits.SmcMssVolumeMultiplierDefault;
    private int _signalPersistenceBars = PatternFlagParameterLimits.SmcSignalPersistenceDefault;

    [DisplayName("Direction Mode")]
    [Description("Both = bullish and bearish MSS set the flag. Bullish Only / Bearish Only = only that direction sets the flag; internal structural tracking always follows both sides.")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public PatternDirectionMode DirectionMode
    {
        get => _directionMode;
        set => SetProperty(ref _directionMode, value);
    }

    [DisplayName("ZigZag Threshold (%)")]
    [Description("Minimum percentage swing used by the underlying causal structure shift engine. Unit: percent of price.")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.ZigZagMin, PatternFlagParameterLimits.SmcZigZagMax)]
    public decimal ZigZagThresholdPercent
    {
        get => _zigZagThresholdPercent;
        set => SetProperty(ref _zigZagThresholdPercent, value);
    }

    [DisplayName("ATR Period")]
    [Description("Context-separated ATR lookback period used to measure displacement body expansion. Unit: bars.")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcAtrPeriodMin, PatternFlagParameterLimits.SmcAtrPeriodMax)]
    public int AtrPeriod
    {
        get => _atrPeriod;
        set => SetProperty(ref _atrPeriod, value);
    }

    [DisplayName("Displacement Body (ATR)")]
    [Description("Minimum candle body size as a multiple of context ATR(t - 1, AtrPeriod) required for displacement.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcDisplacementAtrMultiplierMin, PatternFlagParameterLimits.SmcDisplacementAtrMultiplierMax)]
    public decimal DisplacementAtrMultiplier
    {
        get => _displacementAtrMultiplier;
        set => SetProperty(ref _displacementAtrMultiplier, value);
    }

    [DisplayName("Displacement Min Body Ratio")]
    [Description("Minimum real body to full candle range ratio (|C - O| / (H - L)) required for displacement.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcDisplacementMinBodyRatioMin, PatternFlagParameterLimits.SmcDisplacementMinBodyRatioMax)]
    public decimal DisplacementMinBodyRatio
    {
        get => _displacementMinBodyRatio;
        set => SetProperty(ref _displacementMinBodyRatio, value);
    }

    [DisplayName("Require FVG for Displacement")]
    [Description("When on, requires a same-direction Fair Value Gap formed on bar t or bar t - 1 to confirm institutional displacement. The gap test uses the default thresholds of the FVG indicator and this indicator's ATR Period; it does not follow the settings of any separate FVG indicator.")]
    [Category("Trigger")]
    public bool RequireFvgForDisplacement
    {
        get => _requireFvgForDisplacement;
        set => SetProperty(ref _requireFvgForDisplacement, value);
    }

    [DisplayName("Require Volume Confirmation")]
    [Description("When on, the break bar needs a volume of at least VolumeMultiplier times the 20-bar average volume before it.")]
    [Category("Trigger")]
    public bool RequireVolumeConfirmation
    {
        get => _requireVolumeConfirmation;
        set => SetProperty(ref _requireVolumeConfirmation, value);
    }

    [DisplayName("Volume Multiplier")]
    [Description("Minimum break-bar volume as a multiple of the 20-bar average volume before it.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcVolumeMultiplierMin, PatternFlagParameterLimits.SmcVolumeMultiplierMax)]
    public decimal VolumeMultiplier
    {
        get => _volumeMultiplier;
        set => SetProperty(ref _volumeMultiplier, value);
    }

    [DisplayName("Signal Persistence (bars)")]
    [Description("The flag stays 1 for this many bars after the MSS bar (0 = signal bar only). Unit: bars.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcSignalPersistenceMin, PatternFlagParameterLimits.SmcSignalPersistenceMax)]
    public int SignalPersistenceBars
    {
        get => _signalPersistenceBars;
        set => SetProperty(ref _signalPersistenceBars, value);
    }

    public int ComputeRuntimeMinBars()
        => Math.Max(PatternSpecConstants.SmcMinBars, Math.Max(AtrPeriod + 3, PatternSpecConstants.VolumeAveragingBars + 1));

    public override string GetDisplayName(string type) => $"{type} ({ZigZagThresholdPercent}%)";

    public override int GetRequiredWarmupBars() => Math.Max(PatternFlagParameterLimits.WarmupBars, ComputeRuntimeMinBars());

    public override void Validate()
    {
        if (!Enum.IsDefined(DirectionMode)) throw new ArgumentOutOfRangeException(nameof(DirectionMode));
        ThrowIfOutOfRange(ZigZagThresholdPercent, PatternFlagParameterLimits.ZigZagMin, PatternFlagParameterLimits.SmcZigZagMax, nameof(ZigZagThresholdPercent));
        ThrowIfOutOfRange(AtrPeriod, PatternFlagParameterLimits.SmcAtrPeriodMin, PatternFlagParameterLimits.SmcAtrPeriodMax, nameof(AtrPeriod));
        ThrowIfOutOfRange(DisplacementAtrMultiplier, PatternFlagParameterLimits.SmcDisplacementAtrMultiplierMin, PatternFlagParameterLimits.SmcDisplacementAtrMultiplierMax, nameof(DisplacementAtrMultiplier));
        ThrowIfOutOfRange(DisplacementMinBodyRatio, PatternFlagParameterLimits.SmcDisplacementMinBodyRatioMin, PatternFlagParameterLimits.SmcDisplacementMinBodyRatioMax, nameof(DisplacementMinBodyRatio));
        ThrowIfOutOfRange(VolumeMultiplier, PatternFlagParameterLimits.SmcVolumeMultiplierMin, PatternFlagParameterLimits.SmcVolumeMultiplierMax, nameof(VolumeMultiplier));
        ThrowIfOutOfRange(SignalPersistenceBars, PatternFlagParameterLimits.SmcSignalPersistenceMin, PatternFlagParameterLimits.SmcSignalPersistenceMax, nameof(SignalPersistenceBars));
    }
}

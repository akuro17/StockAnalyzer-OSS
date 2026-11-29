using System;
using System.ComponentModel;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Parameters of the SMC Liquidity Sweep (Single Swings, Equal Highs/Lows, Inducement) flag indicator.
/// NEVER rename or move: the class name is the JSON type discriminator of the workspace.
/// </summary>
public class CoreSmcLiquiditySweepParameter : CoreIndicatorParameterBase
{
    private PatternDirectionMode _directionMode = PatternDirectionMode.Both;
    private decimal _zigZagThresholdPercent = PatternFlagParameterLimits.SmcZigZagDefault;
    private int _leftBars = PatternFlagParameterLimits.SmcFractalBarsDefault;
    private int _rightBars = PatternFlagParameterLimits.SmcFractalBarsDefault;
    private int _atrPeriod = PatternFlagParameterLimits.SmcAtrPeriodDefault;
    private decimal _minSwingProminenceAtrRatio = PatternFlagParameterLimits.SmcMinSwingProminenceAtrDefault;
    private decimal _liquidityAtrMultiplier = PatternFlagParameterLimits.SmcLiquidityAtrMultiplierDefault;
    private decimal _liquidityPercentTolerance = PatternFlagParameterLimits.SmcLiquidityPercentToleranceDefault;
    private int _minEqualSwingIntervalBars = PatternFlagParameterLimits.SmcMinEqualSwingIntervalDefault;
    private int _maxEqualSwingIntervalBars = PatternFlagParameterLimits.SmcMaxEqualSwingIntervalDefault;
    private int _maxSweepLookbackBars = PatternFlagParameterLimits.SmcMaxSweepLookbackDefault;
    private bool _includeSingleSwings = PatternFlagParameterLimits.SmcIncludeSingleSwingsDefault;
    private bool _includeEqualHighsLows = PatternFlagParameterLimits.SmcIncludeEqualHighsLowsDefault;
    private bool _includeInducement = PatternFlagParameterLimits.SmcIncludeInducementDefault;
    private int _maxPoolAgeBars = PatternFlagParameterLimits.SmcMaxPoolAgeDefault;
    private int _maxActivePools = PatternFlagParameterLimits.SmcMaxActivePoolsDefault;
    private int _signalPersistenceBars = PatternFlagParameterLimits.SmcSignalPersistenceDefault;

    [DisplayName("Direction Mode")]
    [Description("Both = bullish and bearish sweeps set the flag. Bullish Only / Bearish Only = only that direction sets the flag; internal pool tracking stays bidirectional.")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public PatternDirectionMode DirectionMode
    {
        get => _directionMode;
        set => SetProperty(ref _directionMode, value);
    }

    [DisplayName("ZigZag Threshold (%)")]
    [Description("Minimum percentage swing used by the internal structure engine for Inducement detection. Unit: percent of price.")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.ZigZagMin, PatternFlagParameterLimits.SmcZigZagMax)]
    public decimal ZigZagThresholdPercent
    {
        get => _zigZagThresholdPercent;
        set => SetProperty(ref _zigZagThresholdPercent, value);
    }

    [DisplayName("Left Bars")]
    [Description("Number of prior bars required on the left side of a causal liquidity swing pivot. Unit: bars.")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcFractalBarsMin, PatternFlagParameterLimits.SmcFractalBarsMax)]
    public int LeftBars
    {
        get => _leftBars;
        set => SetProperty(ref _leftBars, value);
    }

    [DisplayName("Right Bars")]
    [Description("Number of confirmation bars required on the right side of a causal liquidity swing pivot. Unit: bars.")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcFractalBarsMin, PatternFlagParameterLimits.SmcFractalBarsMax)]
    public int RightBars
    {
        get => _rightBars;
        set => SetProperty(ref _rightBars, value);
    }

    [DisplayName("ATR Period")]
    [Description("Context-separated ATR lookback period for prominence and equal-high/low clustering tolerance. Unit: bars.")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcAtrPeriodMin, PatternFlagParameterLimits.SmcAtrPeriodMax)]
    public int AtrPeriod
    {
        get => _atrPeriod;
        set => SetProperty(ref _atrPeriod, value);
    }

    [DisplayName("Min Swing Prominence (ATR)")]
    [Description("Minimum swing prominence relative to surrounding fractal bars in context ATR multiples (0 disables).")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMinSwingProminenceAtrMin, PatternFlagParameterLimits.SmcMinSwingProminenceAtrMax)]
    public decimal MinSwingProminenceAtrRatio
    {
        get => _minSwingProminenceAtrRatio;
        set => SetProperty(ref _minSwingProminenceAtrRatio, value);
    }

    [DisplayName("Liquidity Tolerance (ATR)")]
    [Description("ATR multiple component of the dual-floor price tolerance for clustering Equal Highs / Equal Lows.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcLiquidityAtrMultiplierMin, PatternFlagParameterLimits.SmcLiquidityAtrMultiplierMax)]
    public decimal LiquidityAtrMultiplier
    {
        get => _liquidityAtrMultiplier;
        set => SetProperty(ref _liquidityAtrMultiplier, value);
    }

    [DisplayName("Liquidity Tolerance (%)")]
    [Description("Percentage floor component of the dual-floor price tolerance for clustering Equal Highs / Equal Lows. Unit: percent.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcLiquidityPercentToleranceMin, PatternFlagParameterLimits.SmcLiquidityPercentToleranceMax)]
    public decimal LiquidityPercentTolerance
    {
        get => _liquidityPercentTolerance;
        set => SetProperty(ref _liquidityPercentTolerance, value);
    }

    [DisplayName("Min Equal Swing Interval (bars)")]
    [Description("Minimum pivot index separation between swings to cluster into Equal Highs / Equal Lows. Unit: bars.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMinEqualSwingIntervalMin, PatternFlagParameterLimits.SmcMinEqualSwingIntervalMax)]
    public int MinEqualSwingIntervalBars
    {
        get => _minEqualSwingIntervalBars;
        set => SetProperty(ref _minEqualSwingIntervalBars, value);
    }

    [DisplayName("Max Equal Swing Interval (bars)")]
    [Description("Maximum pivot index separation between swings to cluster into Equal Highs / Equal Lows. Unit: bars.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxEqualSwingIntervalMin, PatternFlagParameterLimits.SmcMaxEqualSwingIntervalMax)]
    public int MaxEqualSwingIntervalBars
    {
        get => _maxEqualSwingIntervalBars;
        set => SetProperty(ref _maxEqualSwingIntervalBars, value);
    }

    [DisplayName("Max Sweep Recovery (bars)")]
    [Description("Maximum bars allowed for a close recovery after breaching a liquidity pool (1 = single-bar wick sweep only). Unit: bars.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxSweepLookbackMin, PatternFlagParameterLimits.SmcMaxSweepLookbackMax)]
    public int MaxSweepLookbackBars
    {
        get => _maxSweepLookbackBars;
        set => SetProperty(ref _maxSweepLookbackBars, value);
    }

    [DisplayName("Include Single Swings")]
    [Description("When on, sweeps of unclustered Single High / Single Low pools emit signals.")]
    [Category("General")]
    public bool IncludeSingleSwings
    {
        get => _includeSingleSwings;
        set => SetProperty(ref _includeSingleSwings, value);
    }

    [DisplayName("Include Equal Highs/Lows")]
    [Description("When on, sweeps of clustered Equal Highs / Equal Lows pools emit signals.")]
    [Category("General")]
    public bool IncludeEqualHighsLows
    {
        get => _includeEqualHighsLows;
        set => SetProperty(ref _includeEqualHighsLows, value);
    }

    [DisplayName("Include Inducement")]
    [Description("When on, sweeps of internal post-BOS Inducement swings emit signals.")]
    [Category("General")]
    public bool IncludeInducement
    {
        get => _includeInducement;
        set => SetProperty(ref _includeInducement, value);
    }

    [DisplayName("Max Pool Age (bars)")]
    [Description("Maximum bars a liquidity pool stays active without being touched or swept before expiring. Unit: bars.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxPoolAgeMin, PatternFlagParameterLimits.SmcMaxPoolAgeMax)]
    public int MaxPoolAgeBars
    {
        get => _maxPoolAgeBars;
        set => SetProperty(ref _maxPoolAgeBars, value);
    }

    [DisplayName("Max Active Pools")]
    [Description("Maximum tracked liquidity pools per side before oldest pools are evicted.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxActivePoolsMin, PatternFlagParameterLimits.SmcMaxActivePoolsMax)]
    public int MaxActivePools
    {
        get => _maxActivePools;
        set => SetProperty(ref _maxActivePools, value);
    }

    [DisplayName("Signal Persistence (bars)")]
    [Description("The flag stays 1 for this many bars after the sweep bar (0 = signal bar only). Unit: bars.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcSignalPersistenceMin, PatternFlagParameterLimits.SmcSignalPersistenceMax)]
    public int SignalPersistenceBars
    {
        get => _signalPersistenceBars;
        set => SetProperty(ref _signalPersistenceBars, value);
    }

    public int ComputeRuntimeMinBars()
        => Math.Max(PatternSpecConstants.SmcMinBars, Math.Max(AtrPeriod + 3, Math.Max(PatternSpecConstants.VolumeAveragingBars + 1, LeftBars + RightBars + 1)));

    public override string GetDisplayName(string type) => $"{type} ({LeftBars}, {RightBars})";

    public override int GetRequiredWarmupBars() => Math.Max(PatternFlagParameterLimits.WarmupBars, ComputeRuntimeMinBars());

    public override void Validate()
    {
        if (!Enum.IsDefined(DirectionMode)) throw new ArgumentOutOfRangeException(nameof(DirectionMode));
        ThrowIfOutOfRange(ZigZagThresholdPercent, PatternFlagParameterLimits.ZigZagMin, PatternFlagParameterLimits.SmcZigZagMax, nameof(ZigZagThresholdPercent));
        ThrowIfOutOfRange(LeftBars, PatternFlagParameterLimits.SmcFractalBarsMin, PatternFlagParameterLimits.SmcFractalBarsMax, nameof(LeftBars));
        ThrowIfOutOfRange(RightBars, PatternFlagParameterLimits.SmcFractalBarsMin, PatternFlagParameterLimits.SmcFractalBarsMax, nameof(RightBars));
        ThrowIfOutOfRange(AtrPeriod, PatternFlagParameterLimits.SmcAtrPeriodMin, PatternFlagParameterLimits.SmcAtrPeriodMax, nameof(AtrPeriod));
        ThrowIfOutOfRange(MinSwingProminenceAtrRatio, PatternFlagParameterLimits.SmcMinSwingProminenceAtrMin, PatternFlagParameterLimits.SmcMinSwingProminenceAtrMax, nameof(MinSwingProminenceAtrRatio));
        ThrowIfOutOfRange(LiquidityAtrMultiplier, PatternFlagParameterLimits.SmcLiquidityAtrMultiplierMin, PatternFlagParameterLimits.SmcLiquidityAtrMultiplierMax, nameof(LiquidityAtrMultiplier));
        ThrowIfOutOfRange(LiquidityPercentTolerance, PatternFlagParameterLimits.SmcLiquidityPercentToleranceMin, PatternFlagParameterLimits.SmcLiquidityPercentToleranceMax, nameof(LiquidityPercentTolerance));
        ThrowIfOutOfRange(MinEqualSwingIntervalBars, PatternFlagParameterLimits.SmcMinEqualSwingIntervalMin, PatternFlagParameterLimits.SmcMinEqualSwingIntervalMax, nameof(MinEqualSwingIntervalBars));
        ThrowIfOutOfRange(MaxEqualSwingIntervalBars, PatternFlagParameterLimits.SmcMaxEqualSwingIntervalMin, PatternFlagParameterLimits.SmcMaxEqualSwingIntervalMax, nameof(MaxEqualSwingIntervalBars));
        ThrowIfOutOfRange(MaxSweepLookbackBars, PatternFlagParameterLimits.SmcMaxSweepLookbackMin, PatternFlagParameterLimits.SmcMaxSweepLookbackMax, nameof(MaxSweepLookbackBars));
        ThrowIfOutOfRange(MaxPoolAgeBars, PatternFlagParameterLimits.SmcMaxPoolAgeMin, PatternFlagParameterLimits.SmcMaxPoolAgeMax, nameof(MaxPoolAgeBars));
        ThrowIfOutOfRange(MaxActivePools, PatternFlagParameterLimits.SmcMaxActivePoolsMin, PatternFlagParameterLimits.SmcMaxActivePoolsMax, nameof(MaxActivePools));
        ThrowIfOutOfRange(SignalPersistenceBars, PatternFlagParameterLimits.SmcSignalPersistenceMin, PatternFlagParameterLimits.SmcSignalPersistenceMax, nameof(SignalPersistenceBars));
        if (MinEqualSwingIntervalBars > MaxEqualSwingIntervalBars)
        {
            throw new ArgumentOutOfRangeException(nameof(MinEqualSwingIntervalBars), "MinEqualSwingIntervalBars must not exceed MaxEqualSwingIntervalBars.");
        }
    }
}

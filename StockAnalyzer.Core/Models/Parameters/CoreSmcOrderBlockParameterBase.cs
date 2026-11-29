using System;
using System.ComponentModel;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Smc;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Shared parameters for SMC Order Block (<see cref="CoreSmcOrderBlockParameter"/>) and
/// Breaker Block (<see cref="CoreSmcBreakerBlockParameter"/>) indicators (DEC-W6).
/// Abstract so it is never used as a JSON discriminator; the derived class names are permanent.
/// </summary>
public abstract class CoreSmcOrderBlockParameterBase : CoreIndicatorParameterBase
{
    private PatternDirectionMode _directionMode = PatternDirectionMode.Both;
    private decimal _zigZagThresholdPercent = PatternFlagParameterLimits.SmcZigZagDefault;
    private int _atrPeriod = PatternFlagParameterLimits.SmcAtrPeriodDefault;
    private SmcZoneRangeMode _zoneRangeMode = PatternFlagParameterLimits.SmcObZoneRangeModeDefault;
    private int _maxObLookbackBars = PatternFlagParameterLimits.SmcMaxObLookbackDefault;
    private decimal _minObBodyAtrRatio = PatternFlagParameterLimits.SmcMinObBodyAtrRatioDefault;
    private int _maxTouchSignalsPerZone = PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneDefault;
    private int _maxZoneAgeBars = PatternFlagParameterLimits.SmcMaxZoneAgeDefault;
    private int _maxActiveZones = PatternFlagParameterLimits.SmcMaxActiveZonesDefault;
    private int _signalPersistenceBars = PatternFlagParameterLimits.SmcSignalPersistenceDefault;

    [DisplayName("Direction Mode")]
    [Description("Both = bullish and bearish zones set the flag. Bullish Only / Bearish Only = only that direction sets the flag; internal zone state remains bidirectional.")]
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
    [Description("Context-separated ATR lookback period used for Order Block body filtering (and Breaker Block internal sweep/displacement checks). Unit: bars.")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcAtrPeriodMin, PatternFlagParameterLimits.SmcAtrPeriodMax)]
    public int AtrPeriod
    {
        get => _atrPeriod;
        set => SetProperty(ref _atrPeriod, value);
    }

    [DisplayName("Zone Range Mode")]
    [Description("Candle coordinates used for Order Block and Breaker Block price bounds (Full Candle High-Low or Body Only Open-Close).")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public SmcZoneRangeMode ZoneRangeMode
    {
        get => _zoneRangeMode;
        set => SetProperty(ref _zoneRangeMode, value);
    }

    [DisplayName("Max OB Lookback (bars)")]
    [Description("Maximum bars scanned backward from the structural break bar to locate the origin opposing candle. Unit: bars.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxObLookbackMin, PatternFlagParameterLimits.SmcMaxObLookbackMax)]
    public int MaxObLookbackBars
    {
        get => _maxObLookbackBars;
        set => SetProperty(ref _maxObLookbackBars, value);
    }

    [DisplayName("Min OB Body (ATR)")]
    [Description("Minimum origin candle body size in context ATR multiples (0 disables primary body filter).")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMinObBodyAtrRatioMin, PatternFlagParameterLimits.SmcMinObBodyAtrRatioMax)]
    public decimal MinObBodyAtrRatio
    {
        get => _minObBodyAtrRatio;
        set => SetProperty(ref _minObBodyAtrRatio, value);
    }

    [DisplayName("Max Touch Signals Per Zone")]
    [Description("Maximum discrete retest signals emitted by a single Order Block or Breaker Block.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneMin, PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneMax)]
    public int MaxTouchSignalsPerZone
    {
        get => _maxTouchSignalsPerZone;
        set => SetProperty(ref _maxTouchSignalsPerZone, value);
    }

    [DisplayName("Max Zone Age (bars)")]
    [Description("Maximum bars an Order Block or promoted Breaker Block remains active before expiring. Unit: bars.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxZoneAgeMin, PatternFlagParameterLimits.SmcMaxZoneAgeMax)]
    public int MaxZoneAgeBars
    {
        get => _maxZoneAgeBars;
        set => SetProperty(ref _maxZoneAgeBars, value);
    }

    [DisplayName("Max Active Zones")]
    [Description("Maximum active zones tracked per polarity before oldest zones are evicted.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxActiveZonesMin, PatternFlagParameterLimits.SmcMaxActiveZonesMax)]
    public int MaxActiveZones
    {
        get => _maxActiveZones;
        set => SetProperty(ref _maxActiveZones, value);
    }

    [DisplayName("Signal Persistence (bars)")]
    [Description("The flag stays 1 for this many bars after firing unless invalidated or expired (0 = signal bar only). Unit: bars.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcSignalPersistenceMin, PatternFlagParameterLimits.SmcSignalPersistenceMax)]
    public int SignalPersistenceBars
    {
        get => _signalPersistenceBars;
        set => SetProperty(ref _signalPersistenceBars, value);
    }

    public int ComputeRuntimeMinBars()
        => Math.Max(
            PatternSpecConstants.SmcMinBars,
            Math.Max(
                AtrPeriod + 3,
                Math.Max(
                    PatternSpecConstants.VolumeAveragingBars + 1,
                    PatternSpecConstants.SmcDefaultLeftBars + PatternSpecConstants.SmcDefaultRightBars + 1)));

    public override string GetDisplayName(string type) => $"{type} ({ZigZagThresholdPercent}%)";

    public override int GetRequiredWarmupBars() => Math.Max(PatternFlagParameterLimits.WarmupBars, ComputeRuntimeMinBars());

    public override void Validate()
    {
        if (!Enum.IsDefined(DirectionMode)) throw new ArgumentOutOfRangeException(nameof(DirectionMode));
        if (!Enum.IsDefined(ZoneRangeMode)) throw new ArgumentOutOfRangeException(nameof(ZoneRangeMode));
        ThrowIfOutOfRange(ZigZagThresholdPercent, PatternFlagParameterLimits.ZigZagMin, PatternFlagParameterLimits.SmcZigZagMax, nameof(ZigZagThresholdPercent));
        ThrowIfOutOfRange(AtrPeriod, PatternFlagParameterLimits.SmcAtrPeriodMin, PatternFlagParameterLimits.SmcAtrPeriodMax, nameof(AtrPeriod));
        ThrowIfOutOfRange(MaxObLookbackBars, PatternFlagParameterLimits.SmcMaxObLookbackMin, PatternFlagParameterLimits.SmcMaxObLookbackMax, nameof(MaxObLookbackBars));
        ThrowIfOutOfRange(MinObBodyAtrRatio, PatternFlagParameterLimits.SmcMinObBodyAtrRatioMin, PatternFlagParameterLimits.SmcMinObBodyAtrRatioMax, nameof(MinObBodyAtrRatio));
        ThrowIfOutOfRange(MaxTouchSignalsPerZone, PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneMin, PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneMax, nameof(MaxTouchSignalsPerZone));
        ThrowIfOutOfRange(MaxZoneAgeBars, PatternFlagParameterLimits.SmcMaxZoneAgeMin, PatternFlagParameterLimits.SmcMaxZoneAgeMax, nameof(MaxZoneAgeBars));
        ThrowIfOutOfRange(MaxActiveZones, PatternFlagParameterLimits.SmcMaxActiveZonesMin, PatternFlagParameterLimits.SmcMaxActiveZonesMax, nameof(MaxActiveZones));
        ThrowIfOutOfRange(SignalPersistenceBars, PatternFlagParameterLimits.SmcSignalPersistenceMin, PatternFlagParameterLimits.SmcSignalPersistenceMax, nameof(SignalPersistenceBars));
    }
}

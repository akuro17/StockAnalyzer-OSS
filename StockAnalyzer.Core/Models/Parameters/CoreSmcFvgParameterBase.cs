using System;
using System.ComponentModel;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Shared parameters for SMC Fair Value Gap (<see cref="CoreSmcFvgParameter"/>) and
/// Inversion FVG (<see cref="CoreSmcInversionFvgParameter"/>) indicators (DEC-W6).
/// Abstract so it is never used as a JSON discriminator; the derived class names are permanent.
/// </summary>
public abstract class CoreSmcFvgParameterBase : CoreIndicatorParameterBase
{
    private PatternDirectionMode _directionMode = PatternDirectionMode.Both;
    private int _atrPeriod = PatternFlagParameterLimits.SmcAtrPeriodDefault;
    private decimal _fvgMinAtrMultiplier = PatternFlagParameterLimits.SmcFvgMinAtrMultiplierDefault;
    private decimal _fvgMinPercent = PatternFlagParameterLimits.SmcFvgMinPercentDefault;
    private int _maxTouchSignalsPerZone = PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneDefault;
    private int _maxZoneAgeBars = PatternFlagParameterLimits.SmcMaxZoneAgeDefault;
    private int _maxActiveZones = PatternFlagParameterLimits.SmcMaxActiveZonesDefault;
    private int _signalPersistenceBars = PatternFlagParameterLimits.SmcSignalPersistenceDefault;

    [DisplayName("Direction Mode")]
    [Description("Both = bullish and bearish FVG/IFVG set the flag. Bullish Only / Bearish Only = only that direction sets the flag; internal gap tracking remains bidirectional.")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public PatternDirectionMode DirectionMode
    {
        get => _directionMode;
        set => SetProperty(ref _directionMode, value);
    }

    [DisplayName("ATR Period")]
    [Description("Context-separated ATR lookback period (evaluated at bar t - 2) for minimum FVG size threshold. Unit: bars.")]
    [Category("Swing")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcAtrPeriodMin, PatternFlagParameterLimits.SmcAtrPeriodMax)]
    public int AtrPeriod
    {
        get => _atrPeriod;
        set => SetProperty(ref _atrPeriod, value);
    }

    [DisplayName("FVG Min Width (ATR)")]
    [Description("ATR multiple component of the dual-floor minimum FVG gap threshold.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcFvgMinAtrMultiplierMin, PatternFlagParameterLimits.SmcFvgMinAtrMultiplierMax)]
    public decimal FvgMinAtrMultiplier
    {
        get => _fvgMinAtrMultiplier;
        set => SetProperty(ref _fvgMinAtrMultiplier, value);
    }

    [DisplayName("FVG Min Width (%)")]
    [Description("Percentage floor component of the dual-floor minimum FVG gap threshold relative to the middle candle close. Unit: percent.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcFvgMinPercentMin, PatternFlagParameterLimits.SmcFvgMinPercentMax)]
    public decimal FvgMinPercent
    {
        get => _fvgMinPercent;
        set => SetProperty(ref _fvgMinPercent, value);
    }

    [DisplayName("Max Touch Signals Per Zone")]
    [Description("Maximum discrete touch/retest signals emitted by a single FVG or IFVG.")]
    [Category("Trigger")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneMin, PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneMax)]
    public int MaxTouchSignalsPerZone
    {
        get => _maxTouchSignalsPerZone;
        set => SetProperty(ref _maxTouchSignalsPerZone, value);
    }

    [DisplayName("Max Zone Age (bars)")]
    [Description("Maximum bars an FVG or inverted IFVG remains active before expiring. Unit: bars.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcMaxZoneAgeMin, PatternFlagParameterLimits.SmcMaxZoneAgeMax)]
    public int MaxZoneAgeBars
    {
        get => _maxZoneAgeBars;
        set => SetProperty(ref _maxZoneAgeBars, value);
    }

    [DisplayName("Max Active Zones")]
    [Description("Maximum active gaps tracked per polarity before oldest gaps are evicted.")]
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
        => Math.Max(PatternSpecConstants.SmcMinBars, Math.Max(AtrPeriod + 3, PatternSpecConstants.VolumeAveragingBars + 1));

    public override string GetDisplayName(string type) => $"{type} ({FvgMinAtrMultiplier} ATR)";

    public override int GetRequiredWarmupBars() => Math.Max(PatternFlagParameterLimits.WarmupBars, ComputeRuntimeMinBars());

    public override void Validate()
    {
        if (!Enum.IsDefined(DirectionMode)) throw new ArgumentOutOfRangeException(nameof(DirectionMode));
        ThrowIfOutOfRange(AtrPeriod, PatternFlagParameterLimits.SmcAtrPeriodMin, PatternFlagParameterLimits.SmcAtrPeriodMax, nameof(AtrPeriod));
        ThrowIfOutOfRange(FvgMinAtrMultiplier, PatternFlagParameterLimits.SmcFvgMinAtrMultiplierMin, PatternFlagParameterLimits.SmcFvgMinAtrMultiplierMax, nameof(FvgMinAtrMultiplier));
        ThrowIfOutOfRange(FvgMinPercent, PatternFlagParameterLimits.SmcFvgMinPercentMin, PatternFlagParameterLimits.SmcFvgMinPercentMax, nameof(FvgMinPercent));
        ThrowIfOutOfRange(MaxTouchSignalsPerZone, PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneMin, PatternFlagParameterLimits.SmcMaxTouchSignalsPerZoneMax, nameof(MaxTouchSignalsPerZone));
        ThrowIfOutOfRange(MaxZoneAgeBars, PatternFlagParameterLimits.SmcMaxZoneAgeMin, PatternFlagParameterLimits.SmcMaxZoneAgeMax, nameof(MaxZoneAgeBars));
        ThrowIfOutOfRange(MaxActiveZones, PatternFlagParameterLimits.SmcMaxActiveZonesMin, PatternFlagParameterLimits.SmcMaxActiveZonesMax, nameof(MaxActiveZones));
        ThrowIfOutOfRange(SignalPersistenceBars, PatternFlagParameterLimits.SmcSignalPersistenceMin, PatternFlagParameterLimits.SmcSignalPersistenceMax, nameof(SignalPersistenceBars));
    }
}

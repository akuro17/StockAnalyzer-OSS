using StockAnalyzer.Core.Models.Smc;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Defaults and range bounds for the 6 SMC parameter classes (<c>CoreSmc*Parameter</c>).
/// Attribute ranges are <c>double</c>; runtime defaults are <c>decimal</c> / <c>int</c>.
/// </summary>
public static partial class PatternFlagParameterLimits
{
    // ---------------------------------------------------------------- Shared SMC Swing / ATR / Persistence

    public const decimal SmcZigZagDefault = StructureShiftZigZagDefault;
    public const double SmcZigZagMax = StructureShiftZigZagMax;

    public const int SmcAtrPeriodDefault = PatternSpecConstants.SmcDefaultAtrPeriod;
    public const int SmcAtrPeriodMin = 2;
    public const int SmcAtrPeriodMax = 200;

    public const int SmcSignalPersistenceDefault = 0;
    public const int SmcSignalPersistenceMin = 0;
    public const int SmcSignalPersistenceMax = 50;

    public const double SmcVolumeMultiplierMin = 1.0;
    public const double SmcVolumeMultiplierMax = 5.0;

    // ---------------------------------------------------------------- CoreSmcMssParameter

    public const decimal SmcDisplacementAtrMultiplierDefault = PatternSpecConstants.SmcDisplacementDefaultAtrMultiplier;
    public const double SmcDisplacementAtrMultiplierMin = 0.5;
    public const double SmcDisplacementAtrMultiplierMax = 10.0;

    public const decimal SmcDisplacementMinBodyRatioDefault = PatternSpecConstants.SmcDisplacementDefaultMinBodyRatio;
    public const double SmcDisplacementMinBodyRatioMin = 0.30;
    public const double SmcDisplacementMinBodyRatioMax = 1.00;

    public const bool SmcMssRequireFvgDefault = false;
    public const bool SmcMssRequireVolumeDefault = false;
    public const decimal SmcMssVolumeMultiplierDefault = PatternSpecConstants.SmcMssDefaultVolumeMultiplier;

    // ---------------------------------------------------------------- CoreSmcLiquiditySweepParameter

    public const int SmcFractalBarsDefault = PatternSpecConstants.SmcDefaultLeftBars;
    public const int SmcFractalBarsMin = 1;
    public const int SmcFractalBarsMax = 50;

    public const decimal SmcMinSwingProminenceAtrDefault = 0.0m;
    public const double SmcMinSwingProminenceAtrMin = 0.0;
    public const double SmcMinSwingProminenceAtrMax = 5.0;

    public const decimal SmcLiquidityAtrMultiplierDefault = PatternSpecConstants.SmcLiquidityDefaultAtrMultiplier;
    public const double SmcLiquidityAtrMultiplierMin = 0.0;
    public const double SmcLiquidityAtrMultiplierMax = 5.0;

    public const decimal SmcLiquidityPercentToleranceDefault = PatternSpecConstants.SmcLiquidityDefaultPercentTolerance;
    public const double SmcLiquidityPercentToleranceMin = 0.0;
    public const double SmcLiquidityPercentToleranceMax = 5.0;

    public const int SmcMinEqualSwingIntervalDefault = PatternSpecConstants.SmcLiquidityDefaultMinEqualIntervalBars;
    public const int SmcMinEqualSwingIntervalMin = 2;
    public const int SmcMinEqualSwingIntervalMax = 30;

    public const int SmcMaxEqualSwingIntervalDefault = PatternSpecConstants.SmcLiquidityDefaultMaxEqualIntervalBars;
    public const int SmcMaxEqualSwingIntervalMin = 10;
    public const int SmcMaxEqualSwingIntervalMax = 200;

    public const int SmcMaxSweepLookbackDefault = PatternSpecConstants.SmcLiquidityDefaultMaxSweepLookbackBars;
    public const int SmcMaxSweepLookbackMin = 1;
    public const int SmcMaxSweepLookbackMax = 5;

    public const bool SmcIncludeSingleSwingsDefault = true;
    public const bool SmcIncludeEqualHighsLowsDefault = true;
    public const bool SmcIncludeInducementDefault = true;

    public const int SmcMaxPoolAgeDefault = PatternSpecConstants.SmcLiquidityDefaultMaxPoolAgeBars;
    public const int SmcMaxPoolAgeMin = 20;
    public const int SmcMaxPoolAgeMax = 5000;

    public const int SmcMaxActivePoolsDefault = PatternSpecConstants.SmcLiquidityDefaultMaxActivePools;
    public const int SmcMaxActivePoolsMin = 5;
    public const int SmcMaxActivePoolsMax = 200;

    // ---------------------------------------------------------------- CoreSmcOrderBlockParameter & CoreSmcFvgParameter

    public const SmcZoneRangeMode SmcObZoneRangeModeDefault = SmcZoneRangeMode.FullCandle;
    public const int SmcMaxObLookbackDefault = PatternSpecConstants.SmcObDefaultMaxLookbackBars;
    public const int SmcMaxObLookbackMin = 3;
    public const int SmcMaxObLookbackMax = 100;

    public const decimal SmcMinObBodyAtrRatioDefault = PatternSpecConstants.SmcObDefaultMinBodyAtrRatio;
    public const double SmcMinObBodyAtrRatioMin = 0.0;
    public const double SmcMinObBodyAtrRatioMax = 2.0;

    public const int SmcSweepPrecedenceWindowDefault = PatternSpecConstants.SmcObDefaultSweepPrecedenceWindowBars;
    public const int SmcSweepPrecedenceWindowMin = 1;
    public const int SmcSweepPrecedenceWindowMax = 50;

    public const SmcObSignalMode SmcObSignalModeDefault = SmcObSignalMode.OnTouch;
    public const SmcBreakerSignalMode SmcBreakerSignalModeDefault = SmcBreakerSignalMode.OnTouch;

    public const decimal SmcFvgMinAtrMultiplierDefault = PatternSpecConstants.SmcFvgDefaultAtrMultiplier;
    public const double SmcFvgMinAtrMultiplierMin = 0.0;
    public const double SmcFvgMinAtrMultiplierMax = 5.0;

    public const decimal SmcFvgMinPercentDefault = PatternSpecConstants.SmcFvgDefaultMinPercent;
    public const double SmcFvgMinPercentMin = 0.0;
    public const double SmcFvgMinPercentMax = 5.0;

    public const SmcFvgFillMode SmcFvgFillModeDefault = SmcFvgFillMode.DynamicShrink;
    public const SmcFvgSignalMode SmcFvgSignalModeDefault = SmcFvgSignalMode.OnCreation;
    public const SmcIfvgSignalMode SmcIfvgSignalModeDefault = SmcIfvgSignalMode.OnInversion;

    public const int SmcMaxTouchSignalsPerZoneDefault = PatternSpecConstants.SmcZoneDefaultMaxTouchSignals;
    public const int SmcMaxTouchSignalsPerZoneMin = 1;
    public const int SmcMaxTouchSignalsPerZoneMax = 10;

    public const int SmcMaxZoneAgeDefault = PatternSpecConstants.SmcZoneDefaultMaxAgeBars;
    public const int SmcMaxZoneAgeMin = 20;
    public const int SmcMaxZoneAgeMax = 5000;

    public const int SmcMaxActiveZonesDefault = PatternSpecConstants.SmcZoneDefaultMaxActiveZones;
    public const int SmcMaxActiveZonesMin = 5;
    public const int SmcMaxActiveZonesMax = 200;
}

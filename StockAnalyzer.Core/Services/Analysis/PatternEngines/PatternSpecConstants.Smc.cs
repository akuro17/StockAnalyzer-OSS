namespace StockAnalyzer.Core.Services.Analysis.PatternEngines;

/// <summary>
/// Normative constants for the 6 Smart Money Concepts (SMC) indicators; canonical specification: <c>../../../../docs/Github/ChartPatterns/02_Market_Structure/SMC_SPEC_VERSION.md</c>.
/// Tunable user parameters live in <c>PatternFlagParameterLimits.Smc.cs</c>.
/// </summary>
public static partial class PatternSpecConstants
{
    /// <summary>Default minimum required history (bars) for all 6 SMC indicators: max(14 + 3, 20 + 1, 3 + 3 + 1) = 21.</summary>
    public const int SmcMinBars = 21;

    /// <summary>Default context ATR period for SMC indicators.</summary>
    public const int SmcDefaultAtrPeriod = AtrPeriod;

    /// <summary>Default left and right fractal bars for causal liquidity swings and internal OB sweep detection.</summary>
    public const int SmcDefaultLeftBars = FractalBarsDefault;
    public const int SmcDefaultRightBars = FractalBarsDefault;

    /// <summary>Default FVG dual-floor parameters consumed by MSS when RequireFvgForDisplacement is enabled.</summary>
    public const decimal SmcFvgDefaultAtrMultiplier = 0.20m;
    public const decimal SmcFvgDefaultMinPercent = 0.1m;

    /// <summary>Default displacement thresholds consumed by MSS and internal OB PrecededBySweepOrShift.</summary>
    public const decimal SmcDisplacementDefaultAtrMultiplier = 1.50m;
    public const decimal SmcDisplacementDefaultMinBodyRatio = 0.65m;

    /// <summary>Default volume confirmation multiplier for MSS displacement.</summary>
    public const decimal SmcMssDefaultVolumeMultiplier = 1.25m;

    /// <summary>Default liquidity clustering and sweep defaults.</summary>
    public const decimal SmcLiquidityDefaultAtrMultiplier = 0.15m;
    public const decimal SmcLiquidityDefaultPercentTolerance = 0.3m;
    public const int SmcLiquidityDefaultMinEqualIntervalBars = 5;
    public const int SmcLiquidityDefaultMaxEqualIntervalBars = 60;
    public const int SmcLiquidityDefaultMaxSweepLookbackBars = 2;
    public const int SmcLiquidityDefaultMaxPoolAgeBars = 500;
    public const int SmcLiquidityDefaultMaxActivePools = 50;

    /// <summary>Default Order Block and Zone defaults.</summary>
    public const int SmcObDefaultMaxLookbackBars = 20;
    public const decimal SmcObDefaultMinBodyAtrRatio = 0.20m;
    public const int SmcObDefaultSweepPrecedenceWindowBars = 10;
    public const int SmcZoneDefaultMaxTouchSignals = 1;
    public const int SmcZoneDefaultMaxAgeBars = 500;
    public const int SmcZoneDefaultMaxActiveZones = 50;
}

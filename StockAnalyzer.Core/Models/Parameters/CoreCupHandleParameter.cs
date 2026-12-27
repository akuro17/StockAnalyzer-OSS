using StockAnalyzer.Core.Models.Indicators.PatternFlags;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>Fixed daily cup-with-handle profile. Lengths count trading bars, including both rims.</summary>
public sealed class CoreCupHandleParameter : CoreIndicatorParameterBase
{
    public const int TrendBars = 20, MinCup = 35, MaxCup = 325, MinHandle = 5, MaxHandle = 25, VolumePeriod = 50;
    public const int MinBars = TrendBars + MinCup + MinHandle + 1;
    public const int ExhaustiveBars = TrendBars + MaxCup + MaxHandle + 1;
    public const decimal TrendFactor = 1.2m, RightRimFactor = 0.95m, MinDepth = 0.12m, MaxDepth = 0.33m;
    public const decimal FirstBottom = 0.25m, LastBottom = 0.75m, BottomBand = 0.2m, HandleDepthDivisor = 2m, BreakoutVolume = 1.4m;
    public const int BottomFractionDenominator = 5;

    public override string GetDisplayName(string type) => type;
    public override int GetRequiredWarmupBars() => PatternFlagParameterLimits.WarmupBars;
    public override void Validate() { } // No adjustable parameters.
}

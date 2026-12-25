using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreRangeImpulseParameter : CoreIndicatorParameterBase
{
    public const int Window = 20, AtrPeriod = PatternSpecConstants.AtrPeriod;
    public const decimal AtrMultiplier = 1m;
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => Window + 1;
    public override void Validate() { }
}

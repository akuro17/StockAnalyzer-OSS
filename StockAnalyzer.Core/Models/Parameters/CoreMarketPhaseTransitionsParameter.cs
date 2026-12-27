namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreMarketPhaseTransitionsParameter : CoreIndicatorParameterBase
{
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => CoreMarketPhasesParameter.Window + 2;
    public override void Validate() { }
}

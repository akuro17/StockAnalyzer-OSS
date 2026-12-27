namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreIchimokuProjectionsParameter : CoreIndicatorParameterBase
{
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 0;
    public override void Validate() { }
}

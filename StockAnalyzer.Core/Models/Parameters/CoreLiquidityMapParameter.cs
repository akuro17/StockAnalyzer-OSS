namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreLiquidityMapParameter : CoreIndicatorParameterBase
{
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 1; // The first valid bar publishes both event flags.
    public override void Validate() { }
}

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreDailyAmdRangeParameter : CoreIndicatorParameterBase
{
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => CoreDailyAmdParameter.WindowBars;
    public override void Validate() { }
}

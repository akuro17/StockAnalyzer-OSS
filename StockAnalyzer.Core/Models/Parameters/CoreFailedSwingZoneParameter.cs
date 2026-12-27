namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreFailedSwingZoneParameter : CoreIndicatorParameterBase
{
    public const int MaxZoneAge = 50;

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 0;
    public override void Validate() { }
}

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreResidualChannelParameter : CoreIndicatorParameterBase
{
    public const int Window = 20;
    public const decimal Multiplier = 2m;
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => Window;
    public override void Validate() { }
}

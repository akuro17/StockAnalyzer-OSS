namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreMarketPhasesParameter : CoreIndicatorParameterBase
{
    internal const int Window = IndicatorDefaultConstants.SmaPeriod;
    internal const decimal NarrowFraction = 0.05m;

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => Window + 1;
    public override void Validate() { }
}

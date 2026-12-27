namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreDailyAmdParameter : CoreIndicatorParameterBase
{
    internal const int WindowBars = 10;
    internal const int MaxPhaseAge = 10;
    internal const decimal MaxWidthFraction = 0.05m;

    public override string GetDisplayName(string indicatorType) => indicatorType;

    public override int GetRequiredWarmupBars() => WindowBars;

    public override void Validate()
    {
    }
}

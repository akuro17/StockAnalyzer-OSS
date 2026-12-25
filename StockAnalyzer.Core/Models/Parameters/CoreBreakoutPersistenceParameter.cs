namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreBreakoutPersistenceParameter : CoreIndicatorParameterBase
{
    public const int Window = 20;
    public const int Lookback = 20;
    public const int MinimumBars = Window + Lookback;
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => MinimumBars;
    public override void Validate() { }
}

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreGapRecoveryParameter : CoreIndicatorParameterBase
{
    public const int MaxAge = 20;
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => MaxAge + 1;
    public override void Validate() { }
}

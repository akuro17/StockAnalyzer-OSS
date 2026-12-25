namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreCalendarReturnsParameter : CoreIndicatorParameterBase
{
    internal const int DaysPerWeek = 7;
    internal const int BucketCount = 12 * DaysPerWeek;
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 1; // First valid bar already publishes Samples = 0.
    public override void Validate() { }
}

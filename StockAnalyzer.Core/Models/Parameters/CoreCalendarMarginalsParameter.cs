namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreCalendarMarginalsParameter : CoreIndicatorParameterBase
{
    internal const int MonthBucketCount = 12;
    internal const int WeekdayBucketCount = CoreCalendarReturnsParameter.DaysPerWeek;

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 1;
    public override void Validate() { }
}

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreOrderedStructureEvidenceParameter : CoreIndicatorParameterBase
{
    internal const int MaxAgeBars = 10;

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 0;
    public override void Validate() { }
}

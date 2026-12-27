namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreReversalContextParameter : CoreIndicatorParameterBase
{
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => CoreReversalEvidenceParameter.Window + 1;
    public override void Validate() { }
}

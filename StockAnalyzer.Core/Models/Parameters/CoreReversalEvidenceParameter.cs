namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreReversalEvidenceParameter : CoreIndicatorParameterBase
{
    internal const int Window = IndicatorDefaultConstants.SmaPeriod, RunLength = 3;
    internal const decimal LowerFactor = 0.9m, UpperFactor = 1.1m, VolumeMultiple = 2m;
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => Window + 1;
    public override void Validate() { }
}

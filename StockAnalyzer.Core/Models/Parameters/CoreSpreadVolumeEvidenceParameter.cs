namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreSpreadVolumeEvidenceParameter : CoreIndicatorParameterBase
{
    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => CoreSpreadVolumeParameter.MinBars;
    public override void Validate() { }
}

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreDowConfirmationParameter : CoreIndicatorParameterBase
{
    internal const int VolumePeriod = IndicatorDefaultConstants.SmaPeriod;

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 0;
    public override void Validate() { }
}

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreOscillatorConfirmationParameter : CoreIndicatorParameterBase
{
    public const int RsiPeriod = IndicatorDefaultConstants.RsiPeriod;
    public const decimal LowerThreshold = 20m;
    public const decimal UpperThreshold = 80m;

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 0;
    public override void Validate() { }
}

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreConfirmedLegsParameter : CoreIndicatorParameterBase
{
    public const decimal ThresholdPercent = 5m;
    public const decimal MinAtrMultiplier = 0m;
    public const int FractalBars = 0;
    public const decimal SymmetryMinimum = 0.9m;
    public const decimal SymmetryMaximum = 1.1m;
    public const int MaxRecoveryAge = 250;

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 0;
    public override void Validate() { }
}

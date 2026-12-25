namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreThrustContinuityParameter : CoreIndicatorParameterBase
{
    public const int BodyWindow = 20;

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => BodyWindow;
    public override void Validate() { }
}

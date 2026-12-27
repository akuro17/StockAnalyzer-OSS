using System.ComponentModel;

namespace StockAnalyzer.Core.Models.Parameters;

public enum NominalCyclePeriod
{
    Auto = 0,
    Bars5 = 5,
    Bars10 = 10,
    Bars20 = 20,
    Bars40 = 40,
    Bars80 = 80,
}

public sealed class CoreNominalCyclesParameter : CoreIndicatorParameterBase
{
    internal const int PivotWindow = 512;
    internal const int ToleranceDivisor = 5;
    private static readonly int[] ListedPeriods = [(int)NominalCyclePeriod.Bars5, (int)NominalCyclePeriod.Bars10,
        (int)NominalCyclePeriod.Bars20, (int)NominalCyclePeriod.Bars40, (int)NominalCyclePeriod.Bars80];

    internal static ReadOnlySpan<int> CandidatePeriods => ListedPeriods;

    private NominalCyclePeriod _cyclePeriod;

    [DisplayName("Nominal cycle period")]
    [Description("Daily cycle proxy: use the last confirmed low spacing, or select a fixed number of trading bars.")]
    public NominalCyclePeriod CyclePeriod
    {
        get => _cyclePeriod;
        set => SetProperty(ref _cyclePeriod, value);
    }

    public override string GetDisplayName(string indicatorType) => CyclePeriod == NominalCyclePeriod.Auto ?
        $"{indicatorType} (Auto)" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{indicatorType} ({(int)CyclePeriod})");

    public override void Validate()
    {
        if (CyclePeriod != NominalCyclePeriod.Auto && !CandidatePeriods.Contains((int)CyclePeriod))
            throw new ArgumentOutOfRangeException(nameof(CyclePeriod));
    }
}

using System.ComponentModel;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreRsiFailureSwingParameter : CoreIndicatorParameterBase
{
    public const int RsiPeriod = IndicatorDefaultConstants.RsiPeriod;
    public const int MinBars = RsiPeriod + 4;
    public const int MaxAge = 50;
    public const decimal UpperThreshold = 70m;
    public const decimal RsiMaximum = 100m;

    private PatternDirectionMode _directionMode = PatternDirectionMode.Both;

    [DisplayName("Direction Mode")]
    [Description("Select both directions, bullish failure swings only, or bearish failure swings only.")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public PatternDirectionMode DirectionMode
    {
        get => _directionMode;
        set => SetProperty(ref _directionMode, value);
    }

    public override string GetDisplayName(string type) => type;
    public override int GetRequiredWarmupBars() => PatternFlagParameterLimits.WarmupBars;

    public override void Validate()
    {
        if (!Enum.IsDefined(DirectionMode)) throw new ArgumentOutOfRangeException(nameof(DirectionMode));
    }
}

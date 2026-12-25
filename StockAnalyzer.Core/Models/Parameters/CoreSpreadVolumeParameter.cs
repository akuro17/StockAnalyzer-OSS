using System.ComponentModel;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreSpreadVolumeParameter : CoreIndicatorParameterBase
{
    public const int MeanPeriod = 20;
    public const int MinBars = MeanPeriod + 1;
    public const decimal Midpoint = 0.5m;

    private PatternDirectionMode _directionMode = PatternDirectionMode.Both;

    [DisplayName("Direction Mode")]
    [Description("Select both directions, bullish no-supply bars only, or bearish no-demand bars only.")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public PatternDirectionMode DirectionMode
    {
        get => _directionMode;
        set => SetProperty(ref _directionMode, value);
    }

    public override string GetDisplayName(string type) => type;
    // Existing flag history-request contract; actual calculation starts on the 21st bar.
    public override int GetRequiredWarmupBars() => PatternFlagParameterLimits.WarmupBars;

    public override void Validate()
    {
        if (!Enum.IsDefined(DirectionMode)) throw new ArgumentOutOfRangeException(nameof(DirectionMode));
    }
}

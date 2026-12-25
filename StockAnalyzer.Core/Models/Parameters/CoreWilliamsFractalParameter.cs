using System.ComponentModel;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreWilliamsFractalParameter : CoreIndicatorParameterBase
{
    public const int SideBars = 2;
    public const int WindowBars = 2 * SideBars + 1;

    private PatternDirectionMode _directionMode = PatternDirectionMode.Both;

    [DisplayName("Direction Mode")]
    [Description("Select both directions, bullish low fractals only, or bearish high fractals only.")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public PatternDirectionMode DirectionMode
    {
        get => _directionMode;
        set => SetProperty(ref _directionMode, value);
    }

    public override string GetDisplayName(string type) => type;
    // Existing flag history-request contract; actual calculation starts on the fifth bar.
    public override int GetRequiredWarmupBars() => PatternFlagParameterLimits.WarmupBars;

    public override void Validate()
    {
        if (!Enum.IsDefined(DirectionMode)) throw new ArgumentOutOfRangeException(nameof(DirectionMode));
    }
}

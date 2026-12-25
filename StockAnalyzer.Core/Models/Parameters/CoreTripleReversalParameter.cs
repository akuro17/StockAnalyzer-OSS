using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreTripleReversalParameter : CoreIndicatorParameterBase
{
    public const int MinBars = 7;
    internal const int MaxAge = 120;
    internal const int RequiredPivotCount = 5;
    internal const decimal LevelSpread = 0.02m, TopDepth = 0.95m, BottomHeight = 1.05m;
    internal const int MaxFormationBars = MaxAge - 1;
    private int _minTripleTopFormationBars = RequiredPivotCount, _minTripleBottomFormationBars = RequiredPivotCount;
    private PatternDirectionMode _directionMode = PatternDirectionMode.Both;

    [DisplayName("Direction Mode")]
    [Description("Select both directions, bullish bottoms only, or bearish tops only.")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public PatternDirectionMode DirectionMode
    {
        get => _directionMode;
        set => SetProperty(ref _directionMode, value);
    }

    [CoreParameterRange(RequiredPivotCount, MaxFormationBars)]
    [Range(RequiredPivotCount, MaxFormationBars)]
    [DisplayName("Minimum Triple Top Formation Bars")]
    [Description("Minimum bars from the first through the last triple top pivot, including both source bars.")]
    [Category("General")]
    public int MinTripleTopFormationBars
    {
        get => _minTripleTopFormationBars;
        set => SetProperty(ref _minTripleTopFormationBars, value);
    }

    [CoreParameterRange(RequiredPivotCount, MaxFormationBars)]
    [Range(RequiredPivotCount, MaxFormationBars)]
    [DisplayName("Minimum Triple Bottom Formation Bars")]
    [Description("Minimum bars from the first through the last triple bottom pivot, including both source bars.")]
    [Category("General")]
    public int MinTripleBottomFormationBars
    {
        get => _minTripleBottomFormationBars;
        set => SetProperty(ref _minTripleBottomFormationBars, value);
    }

    public override string GetDisplayName(string type) => type;
    public override int GetRequiredWarmupBars() => PatternFlagParameterLimits.WarmupBars;
    public override void Validate()
    {
        ThrowIfOutOfRange(MinTripleTopFormationBars, RequiredPivotCount, MaxFormationBars, nameof(MinTripleTopFormationBars));
        ThrowIfOutOfRange(MinTripleBottomFormationBars, RequiredPivotCount, MaxFormationBars, nameof(MinTripleBottomFormationBars));
        if (!Enum.IsDefined(DirectionMode)) throw new ArgumentOutOfRangeException(nameof(DirectionMode));
    }
}

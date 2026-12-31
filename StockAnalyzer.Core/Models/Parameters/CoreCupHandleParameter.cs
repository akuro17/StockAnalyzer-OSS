using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>Pure-formation cup-with-handle profile (`Cup > Handle`, optional handle-to-cup volume percentage filter). Default lengths: Cup = 15, Handle = 5; lower bounds permit shorter spans down to Cup = 10 / Handle = 2.</summary>
public sealed class CoreCupHandleParameter : CoreIndicatorParameterBase
{
    public const int MinCupBound = 10, DefaultCup = 15, MaxCup = 325;
    public const int MinHandleBound = 2, DefaultHandle = 5, MaxHandle = 25;
    public const int MinBars = DefaultCup + DefaultHandle + 1;
    public const int ExhaustiveBars = MaxCup + MaxHandle + 1;
    public const bool DefaultRequireVolumeConfirmation = true;
    public const decimal MinHandleVolumePercent = 10m, DefaultHandleVolumePercent = 100m, MaxHandleVolumePercentBound = 200m;
    public const decimal RightRimFactor = 0.95m, MinDepth = 0.12m, MaxDepth = 0.33m;
    public const decimal FirstBottom = 0.25m, LastBottom = 0.75m, BottomBand = 0.2m, HandleDepthDivisor = 2m;
    public const int BottomFractionDenominator = 5;

    private int _minCupBars = DefaultCup;
    private int _minHandleBars = DefaultHandle;
    private bool _requireVolumeConfirmation = DefaultRequireVolumeConfirmation;
    private decimal _maxHandleVolumePercent = DefaultHandleVolumePercent;

    [CoreParameterRange(MinCupBound, MaxCup)]
    [Range(MinCupBound, MaxCup)]
    [DisplayName("Minimum Cup Bars")]
    [Description("Minimum inclusive trading bars of the cup (inclusive of both rims). Candidate evaluation always enforces Cup > Handle, so if MinCupBars <= MinHandleBars only cups of at least MinHandleBars + 1 bars are evaluated.")]
    [Category("General")]
    public int MinCupBars
    {
        get => _minCupBars;
        set => SetProperty(ref _minCupBars, value);
    }

    [CoreParameterRange(MinHandleBound, MaxHandle)]
    [Range(MinHandleBound, MaxHandle)]
    [DisplayName("Minimum Handle Bars")]
    [Description("Minimum trading bars of the handle (excluding the right rim and breakout bar). Candidate evaluation always enforces Cup > Handle.")]
    [Category("General")]
    public int MinHandleBars
    {
        get => _minHandleBars;
        set => SetProperty(ref _minHandleBars, value);
    }

    [DisplayName("Require Volume Confirmation")]
    [Description("When on, requires handle mean volume to stay strictly below MaxHandleVolumePercent% of cup mean volume (zero-volume index series pass automatically; one-sided zero volume fails). Turn off to evaluate pure price geometry only.")]
    [Category("Volume")]
    public bool RequireVolumeConfirmation
    {
        get => _requireVolumeConfirmation;
        set => SetProperty(ref _requireVolumeConfirmation, value);
    }

    [CoreParameterRange((double)MinHandleVolumePercent, (double)MaxHandleVolumePercentBound)]
    [Range((double)MinHandleVolumePercent, (double)MaxHandleVolumePercentBound)]
    [DisplayName("Max Handle Volume (%)")]
    [Description("Upper percentage bound for handle mean volume relative to cup mean volume using strict less-than (<) comparison when RequireVolumeConfirmation is on.")]
    [Category("Volume")]
    public decimal MaxHandleVolumePercent
    {
        get => _maxHandleVolumePercent;
        set => SetProperty(ref _maxHandleVolumePercent, value);
    }

    public override string GetDisplayName(string type) => type;
    public override int GetRequiredWarmupBars() => PatternFlagParameterLimits.WarmupBars;
    public override void Validate()
    {
        ThrowIfOutOfRange(MinCupBars, MinCupBound, MaxCup, nameof(MinCupBars));
        ThrowIfOutOfRange(MinHandleBars, MinHandleBound, MaxHandle, nameof(MinHandleBars));
        ThrowIfOutOfRange(MaxHandleVolumePercent, (double)MinHandleVolumePercent, (double)MaxHandleVolumePercentBound, nameof(MaxHandleVolumePercent));
    }
}

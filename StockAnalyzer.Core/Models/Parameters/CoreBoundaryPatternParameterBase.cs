using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Shared parameter base for individual boundary-pattern breakout indicators.
/// <see cref="MinFormationBars"/> is declared abstract without range attributes on this base so each
/// sealed subclass owns its exact single <see cref="RangeAttribute"/> and <see cref="CoreParameterRangeAttribute"/>
/// without reflection inheritance conflicts (<see cref="System.Reflection.AmbiguousMatchException"/>).
/// </summary>
public abstract class CoreBoundaryPatternParameterBase : CoreIndicatorParameterBase
{
    public const int MinFormationBarsBound = CoreBoundaryBreakoutParameter.MinSpan + 1;
    public const int DefaultFormationBars = CoreBoundaryBreakoutParameter.MinSpan + 1;
    public const int MaxGeneralFormationBars = CoreBoundaryBreakoutParameter.MaxSpan + 1;
    public const int MaxPennantFormationBars = CoreBoundaryBreakoutParameter.MaxPennantSpan + 1;

    private int _minFormationBars = DefaultFormationBars;

    /// <summary>Upper inclusive bound for <see cref="MinFormationBars"/> on this concrete indicator parameter type.</summary>
    protected abstract int MaxFormationBars { get; }

    protected int MinFormationBarsValue
    {
        get => _minFormationBars;
        set => SetProperty(ref _minFormationBars, value, nameof(MinFormationBars));
    }

    public abstract int MinFormationBars { get; set; }

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 0;

    public override void Validate()
        => ThrowIfOutOfRange(MinFormationBars, MinFormationBarsBound, MaxFormationBars, nameof(MinFormationBars));
}

public sealed class CoreRectangleParameter : CoreBoundaryPatternParameterBase
{
    protected override int MaxFormationBars => MaxGeneralFormationBars;

    [CoreParameterRange(MinFormationBarsBound, MaxGeneralFormationBars)]
    [Range(MinFormationBarsBound, MaxGeneralFormationBars)]
    [DisplayName("Minimum Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last rectangle pivots.")]
    [Category("General")]
    public override int MinFormationBars
    {
        get => MinFormationBarsValue;
        set => MinFormationBarsValue = value;
    }
}

public sealed class CoreRisingWedgeParameter : CoreBoundaryPatternParameterBase
{
    protected override int MaxFormationBars => MaxGeneralFormationBars;

    [CoreParameterRange(MinFormationBarsBound, MaxGeneralFormationBars)]
    [Range(MinFormationBarsBound, MaxGeneralFormationBars)]
    [DisplayName("Minimum Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last rising wedge pivots.")]
    [Category("General")]
    public override int MinFormationBars
    {
        get => MinFormationBarsValue;
        set => MinFormationBarsValue = value;
    }
}

public sealed class CoreFallingWedgeParameter : CoreBoundaryPatternParameterBase
{
    protected override int MaxFormationBars => MaxGeneralFormationBars;

    [CoreParameterRange(MinFormationBarsBound, MaxGeneralFormationBars)]
    [Range(MinFormationBarsBound, MaxGeneralFormationBars)]
    [DisplayName("Minimum Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last falling wedge pivots.")]
    [Category("General")]
    public override int MinFormationBars
    {
        get => MinFormationBarsValue;
        set => MinFormationBarsValue = value;
    }
}

public sealed class CoreAscendingTriangleParameter : CoreBoundaryPatternParameterBase
{
    protected override int MaxFormationBars => MaxGeneralFormationBars;

    [CoreParameterRange(MinFormationBarsBound, MaxGeneralFormationBars)]
    [Range(MinFormationBarsBound, MaxGeneralFormationBars)]
    [DisplayName("Minimum Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last ascending triangle pivots.")]
    [Category("General")]
    public override int MinFormationBars
    {
        get => MinFormationBarsValue;
        set => MinFormationBarsValue = value;
    }
}

public sealed class CoreDescendingTriangleParameter : CoreBoundaryPatternParameterBase
{
    protected override int MaxFormationBars => MaxGeneralFormationBars;

    [CoreParameterRange(MinFormationBarsBound, MaxGeneralFormationBars)]
    [Range(MinFormationBarsBound, MaxGeneralFormationBars)]
    [DisplayName("Minimum Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last descending triangle pivots.")]
    [Category("General")]
    public override int MinFormationBars
    {
        get => MinFormationBarsValue;
        set => MinFormationBarsValue = value;
    }
}

public sealed class CoreSymmetricTriangleParameter : CoreBoundaryPatternParameterBase
{
    protected override int MaxFormationBars => MaxGeneralFormationBars;

    [CoreParameterRange(MinFormationBarsBound, MaxGeneralFormationBars)]
    [Range(MinFormationBarsBound, MaxGeneralFormationBars)]
    [DisplayName("Minimum Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last symmetric triangle pivots.")]
    [Category("General")]
    public override int MinFormationBars
    {
        get => MinFormationBarsValue;
        set => MinFormationBarsValue = value;
    }
}

public sealed class CorePennantParameter : CoreBoundaryPatternParameterBase
{
    protected override int MaxFormationBars => MaxPennantFormationBars;

    [CoreParameterRange(MinFormationBarsBound, MaxPennantFormationBars)]
    [Range(MinFormationBarsBound, MaxPennantFormationBars)]
    [DisplayName("Minimum Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last pennant pivots.")]
    [Category("General")]
    public override int MinFormationBars
    {
        get => MinFormationBarsValue;
        set => MinFormationBarsValue = value;
    }
}

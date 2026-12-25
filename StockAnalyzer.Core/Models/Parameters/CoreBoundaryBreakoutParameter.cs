using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreBoundaryBreakoutParameter : CoreIndicatorParameterBase
{
    internal const int PivotCount = 4, MinSpan = 3, MaxSpan = 60, MaxAge = 90;
    internal const int MaxPennantSpan = 15, PoleLookback = 10;
    internal const decimal FlatFraction = 0.01m, PoleFraction = 0.10m;

    // Public result codes, not adjustable indicator settings.
    internal enum ShapeCode { None, Rectangle, RisingWedge, FallingWedge, AscendingTriangle, DescendingTriangle, SymmetricTriangle, Pennant }

    private int _minRectangleFormationBars = MinSpan + 1;
    [CoreParameterRange(MinSpan + 1, MaxSpan + 1)]
    [Range(MinSpan + 1, MaxSpan + 1)]
    [DisplayName("Minimum Rectangle Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last rectangle pivots.")]
    [Category("General")]
    public int MinRectangleFormationBars
    {
        get => _minRectangleFormationBars;
        set => SetProperty(ref _minRectangleFormationBars, value);
    }

    private int _minRisingWedgeFormationBars = MinSpan + 1;
    [CoreParameterRange(MinSpan + 1, MaxSpan + 1)]
    [Range(MinSpan + 1, MaxSpan + 1)]
    [DisplayName("Minimum Rising Wedge Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last rising wedge pivots.")]
    [Category("General")]
    public int MinRisingWedgeFormationBars
    {
        get => _minRisingWedgeFormationBars;
        set => SetProperty(ref _minRisingWedgeFormationBars, value);
    }

    private int _minFallingWedgeFormationBars = MinSpan + 1;
    [CoreParameterRange(MinSpan + 1, MaxSpan + 1)]
    [Range(MinSpan + 1, MaxSpan + 1)]
    [DisplayName("Minimum Falling Wedge Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last falling wedge pivots.")]
    [Category("General")]
    public int MinFallingWedgeFormationBars
    {
        get => _minFallingWedgeFormationBars;
        set => SetProperty(ref _minFallingWedgeFormationBars, value);
    }

    private int _minAscendingTriangleFormationBars = MinSpan + 1;
    [CoreParameterRange(MinSpan + 1, MaxSpan + 1)]
    [Range(MinSpan + 1, MaxSpan + 1)]
    [DisplayName("Minimum Ascending Triangle Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last ascending triangle pivots.")]
    [Category("General")]
    public int MinAscendingTriangleFormationBars
    {
        get => _minAscendingTriangleFormationBars;
        set => SetProperty(ref _minAscendingTriangleFormationBars, value);
    }

    private int _minDescendingTriangleFormationBars = MinSpan + 1;
    [CoreParameterRange(MinSpan + 1, MaxSpan + 1)]
    [Range(MinSpan + 1, MaxSpan + 1)]
    [DisplayName("Minimum Descending Triangle Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last descending triangle pivots.")]
    [Category("General")]
    public int MinDescendingTriangleFormationBars
    {
        get => _minDescendingTriangleFormationBars;
        set => SetProperty(ref _minDescendingTriangleFormationBars, value);
    }

    private int _minSymmetricTriangleFormationBars = MinSpan + 1;
    [CoreParameterRange(MinSpan + 1, MaxSpan + 1)]
    [Range(MinSpan + 1, MaxSpan + 1)]
    [DisplayName("Minimum Symmetric Triangle Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last symmetric triangle pivots.")]
    [Category("General")]
    public int MinSymmetricTriangleFormationBars
    {
        get => _minSymmetricTriangleFormationBars;
        set => SetProperty(ref _minSymmetricTriangleFormationBars, value);
    }

    private int _minPennantFormationBars = MinSpan + 1;
    [CoreParameterRange(MinSpan + 1, MaxPennantSpan + 1)]
    [Range(MinSpan + 1, MaxPennantSpan + 1)]
    [DisplayName("Minimum Pennant Formation Bars")]
    [Description("Minimum inclusive source bars between the first and last pennant pivots.")]
    [Category("General")]
    public int MinPennantFormationBars
    {
        get => _minPennantFormationBars;
        set => SetProperty(ref _minPennantFormationBars, value);
    }

    internal int MinimumFor(ShapeCode shape) => shape switch
    {
        ShapeCode.Rectangle => MinRectangleFormationBars,
        ShapeCode.RisingWedge => MinRisingWedgeFormationBars,
        ShapeCode.FallingWedge => MinFallingWedgeFormationBars,
        ShapeCode.AscendingTriangle => MinAscendingTriangleFormationBars,
        ShapeCode.DescendingTriangle => MinDescendingTriangleFormationBars,
        ShapeCode.SymmetricTriangle => MinSymmetricTriangleFormationBars,
        ShapeCode.Pennant => MinPennantFormationBars,
        _ => MinSpan + 1
    };

    public override string GetDisplayName(string indicatorType) => indicatorType;
    public override int GetRequiredWarmupBars() => 0;
    public override void Validate()
    {
        ThrowIfOutOfRange(MinRectangleFormationBars, MinSpan + 1, MaxSpan + 1, nameof(MinRectangleFormationBars));
        ThrowIfOutOfRange(MinRisingWedgeFormationBars, MinSpan + 1, MaxSpan + 1, nameof(MinRisingWedgeFormationBars));
        ThrowIfOutOfRange(MinFallingWedgeFormationBars, MinSpan + 1, MaxSpan + 1, nameof(MinFallingWedgeFormationBars));
        ThrowIfOutOfRange(MinAscendingTriangleFormationBars, MinSpan + 1, MaxSpan + 1, nameof(MinAscendingTriangleFormationBars));
        ThrowIfOutOfRange(MinDescendingTriangleFormationBars, MinSpan + 1, MaxSpan + 1, nameof(MinDescendingTriangleFormationBars));
        ThrowIfOutOfRange(MinSymmetricTriangleFormationBars, MinSpan + 1, MaxSpan + 1, nameof(MinSymmetricTriangleFormationBars));
        ThrowIfOutOfRange(MinPennantFormationBars, MinSpan + 1, MaxPennantSpan + 1, nameof(MinPennantFormationBars));
    }
}

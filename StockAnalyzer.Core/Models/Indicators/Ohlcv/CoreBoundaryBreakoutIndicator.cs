using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.BoundaryBreakout)]
public sealed class CoreBoundaryBreakoutIndicator : CoreIndicatorBase
{
    private static readonly (string Name, IndicatorColor Color)[] ShapeStyles =
    [
        (nameof(Rectangle), IndicatorDefaultConstants.Blue),
        (nameof(RisingWedge), IndicatorDefaultConstants.Orange),
        (nameof(FallingWedge), IndicatorDefaultConstants.Cyan),
        (nameof(AscendingTriangle), IndicatorDefaultConstants.Purple),
        (nameof(DescendingTriangle), IndicatorDefaultConstants.LightBlue),
        (nameof(SymmetricTriangle), IndicatorDefaultConstants.DeepPurple),
        (nameof(Pennant), IndicatorDefaultConstants.PatternFlagGranvilleSell4Color),
    ];
    private CoreBoundaryBreakoutParameter _parameters = new();
    private decimal?[][] _flags = [];
    private IReadOnlyList<decimal?> _break = Array.Empty<decimal?>();
    public override string Name => "Boundary Breakout";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Shape => Values;
    public IReadOnlyList<decimal?> Break => Values.Count == 0 ? Array.Empty<decimal?>() : _break;

    public IReadOnlyList<decimal?> Rectangle => Flag(CoreBoundaryBreakoutParameter.ShapeCode.Rectangle);
    public IReadOnlyList<decimal?> RisingWedge => Flag(CoreBoundaryBreakoutParameter.ShapeCode.RisingWedge);
    public IReadOnlyList<decimal?> FallingWedge => Flag(CoreBoundaryBreakoutParameter.ShapeCode.FallingWedge);
    public IReadOnlyList<decimal?> AscendingTriangle => Flag(CoreBoundaryBreakoutParameter.ShapeCode.AscendingTriangle);
    public IReadOnlyList<decimal?> DescendingTriangle => Flag(CoreBoundaryBreakoutParameter.ShapeCode.DescendingTriangle);
    public IReadOnlyList<decimal?> SymmetricTriangle => Flag(CoreBoundaryBreakoutParameter.ShapeCode.SymmetricTriangle);
    public IReadOnlyList<decimal?> Pennant => Flag(CoreBoundaryBreakoutParameter.ShapeCode.Pennant);

    private IReadOnlyList<decimal?> Flag(CoreBoundaryBreakoutParameter.ShapeCode code) =>
        Values.Count == 0 ? Array.Empty<decimal?>() : _flags[(int)code - 1];

    internal static bool IsShapeSeries(string? name)
    {
        foreach (var style in ShapeStyles)
            if (Rendering.SeriesRenderStyleCatalog.AreSeriesNamesEquivalent(IndicatorType.BoundaryBreakout, style.Name, name)) return true;
        return false;
    }

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreBoundaryBreakoutParameter p)
            _parameters = (CoreBoundaryBreakoutParameter)p.Clone();
    }

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.BoundaryBreakout, Category = CoreIndicatorCategory.Trend,
        IsEnabled = false, IsOverlay = false, ParameterObject = new CoreBoundaryBreakoutParameter(),
        Color = IndicatorDefaultConstants.Blue, Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors = new(ShapeStyles.Select(style => new SeriesColorConfig
        { Name = style.Name, DisplayName = style.Name, Color = style.Color, TargetSeries = [style.Name] }))
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.BoundaryBreakout));
    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = candles.Count;
        DateTime previous = default;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var c = candles[i];
            if (c is null || (i != 0 && c.Timestamp <= previous))
                return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
            previous = c.Timestamp;
        }
        var shape = new decimal?[count];
        var breaks = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            BoundaryBreakoutMath.Fill(new PatternSeriesContext(bars, count), shape, breaks, token, _parameters);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        var series = new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = shape, [nameof(Shape)] = shape, [nameof(Break)] = breaks
        };
        var flags = new decimal?[ShapeStyles.Length][];
        for (int j = 0; j < flags.Length; j++)
        {
            var column = flags[j] = new decimal?[count];
            series.Add(ShapeStyles[j].Name, column);
        }
        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            if (shape[t] is not { } code) continue;
            for (int j = 0; j < flags.Length; j++) flags[j][t] = code == j + 1 ? 1m : 0m;
        }
        _values.AddRange(shape);
        _break = breaks;
        _flags = flags;
        return IndicatorResult.Success(series);
    }
}

using System.Buffers;
using System.Collections.Frozen;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

/// <summary>
/// Shared implementation base for the 7 individual boundary-pattern breakout indicators split out from
/// legacy <see cref="CoreBoundaryBreakoutIndicator"/>. Outputs <see cref="Breakout"/> (<c>Main</c> alias,
/// <c>-1m / 0m / +1m</c> 2-color sub-chart histogram) and <see cref="Formation"/> (<c>0m / 1m</c> chart-suppressed
/// boolean flag available in DataWindow, Screener, Backtest, and MCP).
/// </summary>
public abstract class CoreBoundaryPatternIndicatorBase : CoreIndicatorBase
{
    public const string BreakoutDisplayName = "Breakout Signal";

    /// <summary>Ordered list preserving declaration order for deterministic catalog and Screener group building.</summary>
    public static readonly IReadOnlyList<IndicatorType> OrderedTypes =
    [
        IndicatorType.Rectangle,
        IndicatorType.RisingWedge,
        IndicatorType.FallingWedge,
        IndicatorType.AscendingTriangle,
        IndicatorType.DescendingTriangle,
        IndicatorType.SymmetricTriangle,
        IndicatorType.Pennant,
    ];

    /// <summary>Single source of truth for the 7 individual boundary-pattern <see cref="IndicatorType"/> values.</summary>
    public static readonly FrozenSet<IndicatorType> AllTypes = OrderedTypes.ToFrozenSet();

    public static bool IsBoundaryPatternType(IndicatorType? type)
        => type is { } t && AllTypes.Contains(t);

    private int _minFormationBars = CoreBoundaryPatternParameterBase.DefaultFormationBars;
    private IReadOnlyList<decimal?> _formation = Array.Empty<decimal?>();

    protected abstract IndicatorType IndicatorTypeEnum { get; }
    internal abstract CoreBoundaryBreakoutParameter.ShapeCode TargetShape { get; }
    protected abstract CoreBoundaryPatternParameterBase CreateDefaultParameter();

    public override string Name => IndicatorTypeEnum.GetDescription();
    public override bool IsOverlay => false;

    public IReadOnlyList<decimal?> Breakout => Values;
    public IReadOnlyList<decimal?> Formation => Values.Count == 0 ? Array.Empty<decimal?>() : _formation;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreBoundaryPatternParameterBase p)
        {
            p.Validate();
            _minFormationBars = p.MinFormationBars;
        }
    }

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorTypeEnum,
        Category = CoreIndicatorCategory.PatternRecognition,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = CreateDefaultParameter(),
        Color = IndicatorDefaultConstants.MacdHistogramColor,
        UpColor = IndicatorDefaultConstants.MacdHistogramUpColor,
        DownColor = IndicatorDefaultConstants.MacdHistogramDownColor,
        UseUpDownColors = true,
        IncludeZeroBaseline = true,
        MinValue = IndicatorDefaultConstants.PatternFlagBidirectionalMinValue,
        MaxValue = IndicatorDefaultConstants.PatternFlagMaxValue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors = new(
        [
            new SeriesColorConfig
            {
                Name = nameof(Breakout),
                DisplayName = BreakoutDisplayName,
                Color = IndicatorDefaultConstants.MacdHistogramColor,
                TargetSeries = [nameof(Breakout)],
            }
        ])
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateCore(candles, default);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorTypeEnum));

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
            {
                _formation = Array.Empty<decimal?>();
                return IndicatorResult.Failure(string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"Invalid candle at index {i}: null or non-increasing timestamp."));
            }
            previous = c.Timestamp;
        }

        var breakout = new decimal?[count];
        var formation = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            BoundaryBreakoutMath.FillSingleShape(
                new PatternSeriesContext(bars, count),
                TargetShape,
                _minFormationBars,
                breakout,
                formation,
                token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(breakout);
        _formation = formation;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>(3)
        {
            [IndicatorResult.MainSeriesName] = breakout,
            [nameof(Breakout)] = breakout,
            [nameof(Formation)] = formation,
        });
    }
}

[StockAnalyzerIndicator(IndicatorType.Rectangle)]
public sealed class CoreRectangleIndicator : CoreBoundaryPatternIndicatorBase
{
    protected override IndicatorType IndicatorTypeEnum => IndicatorType.Rectangle;
    internal override CoreBoundaryBreakoutParameter.ShapeCode TargetShape => CoreBoundaryBreakoutParameter.ShapeCode.Rectangle;
    protected override CoreBoundaryPatternParameterBase CreateDefaultParameter() => new CoreRectangleParameter();
}

[StockAnalyzerIndicator(IndicatorType.RisingWedge)]
public sealed class CoreRisingWedgeIndicator : CoreBoundaryPatternIndicatorBase
{
    protected override IndicatorType IndicatorTypeEnum => IndicatorType.RisingWedge;
    internal override CoreBoundaryBreakoutParameter.ShapeCode TargetShape => CoreBoundaryBreakoutParameter.ShapeCode.RisingWedge;
    protected override CoreBoundaryPatternParameterBase CreateDefaultParameter() => new CoreRisingWedgeParameter();
}

[StockAnalyzerIndicator(IndicatorType.FallingWedge)]
public sealed class CoreFallingWedgeIndicator : CoreBoundaryPatternIndicatorBase
{
    protected override IndicatorType IndicatorTypeEnum => IndicatorType.FallingWedge;
    internal override CoreBoundaryBreakoutParameter.ShapeCode TargetShape => CoreBoundaryBreakoutParameter.ShapeCode.FallingWedge;
    protected override CoreBoundaryPatternParameterBase CreateDefaultParameter() => new CoreFallingWedgeParameter();
}

[StockAnalyzerIndicator(IndicatorType.AscendingTriangle)]
public sealed class CoreAscendingTriangleIndicator : CoreBoundaryPatternIndicatorBase
{
    protected override IndicatorType IndicatorTypeEnum => IndicatorType.AscendingTriangle;
    internal override CoreBoundaryBreakoutParameter.ShapeCode TargetShape => CoreBoundaryBreakoutParameter.ShapeCode.AscendingTriangle;
    protected override CoreBoundaryPatternParameterBase CreateDefaultParameter() => new CoreAscendingTriangleParameter();
}

[StockAnalyzerIndicator(IndicatorType.DescendingTriangle)]
public sealed class CoreDescendingTriangleIndicator : CoreBoundaryPatternIndicatorBase
{
    protected override IndicatorType IndicatorTypeEnum => IndicatorType.DescendingTriangle;
    internal override CoreBoundaryBreakoutParameter.ShapeCode TargetShape => CoreBoundaryBreakoutParameter.ShapeCode.DescendingTriangle;
    protected override CoreBoundaryPatternParameterBase CreateDefaultParameter() => new CoreDescendingTriangleParameter();
}

[StockAnalyzerIndicator(IndicatorType.SymmetricTriangle)]
public sealed class CoreSymmetricTriangleIndicator : CoreBoundaryPatternIndicatorBase
{
    protected override IndicatorType IndicatorTypeEnum => IndicatorType.SymmetricTriangle;
    internal override CoreBoundaryBreakoutParameter.ShapeCode TargetShape => CoreBoundaryBreakoutParameter.ShapeCode.SymmetricTriangle;
    protected override CoreBoundaryPatternParameterBase CreateDefaultParameter() => new CoreSymmetricTriangleParameter();
}

[StockAnalyzerIndicator(IndicatorType.Pennant)]
public sealed class CorePennantIndicator : CoreBoundaryPatternIndicatorBase
{
    protected override IndicatorType IndicatorTypeEnum => IndicatorType.Pennant;
    internal override CoreBoundaryBreakoutParameter.ShapeCode TargetShape => CoreBoundaryBreakoutParameter.ShapeCode.Pennant;
    protected override CoreBoundaryPatternParameterBase CreateDefaultParameter() => new CorePennantParameter();
}

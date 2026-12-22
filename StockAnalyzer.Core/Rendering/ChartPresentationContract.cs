using StockAnalyzer.Core.Models;
using StockAnalyzer.Utils;

namespace StockAnalyzer.Core.Rendering;

/// <summary>Explicit runtime selections. A null scale is not a generic override of a specialized axis.</summary>
internal sealed record ChartPresentationOptions(
    PriceScaleType? PriceScale = null,
    ChartNormalizationMode Normalization = ChartNormalizationMode.None,
    ChartPresentationBounds? ManualBounds = null,
    AiChartBaselineOptions? Baseline = null,
    AiChartMinimalOptions? Minimal = null);

/// <summary>Decimal bounds in the price panel's effective geometry domain.</summary>
internal readonly record struct ChartPresentationBounds(decimal Min, decimal Max);

internal enum ChartPresentationUnit { RawPrice, Index100, Percent }

internal enum ChartPresentationBaseSource { FirstDrawnClose }

internal readonly record struct ChartPresentationReference(decimal Price, DateTime Date, ChartPresentationBaseSource Source);

/// <summary>Immutable presentation for the existing typed render contract; not persisted chart state.</summary>
internal sealed class ChartPresentationContract
{
    public const string NonPositiveLogPriceCode = "NON_POSITIVE_LOG_PRICE";

    private static readonly CoordinateTransform Transform = new();

    private ChartPresentationContract(ResolvedChartRenderSpec chart, ChartPresentationOptions options,
        ChartPresentationReference? rawPercentReference = null)
    {
        Chart = chart;
        Options = options;
        RawPercentReference = rawPercentReference;
    }

    public ResolvedChartRenderSpec Chart { get; }
    public ChartPresentationOptions Options { get; }
    internal ChartPresentationReference? RawPercentReference { get; }

    public bool SupportsPriceTimeAxis => UsesPriceTimeAxis(Chart);

    /// <summary>Null preserves an unspecified scale. This presentation contract selects no default.</summary>
    public PriceScaleType? ExplicitPriceScale => Options.PriceScale;

    /// <summary>Percent labeling alone still uses raw price coordinates.</summary>
    public ChartPresentationUnit? GeometryUnit => !SupportsPriceTimeAxis ? null : Options.Normalization switch
    {
        ChartNormalizationMode.Index100 => ChartPresentationUnit.Index100,
        ChartNormalizationMode.PercentChange => ChartPresentationUnit.Percent,
        _ => ChartPresentationUnit.RawPrice,
    };

    public ChartPresentationUnit? AxisUnit => ExplicitPriceScale == PriceScaleType.Percent
        ? ChartPresentationUnit.Percent
        : GeometryUnit;

    /// <summary>Validates shape and explicit options before any market data is loaded.</summary>
    public static ChartPresentationContract Resolve(ResolvedChartRenderSpec chart, ChartPresentationOptions options)
    {
        ArgumentNullException.ThrowIfNull(chart);
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(chart.ChartType) || chart.AxisKind != ChartTypeRenderContract.AxisKind(chart.ChartType))
            throw new ArgumentException("The chart type does not match its declared axis kind.", nameof(chart));

        if (options.PriceScale is { } scale && !Enum.IsDefined(scale))
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown price scale.");
        if (!Enum.IsDefined(options.Normalization))
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown normalization.");
        if (options.PriceScale == PriceScaleType.Percent && options.Normalization != ChartNormalizationMode.None)
            throw new ArgumentException("A Percent price axis cannot be combined with normalization.", nameof(options));
        if (!UsesPriceTimeAxis(chart) && (options.PriceScale.HasValue || options.ManualBounds.HasValue))
            throw new ArgumentException("The chart type does not allow generic price scale or manual bounds.", nameof(options));

        bool baselineEnabled = options.Baseline is { Mode: not AiChartBaselineMode.Off };
        if (!ChartTypeRenderContract.UsesCloseStyle(chart.ChartType)
            && (options.Normalization != ChartNormalizationMode.None || baselineEnabled))
            throw new ArgumentException("Normalization and baselines require a line or area price series.", nameof(options));
        if (options.Baseline is { } baseline)
        {
            if (!Enum.IsDefined(baseline.Mode) || !Enum.IsDefined(baseline.LineStyle))
                throw new ArgumentException("Unknown baseline mode or line style.", nameof(options));
            if (baseline.Mode == AiChartBaselineMode.Value
                && (baseline.Value is not { } value || !BaselineCrossingMath.IsWithinBaselineRange(value)))
                throw new ArgumentException("An explicit baseline requires an in-range value.", nameof(options));
        }

        if (options.Minimal is { } minimal && (minimal.PaddingPx < 0 || minimal.PaddingPx > AiChartMinimalOptions.MaxPaddingPx))
            throw new ArgumentOutOfRangeException(nameof(options), minimal.PaddingPx,
                $"Minimal padding must be between 0 and {AiChartMinimalOptions.MaxPaddingPx} pixels.");

        if (options.ManualBounds is { } bounds)
            ValidateBounds(bounds, options.PriceScale);

        return new ChartPresentationContract(chart, options);
    }

    /// <summary>Binds the positive first displayed Line close as the GUI raw Percent label reference.</summary>
    internal ChartPresentationContract WithPositiveRawPercentReference(CandleData firstDrawn)
    {
        if (Chart.ChartType != ChartType.Line || ExplicitPriceScale != PriceScaleType.Percent
            || Options.Normalization != ChartNormalizationMode.None)
            throw new NotSupportedException("This raw Percent path requires an unnormalized typed Line.");
        if (firstDrawn.Close <= 0m)
            throw new AiChartRenderException(AiChartRenderException.InvalidBaseValueCode,
                "The first displayed close must be positive for a raw Percent axis.");
        return new(Chart, Options, new(firstDrawn.Close, firstDrawn.Timestamp, ChartPresentationBaseSource.FirstDrawnClose));
    }

    // GUI axis conversion orders decimal division before the percentage multiplication.
    internal decimal RawPercentAt(decimal rawPrice)
    {
        if (RawPercentReference is not { } reference)
            throw new InvalidOperationException("The raw Percent reference has not been bound.");
        try
        {
            return (rawPrice - reference.Price) / reference.Price * 100m;
        }
        catch (OverflowException)
        {
            throw new AiChartRenderException(AiChartRenderException.InvalidBaseValueCode,
                "The first displayed close and raw axis value cannot be converted to Percent within Decimal range.");
        }
    }

    /// <summary>Uses the first actually drawn close only for normalization, never for a raw Percent axis by assumption.</summary>
    public ChartNormalizationResult NormalizeDrawn(
        ReadOnlySpan<CandleData> drawn, Span<decimal> destination, int minBars, int? requestedBars,
        out ChartPresentationReference? reference)
    {
        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(drawn, destination, Options.Normalization, minBars, requestedBars);
        reference = result.IsSuccess && Options.Normalization != ChartNormalizationMode.None && result.BaseClose is { } basis
            ? new ChartPresentationReference(basis, drawn[0].Timestamp.Date, ChartPresentationBaseSource.FirstDrawnClose)
            : null;
        return result;
    }

    /// <summary>Validates actual consumed values in a price-domain series after any normalization. Nulls remain gaps.</summary>
    public void ValidatePriceDomain(ReadOnlySpan<decimal?> values)
    {
        if (ExplicitPriceScale != PriceScaleType.Log)
            return;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] is { } value && value <= 0m)
                RequirePositiveLog(value, FormattableString.Invariant($"price-domain value at position {i}"));
        }
    }

    /// <summary>Maps a validated, in-bounds price value into panel-local Y using the stock coordinate transform.</summary>
    /// <remarks>The renderer owns clipping of geometry that extends past the bounds.</remarks>
    public double ProjectInBoundsY(decimal value, ChartPresentationBounds autoBounds, double height)
    {
        PriceScaleType scale = ExplicitPriceScale ?? throw new InvalidOperationException("Projection requires an explicit generic price scale.");
        if (!double.IsFinite(height) || height <= 0d)
            throw new ArgumentOutOfRangeException(nameof(height), "Panel height must be positive and finite.");

        ChartPresentationBounds bounds = Options.ManualBounds ?? autoBounds;
        ValidateBounds(bounds, scale);
        if (scale == PriceScaleType.Log)
            RequirePositiveLog(value, "price-domain value");

        if (value < bounds.Min || value > bounds.Max)
            throw new ArgumentOutOfRangeException(nameof(value), "Projection requires an in-bounds value; clipping belongs to the renderer.");

        return Transform.GetY(value, bounds.Max, bounds.Min, height,
            isLogScale: scale == PriceScaleType.Log, isInverted: scale == PriceScaleType.Inverted);
    }

    /// <summary>Calculates the split at the validated explicit Value baseline without joining gaps.</summary>
    /// <remarks>Auto and FirstClose remain resolved by the existing renderer, not by this standalone contract.</remarks>
    public bool TryGetExplicitBaselineCrossing(decimal? first, decimal? last, out decimal t)
    {
        if (Options.Baseline is { Mode: AiChartBaselineMode.Value, Value: { } baseline } && first is { } v0 && last is { } v1)
            return BaselineCrossingMath.TryComputeCrossingT(v0, v1, baseline, out t);
        t = 0m;
        return false;
    }

    private static bool UsesPriceTimeAxis(ResolvedChartRenderSpec chart) => chart.AxisKind == ChartRenderAxisKind.Time
        && chart.ChartType is ChartType.Candlestick or ChartType.HeikinAshi or ChartType.Line
            or ChartType.Area or ChartType.Dot or ChartType.OHLCBar or ChartType.Invisible;

    private static void ValidateBounds(ChartPresentationBounds bounds, PriceScaleType? scale)
    {
        if (scale == PriceScaleType.Log)
        {
            RequirePositiveLog(bounds.Min, "minimum price bound");
            RequirePositiveLog(bounds.Max, "maximum price bound");
        }
        if (bounds.Min >= bounds.Max)
            throw new ArgumentException("Minimum price bound must be less than maximum price bound.", nameof(bounds));
    }

    private static void RequirePositiveLog(decimal value, string origin)
    {
        if (value <= 0m)
            throw new AiChartRenderException(NonPositiveLogPriceCode,
                FormattableString.Invariant($"A logarithmic axis requires a positive {origin} (received {value})."));
    }
}

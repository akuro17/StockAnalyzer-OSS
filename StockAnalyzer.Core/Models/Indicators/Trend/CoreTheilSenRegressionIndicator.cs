using System.Buffers;
using System.Threading;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Models.Indicators.Trend;

/// <summary>
/// Rolling robust regression line of the last <see cref="Period"/> prices (<see cref="RobustRegressionMath"/>, price-native <see cref="decimal"/> arithmetic): the Theil-Sen line (median of all pair slopes)
/// or, with <see cref="UseSiegelMedian"/>, the Siegel repeated-median line. <c>Main</c> = the line value at the newest bar of the window (a price); <c>UpperBand</c> and <c>LowerBand</c> =
/// <c>Main</c> +/- <see cref="BandMultiplier"/> x 1.4826 x the median absolute deviation of the residuals. <c>Slope</c> (price per bar) and <c>Intercept</c> (the line value at the OLDEST bar of the
/// window, so it is window-relative) are chart-suppressed: they are not price levels of the bar (see <see cref="IndicatorChartSuppression"/>).
/// The static <see cref="CoreIndicatorBase.Calculate"/> path enforces <see cref="IndicatorDefaultConstants.TheilSenMaxPeriod"/>; <see cref="CalculateWithProfile"/> dynamically bounds the window via
/// <see cref="ResolvedPerformanceResources"/> using the O(K * W log W) (K &lt;= 128) Theil-Sen solver above the legacy limit. Null for bars before bar <c>Period - 1</c> and for a window with a missing price.
/// Causal: bar t uses bars &lt;= t only.
/// </summary>
[StockAnalyzerIndicator(IndicatorType.TheilSenRegression)]
public class CoreTheilSenRegressionIndicator : CoreIndicatorBase, IProfileAwareIndicator
{
    public const string UpperBandSeriesName = nameof(UpperBand);
    public const string LowerBandSeriesName = nameof(LowerBand);
    public const string SlopeSeriesName = nameof(Slope);
    public const string InterceptSeriesName = nameof(Intercept);

    public override bool IsOverlay => true;

    public int Period { get; set; } = IndicatorDefaultConstants.TheilSenDefaultPeriod;

    public double BandMultiplier { get; set; } = IndicatorDefaultConstants.TheilSenDefaultBandMultiplier;

    public bool UseSiegelMedian { get; set; } = IndicatorDefaultConstants.TheilSenDefaultUseSiegelMedian;

    public List<decimal?> UpperBand { get; } = new();

    public List<decimal?> LowerBand { get; } = new();

    public List<decimal?> Slope { get; } = new();

    public List<decimal?> Intercept { get; } = new();

    public override string Name => UseSiegelMedian ? $"Siegel Regression ({Period})" : $"Theil-Sen Regression ({Period})";

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreTheilSenRegressionParameter p)
        {
            p.Validate();
            ConfigureUnchecked(p);
        }
    }

    public void ConfigureUnchecked(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreTheilSenRegressionParameter p)
        {
            Period = p.Period;
            BandMultiplier = p.BandMultiplier;
            UseSiegelMedian = p.UseSiegelMedian;
        }
    }

    public IndicatorResourceMetadata ResourceMetadata { get; } =
        new(IndicatorComplexityClass.LogLinear, BytesPerElement: 72);

    public IIndicatorResult CalculateWithProfile(
        IReadOnlyList<CoreCandleData> candles,
        ResolvedPerformanceResources resources,
        ICollection<string>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return CalculateGuardedWithProfile(
            candles,
            (c, ct) => CalculateInternal(c, resources.MaxIndicatorPeriod.Value, useScalable: true, resources, warnings, ct),
            cancellationToken,
            warnings);
    }

    public IIndicatorResult CalculateSeriesWithProfile(
        IReadOnlyList<decimal?> series,
        ResolvedPerformanceResources resources,
        IReadOnlyList<decimal?>? dynamicPeriods = null,
        ICollection<string>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return CalculateSeriesViaCandleRunner(series, c => CalculateWithProfile(c, resources, warnings, cancellationToken));
    }

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateInternal(candles, IndicatorDefaultConstants.TheilSenMaxPeriod, useScalable: false, resources: null, warnings: null, CancellationToken.None);

    private IIndicatorResult CalculateInternal(
        IReadOnlyList<CoreCandleData> candles,
        int maxPeriod,
        bool useScalable,
        ResolvedPerformanceResources? resources,
        ICollection<string>? warnings,
        CancellationToken cancellationToken)
    {
        _values.Clear();
        UpperBand.Clear();
        LowerBand.Clear();
        Slope.Clear();
        Intercept.Clear();

        var parameters = new CoreTheilSenRegressionParameter { Period = Period, BandMultiplier = BandMultiplier, UseSiegelMedian = UseSiegelMedian };
        try
        {
            if (resources is not null)
            {
                parameters.ValidateWithMaxPeriod(maxPeriod);
            }
            else
            {
                parameters.Validate();
            }
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return IndicatorResult.Failure(ex.Message);
        }

        if (resources is not null)
        {
            if (!IndicatorDynamicBudgetHelper.TryValidatePeriodBudget(
                    Name,
                    nameof(Period),
                    Period,
                    IndicatorDefaultConstants.TheilSenMinPeriod,
                    resources,
                    warnings,
                    ResourceMetadata,
                    out string? budgetError))
            {
                return IndicatorResult.Failure(budgetError!);
            }

            if (UseSiegelMedian && Period > RobustRegressionMath.HardMaxWindowLength)
            {
                return IndicatorResult.Failure($"Siegel median Period ({Period}) cannot exceed HardMaxWindowLength ({RobustRegressionMath.HardMaxWindowLength}).");
            }
        }

        decimal? multiplier = IndicatorCalculationHelper.ToDecimalOrNull(BandMultiplier);
        var prices = new PriceSeriesWindow(PriceDataHelper.ExtractPriceSeries(candles, PriceSource));
        bool useScalableTheilSen = useScalable && !UseSiegelMedian && Period > IndicatorDefaultConstants.TheilSenMaxPeriod;
        int fitMaxWindow = Math.Min(maxPeriod, RobustRegressionMath.HardMaxWindowLength);
        decimal[]? rentedScratch = useScalableTheilSen
            ? null
            : ArrayPool<decimal>.Shared.Rent(RobustRegressionMath.ScratchLength(Period, UseSiegelMedian));
        try
        {
            Span<decimal> scratch = rentedScratch ?? Span<decimal>.Empty;
            for (int i = 0; i < prices.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                decimal? main = null;
                decimal? upper = null;
                decimal? lower = null;
                decimal? slope = null;
                decimal? intercept = null;
                int first = i - Period + 1;
                RobustLine line = default;
                if (first >= 0 && multiplier.HasValue && prices.IsComplete(first, i)
                    && (useScalableTheilSen
                        ? RobustRegressionMath.TryFitScalableTheilSen(prices.Values.AsSpan(first, Period), out line, maxPeriod, cancellationToken)
                        : RobustRegressionMath.TryFit(prices.Values.AsSpan(first, Period), UseSiegelMedian, scratch, fitMaxWindow, out line)))
                {
                    try
                    {
                        decimal distance = multiplier.Value * line.ResidualSigma;
                        upper = line.FittedLast + distance;
                        lower = line.FittedLast - distance;
                        main = line.FittedLast;
                        slope = line.Slope;
                        intercept = line.Intercept;
                    }
                    catch (OverflowException)
                    {
                        main = null;
                        upper = null;
                        lower = null;
                        slope = null;
                        intercept = null;
                    }
                }

                _values.Add(main);
                UpperBand.Add(upper);
                LowerBand.Add(lower);
                Slope.Add(slope);
                Intercept.Add(intercept);
            }
        }
        finally
        {
            if (rentedScratch is not null)
            {
                ArrayPool<decimal>.Shared.Return(rentedScratch);
            }
        }

        return CreateAutomaticResult();
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Attributes;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Models.Indicators.Advanced;

/// <summary>
/// Bayesian Online Changepoint Detection (BOCPD, Adams &amp; MacKay 2007) with two-sided recursive CUSUM.
/// <c>Main</c> outputs short-run changepoint probability P(r_t &lt;= 5 | x_{1:t}) bounded in [0, 1];
/// companion series expose <c>ExpectedRunLength</c>, <c>MapRunLength</c>, <c>CusumUp</c>, and <c>CusumDown</c>.
/// Causal: uses only bars &lt;= t.
/// </summary>
[StockAnalyzerIndicator(IndicatorType.Bocpd)]
public class CoreBocpdIndicator : CoreIndicatorBase, IProfileAwareIndicator
{
    public const string ExpectedRunLengthSeriesName = nameof(ExpectedRunLength);
    public const string MapRunLengthSeriesName = nameof(MapRunLength);
    public const string CusumUpSeriesName = nameof(CusumUp);
    public const string CusumDownSeriesName = nameof(CusumDown);

    public override string Name => $"BOCPD Regime ({WarmupPeriod})";

    public override bool IsOverlay => false;

    public double HazardLambda { get; set; } = IndicatorDefaultConstants.BocpdDefaultHazardLambda;

    public int MaxRunLength { get; set; } = IndicatorDefaultConstants.BocpdDefaultMaxRunLength;

    public int WarmupPeriod { get; set; } = IndicatorDefaultConstants.BocpdDefaultWarmupPeriod;

    public double CusumDrift { get; set; } = IndicatorDefaultConstants.BocpdDefaultCusumDrift;

    public double CusumThreshold { get; set; } = IndicatorDefaultConstants.BocpdDefaultCusumThreshold;

    [IndicatorResultIgnore]
    public List<decimal?> ExpectedRunLength { get; } = new();

    [IndicatorResultIgnore]
    public List<decimal?> MapRunLength { get; } = new();

    [IndicatorResultIgnore]
    public List<decimal?> CusumUp { get; } = new();

    [IndicatorResultIgnore]
    public List<decimal?> CusumDown { get; } = new();

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreBocpdParameter p)
        {
            p.Validate();
            ConfigureUnchecked(p);
        }
    }

    public void ConfigureUnchecked(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreBocpdParameter p)
        {
            HazardLambda = p.HazardLambda;
            MaxRunLength = p.MaxRunLength;
            WarmupPeriod = p.WarmupPeriod;
            CusumDrift = p.CusumDrift;
            CusumThreshold = p.CusumThreshold;
            PriceSource = p.PriceSource;
        }
    }

    public IndicatorResourceMetadata ResourceMetadata { get; } =
        new(IndicatorComplexityClass.RunLengthLinear, BytesPerElement: 48, SafePeriodHardCap: 16_384);

    public IIndicatorResult CalculateWithProfile(
        IReadOnlyList<CoreCandleData> candles,
        ResolvedPerformanceResources resources,
        ICollection<string>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return CalculateGuardedWithProfile(
            candles,
            (c, ct) => CalculateInternal(c, resources, warnings, ct),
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
        => CalculateInternal(candles, resources: null, warnings: null, CancellationToken.None);

    private IIndicatorResult CalculateInternal(
        IReadOnlyList<CoreCandleData> candles,
        ResolvedPerformanceResources? resources,
        ICollection<string>? warnings,
        CancellationToken cancellationToken)
    {
        _values.Clear();
        ExpectedRunLength.Clear();
        MapRunLength.Clear();
        CusumUp.Clear();
        CusumDown.Clear();

        var parameters = new CoreBocpdParameter
        {
            HazardLambda = HazardLambda,
            MaxRunLength = MaxRunLength,
            WarmupPeriod = WarmupPeriod,
            CusumDrift = CusumDrift,
            CusumThreshold = CusumThreshold,
            PriceSource = PriceSource
        };

        try
        {
            if (resources is not null)
            {
                parameters.ValidateWithMaxRunLength(resources.MaxIndicatorPeriod.Value);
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

        if (resources is not null && !IndicatorDynamicBudgetHelper.TryValidatePeriodBudget(
                Name,
                nameof(MaxRunLength),
                MaxRunLength,
                IndicatorDefaultConstants.BocpdMinMaxRunLength,
                resources,
                warnings,
                ResourceMetadata,
                out string? budgetError))
        {
            return IndicatorResult.Failure(budgetError!);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (candles == null || candles.Count == 0)
        {
            return CreateMultiSeriesResult();
        }

        var returnWindow = ReturnSeriesWindow.FromPrices(PriceDataHelper.ExtractPriceSeries(candles, PriceSource), useLogReturn: true);
        cancellationToken.ThrowIfCancellationRequested();
        BocpdMath.Compute(
            returnWindow.Returns,
            returnWindow.IsValid,
            WarmupPeriod,
            HazardLambda,
            MaxRunLength,
            CusumDrift,
            CusumThreshold,
            _values,
            ExpectedRunLength,
            MapRunLength,
            CusumUp,
            CusumDown,
            allowDynamicRunLength: resources is not null,
            cancellationToken: cancellationToken);

        return CreateMultiSeriesResult();
    }

    private IIndicatorResult CreateMultiSeriesResult() =>
        IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = _values,
            [ExpectedRunLengthSeriesName] = ExpectedRunLength,
            [MapRunLengthSeriesName] = MapRunLength,
            [CusumUpSeriesName] = CusumUp,
            [CusumDownSeriesName] = CusumDown
        });
}

using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using System;
using System.Collections.Generic;
using System.Threading;

namespace StockAnalyzer.Core.Models.Indicators.Advanced;

[StockAnalyzerIndicator(IndicatorType.FFTCycle)]
public class CoreFFTCycleIndicator : CoreIndicatorBase, IProfileAwareIndicator
{
    public int WindowSize { get; set; } = IndicatorDefaultConstants.FftCycleDefaultWindowSize;
    public override string Name => $"FFT Cycle ({WindowSize})";
    public override bool IsOverlay => false;

    public IndicatorResourceMetadata ResourceMetadata { get; } =
        new(IndicatorComplexityClass.LogLinear, BytesPerElement: 64, SafePeriodHardCap: 16_384);

    public override void Configure(CoreIndicatorParameterBase parameters) => ConfigureUnchecked(parameters);

    public void ConfigureUnchecked(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreFFTCycleParameter p)
        {
            WindowSize = p.WindowSize;
        }
    }

    public List<decimal?> CycleStrength { get; } = new();
    public List<decimal?> Oscillator { get; } = new();

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateFromSamples(candles, CancellationToken.None);

    public IIndicatorResult CalculateWithProfile(
        IReadOnlyList<CoreCandleData> candles,
        ResolvedPerformanceResources resources,
        ICollection<string>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return CalculateGuardedWithProfile(candles, (c, ct) =>
        {
            var parameters = new CoreFFTCycleParameter { WindowSize = WindowSize };
            try
            {
                parameters.ValidateWithMaxWindowSize(resources.MaxIndicatorPeriod.Value);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return IndicatorResult.Failure(ex.Message);
            }

            if (!IndicatorDynamicBudgetHelper.TryValidatePeriodBudget(
                    Name,
                    nameof(WindowSize),
                    WindowSize,
                    IndicatorDefaultConstants.FftCycleMinWindowSize,
                    resources,
                    warnings,
                    ResourceMetadata,
                    out string? budgetError))
            {
                return IndicatorResult.Failure(budgetError!);
            }

            return CalculateFromSamples(c, ct);
        }, cancellationToken, warnings);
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

    private IIndicatorResult CalculateFromSamples(IReadOnlyList<CoreCandleData> candles, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var samples = PriceDataHelper.ExtractDoubleSeries(candles, PriceType.Median);

        var cycle = new double[samples.Length];
        var strength = new double[samples.Length];
        var oscillator = new double[samples.Length];
        cancellationToken.ThrowIfCancellationRequested();
        FftCycleMath.CalculateRollingFftCycle(samples, WindowSize, cycle, strength, oscillator);

        _values.Clear();
        CycleStrength.Clear();
        Oscillator.Clear();
        NullableDecimalConversion.AppendTo(cycle, _values);
        NullableDecimalConversion.AppendTo(strength, CycleStrength);
        NullableDecimalConversion.AppendTo(oscillator, Oscillator);
        return CreateAutomaticResult();
    }
}

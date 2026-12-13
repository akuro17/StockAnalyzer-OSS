using System.Collections.Generic;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Trend;

[StockAnalyzerIndicator(IndicatorType.FFTTrendFilter)]
public class CoreFFTTrendFilterIndicator : CoreIndicatorBase
{
    public int WindowSize { get; set; } = IndicatorDefaultConstants.FftTrendFilterDefaultWindowSize;
    public int NumHarmonics { get; set; } = IndicatorDefaultConstants.FftTrendFilterDefaultNumHarmonics;
    public override string Name => $"FFT Trend Filter ({WindowSize}, {NumHarmonics})";
    public override bool IsOverlay => true;
    public override PriceType PriceSource { get; set; } = PriceType.Median;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreFFTTrendFilterParameter p)
        {
            WindowSize = p.WindowSize;
            NumHarmonics = p.NumHarmonics;
        }
    }

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
    {
        var samples = PriceDataHelper.ExtractDoubleSeries(candles, PriceSource);
        var trend = new double[samples.Length];
        FftLowPassFilter.RollingCausalTrend(samples, WindowSize, NumHarmonics, trend);

        _values.Clear();
        NullableDecimalConversion.AppendTo(trend, _values);
        return IndicatorResult.Success(_values);
    }
}

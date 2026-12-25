using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class ReturnHistogramTests(ITestOutputHelper log)
{
    private const int N = CoreReturnHistogramParameter.ReturnCount;
    private const int K = CoreReturnHistogramParameter.BinCount;

    private static CoreCandleData Bar(int i, decimal price) =>
        new(new DateTime(2020, 1, 1).AddDays(i), price, price, price, price, 0);

    private static ICoreIndicator Create(int selected = 0) => Assert.IsType<CoreReturnHistogramIndicator>(
        IndicatorFactory.CreateStatic(IndicatorType.ReturnHistogram, new CoreReturnHistogramParameter { SelectedBin = selected }));

    [Fact]
    public void BinWitnessesAndChronologicalLatest()
    {
        int[] two = new int[2];
        Assert.Equal(1, ReturnHistogramMath.CountBins(new[] { -0.1m, 0m, 0.1m }, two));
        Assert.Equal(new[] { 1, 2 }, two);
        Assert.Equal(0, ReturnHistogramMath.CountBins(new[] { 0m, 0m, 0m }, two));
        Assert.Equal(new[] { 3, 0 }, two);
        Assert.Equal(0, ReturnHistogramMath.CountBins(new[] { 0m, 1m, -1m }, two));
        Assert.Equal(new[] { 1, 2 }, two);
        Assert.Equal(1, ReturnHistogramMath.CountBins(new[] { 0m, 1m, -1m }, two, 2));
        Assert.Equal(new[] { 1, 2 }, two);
        int[] ten = new int[K];
        Assert.Equal(9, ReturnHistogramMath.CountBins(Enumerable.Range(0, 11).Select(i => i / 10m).ToArray(), ten));
        Assert.Equal(new[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 2 }, ten);
        // Neighbouring representable values must not snap to the boundary.
        Assert.Equal(0, ReturnHistogramMath.CountBins(new[] { 0m, 1m, 0.0999999999999999999999999999m }, ten));
        Assert.Equal(1, ReturnHistogramMath.CountBins(new[] { 0m, 1m, 0.1000000000000000000000000001m }, ten));
    }

    [Fact]
    public void PublicAllBinsWarmupOwnershipAndEveryPrefix()
    {
        decimal[] prices = [100, 150, 125, 110, 140, 160, 90, 105, 120, 130, 95];
        var bars = Enumerable.Range(0, N + 19).Select(i => Bar(i, prices[(i * 7 + i / 17) % prices.Length])).ToArray();
        decimal[][] expectedCounts = Enumerable.Range(0, bars.Length).Select(_ => new decimal[K]).ToArray();
        for (int t = N; t < bars.Length; t++)
        {
            var returns = Enumerable.Range(t - N + 1, N).Select(i => bars[i].Close / bars[i - 1].Close - 1m).ToArray();
            decimal a = returns.Min(), b = returns.Max();
            foreach (decimal value in returns)
                expectedCounts[t][a == b ? 0 : Math.Min(K - 1, (int)Math.Floor(K * (value - a) / (b - a)))]++;
            Assert.Equal(N, expectedCounts[t].Sum());
        }
        log.WriteLine("P15_PRICES=" + string.Join(",", bars.Select(b => b.Close.ToString(CultureInfo.InvariantCulture))));
        for (int k = 0; k < K; k++)
        {
            var indicator = Create(k);
            var r = indicator.Calculate(bars);
            Assert.True(r.IsSuccessful, r.ErrorMessage);
            Assert.Equal(new[] { "Main", "Count", "Frequency", "CurrentBin" }, r.SeriesNamesList);
            Assert.Same(r.MainValues, r.GetSeries("Count"));
            var snapshot = r.SeriesNamesList.ToDictionary(name => name, name => r.GetSeries(name).ToArray());
            for (int t = 0; t < bars.Length; t++)
            {
                if (t < N)
                    foreach (var name in r.SeriesNamesList) Assert.Null(r.GetSeries(name)[t]);
                else
                {
                    var returns = Enumerable.Range(t - N + 1, N).Select(i => bars[i].Close / bars[i - 1].Close - 1m).ToArray();
                    decimal min = returns.Min(), max = returns.Max();
                    decimal latest = min == max ? 0 : Math.Min(K - 1, (int)Math.Floor(K * (returns[^1] - min) / (max - min)));
                    Assert.Equal(expectedCounts[t][k], r.MainValues[t]);
                    Assert.Equal(expectedCounts[t][k] / N, r.GetSeries("Frequency")[t]);
                    Assert.Equal(latest, r.GetSeries("CurrentBin")[t]);
                }
                var prefix = indicator.Calculate(bars.Take(t + 1).ToArray());
                Assert.True(prefix.IsSuccessful, prefix.ErrorMessage);
                foreach (var name in r.SeriesNamesList) Assert.Equal(snapshot[name].Take(t + 1), prefix.GetSeries(name));
            }
            foreach (var name in r.SeriesNamesList)
            {
                Assert.Equal(snapshot[name], r.GetSeries(name));
                log.WriteLine($"P15_{k}_{name}=" + string.Join(",", snapshot[name].Select(v => v?.ToString(CultureInfo.InvariantCulture) ?? "null")));
            }
        }
    }

    [Fact]
    public void FlatAndExtremeValidPrices_ZeroVolumeIsValid()
    {
        foreach (decimal price in new[] { 10m, decimal.MaxValue, 0.0000000000000000000000000001m })
        {
            var bars = Enumerable.Range(0, N + 2).Select(i => Bar(i, price)).ToArray();
            for (int k = 0; k < K; k++)
            {
                var r = Create(k).Calculate(bars);
                Assert.True(r.IsSuccessful, r.ErrorMessage);
                Assert.All(r.MainValues.Take(N), v => Assert.Null(v));
                Assert.Equal(k == 0 ? N : 0, r.MainValues[N]);
                Assert.Equal(k == 0 ? 1m : 0m, r.GetSeries("Frequency")[N]);
                Assert.Equal(0m, r.GetSeries("CurrentBin")[N + 1]);
            }
        }
    }

    [Fact]
    public void NullEmptyAndInvalidOrder()
    {
        var ind = Create();
        Assert.False(ind.Calculate(null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Null(ind.Calculate(new[] { Bar(0, 1) }).MainValues[0]);
        foreach (var bad in new[] { Bar(0, 1), Bar(-1, 1), null })
        {
            var r = ind.Calculate(new[] { Bar(0, 1), bad! });
            Assert.False(r.IsSuccessful);
            Assert.Contains("index 1", r.ErrorMessage);
            Assert.Empty(r.SeriesNamesList);
        }
    }

    [Fact]
    public void InvalidOhlcvBreaksAllFieldsAndRewarms()
    {
        var bars = Enumerable.Range(0, 2 * N + 4).Select(i => Bar(i, 100)).ToArray();
        int bad = N + 1;
        foreach (var invalid in new[] { Bar(bad, 0), Bar(bad, -1), Bar(bad, 100) with { High = 99 }, Bar(bad, 100) with { Volume = -1 } })
        {
            bars[bad] = invalid;
            var r = Create().Calculate(bars);
            Assert.True(r.IsSuccessful, r.ErrorMessage);
            Assert.Equal(N, r.MainValues[bad - 1]);
            foreach (string name in r.SeriesNamesList)
                Assert.All(r.GetSeries(name).Skip(bad).Take(N + 1), v => Assert.Null(v));
            Assert.Equal(N, r.MainValues[bad + N + 1]);
            Assert.Equal(1m, r.GetSeries("Frequency")[bad + N + 1]);
        }
    }

    [Fact]
    public void OverflowInReturnOrBinArithmeticResetsAndNeedsFullHistory()
    {
        decimal large = 10000000000000000000000000000m;
        var bars = Enumerable.Range(0, 2 * N + 4).Select(i => Bar(i, 2 * large)).ToArray();
        bars[0] = Bar(0, 1);
        bars[1] = Bar(1, large);
        bars[2] = Bar(2, 1);
        // At t=100 the inside-bin numerator overflows although every return is representable.
        decimal r1 = large - 1m, a = 1m / large - 1m;
        Assert.Throws<OverflowException>(() => K * (r1 - a));
        var r = Create().Calculate(bars);
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        foreach (var name in r.SeriesNamesList) Assert.All(r.GetSeries(name).Take(2 * N + 1), v => Assert.Null(v));
        Assert.Equal(N, r.MainValues[2 * N + 1]);
        Assert.Equal(1m, r.GetSeries("Frequency")[2 * N + 1]);
        var shortened = Create().Calculate(bars.Skip(3).Take(N + 1).ToArray());
        Assert.Equal(N, shortened.MainValues[^1]);
        Assert.Null(r.MainValues[N + 3]);
        var side = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.ReturnHistogram, Offset = 3 } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(side));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(side));
        log.WriteLine($"P15 overflow full[103]={r.MainValues[N + 3]?.ToString() ?? "null"} truncated[100]={shortened.MainValues[^1]} full[201]={r.MainValues[2 * N + 1]}");

        var division = Enumerable.Range(0, N + 4).Select(i => Bar(i, decimal.MaxValue)).ToArray();
        division[0] = Bar(0, 0.1m);
        r = Create().Calculate(division);
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.All(r.MainValues.Take(N + 2), v => Assert.Null(v));
        Assert.Equal(N, r.MainValues[N + 2]);
    }

    [Fact]
    public void WarmedInnerLoopAllocatesZeroAndRespectsCount()
    {
        var bars = Enumerable.Range(0, N + 40).Select(i => new CandleData(new DateTime(2020, 1, 1).AddDays(i), 1, 4, 1, i % 4 + 1, 0)).ToArray();
        int count = bars.Length - 1;
        var returns = new decimal[N];
        var bins = new int[K];
        var result = new decimal?[bars.Length];
        var frequency = new decimal?[bars.Length];
        var currentBin = new decimal?[bars.Length];
        result[^1] = frequency[^1] = currentBin[^1] = -999;
        void Run() => ReturnHistogramMath.Fill(bars, count, returns, bins, 0, result, frequency, currentBin, CancellationToken.None);
        for (int i = 0; i < 50; i++) Run();
        long delta = AllocationProbe.Minimum(() => { for (int i = 0; i < 64; i++) Run(); });
        Assert.Equal(0L, delta);
        Assert.Equal(N, bins.Sum());
        Assert.NotNull(result[count - 1]);
        Assert.Equal(-999m, result[^1]);
        Assert.Equal(-999m, frequency[^1]);
        Assert.Equal(-999m, currentBin[^1]);
        log.WriteLine($"P15 inner loop allocated={delta} B; bins sum={bins.Sum()}");
    }

    [Fact]
    public void CancellationAfterRentReturnsTheSameBuffer()
    {
        var bars = Enumerable.Range(0, N + 2).Select(i => Bar(i, 100)).ToArray();
        var ind = Create();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(bars, new CoreExecutionContext(null, cancelled.Token)).GetAwaiter().GetResult(); });
        Assert.Equal(cancelled.Token, ex.CancellationToken);
        using var mid = new CancellationTokenSource();
        var interrupting = new InterruptingList(bars, mid, bars.Length + 3);
        using var observer = new CandlePoolObserver();
        observer.Start();
        ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(interrupting, new CoreExecutionContext(null, mid.Token)).GetAwaiter().GetResult(); });
        observer.Stop();
        Assert.Equal(mid.Token, ex.CancellationToken);
        Assert.Equal(1, observer.Rents);
        Assert.Equal(1, observer.Returns);
        Assert.Equal(observer.RentId, observer.ReturnId);
        log.WriteLine($"P15 pool rents={observer.Rents} returns={observer.Returns} identical={observer.RentId == observer.ReturnId}");
        Assert.Equal(N, ind.Calculate(bars).MainValues[^1]);
    }

    private sealed class CandlePoolObserver : System.Diagnostics.Tracing.EventListener
    {
        private int _thread, _pool;
        public int Rents, Returns, RentId, ReturnId;
        public void Start() { _pool = System.Buffers.ArrayPool<CandleData>.Shared.GetHashCode(); _thread = Environment.CurrentManagedThreadId; }
        public void Stop() => _thread = 0;
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "System.Buffers.ArrayPoolEventSource")
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (_thread == 0 || _thread != Environment.CurrentManagedThreadId || e.Payload is not { Count: >= 3 } p ||
                p[2] is not int pool || pool != _pool || p[0] is not int id) return;
            if (e.EventName == "BufferRented") { Rents++; RentId = id; }
            if (e.EventName == "BufferReturned") { Returns++; ReturnId = id; }
        }
    }

    private sealed class InterruptingList(CoreCandleData[] bars, CancellationTokenSource cancel, int stop) : IReadOnlyList<CoreCandleData>
    {
        private int _reads;
        public int Count => bars.Length;
        public CoreCandleData this[int i] { get { if (++_reads == stop) cancel.Cancel(); return bars[i]; } }
        public IEnumerator<CoreCandleData> GetEnumerator() => ((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void PublicRegistrationSettingsUnitsAndSelectedBinValidation()
    {
        const IndicatorType type = IndicatorType.ReturnHistogram;
        Assert.Contains(type, IndicatorFactory.GetRegisteredTypesStatic());
        var settings = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum == type));
        var parameter = Assert.IsType<CoreReturnHistogramParameter>(settings.ParameterObject);
        Assert.Equal(0, parameter.SelectedBin);
        Assert.Equal(N + 1, parameter.GetRequiredWarmupBars());
        foreach (int invalid in new[] { -1, 10 })
        {
            parameter.SelectedBin = invalid;
            Assert.Throws<ArgumentOutOfRangeException>(parameter.Validate);
            Assert.Throws<ArgumentOutOfRangeException>(() => new CoreReturnHistogramIndicator().Configure(parameter));
        }
        parameter.SelectedBin = 9;
        parameter.Validate();
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        Assert.Equal(type, restored.TypeEnum);
        Assert.Equal(9, Assert.IsType<CoreReturnHistogramParameter>(restored.ParameterObject).SelectedBin);
        Assert.False(settings.IsOverlay);
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal(3, units.Count);
        Assert.Equal("bars", units["Count"]);
        Assert.Equal("ratio", units["Frequency"]);
        Assert.Equal("dimensionless", units["CurrentBin"]);
        Assert.Equal("mixed", IndicatorOutputUnitCatalog.GetIndicatorUnit(units));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type, "Count"));
        foreach (string name in new[] { "Main", "Frequency", "CurrentBin" }) Assert.True(IndicatorChartSuppression.IsSuppressed(type, name));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(type, "Main"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type, "Frequency"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type, "CurrentBin"));
        var candles = Enumerable.Range(0, N + 2).Select(i => Bar(i, 100)).ToList();
        var extractor = new ScreenerValueExtractor();
        var side = new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = new() { ["SelectedBin"] = 9 } };
        Assert.Equal(0m, extractor.ExtractValueNullable(side, candles));
        side.Parameters.Clear();
        Assert.Equal(N, extractor.ExtractValueNullable(side, candles));
    }
}

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class SpreadVolumeEvidenceTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.SpreadVolumeEvidence;
    private static readonly string[] Keys = ["Direction", "SpreadRatio", "VolumeRatio", "CloseLocation"];

    private static CoreCandleData Bar(int t, decimal low = 95m, decimal high = 105m, decimal close = 100m, long volume = 100, decimal? open = null)
        => new(new DateTime(2024, 1, 1).AddDays(t), open ?? close, high, low, close, volume);

    private static CoreCandleData[] Normal(int n, decimal low = 95m, decimal high = 105m, decimal close = 100m, long volume = 100)
        => Enumerable.Range(0, n).Select(t => Bar(t, low, high, close, volume)).ToArray();

    private static CandleData Raw(CoreCandleData b) => new(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume);

    private static IReadOnlyList<CoreCandleData> Proven(IReadOnlyList<CoreCandleData> bars, int start = 0) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(start == 0 ? bars : bars.Skip(start).ToArray(), bars, TimeFrame.D1);

    private static CoreSpreadVolumeEvidenceIndicator Create() =>
        Assert.IsType<CoreSpreadVolumeEvidenceIndicator>(IndicatorFactory.CreateStatic(Type));

    private static CoreSpreadVolumeIndicator CreateParent() =>
        Assert.IsType<CoreSpreadVolumeIndicator>(IndicatorFactory.CreateStatic(IndicatorType.SpreadVolume));

    [Theory]
    [InlineData(101, 50, 1, "0.6", "0.5", "0.5")]
    [InlineData(99, 50, -1, "0.6", "0.5", "0.5")]
    [InlineData(101, 100, 0, "0.6", "1.0", "0.5")]
    [InlineData(101, 0, null, null, null, null)]
    public void AcceptanceWitnessesAndEarliestBar21AndZeroVolumePreservesReadiness(
        decimal prevClose,
        long volume,
        int? expectedDir,
        string? expectedSpreadRatio,
        string? expectedVolumeRatio,
        string? expectedCloseLocation)
    {
        var bars = Normal(22);
        bars[19] = Bar(19, 95m, 105m, prevClose, 100);
        bars[20] = Bar(20, 97m, 103m, 100m, volume);
        bars[21] = Bar(21, 97m, 103m, 99m, 20);

        var ind = Create();
        var r = ind.Calculate(Proven(bars));
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[] { "Main", "Direction", "SpreadRatio", "VolumeRatio", "CloseLocation" }, r.SeriesNamesList);
        Assert.Same(r.MainValues, r.GetSeries("Direction"));

        foreach (string k in Keys)
            Assert.All(r.GetSeries(k).Take(20), Assert.Null);

        if (expectedDir is { } d)
        {
            Assert.Equal<decimal?>(d, r.GetSeries("Direction")[20]);
            Assert.Equal(decimal.Parse(expectedSpreadRatio!, CultureInfo.InvariantCulture), r.GetSeries("SpreadRatio")[20]);
            Assert.Equal(decimal.Parse(expectedVolumeRatio!, CultureInfo.InvariantCulture), r.GetSeries("VolumeRatio")[20]);
            Assert.Equal(decimal.Parse(expectedCloseLocation!, CultureInfo.InvariantCulture), r.GetSeries("CloseLocation")[20]);
        }
        else
        {
            foreach (string k in Keys) Assert.Null(r.GetSeries(k)[20]);
            // P23 preserves readiness across a zero-volume bar: bar 21 evaluates immediately without restarting 21-bar warmup.
            var parent = CreateParent().Calculate(Proven(bars));
            Assert.NotNull(parent.GetSeries("Direction")[21]);
            Assert.Equal(parent.GetSeries("Direction")[21], r.GetSeries("Direction")[21]);
            Assert.NotNull(r.GetSeries("SpreadRatio")[21]);
            Assert.NotNull(r.GetSeries("VolumeRatio")[21]);
            Assert.NotNull(r.GetSeries("CloseLocation")[21]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompanionOverflowAtBar20MasksWholeRowAndRecoveryFollowsRealParentMask(bool halfMax)
    {
        var bars = new CoreCandleData[22];
        for (int t = 0; t < 20; t++)
        {
            bars[t] = new CoreCandleData(new DateTime(2024, 1, 1).AddDays(t), 1m, 1.1m, 1m, 1m, 100);
        }

        decimal extremeHigh = halfMax ? decimal.MaxValue / 2m : decimal.MaxValue;
        bars[20] = new CoreCandleData(new DateTime(2024, 1, 21), 1m, extremeHigh, 1m, 1m, 100);
        bars[21] = new CoreCandleData(new DateTime(2024, 1, 22), 1m, 11m, 1m, 6m, 100);

        var parent = CreateParent().Calculate(Proven(bars));
        Assert.True(parent.IsSuccessful, parent.ErrorMessage);
        Assert.Equal(0m, parent.GetSeries("Direction")[20]);

        var companion = Create().Calculate(Proven(bars));
        Assert.True(companion.IsSuccessful, companion.ErrorMessage);

        // At t=20 P23 short-circuits to 0 while SpreadRatio overflows -> companion nulls all four outputs at t=20 only.
        foreach (string k in Keys)
            Assert.Null(companion.GetSeries(k)[20]);

        if (!halfMax)
        {
            // H=decimal.MaxValue: P23 overflows at t=21 and resets -> companion respects real parent reset.
            Assert.Null(parent.GetSeries("Direction")[21]);
            foreach (string k in Keys)
                Assert.Null(companion.GetSeries(k)[21]);
        }
        else
        {
            // H=decimal.MaxValue/2m: P23 is 0 at t=21 and companion recovers immediately with all four outputs.
            Assert.Equal(0m, parent.GetSeries("Direction")[21]);

            decimal sum = 0m;
            for (int i = 1; i < 21; i++)
                sum = checked(sum + (bars[i].High - bars[i].Low));
            decimal meanSpread = sum / CoreSpreadVolumeParameter.MeanPeriod;
            decimal expectedSpreadRatio = checked(10m / meanSpread);

            Assert.Equal(0m, companion.GetSeries("Direction")[21]);
            Assert.Equal(expectedSpreadRatio, companion.GetSeries("SpreadRatio")[21]);
            Assert.Equal(1m, companion.GetSeries("VolumeRatio")[21]);
            Assert.Equal(0.5m, companion.GetSeries("CloseLocation")[21]);

            var sliced = Create().Calculate(Proven(bars, 21));
            Assert.True(sliced.IsSuccessful, sliced.ErrorMessage);
            foreach (string k in Keys)
                Assert.Equal(companion.GetSeries(k).Skip(21), sliced.GetSeries(k));
        }
    }

    [Fact]
    public void AllPrefixesProvenSuffixInvalidResetsAndParentParityMatchSpreadVolume()
    {
        var bars = Normal(67);
        for (int i = 20; i < 67; i += 11)
            bars[i] = i % 2 == 0 ? Bar(i, 98m, 100m, 99m, 20) : Bar(i, 100m, 102m, 101m, 20);
        bars[27] = Bar(27, 100m, 100m, 100m, 0);
        bars[33] = Bar(33) with { Volume = -1 };

        var ind = Create();
        var parentInd = CreateParent();
        var all = ind.Calculate(Proven(bars));
        var parentAll = parentInd.Calculate(Proven(bars));
        Assert.True(all.IsSuccessful, all.ErrorMessage);
        Assert.Equal(parentAll.GetSeries("Direction"), all.GetSeries("Direction"));

        for (int n = 1; n <= bars.Length; n++)
        {
            var p = ind.Calculate(Proven(bars[..n]));
            Assert.True(p.IsSuccessful, p.ErrorMessage);
            foreach (string k in Keys)
                Assert.Equal(all.GetSeries(k).Take(n), p.GetSeries(k));
        }

        var window = ind.Calculate(Proven(bars, 45));
        Assert.True(window.IsSuccessful, window.ErrorMessage);
        foreach (string k in Keys)
            Assert.Equal(all.GetSeries(k).Skip(45), window.GetSeries(k));
        Assert.Equal(window.GetSeries("SpreadRatio"), ind.SpreadRatio);

        // Invalid bars reset parent for 21 bars and recover at index 42.
        var baseBars = Normal(45);
        foreach (var invalid in new[] { Bar(21) with { Volume = -1 }, Bar(21) with { Low = 101 }, Bar(21, -2, -1, -1), Bar(21, 0, 1, 1) })
        {
            var x = (CoreCandleData[])baseBars.Clone();
            x[21] = invalid;
            var r = ind.Calculate(Proven(x));
            foreach (string k in Keys)
            {
                Assert.NotNull(r.GetSeries(k)[20]);
                Assert.All(r.GetSeries(k).Skip(21).Take(21), Assert.Null);
                Assert.NotNull(r.GetSeries(k)[42]);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DailyGateSettingsStyleSuppressionUnitsScreenerBacktestAndAutoHealMatchContract(bool onlyOrphans)
    {
        var bars = Normal(22);
        bars[19] = Bar(19, 95m, 105m, 101m, 100);
        bars[20] = Bar(20, 97m, 103m, 100m, 50);

        var ind = Create();
        Assert.False(ind.Calculate(bars).IsSuccessful);
        Assert.Empty(ind.SpreadRatio);
        Assert.Empty(ind.VolumeRatio);
        Assert.Empty(ind.CloseLocation);
        Assert.False(ind.CalculateSeries([1m, 2m]).IsSuccessful);
        Assert.False(ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars, bars, TimeFrame.W1)).IsSuccessful);
        Assert.False(ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars, bars, TimeFrame.MN1)).IsSuccessful);

        var settings = ind.GetDefaultSettings();
        Assert.Equal(Type, settings.TypeEnum);
        Assert.Equal(CoreIndicatorCategory.PatternRecognition, settings.Category);
        Assert.False(settings.IsEnabled);
        Assert.False(settings.IsOverlay);
        Assert.True(settings.UseUpDownColors);
        Assert.True(settings.IncludeZeroBaseline);
        Assert.Equal(IndicatorDefaultConstants.PatternFlagBidirectionalMinValue, settings.MinValue);
        Assert.Equal(IndicatorDefaultConstants.PatternFlagMaxValue, settings.MaxValue);
        Assert.Equal(IndicatorDefaultConstants.MacdHistogramUpColor, settings.UpColor);
        Assert.Equal(IndicatorDefaultConstants.MacdHistogramDownColor, settings.DownColor);
        Assert.IsType<CoreSpreadVolumeEvidenceParameter>(settings.ParameterObject);
        Assert.Equal(CoreSpreadVolumeParameter.MinBars, settings.ParameterObject!.GetRequiredWarmupBars());
        Assert.True(IndicatorTimeframePolicy.RequiresCanonicalDaily(Type));
        Assert.Equal((int)IndicatorType.CalendarMarginals + 1, (int)Type);
        Assert.Equal(ChannelNormalization.None, FeatureChannelNormalizationDefaults.ForIndicator(Type));
        Assert.Equal(SeriesPrimitiveType.Histogram, SeriesRenderStyleCatalog.ResolveDefaultPrimitive(settings, "Direction"));
        Assert.Equal("Direction", Assert.Single(settings.SeriesColors).Name);

        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(Keys, units.Keys);
        Assert.Equal("signal", units["Direction"]);
        Assert.Equal("ratio", units["SpreadRatio"]);
        Assert.Equal("ratio", units["VolumeRatio"]);
        Assert.Equal("ratio", units["CloseLocation"]);
        Assert.Equal(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(Type, "Direction"));
        Assert.Equal(ComparisonIndicatorTransformKind.Invariant, IndicatorOutputUnitCatalog.ClassifyForComparison(Type, "Main", isOverlay: false));

        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "Direction"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, "Direction"));
        foreach (string unplotted in new[] { "SpreadRatio", "VolumeRatio", "CloseLocation" })
        {
            Assert.True(IndicatorChartSuppression.IsSuppressed(Type, unplotted));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, unplotted));
        }

        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        if (!onlyOrphans)
        {
            settings.SeriesColors[0].Color = IndicatorColor.FromRgb(12, 34, 56);
            settings.SeriesColors[0].IsVisible = false;
        }
        string expected = JsonSerializer.Serialize(settings.SeriesColors, options);
        if (onlyOrphans) settings.SeriesColors.Clear();
        foreach (string key in new[] { "Main", "mAiN", "SpreadRatio", "VolumeRatio", "CloseLocation" })
            settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });
        var loaded = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
        Assert.IsType<CoreSpreadVolumeEvidenceParameter>(loaded.ParameterObject);

        // Pipeline, Backtest, Screener D-gate.
        var pipeline = new AnalysisPipelineService(indicatorFactory: new IndicatorFactory());
        settings.IsEnabled = true;
        Assert.True((await pipeline.CalculateIndicatorsAsync(Proven(bars), [settings], null, TimeFrame.D1))[settings.Id].IsSuccessful);
        foreach (var frame in new[] { TimeFrame.W1, TimeFrame.MN1, TimeFrame.M5 })
            Assert.False((await pipeline.CalculateIndicatorsAsync(Proven(bars), [settings], null, frame))[settings.Id].IsSuccessful);

        var raw = bars.Select(Raw).ToArray();
        var reqs = Keys.Select(k => new StrategyIndicatorRequest(k, Type, null, OutputName: k, StrictOutputName: true)).ToArray();
        Assert.Throws<InvalidOperationException>(() =>
            ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, raw, TimeFrame.D1, reqs));
        var set = ConditionSeriesEvaluator.PrepareIndicators(
            IndicatorFactory.Default,
            CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(raw[20..], raw, TimeFrame.D1),
            TimeFrame.D1,
            reqs);
        Assert.Equal(1m, set.ValueAt("Direction", 0));
        Assert.Equal(0.6m, set.ValueAt("SpreadRatio", 0));
        Assert.Equal(0.5m, set.ValueAt("VolumeRatio", 0));
        Assert.Equal(0.5m, set.ValueAt("CloseLocation", 0));

        var side = new ScreenerIndicatorSideConfig { IndicatorType = Type, OutputName = "SpreadRatio" };
        var cond = new ScreenerIndicatorEntry { LeftHand = side };
        Assert.True(ScreenerHistoryRequirements.HasCanonicalDailyIndicator(cond));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(cond));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(cond));
        var extractor = new ScreenerValueExtractor();
        Assert.Null(extractor.ExtractValueNullable(side, bars));
        side.Offset = 1;
        Assert.Equal(0.6m, extractor.ExtractValueNullable(side, Proven(bars)));
        side.TimeFrame = TimeFrame.W1;
        Assert.Null(extractor.ExtractValueNullable(side, Proven(bars)));
    }

    [Fact]
    public void MalformedInputsZeroAllocationAndPoolReturnOnCancellation()
    {
        var ind = Create();
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var bad in new CoreCandleData?[] { null, Bar(0), Bar(-1) })
        {
            var r = ind.Calculate(Proven([Bar(0), bad!]));
            Assert.False(r.IsSuccessful);
            Assert.Contains("index 1", r.ErrorMessage);
            Assert.Empty(ind.SpreadRatio);
        }

        var bars = Normal(40);
        bars[20] = Bar(20, 97m, 103m, 100m, 50);
        var raw = bars.Select(Raw).ToArray();
        var ctx = new PatternSeriesContext(raw, raw.Length);
        var parentDir = Enumerable.Repeat<decimal?>(0m, bars.Length).ToArray();
        parentDir[20] = 1m;
        var d = new decimal?[bars.Length];
        var sr = new decimal?[bars.Length];
        var vr = new decimal?[bars.Length];
        var cl = new decimal?[bars.Length];
        void Kernel() => SpreadVolumeEvidenceMath.Fill(ctx, 0, parentDir, d, sr, vr, cl, default);
        for (int i = 0; i < 64; i++) Kernel();
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 1000; i++) Kernel(); });
        Assert.Equal(0L, bytes);
        Assert.Equal(1m, d[20]);
        Assert.Equal(0.6m, sr[20]);

        using var cancel = new CancellationTokenSource();
        using var obs = new PoolWatch(cancel) { Thread = Environment.CurrentManagedThreadId };
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            ind.CalculateAsync(Proven(bars), new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        obs.Thread = 0;
        Assert.Equal(cancel.Token, ex.CancellationToken);
        Assert.NotEmpty(obs.Rented);
        Assert.Equal(obs.Rented, obs.Returned);
        log.WriteLine($"1000 Fill calls={bytes} B; rent={obs.Rented.Count}, return={obs.Returned.Count}");
    }

    private sealed class PoolWatch(CancellationTokenSource cancel) : EventListener
    {
        internal int Thread;
        internal readonly List<int> Rented = new(), Returned = new();
        private readonly int _pool = ArrayPool<CandleData>.Shared.GetHashCode();

        protected override void OnEventSourceCreated(EventSource src)
        {
            if (src.Name == "System.Buffers.ArrayPoolEventSource") EnableEvents(src, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (Thread == 0 || Thread != Environment.CurrentManagedThreadId ||
                e.Payload is not { Count: >= 3 } p || p[2] is not int id || id != _pool || p[0] is not int buffer)
                return;
            if (e.EventName == "BufferRented") { Rented.Add(buffer); cancel.Cancel(); }
            if (e.EventName == "BufferReturned") Returned.Add(buffer);
        }
    }
}

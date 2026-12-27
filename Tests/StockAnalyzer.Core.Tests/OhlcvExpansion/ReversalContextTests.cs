using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class ReversalContextTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.ReversalContext;
    private static readonly string[] Keys = ["Setup", "Reversal"];
    private static readonly DateTime Start = new(2024, 1, 1);

    private static CoreCandleData Bar(int i, decimal o = 100m, decimal h = 102m, decimal l = 98m, decimal c = 100m, long v = 100)
        => new(Start.AddDays(i), o, h, l, c, v);

    private static CandleData Raw(CoreCandleData b) => new(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume);

    private static CoreReversalContextIndicator Create() =>
        Assert.IsType<CoreReversalContextIndicator>(IndicatorFactory.CreateStatic(Type));

    private static CoreReversalEvidenceIndicator CreateParent() =>
        Assert.IsType<CoreReversalEvidenceIndicator>(IndicatorFactory.CreateStatic(IndicatorType.ReversalEvidence));

    private static CoreCandleData[] SetupCase(bool mirror = false)
    {
        // Prior closes 0..16 at 101.7647.. (use integer closes: 15 bars at 102, 2 bars at 100 -> sum(0..16)=1730,
        // 17..19 red bars closing at 90,90,90 -> total sum = 1730+270 = 2000 -> m = 100.0; v = 100 with V[19]=200: 19*95? No:
        // set 0..18 V=95? Better: 0..18 V=100, V[19]=200 -> mean v = (1900+200)/20 = 105, 2*v=210; so use V[0..18]=95, V[19]=195?
        // Simpler: 0..18 V=100, except V[0]=0? No, TryAverageVolume allows 0! Or V[0..17]=100, V[18]=0, V[19]=200 -> sum=2000, v=100, V[19]=200 == 2*v!
        // Let's keep all V>0 too: V[0..17]=100, V[18]=50, V[19]=250 -> sum=2100, v=105, V[19]=250 >= 210, or V[0..18]=95, V[19]=190 -> sum=1995, v=99.75, 2v=199.5;
        // Exact witness: 19*100? If V[0..17]=95, V[18]=90, V[19]=200 => sum=1710+90+200=2000 => v=100, V[19]=200 == 2*v!)
        var a = new CoreCandleData[24];
        for (int i = 0; i < 17; i++)
        {
            decimal c = i < 15 ? 102m : 100m; // 15*102 + 2*100 = 1730
            a[i] = Bar(i, c, c + 1m, c - 1m, c, 95);
        }
        a[17] = Bar(17, 92m, 93m, 89m, 90m, 95);
        a[18] = Bar(18, 92m, 93m, 89m, 90m, 90);
        a[19] = Bar(19, 92m, 93m, 89m, 90m, 200); // sum(0..19) close=2000 => m=100, vol=2000 => v=100, prevVol=200 == 2*v
        a[20] = Bar(20, 90m, 90m, 90m, 90m, 1);    // current doji (zero range), V>0 -> Setup=+1, Reversal=0
        a[21] = Bar(21, 90m, 90m, 90m, 90m, 1);
        a[22] = Bar(22, 90m, 90m, 90m, 90m, 1);
        a[23] = Bar(23, 90m, 90m, 90m, 90m, 1);

        return !mirror
            ? a
            : a.Select(b => b with
            {
                Open = 200m - b.Open,
                Close = 200m - b.Close,
                High = 200m - b.Low,
                Low = 200m - b.High,
            }).ToArray();
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    public void AcceptanceWitnessesMasksTimingAndConfirmationAgreement(bool mirror, int expectedSign)
    {
        var a = SetupCase(mirror);
        var ind = Create();
        var parent = CreateParent();

        var r = ind.Calculate(a);
        var p = parent.Calculate(a);
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[] { "Main", "Setup", "Reversal" }, r.SeriesNamesList);
        Assert.Same(r.MainValues, r.GetSeries("Setup"));

        // Earliest bar 21 (indices 0..19 null), and Reversal matches parent exactly.
        Assert.Equal(Enumerable.Repeat<decimal?>(null, 20), r.GetSeries("Setup").Take(20));
        Assert.Equal(Enumerable.Repeat<decimal?>(null, 20), r.GetSeries("Reversal").Take(20));
        Assert.Equal(p.GetSeries("Reversal"), r.GetSeries("Reversal"));

        // At t=20: current doji (zero range) with V>0 gives Setup=±1, Reversal=0; t-1 (19) remains null!
        Assert.Null(r.GetSeries("Setup")[19]);
        Assert.Equal(expectedSign, r.GetSeries("Setup")[20]);
        Assert.Equal(0m, r.GetSeries("Reversal")[20]);

        // Confirmed reversal bar at t=20: nonzero Reversal implies Setup has same sign.
        var confirmed = (CoreCandleData[])a.Clone();
        confirmed[20] = mirror ? Bar(20, 111m, 112m, 104m, 106m, 1) : Bar(20, 89m, 96m, 88m, 94m, 1);
        var confRes = ind.Calculate(confirmed);
        Assert.Equal(expectedSign, confRes.GetSeries("Setup")[20]);
        Assert.Equal(expectedSign, confRes.GetSeries("Reversal")[20]);

        // Zero volume on t nulls BOTH Setup and Reversal, and never alters t-1.
        var zeroVol = (CoreCandleData[])a.Clone();
        zeroVol[20] = a[20] with { Volume = 0 };
        var zeroRes = ind.Calculate(zeroVol);
        Assert.Null(zeroRes.GetSeries("Setup")[20]);
        Assert.Null(zeroRes.GetSeries("Reversal")[20]);
        Assert.Null(zeroRes.GetSeries("Setup")[19]);

        // Doji among prior three clears Setup to 0 while keeping Reversal=0.
        var dojiRun = (CoreCandleData[])a.Clone();
        dojiRun[18] = dojiRun[18] with { Open = dojiRun[18].Close };
        var dojiRes = ind.Calculate(dojiRun);
        Assert.Equal(0m, dojiRes.GetSeries("Setup")[20]);
        Assert.Equal(0m, dojiRes.GetSeries("Reversal")[20]);

        // Previous volume < 2*v clears Setup to 0 while keeping Reversal=0.
        var lowVol = (CoreCandleData[])a.Clone();
        lowVol[19] = lowVol[19] with { Volume = 199 };
        var lowVolRes = ind.Calculate(lowVol);
        Assert.Equal(0m, lowVolRes.GetSeries("Setup")[20]);
        Assert.Equal(0m, lowVolRes.GetSeries("Reversal")[20]);

        // All-zero prior volumes make Reversal null -> both null.
        var allZeroVol = (CoreCandleData[])a.Clone();
        for (int i = 0; i < 20; i++) allZeroVol[i] = allZeroVol[i] with { Volume = 0 };
        var allZeroRes = ind.Calculate(allZeroVol);
        Assert.Null(allZeroRes.GetSeries("Setup")[20]);
        Assert.Null(allZeroRes.GetSeries("Reversal")[20]);
    }

    [Fact]
    public void HalfMaxOverflowRecoversAtBar36AfterPrerequisiteShortCircuitsAndMasksAt20And35()
    {
        decimal x = decimal.MaxValue / 2m;
        var bars = new CoreCandleData[37];
        for (int t = 0; t <= 16; t++) bars[t] = Bar(t, x, x, x, x, 1);
        bars[17] = Bar(17, 101m, 101m, 100m, 100m, 1);
        bars[18] = Bar(18, 101m, 101m, 100m, 100m, 1);
        bars[19] = Bar(19, 101m, 101m, 100m, 100m, 100);
        bars[20] = Bar(20, 100m, 100m, 100m, 100m, 1);
        for (int t = 21; t <= 35; t++)
        {
            long vol = t is 34 or 35 ? 1000 : 1;
            bars[t] = Bar(t, 101m, 101m, 100m, 100m, vol);
        }
        bars[36] = Bar(36, 100m, 100m, 100m, 100m, 1);

        var r = Create().Calculate(bars);
        var p = CreateParent().Calculate(bars);
        Assert.True(r.IsSuccessful, r.ErrorMessage);

        // At t=20 parent skips the sum on the doji and emits 0, while companion sum overflows -> both null.
        Assert.Equal(0m, p.GetSeries("Reversal")[20]);
        Assert.Null(r.GetSeries("Setup")[20]);
        Assert.Null(r.GetSeries("Reversal")[20]);

        // At t=21..34 prerequisite short-circuits immediately to (0, 0) without waiting 20 bars.
        for (int t = 21; t <= 34; t++)
        {
            Assert.Equal(0m, r.GetSeries("Setup")[t]);
            Assert.Equal(0m, r.GetSeries("Reversal")[t]);
        }

        // At t=35 window 15..34 has two rounded X values (X+X > MaxValue by 1) -> (null, null).
        Assert.Equal(0m, p.GetSeries("Reversal")[35]);
        Assert.Null(r.GetSeries("Setup")[35]);
        Assert.Null(r.GetSeries("Reversal")[35]);

        // At t=36 window 16..35 has one X -> immediate recovery to (+1, 0).
        Assert.Equal(1m, r.GetSeries("Setup")[36]);
        Assert.Equal(0m, r.GetSeries("Reversal")[36]);
        log.WriteLine($"half-max t=20:({r.GetSeries("Setup")[20]},{r.GetSeries("Reversal")[20]}), t=35:({r.GetSeries("Setup")[35]},{r.GetSeries("Reversal")[35]}), t=36:({r.GetSeries("Setup")[36]},{r.GetSeries("Reversal")[36]})");
    }

    [Fact]
    public void ThirdMaxOverflowAt34RecoversAt35WithTwoExtremesRemaining()
    {
        decimal x = decimal.MaxValue / 3m;
        var bars = new CoreCandleData[36];
        for (int t = 0; t <= 16; t++) bars[t] = Bar(t, x, x, x, x, 1);
        bars[17] = Bar(17, 101m, 101m, 100m, 100m, 1);
        bars[18] = Bar(18, 101m, 101m, 100m, 100m, 1);
        bars[19] = Bar(19, 101m, 101m, 100m, 100m, 100);
        bars[20] = Bar(20, 100m, 100m, 100m, 100m, 1);
        for (int t = 21; t <= 35; t++)
        {
            long vol = t is 33 or 34 or 35 ? 1000 : 1;
            bars[t] = Bar(t, 101m, 101m, 100m, 100m, vol);
        }

        var r = Create().Calculate(bars);
        var p = CreateParent().Calculate(bars);
        Assert.True(r.IsSuccessful, r.ErrorMessage);

        // At t=34 three X sum to MaxValue before ordinary closes overflow -> (null, null).
        Assert.Equal(0m, p.GetSeries("Reversal")[34]);
        Assert.Null(r.GetSeries("Setup")[34]);
        Assert.Null(r.GetSeries("Reversal")[34]);

        // At t=35 two X remain (15..34) + 18*100 fits -> (+1, 0).
        Assert.Equal(1m, r.GetSeries("Setup")[35]);
        Assert.Equal(0m, r.GetSeries("Reversal")[35]);
    }

    [Theory]
    [InlineData(TimeFrame.D1)]
    [InlineData(TimeFrame.W1)]
    [InlineData(TimeFrame.MN1)]
    public void FullHistoryPrecedesSlicingPrefixParityAndGapRestartWork(TimeFrame frame)
    {
        var a = SetupCase();
        var ind = Create();
        var full = ind.Calculate(a);
        Assert.True(full.IsSuccessful, full.ErrorMessage);

        for (int i = 1; i <= a.Length; i++)
        {
            var prefix = ind.Calculate(a[..i]);
            foreach (string k in Keys)
                Assert.Equal(full.GetSeries(k).Take(i), prefix.GetSeries(k));
        }

        var window = a[20..];
        var proof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window, a, this, "P32", frame, null);
        var sliced = ind.Calculate(proof);
        Assert.True(sliced.IsSuccessful, sliced.ErrorMessage);
        foreach (string k in Keys)
            Assert.Equal(full.GetSeries(k).Skip(20), sliced.GetSeries(k));

        window[0] = Bar(20);
        Assert.False(ind.Calculate(proof).IsSuccessful);
        Assert.Empty(ind.Reversal);

        // Gap restart after invalid bar resets readiness for 20 bars and recovers at bar 31.
        var gapped = Enumerable.Range(0, 35).Select(i => Bar(i)).ToArray();
        gapped[10] = gapped[10] with { Volume = -1 };
        var gapRes = ind.Calculate(gapped);
        Assert.All(Keys, k => Assert.Null(gapRes.GetSeries(k)[10]));
        Assert.Null(gapRes.GetSeries("Setup")[30]);
        Assert.Equal(0m, gapRes.GetSeries("Setup")[31]);

        // Backtest & Screener integration.
        var raw = a.Select(Raw).ToArray();
        var input = FullHistoryIndicatorInput<CandleData>.FromLoadedHistory(raw[20..], raw, this, "P32", frame, null);
        var set = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, input, frame,
        [
            new("setup", Type, null, OutputName: "Setup", StrictOutputName: true),
            new("rev", Type, null, OutputName: "Reversal", StrictOutputName: true),
        ]);
        Assert.Equal(1m, set.ValueAt("setup", 0));
        Assert.Equal(0m, set.ValueAt("rev", 0));

        var side = new ScreenerIndicatorSideConfig { IndicatorType = Type, OutputName = "Setup" };
        var rule = new ScreenerIndicatorEntry { LeftHand = side };
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(Type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(rule));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(rule));
        var extractor = new ScreenerValueExtractor();
        side.Offset = a.Length - 1 - 20;
        Assert.Equal(1m, extractor.ExtractValueNullable(side, a));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsStyleUnitsSuppressionAutoHealAndMalformedInputsMatchContract(bool onlyOrphans)
    {
        var ind = Create();
        var settings = ind.GetDefaultSettings();
        Assert.Equal(Type, settings.TypeEnum);
        Assert.Equal(CoreIndicatorCategory.Oscillator, settings.Category);
        Assert.False(settings.IsEnabled);
        Assert.False(settings.IsOverlay);
        Assert.True(settings.UseUpDownColors);
        Assert.True(settings.IncludeZeroBaseline);
        Assert.Equal(IndicatorDefaultConstants.PatternFlagBidirectionalMinValue, settings.MinValue);
        Assert.Equal(IndicatorDefaultConstants.PatternFlagMaxValue, settings.MaxValue);
        Assert.IsType<CoreReversalContextParameter>(settings.ParameterObject);
        Assert.Equal(CoreReversalEvidenceParameter.Window + 1, settings.ParameterObject!.GetRequiredWarmupBars());
        Assert.False(IndicatorTimeframePolicy.RequiresCanonicalDaily(Type));
        Assert.Equal((int)IndicatorType.SpreadVolumeEvidence + 1, (int)Type);
        Assert.Equal(ChannelNormalization.None, FeatureChannelNormalizationDefaults.ForIndicator(Type));
        Assert.Equal(SeriesPrimitiveType.Histogram, SeriesRenderStyleCatalog.ResolveDefaultPrimitive(settings, "Setup"));
        Assert.Equal("Setup", Assert.Single(settings.SeriesColors).Name);

        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(Keys, units.Keys);
        Assert.Equal("signal", units["Setup"]);
        Assert.Equal("signal", units["Reversal"]);
        Assert.Equal(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(Type, "Setup"));
        Assert.Equal(ComparisonIndicatorTransformKind.Invariant, IndicatorOutputUnitCatalog.ClassifyForComparison(Type, "Main", isOverlay: false));

        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, "Reversal"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "Setup"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.All(Keys, k => Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, k)));

        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        if (!onlyOrphans)
        {
            settings.SeriesColors[0].Color = IndicatorColor.FromRgb(12, 34, 56);
            settings.SeriesColors[0].IsVisible = false;
        }
        string expected = JsonSerializer.Serialize(settings.SeriesColors, options);
        if (onlyOrphans) settings.SeriesColors.Clear();
        foreach (string key in new[] { "Main", "mAiN", "Reversal", "rEvErSaL" })
            settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });
        var loaded = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
        Assert.IsType<CoreReversalContextParameter>(loaded.ParameterObject);

        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(ind.CalculateSeries([1m, 2m]).IsSuccessful);
        var x = SetupCase();
        foreach (var bad in new CoreCandleData?[] { null, x[0], Bar(-1) })
        {
            var res = ind.Calculate([x[0], bad!]);
            Assert.False(res.IsSuccessful);
            Assert.Contains("index 1", res.ErrorMessage);
            Assert.Empty(ind.Reversal);
        }
    }

    [Fact]
    public void WarmLoopAllocatesNothingAndRentalReturnsOnCancellation()
    {
        var input = SetupCase();
        var bars = input.Select(Raw).ToArray();
        var ctx = new PatternSeriesContext(bars, bars.Length);
        var setups = new decimal?[bars.Length];
        var reversals = new decimal?[bars.Length];
        void Kernel() => ReversalContextMath.Fill(ctx, setups, reversals, default);
        for (int i = 0; i < 64; i++) Kernel();
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 1000; i++) Kernel(); });
        Assert.Equal(0L, bytes);
        Assert.Equal(1m, setups[20]);
        Assert.Equal(0m, reversals[20]);

        var ci = Create();
        using var cancel = new CancellationTokenSource();
        using var watch = new PoolWatch(cancel) { Thread = Environment.CurrentManagedThreadId };
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            ci.CalculateAsync(input, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        watch.Thread = 0;
        Assert.Equal(cancel.Token, ex.CancellationToken);
        Assert.Single(watch.Rented);
        Assert.Equal(watch.Rented, watch.Returned);
        log.WriteLine($"1000 Fill calls={bytes} B; rent={watch.Rented.Count}; return={watch.Returned.Count}");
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

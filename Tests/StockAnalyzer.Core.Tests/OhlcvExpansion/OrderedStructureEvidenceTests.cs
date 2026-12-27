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
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class OrderedStructureEvidenceTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.OrderedStructureEvidence;
    private static readonly IndicatorType[] Owners =
    [
        IndicatorType.MarketStructureBos,
        IndicatorType.MarketStructureChoch,
        IndicatorType.SmcLiquiditySweep,
        IndicatorType.SmcFairValueGap,
        IndicatorType.SmcOrderBlock,
    ];
    private static readonly string[] Keys = ["Event", "Stage"];
    private static readonly DateTime Start = new(2020, 1, 1);

    private static CoreCandleData B(int i, decimal o, decimal h, decimal l, decimal c, long v = 100)
        => new(Start.AddDays(i), o, h, l, c, v);

    private static CandleData Raw(CoreCandleData b)
        => new(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume);

    private static CoreOrderedStructureEvidenceIndicator Create()
        => Assert.IsType<CoreOrderedStructureEvidenceIndicator>(IndicatorFactory.CreateStatic(Type));

    private static CoreCandleData[] Walk(int n, int seed)
    {
        var random = new Random(seed);
        decimal c = 390m;
        return Enumerable.Range(0, n).Select(t =>
        {
            decimal o = c + random.Next(-65, 66) / 10m;
            c = Math.Max(50m, o + (t % 52 < 27 ? 1m : -1m) * random.Next(15, 101) / 10m + random.Next(-100, 101) / 10m);
            return B(t, o, Math.Max(o, c) + random.Next(1, 81) / 10m, Math.Min(o, c) - random.Next(1, 81) / 10m, c, random.Next(2500));
        }).ToArray();
    }

    private static (decimal?[] Event, decimal?[] Stage) RunProjection((decimal? L, decimal? S, decimal? I)[] triples)
    {
        int n = triples.Length;
        var l = triples.Select(x => x.L).ToArray();
        var s = triples.Select(x => x.S).ToArray();
        var i = triples.Select(x => x.I).ToArray();
        var events = new decimal?[n];
        var stages = new decimal?[n];
        OrderedStructureEvidenceMath.Project(l, s, i, events, stages, default);
        return (events, stages);
    }

    private static (decimal? Event, decimal? Stage) ReferenceStep(
        OrderedStructureEvidenceMath.SetupStage initialStage,
        int initialDir,
        int initialSweepIndex,
        int t,
        decimal? liquidity,
        decimal? structure,
        decimal? imbalance)
    {
        if (liquidity is not (-1m or 0m or 1m) ||
            structure is not (-1m or 0m or 1m) ||
            imbalance is not (-1m or 0m or 1m))
        {
            return (null, null);
        }

        var stage = initialStage;
        int dir = initialDir;
        if (stage != OrderedStructureEvidenceMath.SetupStage.Idle &&
            t - initialSweepIndex > CoreOrderedStructureEvidenceParameter.MaxAgeBars)
        {
            stage = OrderedStructureEvidenceMath.SetupStage.Idle;
            dir = 0;
        }

        int l = (int)liquidity.Value;
        int s = (int)structure.Value;
        int i = (int)imbalance.Value;

        if (l != 0)
            return (0m, (decimal)OrderedStructureEvidenceMath.SetupStage.Swept);
        if (stage == OrderedStructureEvidenceMath.SetupStage.Idle)
            return (0m, 0m);
        if (s == -dir)
            return (0m, 0m);
        if (stage == OrderedStructureEvidenceMath.SetupStage.Swept)
            return (0m, s == dir ? 2m : 1m);
        if (i == -dir)
            return (0m, 0m);
        if (i == dir)
            return (dir, 0m);
        return (0m, 2m);
    }

    [Fact]
    public void AllSixtyFourTriplesExhaustivelyVerifiedAcrossIdleAndActiveStatesAtAgesOneTenAndEleven()
    {
        decimal?[] alphabet = [null, -1m, 0m, 1m];
        var triples = (from l in alphabet
                       from s in alphabet
                       from i in alphabet
                       select (l, s, i)).ToArray();
        Assert.Equal(64, triples.Length);

        foreach (var (l, s, i) in triples)
        {
            var (pe, ps) = RunProjection([(l, s, i)]);
            var (re, rs) = ReferenceStep(OrderedStructureEvidenceMath.SetupStage.Idle, 0, 0, 0, l, s, i);
            Assert.Equal(re, pe[0]);
            Assert.Equal(rs, ps[0]);

            foreach (int dir in new[] { 1, -1 })
            {
                foreach (int age in new[] { 1, 10, 11 })
                {
                    var directSwept = new OrderedStructureEvidenceMath.State
                    {
                        Stage = OrderedStructureEvidenceMath.SetupStage.Swept,
                        Direction = dir,
                        SweepIndex = 0,
                    };
                    var (dse, dss) = directSwept.Step(age, l, s, i);
                    Assert.Equal(ReferenceStep(OrderedStructureEvidenceMath.SetupStage.Swept, dir, 0, age, l, s, i), (dse, dss));

                    var directShifted = new OrderedStructureEvidenceMath.State
                    {
                        Stage = OrderedStructureEvidenceMath.SetupStage.Shifted,
                        Direction = dir,
                        SweepIndex = 0,
                    };
                    var (dshe, dshs) = directShifted.Step(age, l, s, i);
                    Assert.Equal(ReferenceStep(OrderedStructureEvidenceMath.SetupStage.Shifted, dir, 0, age, l, s, i), (dshe, dshs));

                    var sweptSeq = new (decimal?, decimal?, decimal?)[age + 1];
                    sweptSeq[0] = (dir, 0m, 0m);
                    for (int t = 1; t < age; t++) sweptSeq[t] = (0m, 0m, 0m);
                    sweptSeq[age] = (l, s, i);
                    var (pSweptE, pSweptS) = RunProjection(sweptSeq);
                    Assert.Equal(dse, pSweptE[age]);
                    Assert.Equal(dss, pSweptS[age]);

                    if (age >= 2)
                    {
                        var shiftedSeq = new (decimal?, decimal?, decimal?)[age + 1];
                        shiftedSeq[0] = (dir, 0m, 0m);
                        shiftedSeq[1] = (0m, dir, 0m);
                        for (int t = 2; t < age; t++) shiftedSeq[t] = (0m, 0m, 0m);
                        shiftedSeq[age] = (l, s, i);
                        var (pShiftE, pShiftS) = RunProjection(shiftedSeq);
                        Assert.Equal(dshe, pShiftE[age]);
                        Assert.Equal(dshs, pShiftS[age]);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AcceptanceWitnessesCollisionFixtureExpiryBoundariesAndMissingOverrides(int sign)
    {
        // Fast sequential completion: (sign, sign, sign) -> Swept, (0, sign, sign) -> Shifted, (0, 0, sign) -> (sign, Idle)
        var witness = new (decimal?, decimal?, decimal?)[]
        {
            (sign, sign, sign),
            (0m, sign, sign),
            (0m, 0m, sign),
        };
        var (we, ws) = RunProjection(witness);
        Assert.Equal([0m, 0m, sign], we);
        Assert.Equal([1m, 2m, 0m], ws);

        // Mandatory collision & reset fixture:
        // t0=(sign,0,0), t1=(0,sign,0), t2=(sign,0,sign), t3=(0,0,sign), t4=(0,sign,0), t5=(0,0,sign)
        var collision = new (decimal?, decimal?, decimal?)[]
        {
            (sign, 0m, 0m),
            (0m, sign, 0m),
            (sign, 0m, sign),
            (0m, 0m, sign),
            (0m, sign, 0m),
            (0m, 0m, sign),
        };
        var (ce, cs) = RunProjection(collision);
        Assert.Equal([0m, 0m, 0m, 0m, 0m, sign], ce);
        Assert.Equal([1m, 2m, 1m, 1m, 2m, 0m], cs);

        // Opposite sweep substitution at t2 resets prior Shifted(+sign) into Swept(-sign) cleanly.
        var oppositeSweep = new (decimal?, decimal?, decimal?)[]
        {
            (sign, 0m, 0m),
            (0m, sign, 0m),
            (-sign, 0m, sign),
            (0m, 0m, sign),
            (0m, -sign, 0m),
            (0m, 0m, -sign),
        };
        var (oe, os) = RunProjection(oppositeSweep);
        Assert.Equal([0m, 0m, 0m, 0m, 0m, -sign], oe);
        Assert.Equal([1m, 2m, 1m, 1m, 2m, 0m], os);

        // Elapsed == 10 completes; elapsed == 11 expires before transition.
        var validAt10 = new (decimal?, decimal?, decimal?)[11];
        validAt10[0] = (sign, 0m, 0m);
        validAt10[1] = (0m, sign, 0m);
        for (int t = 2; t < 10; t++) validAt10[t] = (0m, 0m, 0m);
        validAt10[10] = (0m, 0m, sign);
        var (e10, s10) = RunProjection(validAt10);
        Assert.Equal((decimal)sign, e10[10]);
        Assert.Equal(0m, s10[10]);

        var expiredAt11 = new (decimal?, decimal?, decimal?)[12];
        expiredAt11[0] = (sign, 0m, 0m);
        expiredAt11[1] = (0m, sign, 0m);
        for (int t = 2; t < 11; t++) expiredAt11[t] = (0m, 0m, 0m);
        expiredAt11[11] = (0m, 0m, sign);
        var (e11, s11) = RunProjection(expiredAt11);
        Assert.Equal(0m, e11[11]);
        Assert.Equal(0m, s11[11]);

        // Elapsed == 11 with a new sweep starts fresh Swept at t=11 and completes at t=21 (age=10).
        var reSweptAt11 = new (decimal?, decimal?, decimal?)[22];
        reSweptAt11[0] = (sign, 0m, 0m);
        reSweptAt11[1] = (0m, sign, 0m);
        for (int t = 2; t < 22; t++) reSweptAt11[t] = (0m, 0m, 0m);
        reSweptAt11[11] = (-sign, 0m, 0m);
        reSweptAt11[12] = (0m, -sign, 0m);
        reSweptAt11[21] = (0m, 0m, -sign);
        var (re, rs) = RunProjection(reSweptAt11);
        Assert.Equal(0m, re[11]);
        Assert.Equal(1m, rs[11]);
        Assert.Equal((decimal)(-sign), re[21]);
        Assert.Equal(0m, rs[21]);

        // Missing group overrides coincident sweep and resets state; unknown value does the same.
        var missingAndUnknown = new (decimal?, decimal?, decimal?)[]
        {
            (sign, 0m, 0m),
            (sign, null, 0m),
            (0m, sign, 0m),
            (sign, 0m, 0m),
            (2m, 0m, 0m),
            (0m, sign, 0m),
            (0m, 0m, sign),
        };
        var (me, ms) = RunProjection(missingAndUnknown);
        Assert.Equal(new decimal?[] { 0m, null, 0m, 0m, null, 0m, 0m }, me);
        Assert.Equal(new decimal?[] { 1m, null, 0m, 1m, null, 0m, 0m }, ms);
    }

    [Fact]
    public void RealFiveOwnersParityWalksAndInvalidRestartMatchConfluenceContract()
    {
        var bars = Walk(600, 2);
        var ind = Create();
        var actual = ind.Calculate(bars);
        Assert.True(actual.IsSuccessful, actual.ErrorMessage);
        Assert.Equal(actual.GetSeries("Event"), ind.Event);
        Assert.Equal(actual.GetSeries("Stage"), ind.Stage);

        var raw = bars.Select(Raw).ToArray();
        var calc = new StructureConfluenceMath.Calculation(raw, raw.Length);
        var st = new decimal?[raw.Length];
        var lq = new decimal?[raw.Length];
        var im = new decimal?[raw.Length];
        var ag = new decimal?[raw.Length];
        StructureConfluenceMath.Fill(raw, raw.Length, calc, st, lq, im, ag, default);
        var expectedEvent = new decimal?[raw.Length];
        var expectedStage = new decimal?[raw.Length];
        OrderedStructureEvidenceMath.Project(lq, st, im, expectedEvent, expectedStage, default);
        Assert.Equal(expectedEvent, actual.GetSeries("Event"));
        Assert.Equal(expectedStage, actual.GetSeries("Stage"));

        var owners = Owners.Select(t => IndicatorFactory.CreateStatic(t).Calculate(bars).GetSeries("Direction")).ToArray();
        var oL = new decimal?[raw.Length];
        var oS = new decimal?[raw.Length];
        var oI = new decimal?[raw.Length];
        for (int t = 0; t < raw.Length; t++)
        {
            static int? AsSign(decimal? v) => v is decimal d ? (int)d : null;
            var row = StructureConfluenceMath.Combine(
                AsSign(owners[0][t]),
                AsSign(owners[1][t]),
                AsSign(owners[2][t]),
                AsSign(owners[3][t]),
                AsSign(owners[4][t]));
            oL[t] = row.Liquidity;
            oS[t] = row.Structure;
            oI[t] = row.Imbalance;
        }
        var ownerEvent = new decimal?[raw.Length];
        var ownerStage = new decimal?[raw.Length];
        OrderedStructureEvidenceMath.Project(oL, oS, oI, ownerEvent, ownerStage, default);
        Assert.Equal(ownerEvent, actual.GetSeries("Event"));
        Assert.Equal(ownerStage, actual.GetSeries("Stage"));

        int sweeps = expectedStage.Count(s => s == 1m);
        int shifts = expectedStage.Count(s => s == 2m);
        log.WriteLine($"Walk(600,2): sweeps={sweeps}, shifts={shifts}, plusEvents={expectedEvent.Count(e => e == 1m)}, minusEvents={expectedEvent.Count(e => e == -1m)}");
        Assert.True(sweeps > 0);

        foreach (int seed in new[] { 78, 102 })
        {
            var rng = new Random(seed);
            var wicked = Walk(600, seed).Select(v =>
            {
                if (rng.Next(7) != 0) return v;
                decimal pad = rng.Next(10, 65);
                return rng.Next(2) == 0 ? v with { High = v.High + pad } : v with { Low = Math.Max(1m, v.Low - pad) };
            }).ToArray();
            var wr = ind.Calculate(wicked);
            Assert.True(wr.IsSuccessful, wr.ErrorMessage);
            var we = wr.GetSeries("Event");
            var ws = wr.GetSeries("Stage");
            Assert.Contains<decimal?>(1m, we);
            Assert.Contains<decimal?>(-1m, we);
            Assert.Contains<decimal?>(2m, ws);

            var wrRaw = wicked.Select(Raw).ToArray();
            var wrCalc = new StructureConfluenceMath.Calculation(wrRaw, wrRaw.Length);
            var wSt = new decimal?[wrRaw.Length];
            var wLq = new decimal?[wrRaw.Length];
            var wIm = new decimal?[wrRaw.Length];
            var wAg = new decimal?[wrRaw.Length];
            StructureConfluenceMath.Fill(wrRaw, wrRaw.Length, wrCalc, wSt, wLq, wIm, wAg, default);
            var wExpE = new decimal?[wrRaw.Length];
            var wExpS = new decimal?[wrRaw.Length];
            OrderedStructureEvidenceMath.Project(wLq, wSt, wIm, wExpE, wExpS, default);
            Assert.Equal(wExpE, we);
            Assert.Equal(wExpS, ws);
        }

        // Prefix parity across non-trivial prefix lengths plus invalid-bar reset & zero-volume validity.
        for (int n = 1; n <= 160; n++)
        {
            var prefix = ind.Calculate(bars[..n]);
            Assert.True(prefix.IsSuccessful);
            Assert.Equal(expectedEvent.Take(n), prefix.GetSeries("Event"));
            Assert.Equal(expectedStage.Take(n), prefix.GetSeries("Stage"));
        }

        var gapped = Walk(160, 731);
        gapped[40] = gapped[40] with { Low = -1m };
        gapped[41] = gapped[41] with { Volume = -1 };
        gapped[81] = gapped[81] with { High = gapped[81].Low - 1m };
        gapped[82] = gapped[82] with { Volume = 0 };
        var gapRes = ind.Calculate(gapped);
        Assert.True(gapRes.IsSuccessful, gapRes.ErrorMessage);
        foreach (int idx in new[] { 40, 41, 81 })
        {
            Assert.Null(gapRes.GetSeries("Event")[idx]);
            Assert.Null(gapRes.GetSeries("Stage")[idx]);
        }

        var seg1 = ind.Calculate(gapped[..40]);
        var seg2 = ind.Calculate(gapped[42..81]);
        var seg3 = ind.Calculate(gapped[82..]);
        Assert.Equal(seg1.GetSeries("Event"), gapRes.GetSeries("Event").Take(40));
        Assert.Equal(seg1.GetSeries("Stage"), gapRes.GetSeries("Stage").Take(40));
        Assert.Equal(seg2.GetSeries("Event"), gapRes.GetSeries("Event").Skip(42).Take(39));
        Assert.Equal(seg2.GetSeries("Stage"), gapRes.GetSeries("Stage").Skip(42).Take(39));
        Assert.Equal(seg3.GetSeries("Event"), gapRes.GetSeries("Event").Skip(82));
        Assert.Equal(seg3.GetSeries("Stage"), gapRes.GetSeries("Stage").Skip(82));
    }

    [Theory]
    [InlineData(TimeFrame.D1)]
    [InlineData(TimeFrame.W1)]
    [InlineData(TimeFrame.MN1)]
    public void FullHistoryPrecedesSlicingBacktestAndScreenerWork(TimeFrame frame)
    {
        var bars = Walk(120, 102);
        var ind = Create();
        var full = ind.Calculate(bars);
        Assert.True(full.IsSuccessful, full.ErrorMessage);

        const int startIndex = 40;
        var window = bars[startIndex..];
        var proof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window, bars, this, "P31", frame, null);
        var sliced = ind.Calculate(proof);
        Assert.True(sliced.IsSuccessful, sliced.ErrorMessage);
        foreach (string k in Keys)
            Assert.Equal(full.GetSeries(k).Skip(startIndex), sliced.GetSeries(k));

        window[0] = B(startIndex, 100m, 101m, 99m, 100m, 100);
        Assert.False(ind.Calculate(proof).IsSuccessful);
        Assert.Empty(ind.Stage);

        var raw = bars.Select(Raw).ToArray();
        var rawWindow = raw[startIndex..];
        var btInput = FullHistoryIndicatorInput<CandleData>.FromLoadedHistory(rawWindow, raw, this, "P31", frame, null);
        var set = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, btInput, frame,
        [
            new("evt", Type, null, OutputName: "Event", StrictOutputName: true),
            new("stg", Type, null, OutputName: "Stage", StrictOutputName: true),
        ]);
        for (int i = 0; i < rawWindow.Length; i++)
        {
            Assert.Equal(full.GetSeries("Event")[startIndex + i], set.ValueAt("evt", i));
            Assert.Equal(full.GetSeries("Stage")[startIndex + i], set.ValueAt("stg", i));
        }

        var side = new ScreenerIndicatorSideConfig { IndicatorType = Type, OutputName = "Event" };
        var rule = new ScreenerIndicatorEntry { LeftHand = side };
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(Type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(rule));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(rule));
        var extractor = new ScreenerValueExtractor();
        Assert.Equal(full.GetSeries("Event")[^1], extractor.ExtractValueNullable(side, bars));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsStyleUnitsSuppressionAutoHealAndMalformedInputsMatchContract(bool onlyOrphans)
    {
        var ind = Create();
        var settings = ind.GetDefaultSettings();
        Assert.Equal(Type, settings.TypeEnum);
        Assert.Equal(CoreIndicatorCategory.MarketStructure, settings.Category);
        Assert.False(settings.IsEnabled);
        Assert.False(settings.IsOverlay);
        Assert.True(settings.UseUpDownColors);
        Assert.True(settings.IncludeZeroBaseline);
        Assert.Equal(IndicatorDefaultConstants.PatternFlagBidirectionalMinValue, settings.MinValue);
        Assert.Equal(IndicatorDefaultConstants.PatternFlagMaxValue, settings.MaxValue);
        Assert.IsType<CoreOrderedStructureEvidenceParameter>(settings.ParameterObject);
        Assert.Equal(0, settings.ParameterObject!.GetRequiredWarmupBars());
        Assert.False(IndicatorTimeframePolicy.RequiresCanonicalDaily(Type));
        Assert.Equal((int)IndicatorType.ReversalContext + 1, (int)Type);
        Assert.Equal(ChannelNormalization.None, FeatureChannelNormalizationDefaults.ForIndicator(Type));
        Assert.Equal(SeriesPrimitiveType.Histogram, SeriesRenderStyleCatalog.ResolveDefaultPrimitive(settings, "Event"));
        Assert.Equal("Event", Assert.Single(settings.SeriesColors).Name);

        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(Keys, units.Keys);
        Assert.Equal("signal", units["Event"]);
        Assert.Equal("dimensionless", units["Stage"]);
        Assert.Equal(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(Type, "Event"));
        Assert.Equal(ComparisonIndicatorTransformKind.Invariant, IndicatorOutputUnitCatalog.ClassifyForComparison(Type, "Main", isOverlay: false));

        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, "Stage"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "Event"));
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
        foreach (string key in new[] { "Main", "mAiN", "Stage", "sTaGe" })
            settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });
        var loaded = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
        Assert.IsType<CoreOrderedStructureEvidenceParameter>(loaded.ParameterObject);

        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(ind.CalculateSeries([1m, 2m]).IsSuccessful);
        var x = Walk(4, 2);
        foreach (var bad in new CoreCandleData?[] { null, x[0], B(-1, 100m, 101m, 99m, 100m, 100) })
        {
            var res = ind.Calculate([x[0], bad!]);
            Assert.False(res.IsSuccessful);
            Assert.Contains("index 1", res.ErrorMessage);
            Assert.Empty(ind.Stage);
        }
    }

    [Fact]
    public void WarmLoopAllocatesNothingAndRentalReturnsOnCancellation()
    {
        var input = Walk(400, 2);
        var bars = input.Select(Raw).ToArray();
        var calc = new StructureConfluenceMath.Calculation(bars, bars.Length);
        var events = new decimal?[bars.Length];
        var stages = new decimal?[bars.Length];
        void Kernel() => OrderedStructureEvidenceMath.Fill(bars, bars.Length, calc, events, stages, default);
        for (int i = 0; i < 64; i++) Kernel();
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 1000; i++) Kernel(); });
        Assert.Equal(0L, bytes);

        var ci = Create();
        using var cancel = new CancellationTokenSource();
        using var watch = new PoolWatch(cancel, ArrayPool<CandleData>.Shared.GetHashCode()) { Thread = Environment.CurrentManagedThreadId };
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            ci.CalculateAsync(input, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        watch.Thread = 0;
        Assert.Equal(cancel.Token, ex.CancellationToken);
        Assert.Single(watch.Rented);
        Assert.Equal(watch.Rented, watch.Returned);

        using var mathCancel = new CancellationTokenSource();
        using var mathWatch = new PoolWatch(mathCancel, ArrayPool<decimal?>.Shared.GetHashCode()) { Thread = Environment.CurrentManagedThreadId };
        var mathEx = Assert.ThrowsAny<OperationCanceledException>(() =>
            OrderedStructureEvidenceMath.Fill(bars, bars.Length, calc, events, stages, mathCancel.Token));
        mathWatch.Thread = 0;
        Assert.Equal(mathCancel.Token, mathEx.CancellationToken);
        Assert.Single(mathWatch.Rented);
        Assert.Equal(mathWatch.Rented, mathWatch.Returned);
        log.WriteLine($"1000 Fill calls={bytes} B; candleRent={watch.Rented.Count}/{watch.Returned.Count}; scratchRent={mathWatch.Rented.Count}/{mathWatch.Returned.Count}");
    }

    private sealed class PoolWatch(CancellationTokenSource cancel, int poolHash) : EventListener
    {
        internal int Thread;
        internal readonly List<int> Rented = new(), Returned = new();
        private readonly int _pool = poolHash;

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

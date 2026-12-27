using System;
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
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class NominalCyclesTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.NominalCycles;
    private static readonly decimal[] Witness = [100, 120, 115, 105, 104, 100, 120, 115, 105, 110, 100, 115, 119];
    private static readonly string[] Keys = ["ObservedPeriod", "Phase", "FLD", "VtlLow", "VtlHigh", "Signal", "Target"];
    private static CoreCandleData[] Bars(params decimal[] prices) => prices.Select((p, t) =>
        new CoreCandleData(new DateTime(2024, 1, 1).AddDays(t), p, p, p, p, 0)).ToArray();
    private static IReadOnlyList<CoreCandleData> Proven(CoreCandleData[] x, int start = 0) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(start == 0 ? x : x[start..], x, TimeFrame.D1);
    private static CoreNominalCyclesIndicator Create(NominalCyclePeriod period = NominalCyclePeriod.Auto)
    {
        var indicator = Assert.IsType<CoreNominalCyclesIndicator>(IndicatorFactory.CreateStatic(Type));
        indicator.Configure(new CoreNominalCyclesParameter { CyclePeriod = period });
        return indicator;
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(3, 0)]
    [InlineData(4, 5)]
    [InlineData(6, 5)]
    [InlineData(7, 0)]
    [InlineData(8, 10)]
    [InlineData(12, 10)]
    [InlineData(13, 0)]
    [InlineData(15, 0)]
    [InlineData(16, 20)]
    [InlineData(24, 20)]
    [InlineData(25, 0)]
    [InlineData(31, 0)]
    [InlineData(32, 40)]
    [InlineData(48, 40)]
    [InlineData(49, 0)]
    [InlineData(63, 0)]
    [InlineData(64, 80)]
    [InlineData(96, 80)]
    [InlineData(97, 0)]
    [InlineData(512, 0)]
    public void ExactAutoBoundaries(int gap, int period) => Assert.Equal(period, NominalCyclesMath.ResolvePeriod(gap, NominalCyclePeriod.Auto));

    [Fact]
    public void ConfirmedBeforeCurrentBarAndTargetOnCrossOnly()
    {
        var bars = Bars(Witness);
        var result = Create().Calculate(Proven(bars));
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Same(result.MainValues, result.GetSeries("ObservedPeriod"));
        Assert.Equal(Keys, result.SeriesNamesList.Skip(1));
        foreach (string key in Keys) Assert.All(result.GetSeries(key).Take(7), Assert.Null);
        Assert.Equal(5m, result.MainValues[7]);
        Assert.Equal(0.4m, result.GetSeries("Phase")[7]);
        Assert.Equal(110m, result.GetSeries("FLD")[11]);
        Assert.Equal(120m, result.GetSeries("Target")[11]);
        Assert.Null(result.GetSeries("Target")[12]);
        var fixedT = Create(NominalCyclePeriod.Bars5).Calculate(Proven(Bars(100, 100, 100, 100)));
        Assert.Equal(new decimal?[] { null, null, 100, 100 }, fixedT.GetSeries("FLD"));
        foreach (string key in Keys.Where(k => k != "FLD")) Assert.All(fixedT.GetSeries(key), Assert.Null);
        for (int n = 1; n <= bars.Length; n++)
        {
            var prefix = Create().Calculate(Proven(bars[..n]));
            foreach (string key in Keys) Assert.Equal(result.GetSeries(key).Take(n), prefix.GetSeries(key));
            var suffix = Create().Calculate(Proven(bars, n - 1));
            foreach (string key in Keys) Assert.Equal(result.GetSeries(key).Skip(n - 1), suffix.GetSeries(key));
        }
    }

    [Fact]
    public void EarlierLowAt512IsIncludedBut513IsExpired()
    {
        var bars = Bars(Witness.Concat(Enumerable.Repeat(119m, 515)).ToArray());
        var result = Create().Calculate(Proven(bars));
        Assert.Equal(5m, result.MainValues[517]);
        foreach (string key in Keys) Assert.Null(result.GetSeries(key)[518]);
        Assert.Equal(119m, Create(NominalCyclePeriod.Bars5).Calculate(Proven(bars)).GetSeries("FLD")[518]);
    }

    [Fact]
    public void D1ProofInvalidRowsOverflowAndNonIncreasingTime()
    {
        var indicator = Create(NominalCyclePeriod.Bars5);
        var bars = Bars(Witness);
        Assert.False(indicator.Calculate(bars).IsSuccessful);
        Assert.False(indicator.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.False(indicator.CalculateSeries([1m]).IsSuccessful);
        Assert.Empty(indicator.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var bad in new[] { bars[1] with { Timestamp = bars[0].Timestamp }, bars[1] with { Timestamp = bars[0].Timestamp.AddTicks(-1) }, null })
        {
            var r = indicator.Calculate(Proven([bars[0], bad!])); Assert.False(r.IsSuccessful);
            Assert.Contains("index 1", r.ErrorMessage); Assert.Empty(indicator.FLD);
        }
        foreach (var bad in new[] { bars[5] with { Volume = -1 }, bars[5] with { Low = -1 }, bars[5] with { High = 90 } })
        {
            var invalid = (CoreCandleData[])bars.Clone(); invalid[5] = bad;
            var r = indicator.Calculate(Proven(invalid));
            var after = indicator.Calculate(Proven(invalid[6..]));
            foreach (string key in Keys)
            {
                Assert.Null(r.GetSeries(key)[5]); Assert.Equal(after.GetSeries(key), r.GetSeries(key).Skip(6));
            }
        }
        var extreme = Bars(100, 100, decimal.MaxValue, 100, 100, 100, 100, 100);
        var overflow = indicator.Calculate(Proven(extreme));
        Assert.True(overflow.IsSuccessful);
        foreach (string key in Keys) Assert.Null(overflow.GetSeries(key)[4]);
        Assert.Equal(new decimal?[] { null, null, 100 }, overflow.GetSeries("FLD").Skip(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create((NominalCyclePeriod)7));
    }

    [Fact]
    public void PriceSubsetAndHistoryContract()
    {
        var s = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(x => x.TypeEnum == Type));
        Assert.True(s.IsOverlay); Assert.True(IndicatorTimeframePolicy.RequiresCanonicalDaily(Type));
        var cond = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = Type } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(cond));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(cond));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(7, units.Count);
        Assert.Equal(new[] { "bars", "ratio", "price", "price", "price", "signal", "price" }, Keys.Select(k => units[k]));
        foreach (string k in Keys)
        {
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, k));
            Assert.Equal(k is "ObservedPeriod" or "Phase" or "Signal", IndicatorChartSuppression.IsSuppressed(Type, k));
        }
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, "Main"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, "Main"));
        Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveEffectivePrimitive(s, "Target"));
        Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveExplicitPrimitive(s, "Target"));
        foreach (string k in new[] { "FLD", "VtlLow", "VtlHigh" }) Assert.Equal(SeriesPrimitiveType.Line, SeriesRenderStyleCatalog.ResolveEffectivePrimitive(s, k));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutoHealOnReloadDropsHiddenStylesAndRestoresDefaultsIfOnlyOrphansRemain(bool onlyOrphans)
    {
        var settings = Create().GetDefaultSettings();
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        if (!onlyOrphans)
        {
            settings.SeriesColors[0].Color = IndicatorColor.FromRgb(12, 34, 56);
            settings.SeriesColors[0].IsVisible = false;
            settings.SeriesColors.Single(s => s.Name == "Target").RenderPrimitive = null;
        }
        string expected = JsonSerializer.Serialize(settings.SeriesColors, options);
        if (onlyOrphans) settings.SeriesColors.Clear();
        foreach (string key in new[] { "Main", "mAiN", "ObservedPeriod", "oBsErVeDpErIoD", "Phase", "pHaSe", "Signal", "sIgNaL" })
            settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });

        var loaded = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
        Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveExplicitPrimitive(loaded, "Target"));
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
    }

    [Fact]
    public void RestoringDefaultTargetStillUsesDot()
    {
        var setting = Create().GetDefaultSettings();
        var row = Assert.Single(setting.SeriesColors.Where(s => s.Name == "Target"));
        row.RenderPrimitive = SeriesRenderStyleCatalog.NormalizePrimitiveOverride(setting, "Target", SeriesPrimitiveType.Line);
        Assert.Equal(SeriesPrimitiveType.Line, SeriesRenderStyleCatalog.ResolveExplicitPrimitive(setting, "Target"));
        row.RenderPrimitive = SeriesRenderStyleCatalog.NormalizePrimitiveOverride(setting, "Target", SeriesPrimitiveType.Dot);
        Assert.Null(row.RenderPrimitive);
        Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveExplicitPrimitive(setting, "Target"));
        Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveExplicitPrimitive(setting, "target"));
        Assert.Null(SeriesRenderStyleCatalog.ResolveExplicitPrimitive(setting, "FLD"));

        var other = IndicatorFactory.CreateStatic(IndicatorType.ParabolicSAR).GetDefaultSettings();
        other.MainRenderPrimitive = null;
        if (other.SeriesColors != null)
            foreach (var config in other.SeriesColors) config.RenderPrimitive = null;
        Assert.Null(SeriesRenderStyleCatalog.ResolveExplicitPrimitive(other, "Main"));
    }

    [Fact]
    public void NoPerBarAllocationAndCancellationReturnsActualRental()
    {
        var x = Bars(Witness);
        var ctx = new PatternSeriesContext(x.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray(), x.Length);
        var columns = new NominalCyclesMath.Columns(x.Length);
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 1000; i++) NominalCyclesMath.Fill(ctx, NominalCyclePeriod.Auto, 0, columns, default); });
        Assert.Equal(0L, bytes); Assert.Equal(120m, columns.Target[11]);
        using var cancel = new CancellationTokenSource();
        var proven = Proven(x); var indicator = Create();
        using var listener = new PoolWatch(cancel); listener.Thread = Environment.CurrentManagedThreadId;
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => indicator.CalculateAsync(proven, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        listener.Thread = 0; Assert.Equal(cancel.Token, ex.CancellationToken);
        Assert.Single(listener.Rented); Assert.Equal(listener.Rented, listener.Returned);
        log.WriteLine($"1000 Fill calls={bytes} B; rent={listener.Rented.Count}, return={listener.Returned.Count}, same={listener.Rented.SequenceEqual(listener.Returned)}");
    }

    private sealed class PoolWatch(CancellationTokenSource cancel) : EventListener
    {
        internal int Thread; internal readonly List<int> Rented = new(), Returned = new();
        private readonly int pool = System.Buffers.ArrayPool<CandleData>.Shared.GetHashCode();
        protected override void OnEventSourceCreated(EventSource src) { if (src.Name == "System.Buffers.ArrayPoolEventSource") EnableEvents(src, EventLevel.Verbose); }
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (Thread == 0 || Thread != Environment.CurrentManagedThreadId || e.Payload is not { Count: >= 3 } p || p[2] is not int id || id != pool || p[0] is not int buffer) return;
            if (e.EventName == "BufferRented") { Rented.Add(buffer); cancel.Cancel(); }
            if (e.EventName == "BufferReturned") Returned.Add(buffer);
        }
    }
}

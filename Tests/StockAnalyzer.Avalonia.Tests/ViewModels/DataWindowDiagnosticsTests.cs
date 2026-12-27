using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Threading.Channels;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class DataWindowDiagnosticsTests(ITestOutputHelper output)
{
    private static CoreCandleData[] Candles(int n) => Enumerable.Range(0, n).Select(i =>
    {
        decimal p = 100m + (decimal)Math.Sin(i * 0.3) * 6m + i / 10m;
        return new CoreCandleData(new DateTime(2024, 1, 1).AddDays(i), p, p + 1m, p - 1m, p, 1000);
    }).ToArray();

    private sealed class FixedMarket(IReadOnlyList<CandleData> bars) : IDataService
    {
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame frame, int count = 100)
            => Task.FromResult(bars);
    }

    private static readonly HashSet<string> DiagnosticKeys = new(StringComparer.Ordinal)
        { "Hilbert Period", "Hilbert Phase", "Hilbert Cycle Angular Frequency", "Status Flags" };

    private static DataWindowItemViewModel[] Rows(DataWindowViewModel dw) => dw.IndicatorItems.SelectMany(x => x.Children)
        .Where(r => DiagnosticKeys.Contains(r.Name)).ToArray();

    [Fact]
    public async Task RealDailyPublicationLatestHistoricalAndSelectedSlice()
    {
        var bars = Candles(120);
        var messenger = new StrongReferenceMessenger();
        var dispatcher = new SynchronousDispatcherService();
        var data = new FixedMarket(bars.Select(x => new CandleData(x.Timestamp, x.Open, x.High, x.Low, x.Close, x.Volume)).ToArray());
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), new TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), dispatcher, null,
            new AnalysisPipelineService(), null, null, null, messenger: messenger);
        chart.EnableExtendedLookbackForIndicators = false;
        using var dw = new DataWindowViewModel(chart, messenger, dispatcher);
        var h = DefaultCoreIndicatorSettings.GetDefault().Single(x => x.TypeEnum == IndicatorType.HilbertTransform);
        h.Id = "hilbert"; h.IsEnabled = true; h.UpdateDisplayName();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        messenger.Register<IndicatorResultsUpdatedMessage>(this, (_, _) =>
        {
            if (chart.IndicatorResults?.TryGetValue(h.Id, out var r) == true &&
                chart.GetHilbertDiagnosticRows(h, r, chart.Candles.Count - 1) != null)
                ready.TrySetResult();
        });
        await chart.LoadDataAsync();
        chart.VisibleStartIndex = 20;
        dw.Receive(new CrosshairPositionChangedMessage(new CrosshairPositionData { ChartSymbol = chart.Symbol, CandleIndex = 98, HoveredCandle = bars[118] }));
        chart.Indicators.Clear(); chart.Indicators.Add(h);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        chart.VisibleStartIndex = 20;
        var latest = new CrosshairPositionChangedMessage(new CrosshairPositionData { ChartSymbol = chart.Symbol, CandleIndex = 99, HoveredCandle = bars[119] });
        var historical = new CrosshairPositionChangedMessage(new CrosshairPositionData { ChartSymbol = chart.Symbol, CandleIndex = 98, HoveredCandle = bars[118] });
        var historical2 = new CrosshairPositionChangedMessage(new CrosshairPositionData { ChartSymbol = chart.Symbol, CandleIndex = 97, HoveredCandle = bars[117] });
        var live = new CrosshairPositionChangedMessage(new CrosshairPositionData { ChartSymbol = chart.Symbol, CandleIndex = -1 });
        Assert.Empty(Rows(dw));
        dw.Receive(latest);
        Assert.Equal(4, Rows(dw).Length);
        var preparedRows = Rows(dw);
        dw.Receive(historical);
        Assert.Empty(Rows(dw));
        dw.Receive(live);
        Assert.Equal(4, Rows(dw).Length);
        Assert.Equal(preparedRows, Rows(dw));
        // A renderer-only slice of the same calculation is not the data window's selected result.
        var original = chart.IndicatorResults![h.Id];
        chart.CurrentSnapshot = new ChartDataSnapshot(bars, chart.Symbol, chart.SelectedTimeFrame.ToString(), chart.IndicatorResults,
            chart.Indicators, startIndex:20, count:100, chartType:ChartType.Candlestick);
        dw.Receive(latest);
        Assert.Equal(4, Rows(dw).Length);

        // Compare the same production hover path with identical series and no published pair.
        void Warm()
        {
            for (int i = 0; i < 3; i++)
            {
                dw.Receive(latest); dw.Receive(historical); dw.Receive(historical2);
            }
        }
        (long transition,long steady) Measure()
        {
            long transition = 0, steady = 0;
            for (int i = 0; i < 12; i++)
            {
                dw.Receive(latest);
                long before = GC.GetAllocatedBytesForCurrentThread();
                dw.Receive(historical);
                transition += GC.GetAllocatedBytesForCurrentThread() - before;
                before = GC.GetAllocatedBytesForCurrentThread();
                dw.Receive(historical2);
                steady += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            return (transition,steady);
        }
        Warm();
        var with = Measure();
        var owner = dw.IndicatorItems.Single(x => x.Children.Any(r => r.AssociateId == h.Id));
        int observed = 0;
        NotifyCollectionChangedEventHandler observer = (_, _) => observed++;
        owner.Children.CollectionChanged += observer;
        Warm();
        var withObserver = Measure();
        owner.Children.CollectionChanged -= observer;
        var plain = IndicatorResult.Success(original.SeriesNamesList.ToDictionary(n => n, n => original.GetSeries(n)));
        chart.IndicatorResults = new Dictionary<string, IIndicatorResult> { [h.Id] = plain };
        Warm();
        var without = Measure();
        owner.Children.CollectionChanged += observer;
        Warm();
        var withoutObserver = Measure();
        owner.Children.CollectionChanged -= observer;
        Assert.True(observed > 0);
        output.WriteLine($"observer delta transition={withObserver.transition - withoutObserver.transition}, steady={withObserver.steady - withoutObserver.steady}");
        Assert.Equal(withoutObserver, withObserver);
        output.WriteLine($"12 transitions with={with.transition}, without={without.transition}, delta={with.transition-without.transition}; 12 historical with={with.steady}, without={without.steady}, delta={with.steady-without.steady}");
        Assert.Empty(Rows(dw));

        chart.IndicatorResults = new Dictionary<string, IIndicatorResult> { [h.Id] = new SlicedIndicatorResult(original, 0, original.Count) };
        dw.Receive(latest);
        Assert.Empty(Rows(dw));
        chart.Indicators.Remove(h);
        dw.Receive(live);
        Assert.Empty(Rows(dw));

        Assert.Equal(without.steady, with.steady);
        Assert.Equal(without.transition, with.transition);
    }

    [Fact]
    public void PreparedInformationalRowsNotifyExactTailIdentityAndOrder()
    {
        var owner = new DataWindowItemViewModel();
        var children = owner.InformationalChildren;
        var normal = new DataWindowItemViewModel { Name = "ordinary" };
        children.Add(normal);
        var rows = Enumerable.Range(0, 4).Select(i => new DataWindowItemViewModel { Name = "diagnostic" + i, AssociateId = "h" }).ToArray();
        children.Prepare(1, 1, rows);
        Assert.Equal(4, children.AttachPrepared(1, 1));
        var sequence = new (string Name, int Index, object? Row, int Count)[12];
        int n = 0;
        PropertyChangedEventHandler property = (_, e) => sequence[n++] = (e.PropertyName!, -1, null, children.Count);
        NotifyCollectionChangedEventHandler collection = (_, e) => sequence[n++] = (e.Action.ToString(), e.OldStartingIndex, e.OldItems![0], children.Count);
        ((INotifyPropertyChanged)children).PropertyChanged += property;
        children.CollectionChanged += collection;
        Assert.True(children.DetachPrepared(false));
        Assert.Equal(12, n);
        for (int i = 0; i < 4; i++)
        {
            int index = 4 - i;
            Assert.Equal(("Count", -1, (object?)null, index), sequence[3*i]);
            Assert.Equal(("Item[]", -1, (object?)null, index), sequence[3*i+1]);
            Assert.Equal(("Remove", index, (object?)rows[3-i], index), sequence[3*i+2]);
        }
        Assert.Same(normal, Assert.Single(children));
        ((INotifyPropertyChanged)children).PropertyChanged -= property;
        children.CollectionChanged -= collection;
        Assert.Equal(4, children.AttachPrepared(1, 1));
        Assert.True(children.DetachPrepared(true));
        Assert.Equal(0, children.AttachPrepared(1, 1));
        Assert.Same(normal, Assert.Single(children));
    }

    [Fact]
    public void RequestSelectionRejectsBeforeStagingAndDoesNotRewriteSettings()
    {
        var candles = Candles(2600);
        using var m = new SsaMultiComponentObject { EmbeddingDimension = 129 };
        m.Points.Add(new ChartPoint(candles[0].Timestamp, candles[0].Close));
        m.Points.Add(new ChartPoint(candles[19].Timestamp, candles[19].Close));
        var first = m.PrepareBoundedRequest(candles, SsaRequestScheduling.Synchronous)!;
        first.Calculate(candles, TimeSpan.FromDays(1));
        Assert.True(first.TryPublish());
        Assert.Equal(129, m.EmbeddingDimension);
        Assert.True(m.RequestedDimensionTruncated);
        Assert.Equal(10, m.EffectiveEmbeddingDimension);
        var prior = m.CompositePath;
        var old = m.PrepareBoundedRequest(candles, SsaRequestScheduling.Deferred)!;
        m.EmbeddingDimension = 128;
        var current = m.PrepareBoundedRequest(candles, SsaRequestScheduling.Synchronous)!;
        current.Calculate(candles, default);
        Assert.True(current.TryPublish());
        old.Calculate(candles, default);
        Assert.False(old.TryPublish());
        Assert.False(m.RequestedDimensionTruncated);
        Assert.NotSame(prior, m.CompositePath);

        m.Points[1] = new ChartPoint(candles[2499].Timestamp, candles[2499].Close);
        m.EmbeddingDimension = 256;
        Assert.NotNull(m.PrepareBoundedRequest(candles, SsaRequestScheduling.Deferred));
        m.Points[1] = new ChartPoint(candles[2500].Timestamp, candles[2500].Close);
        Assert.Null(m.PrepareBoundedRequest(candles, SsaRequestScheduling.Deferred));
        long beforeReject = GC.GetAllocatedBytesForCurrentThread();
        int accepted = 0;
        for (int i = 0; i < 100; i++) if (m.PrepareBoundedRequest(candles, SsaRequestScheduling.Deferred) != null) accepted++;
        long rejectBytes = GC.GetAllocatedBytesForCurrentThread() - beforeReject;
        Assert.Equal(0, accepted); Assert.Equal(0, rejectBytes);
        output.WriteLine($"rejected 100 requests, bytes={rejectBytes}");
        Assert.False(m.IsBoundedResultCurrent);
        Assert.Empty(m.GetCalculatedValues());
        m.Points[1] = new ChartPoint(candles[19].Timestamp, candles[19].Close);
        m.EmbeddingDimension = 257;
        Assert.Null(m.PrepareBoundedRequest(candles, SsaRequestScheduling.Deferred));
        beforeReject = GC.GetAllocatedBytesForCurrentThread();
        accepted = 0;
        for (int i = 0; i < 100; i++) if (m.PrepareBoundedRequest(candles, SsaRequestScheduling.Deferred) != null) accepted++;
        rejectBytes = GC.GetAllocatedBytesForCurrentThread() - beforeReject;
        Assert.Equal(0, accepted); Assert.Equal(0, rejectBytes);
        output.WriteLine($"rejected 100 dimension requests, bytes={rejectBytes}");
        m.Recalculate(candles);
        Assert.True(m.IsBoundedResultCurrent);
        Assert.Equal(257, m.EmbeddingDimension);
        Assert.Equal(20, m.SampleCount);
    }

    [Theory]
    [InlineData(50, 25)]
    [InlineData(260, 128)]
    public void ProjectionAndSupportBoundedRequestsUseSameEffectiveDimensionAsLegacyCappedInput(int count, int effective)
    {
        var candles = Candles(count);
        using var projection = new SsaProjectionObject { EmbeddingDimension = 129 };
        using var expected = new SsaProjectionObject { EmbeddingDimension = 128 };
        foreach (var obj in new[] { projection, expected })
        {
            obj.Points.Add(new ChartPoint(candles[0].Timestamp, candles[0].Close));
            obj.Points.Add(new ChartPoint(candles[^1].Timestamp, candles[^1].Close));
        }
        var req = projection.PrepareBoundedRequest(candles, SsaRequestScheduling.Synchronous)!;
        req.Calculate(candles, default);
        Assert.True(req.TryPublish());
        expected.Recalculate(candles);
        Assert.Equal(expected.ProjectedPath, projection.ProjectedPath);
        Assert.Equal(expected.SeparabilityScore, projection.SeparabilityScore);
        Assert.Equal(effective, projection.EffectiveEmbeddingDimension);
        Assert.True(projection.RequestedDimensionTruncated);
        Assert.Equal(129, projection.EmbeddingDimension);

        var support = new SsaSupportResistanceObject { EmbeddingDimension = 129 };
        support.Points.AddRange(projection.Points);
        var r = support.PrepareBoundedRequest(candles, SsaRequestScheduling.Synchronous)!;
        r.Calculate(candles, default);
        Assert.True(r.TryPublish());
        Assert.Equal(effective, support.CalculatedResult!.EmbeddingDimension);
        Assert.Equal(129, support.EmbeddingDimension);
        Assert.True(support.RequestedDimensionTruncated);
    }

    [Fact]
    public async Task RealGroupedRenderPreservesOrdinaryAndEffectivePeriodRowsWithTwoPublishedInstances()
    {
        var bars = Candles(120);
        var messenger = new StrongReferenceMessenger();
        var dispatcher = new SynchronousDispatcherService();
        var data = new FixedMarket(bars.Select(x => new CandleData(x.Timestamp, x.Open, x.High, x.Low, x.Close, x.Volume)).ToArray());
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), new TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), dispatcher, null,
            new AnalysisPipelineService(), null, null, null, messenger: messenger);
        chart.EnableExtendedLookbackForIndicators = false;
        var a = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.HilbertTransform);
        var b = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.HilbertTransform);
        a.Id = "a"; b.Id = "b"; a.IsEnabled = b.IsEnabled = true;
        a.DynamicPeriodIndicatorId = b.Id; a.DynamicPeriodOutputSeriesName = IndicatorResult.MainSeriesName;
        a.UpdateDisplayName(); b.UpdateDisplayName();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        messenger.Register<IndicatorResultsUpdatedMessage>(this, (_, _) =>
        {
            var results = chart.IndicatorResults;
            if (results?.TryGetValue(a.Id, out var r) == true && results.TryGetValue(b.Id, out var s)
                && chart.GetHilbertDiagnosticRows(a, r, bars.Length - 1) != null
                && chart.GetHilbertDiagnosticRows(b, s, bars.Length - 1) != null)
                ready.TrySetResult();
        });
        await chart.LoadDataAsync();
        chart.Indicators.Clear(); chart.Indicators.Add(b); chart.Indicators.Add(a);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var ra = chart.IndicatorResults![a.Id];
        var rb = chart.IndicatorResults![b.Id];
        Assert.NotNull(ra.EffectiveDynamicPeriods);
        using var dw = new DataWindowViewModel(chart, messenger, dispatcher);
        // Hilbert currently emits three series and normal routing selects Independent; exercise
        // the existing grouped presentation seam with a single selected visible series of each
        // exact real result. No values or diagnostic payloads are reconstructed in this fixture.
        var entryType = typeof(DataWindowViewModel).GetNestedType("GroupedIndicatorEntry", BindingFlags.NonPublic)!;
        var group = Activator.CreateInstance(entryType, true)!;
        entryType.GetProperty("TypeName")!.SetValue(group, "Hilbert");
        var render = entryType.GetMethod("Render")!;
        var preparation = typeof(DataWindowViewModel).GetField("_preparingHilbertRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void RenderGroup(int index, bool prepare)
        {
            if (dw.IndicatorItems.Count > 0) Assert.True(dw.IndicatorItems[0].InformationalChildren.DetachPrepared(prepare));
            entryType.GetProperty("Items")!.SetValue(group, new List<(CoreIndicatorSettings, IIndicatorResult, List<string>, int)>
            {
                (a, ra, new() { "Main" }, index), (b, rb, new() { "Main" }, index)
            });
            preparation.SetValue(dw, prepare);
            try { render.Invoke(group, new object[] { dw, 0, index }); }
            finally { preparation.SetValue(dw, false); }
        }
        dw.IndicatorItems.Clear();
        RenderGroup(118, true);
        var ordinary = dw.IndicatorItems[0].Children.ToArray();
        Assert.Equal(3, ordinary.Length);
        Assert.Contains(ordinary, r => r.AssociateId == a.Id && !r.ShowCheckbox);
        RenderGroup(119, false);
        var all = dw.IndicatorItems[0].Children.ToArray();
        Assert.Equal(11, all.Length);
        Assert.Equal(ordinary, all.Take(3));
        var groups = all.Skip(3).Chunk(4).ToArray();
        Assert.Equal(new[] { a.Id, b.Id }.Order(), groups.Select(g => g[0].AssociateId!).Order());
        foreach (var g in groups)
        {
            Assert.Equal(new[] { "Hilbert Period", "Hilbert Phase", "Hilbert Cycle Angular Frequency", "Status Flags" }, g.Select(x => x.Name));
            Assert.All(g, row => Assert.Equal(g[0].AssociateId, row.AssociateId));
        }
        RenderGroup(118, false);
        Assert.Equal(ordinary, dw.IndicatorItems[0].Children);
        RenderGroup(119, false);
        Assert.Equal(all, dw.IndicatorItems[0].Children);
        chart.IsSameAxisComparisonEnabled = true;
        Assert.Empty(Rows(dw));
    }


    private sealed class BarOnlyManager(ITimeFrameManager inner) : ITimeFrameManager
    {
        public Task<IReadOnlyList<CandleData>> GetCandlesAsync(string symbol, TimeFrame frame, int count = 200, CancellationToken cancellationToken = default)
            => inner.GetCandlesAsync(symbol, frame, count, cancellationToken);
        public void InvalidateCache(string? symbol = null) => inner.InvalidateCache(symbol);
    }

    [Theory]
    [InlineData(TimeframeType.Weekly, 2024, 1, 5, false, true)]
    [InlineData(TimeframeType.Weekly, 2024, 1, 6, false, true)]
    [InlineData(TimeframeType.Weekly, 2024, 1, 7, true, true)]
    [InlineData(TimeframeType.Monthly, 2024, 1, 30, false, true)]
    [InlineData(TimeframeType.Monthly, 2024, 1, 31, true, true)]
    [InlineData(TimeframeType.Weekly, 2024, 1, 7, false, false)]
    public async Task RealPeriodPublicationRequiresExactConfirmedSourceCutoff(TimeframeType frame, int year, int month, int day, bool visible, bool capable)
    {
        DateTime cutoff = new(year, month, day);
        var bars = Candles(3600);
        var originalStart = bars[0].Timestamp;
        var daily = bars.Select((c,i) => new CandleData(cutoff.AddDays(i - bars.Length + 1), c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var messenger = new StrongReferenceMessenger();
        var dispatcher = new SynchronousDispatcherService();
        var data = new FixedMarket(daily);
        ITimeFrameManager manager = new TimeFrameManager(data);
        if (!capable) manager = new BarOnlyManager(manager);
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), manager,
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), dispatcher, null,
            new AnalysisPipelineService(), null, null, null, messenger: messenger);
        chart.EnableExtendedLookbackForIndicators = false;
        chart.SelectedTimeFrame = frame;
        var h = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.HilbertTransform);
        h.Id = "h"; h.IsEnabled = true; h.UpdateDisplayName();
        using var dw = new DataWindowViewModel(chart, messenger, dispatcher);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actualFrame = frame == TimeframeType.Weekly ? TimeFrame.W1 : TimeFrame.MN1;
        var expectedLast = TimeFrameAggregator.PeriodStart(cutoff, actualFrame);
        messenger.Register<IndicatorResultsUpdatedMessage>(this, (_, _) =>
        {
            if (chart.Candles.Count > 50 && chart.Candles[^1].Timestamp == expectedLast
                && chart.IndicatorResults?.TryGetValue(h.Id, out var r) == true && r.CustomData is HilbertPolarSnapshot)
                ready.TrySetResult();
        });
        await chart.LoadDataAsync();
        chart.Indicators.Clear(); chart.Indicators.Add(h);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        dw.Receive(new CrosshairPositionChangedMessage(new CrosshairPositionData { ChartSymbol = chart.Symbol, CandleIndex = -1 }));
        Assert.Equal(visible ? 4 : 0, Rows(dw).Length);
        output.WriteLine($"{frame} source={cutoff:yyyy-MM-dd}, actualBar={chart.Candles[^1].Timestamp:yyyy-MM-dd}, capability={capable}, rows={Rows(dw).Length}");
        if (visible && frame == TimeframeType.Weekly)
        {
            var alignedReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            messenger.Register<IndicatorResultsUpdatedMessage>(new object(), (_, _) =>
            {
                if (chart.IndicatorResults?.TryGetValue(h.Id, out var result) == true && !result.IsSuccessful
                    && result.ErrorMessage == IndicatorTimeframeMessages.MonthlyRequiresDailyChart)
                    alignedReady.TrySetResult();
            });
            h.Timeframe = IndicatorTimeframe.Monthly;
            Assert.Empty(Rows(dw));
            await alignedReady.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(IndicatorTimeframeMessages.MonthlyRequiresDailyChart, chart.IndicatorResults![h.Id].ErrorMessage);
            Assert.Null(chart.IndicatorResults![h.Id].CustomData);
            Assert.Empty(Rows(dw));
        }
        if (visible && frame == TimeframeType.Monthly)
        {
            chart.ChartType = ChartType.HeikinAshi;
            Assert.Empty(Rows(dw));
        }
    }



    [Fact]
    public async Task ActualDailyToWeeklyAlignedHilbertNeverExposesTheHigherFramePair()
    {
        var bars = Candles(850);
        var daily = bars.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var messenger = new StrongReferenceMessenger();
        var dispatcher = new SynchronousDispatcherService();
        var data = new FixedMarket(daily);
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), new TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), dispatcher, null,
            new AnalysisPipelineService(), null, null, null, messenger: messenger);
        chart.EnableExtendedLookbackForIndicators = false;
        chart.MaxCandleCount = 850;
        chart.Indicators.Clear();
        var h = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.HilbertTransform);
        h.Id = "aligned"; h.IsEnabled = true; h.Timeframe = IndicatorTimeframe.Weekly; h.UpdateDisplayName();
        using var dw = new DataWindowViewModel(chart, messenger, dispatcher);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        messenger.Register<IndicatorResultsUpdatedMessage>(this, (_, _) =>
        {
            if (chart.Candles.Count == 850 && chart.IndicatorResults?.TryGetValue(h.Id, out var r) == true && r is TimeframeAlignedIndicatorResult)
                ready.TrySetResult();
        });
        await chart.LoadDataAsync();
        chart.Indicators.Add(h);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var result = Assert.IsType<TimeframeAlignedIndicatorResult>(chart.IndicatorResults![h.Id]);
        Assert.True(result.IsSuccessful);
        Assert.Equal(850, result.Count);
        int nonnull = result.MainValues.Count(v => v.HasValue);
        Assert.Equal(486, nonnull);
        Assert.Null(result.CustomData);
        dw.Receive(new CrosshairPositionChangedMessage(new CrosshairPositionData { ChartSymbol = chart.Symbol, CandleIndex = -1 }));
        Assert.Empty(Rows(dw));
        output.WriteLine($"D1->W1 real result={result.GetType().Name}, bars={result.Count}, nonnull={nonnull}, diagnostics={Rows(dw).Length}");
    }

    private sealed class IndicatorCompletionDispatcher : IDispatcherService
    {
        private readonly Channel<Action> _pending = Channel.CreateUnbounded<Action>();
        private readonly SynchronousDispatcherService _sync = new();
        public void Post(Action action) => _sync.Post(action);
        public void Post<T>(Action<T> action, T state)
        {
            if (state is System.Runtime.CompilerServices.ITuple tuple && tuple.Length >= 5 && tuple[0] is ChartViewModel
                && tuple[2] is IReadOnlyDictionary<string, IIndicatorResult>)
                _pending.Writer.TryWrite(() => _sync.Post(action, state));
            else _sync.Post(action, state);
        }
        public Task PostAsync(Func<Task> action) => _sync.PostAsync(action);
        public Task PostAsync<T>(Func<T, Task> action, T state) => _sync.PostAsync(action, state);
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        internal Task<Action> Next() => _pending.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    }

    private sealed class MutableMarket(IReadOnlyList<CandleData> rows) : IDataService
    {
        internal IReadOnlyList<CandleData> Rows { get; set; } = rows;
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame frame, int count = 100)
            => Task.FromResult(Rows);
    }

    [Fact]
    public async Task HilbertGenerationReplacementReuseCancellationAndAddedBarsCannotRelabelOldPair()
    {
        var bars = Candles(121);
        CandleData[] Daily(int count) => bars.Take(count).Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var messenger = new StrongReferenceMessenger();
        var dispatcher = new IndicatorCompletionDispatcher();
        var data = new MutableMarket(Daily(120));
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), new TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), dispatcher, null,
            new AnalysisPipelineService(), null, null, null, messenger: messenger);
        chart.EnableExtendedLookbackForIndicators = false;
        chart.Indicators.Clear();
        using var dw = new DataWindowViewModel(chart, messenger, dispatcher);
        await chart.LoadDataAsync();
        var h = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.HilbertTransform);
        h.Id = "h"; h.IsEnabled = true; h.PriceSource = PriceType.Typical; h.UpdateDisplayName();
        chart.Indicators.Add(h);
        var old = await dispatcher.Next();
        h.PriceSource = PriceType.Close;
        var current = await dispatcher.Next();
        old();
        Assert.Empty(Rows(dw));
        current();
        Assert.Equal(4, Rows(dw).Length);
        var original = chart.IndicatorResults![h.Id];
        var originalPair = Assert.IsType<HilbertPolarSnapshot>(original.CustomData);
        Assert.Equal(119, originalPair.FinalIndex);

        // A math-cache reuse is not a fresh calculation proof, even when its dictionary is retained.
        typeof(ChartViewModel).GetMethod("CalculateIndicatorsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(chart, null);
        var reuse = await dispatcher.Next();
        Assert.Empty(Rows(dw));
        reuse();
        Assert.Same(original, chart.IndicatorResults![h.Id]);
        Assert.Empty(Rows(dw));

        h.PriceSource = PriceType.Median;
        var cancel = await dispatcher.Next();
        chart.CancelIndicatorCalculationCommand.Execute(null);
        cancel();
        Assert.Empty(Rows(dw));
        h.PriceSource = PriceType.Open;
        (await dispatcher.Next())();
        Assert.Equal(4, Rows(dw).Length);

        data.Rows = Daily(121);
        await chart.LoadDataAsync();
        var fresh = await dispatcher.Next();
        Assert.Equal(121, chart.Candles.Count);
        Assert.Empty(Rows(dw));
        fresh();
        Assert.Equal(4, Rows(dw).Length);
        Assert.Equal(120, Assert.IsType<HilbertPolarSnapshot>(chart.IndicatorResults![h.Id].CustomData).FinalIndex);
        Assert.Equal(119, originalPair.FinalIndex);
        h.IsEnabled = false;
        Assert.Empty(Rows(dw));
        (await dispatcher.Next())();
        Assert.Empty(Rows(dw));
        chart.Candles = Array.Empty<CoreCandleData>();
        Assert.Empty(Rows(dw));
    }

    private sealed class SsaCompletionDispatcher : IDispatcherService
    {
        private readonly Channel<Action> _pending = Channel.CreateUnbounded<Action>();
        private readonly SynchronousDispatcherService _sync = new();
        public void Post(Action action)
        {
            if (action.Method.Name.Contains("StartAcceptedSsaRecalculation", StringComparison.Ordinal)
                || action.Method.Name.Contains("StartAcceptedDeferredBatch", StringComparison.Ordinal))
                _pending.Writer.TryWrite(() => _sync.Post(action));
            else _sync.Post(action);
        }
        public void Post<T>(Action<T> action, T state) => _sync.Post(action, state);
        public Task PostAsync(Func<Task> action) => _sync.PostAsync(action);
        public Task PostAsync<T>(Func<T, Task> action, T state) => _sync.PostAsync(action, state);
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        internal Task<Action> Next() => _pending.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    }


    [Fact]
    public void ActualChartSchedulersRejectBeforeRequestClosureOrSnapshots()
    {
        var bars = Candles(2600);
        var data = new FixedMarket(bars.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray());
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), new TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), new SynchronousDispatcherService(), null,
            new AnalysisPipelineService(), null, null, null, messenger: new StrongReferenceMessenger());
        chart.Indicators.Clear();
        chart.Candles = bars;
        using var projection = new SsaProjectionObject { EmbeddingDimension = 129 };
        projection.Points.Add(new ChartPoint(bars[0].Timestamp, bars[0].Close));
        projection.Points.Add(new ChartPoint(bars[19].Timestamp, bars[19].Close));
        Assert.True(chart.ObjectManager.AddObject(projection));
        projection.Recalculate(bars);
        var priorPath = projection.ProjectedPath;
        Assert.NotEmpty(priorPath);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var single = typeof(ChartViewModel).GetMethod("ScheduleSingleObjectRecalculation", flags)!
            .CreateDelegate<Action<IChartObject, IReadOnlyList<CoreCandleData>, TimeSpan>>(chart);
        var batch = typeof(ChartViewModel).GetMethod("ScheduleDeferredRecalculations", flags)!
            .CreateDelegate<Action<IReadOnlyList<IChartObject>, IReadOnlyList<CoreCandleData>, IReadOnlyDictionary<string, IIndicatorResult>?, IReadOnlyList<CoreIndicatorSettings>?, string>>(chart);
        var gen = typeof(ChartViewModel).GetField("_deferredRecalcGeneration", flags)!;
        var objects = new IChartObject[] { projection };
        Assert.Equal(20, projection.SampleCount);
        long generation = (long)gen.GetValue(chart)!;
        Action redraw = () => chart.RequestRender(RenderReason.DataChanged);
        Action rejectSingle = () => single(projection, bars, TimeSpan.FromDays(1));
        Action rejectBatch = () => batch(objects, bars, null, chart.Indicators, chart.Symbol);
        static long Measure(Action operation)
        {
            for (int j = 0; j < 20; j++) operation();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int j = 0; j < 100; j++) operation();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        foreach (var (n, l) in new[] { (2501,2), (20,257) })
        {
            projection.EmbeddingDimension = l;
            projection.Points[1] = new ChartPoint(bars[n-1].Timestamp, bars[n-1].Close);
            long baseline = Measure(redraw);
            long s = Measure(rejectSingle);
            long b = Measure(rejectBatch);
            output.WriteLine($"N={n} L={l} 100 reject baseline={baseline} single={s} batch={b} deltas={s-baseline},{b-baseline}");
            Assert.Equal(baseline, s);
            Assert.Equal(baseline, b);
            Assert.Equal(generation, (long)gen.GetValue(chart)!);
            Assert.Same(priorPath, projection.ProjectedPath);
            Assert.False(projection.IsBoundedResultCurrent);
            Assert.Empty(projection.GetCalculatedValues(default));
            Assert.Equal(l, projection.EmbeddingDimension);
        }
    }

    [Fact]
    public async Task ChartBatchAndSingleDeferredCommitsCannotOverwriteNewerSynchronousRequests()
    {
        var bars = Candles(80);
        var data = new FixedMarket(bars.Select(x => new CandleData(x.Timestamp, x.Open, x.High, x.Low, x.Close, x.Volume)).ToArray());
        var dispatcher = new SsaCompletionDispatcher();
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), new TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), dispatcher, null,
            new AnalysisPipelineService(), null, null, null, messenger: new StrongReferenceMessenger());
        chart.Indicators.Clear(); chart.Candles = bars;
        using var projection = new SsaProjectionObject { EmbeddingDimension = 2 };
        projection.Points.Add(new ChartPoint(bars[0].Timestamp, bars[0].Close));
        projection.Points.Add(new ChartPoint(bars[^1].Timestamp, bars[^1].Close));
        Assert.True(chart.ObjectManager.AddObject(projection));
        chart.OnDrawingFinished(projection);
        Assert.True(projection.IsBoundedResultCurrent);
        Assert.Equal(2, projection.EffectiveEmbeddingDimension);
        foreach (bool batch in new[] { false, true })
        {
            void Start()
            {
                if (batch) chart.ScheduleDeferredRecalculations(new[] { projection }, chart.Candles, null, chart.Indicators, chart.Symbol);
                else chart.OnDrawingFinished(projection);
            }
            var previous = projection.ProjectedPath;
            projection.EmbeddingDimension = 20;
            Start();
            var stale = await dispatcher.Next();
            Assert.Same(previous, projection.ProjectedPath);
            Assert.False(projection.IsBoundedResultCurrent);
            projection.EmbeddingDimension = 2;
            Start();
            Assert.True(projection.IsBoundedResultCurrent);
            var current = projection.ProjectedPath;
            Assert.NotSame(previous, current);
            stale();
            Assert.Same(current, projection.ProjectedPath);
            Assert.Equal(2, projection.EffectiveEmbeddingDimension);

            projection.EmbeddingDimension = 20;
            Start();
            var older = await dispatcher.Next();
            projection.EmbeddingDimension = 21;
            Start();
            var newer = await dispatcher.Next();
            older();
            Assert.Same(current, projection.ProjectedPath);
            Assert.False(projection.IsBoundedResultCurrent);
            newer();
            Assert.True(projection.IsBoundedResultCurrent);
            Assert.Equal(21, projection.EffectiveEmbeddingDimension);
            var published = projection.ProjectedPath;

            projection.EmbeddingDimension = 20;
            Start();
            var wrongSettings = await dispatcher.Next();
            projection.EmbeddingDimension = 22;
            wrongSettings();
            Assert.Same(published, projection.ProjectedPath);
            Assert.False(projection.IsBoundedResultCurrent);

            projection.EmbeddingDimension = 20;
            Start();
            var moved = await dispatcher.Next();
            var end = projection.Points[1];
            projection.Points[1] = new ChartPoint(bars[60].Timestamp, bars[60].Close);
            moved();
            Assert.Same(published, projection.ProjectedPath);
            Assert.False(projection.IsBoundedResultCurrent);
            projection.Points[1] = end;

            Start();
            var cancelled = await dispatcher.Next();
            var cts = (CancellationTokenSource)typeof(ChartViewModel).GetField("_deferredRecalcCts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(chart)!;
            cts.Cancel();
            cancelled();
            Assert.Same(published, projection.ProjectedPath);
            Assert.False(projection.IsBoundedResultCurrent);

            Start();
            var replaced = await dispatcher.Next();
            chart.Candles = chart.Candles.ToArray();
            replaced();
            Assert.Same(published, projection.ProjectedPath);
            Assert.False(projection.IsBoundedResultCurrent);
        }

        projection.EmbeddingDimension = 20;
        chart.OnDrawingFinished(projection);
        var removed = await dispatcher.Next();
        var oldPath = projection.ProjectedPath;
        Assert.True(chart.ObjectManager.RemoveObject(projection.Id));
        removed();
        Assert.Same(oldPath, projection.ProjectedPath);
        Assert.False(projection.IsBoundedResultCurrent);
    }
}

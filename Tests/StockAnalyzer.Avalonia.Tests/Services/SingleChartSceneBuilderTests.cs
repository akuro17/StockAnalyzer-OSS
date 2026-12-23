using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Moq;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Export;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using Route = StockAnalyzer.Avalonia.ViewModels.Dialogs.ExportChartImageDialogViewModel.SingleRoute;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Strategies;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public class SingleChartSceneBuilderTests(Xunit.Abstractions.ITestOutputHelper output)
{
    internal static SingleChartExportSource Create(ChartViewModel owner, ResourceBudgetCoordinator budget)
    {
        var start = new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var raw = Enumerable.Range(0, 120).Select(i =>
        {
            decimal p = 1000m + i + (i % 20 < 10 ? i % 10 : 10 - i % 10) * 10m;
            return new CoreCandleData(start.AddDays(i), p, p + 9, p - 3, p + 5, 10000 + i * 5);
        }).ToArray();
        owner.Candles = raw;
        var gateway = new Mock<IReadOnlyStockAnalyzerGateway> { CallBase = true };
        gateway.Setup(g => g.GetCandlesAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(raw.Select(c =>
                new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray());
        gateway.Setup(g => g.GetCandlesUpToAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<DateOnly>(),
            It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((string _, TimeFrame _, DateOnly end,
                int count, CancellationToken _) => raw.Where(c => DateOnly.FromDateTime(c.Timestamp) <= end)
                    .TakeLast(count).Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray());
        var factory = new ChartStrategyFactory(new IChartStrategy[] { new KagiChartStrategy(),
            new RenkoChartStrategy(), new PointAndFigureChartStrategy() });
        var builder = new SingleChartSceneBuilder(factory, new AnalysisPipelineService(), budget,
            gateway.Object, new MockDataService());
        var snapshot = new ChartDataSnapshot(candles: raw, startIndex: 20, count: 90,
            visibleCandleCount: 90, chartType: owner.ChartType);
        return new(owner, snapshot, ChartLayoutService.CreateLayout(new Rect(0, 0, 640, 480), owner.ChartType), builder);
    }

    public static TheoryData<ChartType> Types => new(Enum.GetValues<ChartType>());

    [Fact]
    public void EverySingleSelectionHasExactlyOneRouteInEveryFormat()
    {
        static bool Raw(ChartType t) => t is ChartType.Candlestick or ChartType.Area or ChartType.Dot
            or ChartType.Line or ChartType.OHLCBar;
        int cases = 0;
        var options = ExportChartTypeOption.Create(ChartViewModel.ChartTypeOptions, includeDefault: true);
        foreach (var source in Enum.GetValues<ChartType>())
        foreach (var option in options)
        foreach (var format in Enum.GetValues<ImageExportFormat>())
        {
            var expected = option.Value is not ChartType target || source == target ? Route.Original :
                Raw(source) && Raw(target) ? Route.RawStyle : Route.Convert;
            Assert.Equal(expected, ExportChartImageDialogViewModel.SelectRoute(source, option, format, Raw(source)));
            cases++;
        }
        Assert.Equal(546, cases);
        Assert.Equal(Route.Invalid, ExportChartImageDialogViewModel.SelectRoute(ChartType.Area, null, ImageExportFormat.Png, false));
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task NativeProfileRendersAllFormatsWithoutFutureBars(ChartType type)
    {
        using var owner = new ChartViewModel();
        owner.ComparisonTargets.Add("MSFT");
        using var budget = new ResourceBudgetCoordinator();
        var source = Create(owner, budget);
        using var scene = await source.Builder.PrepareAsync(source, type, default);
        var chart = scene.Chart;
        Assert.Equal(type, chart.Type);
        Assert.Equal(type, chart.Config.ChartType);
        Assert.Equal(type, chart.Snapshot.ChartType);
        Assert.Equal(type, chart.Transform.Metadata.BaseChartType);
        Assert.Equal(source.Raw[20].Timestamp, scene.Start);
        Assert.Equal(source.Raw[109].Timestamp, scene.End);
        Assert.All(chart.Snapshot.Candles, c => Assert.True(c.Timestamp <= scene.End));
        if (type == ChartType.HeikinAshi) Assert.NotEqual(source.Raw[20].Open, chart.Snapshot.Candles[0].Open);
        if (type == ChartType.ReverseWatch) Assert.NotEmpty(scene.Reverse!.Points);
        if (type == ChartType.RelativePerformance) Assert.NotEmpty(chart.Snapshot.ComparisonSeries!);
        foreach (var format in Enum.GetValues<ImageExportFormat>())
        {
            var renderer = chart.CreateRenderer();
            using var lease = renderer as IDisposable;
            var bytes = await new ChartImageExportService().RenderChartImageAsync(chart.Snapshot,
                chart.Layout, chart.Transform, new ChartImageExportOptions { Format = format },
                new ThemeManager(), scene.Drawings.Manager, renderer, chart.Config, type, new RulerRenderer(),
                new ChartImageMetadata());
            using var codec = SKCodec.Create(new System.IO.MemoryStream(bytes));
            Assert.NotNull(codec);
            Assert.Equal(format.ToString(), codec.EncodedFormat.ToString(), ignoreCase: true);
        }
        Assert.Equal(ChartType.Candlestick, owner.ChartType);
    }

    [Theory]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.ThreeLineBreak)]
    [InlineData(ChartType.ReverseWatch)]
    public async Task NativeSpecialChartCanRecoverSourceInterval(ChartType type)
    {
        using var owner = new ChartViewModel();
        using var budget = new ResourceBudgetCoordinator();
        var source = Create(owner, budget);
        using var scene = await source.Builder.PrepareAsync(source, type, default);
        var raw = source.Raw.Take(110).ToArray();
        var target = scene.Chart.Snapshot;
        var generation = new TypedChartExportGeneration(new(type, StockAnalyzer.Core.Rendering.ChartRenderAxisKind.Index,
            LineCount: owner.ThreeLineBreakLineCount, MinimumMove: owner.ThreeLineBreakMinMove,
            Tolerance: StockAnalyzer.Core.ChartConstants.ThreeLineBreakTrendThreshold), raw)
        {
            Adapter = type == ChartType.Renko
                ? (StockAnalyzer.ZeroAllocation.ChartSegmentAdapter)new RenkoChartStrategy()
                    .Calculate(raw, ChartParameterBuilder.Build(type, owner)).Adapter : null
        };
        var snapshot = new ChartDataSnapshot(candles: target.AllCandles!, chartType: type,
            startIndex: target.StartIndex, count: target.Candles.Count, kagiColumnMap: target.KagiColumnMap,
            elementDates: target.ElementDates, typedExportGeneration: generation);
        var viewport = new ExportViewport(snapshot, owner.DataRevision, 0, int.MaxValue, default);
        var (start, end) = SingleChartExportSource.ResolveRange(snapshot, raw, viewport, scene.Reverse, default);
        Assert.InRange(start, 0, raw.Length - 1);
        Assert.InRange(end, start, raw.Length - 1);
        if (type == ChartType.ReverseWatch)
        {
            Assert.Equal(scene.Reverse!.Points[0].Date.Date, raw[start].Timestamp.Date);
            Assert.Equal(scene.Reverse.Points[^1].Date.Date, raw[end].Timestamp.Date);
        }
        else
        {
            Assert.True(raw[start].Timestamp <= snapshot.Candles[0].Timestamp);
            Assert.True(raw[end].Timestamp >= snapshot.Candles[^1].Timestamp);
        }
    }

    [Fact]
    public async Task CancelledOrUnfundedConversionReleasesTheSource()
    {
        using var owner = new ChartViewModel();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        var source = Create(owner, budget);
        await Assert.ThrowsAsync<ExportConversionException>(() => source.Builder.PrepareAsync(source, ChartType.Renko, default));
        Assert.True(source.IsCurrent);
        using var funded = new ResourceBudgetCoordinator();
        var next = Create(owner, funded);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.Builder.PrepareAsync(next,
            ChartType.HeikinAshi, new CancellationToken(true)));
        Assert.True(next.IsCurrent);
        Assert.Equal(0, funded.CurrentReservedBytes);
    }

    [Fact]
    public async Task ConvertedDrawingIsIndependentAndIndicatorPolicyIsApplied()
    {
        using var owner = new ChartViewModel();
        var setting = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.SMA,
            new StockAnalyzer.Core.Models.Parameters.CoreSmaParameter { Period = 3 })!.GetDefaultSettings();
        setting.Id = "avg";
        setting.IsEnabled = true;
        setting.DisplayName = "Average";
        owner.Indicators.Add(setting);
        var line = new TrendLineObject(new(new DateTime(2025, 2, 1), 1050m), new(new DateTime(2025, 3, 1), 1120m));
        owner.ObjectManager.AddObject(line);
        using var budget = new ResourceBudgetCoordinator();
        var source = Create(owner, budget);
        using var scene = await source.Builder.PrepareAsync(source, ChartType.HeikinAshi, default);
        var clone = Assert.Single(scene.Drawings.Manager.Objects);
        Assert.NotSame(line, clone);
        Assert.Equal(line.Points, clone.Points);
        Assert.True(scene.Chart.Snapshot.IndicatorResults!["avg"].IsSuccessful);
        using var blocks = await source.Builder.PrepareAsync(source, ChartType.Renko, default);
        Assert.Empty(blocks.Chart.Snapshot.IndicatorSettings);
        Assert.Contains("Average", blocks.Notice);
        Assert.Same(line, Assert.Single(owner.ObjectManager.Objects));
    }

    [Fact]
    public async Task LinkedVectorControlsAreCopiedAndIncompatibleUnitsOmitTheWholeGroup()
    {
        using var owner = new ChartViewModel();
        using var budget = new ResourceBudgetCoordinator();
        owner.ComparisonTargets.Add("MSFT");
        var time = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var path = new VectorPathObject(VectorPathCoordinateDomain.DataTimePrice, new[]
        {
            VectorPathCommand.MoveTo(VectorPathPoint.Data(time, 1060m)),
            VectorPathCommand.QuadTo(VectorPathPoint.Data(time.AddDays(2), 1070m),
                VectorPathPoint.Data(time.AddDays(4), 1080m))
        }) { CustomName = "Path" };
        var line = new TrendLineObject(new(time, 1040m), new(time.AddDays(4), 1090m)) { CustomName = "Line" };
        owner.ObjectManager.AddObject(line);
        owner.ObjectManager.AddObject(path);
        owner.ObjectManager.LinkObjects(line.Id, new[] { path.Id });
        var source = Create(owner, budget);
        using var scene = await source.Builder.PrepareAsync(source, ChartType.HeikinAshi, default);
        var manager = scene.Drawings.Manager;
        var projected = Assert.Single(manager.Objects.OfType<VectorPathObject>());
        Assert.NotSame(path.Commands, projected.Commands);
        Assert.Equal(path.Commands[1].Control1, projected.Commands[1].Control1);
        Assert.True(manager.TryGetLinkedMembers(projected.Id, out _));
        using var comparison = await source.Builder.PrepareAsync(source, ChartType.RelativePerformance, default);
        Assert.Empty(comparison.Drawings.Manager.Objects);
        Assert.Contains("Line", comparison.Notice);
        Assert.Contains("Path", comparison.Notice);
        Assert.Equal(2, owner.ObjectManager.Objects.Count);
    }

    [Theory]
    [InlineData(ChartType.ReverseWatch)]
    [InlineData(ChartType.ThreeLineBreak)]
    public async Task ConvertedSceneReportsTimeDomainGroupsOnNonTimeAxes(ChartType target)
    {
        using var owner = new ChartViewModel { ReverseWatchPeriod = 3 };
        using var budget = new ResourceBudgetCoordinator();
        var input = Create(owner, budget);
        // Choose two different, individually representable anchors from a real converted series.
        using var axes = await input.Builder.PrepareAsync(input, target, default);
        var anchors = input.Raw.Where(c => c.Timestamp >= axes.Start && c.Timestamp <= axes.End)
            .Select(c => (Market: c.Timestamp, Slot: ExportDrawingProjection.Map(input, axes.Chart, axes.Reverse, c.Timestamp)))
            .Where(a => a.Slot.HasValue).DistinctBy(a => a.Slot).Take(2).ToArray();
        Assert.Equal(2, anchors.Length);
        if (target == ChartType.ReverseWatch)
            foreach (var a in anchors)
                Assert.Equal((decimal)a.Slot!.Value.Ticks, Assert.Single(axes.Reverse!.Points,
                    p => p.Date.Date == a.Market.Date).VolumeAverage);
        else
            foreach (var a in anchors) Assert.InRange(a.Slot!.Value.Ticks, 0L, (long)input.Raw.Count);
        var data = new[] { DrawingStoredPoint.CreateUtc(anchors[0].Market, 1050m),
            DrawingStoredPoint.CreateUtc(anchors[1].Market, 1070m) };
        var normalized = new[] { DrawingStoredPoint.CreateViewportNormalized(.2m,.4m),
            DrawingStoredPoint.CreateViewportNormalized(.6m,.5m) };

        const GroupCoordinateDomain time = GroupCoordinateDomain.DataTimePriceLinear;
        const GroupCoordinateDomain overlay = GroupCoordinateDomain.NormalizedScreenOverlay;
        var names = new[] { "direct", "nested", "linked", "independent", "overlay", "hidden-object", "hidden-layer" };
        var ids = names.Select(_ => Guid.NewGuid()).ToArray();
        var records = names.Select((name, i) =>
        {
            var d = DrawingDeclaration.CaptureFreehand(i == 4 ? normalized : data, StockAnalyzer.Core.Drawing.StrokeSmoothingSettings.Default);
            var user = new DrawingObjectRecord(ids[i], "FreehandObject", PanelKey.Main, d.CoordinateKind,
                null, null, d);
            return i is 2 or 3 ? user : user with { StoredLineage = new(Guid.NewGuid(), 1, DateTime.UnixEpoch, ids[i]) };
        }).ToArray();
        AdoptedTransformedGroup Group(Guid id, GroupCoordinateDomain domain, params TransformedGroupChildRef[] children) =>
            new(new(id, "group", DrawingOwnerKind.User, domain, GroupTransform2D.Identity, children),
                new(Guid.NewGuid(), 1, DateTime.UnixEpoch, id));
        var childId = Guid.NewGuid();
        var groups = new[] {
            Group(Guid.NewGuid(), time, new(ids[0],false,time), new(childId,true,time)),
            Group(childId, time, new(ids[1],false,time), new(ids[5],false,time), new(ids[6],false,time)),
            Group(Guid.NewGuid(), overlay, new TransformedGroupChildRef(ids[4],false,overlay)) };
        var layers = new[] {
            new DrawingLayerRecord(Guid.NewGuid(), "data", PanelKey.Main, true, false, new[]{ids[0],ids[1],ids[2],ids[3],ids[5]}),
            new DrawingLayerRecord(Guid.NewGuid(), "screen", PanelKey.Main, true, false, new[]{ids[4]}, true),
            new DrawingLayerRecord(Guid.NewGuid(), "off", PanelKey.Main, false, false, new[]{ids[6]}) };
        var ctx = ChartDrawingContextType.Standard;
        var key = new DrawingDocumentKey(owner.Symbol, owner.SelectedTimeFrame);
        var state = new DrawingDocumentState(2, key, 7, new[] { new DrawingContextState(ctx.ToString(),
            layers, records, new[]{new DrawingLinkGroupRecord(ids[1],new[]{ids[2]})}, groups) });
        using var loaded = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(state)));
        var live = owner.ObjectManager;
        live.LoadSnapshot(loaded.Objects);
        loaded.DetachObjects();
        owner.LayerService.InitializeLayers(loaded.Layers[ctx]);
        live.LoadLinkGroups(ctx, loaded.LinkGroups[ctx], loaded.PersistentToRuntimeIds);
        for (int i = 0; i < names.Length; i++) live.Objects[i].CustomName = names[i];
        live.Objects[5].IsVisible = false;
        string SourceJson() => DrawingDocumentCodec.SerializeToJson(DrawingDocumentCodec.Capture(live, key,
            live.Revision, loaded.RuntimeToPersistentIds, layers: owner.LayerService.GetAllLayers()));
        var before = SourceJson();
        var source = new SingleChartExportSource(owner, input.Snapshot, input.Layout, input.Builder);
        using var compatible = await input.Builder.PrepareAsync(source, ChartType.HeikinAshi, default);
        Assert.Equal(names.Take(5), compatible.Drawings.Manager.Objects.Select(o => o.CustomName));
        Assert.Empty(compatible.Notice);
        using var converted = await input.Builder.PrepareAsync(source, target, default);
        var surviving = converted.Drawings.Manager.Objects;
        var independent = Assert.Single(surviving, o => o.CustomName == "independent");
        Assert.Equal(anchors.Select(a => a.Slot!.Value), independent.Points.Select(p => p.Time));
        var screen = Assert.Single(surviving, o => o.CustomName == "overlay");
        Assert.Equal(ids[4], TransformedGroupRegistry.Binding(screen)!.PersistentId);
        Assert.Equal(before, SourceJson());
        Assert.True(source.IsCurrent);
        var reasons = converted.Notice.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        output.WriteLine($"target={target} anchors={string.Join(";", anchors.Select(a => $"{a.Market:O}=>{a.Slot!.Value.Ticks}"))} " +
            $"source={string.Join(";", names.Zip(ids,(n,id)=>$"{n}:{id}"))} survivors={string.Join(",",surviving.Select(o=>o.CustomName))} " +
            $"notices={string.Join(";",reasons)} compatible={string.Join(",",compatible.Drawings.Manager.Objects.Select(o=>o.CustomName))} unchanged=true revision={live.Revision}");
        Assert.Equal(new[]{"independent","overlay"}, surviving.Select(o => o.CustomName));
        Assert.Equal(names.Take(3).Select(n => SingleChartSceneBuilder.Exclusion(n,"Drawing")), reasons);
    }

    [Fact]
    public void RangeRejectsEmptySingleAndDescendingButAcceptsSingleVisibleWithHistory()
    {
        using var owner = new ChartViewModel();
        using var budget = new ResourceBudgetCoordinator();
        var raw = Create(owner, budget).Raw;
        var one = new ChartDataSnapshot(candles: raw, startIndex: 1, count: 1);
        Assert.Equal((1, 1), SingleChartExportSource.ResolveRange(one, raw, default, null, default));
        foreach (var invalid in new[] { Array.Empty<CoreCandleData>(), new[] { raw[0] }, new[] { raw[1], raw[0] } })
        {
            var snapshot = new ChartDataSnapshot(candles: invalid, startIndex: 0, count: invalid.Length);
            Assert.Throws<ExportConversionException>(() => SingleChartExportSource.ResolveRange(
                snapshot, invalid, default, null, default));
        }
    }

    [Theory]
    [InlineData(ChartType.HeikinAshi)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.ThreeLineBreak)]
    [InlineData(ChartType.ReverseWatch)]
    public async Task FuturePriceShockDoesNotAlterVisibleImage(ChartType type)
    {
        using var owner = new ChartViewModel();
        using var budget = new ResourceBudgetCoordinator();
        var source = Create(owner, budget);
        async Task<byte[]> Preview(SingleChartExportSource input)
        {
            using var scene = await input.Builder.PrepareAsync(input, type, default);
            var chart = scene.Chart;
            var renderer = chart.CreateRenderer();
            using var disposable = renderer as IDisposable;
            return await new ChartImageExportService().RenderChartPreviewAsync(chart.Snapshot,
                chart.Layout, chart.Transform, new ChartImageExportOptions { IncludeVisualHeader = false },
                new ThemeManager(), scene.Drawings.Manager, renderer, chart.Config, type, new RulerRenderer(),
                new ChartImageMetadata(), 320);
        }
        var baseline = await Preview(source);
        Assert.NotEmpty(baseline);
        owner.Candles = source.Raw.Select((c, i) => i < 110 ? c : c with
            { High = 1000000m, Close = 999999m, Volume = 99999999 }).ToArray();
        var changed = new SingleChartExportSource(owner, source.Snapshot, source.Layout, source.Builder);
        Assert.False(source.IsCurrent);
        Assert.Equal(baseline, await Preview(changed));
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    [Fact]
    public async Task AmbiguousMissingOrStaleSourcesDoNotProduceAnotherType()
    {
        using var owner = new ChartViewModel();
        using var budget = new ResourceBudgetCoordinator();
        var source = Create(owner, budget);
        var duplicate = source.Raw.ToArray();
        duplicate[22] = duplicate[21];
        Assert.Throws<ExportConversionException>(() => SingleChartExportSource.ResolveRange(
            source.Snapshot, duplicate, default, null, default));
        await Assert.ThrowsAsync<ExportConversionException>(() => source.Builder.PrepareAsync(
            source, ChartType.RelativePerformance, default));
        owner.Candles = duplicate;
        await Assert.ThrowsAsync<ExportConversionException>(() => source.Builder.PrepareAsync(
            source, ChartType.HeikinAshi, default));
    }
}

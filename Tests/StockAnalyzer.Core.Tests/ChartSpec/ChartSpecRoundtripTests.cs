using System;
using System.Collections.Generic;
using System.Text.Json;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.ChartSpec;
using Xunit;

namespace StockAnalyzer.Core.Tests.ChartSpec;

public sealed class ChartSpecRoundtripTests
{
    private static IReadOnlyList<CandleData> CreateCandles(int count)
    {
        var list = new List<CandleData>(count);
        var start = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < count; i++)
        {
            decimal open = 100m + i * 0.5m;
            decimal close = open + (i % 2 == 0 ? 1.25m : -0.75m);
            decimal high = Math.Max(open, close) + 1.0m;
            decimal low = Math.Min(open, close) - 1.0m;
            list.Add(new CandleData
            {
                Timestamp = start.AddDays(i),
                Open = open,
                High = high,
                Low = low,
                Close = close,
                Volume = 1000 + i * 10,
            });
        }

        return list;
    }

    [Fact]
    public void WorkspaceRoundtrip_PreservesMeaningStableIdsAndDoesNotMutateGlobalSettings()
    {
        var globalSettings = new GlobalChartSettings
        {
            CandlestickBullishColor = "#11AA22",
            CandlestickBearishColor = "#CC2233",
        };
        var appearance = new ChartAppearanceSnapshot(
            globalSettings,
            StockAnalyzer.Core.Theme.AppThemeMode.Dark,
            StockAnalyzer.Core.Theme.ThemeColors.Dark,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());

        var sma = new CoreIndicatorSettings
        {
            Id = "sma-20",
            TypeEnum = IndicatorType.SMA,
            IsEnabled = true,
            IsOverlay = true,
            ParameterObject = new CoreSmaParameter { Period = 20 },
            Color = IndicatorColor.FromRgb(0x22, 0x88, 0xEE),
        };
        var workspace = new WorkspaceSettings
        {
            Name = "SwingSetup",
            SelectedTicker = "7203-T",
            SelectedTimeframe = "Daily",
            MaxCandleCount = 120,
            ChartType = "Candlestick",
            Indicators = new List<CoreIndicatorSettings> { sma },
        };

        ChartSpecProjectionResult<ChartSpecV1> toSpec = WorkspaceChartSpecAdapter.FromWorkspace(
            workspace,
            appearance,
            options: new ChartSpecWorkspaceProjectionOptions(Background: "#1E222D"));

        Assert.True(toSpec.IsSuccess);
        Assert.False(toSpec.IsLossy);
        ChartSpecV1 spec = toSpec.Value!;
        Assert.Equal(ChartSpecLimits.CurrentSchemaVersion, spec.SchemaVersion);
        Assert.Equal("7203-T", spec.Symbol);
        Assert.Equal(TimeFrame.D1, spec.TimeFrame);
        Assert.Equal(ChartType.Candlestick, spec.ChartType);
        Assert.Equal(ChartRangeKind.CausalWindow, spec.Range.Kind);
        Assert.Equal(120, spec.Range.CausalWindow!.BarCount);
        Assert.Single(spec.Indicators);
        Assert.Equal("sma-20", spec.Indicators[0].Id);
        Assert.Equal("20", spec.Indicators[0].Parameters["Period"]);
        Assert.NotNull(spec.Provenance?.StyleHash);

        // JSON serialization roundtrip
        JsonSerializerOptions jsonOpts = ChartSpecJsonOptions.Create();
        string json = JsonSerializer.Serialize(spec, jsonOpts);
        ChartSpecV1? deserialized = JsonSerializer.Deserialize<ChartSpecV1>(json, jsonOpts);
        Assert.NotNull(deserialized);
        Assert.Equal(spec.Symbol, deserialized!.Symbol);
        Assert.Equal(spec.Indicators[0].Id, deserialized.Indicators[0].Id);

        // Back to WorkspaceSettings (v2 preserved)
        ChartSpecProjectionResult<WorkspaceSettings> back = WorkspaceChartSpecAdapter.ToWorkspaceSettings(deserialized, workspace);
        Assert.True(back.IsSuccess);
        Assert.Equal(WorkspaceSettings.CurrentSchemaVersion, back.Value!.SchemaVersion);
        Assert.Equal("7203-T", back.Value.SelectedTicker);
        Assert.Equal("Daily", back.Value.SelectedTimeframe);
        Assert.Equal(120, back.Value.MaxCandleCount);
        Assert.Single(back.Value.Indicators);
        Assert.Equal("sma-20", back.Value.Indicators[0].Id);
        Assert.Equal(20, ((CoreSmaParameter)back.Value.Indicators[0].ParameterObject!).Period);

        // GlobalChartSettings untouched
        Assert.Equal("#11AA22", globalSettings.CandlestickBullishColor);
        Assert.Equal("#CC2233", globalSettings.CandlestickBearishColor);
    }

    [Fact]
    public void Validator_RejectsUnsupportedVersionUnsafeInputsAndConflictingRanges()
    {
        var baseSpec = new ChartSpecV1(
            SchemaVersion: 99,
            Symbol: "https://evil.example/payload",
            TimeFrame: TimeFrame.H1,
            ChartType: ChartType.Candlestick,
            PriceScale: PriceScaleType.Linear,
            Range: new ChartRangeSpec(
                ChartRangeKind.CausalWindow,
                CausalWindow: new CausalWindowSpec(null, 50),
                VisibleViewport: new VisibleViewportSpec(DateTime.UtcNow.AddDays(-5), DateTime.UtcNow)),
            Appearance: new ChartAppearanceSpec(PreferredFontFamily: "../../bad/font.ttf", WidthPx: 10, HeightPx: 5),
            Indicators: Array.Empty<ChartSpecIndicatorEntry>(),
            Drawings: Array.Empty<ChartSpecDrawingRef>());

        ChartSpecProjectionResult<ChartSpecV1> result = ChartSpecValidator.Validate(baseSpec);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.OmittedItems, i => i.ReasonCode == ChartSpecValidator.UnsupportedSchemaVersionCode);
        Assert.Contains(result.OmittedItems, i => i.ReasonCode == ChartSpecValidator.UnsafeInputCode);
        Assert.Contains(result.OmittedItems, i => i.ReasonCode == ChartSpecValidator.UnsupportedTimeFrameCode);
        Assert.Contains(result.OmittedItems, i => i.ReasonCode == ChartSpecValidator.InvalidRangeCode);
        Assert.Contains(result.OmittedItems, i => i.ReasonCode == ChartSpecValidator.InvalidAppearanceCode);
    }

    [Fact]
    public void ImageProjector_StrictRejectsUnsupportedDrawing_PreviewOmitReportsLossAndBuildsRenderRequest()
    {
        IReadOnlyList<CandleData> candles = CreateCandles(60);
        var supportedLine = new ChartSpecDrawingRef(
            Guid.NewGuid(),
            DrawingValueCatalog.HorizontalLineName,
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(candles[20].Timestamp, 110m) });
        var unsupportedFib = new ChartSpecDrawingRef(
            Guid.NewGuid(),
            "FibonacciRetracement",
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[]
            {
                DrawingStoredPoint.CreateUtc(candles[10].Timestamp, 105m),
                DrawingStoredPoint.CreateUtc(candles[40].Timestamp, 125m),
            });

        var spec = new ChartSpecV1(
            SchemaVersion: 1,
            Symbol: "MSFT",
            TimeFrame: TimeFrame.D1,
            ChartType: ChartType.Candlestick,
            PriceScale: PriceScaleType.Linear,
            Range: ChartRangeSpec.Causal(30),
            Appearance: new ChartAppearanceSpec(Background: "White", WidthPx: 640, HeightPx: 400, IncludeSavedDrawings: true),
            Indicators: new[]
            {
                new ChartSpecIndicatorEntry(
                    "sma-10",
                    IndicatorType.SMA,
                    IndicatorTimeframe.SameAsChart,
                    PriceType.Close,
                    IsEnabled: true,
                    SourceIndicatorId: null,
                    SourceOutputSeriesName: null,
                    DynamicPeriodIndicatorId: null,
                    DynamicPeriodOutputSeriesName: null,
                    OutputSeriesName: IndicatorResult.MainSeriesName,
                    Parameters: new Dictionary<string, string> { ["Period"] = "10" },
                    ColorsArgb: new[] { 0xFF00AAFFu }),
            },
            Drawings: new[] { supportedLine, unsupportedFib });

        ChartSpecProjectionResult<ChartSpecImageProjection> strict = ChartSpecImageProjector.Project(
            spec,
            candles,
            mode: ChartSpecProjectionMode.Strict);
        Assert.False(strict.IsSuccess);
        Assert.Contains(strict.OmittedItems, i => i.ReasonCode == ChartSpecImageProjector.UnsupportedDrawingKindReason);

        ChartSpecProjectionResult<ChartSpecImageProjection> preview = ChartSpecImageProjector.Project(
            spec,
            candles,
            mode: ChartSpecProjectionMode.PreviewOmit);
        Assert.True(preview.IsSuccess);
        Assert.True(preview.IsLossy);
        Assert.Single(preview.OmittedItems);
        Assert.Equal(30, preview.Value!.DrawnBarCount);
        Assert.Single(preview.Value.Request.Overlays!);
        Assert.Single(preview.Value.Request.Drawings!);
        Assert.Equal(AiChartDrawingKind.HorizontalLine, preview.Value.Request.Drawings![0].Kind);
        Assert.Equal(110m, preview.Value.Request.Drawings[0].Points[0].Price);
    }

    [Theory]
    [InlineData("path")] [InlineData("freehand")] [InlineData("text")]
    public void DeclarationProjection_RoundtripStrictImageAndNoImplicitWorkspaceDrawings(string key)
    {
        var pt=DrawingStoredPoint.CreateViewportNormalized(0.25m,0.75m);
        var typed=key switch {
            "path"=>DrawingDeclaration.CapturePath(new(){Commands=new[]{VectorPathCommand.MoveTo(VectorPathPoint.Viewport(.1,.2)),VectorPathCommand.LineTo(VectorPathPoint.Viewport(.8,.9))}}),
            "freehand"=>DrawingDeclaration.CaptureFreehand(new[]{pt,DrawingStoredPoint.CreateViewportNormalized(.5m,.25m)},StrokeSmoothingSettings.Default),
            _=>DrawingDeclaration.CaptureText(pt,"研究",new())
        };
        var record=new DrawingObjectRecord(Guid.NewGuid(),typed.TypeName+"Object",PanelKey.Main,typed.CoordinateKind,null,null,typed);
        var doc=new DrawingDocumentState(2,new("MSFT",TimeframeType.Daily),1,new[]{new DrawingContextState(DrawingContextNames.Standard,null,new[]{record})});
        var w=new WorkspaceSettings{Name="Typed",SelectedTicker="MSFT",SelectedTimeframe="Daily",MaxCandleCount=30,ChartType="Candlestick"};
        var snap=WorkspaceChartSpecAdapter.CreateDefaultAppearanceSnapshot();
        var opts=new ChartSpecWorkspaceProjectionOptions(WidthPx:400,HeightPx:240,IncludeSavedDrawings:true);
        var spec=WorkspaceChartSpecAdapter.FromWorkspace(w,snap,drawings:doc,options:opts).Value!;
        var ref1=Assert.Single(spec.Drawings);Assert.Equal(typed.Source.GetRawText(),ref1.Declaration!.Source.GetRawText());
        var j=JsonSerializer.Serialize(spec); var reread=JsonSerializer.Deserialize<ChartSpecV1>(j)!;
        var image=ChartSpecImageProjector.Project(reread,CreateCandles(30),snap);
        Assert.True(image.IsSuccess); var draw=Assert.Single(image.Value!.Request.Drawings!);
        Assert.Equal(AiChartDrawingKind.Declaration,draw.Kind);Assert.Equal(typed.Controls.Count,draw.Points.Count);
        var rendered=AiChartImageRenderer.Render(image.Value.Request);Assert.True(rendered.Png.Length>0);
        var strict=WorkspaceChartSpecAdapter.ToWorkspaceSettings(reread,w);Assert.False(strict.IsSuccess);
        Assert.Equal(WorkspaceChartSpecAdapter.DrawingsNotPersistedReason,Assert.Single(strict.OmittedItems).ReasonCode);
        var back=WorkspaceChartSpecAdapter.ToWorkspaceSettings(reread,w,ChartSpecProjectionMode.PreviewOmit);Assert.True(back.IsSuccess);
        Assert.DoesNotContain("declaration",JsonSerializer.Serialize(back.Value,StockAnalyzer.Core.Services.WorkspaceSerializationService.SharedJsonOptions),StringComparison.OrdinalIgnoreCase);
        Assert.Empty(WorkspaceChartSpecAdapter.FromWorkspace(w,snap,options:opts).Value!.Drawings);
        Assert.DoesNotContain("declaration",JsonSerializer.Serialize(ref1 with {Declaration=null}),StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImageProjector_SameSnapshotProducesDeterministicStyleHash()
    {
        IReadOnlyList<CandleData> candles = CreateCandles(40);
        ChartAppearanceSnapshot snapshot = WorkspaceChartSpecAdapter.CreateDefaultAppearanceSnapshot();
        var spec = new ChartSpecV1(
            SchemaVersion: 1,
            Symbol: "MSFT",
            TimeFrame: TimeFrame.D1,
            ChartType: ChartType.Candlestick,
            PriceScale: PriceScaleType.Linear,
            Range: ChartRangeSpec.Causal(40),
            Appearance: new ChartAppearanceSpec(Background: "#101820", WidthPx: 800, HeightPx: 500),
            Indicators: Array.Empty<ChartSpecIndicatorEntry>(),
            Drawings: Array.Empty<ChartSpecDrawingRef>());

        ChartSpecProjectionResult<ChartSpecImageProjection> p1 = ChartSpecImageProjector.Project(spec, candles, snapshot);
        ChartSpecProjectionResult<ChartSpecImageProjection> p2 = ChartSpecImageProjector.Project(spec, candles, snapshot);

        Assert.True(p1.IsSuccess);
        Assert.True(p2.IsSuccess);
        Assert.Equal(p1.Value!.StyleHash, p2.Value!.StyleHash);
        Assert.Equal(64, p1.Value.StyleHash.Length);
    }

    [Fact]
    public void ImageProjector_NonSameAsChartIndicatorTimeframe_FailsStrictAndOmitsInPreview()
    {
        IReadOnlyList<CandleData> candles = CreateCandles(40);
        var spec = new ChartSpecV1(
            SchemaVersion: 1,
            Symbol: "MSFT",
            TimeFrame: TimeFrame.D1,
            ChartType: ChartType.Candlestick,
            PriceScale: PriceScaleType.Linear,
            Range: ChartRangeSpec.Causal(40),
            Appearance: new ChartAppearanceSpec(),
            Indicators: new[]
            {
                new ChartSpecIndicatorEntry(
                    Id: "weekly-sma",
                    Type: IndicatorType.SMA,
                    Timeframe: IndicatorTimeframe.Weekly,
                    PriceSource: PriceType.Close,
                    IsEnabled: true,
                    SourceIndicatorId: null,
                    SourceOutputSeriesName: null,
                    DynamicPeriodIndicatorId: null,
                    DynamicPeriodOutputSeriesName: null,
                    OutputSeriesName: IndicatorResult.MainSeriesName,
                    Parameters: new Dictionary<string, string>(StringComparer.Ordinal) { ["Period"] = "5" },
                    ColorsArgb: new[] { 0xFF00AAFFu })
            },
            Drawings: Array.Empty<ChartSpecDrawingRef>());

        ChartSpecProjectionResult<ChartSpecImageProjection> strict = ChartSpecImageProjector.Project(
            spec, candles, mode: ChartSpecProjectionMode.Strict);
        Assert.False(strict.IsSuccess);
        Assert.Contains(strict.OmittedItems, i => i.ReasonCode == ChartSpecImageProjector.UnsupportedIndicatorTimeframeReason);

        ChartSpecProjectionResult<ChartSpecImageProjection> preview = ChartSpecImageProjector.Project(
            spec, candles, mode: ChartSpecProjectionMode.PreviewOmit);
        Assert.True(preview.IsSuccess);
        Assert.True(preview.IsLossy);
        Assert.Contains(preview.OmittedItems, i => i.ReasonCode == ChartSpecImageProjector.UnsupportedIndicatorTimeframeReason);
        Assert.Empty(preview.Value!.Request.Overlays!);
    }
}

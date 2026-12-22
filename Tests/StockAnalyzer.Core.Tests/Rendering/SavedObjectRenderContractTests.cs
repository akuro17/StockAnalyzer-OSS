#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using System.Text.Json;
using SkiaSharp;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class SavedObjectRenderContractTests(ITestOutputHelper output)
{
    private static readonly DateTime First = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime[] Times = Enumerable.Range(0, 21).Select(i => First.AddDays(i)).ToArray();
    private static readonly DrawingDocumentKey Owner = new("AAPL", TimeframeType.Daily);
    private static readonly PanelKey Main = PanelKey.Main;
    private static readonly AiChartPanelRect Panel = new(AiChartPanelKind.Price, 20, 180);
    private static readonly AiChartPlotTransform Transform = new(20, 20, 300, 160, 90m, 120m, 12);
    private static readonly IndicatorColor Red = IndicatorColor.FromRgb(255, 0, 0);
    private static readonly IndicatorColor Blue = IndicatorColor.FromRgb(0, 0, 255);

    [Fact]
    public void FiveKnownStoredTypesUseExistingGeometryAndKeepLayerAndObjectOrder()
    {
        var h = Obj(1,"HorizontalLineObject",Main,[Pt(5,106m)]);
        var v = Obj(2,"VerticalLineObject",Main,[Pt(5,110m)]);
        var t = Obj(3,"TrendLineObject",Main,[Pt(4,105m),Pt(8,110m)], new() { [DrawingStoredOptions.ExtendModeKey] = JsonSerializer.SerializeToElement(nameof(LineExtendMode.Both)) });
        var r = Obj(4,"RayObject",Main,[Pt(4,95m),Pt(8,105m)]);
        var c = Obj(5,"ParallelChannelObject",Main,[Pt(4,101m),Pt(8,105m),Pt(8,111m)]);
        var layer1 = Layer(31,Main,true,[v,h,t]);
        var layer2 = Layer(32,Main,true,[c,r]);
        var request = Request([h,v,t,r,c],[layer1,layer2]);
        var plan = SavedObjectRenderContract.Resolve(request);
        Assert.Equal(new[] { AiChartDrawingKind.VerticalLine,AiChartDrawingKind.HorizontalLine,AiChartDrawingKind.TrendLine,
            AiChartDrawingKind.ParallelChannel,AiChartDrawingKind.Ray }, plan.Select(item => item.Drawing!.Kind));
        Assert.Equal(LineExtendMode.Both, plan[2].Drawing!.Extend);

        using var canvas = Surface(out var bitmap);
        using var image = bitmap;
        var actual = AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,request,default);
        Assert.Equal(new[] {v.ObjectId,h.ObjectId,t.ObjectId,c.ObjectId,r.ObjectId},actual.DrawnIds);
        Assert.Equal(5,actual.InputCount);
        Assert.Empty(actual.Omissions);
        Assert.Equal(Transform.CenterXPx(3), Transform.CenterXPx(plan[0].Drawing!.Points[0].BarIndex));
        Assert.Equal(6d, plan[2].Drawing!.Points[1].BarIndex);
        var dll=typeof(AiChartSavedDrawingRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; pid={Environment.ProcessId}; Core MVID={dll.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(dll.Location)))}");
        output.WriteLine($"drawn={string.Join(",",actual.DrawnIds)}; exact mapped trend x bar={plan[2].Drawing!.Points[1].BarIndex}");
    }

    [Fact]
    public void OneReasonPerObjectIsDeterministicAndStrictRejectsBeforePaint()
    {
        var hiddenLayer = Obj(1,"ArrowObject",Main,[Pt(1,100m),Pt(2,100m)], Hidden());
        var sub = PanelKey.Indicator("rsi");
        var hiddenObj = Obj(2,"ArrowObject",sub,[Pt(4,100m),Pt(5,100m)], Hidden());
        var missingPanel = Obj(3,"ArrowObject",sub,[Pt(4,100m),Pt(5,100m)]);
        var unsupportedDomain = Obj(4,"ArrowObject",Main,[DrawingStoredPoint.CreateIndex(1,100m),DrawingStoredPoint.CreateIndex(2,100m)]);
        var unsupportedType = Obj(5,"ArrowObject",Main,[Pt(4,100m),Pt(5,100m)]);
        var outside = Obj(6,"HorizontalLineObject",Main,[Pt(5,200m)]);
        var ray = Obj(7,"RayObject",Main,[Pt(-240,110m),Pt(-239,110m)]);
        var request = Request([outside,unsupportedType,ray,missingPanel,hiddenLayer,hiddenObj,unsupportedDomain],[
            Layer(31,Main,false,[hiddenLayer]),Layer(32,sub,true,[hiddenObj,missingPanel]),
            Layer(33,Main,true,[unsupportedDomain,unsupportedType,outside,ray])]);
        var allReasons = Enum.GetValues<SavedObjectOmissionReason>();

        using var canvas = Surface(out var bitmap);
        using var image = bitmap;
        var relaxed = AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,request,default);
        Assert.Equal(allReasons, relaxed.Omissions.Select(o=>o.Reason));
        Assert.Equal(new[] { Id(1),Id(2),Id(3),Id(4),Id(5),Id(6) }, relaxed.Omissions.Select(o=>o.ObjectId));
        Assert.All(relaxed.CountsByReason, item => Assert.Equal(1,item.Value));
        Assert.Equal(new[] { ray.ObjectId },relaxed.DrawnIds);
        Assert.Equal(relaxed.InputCount, relaxed.DrawnIds.Count + relaxed.Omissions.Count);
        int y = (int)Math.Round(Transform.YPx(110m));
        Assert.Contains(new[] { y-1,y,y+1 }, row=>image.GetPixel(140,row)==RedPixel);

        using var strictCanvas = Surface(out var strictBitmap);
        using var strictImage = strictBitmap;
        var strict = Assert.Throws<SavedObjectParityException>(() => AiChartSavedDrawingRenderer.DrawSavedStyles(
            strictCanvas,Panel,Transform,request with { Strict = true },default));
        Assert.Equal(relaxed.Omissions, strict.Report.Omissions);
        Assert.Equal(relaxed.EligibleIds, strict.Report.EligibleIds);
        Assert.Empty(strict.Report.DrawnIds);
        Assert.All(strictImage.Pixels, pixel => Assert.Equal(SKColors.White,pixel));
        output.WriteLine($"eligible ray with both anchors left of viewport; draw=1 omit=6; reasons={string.Join(",",allReasons)}; strict canvas unchanged");
    }

    [Fact]
    public void ExistingFixedStyleAndResolvedSavedWidthColorAndPatternAreDistinct()
    {
        var h = Obj(1,"HorizontalLineObject",Main,[Pt(5,105m)]);
        var req = Request([h],[Layer(31,Main,true,[h])]);
        var prepared = Assert.Single(SavedObjectRenderContract.Resolve(req));
        var style = new SavedObjectStrokeStyle(Blue,7f,AiChartLineStyle.Dash);
        var saved = req with { Styles = new Dictionary<Guid,SavedObjectStrokeStyle>{{h.ObjectId,style}} };

        using var legacyCanvas = Surface(out var legacyBitmap);
        using var legacyImage = legacyBitmap;
        var legacy = AiChartSavedDrawingRenderer.Draw(legacyCanvas,Panel,Transform,[prepared.Drawing!],SKColors.Black,default);
        Assert.True(Assert.Single(legacy).IsVisible);
        using var rawCanvas = Surface(out var rawBitmap);
        using var rawImage = rawBitmap;
        var raw = new AiChartDrawing(AiChartDrawingKind.HorizontalLine,[new AiChartDrawingPoint(3d,105m)]);
        Assert.True(Assert.Single(AiChartSavedDrawingRenderer.Draw(rawCanvas,Panel,Transform,[raw],SKColors.Black,default)).IsVisible);
        Assert.Equal(rawImage.Pixels,legacyImage.Pixels);

        using var savedCanvas = Surface(out var savedBitmap);
        using var styledImage = savedBitmap;
        var report = AiChartSavedDrawingRenderer.DrawSavedStyles(savedCanvas,Panel,Transform,saved,default);
        Assert.Equal(new[]{h.ObjectId},report.DrawnIds);
        int y = (int)Transform.YPx(105m);
        int width = Transform.PlotWidthPx;
        int blue = Enumerable.Range(Transform.PlotLeftPx,width).Count(x=>styledImage.GetPixel(x,y)==new SKColor(0,0,255));
        Assert.InRange(blue,1,width-1);
        Assert.Contains(Enumerable.Range(Transform.PlotLeftPx,width), x=> styledImage.GetPixel(x,y+2)==new SKColor(0,0,255));
        Assert.DoesNotContain(Enumerable.Range(Transform.PlotLeftPx,width), x=> legacyImage.GetPixel(x,y+2)==SKColors.Black);
        output.WriteLine($"legacy fixed-style numeric mapping and {rawImage.Pixels.Length} pixels equal; saved Dash blue center pixels={blue}/{width}; width evidence y+2");
    }

    [Fact]
    public void InvalidOwnerStructureAndBudgetFailBeforeOmissionOrPaint()
    {
        var h = Obj(1,"HorizontalLineObject",Main,[Pt(5,105m)]);
        var bad = Obj(2,"HorizontalLineObject",Main,[default]);
        var layer = Layer(31,Main,false,[h,bad]);
        var malformed = Request([h,bad],[layer]);
        using var canvas = Surface(out var bitmap);
        using var image = bitmap;
        Assert.Throws<ArgumentException>(()=>AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,malformed,default));
        var validHidden = Request([h],[Layer(31,Main,false,[h])]);
        Assert.Throws<ArgumentException>(()=>AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,
            validHidden with { Owner = new DrawingDocumentKey("MSFT", TimeframeType.Daily) },default));
        Assert.Throws<ArgumentException>(()=>AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,
            validHidden with { Styles = new Dictionary<Guid,SavedObjectStrokeStyle>{{h.ObjectId,new(Red,float.NaN,AiChartLineStyle.Solid)}} },default));
        var duplicated = new DrawingLayerRecord(Id(34),"dup",Main,true,false,[h.ObjectId,h.ObjectId]);
        Assert.Throws<ArgumentException>(()=>AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,Request([h],[duplicated]),default));
        var h2 = Obj(2,"HorizontalLineObject",Main,[Pt(4,105m)]);
        Assert.Throws<ArgumentException>(()=>AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,
            Request([h,h2],[Layer(31,Main,false,[h,h2])]) with { MaxObjects = 1 },default));
        using var cancelled = new System.Threading.CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(()=>AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,validHidden,cancelled.Token));
        Assert.All(image.Pixels,pixel=>Assert.Equal(SKColors.White,pixel));
    }

    [Fact]
    public void HiddenObjectsCannotBypassBarIndexAndSavedEnumValidation()
    {
        var far = Obj(1,"HorizontalLineObject",Main,[Pt(1_000_000,105m)]);
        var badExtend = Obj(3,"TrendLineObject",Main,[Pt(4,105m),Pt(5,106m)],
            new() { [DrawingStoredOptions.ExtendModeKey] = JsonSerializer.SerializeToElement("999") });
        var badChannel = Obj(4,"ParallelChannelObject",Main,[Pt(4,105m),Pt(5,106m),Pt(6,107m)],
            new() { [DrawingStoredOptions.ChannelModeKey] = JsonSerializer.SerializeToElement("999") });

        using var canvas = Surface(out var bitmap);
        using var image = bitmap;
        foreach (var item in new[] { far,badExtend,badChannel })
        {
            var request = Request([item],[Layer(31,Main,false,[item])]);
            var error = Assert.Throws<ArgumentException>(() =>
                AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,request,default));
            Assert.Contains(item.ObjectId == far.ObjectId
                ? "bar-index domain" : "undefined extend or channel mode", error.Message);
        }
        Assert.All(image.Pixels,pixel=>Assert.Equal(SKColors.White,pixel));
        output.WriteLine("Hidden UTC out of range and undefined stored trend/channel enum: all fail structurally before omissions and paint.");
    }

    [Fact]
    public void ValidLargeStoredLogicalIndexIsOmittedWithoutImageProjection()
    {
        var logical = Obj(1,"HorizontalLineObject",Main,[DrawingStoredPoint.CreateIndex(1_000_001m,105m)]);
        using var canvas = Surface(out var bitmap);
        using var image = bitmap;
        var visible = Request([logical],[Layer(31,Main,true,[logical])]);
        var actual = AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,visible,default);
        Assert.Equal(new SavedObjectOmission(logical.ObjectId,logical.TypeName,SavedObjectOmissionReason.UnsupportedCoordinateDomain),
            Assert.Single(actual.Omissions));
        Assert.Equal(1,actual.InputCount);
        Assert.Empty(actual.DrawnIds);

        var invisible = Request([logical],[Layer(31,Main,false,[logical])]);
        var hidden = AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,invisible,default);
        Assert.Equal(SavedObjectOmissionReason.HiddenLayer,Assert.Single(hidden.Omissions).Reason);
        Assert.All(image.Pixels,pixel=>Assert.Equal(SKColors.White,pixel));
        output.WriteLine("Stored LogicalIndex=1000001; visible UnsupportedCoordinateDomain (one ID), hidden HiddenLayer (one ID), never projected.");
    }

    [Fact]
    public void RawGuiValuesDoNotSilentlyDefaultThroughTheSavedJsonReader()
    {
        var rawVisibility = Obj(1,"HorizontalLineObject",Main,[Pt(4,105m)],
            new() { [DrawingStoredOptions.IsVisibleKey] = false });
        var rawExtend = Obj(2,"TrendLineObject",Main,[Pt(4,105m),Pt(5,106m)],
            new() { [DrawingStoredOptions.ExtendModeKey] = LineExtendMode.Both });
        var rawChannel = Obj(3,"ParallelChannelObject",Main,[Pt(4,105m),Pt(5,106m),Pt(6,107m)],
            new() { [DrawingStoredOptions.ChannelModeKey] = ChannelMode.Parallel });

        using var canvas = Surface(out var bitmap);
        using var image = bitmap;
        var undefinedName = Obj(4,"TrendLineObject",Main,[Pt(4,105m),Pt(5,106m)],
            new() { [DrawingStoredOptions.ExtendModeKey] = JsonSerializer.SerializeToElement("UndefinedMode") });
        foreach (var obj in new[] { rawVisibility,rawExtend,rawChannel,undefinedName })
        {
            var request = Request([obj],[Layer(31,Main,false,[obj])]);
            var error = Assert.Throws<ArgumentException>(() =>
                AiChartSavedDrawingRenderer.DrawSavedStyles(canvas,Panel,Transform,request,default));
            Assert.Contains("JSON-normalized state",error.Message);
        }
        Assert.All(image.Pixels,pixel=>Assert.Equal(SKColors.White,pixel));
    }

    [Fact]
    public async Task ImageBindingReadsPersistedV2AndPaintsOnlyResolvedSavedStylesBeforeEncoding()
    {
        var line = Obj(1, "HorizontalLineObject", Main, [Pt(5, 103m)], StoredStyle("#FF0000FF", 7, "Dash"));
        var vertical = Obj(2, "VerticalLineObject", Main, [Pt(9, 101m)], StoredStyle("#FF00FF00", 5, "Solid"));
        var trend = Obj(3, "TrendLineObject", Main, [Pt(4, 102m), Pt(8, 104m)], StoredStyle("#FFFF00FF", 5, "Solid"));
        var ray = Obj(4, "RayObject", Main, [Pt(-240, 104.8m), Pt(-239, 104.8m)], StoredStyle("#FF00FFFF", 5, "Solid"));
        var channel = Obj(5, "ParallelChannelObject", Main, [Pt(9, 101.2m), Pt(14, 101.2m), Pt(14, 102.2m)],
            StoredStyle("#FFFFA500", 5, "Solid"));
        var hiddenStroke = StoredStyle("#FFFF5500", 3, "Solid");
        hiddenStroke[DrawingStoredOptions.IsVisibleKey] = false;
        var hidden = Obj(6, "HorizontalLineObject", Main, [Pt(5, 101m)], hiddenStroke);
        var unsupported = Obj(7, "ArrowObject", Main, [Pt(5, 101m), Pt(6, 102m)]);
        DrawingObjectRecord[] drawn = [line, vertical, trend, ray, channel];
        DrawingObjectRecord[] objectsInFile = [.. drawn, hidden, unsupported];
        var document = new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion, Owner, 1,
            [new DrawingContextState(DrawingContextNames.Standard, [Layer(31, Main, true, objectsInFile)], objectsInFile)]);
        DirectoryInfo temp = Directory.CreateTempSubdirectory("cmt09-image-");
        Assert.Equal(DrawingFileNameRefusal.None,
            DrawingFileNames.TryCreate(Owner.Ticker, Owner.Timeframe, out _, out string filename));
        string file = Path.Combine(temp.FullName, filename);
        try
        {
            byte[] original = JsonSerializer.SerializeToUtf8Bytes(document, DrawingDocumentJsonOptions.Create());
            await File.WriteAllBytesAsync(file, original);
            var source = new FileReadOnlyDrawingDocumentSource(temp.FullName);
            var read = await source.ReadAsync(Owner.Ticker, MonitoringTimeframes.ToCoreTimeFrame(Owner.Timeframe));
            Assert.Equal(DrawingDocumentReadStatus.Read, read.Status);
            Assert.True(read.Document.HasValue);
            DrawingDocumentState persisted = read.Document.GetValueOrDefault();
            var persistedHidden = Assert.Single(Assert.Single(persisted.Contexts).Objects, o => o.ObjectId == hidden.ObjectId);
            Assert.Equal(JsonValueKind.False,
                Assert.IsType<JsonElement>(persistedHidden.StyleAndParameters[DrawingStoredOptions.IsVisibleKey]).ValueKind);

            using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
            using var profile = BindingProfile(budget, out var typed);
            using (typed)
            {
                var request = BindingImage(typed);
                var bare = AiChartImageRenderer.Render(request, profile);
                var supplied = BindingPersistedStroke(persisted, typed);
                var (image, objects) = AiChartImageRenderer.RenderWithSavedStyles(request, profile, Owner, supplied);
                Assert.Equal(7, objects.InputCount);
                Assert.Equal(drawn.Select(o => o.ObjectId), objects.DrawnIds);
                Assert.Equal(
                    new[]
                    {
                        new SavedObjectOmission(hidden.ObjectId, hidden.TypeName, SavedObjectOmissionReason.HiddenObject),
                        new SavedObjectOmission(unsupported.ObjectId, unsupported.TypeName, SavedObjectOmissionReason.UnsupportedType),
                    },
                    objects.Omissions);
                Assert.Equal(objects.InputCount, objects.DrawnIds.Count + objects.Omissions.Count);
                Assert.Equal(bare.Axes, image.Axes);
                Assert.Equal(bare.Bars.ToArray(), image.Bars.ToArray());
                Assert.Null(image.Drawings);

                using var rendered = SKBitmap.Decode(image.Png);
                using var omitted = SKBitmap.Decode(bare.Png);
                Assert.Equal((750, 480), (rendered.Width, rendered.Height));
                // Chart axes report pixel-edge limits; allow two raster pixels for the independently identified stroke centre.
                int XAt(int day) => (int)Math.Round(image.Axes.FirstBarCenterXPx
                    + (day - typed.Metadata.VisibleStart) * image.Axes.BarSpacingPx);
                int YAt(decimal price) => (int)Math.Round(image.Axes.PricePlotTopPx
                    + (image.Axes.PricePlotBottomPx - image.Axes.PricePlotTopPx)
                    * (double)((image.Axes.PriceMax - price) / (image.Axes.PriceMax - image.Axes.PriceMin)));
                int y = YAt(103m);
                int first = (int)Math.Ceiling(image.Axes.PricePlotLeftPx) + 1;
                int count = (int)Math.Floor(image.Axes.PricePlotRightPx) - first - 1;
                var xPixels = Enumerable.Range(first, count);
                SKColor blue = new(0, 0, 255);
                int blueCenter = xPixels.Count(x => rendered.GetPixel(x, y) == blue);
                Assert.InRange(blueCenter, 1, count - 1);
                Assert.Contains(xPixels, x => rendered.GetPixel(x, y + 2) == blue);
                Assert.DoesNotContain(xPixels, x => omitted.GetPixel(x, y) == blue);
                (string Shape, int Day, decimal Price, SKColor Color)[] probes =
                [
                    ("VerticalLine", 9, 100.4m, new(0, 255, 0)),
                    ("TrendLine", 7, 103.5m, new(255, 0, 255)),
                    ("RayExtended", 12, 104.8m, new(0, 255, 255)),
                    ("ParallelChannelFirstEdge", 11, 101.2m, new(255, 165, 0)),
                    ("ParallelChannelOppositeEdge", 11, 102.2m, new(255, 165, 0)),
                ];
                foreach (var (shape, day, price, color) in probes)
                {
                    int x = XAt(day);
                    int row = YAt(price);
                    var region = (from dx in Enumerable.Range(-2, 5)
                                  from dy in Enumerable.Range(-2, 5)
                                  select (X: x + dx, Y: row + dy)).ToArray();
                    int coloured = region.Count(point => rendered.GetPixel(point.X, point.Y) == color);
                    Assert.True(coloured > 0, $"{shape}: expected {color} at around ({x},{row}), got none.");
                    Assert.DoesNotContain(region, point => omitted.GetPixel(point.X, point.Y) == color);
                    output.WriteLine($"{shape} date={Times[day]:O}; price={price}; expected=({x},{row}); RGBA={color}; pixels matching within 2px={coloured}/25");
                }
                Assert.Equal(bare.Png, AiChartImageRenderer.Render(request, profile).Png);

                // An omitted V2 object never changes the old image bytes or leaks into its drawing-placement result.
                var hiddenOnly = new DrawingDocumentState(persisted.Version, Owner, persisted.Revision,
                    [new DrawingContextState(DrawingContextNames.Standard, [Layer(31, Main, true, [persistedHidden])], [persistedHidden])]);
                var (hiddenImage, hiddenReport) = AiChartImageRenderer.RenderWithSavedStyles(request, profile, Owner,
                    BindingPersistedStroke(hiddenOnly, typed));
                Assert.Equal(bare.Png, hiddenImage.Png);
                Assert.Empty(hiddenReport.DrawnIds);
                Assert.Equal(hidden.ObjectId, Assert.Single(hiddenReport.Omissions).ObjectId);

                AiChartImageResult? rejected = null;
                var strict = Assert.Throws<SavedObjectParityException>(() =>
                    (rejected, _) = AiChartImageRenderer.RenderWithSavedStyles(request, profile, Owner, supplied with { Strict = true }));
                Assert.Null(rejected);
                Assert.Equal(objects.Omissions, strict.Report.Omissions);
                Assert.Empty(strict.Report.DrawnIds);

                var invalidWithoutBudget = request with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
                var sizeRefusal = Assert.ThrowsAny<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                    invalidWithoutBudget, profile, Owner, supplied));
                Assert.DoesNotContain("admitted object limit", sizeRefusal.Message);
                var earlyAdmission = Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                    invalidWithoutBudget, profile, Owner, supplied with { MaxObjects = 6 }));
                Assert.Contains("admitted object limit", earlyAdmission.Message);
                Assert.Throws<ArgumentOutOfRangeException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                    request, profile, Owner, supplied with { MaxObjects = 0 }));
                byte[] after = await File.ReadAllBytesAsync(file);
                Assert.Equal(original, after);
                var core = typeof(AiChartImageRenderer).Assembly;
                output.WriteLine($"V2 bytes={original.Length}; SHA={Convert.ToHexString(SHA256.HashData(after))}; HorizontalLine blue={blueCenter}/{count}; PNG={image.Png.Length}; PNG SHA={Convert.ToHexString(SHA256.HashData(image.Png))}; omittedByteDelta=0; strictReturnedPng=false");
                output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; pid={Environment.ProcessId}; Core MVID={core.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core.Location)))}");
            }
        }
        finally
        {
            File.Delete(file);
            temp.Delete();
        }
    }

    [Fact]
    public void ImageBindingRejectsMismatchedChronologyOwnerAndLegacyRoutesAndPreservesCancellation()
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var profile = BindingProfile(budget, out var typed);
        using (typed)
        {
            var request = BindingImage(typed);
            var doc = new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion, Owner, 1,
                [new DrawingContextState(DrawingContextNames.Standard, Array.Empty<DrawingLayerRecord>(), Array.Empty<DrawingObjectRecord>())]);
            var binding = BindingObjects(doc, typed, new Dictionary<Guid, SavedObjectStrokeStyle>());
            var dates = binding.BarTimes.ToArray();
            dates[typed.Metadata.VisibleStart + 1] = dates[typed.Metadata.VisibleStart + 1].AddHours(1);
            Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                request, profile, Owner, binding with { BarTimes = dates }));
            foreach (var (index, kind) in new[] { (0, DateTimeKind.Unspecified), (typed.Metadata.VisibleStart, DateTimeKind.Local) })
            {
                DateTime[] identicalTicks = binding.BarTimes.ToArray();
                identicalTicks[index] = DateTime.SpecifyKind(identicalTicks[index], kind);
                var notUtc = Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                    request, profile, Owner, binding with { BarTimes = identicalTicks }));
                Assert.Contains("requires UTC", notUtc.Message);
            }
            Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                request, profile, new DrawingDocumentKey("MSFT", TimeframeType.Daily), binding));
            Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                request, profile, Owner, binding with { ContextName = "not-standard" }));
            Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                request with { TypedSeries = null }, profile, Owner, binding));
            Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                request with { LayoutOptions = new(Normalization: ChartNormalizationMode.Index100) }, profile, Owner, binding));
            Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(
                request with { LayoutOptions = new(Preset: AiChartPreset.Sparkline) }, profile, Owner, binding));

            using var frozenProfile = ChartRenderProfile.CreateAiRecognitionV1(AiChartBackground.White);
            Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderWithSavedStyles(request, frozenProfile, Owner, binding));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => AiChartImageRenderer.RenderWithSavedStyles(request, profile, Owner, binding, cancel.Token));
            output.WriteLine("Out-of-window calendar, wrong chart owner, legacy, Index100, Sparkline and fixed profile rejected; cancelled call publishes nothing.");
        }
    }

    private static Dictionary<string, object?> StoredStyle(string color, float thickness, string style)
        => new() { ["color"] = color, ["thickness"] = thickness, ["strokeStyle"] = style };

    [Fact]
    public async Task PersistedStroke_RealV2AlphaAndFractionalDotReachPngWithoutChangingSavedState()
    {
        var stored = Obj(1, "HorizontalLineObject", Main, [Pt(5, 103m)], StoredStyle("#8000FF00", 3.75f, "Dot"));
        var document = new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion, Owner, 1,
            [new DrawingContextState(DrawingContextNames.Standard, [Layer(31, Main, true, [stored])], [stored])]);
        DirectoryInfo temp = Directory.CreateTempSubdirectory("cmt09-explicit-v2-");
        Assert.Equal(DrawingFileNameRefusal.None,
            DrawingFileNames.TryCreate(Owner.Ticker, Owner.Timeframe, out _, out string filename));
        string file = Path.Combine(temp.FullName, filename);
        try
        {
            byte[] original = JsonSerializer.SerializeToUtf8Bytes(document, DrawingDocumentJsonOptions.Create());
            await File.WriteAllBytesAsync(file, original);
            var source = new FileReadOnlyDrawingDocumentSource(temp.FullName);
            var read = await source.ReadAsync(Owner.Ticker, MonitoringTimeframes.ToCoreTimeFrame(Owner.Timeframe));
            Assert.Equal(DrawingDocumentReadStatus.Read, read.Status);
            Assert.True(read.Document.HasValue);
            using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
            using var profile = BindingProfile(budget, out var typed);
            using (typed)
            {
                var binding = BindingPersistedStroke(read.Document.GetValueOrDefault(), typed);
                var plan = Assert.Single(SavedObjectRenderContract.Resolve(binding));
                Assert.Equal(IndicatorColor.FromUInt(0x8000FF00), plan.Style.Color);
                Assert.Equal(128, plan.Style.Color.A);
                Assert.Equal(3.75f, plan.Style.WidthPx);
                Assert.Equal(AiChartLineStyle.Dot, plan.Style.LineStyle);
                var request = BindingImage(typed) with { Background = AiChartBackground.Transparent };
                var originalPng = AiChartImageRenderer.Render(request, profile);
                var (painted, report) = AiChartImageRenderer.RenderWithSavedStyles(request, profile, Owner, binding);
                Assert.Equal(stored.ObjectId, Assert.Single(report.DrawnIds));
                using var png = SKBitmap.Decode(painted.Png);
                using var bare = SKBitmap.Decode(originalPng.Png);
                Assert.NotNull(png);
                Assert.NotNull(bare);
                var axes = painted.Axes;
                int y = (int)Math.Round(axes.PricePlotTopPx + (axes.PricePlotBottomPx - axes.PricePlotTopPx)
                    * (double)((axes.PriceMax - 103m) / (axes.PriceMax - axes.PriceMin)));
                int x0 = (int)axes.PricePlotLeftPx + 3;
                int x1 = (int)axes.PricePlotRightPx - 3;
                SKColor expected = new(0, 255, 0, 128);
                int changed = 0;
                for (int x = x0; x < x1; x++)
                    if (bare.GetPixel(x, y).Alpha == 0 && png.GetPixel(x, y) == expected)
                        changed++;
                Assert.InRange(changed, 1, x1 - x0 - 1);
                Assert.Equal(originalPng.Png, AiChartImageRenderer.Render(request, profile).Png);
                output.WriteLine($"V2 alpha={plan.Style.Color.A}; thickness={plan.Style.WidthPx:R}; style={plan.Style.LineStyle}; exact alpha green pixels={changed}/{x1 - x0}; old PNG unchanged; Core runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
                var dll = typeof(AiChartImageRenderer).Assembly;
                output.WriteLine($"pid={Environment.ProcessId}; Core MVID={dll.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(dll.Location)))}");
            }
            Assert.Equal(original, await File.ReadAllBytesAsync(file));
        }
        finally
        {
            File.Delete(file);
            temp.Delete(recursive: false);
        }
    }

    [Theory]
    [InlineData("""{"color":"#00FF00","thickness":2,"strokeStyle":"Solid"}""", "color")]
    [InlineData("""{"color":"#80ZZFF00","thickness":2,"strokeStyle":"Solid"}""", "color")]
    [InlineData("""{"color":"#8000FF00","thickness":0,"strokeStyle":"Solid"}""", "thickness")]
    [InlineData("""{"color":"#8000FF00","thickness":1e-90,"strokeStyle":"Solid"}""", "thickness")]
    [InlineData("""{"color":"#8000FF00","thickness":1e220,"strokeStyle":"Solid"}""", "thickness")]
    [InlineData("""{"color":"#8000FF00","thickness":2,"strokeStyle":"1"}""", "strokeStyle")]
    [InlineData("""{"color":"#8000FF00","thickness":2}""", "strokeStyle")]
    public void PersistedStroke_RefusesMalformedOrMissingExplicitWireStyleBeforePainting(string json, string field)
    {
        var options = JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;
        var item = Obj(1, "HorizontalLineObject", Main, [Pt(5, 103m)], options);
        var request = Request([item], [Layer(30, Main, true, [item])]);
        var explicitRequest = request with { Styles = new Dictionary<Guid, SavedObjectStrokeStyle>(), ReadExplicitPersistedStroke = true };
        using var raster = new SKBitmap(200, 160);
        raster.Erase(SKColors.White);
        using var canvas = new SKCanvas(raster);
        var invalid = Assert.Throws<ArgumentException>(() => AiChartSavedDrawingRenderer.DrawSavedStyles(
            canvas, Panel, Transform, explicitRequest, default));
        Assert.Contains(field, invalid.Message);
        Assert.Contains("override", Assert.Throws<ArgumentException>(() => AiChartSavedDrawingRenderer.DrawSavedStyles(
            canvas, Panel, Transform, explicitRequest with { Styles = request.Styles }, default)).Message);
        Assert.All(raster.Pixels, pixel => Assert.Equal(SKColors.White, pixel));
    }

    private static SavedObjectRenderRequest BindingPersistedStroke(DrawingDocumentState document, ChartTypeSeries typed)
        => BindingObjects(document, typed, new Dictionary<Guid, SavedObjectStrokeStyle>()) with { ReadExplicitPersistedStroke = true };

    private static SavedObjectRenderRequest BindingObjects(DrawingDocumentState document, ChartTypeSeries typed,
        IReadOnlyDictionary<Guid, SavedObjectStrokeStyle> styles)
        => new(document, Owner, DrawingContextNames.Standard, ChartRenderAxisKind.Time, new HashSet<PanelKey> { Main },
            Times, typed.Metadata.VisibleStart, styles, 12, false);


    [Fact]
    public void ImageBindingLegacyFrozenControl()
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var profile = BindingProfile(budget, out ChartTypeSeries typed);
        using (typed)
        {
            AiChartImageRequest request = BindingImage(typed);
            AiChartImageResult baseline = AiChartImageRenderer.Render(request, profile);
            AiChartImageResult fixedDrawing = AiChartImageRenderer.Render(request with
            {
                Drawings = [new AiChartDrawing(AiChartDrawingKind.HorizontalLine, [new AiChartDrawingPoint(3, 103m)])],
            }, profile);
            Assert.NotEqual(baseline.Png, fixedDrawing.Png);
            Assert.True(Assert.Single(fixedDrawing.Drawings!).IsVisible);
            using var decoded = SKBitmap.Decode(baseline.Png);
            Assert.Equal(request.WidthPx, decoded.Width);
            Assert.Equal(request.HeightPx, decoded.Height);
            var core = typeof(AiChartImageRenderer).Assembly;
            output.WriteLine($"OLD_CONTROL_PNG blank={Convert.ToHexString(SHA256.HashData(baseline.Png))}; fixed={Convert.ToHexString(SHA256.HashData(fixedDrawing.Png))}; noneB={baseline.Png.Length}; fixedB={fixedDrawing.Png.Length}");
            output.WriteLine($"Core MVID={core.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core.Location)))}");
        }
    }

    private static ChartRenderProfile BindingProfile(ResourceBudgetCoordinator budget, out ChartTypeSeries typed)
    {
        var settings = new GlobalChartSettings();
        var spec = ChartTypeRenderContract.Resolve(ChartType.Line, null, settings);
        var source = Times.Select((date, index) =>
        {
            decimal price = 100m + index % 7;
            return new CandleData(date, price, price + 1m, price - 1m, price, 10);
        }).ToArray();
        typed = ChartTypeSeriesBuilder.Build(spec, source, 2, source.Length - 2, budget);
        return ChartRenderProfile.CreateUserSettings(new ChartAppearanceSnapshot(settings, AppThemeMode.Dark,
            ThemeColors.Dark, new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
    }

    private static AiChartImageRequest BindingImage(ChartTypeSeries typed)
        => new(typed.Candles, 750, 480, AiChartBackground.White, false, TypedSeries: typed);

    private static Guid Id(int i) => new(i,0,0,new byte[8]);

    private static DrawingStoredPoint Pt(int day,decimal value)=>DrawingStoredPoint.CreateUtc(First.AddDays(day),value);

    private static Dictionary<string,object?> Hidden()=>new() { [DrawingStoredOptions.IsVisibleKey]=JsonSerializer.SerializeToElement(false) };

    private static DrawingObjectRecord Obj(int id,string type,PanelKey panel,IReadOnlyList<DrawingStoredPoint> points,
        Dictionary<string,object?>? attributes = null) =>
        new(Id(id),type,panel,points[0].Kind,points,attributes);

    private static DrawingLayerRecord Layer(int id,PanelKey panel,bool visible,IReadOnlyList<DrawingObjectRecord> entries)=>
        new(Id(id),"test",panel,visible,false,entries.Select(e=>e.ObjectId).ToArray());

    private static SavedObjectRenderRequest Request(IReadOnlyList<DrawingObjectRecord> objects,IReadOnlyList<DrawingLayerRecord> layers)
        => new(new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion,Owner,1,
            [new DrawingContextState("synthetic",layers,objects)]),Owner,"synthetic",ChartRenderAxisKind.Time,
            new HashSet<PanelKey>{Main},Times,2,
            objects.ToDictionary(o=>o.ObjectId,o=>new SavedObjectStrokeStyle(Red,3f,AiChartLineStyle.Solid)),12,false);

    private static SKColor RedPixel => new(255,0,0);
    private static SKCanvas Surface(out SKBitmap bitmap)
    {
        bitmap = new SKBitmap(360,210);
        var canvas=new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        return canvas;
    }
}

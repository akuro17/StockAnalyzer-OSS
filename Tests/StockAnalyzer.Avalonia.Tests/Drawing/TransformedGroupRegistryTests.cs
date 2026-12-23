using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.ChartSpec;
using SkiaSharp;
using System.Text.Json;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class TransformedGroupRegistryTests
{
    [Fact]
    public void GroupTripletProjection_OriginalGraphAndSkiaMask()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();var g=Guid.NewGuid();
        var instant=new DateTime(2026,1,2,0,0,0,DateTimeKind.Utc);
        const GroupCoordinateDomain dom=GroupCoordinateDomain.NormalizedScreenOverlay;
        var key=new DrawingDocumentKey("MSFT",Core.Models.TimeframeType.Daily);
        var p=DrawingStoredPoint.CreateViewportNormalized(.2m,.3m);
        var sample=new[]{new DrawingObjectRecord(a,"TextObject",PanelKey.Main,p.Kind,null,null,DrawingDeclaration.CaptureText(p,"label",new())){StoredLineage=new(Guid.NewGuid(),1,instant,a)},
            new DrawingObjectRecord(b,"FreehandObject",PanelKey.Main,p.Kind,null,null,DrawingDeclaration.CaptureFreehand(new[]{p,DrawingStoredPoint.CreateViewportNormalized(.7m,.8m)},StrokeSmoothingSettings.Default)){StoredLineage=new(Guid.NewGuid(),1,instant,b)}};
        var ctx=new DrawingContextState("Standard",null,sample,null,new[]{new AdoptedTransformedGroup(new(g,"group",DrawingOwnerKind.User,dom,new(.5,.5,.1,.1,15,.8,.9),
            new[]{new TransformedGroupChildRef(a,false,dom),new(b,false,dom)}),new(Guid.NewGuid(),1,instant,g))});
        var state=new DrawingDocumentState(2,key,1,new[]{ctx});
        if(Environment.GetEnvironmentVariable("SA_GROUP_CAPTURED_USER") is {} capture)
        {
            var approved=Environment.GetEnvironmentVariable(Core.Common.PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException();
            Assert.StartsWith(Path.GetFullPath(approved)+Path.DirectorySeparatorChar,Path.GetFullPath(capture),StringComparison.OrdinalIgnoreCase);
            state=DrawingDocumentCodec.DeserializeFromJson(File.ReadAllText(capture));
        }
        using var m=DrawingDocumentCodec.Materialize(state);
        var manager=new ChartObjectManager();manager.LoadSnapshot(m.Objects);m.DetachObjects();
        try
        {
            var app=WorkspaceChartSpecAdapter.CreateDefaultAppearanceSnapshot();
            var workspace=new Core.Models.Settings.WorkspaceSettings{Name="Group",SelectedTicker=state.Key.Ticker,SelectedTimeframe="Daily",MaxCandleCount=30,ChartType="Candlestick"};
            var spec=WorkspaceChartSpecAdapter.FromWorkspace(workspace,app,drawings:state,options:new(WidthPx:400,HeightPx:240,IncludeSavedDrawings:true)).Value!;
            var opts=Core.Models.ChartSpec.ChartSpecJsonOptions.Create();
            var round=JsonSerializer.Deserialize<Core.Models.ChartSpec.ChartSpecV1>(JsonSerializer.Serialize(spec,opts),opts)!;
            Assert.Equal(spec.TransformedGroups!.Select(x=>x.GroupId),round.TransformedGroups!.Select(x=>x.GroupId));
            var candles=Enumerable.Range(0,30).Select(i=>new Core.Models.CandleData(instant.AddDays(i),100,110,90,105,100)).ToArray();
            var projection=ChartSpecImageProjector.Project(round,candles,app);
            Assert.True(projection.IsSuccess);var request=projection.Value!.Request;Assert.Equal(2,request.Drawings!.Count);
            Assert.NotEmpty(AiChartImageRenderer.Render(request).Png);
            using var gui=new SKBitmap(256,192);using var png=new SKBitmap(256,192);
            using var gc=new SKCanvas(gui);using var ic=new SKCanvas(png);gc.Clear(SKColors.Transparent);ic.Clear(SKColors.Transparent);
            manager.RenderPanel(gc,-1,new ScreenSpaceCoordinateTransform(256,192));
            var placements=AiChartImageRenderer.DrawGroupedSaved(ic,new(AiChartPanelKind.Price,0,192),new(0,0,256,192,0,100,30),request.Drawings!,SKColors.Black,default,candles);
            Assert.Equal(2,placements.Count);Assert.True(gui.Pixels.Count(v=>v.Alpha!=0)>25);
            Assert.Equal(gui.Pixels,png.Pixels);
        }finally{manager.Clear();}
    }

    [Theory]
    [InlineData(63,true)] [InlineData(64,true)] [InlineData(65,false)]
    public void Group19b_UserChildrenBoundaryDoesNotInheritAiLimit(int count,bool allowed)
    {
        var registry=new TransformedGroupRegistry();
        var children=System.Linq.Enumerable.Range(0,count).Select(_=>new TransformedGroupChildRef(Guid.NewGuid(),false,GroupCoordinateDomain.NormalizedScreenOverlay)).ToArray();
        var group=new TransformedGroupRecord(Guid.NewGuid(),"group",DrawingOwnerKind.User,GroupCoordinateDomain.NormalizedScreenOverlay,GroupTransform2D.Identity,children);
        Assert.Equal(allowed,registry.TryAddOrUpdateGroup(group).IsValid);
        Assert.Equal(allowed?1:0,registry.GroupCount);
    }

    [Theory]
    [InlineData("depth",7,true)] [InlineData("depth",8,true)] [InlineData("depth",9,false)]
    [InlineData("leaves",511,true)] [InlineData("leaves",512,true)] [InlineData("leaves",513,false)]
    public void Group19b_UserGraphBoundary(string boundary,int n,bool allowed)
    {
        const GroupCoordinateDomain domain=GroupCoordinateDomain.NormalizedScreenOverlay;
        var groups=new List<TransformedGroupRecord>();
        TransformedGroupChildRef Leaf()=>new(Guid.NewGuid(),false,domain);
        TransformedGroupRecord Group(IEnumerable<TransformedGroupChildRef> children)=>new(Guid.NewGuid(),"G",DrawingOwnerKind.User,domain,
            GroupTransform2D.Identity,children.ToArray());
        if(boundary=="depth")
        {
            groups.Add(Group(new[]{Leaf()}));
            for(int i=0;i<n;i++) groups.Add(Group(new[]{new TransformedGroupChildRef(groups[^1].GroupId,true,domain)}));
        }
        else
        {
            for(int i=0;i<n;i+=TransformedGroupLimits.MaxChildrenPerGroup)
                groups.Add(Group(Enumerable.Range(0,Math.Min(n-i,TransformedGroupLimits.MaxChildrenPerGroup)).Select(_=>Leaf())));
            groups.Add(Group(groups.Select(x=>new TransformedGroupChildRef(x.GroupId,true,domain))));
        }
        var check=TransformedGroupValidator.ValidateGraph(groups);
        Assert.Equal(allowed,check.IsValid);
        if(allowed) Assert.Equal(n,boundary=="depth"?check.MaxDepthObserved:check.TotalFlattenedObjects);
        else Assert.Contains(check.Errors,e=>e.Code==(boundary=="depth"?TransformedGroupValidator.MaxDepthExceededCode:TransformedGroupValidator.MaxFlattenedObjectsExceededCode));
    }

    [Fact]
    public void Group19b_DeclaredMatrixMatchesColumnAndScreenConvention()
    {
        var transform=new GroupTransform2D(0,0,4,5,90,2,3);
        var m=transform.ToMatrix(); var xy=m.TransformPoint(1,2);
        Assert.InRange(Math.Abs(xy.X+2),0,1e-10); Assert.InRange(Math.Abs(xy.Y-7),0,1e-10);
        var right=(GroupTransform2D.Identity with {RotationDeg=90}).ToMatrix().TransformPoint(1,0);
        Assert.InRange(Math.Abs(right.X),0,1e-10);Assert.InRange(Math.Abs(right.Y-1),0,1e-10);
    }

    [Fact]
    public void Registry_ComposesHierarchicalTransforms_InvertsForHitTesting_AndFlattensDeterministically()
    {
        var registry = new TransformedGroupRegistry();
        Guid leafId = Guid.NewGuid();
        Guid subGroupId = Guid.NewGuid();
        Guid rootGroupId = Guid.NewGuid();

        var subGroup = new TransformedGroupRecord(
            subGroupId,
            "Sub",
            DrawingOwnerKind.User,
            GroupCoordinateDomain.NormalizedScreenOverlay,
            new GroupTransform2D(TranslateX: 5.0, TranslateY: 0.0, RotationDeg: 0.0, ScaleX: 2.0, ScaleY: 2.0),
            new[] { new TransformedGroupChildRef(leafId, false, GroupCoordinateDomain.NormalizedScreenOverlay) });

        var rootGroup = new TransformedGroupRecord(
            rootGroupId,
            "Root",
            DrawingOwnerKind.User,
            GroupCoordinateDomain.NormalizedScreenOverlay,
            new GroupTransform2D(TranslateX: 100.0, TranslateY: 50.0, RotationDeg: 90.0, ScaleX: 1.0, ScaleY: 1.0),
            new[] { new TransformedGroupChildRef(subGroupId, true, GroupCoordinateDomain.NormalizedScreenOverlay) });

        Assert.True(registry.TryAddOrUpdateGroup(subGroup).IsValid);
        Assert.True(registry.TryAddOrUpdateGroup(rootGroup).IsValid);

        Assert.True(registry.TryResolveWorldTransform(leafId, out AffineMatrix2D world));
        // Local (1, 0) -> Sub: (2*1 + 5, 0) = (7, 0) -> Root rotate 90 + translate (100,50): (100 - 0, 50 + 7) = (100, 57)
        (double wx, double wy) = world.TransformPoint(1.0, 0.0);
        Assert.Equal(100.0, wx, 6);
        Assert.Equal(57.0, wy, 6);

        Assert.True(registry.TryHitTestInverseTransform(leafId, wx, wy, out double lx, out double ly));
        Assert.Equal(1.0, lx, 6);
        Assert.Equal(0.0, ly, 6);

        IReadOnlyList<FlattenedGroupObject> flattened = registry.FlattenObjects(rootGroupId);
        FlattenedGroupObject item = Assert.Single(flattened);
        Assert.Equal(leafId, item.ObjectId);
        Assert.Equal(1, item.Depth);
        Assert.Equal(world, item.WorldTransform);
    }

    [Fact]
    public void SvgIconDecoder_RejectsMaliciousSvgBeforeParsing()
    {
        const string xssSvg = "<svg viewBox=\"0 0 24 24\"><script>alert(1)</script><path d=\"M 2 2 L 20 20\" /></svg>";
        Assert.Null(SvgIconDecoder.RenderToSkBitmapFromXml(xssSvg));

        const string foreignObjSvg = "<svg viewBox=\"0 0 24 24\"><foreignObject /><path d=\"M 2 2 L 20 20\" /></svg>";
        Assert.Null(SvgIconDecoder.RenderToSkBitmapFromXml(foreignObjSvg));
    }

    [Fact]
    public void GroupCatalogService_EnforcesPlainNameContainment_AndRoundtripsValidEntry()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SA_GroupCatalog_" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new GroupCatalogService(tempDir);
            Guid gId = Guid.NewGuid();
            var entry = new ReusableGroupCatalogEntry(
                "fibonacci_badge_01",
                TransformedGroupLimits.CurrentSchemaVersion,
                new[]
                {
                    new TransformedGroupRecord(
                        gId,
                        "FibBadge",
                        DrawingOwnerKind.User,
                        GroupCoordinateDomain.NormalizedScreenOverlay,
                        GroupTransform2D.Identity,
                        new[] { new TransformedGroupChildRef(Guid.NewGuid(), false, GroupCoordinateDomain.NormalizedScreenOverlay) })
                },
                OptionalSafeSvgXml: "<svg viewBox=\"0 0 32 32\"><path d=\"M 4 16 L 28 16\" /></svg>");

            GroupCatalogOperationResult<string> saved = service.Save(entry);
            Assert.True(saved.IsSuccess);
            Assert.True(File.Exists(saved.Value!));
            byte[] savedBytes = File.ReadAllBytes(saved.Value!);
            Assert.False(savedBytes.Length >= 3 && savedBytes[0] == 0xEF && savedBytes[1] == 0xBB && savedBytes[2] == 0xBF);
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            // Re-save atomically preserves BOM-free integrity
            GroupCatalogOperationResult<string> resaved = service.Save(entry);
            Assert.True(resaved.IsSuccess);
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            // Oversized SVG file is rejected cleanly without full read
            string oversizedSvgPath = Path.Combine(tempDir, "too_large.svg");
            File.WriteAllText(oversizedSvgPath, "<svg><path d=\"" + new string('M', TransformedGroupLimits.MaxSvgBytes) + "\" /></svg>");
            Assert.Null(SvgIconDecoder.RenderToSkBitmap(oversizedSvgPath));

            GroupCatalogOperationResult<ReusableGroupCatalogEntry> loaded = service.Load("fibonacci_badge_01");
            Assert.True(loaded.IsSuccess);
            Assert.Equal("fibonacci_badge_01", loaded.Value!.CatalogName);
            Assert.Single(loaded.Value.Groups);

            // Path traversal rejection
            GroupCatalogOperationResult<ReusableGroupCatalogEntry> traversal = service.Load("..\\..\\evil");
            Assert.False(traversal.IsSuccess);
            Assert.Equal(TransformedGroupValidator.InvalidNameCode, traversal.ErrorCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}

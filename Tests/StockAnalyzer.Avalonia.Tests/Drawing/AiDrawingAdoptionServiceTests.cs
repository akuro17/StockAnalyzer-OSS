using System;
using System.Collections.Generic;
using VectorPathObject = StockAnalyzer.Avalonia.Drawing.Objects.VectorPathObject;
using System.IO;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class AiDrawingAdoptionServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_ai_adopt_test_" + Guid.NewGuid().ToString("N"));
    private readonly string _aiDir;

    public AiDrawingAdoptionServiceTests()
    {
        _aiDir = Path.Combine(_root, "AI");
        Directory.CreateDirectory(_aiDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [global::Avalonia.Headless.XUnit.AvaloniaTheory]
    [InlineData("path")] [InlineData("freehand")] [InlineData("text")]
    public async Task DeclarationAdoption_OriginalEditAndSameSkiaMask(string kind)
    {
        string json=kind switch
        {
            "path"=>"""{"domain":"NormalizedViewport","commands":[{"kind":"MoveTo","point":{"domain":"NormalizedViewport","x":0.125,"y":0.25}},{"kind":"QuadTo","control1":{"domain":"NormalizedViewport","x":0.5,"y":0.85},"point":{"domain":"NormalizedViewport","x":0.875,"y":0.25}}],"style":{"strokeWidthPx":3}}""",
            "freehand"=>"""{"points":[{"kind":"ViewportNormalized","xValue":0.125,"price":0.25},{"kind":"ViewportNormalized","xValue":0.375,"price":0.75},{"kind":"ViewportNormalized","xValue":0.625,"price":0.25},{"kind":"ViewportNormalized","xValue":0.875,"price":0.75}],"smoothing":{"mode":"CatmullRomCentripetal","simplificationEpsilonPx":0.5,"tension":0.2}}""",
            _=>"""{"position":{"kind":"ViewportNormalized","xValue":0.5,"price":0.5},"text":"漢A","style":{"fontFamily":"Missing_EXT19a_Font","fontSizePx":16,"alignment":"Center","rotationDegrees":15}}"""
        };
        using var source=System.Text.Json.JsonDocument.Parse(json);
        var decl=new DrawingDeclaration(kind,source.RootElement);
        var manager=new ChartObjectManager();var id=Guid.NewGuid();
        using var service=new AiDrawingWriteService(_aiDir);
        var create=new AiDrawingWriteOperation(AiDrawingOperationKind.Create,id,TypeName:decl.TypeName,
            Evidence:new AiEvidenceMetadata("fixture","typed",Array.Empty<string>(),null,false,DateTime.UtcNow,DateTime.UtcNow),Declaration:decl);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await service.ApplyBatchAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,0,"Mcp",new[]{create})).Status);
        var outcome=await new AiDrawingAdoptionService(service).AdoptToUserLayerAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,id,manager);
        Assert.True(outcome.IsSuccess,outcome.ErrorMessage);var obj=manager.GetObject(outcome.AdoptedUserObjectId!.Value)!;
        obj.IsSelected=false;
        var coord=new ScreenSpaceCoordinateTransform(256,192);
        using var gui=new SkiaSharp.SKBitmap(256,192);using var image=new SkiaSharp.SKBitmap(256,192);
        using var gc=new SkiaSharp.SKCanvas(gui); using var ic=new SkiaSharp.SKCanvas(image);
        gc.Clear(SkiaSharp.SKColors.Transparent);ic.Clear(SkiaSharp.SKColors.Transparent);
        obj.Render(gc,coord);
        var points=new List<StockAnalyzer.Core.Rendering.AiChartDrawingPoint>();
        foreach(var p in decl.Controls)points.Add(new((double)p.XValue!.Value,p.YValue));
        var place=StockAnalyzer.Core.Rendering.DrawingDeclarationRenderer.Draw(0,ic,decl,points,new(0,0,256,192,0m,100m,3),
            new(0,0,256,192),null,PriceScaleType.Linear);
        int ink=0,difference=0;
        for(int y=0;y<192;y++)for(int x=0;x<256;x++)
        {bool a=gui.GetPixel(x,y).Alpha>0,b=image.GetPixel(x,y).Alpha>0;if(a)ink++;if(a!=b)difference++;}
        Assert.True(ink>0);Assert.True(difference==0,$"{kind}: foreground difference {difference} / 49152; GUI ink {ink}.");
        if (obj is TextObject textObj)
        { Assert.NotNull(place.FontReport);Assert.True(place.FontReport!.IsFamilyFallback);Assert.Equal(textObj.LastFontReport!.ResolvedFamily,place.FontReport.ResolvedFamily); }
        var key=new DrawingDocumentKey("MSFT",TimeframeType.Daily);
        var frozen=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Capture(manager,key,1);
        var row=Assert.Single(Assert.Single(frozen.Contexts,c=>c.Objects.Count>0).Objects);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(decl.Source),System.Text.Json.JsonSerializer.Serialize(row.Declaration!.Source));
        if(obj is FreehandObject f)f.ApplySmoothingSettings(StrokeSmoothingSettings.Default);
        else if(obj is TextObject t)t.Text="edited";
        else ((VectorPathObject)obj).Thickness=4;
        var edited=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Capture(manager,key,2);
        var record=Assert.Single(Assert.Single(edited.Contexts,c=>c.Objects.Count>0).Objects);
        Assert.NotEqual(System.Text.Json.JsonSerializer.Serialize(decl.Source),System.Text.Json.JsonSerializer.Serialize(record.Declaration!.Source));
        var serialized=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.SerializeToJson(edited);
        using var restored=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Materialize(
            StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.DeserializeFromJson(serialized));
        Assert.IsType(obj.GetType(),Assert.Single(restored.Objects[ChartDrawingContextType.Standard]));
        var original=await service.ReadDocumentAsync("MSFT",TimeFrame.D1);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(decl.Source),System.Text.Json.JsonSerializer.Serialize(original!.Contexts[0].Objects[0].Declaration!.Source));
        manager.Clear();
    }

    private sealed class CountedInfo : StockAnalyzer.Avalonia.Drawing.Objects.InformationObject, IChartObject
    {
        public int DisposeCalls { get; private set; }
        public bool FailBeforeAdd { get; init; }
        List<ChartPoint> IChartObject.Points => FailBeforeAdd ? throw new InvalidOperationException("fixture before Add") : Points;
        public override void Dispose() { DisposeCalls++; base.Dispose(); }
    }

    private static Task<AiDrawingWriteResult> SeedInfo(AiDrawingWriteService service,Guid id) =>
        service.ApplyBatchAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,0,"Mcp",new[]{
            new AiDrawingWriteOperation(AiDrawingOperationKind.Create,id,"InformationObject",PanelKey.Main,DrawingCoordinateKind.UtcTime,
                new[]{DrawingStoredPoint.CreateUtc(new DateTime(2026,1,10,0,0,0,DateTimeKind.Utc),100m)},null,
                new AiEvidenceMetadata("fixture","ownership",Array.Empty<string>(),null,false,DateTime.UtcNow,DateTime.UtcNow))
        });

    [global::Avalonia.Headless.XUnit.AvaloniaTheory]
    [InlineData("addFalse")] [InlineData("beforeAdd")] [InlineData("writeFailure")] [InlineData("cancel")] [InlineData("removeFalse")]
    public async Task ActualDispatcherAndManager_DisposeOnlyAtOwningBoundary(string fault)
    {
        int uiThread=Environment.CurrentManagedThreadId;
        var manager=new ChartObjectManager();
        var id=Guid.NewGuid();
        using var seed=new AiDrawingWriteService(_aiDir);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await SeedInfo(seed,id)).Status);
        var d=Path.Combine(_aiDir,"MSFT.Daily.ai.json");
        var l=Path.Combine(_aiDir,"audit","MSFT.Daily.audit.jsonl");
        var originalD=File.ReadAllBytes(d);var originalL=File.ReadAllBytes(l);
        using var cts=new System.Threading.CancellationTokenSource();
        using var failing=new AiDrawingWriteService(_aiDir){ BeforeAtomicSwap=() =>
        {
            if (fault=="cancel") cts.Cancel();
            else throw new IOException("fixture audit I/O");
        }};
        var created = new CountedInfo{FailBeforeAdd=fault=="beforeAdd"};
        var tested=new AiDrawingAdoptionService(failing){CreateCopy=_ =>
        { Assert.Equal(uiThread,Environment.CurrentManagedThreadId); return created; }};
        if(fault=="addFalse") Assert.True(manager.AddObject(new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject()));
        bool locked=false;
        var threads=new List<int>();
        manager.Changed += () => {
            threads.Add(Environment.CurrentManagedThreadId);
            if(fault=="removeFalse" && !locked && ReferenceEquals(manager.GetObject(created.Id),created))
            { locked=true;Assert.True(manager.ToggleLock(created.Id)); }
        };
        using(var frame=manager.BeginRenderScope())
        {
            Task<AiDrawingAdoptionOutcome> run = Task.Run(()=>tested.AdoptToUserLayerAsync("MSFT",TimeFrame.D1,
                DrawingContextNames.Standard,id,manager,cancellationToken:cts.Token));
            if(fault=="cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>run);
            else
            {
                var outcome=await run;
                Assert.False(outcome.IsSuccess);
                if(fault=="removeFalse") Assert.Contains("rollback failed",outcome.ErrorMessage);
            }
            Assert.Equal(fault is "addFalse" or "beforeAdd" ? 1:0,created.DisposeCalls);
            Assert.All(threads,t=>Assert.Equal(uiThread,t));
            if(fault is "writeFailure" or "cancel") Assert.True(threads.Count>=2);
            Assert.Equal(fault=="removeFalse",ReferenceEquals(manager.GetObject(created.Id),created));
        }
        Assert.Equal(fault=="removeFalse"?0:1,created.DisposeCalls);
        Assert.Equal(originalD,File.ReadAllBytes(d));Assert.Equal(originalL,File.ReadAllBytes(l));
        Assert.Equal(AiDrawingAdoptionStatus.Pending,(await seed.ReadDocumentAsync("MSFT",TimeFrame.D1))!.Contexts[0].Objects[0].AdoptionStatus);
        if(fault=="removeFalse") { Assert.True(manager.ToggleLock(created.Id));Assert.True(manager.RemoveObject(created.Id));Assert.Equal(1,created.DisposeCalls); }
        manager.Clear();
    }

    [global::Avalonia.Headless.XUnit.AvaloniaTheory]
    [InlineData(false,false)] [InlineData(true,false)] [InlineData(false,true)] [InlineData(true,true)]
    public async Task Adoption_DestinationRemainsOwnedAcrossDecisionCas(bool switchContext,bool failWrite)
    {
        var manager=new ChartObjectManager();
        using var seed=new AiDrawingWriteService(_aiDir);
        Guid id=Guid.NewGuid();
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await SeedInfo(seed,id)).Status);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume=new System.Threading.ManualResetEventSlim(false);
        using var writer=new AiDrawingWriteService(_aiDir){BeforeAtomicSwap=() =>
        {
            entered.TrySetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("CAS did not resume.");
            if(failWrite) throw new IOException("decision failed before marker");
        }};
        var copy=new CountedInfo();
        var service=new AiDrawingAdoptionService(writer){CreateCopy=_=>copy};
        var frame=manager.BeginRenderScope();
        var run=Task.Run(()=>service.AdoptToUserLayerAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,id,manager));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        long before=manager.Revision;
        try
        {
            if(switchContext) manager.SwitchContext(ChartDrawingContextType.Linear); else manager.Clear();
            Assert.Equal(ChartDrawingContextType.Standard,manager.CurrentContext);
            Assert.Same(copy,manager.GetObject(copy.Id));Assert.Equal(before,manager.Revision);
            var pending=await seed.ReadSnapshotAsync("MSFT",TimeFrame.D1,4);
            Assert.Equal(1,pending.Document!.Revision);Assert.Single(pending.Audit);
        }
        finally { resume.Set(); }
        var outcome=await run;
        var stored=await seed.ReadSnapshotAsync("MSFT",TimeFrame.D1,4);
        var status=stored.Document!.Contexts[0].Objects[0].AdoptionStatus;
        bool retained=manager.GetSnapshot()[ChartDrawingContextType.Standard].Exists(x=>ReferenceEquals(x,copy));
        bool active=ReferenceEquals(manager.GetObject(copy.Id),copy);
        int within=copy.DisposeCalls;
        frame.Dispose();
        int after=copy.DisposeCalls;
        var evidence=$"key=MSFT/Daily context={manager.CurrentContext} manager={before}->{manager.Revision} " +
            $"CASfailure={failWrite} AI={status} revision={stored.Document.Revision} audit={stored.Audit.Count} " +
            $"outcome={outcome.IsSuccess} error={outcome.ErrorMessage} originalReference={retained} activeReference={active} dispose={within}->{after}";
        Assert.True(status==(failWrite?AiDrawingAdoptionStatus.Pending:AiDrawingAdoptionStatus.Adopted),evidence);
        Assert.True(within==0,evidence);
        Assert.True(outcome.IsSuccess==!failWrite && (outcome.ErrorMessage?.Contains("rollback",StringComparison.OrdinalIgnoreCase)!=true),evidence);
        Assert.True(manager.CurrentContext==(switchContext?ChartDrawingContextType.Linear:ChartDrawingContextType.Standard),evidence);
        Assert.True(!active && retained==(switchContext && !failWrite) && after==(retained?0:1),evidence);
        Assert.Equal(failWrite?1:2,stored.Document.Revision);Assert.Equal(failWrite?1:2,stored.Audit.Count);
    }

    [global::Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task AdoptToUserLayer_CreatesIndependentUserCopyAndBlocksSubsequentAiMutation()
    {
        using var writeService = new AiDrawingWriteService(_aiDir);
        var adoptionService = new AiDrawingAdoptionService(writeService);
        var manager = new ChartObjectManager();

        Guid aiId = Guid.NewGuid();
        var evidence = new AiEvidenceMetadata("ai", "Support zone", Array.Empty<string>(), null, false, DateTime.UtcNow, DateTime.UtcNow);
        var createOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            aiId,
            nameof(HorizontalLineObject),
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 250m) },
            null,
            evidence);

        AiDrawingWriteResult created = await writeService.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { createOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, created.Status);

        AiDrawingAdoptionOutcome outcome = await adoptionService.AdoptToUserLayerAsync(
            "MSFT",
            TimeFrame.D1,
            DrawingContextNames.Standard,
            aiId,
            manager);

        Assert.True(outcome.IsSuccess);
        Assert.NotNull(outcome.AdoptedUserObjectId);
        Assert.NotEqual(aiId, outcome.AdoptedUserObjectId!.Value);
        Assert.Equal(aiId, outcome.Lineage!.SourceAiObjectId);
        Assert.Equal(1, outcome.Lineage.SourceAiRevision);

        IChartObject copiedObj = Assert.Single(manager.GetSnapshot()[ChartDrawingContextType.Standard]);
        Assert.Equal(outcome.AdoptedUserObjectId.Value, copiedObj.Id);
        Assert.Equal(250m, copiedObj.Points[0].Price);

        // AI cannot mutate adopted source or user copy
        var mutateAdopted = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Update,
            aiId,
            Points: new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 300m) },
            Evidence: evidence);

        AiDrawingWriteResult blocked = await writeService.ApplyBatchAsync(
            "MSFT",
            TimeFrame.D1,
            DrawingContextNames.Standard,
            outcome.AiDocumentRevision,
            "Mcp",
            new[] { mutateAdopted });
        Assert.Equal(AiDrawingWriteStatus.AlreadyDecided, blocked.Status);
        Assert.Equal(250m, copiedObj.Points[0].Price);
    }

    [Fact]
    public async Task RejectProposal_RecordsRejectionAndPreventsAiMutation()
    {
        using var writeService = new AiDrawingWriteService(_aiDir);
        var adoptionService = new AiDrawingAdoptionService(writeService);

        Guid aiId = Guid.NewGuid();
        var evidence = new AiEvidenceMetadata("ai", "Trend", Array.Empty<string>(), null, false, DateTime.UtcNow, DateTime.UtcNow);
        var createOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            aiId,
            nameof(HorizontalLineObject),
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 100m) },
            null,
            evidence);

        await writeService.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { createOp });

        AiDrawingAdoptionOutcome rejected = await adoptionService.RejectProposalAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, aiId);
        Assert.True(rejected.IsSuccess);

        var deleteRejected = new AiDrawingWriteOperation(AiDrawingOperationKind.Delete, aiId, Evidence: evidence);
        AiDrawingWriteResult blocked = await writeService.ApplyBatchAsync(
            "MSFT",
            TimeFrame.D1,
            DrawingContextNames.Standard,
            rejected.AiDocumentRevision,
            "Mcp",
            new[] { deleteRejected });
        Assert.Equal(AiDrawingWriteStatus.AlreadyDecided, blocked.Status);
    }
}

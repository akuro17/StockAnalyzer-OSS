using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services.Drawing;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

public sealed class AiDrawingWriteServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_ai_drawings_test_" + Guid.NewGuid().ToString("N"));
    private readonly string _aiDir;
    private readonly string _userDir;

    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public AiDrawingWriteServiceTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output=output;
        _aiDir = Path.Combine(_root, "Data", "Drawings", "AI");
        _userDir = Path.Combine(_root, "Data", "Drawings");
        Directory.CreateDirectory(_aiDir);
        Directory.CreateDirectory(_userDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static readonly DateTime Now = new(2026,12,1,12,30,0,DateTimeKind.Utc);
    private static readonly Guid StableId = new("2ac231da-11aa-4ba5-9331-995aff475d3e");

    [Theory]
    [InlineData("controls",255,true)] [InlineData("controls",256,true)] [InlineData("controls",257,false)]
    [InlineData("commands",511,true)] [InlineData("commands",512,true)] [InlineData("commands",513,false)]
    [InlineData("text",1999,true)] [InlineData("text",2000,true)] [InlineData("text",2001,false)]
    [InlineData("close",1,true)] [InlineData("close",2,false)]
    public async Task DeclarationLimits_PersistOnlyInsideAiBoundary(string limit,int count,bool allowed)
    {
        using var service=new AiDrawingWriteService(_aiDir);
        var p=VectorPathPoint.Viewport(0.25,0.25);
        var cmds=new List<VectorPathCommand>();
        DrawingDeclaration d;
        if(limit=="text") d=DrawingDeclaration.CaptureText(DrawingStoredPoint.CreateUtc(Now,100),new string('x',count),new());
        else
        {
            if(limit=="commands")
            {
                for(int i=0;i<Math.Min(count,512);i++) cmds.Add(i%2==0?VectorPathCommand.MoveTo(p):VectorPathCommand.Close());
                if(count>512)cmds.Add(VectorPathCommand.Close());
            }
            else if(limit=="close"){cmds.Add(VectorPathCommand.MoveTo(p));for(int i=0;i<count;i++)cmds.Add(VectorPathCommand.Close());}
            else
            {
                cmds.Add(VectorPathCommand.MoveTo(p));
                int remaining=count-1;
                while(remaining>=3){cmds.Add(VectorPathCommand.CubicTo(p,p,p));remaining-=3;}
                if(remaining==2)cmds.Add(VectorPathCommand.QuadTo(p,p));else if(remaining==1)cmds.Add(VectorPathCommand.LineTo(p));
            }
            d=DrawingDeclaration.CapturePath(new(){Commands=cmds});
        }
        var op=FixtureOperation() with {TypeName=d.TypeName,Points=null,CoordinateKind=d.CoordinateKind,Declaration=d};
        var result=await service.ApplyBatchAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,0,"Mcp",new[]{op});
        Assert.Equal(allowed,result.Status==AiDrawingWriteStatus.Succeeded);
        Assert.Equal(allowed,File.Exists(Path.Combine(_aiDir,"MSFT.Daily.ai.json")));
        Assert.Equal(allowed,File.Exists(Path.Combine(_aiDir,"audit","MSFT.Daily.audit.jsonl")));
        _output.WriteLine($"{limit} {count}: {result.Status}; control count {d.Controls.Count}");
    }

    [Theory]
    [InlineData("text","{\"text\":\"X\",\"position\":{\"kind\":0,\"utcTime\":\"2026-01-01\",\"price\":1}}")]
    [InlineData("text","{\"text\":\"X\",\"position\":{\"kind\":\"LogicalIndex\",\"xValue\":0,\"yValue\":1}}")]
    [InlineData("text","{\"text\":\"X\",\"position\":{\"kind\":\"LogicalIndex\",\"xValue\":0,\"price\":1},\"arbitrary\":1}")]
    [InlineData("text","{\"text\":\"X\",\"position\":{\"kind\":\"LogicalIndex\",\"xValue\":0,\"price\":1},\"style\":{\"fontFamily\":\"file:///a.ttf\"}}")]
    [InlineData("freehand","{\"points\":[]}")]
    [InlineData("freehand","{\"points\":[{\"kind\":\"LogicalIndex\",\"xValue\":1,\"price\":2}],\"smoothing\":{\"mode\":2}}")]
    [InlineData("path","{\"domain\":\"NormalizedViewport\",\"commands\":[{\"kind\":\"MoveTo\",\"point\":{\"domain\":\"DataTimePrice\",\"time\":\"2026-01-01\",\"price\":1}}]}")]
    [InlineData("path","{\"commands\":[],\"svg\":\"raw\"}")]
    public void DeclarationLimits_RefuseUnknownAndMalformed(string k,string json)
    {
        using var source=System.Text.Json.JsonDocument.Parse(json);
        Assert.Throws<System.Text.Json.JsonException>(()=>new DrawingDeclaration(k,source.RootElement));
    }

    private static DrawingDeclaration GroupDecl(IEnumerable<(Guid Id,bool Group)> children,string domain="DataTimePriceLinear")
        => new("group",System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            name="Group A",domain,transform=new {pivotX=0,pivotY=0,translateX=4,translateY=5,rotationDeg=90,scaleX=2,scaleY=3},
            children=children.Select(x=>new {childId=x.Id,isSubgroup=x.Group,domain}).ToArray()
        }));

    private static AiDrawingWriteOperation GroupOp(Guid id,DrawingDeclaration d,int referenceCount=0)
        => FixtureOperation() with {ObjectId=id,TypeName="TransformedGroup",Points=null,CoordinateKind=null,Declaration=d,
            Evidence=FixtureOperation().Evidence! with {References=Enumerable.Repeat("ref",referenceCount).ToArray()}};

    [Theory]
    [InlineData(15,16,true)] [InlineData(16,15,true)] [InlineData(16,16,true)] [InlineData(17,15,false)] [InlineData(15,17,false)]
    public async Task TransformedGroupDeclaration_ChildAndEvidenceLimitsAreIndependent(int childCount,int refs,bool allowed)
    {
        using var svc=new AiDrawingWriteService(_aiDir);
        var leaves=Enumerable.Range(0,childCount).Select(_=>FixtureOperation() with {ObjectId=Guid.NewGuid()}).ToArray();
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(svc,0,leaves)).Status);
        var oldD=File.ReadAllBytes(DocumentFile); var oldL=File.ReadAllBytes(AuditFile);
        var group=GroupOp(Guid.NewGuid(),GroupDecl(leaves.Select(x=>(x.ObjectId,false))),refs);
        var result=await Apply(svc,1,group);
        Assert.Equal(allowed?AiDrawingWriteStatus.Succeeded:AiDrawingWriteStatus.LimitExceeded,result.Status);
        if(allowed)
        {
            var snapshot=await svc.ReadSnapshotAsync("MSFT",TimeFrame.D1,50);
            Assert.Equal(2,snapshot.Document!.Revision);
            var actual=snapshot.Document.Contexts.Single().Objects.Last();
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(group.Declaration!.Source.GetRawText()),
                System.Text.Json.Nodes.JsonNode.Parse(actual.Declaration!.Source.GetRawText())));
            Assert.Equal(refs,actual.Evidence.References.Count);
            Assert.Equal(group.ObjectId,snapshot.Audit.Last().ObjectId);
        }
        else { Assert.Equal(oldD,File.ReadAllBytes(DocumentFile));Assert.Equal(oldL,File.ReadAllBytes(AuditFile)); }
    }

    [Theory]
    [InlineData("unknown")] [InlineData("otherContext")] [InlineData("otherSymbol")] [InlineData("wrongKind")]
    [InlineData("domain")] [InlineData("self")] [InlineData("duplicate")] [InlineData("cycle")] [InlineData("multipleParents")]
    [InlineData("deleteLeaf")] [InlineData("depth")] [InlineData("foreignOwner")]
    public async Task TransformedGroupDeclaration_InvalidGraphPreservesEntirePair(string fault)
    {
        using var svc=new AiDrawingWriteService(_aiDir);
        var leaf=FixtureOperation(); var a=Guid.NewGuid();var b=Guid.NewGuid();var missing=Guid.NewGuid();
        var init=await Apply(svc,0,leaf,GroupOp(a,GroupDecl(new[]{(leaf.ObjectId,false)})));
        Assert.Equal(AiDrawingWriteStatus.Succeeded,init.Status);
        if(fault=="otherContext" || fault=="otherSymbol")
            Assert.Equal(AiDrawingWriteStatus.Succeeded,(await svc.ApplyBatchAsync(fault=="otherSymbol"?"AAPL":"MSFT",TimeFrame.D1,
                fault=="otherContext"?"Renko":DrawingContextNames.Standard,fault=="otherContext"?1:0,"test",new[]{leaf with { ObjectId=missing }})).Status);
        long rev=fault=="otherContext"?2:1;
        var oldD=File.ReadAllBytes(DocumentFile); var oldL=File.ReadAllBytes(AuditFile);
        var ops=new List<AiDrawingWriteOperation>{leaf with {ObjectId=Guid.NewGuid()}};
        var decl=fault switch
        {
            "wrongKind"=>GroupDecl(new[]{(leaf.ObjectId,true)}), "self"=>GroupDecl(new[]{(b,true)}),
            "duplicate"=>GroupDecl(new[]{(a,true),(a,true)}), "domain"=>GroupDecl(new[]{(a,true)},"NormalizedScreenOverlay"),
            "multipleParents"=>GroupDecl(new[]{(leaf.ObjectId,false)}), "foreignOwner"=>GroupDecl(new[]{(a,true)}),
            _=>GroupDecl(new[]{(missing,false)})
        };
        if(fault=="deleteLeaf") ops.Add(new(AiDrawingOperationKind.Delete,leaf.ObjectId));
        else if(fault=="cycle")
        {
            ops.Add(GroupOp(a,GroupDecl(new[]{(b,true)})) with {Kind=AiDrawingOperationKind.Update});
            ops.Add(GroupOp(b,GroupDecl(new[]{(a,true)})));
        }
        else if(fault=="depth")
        {
            Guid last=a;
            for(int i=0;i<=TransformedGroupLimits.MaxNestingDepth;i++){var id=Guid.NewGuid();ops.Add(GroupOp(id,GroupDecl(new[]{(last,true)})));last=id;}
        }
        else ops.Add(GroupOp(b,decl) with {RequestedOwner=fault=="foreignOwner"?DrawingOwnerKind.User:null});
        Assert.NotEqual(AiDrawingWriteStatus.Succeeded,(await Apply(svc,rev,ops.ToArray())).Status);
        Assert.Equal(oldD,File.ReadAllBytes(DocumentFile));Assert.Equal(oldL,File.ReadAllBytes(AuditFile));
        Assert.Empty(Directory.EnumerateFiles(_aiDir,"*.swap"));
    }

    [Theory]
    [InlineData("MarkerDurable")] [InlineData("DocumentInstalled")] [InlineData("AuditInstalled")]
    public async Task Group19b_CrashImageRecoveredBeforeRetryWritesOneOrderedBatch(string checkpoint)
    {
        using var seed=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        var leaf=FixtureOperation();
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(seed,0,leaf)).Status);
        var oldD=File.ReadAllBytes(DocumentFile);var oldL=File.ReadAllBytes(AuditFile);
        var sub=GroupOp(Guid.NewGuid(),GroupDecl(new[]{(leaf.ObjectId,false)}));
        var root=GroupOp(Guid.NewGuid(),GroupDecl(new[]{(sub.ObjectId,true)}));
        var allowed=new[]{DocumentFile,AuditFile,DocumentFile+".tmp",AuditFile+".tmp",DocumentFile+".bak",AuditFile+".bak",DocumentFile+".swap"};
        Dictionary<string,byte[]>? crashImage=null;
        using(var interrupted=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now,ObserveExchange=p=>{
            if(p.ToString()!=checkpoint) return;
            crashImage=allowed.Where(File.Exists).ToDictionary(f=>f,File.ReadAllBytes);
            throw new IOException("Simulated group exchange interruption");
        }})
            Assert.Equal(AiDrawingWriteStatus.Unavailable,(await Apply(interrupted,1,root,sub)).Status);
        Assert.Equal(oldD,File.ReadAllBytes(DocumentFile));Assert.Equal(oldL,File.ReadAllBytes(AuditFile));
        Assert.NotNull(crashImage);
        // Reinstall only this isolated fixture's captured uncommitted files, as left by process termination.
        foreach(var f in allowed) { if(crashImage!.TryGetValue(f,out var bytes))File.WriteAllBytes(f,bytes);else if(File.Exists(f))File.Delete(f); }
        using var restarted=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now,BeforeAtomicSwap=()=>{
            Assert.Equal(oldD,File.ReadAllBytes(DocumentFile));Assert.Equal(oldL,File.ReadAllBytes(AuditFile));
        }};
        await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>restarted.ReadSnapshotAsync("MSFT",TimeFrame.D1,8));
        foreach(var file in crashImage!)Assert.Equal(file.Value,File.ReadAllBytes(file.Key));
        var accepted=await Apply(restarted,1,root,sub);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,accepted.Status);Assert.Equal(new[]{root.ObjectId,sub.ObjectId},accepted.AffectedObjectIds);
        var pair=await restarted.ReadSnapshotAsync("MSFT",TimeFrame.D1,8);
        Assert.Equal(2,pair.Document!.Revision);Assert.Equal(3,pair.Document.Contexts.Single().Objects.Count);
        Assert.Equal(new Guid?[]{leaf.ObjectId,root.ObjectId,sub.ObjectId},pair.Audit.Select(x=>x.ObjectId));
        Assert.Equal(new long[]{1,2,2},pair.Audit.Select(x=>x.Sequence));
        var d=File.ReadAllBytes(DocumentFile);var l=File.ReadAllBytes(AuditFile);
        Assert.Equal(AiDrawingWriteStatus.Conflict,(await Apply(restarted,1,root,sub)).Status);
        Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(l,File.ReadAllBytes(AuditFile));AssertNoExchangeFiles();
        _output.WriteLine($"{checkpoint}: rev 1 -> 2; rows {pair.Audit.Count}; exact old restored before retry; no duplicate.");
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Group19b_EveryStoredLeafControlAndActualOwnerMustMatch(bool foreign)
    {
        using var svc=new AiDrawingWriteService(_aiDir);
        var leaf=FixtureOperation();
        if(!foreign)
            leaf=leaf with {Points=new[]{DrawingStoredPoint.CreateUtc(Now,100m),DrawingStoredPoint.CreateViewportNormalized(.25m,.5m)}};
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(svc,0,leaf)).Status);
        if(foreign)
        {
            var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(DocumentFile))!;
            var obj=json["Contexts"]![0]!["Objects"]![0]!;
            obj["owner"]=System.Text.Json.Nodes.JsonValue.Create("User");
            File.WriteAllText(DocumentFile,json.ToJsonString());
        }
        var beforeD=File.ReadAllBytes(DocumentFile);var beforeL=File.ReadAllBytes(AuditFile);
        var group=GroupOp(Guid.NewGuid(),GroupDecl(new[]{(leaf.ObjectId,false)}));
        var result=await Apply(svc,1,group);
        Assert.Equal(AiDrawingWriteStatus.InvalidArgument,result.Status);
        Assert.Equal(beforeD,File.ReadAllBytes(DocumentFile));Assert.Equal(beforeL,File.ReadAllBytes(AuditFile));
    }

    private static AiDrawingWriteOperation FixtureOperation() => new(AiDrawingOperationKind.Create,StableId,
        DrawingValueCatalog.HorizontalLineName,PanelKey.Main,DrawingCoordinateKind.UtcTime,
        new[] { DrawingStoredPoint.CreateUtc(Now,120m) },null,
        new AiEvidenceMetadata("fixture","根拠\nsupport",Array.Empty<string>(),null,false,Now,Now));

    private string DocumentFile => Path.Combine(_aiDir,"MSFT.Daily.ai.json");
    private string AuditFile => Path.Combine(_aiDir,AiDrawingFileNames.AuditSubfolderName,"MSFT.Daily.audit.jsonl");
    private static Task<AiDrawingWriteResult> Apply(AiDrawingWriteService svc, long revision, params AiDrawingWriteOperation[] ops) =>
        svc.ApplyBatchAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,revision,"Mcp",ops);

    private static byte[] PreviewDocument(AiDrawingWriteOperation op,int revision)
    {
        var record = new AiDrawingRecord(op.ObjectId,DrawingOwnerKind.Ai,op.TypeName!,PanelKey.Main,
            DrawingCoordinateKind.UtcTime,op.Points,op.StyleAndParameters,op.Evidence!);
        var doc = new AiDrawingDocumentState(1,new DrawingDocumentKey("MSFT",TimeframeType.Daily),revision,
            new[] { new AiDrawingContextState(DrawingContextNames.Standard,new[] { record }) });
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc,DrawingDocumentJsonOptions.Create());
    }

    private static AiDrawingWriteOperation SizedOperation(int bytes,int revision)
    {
        const int fields=550;
        var style=new Dictionary<string,object?>(fields);
        for(int i=0;i<fields;i++) style.Add("p"+i.ToString("D3",System.Globalization.CultureInfo.InvariantCulture),"");
        var op=FixtureOperation() with { StyleAndParameters=style };
        int missing=bytes-PreviewDocument(op,revision).Length;
        foreach (string key in new List<string>(style.Keys))
        {
            int n=Math.Min(AiDrawingLimits.MaxTextLength,missing);
            style[key]=new string('x',n); missing-=n;
        }
        Assert.Equal(0,missing);
        Assert.Equal(bytes,PreviewDocument(op,revision).Length);
        return op;
    }

    private static byte[] AppendedEvents(int count)
    {
        var options=DrawingDocumentJsonOptions.Create(); options.WriteIndented=false;
        var line=System.Text.Json.JsonSerializer.Serialize(new AiDrawingAuditEntry(2,Now,"Update","Mcp",
            "fixture",StableId,1,2,false,FixtureOperation().Evidence!.Reason),options)+Environment.NewLine;
        return System.Text.Encoding.UTF8.GetBytes(string.Concat(System.Linq.Enumerable.Repeat(line,count)));
    }

    private void SeedAuditSize(int candidateBytes,int newCount)
    {
        // A real, multibyte UTF-8 previous event with no final newline. Its trailing JSON whitespace
        // has an exact byte count; the writer must insert the separator, not rewrite this record.
        var options=DrawingDocumentJsonOptions.Create();options.WriteIndented=false;
        options.Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        var line=System.Text.Json.JsonSerializer.Serialize(new AiDrawingAuditEntry(1,Now,"Create","Mcp",
            "fixture",StableId,0,1,false,"日本語"),options);
        int oldSize=candidateBytes-AppendedEvents(newCount).Length-System.Text.Encoding.UTF8.GetByteCount(Environment.NewLine);
        int spaces=oldSize-System.Text.Encoding.UTF8.GetByteCount(line);
        File.WriteAllText(AuditFile,line+new string(' ',spaces),new System.Text.UTF8Encoding(false));
    }

    private void AssertNoExchangeFiles()
    {
        foreach(string path in new[]{DocumentFile+".tmp",DocumentFile+".bak",DocumentFile+".swap",
                    DocumentFile+".lock",AuditFile+".tmp",AuditFile+".bak"}) Assert.False(File.Exists(path),path);
    }

    [Theory]
    [InlineData(-1,false)] [InlineData(0,false)] [InlineData(1,false)]
    [InlineData(-1,true)] [InlineData(0,true)] [InlineData(1,true)]
    public async Task DocumentCapacity_ActualUtf8_NewAndExisting(int offset,bool existing)
    {
        using var service=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        if(existing) Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(service,0,FixtureOperation())).Status);
        byte[]? d=existing?File.ReadAllBytes(DocumentFile):null, l=existing?File.ReadAllBytes(AuditFile):null;
        var op=SizedOperation(AiDrawingLimits.MaxFileBytes+offset,existing?2:1);
        var result=await Apply(service,existing?1:0,existing?op with {Kind=AiDrawingOperationKind.Update}:op);
        RecordPublished(result);
        if(offset<=0)
        {
            Assert.Equal(AiDrawingWriteStatus.Succeeded,result.Status);
            Assert.Equal(PreviewDocument(op,existing?2:1),File.ReadAllBytes(DocumentFile));
            Assert.Equal(existing?2:1,(await service.ReadAuditAsync("MSFT",TimeFrame.D1)).Count);
        }
        else
        {
            Assert.Equal(AiDrawingWriteStatus.LimitExceeded,result.Status); Assert.Equal(existing?1:0,result.CurrentRevision);
            Assert.Equal(d,File.Exists(DocumentFile)?File.ReadAllBytes(DocumentFile):null);
            Assert.Equal(l,File.Exists(AuditFile)?File.ReadAllBytes(AuditFile):null);
        }
        AssertNoExchangeFiles();
    }

    [Theory]
    [InlineData(-1,false)] [InlineData(0,false)] [InlineData(1,false)] [InlineData(0,true)]
    public async Task AuditCapacity_ActualUtf8_MultipleOperations_AndBothExact(int offset,bool both)
    {
        using var service=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        await Apply(service,0,FixtureOperation());
        SeedAuditSize(AiDrawingLimits.MaxAuditFileBytes+offset,2);
        var d=File.ReadAllBytes(DocumentFile); var l=File.ReadAllBytes(AuditFile);
        var op=(both?SizedOperation(AiDrawingLimits.MaxFileBytes,2):FixtureOperation()) with {Kind=AiDrawingOperationKind.Update};
        var result=await Apply(service,1,op,op);
        RecordPublished(result);
        if(offset<=0)
        {
            Assert.Equal(AiDrawingWriteStatus.Succeeded,result.Status);
            var expected=new List<byte>(l);expected.AddRange(System.Text.Encoding.UTF8.GetBytes(Environment.NewLine));expected.AddRange(AppendedEvents(2));
            Assert.Equal(expected.ToArray(),File.ReadAllBytes(AuditFile));
            Assert.Equal(AiDrawingLimits.MaxAuditFileBytes+offset,new FileInfo(AuditFile).Length);
            if(both) Assert.Equal(AiDrawingLimits.MaxFileBytes,new FileInfo(DocumentFile).Length);
        }
        else
        {
            Assert.Equal(AiDrawingWriteStatus.LimitExceeded,result.Status);Assert.Equal(1,result.CurrentRevision);
            Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(l,File.ReadAllBytes(AuditFile));
        }
        AssertNoExchangeFiles();
    }

    [Theory]
    [InlineData(0,false)] [InlineData(1,false)] [InlineData(2,false)]
    [InlineData(0,true)] [InlineData(1,true)] [InlineData(2,true)] [InlineData(3,true)] [InlineData(4,true)]
    public async Task ReopenIncompleteExchange_RestoresPriorPairAndAllowsExactlyOneRetry(int stage,bool existing)
    {
        var op=FixtureOperation();
        using var source=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        byte[]? oldD=null,oldL=null;
        if(existing)
        {
            await Apply(source,0,op);
            oldD=File.ReadAllBytes(DocumentFile);oldL=File.ReadAllBytes(AuditFile);
            op=op with {Kind=AiDrawingOperationKind.Update};
        }
        await Apply(source,existing?1:0,op);
        byte[] newD=File.ReadAllBytes(DocumentFile),newL=File.ReadAllBytes(AuditFile);
        if(existing) {File.WriteAllBytes(DocumentFile,oldD!);File.WriteAllBytes(AuditFile,oldL!);}
        else {File.Delete(DocumentFile);File.Delete(AuditFile);}
        File.WriteAllBytes(DocumentFile+".tmp",newD);File.WriteAllBytes(AuditFile+".tmp",newL);
        string flag=existing?"1|":"0|";
        File.WriteAllText(DocumentFile+".swap",flag+Path.GetFileName(DocumentFile)+"\n"+flag+Path.GetFileName(AuditFile)+"\n",new System.Text.UTF8Encoding(false));
        void Swap(string p) { if(existing) File.Replace(p+".tmp",p,p+".bak"); else File.Move(p+".tmp",p); }
        if(stage>=1) Swap(DocumentFile);
        if(stage>=2) Swap(AuditFile);
        if(stage>=3) File.Replace(DocumentFile+".bak",DocumentFile,DocumentFile+".tmp");
        if(stage>=4) File.Replace(AuditFile+".bak",AuditFile,AuditFile+".tmp");
        using var reopened=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>reopened.ReadSnapshotAsync("MSFT",TimeFrame.D1,3));
        Assert.Equal(AiDrawingWriteStatus.Conflict,(await Apply(reopened,99,op)).Status);
        Assert.Equal(oldD,File.Exists(DocumentFile)?File.ReadAllBytes(DocumentFile):null);
        Assert.Equal(oldL,File.Exists(AuditFile)?File.ReadAllBytes(AuditFile):null);
        AssertNoExchangeFiles();
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(reopened,existing?1:0,op)).Status);
        Assert.Equal(AiDrawingWriteStatus.Conflict,(await Apply(reopened,existing?1:0,op)).Status);
        Assert.Equal(newD,File.ReadAllBytes(DocumentFile));Assert.Equal(newL,File.ReadAllBytes(AuditFile));
    }

    private static byte[] HistoryLine(string reason,DateTime date,string eol,int minBytes = 0)
    {
        var opts=DrawingDocumentJsonOptions.Create();opts.WriteIndented=false;
        var json=System.Text.Json.JsonSerializer.Serialize(new AiDrawingAuditEntry(1,date,"Create","Mcp","fixture",StableId,0,1,false,reason),opts);
        int pad=Math.Max(0,minBytes-System.Text.Encoding.UTF8.GetByteCount(json+eol));
        return System.Text.Encoding.UTF8.GetBytes(json+new string(' ',pad)+eol);
    }

    private static byte[] Join(params byte[][] blocks)
    {
        using var stream=new MemoryStream(); foreach(var bytes in blocks) stream.Write(bytes);
        return stream.ToArray();
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task OversizeAudit_RemainsReadable_PurgeAloneValidatesCandidate_AndRetryRechecks(int outcome)
    {
        using var svc=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};var op=FixtureOperation();await Apply(svc,0,op);
        byte[] doc=File.ReadAllBytes(DocumentFile);
        byte[] recent=HistoryLine("recent",Now,"\r\n",outcome==0?0:AiDrawingLimits.MaxAuditFileBytes+outcome-2);
        byte[] earlier=HistoryLine("expired",Now.AddDays(-99),"\n",outcome==0?AiDrawingLimits.MaxAuditFileBytes:0);
        if(outcome==2) recent=HistoryLine("too large",Now,"\r\n",AiDrawingLimits.MaxAuditFileBytes+1);
        byte[] history=Join(earlier,recent); File.WriteAllBytes(AuditFile,history);
        Assert.True(history.Length>AiDrawingLimits.MaxAuditFileBytes);
        Assert.Equal(2,(await svc.ReadAuditAsync("MSFT",TimeFrame.D1)).Count);
        Assert.Equal(AiDrawingWriteStatus.LimitExceeded,(await Apply(svc,1,op with{Kind=AiDrawingOperationKind.Update})).Status);
        Assert.Equal(0,await svc.PurgeAuditAsync("MSFT",TimeFrame.D1,2,0));
        Assert.Equal(history,File.ReadAllBytes(AuditFile));
        if(outcome==2)
        {
            await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>svc.PurgeAuditAsync("MSFT",TimeFrame.D1,1,90));
            Assert.Equal(history,File.ReadAllBytes(AuditFile));
        }
        else
        {
            Assert.Equal(1,await svc.PurgeAuditAsync("MSFT",TimeFrame.D1,1,90));
            Assert.Equal(recent,File.ReadAllBytes(AuditFile));Assert.Equal(doc,File.ReadAllBytes(DocumentFile));
            var retry=await Apply(svc,1,op with {Kind=AiDrawingOperationKind.Update});
            Assert.Equal(outcome==0?AiDrawingWriteStatus.Succeeded:AiDrawingWriteStatus.LimitExceeded,retry.Status);
            if(outcome==1) Assert.Equal(recent,File.ReadAllBytes(AuditFile));
        }
        if(outcome!=0) Assert.Equal(doc,File.ReadAllBytes(DocumentFile));
        AssertNoExchangeFiles();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task BrokenAuditIsNeverSilentlyPurgedOrChanged(bool middle)
    {
        using var svc=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};var op=FixtureOperation();await Apply(svc,0,op);
        var valid=HistoryLine("old",Now,"\n");var broken=System.Text.Encoding.UTF8.GetBytes("{bad\n");
        var audit=middle?Join(valid,broken,valid):Join(valid,broken);File.WriteAllBytes(AuditFile,audit);
        var d=File.ReadAllBytes(DocumentFile);
        await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>svc.PurgeAuditAsync("MSFT",TimeFrame.D1,0,5));
        await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>svc.ReadAuditAsync("MSFT",TimeFrame.D1,1));
        var failed=await Apply(svc,1,op with{Kind=AiDrawingOperationKind.Update});Assert.Equal(AiDrawingWriteStatus.Unavailable,failed.Status);
        Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(audit,File.ReadAllBytes(AuditFile));AssertNoExchangeFiles();
    }

    [Fact]
    public async Task PurgeCancellationAndWindowsIoFailure_PreserveBothPublishedFiles()
    {
        using var svc=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};var op=FixtureOperation();await Apply(svc,0,op);
        byte[] d=File.ReadAllBytes(DocumentFile),l=File.ReadAllBytes(AuditFile);
        var canceled=new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>svc.PurgeAuditAsync("MSFT",TimeFrame.D1,0,0,cancellationToken:canceled));
        if(OperatingSystem.IsWindows())
        {
            using var held=new FileStream(AuditFile,FileMode.Open,FileAccess.Read,FileShare.Read);
            await Assert.ThrowsAnyAsync<IOException>(()=>svc.PurgeAuditAsync("MSFT",TimeFrame.D1,0,0));
        }
        Assert.Equal(d,File.ReadAllBytes(DocumentFile)); Assert.Equal(l,File.ReadAllBytes(AuditFile)); AssertNoExchangeFiles();
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task RealSwap_ReadersNeverAcceptAnUncommittedGeneration_DuringCancellation(int point)
    {
        using var clean=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};var op=FixtureOperation();await Apply(clean,0,op);
        var d=File.ReadAllBytes(DocumentFile);var l=File.ReadAllBytes(AuditFile);
        using var opened=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        using var cts=new CancellationTokenSource();
        using var writer=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now,ObserveExchange=p=>{
            if ((int)p!=point) return;
            opened.Set();
            if(!release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("fixture did not release");
            cts.Cancel();
        }};
        var task=Task.Run(()=>writer.ApplyBatchAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,1,"Mcp",
            new[]{op with{Kind=AiDrawingOperationKind.Update}},cancellationToken:cts.Token));
        try
        {
            Assert.True(opened.Wait(TimeSpan.FromSeconds(8)));
            byte[] marker=File.ReadAllBytes(DocumentFile+".swap");var beforeD=File.ReadAllBytes(DocumentFile);var beforeL=File.ReadAllBytes(AuditFile);
            using var reader=new AiDrawingWriteService(_aiDir);
            await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>reader.ReadDocumentAsync("MSFT",TimeFrame.D1));
            await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>reader.ReadAuditAsync("MSFT",TimeFrame.D1));
            await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>reader.ReadSnapshotAsync("MSFT",TimeFrame.D1,50));
            Assert.Equal(marker,File.ReadAllBytes(DocumentFile+".swap"));Assert.Equal(beforeD,File.ReadAllBytes(DocumentFile));Assert.Equal(beforeL,File.ReadAllBytes(AuditFile));
        }
        finally { release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>task);
        Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(l,File.ReadAllBytes(AuditFile));AssertNoExchangeFiles();
        var pair=await clean.ReadSnapshotAsync("MSFT",TimeFrame.D1,50);Assert.Equal(1,pair.Document!.Revision);Assert.Equal(1,Assert.Single(pair.Audit).AfterRevision);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task DecisionsUseDocumentLimitAndOriginalRevision(bool adopt)
    {
        using var svc=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};var op=SizedOperation(AiDrawingLimits.MaxFileBytes,1);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(svc,0,op)).Status);
        var d=File.ReadAllBytes(DocumentFile);var l=File.ReadAllBytes(AuditFile);
        var decision=adopt?AiDrawingAdoptionStatus.Adopted:AiDrawingAdoptionStatus.Rejected;Guid? user=adopt?Guid.NewGuid():null;
        var stale=await svc.RecordUserDecisionAtRevisionAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,StableId,decision,user,0);
        Assert.Equal(AiDrawingWriteStatus.Conflict,stale.Status);
        var result=await svc.RecordUserDecisionAtRevisionAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,StableId,decision,user,1);
        Assert.Equal(AiDrawingWriteStatus.LimitExceeded,result.Status);Assert.Equal(1,result.CurrentRevision);
        Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(l,File.ReadAllBytes(AuditFile));AssertNoExchangeFiles();
    }

    [Fact]
    public async Task CommittedPairReadableWithOrphanBackup_ButUnprovenBackupNeverDeleted()
    {
        using var svc=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};var op=FixtureOperation();
        await Apply(svc,0,op);
        var backup=File.ReadAllBytes(DocumentFile);await Apply(svc,1,op with{Kind=AiDrawingOperationKind.Update});
        File.WriteAllBytes(DocumentFile+".bak",backup);
        var d=File.ReadAllBytes(DocumentFile);var l=File.ReadAllBytes(AuditFile);
        var pair=await svc.ReadSnapshotAsync("MSFT",TimeFrame.D1,3);
        Assert.Equal(2,pair.Document!.Revision);Assert.Equal(2,pair.Audit[^1].AfterRevision);
        Assert.Equal(AiDrawingWriteStatus.Unavailable,(await Apply(svc,2,op with{Kind=AiDrawingOperationKind.Update})).Status);
        Assert.Equal(backup,File.ReadAllBytes(DocumentFile+".bak"));Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(l,File.ReadAllBytes(AuditFile));
    }

    [Theory]
    [InlineData(false,-1)] [InlineData(false,0)] [InlineData(false,1)] [InlineData(true,-1)] [InlineData(true,0)] [InlineData(true,1)]
    public async Task UserDecisionAuditCapacityExact(bool adopt,int offset)
    {
        using var svc=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};await Apply(svc,0,FixtureOperation());
        Guid? user=adopt?new Guid("22222222-2222-2222-2222-222222222222"):null;
        var opts=DrawingDocumentJsonOptions.Create(); opts.WriteIndented=false;
        var ev=new AiDrawingAuditEntry(2,Now,adopt?"Adopt":"Reject","GuiUser","User",StableId,1,2,false,adopt?$"Adopted as user object {user}":"Rejected by user");
        int append=System.Text.Encoding.UTF8.GetByteCount(System.Text.Json.JsonSerializer.Serialize(ev,opts)+Environment.NewLine);
        var historical=HistoryLine("original",Now,"\n",AiDrawingLimits.MaxAuditFileBytes+offset-append);
        File.WriteAllBytes(AuditFile,historical);var d=File.ReadAllBytes(DocumentFile);
        var r=await svc.RecordUserDecisionAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,StableId,
            adopt?AiDrawingAdoptionStatus.Adopted:AiDrawingAdoptionStatus.Rejected,user);
        if(offset<=0)
        {
            Assert.Equal(AiDrawingWriteStatus.Succeeded,r.Status);Assert.Equal(AiDrawingLimits.MaxAuditFileBytes+offset,new FileInfo(AuditFile).Length);
            Assert.Equal(2,(await svc.ReadSnapshotAsync("MSFT",TimeFrame.D1,2)).Audit[^1].Sequence);
        }
        else
        {
            Assert.Equal(AiDrawingWriteStatus.LimitExceeded,r.Status);Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(historical,File.ReadAllBytes(AuditFile));
        }
        RecordPublished(r); AssertNoExchangeFiles();
    }

    private void RecordPublished(AiDrawingWriteResult result)
    {
        string FileState(string p) => File.Exists(p)?$"{new FileInfo(p).Length}B {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)))}":"absent";
        _output.WriteLine($"status={result.Status}, revision={result.CurrentRevision}, D={FileState(DocumentFile)}, L={FileState(AuditFile)}");
    }

    [Theory]
    [InlineData(false,-1)] [InlineData(false,0)] [InlineData(false,1)] [InlineData(true,-1)] [InlineData(true,0)] [InlineData(true,1)]
    public async Task UserDecisionDocumentCapacityExact(bool adopt,int offset)
    {
        using var svc=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        Guid? user=adopt?new Guid("22222222-2222-2222-2222-222222222222"):null;
        var decision=adopt?AiDrawingAdoptionStatus.Adopted:AiDrawingAdoptionStatus.Rejected;
        byte[] PreviewDecision(AiDrawingWriteOperation input)
        {
            var decided=new AiDrawingRecord(input.ObjectId,DrawingOwnerKind.Ai,input.TypeName!,PanelKey.Main,DrawingCoordinateKind.UtcTime,
                input.Points,input.StyleAndParameters,input.Evidence!,decision,user,Now);
            var state=new AiDrawingDocumentState(1,new DrawingDocumentKey("MSFT",TimeframeType.Daily),2,
                new[]{new AiDrawingContextState(DrawingContextNames.Standard,new[]{decided})});
            return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state,DrawingDocumentJsonOptions.Create());
        }
        var seed=FixtureOperation();
        int growth=PreviewDecision(seed).Length-PreviewDocument(seed,1).Length;
        var sized=SizedOperation(AiDrawingLimits.MaxFileBytes+offset-growth,1);
        byte[] candidate=PreviewDecision(sized);Assert.Equal(AiDrawingLimits.MaxFileBytes+offset,candidate.Length);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(svc,0,sized)).Status);
        byte[] d=File.ReadAllBytes(DocumentFile),l=File.ReadAllBytes(AuditFile);
        var result=await svc.RecordUserDecisionAsync("MSFT",TimeFrame.D1,DrawingContextNames.Standard,StableId,decision,user);
        if(offset<=0)
        { Assert.Equal(AiDrawingWriteStatus.Succeeded,result.Status);Assert.Equal(candidate,File.ReadAllBytes(DocumentFile));Assert.Equal(2,(await svc.ReadAuditAsync("MSFT",TimeFrame.D1)).Count); }
        else
        { Assert.Equal(AiDrawingWriteStatus.LimitExceeded,result.Status);Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(l,File.ReadAllBytes(AuditFile)); }
        RecordPublished(result);AssertNoExchangeFiles();
    }

    [Fact]
    public async Task ExplicitPurgeCanBeFirstWriterToRecoverAndMustNotAdvanceRevision()
    {
        using var source=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        var op=FixtureOperation();await Apply(source,0,op);
        byte[] d=File.ReadAllBytes(DocumentFile),l=File.ReadAllBytes(AuditFile);
        var update=op with{Kind=AiDrawingOperationKind.Update};await Apply(source,1,update);
        byte[] successorD=File.ReadAllBytes(DocumentFile),successorL=File.ReadAllBytes(AuditFile);
        // Snapshot immediately after both replacements and before marker removal.
        File.WriteAllBytes(DocumentFile+".bak",d);File.WriteAllBytes(AuditFile+".bak",l);
        File.WriteAllText(DocumentFile+".swap","1|"+Path.GetFileName(DocumentFile)+"\n1|"+Path.GetFileName(AuditFile)+"\n",new System.Text.UTF8Encoding(false));
        using var resumed=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        Assert.Equal(0,await resumed.PurgeAuditAsync("MSFT",TimeFrame.D1,1,0));
        Assert.Equal(d,File.ReadAllBytes(DocumentFile));Assert.Equal(l,File.ReadAllBytes(AuditFile));AssertNoExchangeFiles();
        var retry=await Apply(resumed,1,update);Assert.Equal(AiDrawingWriteStatus.Succeeded,retry.Status);
        Assert.Equal(successorD,File.ReadAllBytes(DocumentFile));Assert.Equal(successorL,File.ReadAllBytes(AuditFile));RecordPublished(retry);
    }

    [Theory]
    [InlineData(0)] [InlineData(5)]
    public async Task OpenReadSnapshot_DoesNotPreventCommitAndReturnsPinnedOldPair(int limit)
    {
        var op=FixtureOperation();using var writer=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(writer,0,op)).Status);
        using var entered=new ManualResetEventSlim();using var resume=new ManualResetEventSlim();
        using var reader=new AiDrawingWriteService(_aiDir){ObserveRead=p=>{
            if (p!=AiDrawingWriteService.ReadPoint.PairCaptured) return;
            entered.Set();if(!resume.Wait(TimeSpan.FromSeconds(12))) throw new TimeoutException();
        }};
        var read=Task.Run(()=>reader.ReadSnapshotAsync("MSFT",TimeFrame.D1,limit));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(12)));
            var result=await Apply(writer,1,op with{Kind=AiDrawingOperationKind.Update});
            Assert.Equal(AiDrawingWriteStatus.Succeeded,result.Status);RecordPublished(result);
        }
        finally {resume.Set();}
        var old=await read;Assert.Equal(1,old.Document!.Revision);Assert.Equal(limit==0?0:1,old.Audit.Count);
        if(limit>0) Assert.Equal(1,old.Audit[^1].AfterRevision);
        var live=await writer.ReadSnapshotAsync("MSFT",TimeFrame.D1,5);
        Assert.Equal(2,live.Document!.Revision);Assert.Equal(2,live.Audit[^1].AfterRevision);AssertNoExchangeFiles();
    }

    [Theory]
    [InlineData(0)] [InlineData(5)]
    public async Task OpenReadSnapshot_RejectsAbortedImageAfterSameRevisionRetry(int limit)
    {
        if(!OperatingSystem.IsWindows()) return; // Unix capture is serialized before any handle is selected.
        using var clean=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        var op=FixtureOperation();Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(clean,0,op)).Status);
        var intermediate=op with{Kind=AiDrawingOperationKind.Update,Evidence=op.Evidence! with{Reason="aborted"}};
        var successor=intermediate with{Evidence=op.Evidence! with{Reason="committed"}};
        using var opened=new ManualResetEventSlim();using var rollback=new ManualResetEventSlim();
        using var failing=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now,ObserveExchange=p=>{
            if (p!=AiDrawingWriteService.ExchangePoint.DocumentInstalled) return;
            opened.Set();if(!rollback.Wait(TimeSpan.FromSeconds(12))) throw new TimeoutException();
            throw new IOException("undo the first revision 2");
        }};
        Task<AiDrawingWriteResult>? failed=null;
        using var reader=new AiDrawingWriteService(_aiDir){ObserveRead=p=>{
            if(p==AiDrawingWriteService.ReadPoint.BeforeDocumentOpen)
            {
                failed=Task.Run(()=>Apply(failing,1,intermediate));
                Assert.True(opened.Wait(TimeSpan.FromSeconds(12)));
            }
            else if(p==AiDrawingWriteService.ReadPoint.DocumentOpened)
            {
                rollback.Set();Assert.Equal(AiDrawingWriteStatus.Unavailable,failed!.WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult().Status);
                var accepted=Apply(clean,1,successor).WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult();
                Assert.Equal(AiDrawingWriteStatus.Succeeded,accepted.Status);RecordPublished(accepted);
            }
        }};
        try
        {
            await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(()=>reader.ReadSnapshotAsync("MSFT",TimeFrame.D1,limit));
        } finally {rollback.Set();}
        var final=await clean.ReadSnapshotAsync("MSFT",TimeFrame.D1,5);
        Assert.Equal(2,final.Document!.Revision);Assert.Equal("committed",final.Document.Contexts[0].Objects[0].Evidence.Reason);
        Assert.Equal(2,final.Audit.Count);Assert.Equal("committed",final.Audit[^1].Reason);AssertNoExchangeFiles();
    }

    [Theory]
    [InlineData("corrupt")] [InlineData("unknown")] [InlineData("missing")]
    public async Task UnknownRecoveryEvidence_WriterRejectsAndPreservesEveryByte(string fault)
    {
        var op=FixtureOperation();using var writer=new AiDrawingWriteService(_aiDir){UtcNowProvider=()=>Now};
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await Apply(writer,0,op)).Status);
        byte[] marker=System.Text.Encoding.UTF8.GetBytes("1|"+Path.GetFileName(DocumentFile)+"\n1|"+Path.GetFileName(AuditFile)+"\n");
        File.WriteAllBytes(DocumentFile+".bak",File.ReadAllBytes(DocumentFile));
        if(fault!="missing") File.WriteAllBytes(AuditFile+".bak",File.ReadAllBytes(AuditFile));
        if(fault=="corrupt") marker[0]=0xff;
        if(fault=="unknown") marker[2]=(byte)'X';
        File.WriteAllBytes(DocumentFile+".swap",marker);
        string[] Inventory()
        {
            var files=Directory.GetFiles(_aiDir,"*",SearchOption.AllDirectories);Array.Sort(files,StringComparer.Ordinal);
            return Array.ConvertAll(files,f=>Path.GetRelativePath(_aiDir,f)+"="+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
        }
        var before=Inventory();var result=await Apply(writer,1,op with{Kind=AiDrawingOperationKind.Update});
        Assert.Equal(AiDrawingWriteStatus.Unavailable,result.Status);
        Assert.Equal(before,Inventory());
        _output.WriteLine($"{fault}: {result.ErrorCode}; unchanged "+string.Join(";",before));
    }

    private static AiEvidenceMetadata MakeEvidence(DateOnly? asOf = null)
        => new("ai-test", "Support level test", new[] { "ref-1" }, asOf, false, DateTime.UtcNow, DateTime.UtcNow);

    [Fact]
    public async Task PendingSwap_ReadsNeverReturnAbsentOrModifyEvidence()
    {
        string path = Path.Combine(_aiDir, "MSFT.Daily.ai.json.swap");
        byte[] marker = System.Text.Encoding.UTF8.GetBytes("0|MSFT.Daily.ai.json\n0|MSFT.Daily.audit.jsonl\n");
        await File.WriteAllBytesAsync(path, marker);
        using var service = new AiDrawingWriteService(_aiDir);
        await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(() => service.ReadDocumentAsync("MSFT", TimeFrame.D1));
        await Assert.ThrowsAsync<StockAnalyzer.Core.ReadOnly.DataUnavailableException>(() => service.ReadAuditAsync("MSFT", TimeFrame.D1));
        Assert.Equal(marker, await File.ReadAllBytesAsync(path));
        Assert.Equal(new[] { path }, Directory.GetFileSystemEntries(_aiDir));
    }

    [Fact]
    public async Task AuditFailure_DoesNotPublishNewRevisionOrObjects()
    {
        using var service = new AiDrawingWriteService(_aiDir);
        var op = new AiDrawingWriteOperation(AiDrawingOperationKind.Create, Guid.NewGuid(),
            DrawingValueCatalog.HorizontalLineName, PanelKey.Main, DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 120m) },
            null, MakeEvidence());
        // A file occupies the audit directory name; the normal audit destination cannot be opened.
        string auditDirectory = Path.Combine(_aiDir, AiDrawingFileNames.AuditSubfolderName);
        await File.WriteAllTextAsync(auditDirectory, "keep-original");
        try
        {
            var result = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { op });
            Assert.NotEqual(AiDrawingWriteStatus.Succeeded, result.Status);
        }
        catch (IOException) { }
        Assert.False(File.Exists(Path.Combine(_aiDir, "MSFT.Daily.ai.json")));
        Assert.Equal("keep-original", await File.ReadAllTextAsync(auditDirectory));
        Assert.Equal(new[] { auditDirectory }, Directory.GetFileSystemEntries(_aiDir));
    }

    [Fact]
    public async Task CreateUpdateDelete_EnforcesExpectedRevisionCasAndLeavesUserDrawingsUntouched()
    {
        string userFile = Path.Combine(_userDir, "MSFT.Daily.json");
        byte[] userBytesBefore = System.Text.Encoding.UTF8.GetBytes("{\"version\":2,\"user\":\"untouched\"}");
        await File.WriteAllBytesAsync(userFile, userBytesBefore);

        using var service = new AiDrawingWriteService(_aiDir);
        Guid id1 = Guid.NewGuid();

        var createOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            id1,
            DrawingValueCatalog.HorizontalLineName,
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 420.5m) },
            new Dictionary<string, object?> { ["color"] = "#FF00AA" },
            MakeEvidence());

        AiDrawingWriteResult created = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { createOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, created.Status);
        Assert.Equal(1, created.CurrentRevision);
        Assert.Equal(new[] { id1 }, created.AffectedObjectIds);

        // Stale revision fails with Conflict
        var updateOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Update,
            id1,
            Points: new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 425.0m) },
            Evidence: MakeEvidence());

        AiDrawingWriteResult stale = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { updateOp });
        Assert.Equal(AiDrawingWriteStatus.Conflict, stale.Status);
        Assert.Equal(1, stale.CurrentRevision);

        // Correct revision succeeds
        AiDrawingWriteResult updated = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 1, "Mcp", new[] { updateOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, updated.Status);
        Assert.Equal(2, updated.CurrentRevision);

        // Delete succeeds
        var deleteOp = new AiDrawingWriteOperation(AiDrawingOperationKind.Delete, id1, Evidence: MakeEvidence());
        AiDrawingWriteResult deleted = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 2, "Mcp", new[] { deleteOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, deleted.Status);
        Assert.Equal(3, deleted.CurrentRevision);

        AiDrawingDocumentState? doc = await service.ReadDocumentAsync("MSFT", TimeFrame.D1);
        Assert.NotNull(doc);
        Assert.Empty(doc!.Contexts[0].Objects);

        IReadOnlyList<AiDrawingAuditEntry> audit = await service.ReadAuditAsync("MSFT", TimeFrame.D1);
        Assert.Equal(3, audit.Count);
        Assert.Equal(new[] { "Create", "Update", "Delete" }, new[] { audit[0].Operation, audit[1].Operation, audit[2].Operation });

        // Exact byte-for-byte proof user drawings untouched
        byte[] userBytesAfter = await File.ReadAllBytesAsync(userFile);
        Assert.Equal(userBytesBefore, userBytesAfter);
    }

    [Fact]
    public async Task RejectsUserOwnerClaim_SyntheticSymbols_AndCorruptFilesWithoutOverwriting()
    {
        using var service = new AiDrawingWriteService(_aiDir);
        Guid id = Guid.NewGuid();

        var userClaim = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            id,
            DrawingValueCatalog.HorizontalLineName,
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 100m) },
            null,
            MakeEvidence(),
            RequestedOwner: DrawingOwnerKind.User);

        AiDrawingWriteResult denied = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { userClaim });
        Assert.Equal(AiDrawingWriteStatus.PermissionDenied, denied.Status);

        var validOp = userClaim with { RequestedOwner = null };
        AiDrawingWriteResult syntheticDenied = await service.ApplyBatchAsync("7203-T - 7267-T", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { validOp });
        Assert.Equal(AiDrawingWriteStatus.PermissionDenied, syntheticDenied.Status);

        // Corrupt file must fail with Unavailable and keep exact corrupt bytes
        string aiFile = Path.Combine(_aiDir, "MSFT.Daily.ai.json");
        byte[] corruptBytes = System.Text.Encoding.UTF8.GetBytes("{corrupt json");
        await File.WriteAllBytesAsync(aiFile, corruptBytes);

        AiDrawingWriteResult unavailable = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { validOp });
        Assert.Equal(AiDrawingWriteStatus.Unavailable, unavailable.Status);
        Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(aiFile));
    }

    [Fact]
    public async Task MarksRetrospectiveWhenAfterAsOf_AndGuardsConcurrentContentionAndCancellation()
    {
        using var shortTimeoutService = new AiDrawingWriteService(_aiDir) { LockTimeoutMs = 150 };
        string lockPath = Path.Combine(_aiDir, "MSFT.Daily.ai.json.lock");
        using (var heldLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var op = new AiDrawingWriteOperation(
                AiDrawingOperationKind.Create,
                Guid.NewGuid(),
                DrawingValueCatalog.HorizontalLineName,
                PanelKey.Main,
                DrawingCoordinateKind.UtcTime,
                new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 200m) },
                null,
                MakeEvidence(new DateOnly(2026, 1, 15)));

            AiDrawingWriteResult busy = await shortTimeoutService.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { op });
            Assert.Equal(AiDrawingWriteStatus.Busy, busy.Status);
        }

        // Retrospective AsOf detection
        using var service = new AiDrawingWriteService(_aiDir);
        var retroOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            Guid.NewGuid(),
            DrawingValueCatalog.HorizontalLineName,
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 200m) },
            null,
            MakeEvidence(new DateOnly(2026, 1, 15)));

        AiDrawingWriteResult retroResult = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { retroOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, retroResult.Status);
        Assert.True(retroResult.IsRetrospective);

        // Pre-swap cancellation leaves existing document byte-identical
        string aiFile = Path.Combine(_aiDir, "MSFT.Daily.ai.json");
        byte[] beforeCancel = await File.ReadAllBytesAsync(aiFile);
        using var cts = new CancellationTokenSource();
        using var cancellingService = new AiDrawingWriteService(_aiDir)
        {
            BeforeAtomicSwap = () => cts.Cancel(),
        };

        var op2 = retroOp with { ObjectId = Guid.NewGuid() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancellingService.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 1, "Mcp", new[] { op2 }, cancellationToken: cts.Token));
        Assert.Equal(beforeCancel, await File.ReadAllBytesAsync(aiFile));
    }
}

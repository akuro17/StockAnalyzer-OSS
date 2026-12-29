using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services.Drawing;

/// <summary>
/// Revision guard of ChartDrawingRepository (stale-tab overwrite protection): accepted saves advance the
/// revision, a save based on an outdated revision leaves the file untouched and keeps a .conflict backup,
/// and Load waits for accepted-but-unwritten saves.
/// </summary>
[Collection("ReadOnlyDataRoot")]
public class ChartDrawingRepositoryRevisionTests : IClassFixture<IsolatedUiDataRootFixture>, IDisposable
{
    private const string TestTicker = "ZZTEST-CHARTREVISION";
    private static readonly TimeframeType Timeframe = TimeframeType.Daily;

    private static string FilePath()
    {
        var dir = PathDiscovery.ResolveDataPath(null, "Data/Drawings");
        return Path.Combine(dir, $"{TestTicker}.{Timeframe}.json");
    }

    public void Dispose()
    {
        foreach (var path in new[] { FilePath(), FilePath() + ChartDrawingRepository.ConflictFileSuffix, FilePath() + ".tmp", FilePath() + ".conflict.tmp" })
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static ChartDrawingPayload PayloadWithLines(int count)
    {
        var lines = new List<IChartObject>();
        for (int i = 0; i < count; i++)
        {
            lines.Add(new TrendLineObject(
                new ChartPoint(new DateTime(2024, 1, 1), 10m + i),
                new ChartPoint(new DateTime(2024, 1, 2), 12m + i)));
        }
        return new ChartDrawingPayload
        {
            Objects = new Dictionary<ChartDrawingContextType, List<IChartObject>> { [ChartDrawingContextType.Standard] = lines }
        };
    }

    private static int PersistedCount(ChartDrawingRepository repo) =>
        repo.LoadPayload(TestTicker, Timeframe)?.Objects.GetValueOrDefault(ChartDrawingContextType.Standard)?.Count ?? 0;

    [Theory][InlineData("user-content")][InlineData("ai-revision")][InlineData("cancel")][InlineData("local-revision")]
    public async Task GroupQueue_FailedBasesLeaveThreeImagesAndRevisionUntouched(string fault)
    {
        string symbol="XG"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var repo=new ChartDrawingRepository();Assert.True(repo.TryResolveDocumentPath(symbol,Timeframe,out var u));
        string root=Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException("Isolated root required.");
        Assert.StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,Path.GetFullPath(u),StringComparison.OrdinalIgnoreCase);
        var key=new DrawingDocumentKey(symbol,Timeframe);
        var aiDir=Path.Combine(Path.GetDirectoryName(u)!,"AI");
        using var ai=new Core.Services.Drawing.AiDrawingWriteService(aiDir);
        var leaf=Guid.NewGuid();var group=Guid.NewGuid();var epoch=DateTime.UtcNow;
        var txt=DrawingDeclaration.CaptureText(DrawingStoredPoint.CreateViewportNormalized(.3m,.5m),"fixture",new());
        var decl=new DrawingDeclaration("group",System.Text.Json.JsonSerializer.SerializeToElement(new {name="G",domain="NormalizedScreenOverlay",
            transform=new{pivotX=0,pivotY=0,translateX=0,translateY=0,rotationDeg=0,scaleX=1,scaleY=1},children=new[]{new {childId=leaf,isSubgroup=false,domain="NormalizedScreenOverlay"}}}));
        AiDrawingWriteOperation Op(Guid id,DrawingDeclaration dec)=>new(AiDrawingOperationKind.Create,id,TypeName:dec.TypeName,Evidence:new("fixture","queue",Array.Empty<string>(),null,false,epoch,epoch),Declaration:dec);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await ai.ApplyBatchAsync(symbol,TimeFrame.D1,"Standard",0,"Mcp",new[]{Op(leaf,txt),Op(group,decl)})).Status);
        var doc=await ai.ReadDocumentAsync(symbol,TimeFrame.D1);var draft=AiDrawingGroupGraph.Draft(doc!,"Standard",group,Array.Empty<Guid>(),epoch);
        if(fault=="ai-revision")Assert.Equal(AiDrawingWriteStatus.Succeeded,(await ai.ApplyBatchAsync(symbol,TimeFrame.D1,"Standard",1,"Mcp",new[]{Op(Guid.NewGuid(),txt)})).Status);
        if(fault=="user-content")File.WriteAllText(u,"external bytes");
        var paths=new[]{u,Path.Combine(aiDir,symbol+".Daily.ai.json"),Path.Combine(aiDir,"audit",symbol+".Daily.audit.jsonl")};
        string?[] Before()=>paths.Select(p=>File.Exists(p)?Convert.ToBase64String(File.ReadAllBytes(p)):null).ToArray();
        var before=Before();
        await Assert.ThrowsAnyAsync<Exception>(async()=>await repo.CommitGroup(key,fault=="local-revision"?1:0,
            Task.FromResult(GroupAdoptionFileTransaction.Image.Missing),new(2,key,1,null),draft,ai,null,new System.Threading.CancellationToken(fault=="cancel")));
        Assert.Equal(before,Before());Assert.Equal(0,repo.GetRevision(symbol,Timeframe));Assert.False(File.Exists(u+".group-adopt.swap"));
    }

    [Fact]
    public async Task SavePayloadIfCurrent_MatchingRevision_IsAcceptedAndAdvancesRevision()
    {
        var repo = new ChartDrawingRepository();
        var baseRevision = repo.GetRevision(TestTicker, Timeframe);

        var outcome = repo.SavePayloadIfCurrent(TestTicker, Timeframe, PayloadWithLines(1), baseRevision);
        await outcome.Completion;

        Assert.True(outcome.IsAccepted);
        Assert.Equal(baseRevision + 1, outcome.Revision);
        Assert.Equal(outcome.Revision, repo.GetRevision(TestTicker, Timeframe));
        Assert.Equal(1, PersistedCount(repo));
    }

    [Fact]
    public async Task SavePayloadIfCurrent_StaleRevision_KeepsFileAndPreservesRejectedPayloadAsConflict()
    {
        var repo = new ChartDrawingRepository();
        var baseRevision = repo.GetRevision(TestTicker, Timeframe);

        await repo.SavePayloadIfCurrent(TestTicker, Timeframe, PayloadWithLines(1), baseRevision).Completion; // tab A
        var stale = repo.SavePayloadIfCurrent(TestTicker, Timeframe, PayloadWithLines(2), baseRevision);      // tab B, same base
        await stale.Completion;

        Assert.False(stale.IsAccepted);
        Assert.Equal(baseRevision + 1, stale.Revision);
        Assert.Equal(baseRevision + 1, repo.GetRevision(TestTicker, Timeframe));
        Assert.Equal(1, PersistedCount(repo));
        Assert.True(File.Exists(FilePath() + ChartDrawingRepository.ConflictFileSuffix));
    }

    [Fact]
    public void LoadPayload_ReportsRevisionAndWaitsForAcceptedWrites()
    {
        var repo = new ChartDrawingRepository();
        var baseRevision = repo.GetRevision(TestTicker, Timeframe);

        var outcome = repo.SavePayloadIfCurrent(TestTicker, Timeframe, PayloadWithLines(3), baseRevision);
        // No await: the accepted write may still be pending; Load must not miss it.
        var payload = repo.LoadPayload(TestTicker, Timeframe, out var revision);

        Assert.True(outcome.IsAccepted);
        Assert.Equal(outcome.Revision, revision);
        Assert.NotNull(payload);
        Assert.Equal(3, payload!.Objects[ChartDrawingContextType.Standard].Count);
    }

    [Fact]
    public async Task UnconditionalSave_AdvancesRevision_SoGuardedTabsSeeThemselvesStale()
    {
        var repo = new ChartDrawingRepository();
        var baseRevision = repo.GetRevision(TestTicker, Timeframe);

        await repo.SavePayloadAsync(TestTicker, Timeframe, PayloadWithLines(1));

        Assert.NotEqual(baseRevision, repo.GetRevision(TestTicker, Timeframe));
        var path = FilePath();
        var original = File.ReadAllBytes(path);
        var rejected = PayloadWithLines(2);
        var stale = repo.SavePayloadIfCurrent(TestTicker, Timeframe, rejected, baseRevision);
        await stale.Completion;

        Assert.False(stale.IsAccepted);
        Assert.Equal(original, File.ReadAllBytes(path));
        using var conflict = JsonDocument.Parse(File.ReadAllBytes(path + ChartDrawingRepository.ConflictFileSuffix));
        var lines = conflict.RootElement.GetProperty(nameof(ChartDrawingPayload.Objects)).GetProperty(nameof(ChartDrawingContextType.Standard));
        var expected = rejected.Objects[ChartDrawingContextType.Standard];
        Assert.Equal(expected.Count, lines.GetArrayLength());
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(nameof(TrendLineObject), lines[i].GetProperty("$type").GetString());
            Assert.Equal(expected[i].Points.ToArray(), lines[i].GetProperty("points").Deserialize<ChartPoint[]>());
        }
    }

    [Fact]
    public async Task QueuedSaves_ReachDiskInAcceptanceOrder()
    {
        var repo = new ChartDrawingRepository();
        var revision = repo.GetRevision(TestTicker, Timeframe);

        Task last = Task.CompletedTask;
        for (int count = 1; count <= 5; count++)
        {
            var outcome = repo.SavePayloadIfCurrent(TestTicker, Timeframe, PayloadWithLines(count), revision);
            Assert.True(outcome.IsAccepted);
            revision = outcome.Revision;
            last = outcome.Completion;
        }
        await last;

        Assert.Equal(5, PersistedCount(repo));
    }
}

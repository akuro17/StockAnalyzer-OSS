using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Services.Drawing;

/// <summary>
/// Result of an explicit user adoption or rejection of an AI-owned drawing proposal.
/// </summary>
public sealed record AiDrawingAdoptionOutcome(
    bool IsSuccess,
    Guid? AdoptedUserObjectId,
    AdoptionLineage? Lineage,
    long AiDocumentRevision,
    string? ErrorMessage = null);

/// <summary>
/// Handles explicit GUI user adoption/rejection of AI-proposed drawings.
/// Adoption creates an independent user-owned copy in <see cref="ChartObjectManager"/> with immutable
/// <see cref="AdoptionLineage"/> so subsequent AI commands can never mutate the adopted user object.
/// </summary>
public sealed class AiDrawingAdoptionService
{
    private readonly IAiDrawingWriteService _aiWriteService;

    internal Func<Type,IChartObject> CreateCopy { get; init; } = ChartObjectInstanceFactory.Create;
    private readonly IDispatcherService _dispatcher;
    private readonly ILogger<AiDrawingAdoptionService> _logger;

    public AiDrawingAdoptionService(IAiDrawingWriteService aiWriteService)
        : this(aiWriteService,new DispatcherService()) { }

    public AiDrawingAdoptionService(IAiDrawingWriteService aiWriteService, IDispatcherService dispatcher,
        ILogger<AiDrawingAdoptionService>? logger = null)
    {
        _aiWriteService = aiWriteService ?? throw new ArgumentNullException(nameof(aiWriteService));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logger = logger ?? NullLogger<AiDrawingAdoptionService>.Instance;
    }

    private Task OnUi(Action action)
    {
        if (_dispatcher.CheckAccess()) { action(); return Task.CompletedTask; }
        return _dispatcher.PostAsync(() => { _dispatcher.VerifyAccess(); action(); return Task.CompletedTask; });
    }
    public Task<AiDrawingAdoptionOutcome> AdoptToUserLayerAsync(string symbol, TimeFrame timeFrame, string contextName,
        Guid aiObjectId, ChartObjectManager userObjectManager, SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default) =>
        AdoptCoreAsync(symbol,timeFrame,contextName,aiObjectId,userObjectManager,snapshot,cancellationToken,null);

    internal Task<AiDrawingAdoptionOutcome> AdoptToUserLayerAsync(string symbol, TimeFrame timeFrame, string contextName,
        Guid aiObjectId, ChartObjectManager userObjectManager, long expectedSourceRevision,
        SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default) =>
        AdoptCoreAsync(symbol,timeFrame,contextName,aiObjectId,userObjectManager,snapshot,cancellationToken,expectedSourceRevision);

    private async Task<AiDrawingAdoptionOutcome> AdoptCoreAsync(
        string symbol, TimeFrame timeFrame, string contextName, Guid aiObjectId, ChartObjectManager userObjectManager,
        SymbolLookupSnapshot? snapshot, CancellationToken cancellationToken, long? expectedSourceRevision)
    {
        ArgumentNullException.ThrowIfNull(userObjectManager);

        long userRevision = 0;
        ChartDrawingContextType destination = default;
        await OnUi(() => { destination = userObjectManager.CurrentContext; userRevision = userObjectManager.Revision; }).ConfigureAwait(false);
        if (!string.Equals(contextName,destination.ToString(),StringComparison.Ordinal))
            return new(false,null,null,0,"The active user drawing context differs from the proposal context.");

        AiDrawingDocumentState? doc = await _aiWriteService.ReadDocumentAsync(symbol, timeFrame, snapshot, cancellationToken).ConfigureAwait(false);
        if (doc is null)
        {
            return new AiDrawingAdoptionOutcome(false, null, null, 0, "AI drawing document not found.");
        }

        if (expectedSourceRevision.HasValue && expectedSourceRevision.Value!=doc.Revision)
            return new(false,null,null,doc.Revision,"The proposal changed. Read it again before adoption.");

        AiDrawingRecord? target = FindRecord(doc, contextName, aiObjectId);
        if (target is null)
        {
            return new AiDrawingAdoptionOutcome(false, null, null, doc.Revision, $"AI object '{aiObjectId}' not found.");
        }

        if (target.Owner != DrawingOwnerKind.Ai)
        {
            return new AiDrawingAdoptionOutcome(false, null, null, doc.Revision, "Target object is not AI-owned.");
        }

        if (target.AdoptionStatus != AiDrawingAdoptionStatus.Pending)
        {
            return new AiDrawingAdoptionOutcome(false, target.AdoptedUserObjectId, null, doc.Revision, "AI object is no longer pending.");
        }

        if(target.Declaration?.Key=="group")
            return await AdoptGroup(doc,contextName,aiObjectId,userObjectManager,destination,userRevision,snapshot,cancellationToken).ConfigureAwait(false);

        Type? concreteType = target.Declaration is { } typed ? DrawingDocumentCodec.DeclarationType(typed) : ChartObjectTypeRegistry.Resolve(target.TypeName);
        if (concreteType is null)
        {
            return new AiDrawingAdoptionOutcome(false, null, null, doc.Revision, $"Unknown chart object type '{target.TypeName}'.");
        }

        IChartObject? copy = null;
        bool transferred = false;
        long? committedRevision = null;
        ChartObjectManager.AdoptionLease? lease = null;
        string? failure = null;
        async Task<string?> Rollback()
        {
            string? inconsistency = null;
            await OnUi(() =>
            {
                try
                {
                    // A batch suppresses callbacks until after RemoveObject has retired its object.
                    using var batch = userObjectManager.BeginBatch();
                    if (lease is null || !lease.RemoveTransferred())
                        inconsistency = "Adoption rollback failed: the manager did not remove the transferred user copy.";
                }
                catch (Exception ex) { inconsistency = $"Adoption rollback could not be confirmed: {ex.Message}"; }
                if (inconsistency is not null) _logger.LogError("{Inconsistency} AI={AiId}, user={UserId}",inconsistency,aiObjectId,copy!.Id);
            }).ConfigureAwait(false);
            return inconsistency;
        }

        try
        {
            await OnUi(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (userObjectManager.CurrentContext != destination || userObjectManager.Revision != userRevision)
                { failure = "The active drawing context changed before adoption."; return; }
                lease=userObjectManager.TryBeginAdoption(doc.Key,destination,userRevision,cancellationToken);
                if (lease is null) { failure="The destination tab, key or edit owner is no longer available.";return; }
                copy = CreateCopy(concreteType);
                lease.Copy=copy;
                try
                {
                    if (target.Declaration is { } d) DrawingDocumentCodec.RestoreDeclaration(copy,d);
                    else
                    {
                        copy.Points.Clear();
                        foreach (DrawingStoredPoint point in target.Points)
                            copy.Points.Add(DrawingDocumentCodec.ConvertStoredToChartPoint(point,target.CoordinateKind));
                        DrawingDocumentCodec.ApplyParameters(copy,concreteType,target.StyleAndParameters);
                    }
                    copy.PanelIndex=target.Panel.Kind == PanelKind.Main ? -1 : (target.Panel.OverlayPanelId ?? -1);
                    // A throwing event subscriber cannot hide a successful ownership transfer.
                    using var batch = userObjectManager.BeginBatch();
                    transferred=userObjectManager.AddObject(copy);
                    if (!transferred) failure = "The manager refused the adopted copy.";
                }
                finally
                {
                    if (!transferred && copy is IDisposable disposable) disposable.Dispose();
                }
            }).ConfigureAwait(false);
            if (!transferred) return new(false,null,null,doc.Revision,failure);

            // GUI decisions race with AI writes and with decisions from other windows. The key, original
            // revision, current owner and Pending status are checked together under the disk write lock.
            bool stillRegistered = false;
            await OnUi(()=>stillRegistered=lease!.IsRegistered).ConfigureAwait(false);
            if (!stillRegistered) return new(false,null,null,doc.Revision,await Rollback().ConfigureAwait(false) ?? "User context changed during adoption.");

            var writeResult = await _aiWriteService.RecordUserDecisionAtRevisionAsync(
                symbol,timeFrame,contextName,aiObjectId,AiDrawingAdoptionStatus.Adopted,copy!.Id,
                doc.Revision,snapshot,lease!.Token).ConfigureAwait(false);
            if (writeResult.Status != AiDrawingWriteStatus.Succeeded)
            {
                string? rollbackFailure = await Rollback().ConfigureAwait(false);
                return new(false,null,null,writeResult.CurrentRevision,rollbackFailure ?? writeResult.Message);
            }

            committedRevision=writeResult.CurrentRevision;
            var lineage=writeResult.CommittedLineage;
            if(lineage is null || lineage.SourceAiObjectId!=aiObjectId || lineage.SourceAiRevision!=doc.Revision ||
                lineage.AdoptedUserObjectId!=copy!.Id)
                return new(false,copy?.Id,null,writeResult.CurrentRevision,"The AI decision committed, but adoption lineage could not be confirmed.");
            Task persistence=Task.CompletedTask;
            await OnUi(() =>
            {
                stillRegistered=lease!.IsRegistered;
                if(stillRegistered)
                {
                    if(target.Declaration is not null) DrawingDocumentCodec.AttachLineage(copy,copy.Id,lineage);
                    persistence=lease.PersistAccepted();
                }
            }).ConfigureAwait(false);
            if(stillRegistered) await persistence.ConfigureAwait(false);
            await OnUi(()=>stillRegistered=stillRegistered && lease!.IsRegistered).ConfigureAwait(false);
            if(!stillRegistered)
                return new(false,copy.Id,null,writeResult.CurrentRevision,"The AI decision committed, but the user copy could not be confirmed.");
            return new(true,copy.Id,lineage,writeResult.CurrentRevision);
        }
        catch (Exception ex)
        {
            if (committedRevision.HasValue)
                return new(false,copy?.Id,null,committedRevision.Value,$"The AI decision committed; user persistence could not be confirmed: {ex.Message}");
            string? rollbackFailure = transferred ? await Rollback().ConfigureAwait(false) : null;
            if (rollbackFailure is not null) return new(false,null,null,doc.Revision,rollbackFailure);
            if (ex is OperationCanceledException) throw;
            return new(false,null,null,doc.Revision,$"Adoption failed: {ex.Message}");
        }
        finally
        {
            if(lease is not null) await OnUi(lease.Dispose).ConfigureAwait(false);
        }
    }
    private async Task<AiDrawingAdoptionOutcome> AdoptGroup(AiDrawingDocumentState doc,string context,Guid root,ChartObjectManager manager,
        ChartDrawingContextType destination,long baseRevision,SymbolLookupSnapshot? snapshot,CancellationToken ct)
    {
        if(_aiWriteService is not Core.Services.Drawing.AiDrawingWriteService ai)
            return new(false,null,null,doc.Revision,"Group adoption needs a verified file-backed owner.");
        ChartObjectManager.AdoptionLease? lease=null;
        MaterializedDrawingDocument? staged=null;
        AiDrawingGroupGraph.AdoptionDraft? draft=null;
        DrawingDocumentState candidate=default;
        Task<ChartDrawingRepository.GroupCommit>? commit=null;
        bool durable=false;
        try
        {
            await OnUi(()=>
            {
                ct.ThrowIfCancellationRequested();
                lease=manager.TryBeginAdoption(doc.Key,destination,baseRevision,ct,group:true);
                var host=lease?.Group??throw new InvalidOperationException("The actual user drawing destination is unavailable.");
                var old=host.Capture();
                var occupied=old.Contexts.SelectMany(c=>c.Objects.Select(o=>o.ObjectId).Concat(c.Layers.Select(l=>l.LayerId))
                    .Concat(c.TransformedGroups?.Select(g=>g.Group.GroupId)??Enumerable.Empty<Guid>()));
                draft=AiDrawingGroupGraph.Draft(doc,context,root,occupied,ai.UtcNowProvider());
                var contexts=old.Contexts.ToList();
                int index=contexts.FindIndex(c=>c.ContextName==context);
                var current=index<0?new DrawingContextState(context,null,null):contexts[index];
                var leaves=current.Objects.ToList();
                var layers=current.Layers.ToList();
                var groups=current.TransformedGroups?.ToList()??new();
                foreach(var r in draft.Ordered)
                {
                    var id=draft.Ids[r.ObjectId];
                    if(r.Declaration?.GroupTemplate is not null)
                    {
                        var g=r.Declaration.GroupRecord(r.ObjectId);
                        groups.Add(new(g with{GroupId=id,Owner=DrawingOwnerKind.User,Children=g.Children.Select(ch=>
                            ch with{ChildId=draft.Ids[ch.ChildId],Owner=DrawingOwnerKind.User}).ToArray()},draft.Origin(r.ObjectId)));
                        continue;
                    }
                    var type=r.Declaration is {} decl?DrawingDocumentCodec.DeclarationType(decl):ChartObjectTypeRegistry.Resolve(r.TypeName);
                    if(type is null) throw new InvalidOperationException("Unknown group leaf type.");
                    leaves.Add(new DrawingObjectRecord(id,type.Name,r.Panel,r.CoordinateKind,r.Points,r.StyleAndParameters,r.Declaration){StoredLineage=draft.Origin(r.ObjectId)});
                    bool screen=r.CoordinateKind==DrawingCoordinateKind.ViewportNormalized;
                    int li=layers.FindIndex(l=>l.Panel==r.Panel && l.IsScreenSpace==screen && l.IsVisible && !l.IsEditLocked);
                    if(li<0) { li=layers.Count; layers.Add(new(Guid.NewGuid(),"Layer "+(li+1),r.Panel,true,false,Array.Empty<Guid>(),screen)); }
                    var l=layers[li];
                    layers[li]=new(l.LayerId,l.Name,l.Panel,l.IsVisible,l.IsEditLocked,l.ObjectIds.Append(id).ToArray(),l.IsScreenSpace);
                }
                var merged=new DrawingContextState(context,layers,leaves,current.LinkGroups,groups);
                if(index<0) contexts.Add(merged); else contexts[index]=merged;
                candidate=new(old.Version,old.Key,old.Revision,contexts);
                staged=DrawingDocumentCodec.Materialize(candidate);
                commit=host.Commit(candidate,draft,ai,snapshot,lease!.Token);
            }).ConfigureAwait(false);
            var receipt=await commit!.ConfigureAwait(false);
            durable=true;
            await OnUi(()=>
            {
                if(!lease!.AtOrigin || lease.Closing || manager.Revision!=baseRevision) throw new InvalidOperationException("Committed group display generation changed.");
                lease.Group!.Publish(candidate,staged!,receipt);
            }).ConfigureAwait(false);
            return new(true,draft!.Ids[root],draft.Origin(root),doc.Revision+1);
        }
        catch(Core.Drawing.GroupAdoptionFileTransaction.CommittedException ex){return new(false,draft?.Ids[root],null,doc.Revision+1,ex.Message);}
        catch(Exception ex) when(ex is not OperationCanceledException || durable)
        {return new(false,durable?draft?.Ids[root]:null,null,doc.Revision+(durable?1:0),durable?"Group committed; display unconfirmed: "+ex.Message:ex.Message);}
        finally
        {
            await OnUi(()=>{if(staged is not null){staged.ProtectManagerOwnership(manager);staged.Dispose();}lease?.Dispose();}).ConfigureAwait(false);
        }
    }

    public async Task<AiDrawingAdoptionOutcome> RejectProposalAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        Guid aiObjectId,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        AiDrawingWriteResult result = await _aiWriteService.RecordUserDecisionAsync(
            symbol,
            timeFrame,
            contextName,
            aiObjectId,
            AiDrawingAdoptionStatus.Rejected,
            adoptedUserObjectId: null,
            snapshot,
            cancellationToken).ConfigureAwait(false);

        return result.Status == AiDrawingWriteStatus.Succeeded
            ? new AiDrawingAdoptionOutcome(true, null, null, result.CurrentRevision)
            : new AiDrawingAdoptionOutcome(false, null, null, result.CurrentRevision, result.Message);
    }

    private static AiDrawingRecord? FindRecord(AiDrawingDocumentState doc, string contextName, Guid aiObjectId)
    {
        foreach (AiDrawingContextState ctx in doc.Contexts)
        {
            if (!string.Equals(ctx.ContextName, contextName, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (AiDrawingRecord obj in ctx.Objects)
            {
                if (obj.ObjectId == aiObjectId)
                {
                    return obj;
                }
            }
        }

        return null;
    }
}

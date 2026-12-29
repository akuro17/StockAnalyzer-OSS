using System;
using System.Collections.Generic;
using VectorPathObject = StockAnalyzer.Avalonia.Drawing.Objects.VectorPathObject;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Utils;

namespace StockAnalyzer.Avalonia.Drawing.Serialization;

/// <summary>
/// Coordinate transform metadata used by DrawingDocumentCodec to accurately determine
/// coordinate classifications (e.g. index charts with TimeMap vs raw index charts).
/// </summary>
public readonly record struct DrawingCoordinateMetadata(
    ChartAxisMode AxisMode,
    bool HasTimeMap
);

/// <summary>
/// Container for materialized chart objects and runtime-persistent ID mappings.
/// Disposing this document safely disposes any materialized chart objects.
/// </summary>
public sealed class MaterializedDrawingDocument : IDisposable
{
    private readonly Dictionary<Guid, Guid> _persistentToRuntime = new();
    private readonly Dictionary<Guid, Guid> _runtimeToPersistent = new();
    private readonly List<IChartObject> _allTrackedObjects = new();

    public Dictionary<ChartDrawingContextType, List<IChartObject>> Objects { get; } = new();
    public Dictionary<ChartDrawingContextType, List<DrawingLayerRecord>> Layers { get; } = new();

    /// <summary>Link groups per context; ids inside are persistent ids (map with <see cref="PersistentToRuntimeIds"/>).</summary>
    public Dictionary<ChartDrawingContextType, IReadOnlyList<DrawingLinkGroupRecord>> LinkGroups { get; } = new();

    public IReadOnlyDictionary<Guid, Guid> PersistentToRuntimeIds => _persistentToRuntime;
    public IReadOnlyDictionary<Guid, Guid> RuntimeToPersistentIds => _runtimeToPersistent;

    internal void ProtectManagerOwnership(ChartObjectManager manager)
    {
        var managed=manager.GetSnapshot().Values.SelectMany(x=>x).ToHashSet(ReferenceEqualityComparer.Instance);
        _allTrackedObjects.RemoveAll(o=>managed.Contains(o));
    }
    internal void TrackObject(IChartObject obj)
    {
        _allTrackedObjects.Add(obj);
    }

    internal void RegisterMapping(Guid persistentId, Guid runtimeId)
    {
        _persistentToRuntime[persistentId] = runtimeId;
        _runtimeToPersistent[runtimeId] = persistentId;
    }

    /// <summary>
    /// Detaches tracked objects so they are not disposed when this document is disposed.
    /// Used when transferring ownership to ChartObjectManager upon successful materialization.
    /// </summary>
    public void DetachObjects()
    {
        _allTrackedObjects.Clear();
    }

    public void Dispose()
    {
        foreach (var obj in _allTrackedObjects)
        {
            if (obj is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch
                {
                    // Best-effort disposal of individual objects
                }
            }
        }
        _allTrackedObjects.Clear();

        foreach (var list in Objects.Values)
        {
            list.Clear();
        }
        Objects.Clear();
        foreach (var list in Layers.Values)
        {
            list.Clear();
        }
        Layers.Clear();
        LinkGroups.Clear();
        _persistentToRuntime.Clear();
        _runtimeToPersistent.Clear();
    }
}

/// <summary>
/// Codec for V2 drawing document serialization, deep capture, and materialization.
/// Strictly enforces schema validation (rejection of unknown types/properties),
/// respects JsonPropertyOrder, and preserves explicit UTC / decimal coordinate representations without loss.
/// </summary>
public static class DrawingDocumentCodec
{
    // User-owned GUI objects carry typed provenance by identity only; ordinary legacy drawings keep their codec.
    private sealed record DocumentIdentity(Guid Id);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IChartObject,DocumentIdentity> OriginalIds=new();

    // A legacy-only tab still uses its original writer. When a typed declaration is present,
    // capture the entire same-key document on the owning thread, before the repository queues its immutable image.
    internal static DrawingDocumentState? CaptureAdopted(ChartObjectManager manager,
        Dictionary<ChartDrawingContextType,List<IChartObject>> snapshot,DrawingDocumentKey key,long revision,
        Dictionary<ChartDrawingContextType,List<DrawingLayerRecord>> layerStore,bool force=false)
    {
        if (!force && !snapshot.Values.Any(objects=>objects.Any(obj=>TypedObjects.TryGetValue(obj,out _) || GroupSources.TryGetValue(obj,out _)))) return null;
        var ids=new Dictionary<Guid,Guid>();
        foreach(var objects in snapshot.Values)
            foreach(var obj in objects)
                ids.Add(obj.Id,OriginalIds.TryGetValue(obj,out var stored)?stored.Id:obj.Id);
        var layers=new Dictionary<ChartDrawingContextType,IReadOnlyList<DrawingLayerRecord>>();
        foreach(var (context,items) in layerStore) layers.Add(context,items);
        return CaptureSnapshot(manager,snapshot,key,revision,ids,null,null,layers);
    }

    private sealed record GroupSource(IReadOnlyList<AdoptedTransformedGroup> Groups,DrawingCoordinateKind Kind);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IChartObject,GroupSource> GroupSources=new();
    internal static bool IsGroupMember(IChartObject obj) => GroupSources.TryGetValue(obj,out _);
    internal static bool PreservesGroup(IChartObject obj,FrozenContextState state)
    {
        if(!GroupSources.TryGetValue(obj,out var source)) return true;
        return OriginalIds.TryGetValue(obj,out var id) && CommittedOrigins.TryGetValue(obj,out var lineage) &&
            state.Objects.Any(o=>o.ObjectId==id.Id && o.StoredLineage==lineage) &&
            state.TransformedGroups is not null && JsonSerializer.Serialize(source.Groups)==JsonSerializer.Serialize(state.TransformedGroups);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IChartObject,AdoptionLineage> CommittedOrigins=new();
    internal static void AttachLineage(IChartObject obj,Guid persistentId,AdoptionLineage lineage,bool groupLeaf=false)
    {
        if(!groupLeaf && !TypedObjects.TryGetValue(obj,out _) || lineage.AdoptedUserObjectId!=persistentId || persistentId==Guid.Empty ||
            lineage.SourceAiObjectId==Guid.Empty || lineage.SourceAiObjectId==persistentId || lineage.SourceAiRevision<=0 ||
            lineage.AdoptedAtUtc.Kind!=DateTimeKind.Utc)
            throw new InvalidDataException("Invalid typed drawing adoption lineage.");
        // Attribution belongs to this original copy: never overwrite a previously bound origin.
        if(CommittedOrigins.GetValue(obj,_=>lineage)!=lineage) throw new InvalidDataException("Conflicting drawing adoption lineage.");
    }

    private sealed record TypedState(DrawingDeclaration Original, string Canonical);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IChartObject,TypedState> TypedObjects = new();
    internal static void InvalidateTypedCache(IChartObject obj) => TypedObjects.Remove(obj);

    // ChartPoint only carries integral ticks. Keep the declared control as authority and use ticks solely as
    // the editable displacement from its original GUI representative, never as its original numeric X.
    internal sealed class DeclaredControls(DrawingDeclaration declaration, ChartPoint[] representatives)
    {
        private readonly DrawingStoredPoint[] _controls=declaration.Controls.ToArray();

        public void SetNormalized(IChartObject obj,int i,decimal x,decimal y)
        {
            var raw=DrawingStoredPoint.CreateViewportNormalized(x,y);
            _controls[i]=raw; representatives[i]=Representative(raw);obj.Points[i]=representatives[i];
        }

        public DrawingStoredPoint Read(ChartPoint point,int i)
        {
            if ((uint)i >= (uint)representatives.Length) return ConvertChartPointToStored(point,declaration.CoordinateKind);
            var raw=_controls[i];var origin=representatives[i];
            if (raw.Kind==DrawingCoordinateKind.UtcTime) return DrawingStoredPoint.CreateUtc(point.Time,point.Price);
            long ticks=point.Time.Ticks-origin.Time.Ticks;
            decimal x=raw.XValue!.Value;
            if(ticks!=0) x+=raw.Kind==DrawingCoordinateKind.ViewportNormalized ? (decimal)ticks/ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks : ticks;
            return raw.Kind==DrawingCoordinateKind.ViewportNormalized ? DrawingStoredPoint.CreateViewportNormalized(x,point.Price) : new(raw.Kind,null,x,point.Price);
        }

        public global::Avalonia.Point Project(ChartPoint point,int i,ICoordinateTransform transform)
        {
            var raw=Read(point,i);
            if(transform is TransformedGroupRegistry.GroupFrame group) return group.Project(raw);
            if (raw.Kind==DrawingCoordinateKind.UtcTime) return transform.ChartToScreen(point);
            double x=raw.Kind==DrawingCoordinateKind.VolumePosition
                ? transform.GetXFromTime(DateTime.MinValue)+(double)raw.XValue!.Value*transform.ScaleX
                : transform.GetXFromIndex((double)raw.XValue!.Value);
            return new(x,transform.GetYFromPrice(raw.YValue));
        }

        public static ChartPoint Representative(DrawingStoredPoint point)
        {
            if (point.Kind is DrawingCoordinateKind.LogicalIndex or DrawingCoordinateKind.VolumePosition)
            {
                decimal x=point.XValue!.Value;
                var ticks=x is < 0 || x>DateTime.MaxValue.Ticks ? DateTime.UnixEpoch.Ticks : (long)decimal.Round(x,0,MidpointRounding.AwayFromZero);
                return new(new DateTime(ticks,DateTimeKind.Utc),point.YValue);
            }
            return ConvertStoredToChartPoint(point,point.Kind);
        }
    }

    internal static ICoordinateTransform EffectiveViewport(ScreenSpaceCoordinateTransform? normalized,ICoordinateTransform given)
    {
        if (normalized is null || given is ScreenSpaceCoordinateTransform or TransformedGroupRegistry.GroupFrame) return given;
        // Chart objects receive a panel-local canvas from the chart host. Only typed normalized controls
        // project against its current dimensions. Data-coordinate objects keep the original transform.
        normalized.UpdateRange(default,default,0,0,given.CanvasWidth,given.CanvasHeight);
        return normalized;
    }

    internal static Type DeclarationType(DrawingDeclaration d) => d.Key switch
    { "path" => typeof(VectorPathObject), "freehand" => typeof(FreehandObject), "text" => typeof(TextObject), _ => throw new InvalidDataException("Unknown drawing type.") };

    internal static void RestoreDeclaration(IChartObject obj, DrawingDeclaration d)
    {
        if (obj.GetType() != DeclarationType(d)) throw new InvalidDataException("Drawing type and stored declaration differ.");
        obj.Points.Clear();
        if (obj is VectorPathObject vp && d.Path is { } v)
        {
            var s = v.Style;
            vp.Domain=v.Domain; vp.Commands=v.Commands.ToList(); vp.Transform=v.Transform;
            vp.Color=Color.FromUInt32(s.StrokeArgb); vp.Thickness=s.StrokeWidthPx; vp.StrokeOpacity=s.StrokeOpacity;
            vp.LineStyle=Enum.Parse<DrawingStrokeStyle>(s.StrokeDash.ToString()); vp.LineCap=s.LineCap; vp.LineJoin=s.LineJoin;
            vp.MiterLimit=s.MiterLimit; vp.IsFilled=s.IsFilled; vp.FillColor=Color.FromUInt32(s.FillArgb); vp.FillOpacity=s.FillOpacity; vp.FillRule=s.FillRule;
        }
        else
        {
            foreach (var p in d.Controls) obj.Points.Add(DeclaredControls.Representative(p));
            var controls=new DeclaredControls(d,obj.Points.ToArray());
            var viewport = d.CoordinateKind==DrawingCoordinateKind.ViewportNormalized ? new ScreenSpaceCoordinateTransform(0,0) : null;
            if (obj is FreehandObject f) { f.DeclarationViewport=viewport; f.OriginalControls=controls; f.ApplySmoothingSettings(d.Smoothing); }
            if (obj is TextObject t && d.TextStyle is { } s)
            {
                t.DeclarationViewport=viewport; t.OriginalControls=controls;
                t.Text=d.Text!; t.FontSize=s.FontSizePx; t.FontFamily=s.FontFamily; t.IsBold=s.IsBold; t.IsItalic=s.IsItalic;
                t.LetterSpacingPx=s.LetterSpacingPx; t.LineSpacingFactor=s.LineSpacingFactor; t.MaxWidthPx=s.MaxWidthPx;
                t.RotationDegrees=s.RotationDegrees; t.Alignment=Enum.Parse<TextHorizontalAlignment>(s.Alignment.ToString());
                t.BackgroundPadding=s.BackgroundPaddingPx;
            }
        }
        TypedObjects.Add(obj,new(d,CaptureTyped(obj,d.CoordinateKind).Source.GetRawText()));
    }

    private static DrawingDeclaration CaptureTyped(IChartObject obj,DrawingCoordinateKind k) => obj switch
    {
        VectorPathObject p => DrawingDeclaration.CapturePath(p.ToDocument()),
        FreehandObject f => DrawingDeclaration.CaptureFreehand(f.Points.Select((p,i)=>f.OriginalControls?.Read(p,i)??ConvertChartPointToStored(p,k)),f.GetSmoothingSettings()),
        TextObject t when t.Points.Count==1 => DrawingDeclaration.CaptureText(t.OriginalControls?.Read(t.Points[0],0)??ConvertChartPointToStored(t.Points[0],k),t.Text,
            new TextStyleContract { FontSizePx=(float)t.FontSize,FontFamily=t.FontFamily,IsBold=t.IsBold,IsItalic=t.IsItalic,
                LetterSpacingPx=t.LetterSpacingPx,LineSpacingFactor=t.LineSpacingFactor,MaxWidthPx=t.MaxWidthPx,
                RotationDegrees=t.RotationDegrees,Alignment=Enum.Parse<TextBlockAlignment>(t.Alignment.ToString()),BackgroundPaddingPx=t.BackgroundPadding }),
        _ => throw new InvalidDataException("Invalid typed drawing controls.")
    };

    private static readonly HashSet<string> ReservedExcludedProperties;

    static DrawingDocumentCodec()
    {
        ReservedExcludedProperties = new HashSet<string>(DrawingParameterTags.IgnoredPropertyNames, StringComparer.OrdinalIgnoreCase)
        {
            "ZIndex",
            "PanelIndex"
        };
    }

    public static readonly Guid FallbackDefaultLayerId = new("00000000-0000-0000-0000-000000000001");

    public static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    /// <summary>The options of <see cref="DrawingDocumentJsonOptions"/> (shared with the read-only reader) plus the colour converter of the chart, in front as it always was.</summary>
    private static JsonSerializerOptions CreateSerializerOptions()
    {
        JsonSerializerOptions options = DrawingDocumentJsonOptions.Create();
        options.Converters.Insert(0, new AvaloniaColorJsonConverter());
        return options;
    }

    /// <summary>
    /// Captures the complete state of a ChartObjectManager into an immutable DrawingDocumentState DTO.
    /// </summary>
    public static DrawingDocumentState Capture(
        ChartObjectManager manager,
        DrawingDocumentKey key,
        long revision,
        IReadOnlyDictionary<Guid, Guid>? runtimeToPersistentIds = null,
        IReadOnlyDictionary<ChartDrawingContextType, DrawingCoordinateMetadata>? coordinateMetadata = null,
        IReadOnlyList<DrawingLayerRecord>? layers = null,
        IReadOnlyDictionary<ChartDrawingContextType, IReadOnlyList<DrawingLayerRecord>>? layersByContext = null)
    {
        if (manager == null) throw new ArgumentNullException(nameof(manager));

        return CaptureSnapshot(manager,manager.GetSnapshot(),key,revision,runtimeToPersistentIds,coordinateMetadata,layers,layersByContext);
    }

    private static DrawingDocumentState CaptureSnapshot(ChartObjectManager manager,
        Dictionary<ChartDrawingContextType,List<IChartObject>> snapshot,DrawingDocumentKey key,long revision,
        IReadOnlyDictionary<Guid,Guid>? runtimeToPersistentIds,IReadOnlyDictionary<ChartDrawingContextType,DrawingCoordinateMetadata>? coordinateMetadata,
        IReadOnlyList<DrawingLayerRecord>? layers,IReadOnlyDictionary<ChartDrawingContextType,IReadOnlyList<DrawingLayerRecord>>? layersByContext)
    {
        var contexts = new List<DrawingContextState>(snapshot.Count);

        foreach (var (contextType, objects) in snapshot)
        {
            DrawingCoordinateMetadata? meta = null;
            if (coordinateMetadata != null && coordinateMetadata.TryGetValue(contextType, out var m))
            {
                meta = m;
            }

            IReadOnlyList<DrawingLayerRecord>? targetSourceLayers = null;
            if (layersByContext != null && layersByContext.TryGetValue(contextType, out var ctxLayers))
            {
                targetSourceLayers = ctxLayers;
            }
            else if (contextType == manager.CurrentContext && layers != null)
            {
                targetSourceLayers = layers;
            }

            var screenSpaceObjectIds = new HashSet<Guid>();
            if (targetSourceLayers != null)
            {
                foreach (var l in targetSourceLayers)
                {
                    if (!l.IsScreenSpace) continue;
                    foreach (var id in l.ObjectIds)
                    {
                        screenSpaceObjectIds.Add(id);
                    }
                }
            }

            var coordKind = GetCoordinateKind(contextType, meta);
            bool grouped=objects.Any(o=>GroupSources.TryGetValue(o,out _));
            var objectRecords = new List<DrawingObjectRecord>(objects.Count);
            var objectIds = new List<Guid>(objects.Count);
            var localRuntimeToPersistent = new Dictionary<Guid, Guid>();

            foreach (var obj in objects)
            {
                var runtimeId = obj.Id;
                CommittedOrigins.TryGetValue(obj,out var lineage);
                GroupSources.TryGetValue(obj,out var groupSource);
                var persistentId = (runtimeToPersistentIds != null && runtimeToPersistentIds.TryGetValue(runtimeId, out var pid))
                    ? pid : lineage?.AdoptedUserObjectId ?? (grouped && OriginalIds.TryGetValue(obj,out var previous)?previous.Id:Guid.NewGuid());
                if(lineage is not null && lineage.AdoptedUserObjectId!=persistentId)
                    throw new InvalidDataException("Adopted user object identity cannot be changed.");

                localRuntimeToPersistent[runtimeId] = persistentId;
                objectIds.Add(persistentId);

                bool isEffectiveScreen = obj.IsPinnedToChart || screenSpaceObjectIds.Contains(runtimeId) || screenSpaceObjectIds.Contains(persistentId);
                var effectiveCoordKind = groupSource?.Kind ?? (isEffectiveScreen
                    ? DrawingCoordinateKind.ViewportNormalized
                    : coordKind);

                if (TypedObjects.TryGetValue(obj,out var typedState))
                {
                    var targetTypedKind = groupSource?.Kind ?? (isEffectiveScreen ? DrawingCoordinateKind.ViewportNormalized : typedState.Original.CoordinateKind);
                    var d = CaptureTyped(obj,targetTypedKind);
                    if (d.CoordinateKind == typedState.Original.CoordinateKind && d.Source.GetRawText()==typedState.Canonical) d=typedState.Original;
                    var metaValues = new Dictionary<string,object?> { ["IsVisible"]=obj.IsVisible,["IsLocked"]=obj.IsLocked,["IsPinnedToChart"]=obj.IsPinnedToChart,["CustomName"]=obj.CustomName,
                        ["Color"]="#"+obj.Color.ToUInt32().ToString("X8",CultureInfo.InvariantCulture),["Thickness"]=obj.Thickness };
                    objectRecords.Add(new DrawingObjectRecord(persistentId,obj.GetType().Name,
                        obj.PanelIndex == -1 ? PanelKey.Main : PanelKey.OverlayGroup(obj.PanelIndex),d.CoordinateKind,null,metaValues,d){StoredLineage=lineage});
                    continue;
                }
                var points = new List<DrawingStoredPoint>(obj.Points.Count);
                foreach (var pt in obj.Points)
                {
                    points.Add(ConvertChartPointToStored(pt, effectiveCoordKind));
                }

                var panel = obj.PanelIndex == -1 ? PanelKey.Main : PanelKey.OverlayGroup(obj.PanelIndex);
                var parameters = ExtractParameters(obj);

                var record = new DrawingObjectRecord(
                    persistentId,
                    obj.GetType().Name,
                    panel,
                    effectiveCoordKind,
                    points,
                    parameters
                ){StoredLineage=lineage};

                objectRecords.Add(record);
            }

            IReadOnlyList<DrawingLayerRecord> contextLayers;
            if (targetSourceLayers != null && targetSourceLayers.Count > 0)
            {
                var mappedLayers = new List<DrawingLayerRecord>(targetSourceLayers.Count);
                foreach (var l in targetSourceLayers)
                {
                    var mappedIds = new List<Guid>(l.ObjectIds.Count);
                    foreach (var id in l.ObjectIds)
                    {
                        if (localRuntimeToPersistent.TryGetValue(id, out var pid))
                        {
                            mappedIds.Add(pid);
                        }
                        else if (runtimeToPersistentIds != null && runtimeToPersistentIds.TryGetValue(id, out var pid2))
                        {
                            mappedIds.Add(pid2);
                        }
                        else
                        {
                            mappedIds.Add(id);
                        }
                    }
                    mappedLayers.Add(new DrawingLayerRecord(l.LayerId, l.Name, l.Panel, l.IsVisible, l.IsEditLocked, mappedIds, l.IsScreenSpace));
                }
                contextLayers = mappedLayers;
            }
            else
            {
                var defaultLayerId = FallbackDefaultLayerId;
                contextLayers = new[]
                {
                    new DrawingLayerRecord(
                        defaultLayerId,
                        "Default Layer",
                        PanelKey.Main,
                        isVisible: true,
                        isEditLocked: false,
                        objectIds: objectIds
                    )
                };
            }

            contexts.Add(new DrawingContextState(
                contextType.ToString(),
                contextLayers,
                objectRecords,
                manager.GetLinkGroupRecords(contextType, localRuntimeToPersistent),
                objects.Select(o=>GroupSources.TryGetValue(o,out var g)?g.Groups:null).FirstOrDefault(g=>g is not null)
            ));
        }

        return new DrawingDocumentState(
            DrawingDocumentState.CurrentSchemaVersion,
            key,
            revision,
            contexts
        );
    }

    /// <summary>
    /// Materializes an immutable DrawingDocumentState into runtime IChartObject instances.
    /// Rejects unknown types, unknown properties, or invalid values strictly.
    /// </summary>
    public static MaterializedDrawingDocument Materialize(DrawingDocumentState state)
    {
        if (state.Version != DrawingDocumentState.CurrentSchemaVersion)
        {
            throw new NotSupportedException($"Unsupported drawing document schema version: {state.Version}. Expected: {DrawingDocumentState.CurrentSchemaVersion}");
        }

        var document = new MaterializedDrawingDocument();

        try
        {
            var seenObjectIds = new HashSet<Guid>();

            foreach (var ctx in state.Contexts)
            {
                if (!StrictEnumValidator.TryParseStrict<ChartDrawingContextType>(ctx.ContextName, out var contextType))
                {
                    throw new NotSupportedException($"Unknown drawing context type: '{ctx.ContextName}'.");
                }

                var list = new List<IChartObject>(ctx.Objects.Count);
                int zIndex = 0;
                var world=ctx.TransformedGroups is null?null:DrawingGroupWorld.Leaves(ctx.TransformedGroups.Select(g=>g.Group).ToArray());
                var groupChildren=ctx.TransformedGroups?.SelectMany(g=>g.Group.Children).Where(ch=>!ch.IsSubgroup).Select(ch=>ch.ChildId).ToHashSet();

                foreach (var record in ctx.Objects)
                {
                    if (!seenObjectIds.Add(record.ObjectId))
                    {
                        throw new InvalidDataException($"Duplicate ObjectId detected in drawing document: {record.ObjectId}");
                    }

                    var concreteType = ChartObjectTypeRegistry.Resolve(record.TypeName);
                    if (concreteType == null)
                    {
                        throw new NotSupportedException($"Unknown chart object type '{record.TypeName}'. Registration in ChartObjectTypeRegistry required.");
                    }

                    var instance = ChartObjectInstanceFactory.Create(concreteType);
                    document.TrackObject(instance);

                    bool groupLeaf=groupChildren?.Contains(record.ObjectId)==true;
                    if(groupLeaf) {GroupSources.Add(instance,new(ctx.TransformedGroups!,record.CoordinateKind));TransformedGroupRegistry.BindCommittedLeaf(instance,world![record.ObjectId],record.ObjectId);}
                    if (record.Declaration is { } typed)
                    {
                        RestoreDeclaration(instance,typed);
                        if(record.StoredLineage is {} lineage) AttachLineage(instance,record.ObjectId,lineage);
                        var values=record.StyleAndParameters;
                        if (values.TryGetValue("IsVisible",out var vis) && bool.TryParse(vis?.ToString(),out var v)) instance.IsVisible=v;
                        if (values.TryGetValue("IsLocked",out var locked) && bool.TryParse(locked?.ToString(),out var l)) instance.IsLocked=l;
                        if (values.TryGetValue("IsPinnedToChart",out var pinned) && bool.TryParse(pinned?.ToString(),out var pin)) instance.IsPinnedToChart=pin;
                        if (values.TryGetValue("CustomName",out var name)) instance.CustomName=name?.ToString();
                        if (values.TryGetValue("Color",out var color) && Color.TryParse(color?.ToString(),out var raw)) instance.Color=raw;
                        if (values.TryGetValue("Thickness",out var width))
                        {
                            double w=width is JsonElement j ? j.GetDouble() : Convert.ToDouble(width,CultureInfo.InvariantCulture);
                            if (!double.IsFinite(w) || w < 0) throw new InvalidDataException("Invalid saved drawing stroke width.");
                            instance.Thickness=w;
                        }
                    }
                    else
                    {
                    if(groupLeaf && record.StoredLineage is {} origin) AttachLineage(instance,record.ObjectId,origin,true);
                    // Restore points explicitly
                    instance.Points.Clear();
                    foreach (var storedPt in record.Points)
                    {
                        instance.Points.Add(ConvertStoredToChartPoint(storedPt, record.CoordinateKind));
                    }

                    // Restore properties respecting JsonPropertyOrder
                    ApplyParameters(instance, concreteType, record.StyleAndParameters);
                    }

                    // Boundary check for relative bar patterns (R12)
                    ValidateRelativeBarBounds(instance);
                    DrawingPinPolicy.SetDomain(instance, record.CoordinateKind == DrawingCoordinateKind.ViewportNormalized);

                    // Restore projection values (ZIndex and PanelIndex)
                    instance.PanelIndex = record.Panel.Kind == PanelKind.Main ? -1 : (record.Panel.OverlayPanelId ?? -1);
                    instance.ZIndex = zIndex++;

                    OriginalIds.Add(instance,new(record.ObjectId));
                    document.RegisterMapping(record.ObjectId, instance.Id);
                    list.Add(instance);
                }

                document.Objects[contextType] = list;

                var mappedLayers = new List<DrawingLayerRecord>(ctx.Layers.Count);
                foreach (var l in ctx.Layers)
                {
                    var mappedIds = new List<Guid>(l.ObjectIds.Count);
                    foreach (var pid in l.ObjectIds)
                    {
                        mappedIds.Add(document.PersistentToRuntimeIds.TryGetValue(pid, out var rid) ? rid : pid);
                    }
                    mappedLayers.Add(new DrawingLayerRecord(l.LayerId, l.Name, l.Panel, l.IsVisible, l.IsEditLocked, mappedIds, l.IsScreenSpace));
                }
                document.Layers[contextType] = mappedLayers;
                document.LinkGroups[contextType] = ctx.LinkGroups;
            }

            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Determines coordinate kind using context type and optional transform metadata (SSoT resolution for G2/R02).
    /// </summary>
    public static DrawingCoordinateKind GetCoordinateKind(
        ChartDrawingContextType contextType,
        DrawingCoordinateMetadata? metadata = null)
    {
        if (metadata.HasValue)
        {
            var mode = metadata.Value.AxisMode;
            if (mode == ChartAxisMode.Time || mode == ChartAxisMode.GaplessTime)
            {
                return DrawingCoordinateKind.UtcTime;
            }
            if (mode == ChartAxisMode.Index)
            {
                // If TimeMap is present, the chart tracks real timestamps via fractional index bridge
                return metadata.Value.HasTimeMap ? DrawingCoordinateKind.UtcTime : DrawingCoordinateKind.LogicalIndex;
            }
            if (mode == ChartAxisMode.Volume)
            {
                return DrawingCoordinateKind.VolumePosition;
            }
        }

        return contextType switch
        {
            ChartDrawingContextType.Standard => DrawingCoordinateKind.UtcTime,
            ChartDrawingContextType.Linear => DrawingCoordinateKind.UtcTime,
            ChartDrawingContextType.Kagi => DrawingCoordinateKind.LogicalIndex,
            ChartDrawingContextType.Renko => DrawingCoordinateKind.LogicalIndex,
            ChartDrawingContextType.PointAndFigure => DrawingCoordinateKind.LogicalIndex,
            ChartDrawingContextType.ThreeLineBreak => DrawingCoordinateKind.LogicalIndex,
            ChartDrawingContextType.ReverseWatch => DrawingCoordinateKind.VolumePosition,
            _ => throw new ArgumentOutOfRangeException(nameof(contextType), contextType, "Unmapped chart drawing context type.")
        };
    }

    public static DrawingStoredPoint ConvertChartPointToStored(ChartPoint pt, DrawingCoordinateKind kind)
    {
        return kind switch
        {
            DrawingCoordinateKind.UtcTime => DrawingStoredPoint.CreateUtc(
                pt.Time.Kind == DateTimeKind.Utc ? pt.Time : DateTime.SpecifyKind(pt.Time, DateTimeKind.Utc),
                pt.Price
            ),
            DrawingCoordinateKind.LogicalIndex => DrawingStoredPoint.CreateIndex(
                (decimal)pt.Time.Ticks,
                pt.Price
            ),
            DrawingCoordinateKind.VolumePosition => DrawingStoredPoint.CreateVolume(
                (decimal)pt.Time.Ticks,
                pt.Price
            ),
            DrawingCoordinateKind.ViewportNormalized => DrawingStoredPoint.CreateViewportNormalized(
                (decimal)(pt.Time - ScreenSpaceCoordinateTransform.NormalizedTimeBase).Ticks / ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks,
                pt.Price
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Invalid coordinate kind.")
        };
    }

    public static ChartPoint ConvertStoredToChartPoint(DrawingStoredPoint storedPt, DrawingCoordinateKind kind)
    {
        return kind switch
        {
            DrawingCoordinateKind.UtcTime => new ChartPoint(
                storedPt.UtcTime ?? throw new InvalidDataException("UtcTime was null on UtcTime coordinate point."),
                storedPt.YValue
            ),
            DrawingCoordinateKind.LogicalIndex => new ChartPoint(
                SafeTicksToDateTime(storedPt.XValue, nameof(DrawingCoordinateKind.LogicalIndex)),
                storedPt.YValue
            ),
            DrawingCoordinateKind.VolumePosition => new ChartPoint(
                SafeTicksToDateTime(storedPt.XValue, nameof(DrawingCoordinateKind.VolumePosition)),
                storedPt.YValue
            ),
            DrawingCoordinateKind.ViewportNormalized => new ChartPoint(
                NormalizedXToUtcDateTime(storedPt.XValue),
                Math.Clamp(storedPt.YValue, 0.0m, 1.0m)
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Invalid coordinate kind.")
        };
    }

    private static DateTime NormalizedXToUtcDateTime(decimal? xValue)
    {
        if (!xValue.HasValue)
        {
            throw new InvalidDataException("XValue was null on ViewportNormalized coordinate point.");
        }

        decimal clamped = Math.Clamp(xValue.Value, 0.0m, 1.0m);
        long ticks = (long)Math.Round(clamped * ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks, MidpointRounding.AwayFromZero);
        return DateTime.SpecifyKind(ScreenSpaceCoordinateTransform.NormalizedTimeBase.AddTicks(ticks), DateTimeKind.Utc);
    }

    private static DateTime SafeTicksToDateTime(decimal? xValue, string coordinateName)
    {
        if (!xValue.HasValue)
        {
            throw new InvalidDataException($"XValue was null on {coordinateName} coordinate point.");
        }

        try
        {
            long ticks = checked((long)Math.Round(xValue.Value, MidpointRounding.AwayFromZero));
            if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
            {
                throw new InvalidDataException($"Ticks value {ticks} for {coordinateName} is outside valid DateTime range.");
            }
            return new DateTime(ticks);
        }
        catch (OverflowException)
        {
            throw new InvalidDataException($"Ticks value {xValue.Value} for {coordinateName} caused integer overflow.");
        }
    }

    public static string SerializeToJson(DrawingDocumentState state)
    {
        return JsonSerializer.Serialize(state, SerializerOptions);
    }

    public static DrawingDocumentState DeserializeFromJson(string json)
    {
        var state = JsonSerializer.Deserialize<DrawingDocumentState>(json, SerializerOptions);
        if (state.Version != DrawingDocumentState.CurrentSchemaVersion)
        {
            throw new NotSupportedException($"Unsupported drawing document schema version: {state.Version}. Expected: {DrawingDocumentState.CurrentSchemaVersion}");
        }
        return state;
    }

    internal static Dictionary<string, object?> ExtractParameters(IChartObject obj)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var type = obj.GetType();

        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (ReservedExcludedProperties.Contains(prop.Name)) continue;
            if (prop.GetIndexParameters().Length > 0) continue;
            if (!prop.CanRead) continue;
            if (prop.GetSetMethod(nonPublic: true) == null) continue;
            if (prop.GetCustomAttribute<JsonIgnoreAttribute>() != null) continue;

            object? value;
            try
            {
                value = prop.GetValue(obj);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to extract property '{prop.Name}' from '{type.Name}'.", ex);
            }

            // An untouched distribution keeps its pre-extension V2 parameter dictionary. Omitted values restore their exact Core defaults.
            if (obj is Objects.RangeRegimeDiagnosticCardObject card && (prop.Name, value) switch
            {
                (nameof(Objects.RangeRegimeDiagnosticCardObject.VisibleSections), StockAnalyzer.Core.Drawing.Values.RegimeCardSection.None) => true,
                (nameof(Objects.RangeRegimeDiagnosticCardObject.PAdjustMethod), StockAnalyzer.Core.MathUtils.MultipleTestingMethod.Holm) => true,
                (nameof(Objects.RangeRegimeDiagnosticCardObject.StatsPlacement), StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.InsideTop) => true,
                (nameof(Objects.RangeRegimeDiagnosticCardObject.StatsFontColorArgb), null) => true,
                (nameof(Objects.RangeRegimeDiagnosticCardObject.StatsBackgroundColorArgb), null) => true,
                (nameof(Objects.RangeRegimeDiagnosticCardObject.MetricLayout), _) => StockAnalyzer.Core.Drawing.Values.CanvasMetricLayoutHelper.IsDefaultLayout(card.MetricLayout, StockAnalyzer.Core.Drawing.Values.RangeRegimeDiagnosticCardValues.CanvasCatalog),
                _ => false
            }) continue;
            if (obj is DistributionRangeObject dist && (prop.Name, value) switch
                {
                    (nameof(DistributionRangeObject.OverlayFlags), StockAnalyzer.Core.Analysis.DistributionOverlayFlags.None) => true,
                    (nameof(DistributionRangeObject.ShowExtendedStatistics), false) => true,
                    (nameof(DistributionRangeObject.TrimFraction), StockAnalyzer.Core.Analysis.DistributionRangeParameters.DefaultTrimFraction) => true,
                    (nameof(DistributionRangeObject.TailConfidence), StockAnalyzer.Core.Analysis.DistributionRangeParameters.DefaultTailConfidence) => true,
                    (nameof(DistributionRangeObject.ReferenceLineMode), StockAnalyzer.Core.Analysis.DistributionReferenceLineMode.Zero) => true,
                    (nameof(DistributionRangeObject.StatsPlacement), StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.InsideTop) => true,
                    (nameof(DistributionRangeObject.StatsFontColorArgb), null) => true,
                    (nameof(DistributionRangeObject.StatsBackgroundColorArgb), null) => true,
                    (nameof(DistributionRangeObject.MetricLayout), _) => StockAnalyzer.Core.Drawing.Values.CanvasMetricLayoutHelper.IsDefaultLayout(dist.MetricLayout, StockAnalyzer.Core.Drawing.Values.DistributionRangeValues.CanvasCatalog),
                    _ => false
                }) continue;

            // Deep clone GhostCandle collections to prevent shared mutable state (R01)
            if (value is IEnumerable<GhostCandle> candles)
            {
                var clonedCandles = new List<GhostCandle>();
                foreach (var c in candles)
                {
                    clonedCandles.Add(new GhostCandle
                    {
                        TicksOffset = c.TicksOffset,
                        Open = c.Open,
                        High = c.High,
                        Low = c.Low,
                        Close = c.Close
                    });
                }
                value = clonedCandles;
            }
            else if (value is IEnumerable<InformationLayoutItemRecord> layoutItems)
            {
                var clonedItems = new List<InformationLayoutItemRecord>();
                foreach (var item in layoutItems)
                {
                    if (item != null)
                    {
                        clonedItems.Add(item.Clone());
                    }
                }
                value = clonedItems;
            }
            else if (value is IEnumerable<MetricLayoutItemRecord> metricLayoutItems)
            {
                var clonedMetrics = new List<MetricLayoutItemRecord>();
                foreach (var item in metricLayoutItems)
                {
                    if (item != null)
                    {
                        clonedMetrics.Add(item.Clone());
                    }
                }
                value = clonedMetrics;
            }

            var camelName = JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
            result[camelName] = value;
        }

        return result;
    }

    internal static void ApplyParameters(IChartObject instance, Type concreteType, IReadOnlyDictionary<string, object?> parameters)
    {
        var properties = concreteType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 &&
                        p.GetSetMethod(nonPublic: true) != null &&
                        !ReservedExcludedProperties.Contains(p.Name) &&
                        p.GetCustomAttribute<JsonIgnoreAttribute>() == null)
            .OrderBy(p => p.GetCustomAttribute<JsonPropertyOrderAttribute>()?.Order ?? 0)
            .ToList();

        var propMap = properties.ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => p, StringComparer.OrdinalIgnoreCase);

        // Strict validation: reject any unknown parameters (R06), while ignoring retired M3 legacy keys on load.
        var allPublicNames = new HashSet<string>(
            concreteType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0)
                .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var key in parameters.Keys)
        {
            if (string.Equals(key, StockAnalyzer.Core.Drawing.DrawingStoredOptions.LegacyMainVisibleStartBarSpanKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!typeof(IMainVisibleStartTrackable).IsAssignableFrom(concreteType)
                && string.Equals(key, StockAnalyzer.Core.Drawing.DrawingStoredOptions.TrackMainVisibleStartKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!propMap.ContainsKey(key) && !allPublicNames.Contains(key))
            {
                throw new NotSupportedException($"Unknown property '{key}' on chart object type '{concreteType.Name}'.");
            }
        }

        // Apply parameters in strict JsonPropertyOrder sequence (R10)
        foreach (var prop in properties)
        {
            var camelName = JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
            if (!parameters.TryGetValue(camelName, out var rawValue))
            {
                continue;
            }

            var setter = prop.GetSetMethod(nonPublic: true)!;
            object? converted = instance is DistributionRangeObject && prop.Name == nameof(DistributionRangeObject.OverlayFlags)
                ? StockAnalyzer.Core.Drawing.DrawingStoredOptions.ReadDistributionFlags(rawValue)
                : instance is Objects.RangeRegimeDiagnosticCardObject && prop.Name == nameof(Objects.RangeRegimeDiagnosticCardObject.VisibleSections)
                    ? StockAnalyzer.Core.Drawing.DrawingStoredOptions.ReadRegimeSections(rawValue)
                : instance is Objects.RangeRegimeDiagnosticCardObject && prop.Name == nameof(Objects.RangeRegimeDiagnosticCardObject.PAdjustMethod)
                    ? StockAnalyzer.Core.Drawing.DrawingStoredOptions.ReadRegimeMethod(rawValue)
                : ConvertPropertyValue(rawValue, prop.PropertyType);

            // If property is List<GhostCandle>, ensure fresh instance with deep copied elements
            if (converted is IEnumerable<GhostCandle> ghostCandles)
            {
                var freshList = new List<GhostCandle>();
                foreach (var gc in ghostCandles)
                {
                    freshList.Add(new GhostCandle
                    {
                        TicksOffset = gc.TicksOffset,
                        Open = gc.Open,
                        High = gc.High,
                        Low = gc.Low,
                        Close = gc.Close
                    });
                }
                converted = freshList;
            }
            else if (converted is IEnumerable<InformationLayoutItemRecord> layoutItems)
            {
                var freshList = new List<InformationLayoutItemRecord>();
                foreach (var item in layoutItems)
                {
                    if (item != null)
                    {
                        freshList.Add(item.Clone());
                    }
                }
                converted = freshList;
            }
            else if (converted is IEnumerable<MetricLayoutItemRecord> metricLayoutItems)
            {
                var freshMetrics = new List<MetricLayoutItemRecord>();
                foreach (var item in metricLayoutItems)
                {
                    if (item != null)
                    {
                        freshMetrics.Add(item.Clone());
                    }
                }
                converted = freshMetrics;
            }

            try
            {
                setter.Invoke(instance, new[] { converted });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to restore property '{prop.Name}' on '{concreteType.Name}'.", ex);
            }
        }
    }

    private static void ValidateRelativeBarBounds(IChartObject instance)
    {
        if (instance is BarPatternObject barPattern && barPattern.Points.Count > 0)
        {
            long anchorTicks = barPattern.Points[0].Time.Ticks;
            foreach (var c in barPattern.Candles)
            {
                try
                {
                    checked
                    {
                        long targetTicks = anchorTicks + c.TicksOffset;
                        if (targetTicks < DateTime.MinValue.Ticks || targetTicks > DateTime.MaxValue.Ticks)
                        {
                            throw new InvalidDataException($"Ghost candle offset {c.TicksOffset} overflows DateTime range at anchor {anchorTicks}.");
                        }
                    }
                }
                catch (OverflowException)
                {
                    throw new InvalidDataException($"Ghost candle offset {c.TicksOffset} caused overflow when adding to anchor ticks.");
                }
            }
        }
        else if (instance is GhostFeedObject ghostFeed && ghostFeed.Points.Count > 0)
        {
            long anchorTicks = ghostFeed.Points[0].Time.Ticks;
            foreach (var c in ghostFeed.Candles)
            {
                try
                {
                    checked
                    {
                        long targetTicks = anchorTicks + c.TicksOffset;
                        if (targetTicks < DateTime.MinValue.Ticks || targetTicks > DateTime.MaxValue.Ticks)
                        {
                            throw new InvalidDataException($"Ghost candle offset {c.TicksOffset} overflows DateTime range at anchor {anchorTicks}.");
                        }
                    }
                }
                catch (OverflowException)
                {
                    throw new InvalidDataException($"Ghost candle offset {c.TicksOffset} caused overflow when adding to anchor ticks.");
                }
            }
        }
    }

    private static object? ConvertPropertyValue(object? rawValue, Type targetType)
    {
        if (rawValue == null)
        {
            return targetType.IsValueType ? Activator.CreateInstance(targetType) : null;
        }

        if (rawValue is JsonElement jsonEl)
        {
            return JsonSerializer.Deserialize(jsonEl.GetRawText(), targetType, SerializerOptions);
        }

        if (targetType.IsAssignableFrom(rawValue.GetType()))
        {
            return rawValue;
        }

        // Handle List<GhostCandle> deep conversion
        if (targetType == typeof(List<GhostCandle>))
        {
            if (rawValue is System.Collections.IEnumerable enumerable)
            {
                var list = new List<GhostCandle>();
                foreach (var item in enumerable)
                {
                    if (item is GhostCandle gc)
                    {
                        list.Add(new GhostCandle
                        {
                            TicksOffset = gc.TicksOffset,
                            Open = gc.Open,
                            High = gc.High,
                            Low = gc.Low,
                            Close = gc.Close
                        });
                    }
                    else if (item is JsonElement el)
                    {
                        list.Add(JsonSerializer.Deserialize<GhostCandle>(el.GetRawText(), SerializerOptions)!);
                    }
                }
                return list;
            }
        }

        // Handle List<InformationLayoutItemRecord> deep conversion
        if (targetType == typeof(List<InformationLayoutItemRecord>))
        {
            if (rawValue is System.Collections.IEnumerable enumerable)
            {
                var list = new List<InformationLayoutItemRecord>();
                foreach (var item in enumerable)
                {
                    if (item is InformationLayoutItemRecord rec)
                    {
                        list.Add(rec.Clone());
                    }
                    else if (item is JsonElement el)
                    {
                        var deserialized = JsonSerializer.Deserialize<InformationLayoutItemRecord>(el.GetRawText(), SerializerOptions);
                        if (deserialized != null) list.Add(deserialized);
                    }
                }
                return list;
            }
        }

        // Handle List<MetricLayoutItemRecord> deep conversion
        if (targetType == typeof(List<MetricLayoutItemRecord>))
        {
            if (rawValue is System.Collections.IEnumerable enumerable)
            {
                var list = new List<MetricLayoutItemRecord>();
                foreach (var item in enumerable)
                {
                    if (item is MetricLayoutItemRecord rec)
                    {
                        list.Add(rec.Clone());
                    }
                    else if (item is JsonElement el)
                    {
                        var deserialized = JsonSerializer.Deserialize<MetricLayoutItemRecord>(el.GetRawText(), SerializerOptions);
                        if (deserialized != null) list.Add(deserialized);
                    }
                }
                return list;
            }
        }

        if (targetType == typeof(Color) && rawValue is string strColor)
        {
            return Color.Parse(strColor);
        }

        // Handle generic List<T>, IReadOnlyList<T>, IReadOnlyCollection<T>, IEnumerable<T>, IList<T>, ICollection<T> conversion
        // Guard: string implements IEnumerable but must not be treated as a character sequence here.
        if (targetType.IsGenericType && rawValue is not string)
        {
            var genericDef = targetType.GetGenericTypeDefinition();
            if (genericDef == typeof(List<>) ||
                genericDef == typeof(IReadOnlyList<>) ||
                genericDef == typeof(IReadOnlyCollection<>) ||
                genericDef == typeof(IEnumerable<>) ||
                genericDef == typeof(IList<>) ||
                genericDef == typeof(ICollection<>))
            {
                var itemType = targetType.GetGenericArguments()[0];
                if (rawValue is System.Collections.IEnumerable enumerable)
                {
                    var listType = typeof(List<>).MakeGenericType(itemType);
                    var listInstance = (System.Collections.IList)Activator.CreateInstance(listType)!;
                    foreach (var item in enumerable)
                    {
                        listInstance.Add(ConvertPropertyValue(item, itemType));
                    }
                    return listInstance;
                }
            }
        }

        // Handle single-dimensional array conversion (e.g. T[])
        // Guard: string implements IEnumerable but must not be treated as a character sequence here.
        if (targetType.IsArray && targetType.GetArrayRank() == 1 && rawValue is not string)
        {
            var itemType = targetType.GetElementType()!;
            if (rawValue is System.Collections.IEnumerable enumerable)
            {
                var items = new System.Collections.ArrayList();
                foreach (var item in enumerable)
                {
                    items.Add(ConvertPropertyValue(item, itemType));
                }
                var array = Array.CreateInstance(itemType, items.Count);
                items.CopyTo(array, 0);
                return array;
            }
        }

        var underlyingType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (underlyingType.IsEnum)
        {
            return rawValue is string strEnum ? Enum.Parse(underlyingType, strEnum) : Enum.ToObject(underlyingType, rawValue);
        }

        try
        {
            return Convert.ChangeType(rawValue, underlyingType, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            return targetType.IsValueType ? Activator.CreateInstance(targetType) : null;
        }
    }
}

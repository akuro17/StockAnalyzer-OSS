using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Avalonia.Views.Chart;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Defines the context group for drawing objects.
/// Objects are isolated within these groups.
/// </summary>
public enum ChartDrawingContextType
{
    Standard,       // Candle, Bar, HeikinAshi
    Linear,         // Line, Area
    Kagi,
    Renko,
    PointAndFigure,
    ThreeLineBreak,
    ReverseWatch
}

/// <summary>
/// Chart object manager service (manages all drawable objects)
/// capable of switching contexts based on chart type.
/// Guarantees ZeroAllocation rendering/hit testing and strict ZIndex physical alignment (Invariant I-01).
/// </summary>
public class ChartObjectManager
{
    // UI-thread ownership, separate from render lifetime and notification batching.
    internal sealed record GroupHost(Func<DrawingDocumentState> Capture,
        Func<DrawingDocumentState,AiDrawingGroupGraph.AdoptionDraft,Core.Services.Drawing.AiDrawingWriteService,Core.Services.SymbolLookupSnapshot?,System.Threading.CancellationToken,
            System.Threading.Tasks.Task<Services.Drawing.ChartDrawingRepository.GroupCommit>> Commit,
        Action<DrawingDocumentState,Drawing.Serialization.MaterializedDrawingDocument,Services.Drawing.ChartDrawingRepository.GroupCommit> Publish);
    internal sealed record AdoptionHost(Func<bool> IsCurrent,Action Release,Func<System.Threading.Tasks.Task> PersistAccepted,GroupHost? Group=null);
    internal Func<StockAnalyzer.Core.Models.Drawing.DrawingDocumentKey,AdoptionHost?>? ReserveAdoptionHost { get; set; }
    internal Func<DrawingDocumentKey,AdoptionHost?>? ReserveGroupHost {get;set;}
    internal AdoptionLease? Adoption { get; private set; }
    private long _contextGeneration;

    internal AdoptionLease? TryBeginAdoption(StockAnalyzer.Core.Models.Drawing.DrawingDocumentKey key,
        ChartDrawingContextType context,long revision,System.Threading.CancellationToken ct,bool group=false)
    {
        if (Adoption is not null || CurrentContext!=context || Revision!=revision) return null;
        var reserve=group?ReserveGroupHost:ReserveAdoptionHost;
        var host=reserve?.Invoke(key);
        if ((group || reserve is not null) && host is null) return null;
        return Adoption=new AdoptionLease(this,context,host,ct);
    }

    internal sealed class AdoptionLease : IDisposable
    {
        private readonly ChartObjectManager _manager;
        private readonly ChartDrawingContextType _context;
        private readonly long _generation;
        private readonly AdoptionHost? _host;
        private readonly System.Threading.CancellationTokenSource _lifetime;
        private readonly List<(string? Slot,bool OriginBound,Action Operation)> _requests=new();
        private Action? _close;
        internal IChartObject? Copy { get; set; }
        internal bool Removing { get; private set; }
        internal System.Threading.CancellationToken Token => _lifetime.Token;
        internal bool Closing => _close is not null;
        private readonly System.Threading.Tasks.TaskCompletionSource _released=new(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        internal System.Threading.Tasks.Task Released=>_released.Task;
        internal long? PersistedAtRevision { get; set; }
        internal AdoptionLease(ChartObjectManager manager,ChartDrawingContextType context,AdoptionHost? host,System.Threading.CancellationToken ct)
        { _manager=manager;_context=context;_generation=manager._contextGeneration;_host=host;_lifetime=System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct); }

        internal GroupHost? Group => _host?.Group;
        internal bool AtOrigin => _manager._contextGeneration==_generation && _manager.CurrentContext==_context && (_host?.IsCurrent()??true);
        internal bool IsRegistered => AtOrigin && Copy is not null && ReferenceEquals(_manager.GetObject(Copy.Id),Copy);
        internal System.Threading.Tasks.Task PersistAccepted() => _host?.PersistAccepted()??System.Threading.Tasks.Task.CompletedTask;
        internal void Defer(string? slot,Action action,bool originBound=true)
        {
            if (Closing) return;
            if (slot is not null) _requests.RemoveAll(x=>x.Slot==slot);
            _requests.Add((slot,originBound,action));
        }
        internal void RequestClose(Action close)
        {
            if (Closing) return;
            _close=close;_requests.Clear();_lifetime.Cancel();
        }
        internal bool RemoveTransferred()
        {
            if (!IsRegistered) return false;
            Removing=true;
            try { return _manager.RemoveObject(Copy!.Id); }
            finally { Removing=false; }
        }
        public void Dispose()
        {
            if (!ReferenceEquals(_manager.Adoption,this)) return;
            _manager.Adoption=null;
            _host?.Release();_lifetime.Dispose();
            try
            {
                if (_close is not null) { _close();return; }
                foreach(var (_,originBound,action) in _requests)
                    if (!originBound || AtOrigin) action();
            }
            finally { _released.TrySetResult(); }
        }
    }

    // Context Storage
    private readonly Dictionary<ChartDrawingContextType, List<IChartObject>> _contextStore
        = new Dictionary<ChartDrawingContextType, List<IChartObject>>();

    // Current Context State
    private List<IChartObject> _currentObjects = new List<IChartObject>();
    private ChartDrawingContextType _currentContext = ChartDrawingContextType.Standard;

    // Link groups (one registry per context, mirroring _contextStore)
    private readonly Dictionary<ChartDrawingContextType, ObjectLinkGroupRegistry> _linkRegistries
        = new Dictionary<ChartDrawingContextType, ObjectLinkGroupRegistry>();
    private ObjectLinkGroupRegistry _currentLinks = new ObjectLinkGroupRegistry();

    // Render scope (the render thread walks a snapshot of the list; a removed object is disposed only after the last frame in flight).
    // _renderScopeLock guards: every structural change of a context list, the snapshot copy, the scope counter and the deferred list.
    // No callback (Render, Dispose, events) ever runs while it is held.
    private readonly object _renderScopeLock = new object();
    private int _activeRenderScopes;
    private List<IChartObject>? _deferredRetirements;

    // Render scenes that keep references to the objects between frames (LayeredDrawingScene). Copy-on-write: replaced under _renderScopeLock, read without it.
    private IRenderSceneRetirementListener[] _retirementListeners = Array.Empty<IRenderSceneRetirementListener>();

    private readonly HashSet<Guid> _selectedIds = new HashSet<Guid>();
    private readonly HashSet<Guid> _lockedIds = new HashSet<Guid>();
    // Visibility has no separate id set: IChartObject.IsVisible is the single source (ChartObjectVisibilityInvariantTests).
    // Batch notification management
    private int _batchDepth = 0;
    private bool _hasPendingChanged = false;

    internal PinnedDrawingProjection Projections { get; }
    internal IReadOnlyList<IChartObject> ActiveDrawings => _currentObjects;

    internal List<IChartObject> GetAllManagedObjects()
    {
        var all = new List<IChartObject>();
        foreach (var list in _contextStore.Values)
        {
            all.AddRange(list);
        }
        return all;
    }

    public ChartObjectManager()
    {
        Projections = new(this);
        // Initialize store
        foreach (ChartDrawingContextType type in Enum.GetValues(typeof(ChartDrawingContextType)))
        {
            _contextStore[type] = new List<IChartObject>();
            _linkRegistries[type] = new ObjectLinkGroupRegistry();
        }
        _currentObjects = _contextStore[_currentContext];
        _currentLinks = _linkRegistries[_currentContext];
    }

    /// <summary>All managed objects in current context (read-only)</summary>
    public IReadOnlyList<IChartObject> Objects => _currentObjects.AsReadOnly();

    /// <summary>Currently selected object (first one found in current context)</summary>
    public IChartObject? SelectedObject => _currentObjects.FirstOrDefault(o => o.IsSelected);

    /// <summary>IDs of all currently selected objects in current context</summary>
    public IReadOnlyCollection<Guid> SelectedIds => _selectedIds;

    /// <summary>Currently selected objects in current context</summary>
    public IReadOnlyList<IChartObject> SelectedObjects
    {
        get
        {
            if (_selectedIds.Count == 0) return Array.Empty<IChartObject>();
            var list = new List<IChartObject>(_selectedIds.Count);
            for (int i = 0; i < _currentObjects.Count; i++)
            {
                var obj = _currentObjects[i];
                if (_selectedIds.Contains(obj.Id))
                {
                    list.Add(obj);
                }
            }
            return list;
        }
    }

    private Objects.InformationObject? _informationObject;

    /// <summary>
    /// Gets the current InformationObject instance if one exists in the active context, otherwise null.
    /// Provides O(1) allocation-free access for high-frequency render/hover paths.
    /// </summary>
    public Objects.InformationObject? InformationObject
    {
        get
        {
            if (_informationObject != null) return _informationObject;
            for (int i = 0; i < _currentObjects.Count; i++)
            {
                if (_currentObjects[i] is Objects.InformationObject info)
                {
                    _informationObject = info;
                    return info;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Whether anything is currently selected. O(1) (backed by _selectedIds, which SwitchContext
    /// clears on every context change), unlike SelectedObject's LINQ scan.
    /// </summary>
    public bool HasSelection => _selectedIds.Count > 0;

    /// <summary>active context type</summary>
    public ChartDrawingContextType CurrentContext => _currentContext;

    /// <summary>
    /// Raised whenever a user-driven mutation changes the current context's
    /// object list or object states (requires disk persistence).
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// Raised whenever the object collection is modified, reloaded from persistence, or cleared.
    /// Used by UI consumers (DrawingObjectsViewModel, ChartBaseControl) to sync UI without re-persisting.
    /// </summary>
    public event Action? Synced;

    /// <summary>
    /// Monotonically increasing revision counter incremented on every object mutation or context switch.
    /// Used by rendering caches to detect changes.
    /// </summary>
    public long Revision { get; private set; } = 1;

    /// <summary>
    /// Starts a batch update scope, suppressing Changed events until the scope is disposed.
    /// </summary>
    public IDisposable BeginBatch()
    {
        _batchDepth++;
        return new BatchScope(this);
    }

    private void EndBatch()
    {
        _batchDepth--;
        if (_batchDepth <= 0)
        {
            _batchDepth = 0;
            if (_hasPendingChanged)
            {
                _hasPendingChanged = false;
                Changed?.Invoke();
                Synced?.Invoke();
            }
        }
    }

    private void NotifyChanged()
    {
        unchecked
        {
            Revision++;
        }
        if (_batchDepth > 0)
        {
            _hasPendingChanged = true;
        }
        else
        {
            Changed?.Invoke();
            Synced?.Invoke();
        }
    }

    private void RecalculateZIndices()
    {
        for (int i = 0; i < _currentObjects.Count; i++)
        {
            _currentObjects[i].ZIndex = i;
        }
    }

    /// <summary>
    /// Switches the active drawing context.
    /// Persists objects of the previous context and loads objects of the new context.
    /// </summary>
    public void SwitchContext(ChartDrawingContextType newContext)
    {
        if (Adoption is { } pending) { var target=newContext;pending.Defer("context",()=>SwitchContext(target),false);return; }
        if (_currentContext == newContext) return;
        _contextGeneration++;

        // Deselect all before switching to avoid phantom selections
        DeselectAll();

        _currentContext = newContext;
        _informationObject = null;

        lock (_renderScopeLock)
        {
            if (!_contextStore.TryGetValue(newContext, out var objects))
            {
                objects = new List<IChartObject>();
                _contextStore[newContext] = objects;
            }

            _currentObjects = objects;
        }

        _currentLinks = GetLinkRegistry(newContext);
        RecalculateZIndices();
        _lockedIds.Clear();
        foreach (var obj in _currentObjects)
        {
            if (obj.IsLocked) _lockedIds.Add(obj.Id);
        }
        unchecked
        {
            Revision++;
        }
    }

    /// <summary>Add object to manager (Current Context)</summary>
    public bool AddObject(IChartObject chartObject)
    {
        if (chartObject == null || chartObject.Id == Guid.Empty) return false;
        if (_currentObjects.Any(o => o.Id == chartObject.Id)) return false;
        if (chartObject is Objects.InformationObject info)
        {
            if (InformationObject != null) return false;
            _informationObject = info;
        }

        chartObject.ZIndex = _currentObjects.Count;
        lock (_renderScopeLock)
        {
            _currentObjects.Add(chartObject);
        }
        NotifyChanged();
        return true;
    }

    /// <summary>
    /// Attaches a tab-retained <see cref="Objects.InformationObject"/> into the active context
    /// without raising <see cref="Changed"/> (prevents spurious per-ticker repository saves).
    /// </summary>
    internal void RestoreInformationObject(Objects.InformationObject info)
    {
        if (info == null || InformationObject != null) return;
        _informationObject = info;
        info.ZIndex = _currentObjects.Count;
        lock (_renderScopeLock)
        {
            _currentObjects.Add(info);
        }
        unchecked
        {
            Revision++;
        }
        Synced?.Invoke();
    }

    /// <summary>
    /// Detaches and returns the current <see cref="Objects.InformationObject"/> without disposing it.
    /// </summary>
    internal Objects.InformationObject? DetachInformationObject()
    {
        var info = InformationObject;
        if (info == null) return null;

        lock (_renderScopeLock)
        {
            _currentObjects.Remove(info);
        }
        _informationObject = null;
        _selectedIds.Remove(info.Id);
        _lockedIds.Remove(info.Id);
        RecalculateZIndices();
        unchecked
        {
            Revision++;
        }
        Synced?.Invoke();
        return info;
    }

    /// <summary>
    /// Routes a previously detached drawing object through the Render Scope retirement queue
    /// so active render frames drop scene references cleanly before disposal.
    /// </summary>
    internal void RetireDetachedObject(IChartObject? chartObject)
    {
        if (chartObject == null) return;
        DisposeRetiredObjects(new List<IChartObject>(1) { chartObject });
    }

    internal Action<string>? ReportGroupRefusal {get;set;}
    internal bool RefuseGroupRemoval(Guid id) => GetObject(id) is {} obj && Serialization.DrawingDocumentCodec.IsGroupMember(obj) && ReportRefusal();
    internal bool RefuseGroupRemoval(IEnumerable<Guid> ids) => ids.Any(RefuseGroupRemoval);
    internal bool CanRestoreGroup(FrozenContextState state) =>
        !_currentObjects.Any(o=>!Serialization.DrawingDocumentCodec.PreservesGroup(o,state)) || !ReportRefusal();
    private bool ReportRefusal()
    {
        ReportGroupRefusal?.Invoke(Services.LocalizationManager.Instance["Objects_GroupLeafProtected"]);return true;
    }

    /// <summary>Remove object by ID (Current Context). Locked objects cannot be deleted.</summary>
    public bool RemoveObject(Guid id)
    {
        if (Adoption is { Removing:false, Copy:{ } target } pending && target.Id==id && ReferenceEquals(GetObject(id),target))
        {
            pending.Defer(null,()=>{if(ReferenceEquals(GetObject(target.Id),target)) RemoveObject(target.Id);});
            return false; // not removed synchronously
        }
        if (id == Guid.Empty || RefuseGroupRemoval(id)) return false;
        int index = _currentObjects.FindIndex(o => o.Id == id);
        if (index < 0) return false;

        if (IsLocked(id)) return false; // Reject deletion of locked objects

        if (_currentObjects[index] is Objects.InformationObject)
        {
            _informationObject = null;
        }

        IChartObject removedObject = _currentObjects[index];
        lock (_renderScopeLock)
        {
            _currentObjects.RemoveAt(index);
        }
        _selectedIds.Remove(id);
        _lockedIds.Remove(id);
        _currentLinks.OnObjectRemoved(id);
        RecalculateZIndices();
        NotifyChanged();
        DisposeRetiredObjects(new List<IChartObject>(1) { removedObject });
        return true;
    }

    /// <summary>Get object by ID (Current Context)</summary>
    public IChartObject? GetObject(Guid id)
    {
        return _currentObjects.FirstOrDefault(o => o.Id == id);
    }

    /// <summary>
    /// Duplicates the specified drawing object into the current context.
    /// The duplicated object receives a new unique ID, is unlocked, made visible, and selected.
    /// </summary>
    /// <param name="id">The ID of the object to duplicate.</param>
    /// <param name="timeOffset">Optional time offset to shift the duplicated object.</param>
    /// <param name="priceOffset">Optional price offset to shift the duplicated object.</param>
    /// <returns>The newly created clone if successful; otherwise null.</returns>
    public IChartObject? DuplicateObject(Guid id, TimeSpan? timeOffset = null, decimal? priceOffset = null)
    {
        if (id == Guid.Empty) return null;
        var source = GetObject(id);
        if (source == null) return null;

        var concreteType = source.GetType();
        var clone = Serialization.ChartObjectInstanceFactory.Create(concreteType);

        // Copy points
        clone.Points.Clear();
        clone.Points.AddRange(source.Points);

        // Copy properties (except Id, IsSelected, ZIndex, Points)
        foreach (var prop in concreteType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (prop.Name is "Id" or "IsSelected" or "ZIndex" or "Points") continue;
            if (prop.GetIndexParameters().Length > 0) continue;
            if (!prop.CanRead) continue;
            if (prop.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() != null) continue;
            var setter = prop.GetSetMethod(nonPublic: true);
            if (setter == null) continue;

            try
            {
                var val = prop.GetValue(source);
                setter.Invoke(clone, new[] { val });
            }
            catch
            {
                // Best-effort property copy
            }
        }

        clone.IsVisible = true;
        clone.IsLocked = false;

        // Apply optional offset if specified
        if (timeOffset.HasValue || priceOffset.HasValue)
        {
            clone.Translate(timeOffset ?? TimeSpan.Zero, priceOffset ?? 0m);
            if (timeOffset.HasValue && timeOffset.Value != TimeSpan.Zero && DrawingPlacementPolicy.IsMainVisibleStartEnabled(clone))
            {
                DrawingPlacementPolicy.DisableMainVisibleStart(clone);
            }
        }

        if (AddObject(clone))
        {
            var srcMode = GetMoveAxisMode(id);
            SetMoveAxisMode(clone.Id, srcMode);
            SelectObject(clone.Id);
            return clone;
        }

        return null;
    }

    /// <summary>
    /// Duplicates multiple drawing objects in the current context, applying offsets,
    /// re-mapping internal link groups, and selecting all newly duplicated objects.
    /// </summary>
    public IReadOnlyList<IChartObject> DuplicateObjects(
        IReadOnlyList<Guid> ids,
        TimeSpan? timeOffset = null,
        decimal? priceOffset = null)
    {
        if (ids == null || ids.Count == 0) return Array.Empty<IChartObject>();

        var clones = new List<IChartObject>(ids.Count);
        var idMap = new Dictionary<Guid, Guid>();

        for (int i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            var source = GetObject(id);
            if (source == null) continue;

            var concreteType = source.GetType();
            var clone = Serialization.ChartObjectInstanceFactory.Create(concreteType);

            clone.Points.Clear();
            clone.Points.AddRange(source.Points);

            foreach (var prop in concreteType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (prop.Name is "Id" or "IsSelected" or "ZIndex" or "Points") continue;
                if (prop.GetIndexParameters().Length > 0) continue;
                if (!prop.CanRead) continue;
                if (prop.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() != null) continue;
                var setter = prop.GetSetMethod(nonPublic: true);
                if (setter == null) continue;

                try
                {
                    var val = prop.GetValue(source);
                    setter.Invoke(clone, new[] { val });
                }
                catch
                {
                    // Best-effort property copy
                }
            }

            clone.IsVisible = true;
            clone.IsLocked = false;

            if (timeOffset.HasValue || priceOffset.HasValue)
            {
                clone.Translate(timeOffset ?? TimeSpan.Zero, priceOffset ?? 0m);
                if (timeOffset.HasValue && timeOffset.Value != TimeSpan.Zero && DrawingPlacementPolicy.IsMainVisibleStartEnabled(clone))
                {
                    DrawingPlacementPolicy.DisableMainVisibleStart(clone);
                }
            }

            if (AddObject(clone))
            {
                var srcMode = GetMoveAxisMode(id);
                SetMoveAxisMode(clone.Id, srcMode);
                idMap[id] = clone.Id;
                clones.Add(clone);
            }
        }

        // Re-map internal link groups among the duplicated objects
        var processedParents = new HashSet<Guid>();
        for (int i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            if (GetLinkRole(id) == LinkRole.Parent && processedParents.Add(id))
            {
                if (idMap.TryGetValue(id, out var newParent) && TryGetLinkedMembers(id, out var members))
                {
                    var newChildren = new List<Guid>();
                    for (int m = 1; m < members.Count; m++)
                    {
                        if (idMap.TryGetValue(members[m], out var newChild))
                        {
                            newChildren.Add(newChild);
                        }
                    }
                    if (newChildren.Count > 0)
                    {
                        LinkObjects(newParent, newChildren);
                    }
                }
            }
        }

        if (clones.Count > 0)
        {
            SelectObjects(clones.Select(c => c.Id), clearExisting: true);
        }

        return clones;
    }

    /// <summary>Gets the 0-based physical Z-Index of the object in the current context.</summary>
    public int GetZIndex(Guid id) => _currentObjects.FindIndex(o => o.Id == id);

    /// <summary>Checks whether the object can be moved one step forward (towards top-most / higher ZIndex).</summary>
    public bool CanBringForward(Guid id)
    {
        int index = _currentObjects.FindIndex(o => o.Id == id);
        return index >= 0 && index < _currentObjects.Count - 1;
    }

    /// <summary>Checks whether the object can be moved one step backward (towards bottom-most / lower ZIndex).</summary>
    public bool CanSendBackward(Guid id)
    {
        int index = _currentObjects.FindIndex(o => o.Id == id);
        return index > 0;
    }

    /// <summary>
    /// Checks whether the object has an explicit per-object movement axis constraint, as opposed to
    /// following the chart-wide default (<see cref="Views.Chart.ChartInteractionController.MoveAxisMode"/>).
    /// Reads directly from <see cref="IChartObject.IsMoveAxisModeExplicit"/> (a real persisted
    /// per-object property, set by <see cref="SetMoveAxisMode"/>), so an explicit choice of XY itself
    /// still counts as explicit and is not confused with "never touched", and this survives a reload
    /// like any other persisted field.
    /// </summary>
    public bool HasExplicitMoveAxisMode(Guid id)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        return obj?.IsMoveAxisModeExplicit ?? false;
    }

    /// <summary>
    /// Gets the movement axis constraint mode for the specified object. Reads directly from
    /// <see cref="IChartObject.MoveAxisMode"/> (a real per-object property, like <see cref="IChartObject.IsLocked"/>),
    /// so this reflects whatever was last persisted -- no separate runtime cache to fall out of sync.
    /// </summary>
    public DrawingMoveAxisMode GetMoveAxisMode(Guid id)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        return obj?.MoveAxisMode ?? DrawingMoveAxisMode.XY;
    }

    /// <summary>
    /// Sets the movement axis constraint mode for the specified object.
    /// </summary>
    public void SetMoveAxisMode(Guid id, DrawingMoveAxisMode mode)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        if (obj == null) return;
        obj.MoveAxisMode = mode;
        obj.IsMoveAxisModeExplicit = true;
        NotifyChanged();
    }

    /// <summary>Checks whether the object is locked in the current context.</summary>
    public bool IsLocked(Guid id)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        return obj != null && (_lockedIds.Contains(id) || obj.IsLocked);
    }

    /// <summary>Checks whether the object is visible in the current context.</summary>
    public bool IsVisible(Guid id)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        return obj != null && obj.IsVisible;
    }

    /// <summary>
    /// Hit test at screen coordinate (Top-most to Bottom-most, ZeroAllocation backward loop).
    /// Invisible objects are ignored. Locked objects are included so they can be selected or inspected.
    /// If targetPanelIndex is specified, only objects belonging to that panel are evaluated.
    /// </summary>
    public IChartObject? GetObjectAt(global::Avalonia.Point screenPoint, ICoordinateTransform transform, int? targetPanelIndex = null)
    {
        var list = _currentObjects;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var obj = list[i];
            if (targetPanelIndex.HasValue && obj.PanelIndex != targetPanelIndex.Value) continue;
            if (!IsVisible(obj.Id)) continue;

            if (PinnedDrawingProjection.Resolve(obj) is { } visible &&
                TransformedGroupRegistry.HitLeaf(visible,screenPoint,transform,Common.ChartConstants.DefaultHitTestTolerance))
            {
                return obj;
            }
        }
        return null;
    }

    /// <summary>
    /// Select object by ID.
    /// Invisible objects cannot be selected.
    /// </summary>
    public bool SelectObject(Guid id)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        if (obj == null || !IsVisible(id))
        {
            return false;
        }

        _selectedIds.Clear();
        _selectedIds.Add(id);
        UpdateSelectionState();
        NotifyChanged();
        return true;
    }

    /// <summary>
    /// Selects multiple objects by their IDs.
    /// If clearExisting is true, previous selection is cleared before adding new objects.
    /// Invisible objects are excluded.
    /// </summary>
    public bool SelectObjects(IEnumerable<Guid> ids, bool clearExisting = true)
    {
        if (ids == null) return false;

        if (clearExisting)
        {
            _selectedIds.Clear();
        }

        bool changed = false;
        foreach (var id in ids)
        {
            if (id != Guid.Empty && IsVisible(id) && _currentObjects.Any(o => o.Id == id))
            {
                if (_selectedIds.Add(id))
                {
                    changed = true;
                }
            }
        }

        UpdateSelectionState();
        NotifyChanged();
        return changed || clearExisting;
    }

    /// <summary>
    /// Toggles the selection state of the specified object.
    /// Invisible objects cannot be selected.
    /// </summary>
    public bool ToggleSelectObject(Guid id)
    {
        if (id == Guid.Empty || !IsVisible(id) || !_currentObjects.Any(o => o.Id == id))
        {
            return false;
        }

        if (_selectedIds.Contains(id))
        {
            _selectedIds.Remove(id);
        }
        else
        {
            _selectedIds.Add(id);
        }

        UpdateSelectionState();
        NotifyChanged();
        return true;
    }

    /// <summary>Deselect all objects</summary>
    public void DeselectAll()
    {
        _selectedIds.Clear();
        UpdateSelectionState();
        NotifyChanged();
    }

    private void UpdateSelectionState()
    {
        for (int i = 0; i < _currentObjects.Count; i++)
        {
            var obj = _currentObjects[i];
            obj.IsSelected = _selectedIds.Contains(obj.Id);
        }
    }

    /// <summary>
    /// Render all visible objects in current context belonging to the specified panel (sorted by ZIndex).
    /// panelIndex: -1 for Main Chart, 0..K-1 for SubWindow panels.
    /// </summary>
    public void RenderPanel(SKCanvas canvas, int panelIndex, ICoordinateTransform transform)
    {
        // Scope start: copy the list into a pooled array and count the frame in flight in ONE locked step, so a concurrent
        // RemoveObject either misses the frame (object not in the copy) or sees it (disposal deferred); no gap in between.
        IChartObject[] snapshot;
        int count;
        lock (_renderScopeLock)
        {
            List<IChartObject> list = _currentObjects;
            count = list.Count;
            snapshot = ArrayPool<IChartObject>.Shared.Rent(count);
            list.CopyTo(snapshot, 0);
            _activeRenderScopes++;
        }

        try
        {
            for (int i = 0; i < count; i++)
            {
                IChartObject obj = snapshot[i];
                // Same rule as IsVisible(id), read from the snapshot object (IsVisible(id) would enumerate the live list).
                if (obj.PanelIndex == panelIndex && obj.IsVisible)
                {
                    if (PinnedDrawingProjection.Resolve(obj) is { } visible) TransformedGroupRegistry.RenderLeaf(canvas,visible,transform);
                }
            }
        }
        finally
        {
            EndRenderScope(snapshot, count);
        }
    }

    /// <summary>Leaves a render scope (always reached through finally): returns the snapshot and disposes what was removed meanwhile.</summary>
    private void EndRenderScope(IChartObject[] snapshot, int count)
    {
        // Drop the references first: a pooled array must not keep removed objects alive.
        Array.Clear(snapshot, 0, count);
        ArrayPool<IChartObject>.Shared.Return(snapshot);

        List<IChartObject>? due = LeaveRenderScopeAndTakeDue();
        if (due != null)
        {
            DisposeAll(due);
        }
    }

    /// <summary>The one place that counts a frame out: decrements the counter and, for the last frame in flight, hands over what was removed meanwhile.</summary>
    private List<IChartObject>? LeaveRenderScopeAndTakeDue()
    {
        lock (_renderScopeLock)
        {
            // A scope is left exactly once. A counter that went below zero would hide a frame in flight later, so it is never allowed to.
            System.Diagnostics.Debug.Assert(_activeRenderScopes > 0, "A render scope was left more often than it was entered.");
            if (_activeRenderScopes > 0)
            {
                _activeRenderScopes--;
            }

            if (_activeRenderScopes == 0 && _deferredRetirements != null)
            {
                List<IChartObject> due = _deferredRetirements;
                _deferredRetirements = null;
                // An object added back before the frame ended is managed again and must stay alive.
                due.RemoveAll(IsManaged);
                return due;
            }
        }

        return null;
    }

    /// <summary>
    /// Counts one frame in flight that renders from references it keeps outside this manager (the layered scene): an object removed while the scope is
    /// open is disposed when the last open scope ends, not at once. Enter it <b>before</b> the frame reads any scene array and leave it in a
    /// <c>finally</c> (a <c>using</c> does that): a scope that is never left defers every later disposal for good. Scopes nest (the manager's own
    /// <see cref="RenderPanel"/> opens one too). The scope is a struct; entering and leaving it allocates nothing.
    /// </summary>
    public RenderScope BeginRenderScope()
    {
        lock (_renderScopeLock)
        {
            _activeRenderScopes++;
        }

        return new RenderScope(this);
    }

    /// <summary>Leaves the scope of a render host. A frame runs on the render thread, where a throwing disposal must not end the frame: a failure is logged, not rethrown.</summary>
    private void EndRenderScopeOfHost()
    {
        List<IChartObject>? due = LeaveRenderScopeAndTakeDue();
        if (due == null) return;

        try
        {
            DisposeAll(due);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Disposing a removed drawing object failed when the last frame in flight ended.");
        }
    }

    /// <summary>The handle of <see cref="BeginRenderScope"/>; dispose it exactly once (<c>using</c>).</summary>
    public readonly struct RenderScope : IDisposable
    {
        private readonly ChartObjectManager? _manager;

        internal RenderScope(ChartObjectManager manager) => _manager = manager;

        public void Dispose() => _manager?.EndRenderScopeOfHost();
    }

    /// <summary>
    /// Registers a render scene that must hear about removals (see <see cref="IRenderSceneRetirementListener"/>). Dispose the result to unregister
    /// (idempotent). A scene that is registered but no longer rendered is harmless; an unregistered one is not protected.
    /// </summary>
    public IDisposable AttachRetirementListener(IRenderSceneRetirementListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_renderScopeLock)
        {
            var next = new IRenderSceneRetirementListener[_retirementListeners.Length + 1];
            Array.Copy(_retirementListeners, next, _retirementListeners.Length);
            next[^1] = listener;
            _retirementListeners = next;
        }

        return new RetirementListenerRegistration(this, listener);
    }

    /// <summary>Number of registered scenes (a hook for the wiring tests).</summary>
    internal int RetirementListenerCount => System.Threading.Volatile.Read(ref _retirementListeners).Length;

    private void DetachRetirementListener(IRenderSceneRetirementListener listener)
    {
        lock (_renderScopeLock)
        {
            int index = Array.IndexOf(_retirementListeners, listener);
            if (index < 0) return;

            var next = new IRenderSceneRetirementListener[_retirementListeners.Length - 1];
            Array.Copy(_retirementListeners, 0, next, 0, index);
            Array.Copy(_retirementListeners, index + 1, next, index, next.Length - index);
            _retirementListeners = next;
        }
    }

    private sealed class RetirementListenerRegistration : IDisposable
    {
        private ChartObjectManager? _manager;
        private readonly IRenderSceneRetirementListener _listener;

        public RetirementListenerRegistration(ChartObjectManager manager, IRenderSceneRetirementListener listener)
        {
            _manager = manager;
            _listener = listener;
        }

        public void Dispose()
        {
            ChartObjectManager? manager = System.Threading.Interlocked.Exchange(ref _manager, null);
            manager?.DetachRetirementListener(_listener);
        }
    }

    /// <summary>
    /// Render all visible objects in current context sorted by ZIndex (ZeroAllocation forward loop).
    /// Defaults to Main Chart objects (PanelIndex == -1) for backwards compatibility.
    /// </summary>
    public void Render(SKCanvas canvas, ICoordinateTransform transform)
    {
        RenderPanel(canvas, -1, transform);
    }

    /// <summary>ZIndex modification: bring one step forward (towards top-most)</summary>
    public bool BringForward(Guid id)
    {
        int index = _currentObjects.FindIndex(o => o.Id == id);
        if (index < 0 || index >= _currentObjects.Count - 1) return false;

        lock (_renderScopeLock)
        {
            (_currentObjects[index], _currentObjects[index + 1]) = (_currentObjects[index + 1], _currentObjects[index]);
        }
        RecalculateZIndices();
        NotifyChanged();
        return true;
    }

    /// <summary>ZIndex modification: send one step backward (towards bottom-most)</summary>
    public bool SendBackward(Guid id)
    {
        int index = _currentObjects.FindIndex(o => o.Id == id);
        if (index <= 0) return false;

        lock (_renderScopeLock)
        {
            (_currentObjects[index], _currentObjects[index - 1]) = (_currentObjects[index - 1], _currentObjects[index]);
        }
        RecalculateZIndices();
        NotifyChanged();
        return true;
    }

    /// <summary>ZIndex modification: bring directly to top-most</summary>
    public bool BringToFront(Guid id)
    {
        int index = _currentObjects.FindIndex(o => o.Id == id);
        if (index < 0 || index == _currentObjects.Count - 1) return false;

        lock (_renderScopeLock)
        {
            var obj = _currentObjects[index];
            _currentObjects.RemoveAt(index);
            _currentObjects.Add(obj);
        }
        RecalculateZIndices();
        NotifyChanged();
        return true;
    }

    /// <summary>ZIndex modification: send directly to bottom-most</summary>
    public bool SendToBack(Guid id)
    {
        int index = _currentObjects.FindIndex(o => o.Id == id);
        if (index <= 0) return false;

        lock (_renderScopeLock)
        {
            var obj = _currentObjects[index];
            _currentObjects.RemoveAt(index);
            _currentObjects.Insert(0, obj);
        }
        RecalculateZIndices();
        NotifyChanged();
        return true;
    }

    /// <summary>
    /// Toggles the lock state of an object.
    /// If locked while selected, automatically clears selection to preserve Invariant I-03.
    /// </summary>
    public bool ToggleLock(Guid id)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        if (obj == null) return false;

        if (IsLocked(id))
        {
            _lockedIds.Remove(id);
            obj.IsLocked = false;
        }
        else
        {
            _lockedIds.Add(id);
            obj.IsLocked = true;
        }
        NotifyChanged();
        return true;
    }

    /// <summary>
    /// Sets the object's user-assigned display name (<see cref="IChartObject.CustomName"/>).
    /// Pass null or empty to clear the custom name and fall back to the localized type name.
    /// </summary>
    public bool RenameObject(Guid id, string? name)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        if (obj == null) return false;

        obj.CustomName = string.IsNullOrWhiteSpace(name) ? null : name;
        NotifyChanged();
        return true;
    }

    /// <summary>
    /// Notifies subscribers (chart canvas redraw + disk persistence) after a caller has already
    /// mutated an object's properties directly rather than through one of this manager's own
    /// mutator methods above -- e.g. <see cref="Views.Dialogs.DrawingSettingsDialog"/> writes
    /// Color/Thickness/tool-specific settings straight onto the model. Without this call, neither
    /// <see cref="Changed"/> (persistence) nor <see cref="Synced"/> (canvas <c>InvalidateVisual</c>)
    /// fires, so the edit is silently invisible until some unrelated interaction forces a repaint.
    /// </summary>
    public bool NotifyObjectChanged(Guid id)
    {
        if (id == Guid.Empty || !_currentObjects.Any(o => o.Id == id)) return false;
        NotifyChanged();
        return true;
    }

    /// <summary>
    /// Moves the object's <see cref="IChartObject.AnchorPointIndex"/> one step clockwise (as the
    /// point would appear on screen) to the next control point, per <see cref="AnchorPointOrderHelper"/>.
    /// Wraps back to the first point after the last one. No-op (returns false) for objects with
    /// fewer than 2 points, since no orientation/cycling is defined for those.
    /// </summary>
    public bool AdvanceAnchorPoint(Guid id)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        if (obj == null || obj.Points.Count < 2) return false;

        var candidatePoints = GetAnchorCandidatePoints(obj);
        var order = AnchorPointOrderHelper.GetClockwiseCycleOrder(candidatePoints);
        int currentPos = Array.IndexOf(order, obj.AnchorPointIndex);
        if (currentPos < 0) currentPos = -1; // unknown/out-of-range -> advance to order[0]

        obj.AnchorPointIndex = order[(currentPos + 1) % order.Length];
        NotifyChanged();
        return true;
    }

    /// <summary>
    /// Chart-space points <see cref="AnchorPointIndex"/> cycles through for an object. Most objects'
    /// real stored <see cref="IChartObject.Points"/> map 1:1 to their displayed selection handles.
    /// <see cref="RectangleObject"/> is rendered/dragged with 4 corner handles synthesized from only
    /// 2 stored points (see <see cref="RectangleObject.Render"/>), so its 2 virtual corners are
    /// synthesized here too, matching that same corner math.
    /// </summary>
    internal static IReadOnlyList<ChartPoint> GetAnchorCandidatePoints(IChartObject obj)
    {
        if (obj is RectangleObject && obj.Points.Count >= 2)
        {
            var p1 = obj.Points[0];
            var p2 = obj.Points[1];
            return new[]
            {
                p1,
                new ChartPoint(p2.Time, p1.Price),
                p2,
                new ChartPoint(p1.Time, p2.Price)
            };
        }
        if (obj is ElliottWaveObject wave && wave.ActivePointCount < wave.Points.Count)
        {
            // Points beyond the displayed pattern's point count are stored but neither drawn nor given a handle, so AP must not reach them.
            // The prefix keeps the indices of Points, so AnchorPointIndex stays a valid index into obj.Points.
            return wave.Points.GetRange(0, wave.ActivePointCount);
        }
        return obj.Points;
    }

    /// <summary>
    /// Toggles visibility of an object.
    /// If hidden while selected, automatically clears selection to preserve Invariant I-03.
    /// </summary>
    public bool ToggleVisibility(Guid id)
    {
        var obj = _currentObjects.FirstOrDefault(o => o.Id == id);
        if (obj == null) return false;

        if (obj.IsVisible)
        {
            obj.IsVisible = false;
            if (obj.IsSelected)
            {
                obj.IsSelected = false;
                _selectedIds.Remove(id);
            }
        }
        else
        {
            obj.IsVisible = true;
        }
        NotifyChanged();
        return true;
    }

    /// <summary>Locks all objects in current context</summary>
    public void LockAll()
    {
        using (BeginBatch())
        {
            for (int i = 0; i < _currentObjects.Count; i++)
            {
                var obj = _currentObjects[i];
                _lockedIds.Add(obj.Id);
                obj.IsLocked = true;
            }
            NotifyChanged();
        }
    }

    /// <summary>Unlocks all objects in current context</summary>
    public void UnlockAll()
    {
        using (BeginBatch())
        {
            _lockedIds.Clear();
            for (int i = 0; i < _currentObjects.Count; i++)
            {
                _currentObjects[i].IsLocked = false;
            }
            NotifyChanged();
        }
    }

    /// <summary>Shows all objects in current context</summary>
    public void ShowAll()
    {
        using (BeginBatch())
        {
            for (int i = 0; i < _currentObjects.Count; i++)
            {
                _currentObjects[i].IsVisible = true;
            }
            NotifyChanged();
        }
    }

    /// <summary>Hides all objects in current context</summary>
    public void HideAll()
    {
        using (BeginBatch())
        {
            for (int i = 0; i < _currentObjects.Count; i++)
            {
                var obj = _currentObjects[i];
                obj.IsVisible = false;
                if (obj.IsSelected)
                {
                    obj.IsSelected = false;
                    _selectedIds.Remove(obj.Id);
                }
            }
            NotifyChanged();
        }
    }

    /// <summary>Deletes all UNLOCKED objects in current context</summary>
    public void DeleteAll()
    {
        if (RefuseGroupRemoval(_currentObjects.Where(o=>!IsLocked(o.Id)).Select(o=>o.Id))) return;
        if (Adoption is { } pending) { var rev=Revision;var ctx=CurrentContext;pending.Defer("delete-all",()=>{if(rev==Revision && ctx==CurrentContext)DeleteAll();});return; }
        var retiredObjects = new List<IChartObject>();
        using (BeginBatch())
        {
            for (int i = _currentObjects.Count - 1; i >= 0; i--)
            {
                var obj = _currentObjects[i];
                if (!IsLocked(obj.Id))
                {
                    if (obj is Objects.InformationObject)
                    {
                        _informationObject = null;
                    }
                    _selectedIds.Remove(obj.Id);
                    _lockedIds.Remove(obj.Id);
                    _currentLinks.OnObjectRemoved(obj.Id);
                    lock (_renderScopeLock)
                    {
                        _currentObjects.RemoveAt(i);
                    }
                    retiredObjects.Add(obj);
                }
            }
            RecalculateZIndices();
            NotifyChanged();
        }
        DisposeRetiredObjects(retiredObjects);
    }

    /// <summary>Clear all objects in ALL contexts (e.g. on new data load). Does not fire Changed (fires Synced).</summary>
    public void Clear()
    {
        if (Adoption is { } pending) { pending.Defer("clear",Clear);return; }
        _contextGeneration++;
        var retiredObjects = new List<IChartObject>();
        foreach (var contextList in _contextStore.Values)
        {
            AddRetiredObjects(retiredObjects, contextList);
            lock (_renderScopeLock)
            {
                contextList.Clear();
            }
        }
        foreach (var registry in _linkRegistries.Values)
        {
            registry.Clear();
        }
        DisposeRetiredObjects(retiredObjects);
        _informationObject = null;
        _selectedIds.Clear();
        _lockedIds.Clear();
        unchecked
        {
            Revision++;
        }
        Synced?.Invoke();
    }

    /// <summary>Get objects by type (Current Context)</summary>
    public IEnumerable<IChartObject> GetObjectsByType(ChartObjectType type)
    {
        return _currentObjects.Where(o => o.Type == type);
    }

    private ObjectLinkGroupRegistry GetLinkRegistry(ChartDrawingContextType context)
    {
        if (!_linkRegistries.TryGetValue(context, out var registry))
        {
            registry = new ObjectLinkGroupRegistry();
            _linkRegistries[context] = registry;
        }
        return registry;
    }

    /// <summary>
    /// Links <paramref name="childIds"/> under <paramref name="parentId"/> in the current context.
    /// Every id must exist in the current context. Fires <see cref="Changed"/> only when the link state changed.
    /// </summary>
    public LinkResult LinkObjects(Guid parentId, IReadOnlyList<Guid> childIds)
    {
        if (GetObject(parentId) == null) return LinkResult.UnknownObject;
        if (childIds != null)
        {
            for (int i = 0; i < childIds.Count; i++)
            {
                if (GetObject(childIds[i]) == null) return LinkResult.UnknownObject;
            }
        }

        var result = _currentLinks.TryLink(parentId, childIds!);
        if (result == LinkResult.Ok) NotifyChanged();
        return result;
    }

    /// <summary>Dissolves every group in the current context containing any of <paramref name="operandIds"/>. Returns groups dissolved.</summary>
    public int UnlinkObjects(IReadOnlyCollection<Guid> operandIds)
    {
        int dissolved = _currentLinks.UnlinkGroupsOf(operandIds);
        if (dissolved > 0) NotifyChanged();
        return dissolved;
    }

    /// <summary>Members ([parent, children...]) of the link group containing the object, allocation-free.</summary>
    public bool TryGetLinkedMembers(Guid id, out IReadOnlyList<Guid> members) => _currentLinks.TryGetMembers(id, out members);

    public LinkRole GetLinkRole(Guid id) => _currentLinks.GetRole(id);

    /// <summary>Link groups of the given context as persistence records (runtime ids mapped to persistent ids when a map is supplied).</summary>
    public IReadOnlyList<StockAnalyzer.Core.Models.Drawing.DrawingLinkGroupRecord> GetLinkGroupRecords(
        ChartDrawingContextType context,
        IReadOnlyDictionary<Guid, Guid>? runtimeToPersistentIds = null)
        => GetLinkRegistry(context).ToRecords(runtimeToPersistentIds);

    /// <summary>
    /// Restores link groups of the given context from persistence records. Members no longer present in that context
    /// are dropped. Does not fire <see cref="Changed"/> (restoration is not a user mutation).
    /// </summary>
    public void LoadLinkGroups(
        ChartDrawingContextType context,
        IReadOnlyList<StockAnalyzer.Core.Models.Drawing.DrawingLinkGroupRecord>? records,
        IReadOnlyDictionary<Guid, Guid>? persistentToRuntimeIds)
    {
        var live = new HashSet<Guid>();
        if (_contextStore.TryGetValue(context, out var list))
        {
            for (int i = 0; i < list.Count; i++) live.Add(list[i].Id);
        }
        GetLinkRegistry(context).Load(records, persistentToRuntimeIds, live);
    }

    /// <summary>Link groups of every context that has any, addressed by object position (for the legacy drawing payload).</summary>
    public Dictionary<ChartDrawingContextType, List<DrawingLinkGroupIndexRecord>> GetLinkGroupIndexRecords()
    {
        var result = new Dictionary<ChartDrawingContextType, List<DrawingLinkGroupIndexRecord>>();
        foreach (var (context, registry) in _linkRegistries)
        {
            if (registry.GroupCount == 0 || !_contextStore.TryGetValue(context, out var list)) continue;
            var records = registry.ToIndexRecords(list);
            if (records.Count > 0) result[context] = new List<DrawingLinkGroupIndexRecord>(records);
        }
        return result;
    }

    /// <summary>Restores link groups from positional records after <see cref="LoadSnapshot"/>. Does not fire <see cref="Changed"/>.</summary>
    public void LoadLinkGroupIndexRecords(
        ChartDrawingContextType context,
        IReadOnlyList<DrawingLinkGroupIndexRecord>? records)
    {
        if (!_contextStore.TryGetValue(context, out var list)) return;
        GetLinkRegistry(context).LoadFromIndexRecords(records, list);
    }

    /// <summary>Get object count (Current Context)</summary>
    public int Count => _currentObjects.Count;

    /// <summary>
    /// Captures a shallow copy of every context's object list, for persistence.
    /// The lists are copied (so later Add/Remove calls don't mutate the snapshot),
    /// but the IChartObject instances themselves are shared references.
    /// </summary>
    public Dictionary<ChartDrawingContextType, List<IChartObject>> GetSnapshot()
    {
        var snapshot = new Dictionary<ChartDrawingContextType, List<IChartObject>>();
        foreach (var kv in _contextStore)
        {
            snapshot[kv.Key] = new List<IChartObject>(kv.Value);
        }
        return snapshot;
    }

    /// <summary>
    /// Restores object lists for the given contexts (e.g. loaded from persistence),
    /// replacing the contents of each existing context's list in place so that
    /// _currentObjects (a reference into _contextStore) stays valid.
    /// Does not fire Changed (fires Synced).
    /// </summary>
    public void LoadSnapshot(Dictionary<ChartDrawingContextType, List<IChartObject>> data)
    {
        if (Adoption is { } pending)
        {
            var snapshot=data.ToDictionary(pair=>pair.Key,pair=>new List<IChartObject>(pair.Value));
            pending.Defer("restore",()=>LoadSnapshot(snapshot));return;
        }
        LoadSnapshotCore(data,true);
    }
    internal void PublishGroup(AdoptionLease lease,Drawing.Serialization.MaterializedDrawingDocument staged,Action prepareLayers)
    {
        if(!ReferenceEquals(Adoption,lease) || !lease.AtOrigin || lease.Closing) throw new InvalidOperationException("The committed group tab changed.");
        LoadSnapshotCore(staged.Objects,false);
        foreach(var (context,links) in staged.LinkGroups) LoadLinkGroups(context,links,staged.PersistentToRuntimeIds);
        prepareLayers();
        Synced?.Invoke();
    }
    private void LoadSnapshotCore(Dictionary<ChartDrawingContextType,List<IChartObject>> data,bool ordinary)
    {
        if(ordinary) _contextGeneration++;
        var retiredObjects = new List<IChartObject>();
        foreach (var kv in data)
        {
            // Replaced objects invalidate their links; callers restore groups afterwards via LoadLinkGroups.
            GetLinkRegistry(kv.Key).Clear();
            if (_contextStore.TryGetValue(kv.Key, out var list))
            {
                AddRetiredObjects(retiredObjects, list);
                lock (_renderScopeLock)
                {
                    list.Clear();
                    list.AddRange(kv.Value);
                }
            }
            else
            {
                lock (_renderScopeLock)
                {
                    _contextStore[kv.Key] = new List<IChartObject>(kv.Value);
                }
            }

            // Recalculate Z-indices for every loaded context
            for (int i = 0; i < _contextStore[kv.Key].Count; i++)
            {
                _contextStore[kv.Key][i].ZIndex = i;
            }
        }
        DisposeRetiredObjects(retiredObjects);
        _informationObject = null;
        _selectedIds.Clear();
        _lockedIds.Clear();
        foreach (var obj in _currentObjects)
        {
            if (obj.IsLocked) _lockedIds.Add(obj.Id);
        }
        unchecked
        {
            Revision++;
        }
        if(ordinary) Synced?.Invoke();
    }

    /// <summary>
    /// The one exit of every removal (<see cref="RemoveObject"/>, <see cref="DeleteAll"/>, <see cref="Clear"/>, <see cref="LoadSnapshot"/>), always in this order:
    /// the objects are already out of the lists; (1) the registered scenes drop them from their arrays; (2) only then is it decided, per object, whether it
    /// can be disposed at once or must wait for the frames in flight. The other order would let a frame that starts between the two steps read a scene array
    /// that still holds an object that has just been disposed.
    /// </summary>
    private void DisposeRetiredObjects(List<IChartObject> retiredObjects)
    {
        NotifyRetirementListeners(retiredObjects);
        for (int i = 0; i < retiredObjects.Count; i++)
        {
            DisposeIfNoLongerManaged(retiredObjects[i]);
        }
    }

    private void NotifyRetirementListeners(List<IChartObject> retiredObjects)
    {
        IRenderSceneRetirementListener[] listeners = System.Threading.Volatile.Read(ref _retirementListeners);
        if (listeners.Length == 0 || retiredObjects.Count == 0) return;

        // Only what no context holds any more: an object that LoadSnapshot put back stays in the scene.
        var gone = new List<IChartObject>(retiredObjects.Count);
        lock (_renderScopeLock)
        {
            for (int i = 0; i < retiredObjects.Count; i++)
            {
                if (!IsManaged(retiredObjects[i]))
                {
                    gone.Add(retiredObjects[i]);
                }
            }
        }

        if (gone.Count == 0) return;

        // Outside the lock (no callback runs while it is held).
        for (int i = 0; i < listeners.Length; i++)
        {
            listeners[i].OnObjectsRetired(gone);
        }
    }

    /// <summary>Whether any context's list still holds the object. Caller holds <see cref="_renderScopeLock"/> when a render thread may run.</summary>
    private bool IsManaged(IChartObject chartObject)
    {
        foreach (var contextList in _contextStore.Values)
        {
            for (int i = 0; i < contextList.Count; i++)
            {
                if (ReferenceEquals(contextList[i], chartObject)) return true;
            }
        }

        return false;
    }

    private void DisposeIfNoLongerManaged(IChartObject chartObject)
    {
        if (chartObject is not IDisposable disposable) return;

        lock (_renderScopeLock)
        {
            if (IsManaged(chartObject)) return;

            if (_activeRenderScopes > 0)
            {
                // A frame in flight may still hold the object: the last EndRenderScope disposes it.
                _deferredRetirements ??= new List<IChartObject>();
                if (!_deferredRetirements.Contains(chartObject))
                {
                    _deferredRetirements.Add(chartObject);
                }
                return;
            }
        }

        disposable.Dispose();
    }

    /// <summary>Disposes every object even when one Dispose throws; the first failure is rethrown afterwards.</summary>
    private static void DisposeAll(List<IChartObject> objects)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? firstFailure = null;
        for (int i = 0; i < objects.Count; i++)
        {
            try
            {
                (objects[i] as IDisposable)?.Dispose();
            }
            catch (Exception ex)
            {
                firstFailure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
        }

        firstFailure?.Throw();
    }

    private static void AddRetiredObjects(List<IChartObject> retiredObjects, List<IChartObject> objects)
    {
        for (int i = 0; i < objects.Count; i++)
        {
            IChartObject candidate = objects[i];
            bool alreadyRetired = false;
            for (int j = 0; j < retiredObjects.Count; j++)
            {
                if (ReferenceEquals(retiredObjects[j], candidate))
                {
                    alreadyRetired = true;
                    break;
                }
            }

            if (!alreadyRetired)
            {
                retiredObjects.Add(candidate);
            }
        }
    }

    private sealed class BatchScope : IDisposable
    {
        private ChartObjectManager? _manager;

        public BatchScope(ChartObjectManager manager)
        {
            _manager = manager;
        }

        public void Dispose()
        {
            _manager?.EndBatch();
            _manager = null;
        }
    }
}

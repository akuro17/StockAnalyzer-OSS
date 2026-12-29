using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace StockAnalyzer.Avalonia.ViewModels;

/// <summary>
/// ViewModel managing the collection of drawing objects and layers in the "Objects" panel tab.
/// Supports hierarchical layer representation, in-place diff synchronization, batch commands,
/// selected object operations, move axis mode switching, and Z-index descending projection.
/// </summary>
public partial class DrawingObjectsViewModel : ViewModelBase, IDisposable
{
    private static Geometry? _pinGeometry;
    private static Geometry? _pinOffGeometry;
    private static readonly Dictionary<DrawingTool, (string Icon, string NameKey)> ToolMetaMap = InitializeToolMetaMap();

    private readonly Core.Interfaces.IAiDrawingWriteService? _aiSource;
    private readonly AiDrawingAdoptionService? _aiAdoption;
    private readonly Core.Common.IDataStorageState? _storage;
    private (ChartViewModel Tab, DrawingDocumentKey Key, ChartDrawingContextType Context)? _candidateScope;
    private System.Threading.CancellationTokenSource? _candidateLifetime;
    private long _candidateRevision;
    private bool _aiBusy;
    private bool _pendingGroup;
    private bool CanRecoverGroup => !_aiBusy && _pendingGroup && SameScope() && _candidateScope!.Value.Tab.IsRecoveryTab(_candidateScope.Value.Key) &&
        Core.Common.DataStorageGuard.IsWritable(_storage);
    [RelayCommand(CanExecute=nameof(CanRecoverGroup))]
    private async Task RecoverGroupAsync()
    {
        if(!CanRecoverGroup || _aiSource is not Core.Services.Drawing.AiDrawingWriteService ai) return;
        var scope=_candidateScope!.Value;var lifetime=_candidateLifetime!;var token=lifetime.Token;
        _aiBusy=true;CandidateCommandsChanged();
        bool reread=false;
        try
        {
            await scope.Tab.RecoverGroupAsync(scope.Key,ai,()=>Core.Common.DataStorageGuard.IsWritable(_storage),token);
            reread=ReferenceEquals(lifetime,_candidateLifetime) && SameScope();
        }
        catch(Exception) when(!token.IsCancellationRequested) {AiCandidateStatus=LocalizationManager.Instance["Objects_AI_RecoveryFailed"];}
        catch(OperationCanceledException) when(token.IsCancellationRequested) {}
        finally {_aiBusy=false;InvalidateCandidateScope();}
        if(reread) await ReadCandidatesAsync();
    }
    public ObservableCollection<AiDrawingRecord> AiCandidates { get; } = new();
    [ObservableProperty] private AiDrawingRecord? _selectedAiCandidate;
    [ObservableProperty] private string _aiCandidateStatus=string.Empty;

    private bool CanReadCandidates => !_aiBusy && _aiSource is not null && _chartViewModel is {Symbol.Length:>0} tab &&
        ReferenceEquals(ObjectManager,tab.ObjectManager);
    private bool SameScope() => _candidateScope is {} s && ReferenceEquals(s.Tab,_chartViewModel) &&
        ReferenceEquals(ObjectManager,s.Tab.ObjectManager) && new DrawingDocumentKey(s.Tab.Symbol,s.Tab.SelectedTimeFrame)==s.Key &&
        s.Tab.ObjectManager.CurrentContext==s.Context;
    private bool CanAdoptCandidate => !_aiBusy && _aiAdoption is not null && SameScope() &&
        Core.Common.DataStorageGuard.IsWritable(_storage) && SelectedAiCandidate is {Owner:DrawingOwnerKind.Ai,AdoptionStatus:AiDrawingAdoptionStatus.Pending} selected &&
        AiCandidates.Any(item=>ReferenceEquals(item,selected));
    partial void OnSelectedAiCandidateChanged(AiDrawingRecord? value) => AdoptCandidateCommand.NotifyCanExecuteChanged();
    private void CandidateCommandsChanged()
    { ReadCandidatesCommand.NotifyCanExecuteChanged(); AdoptCandidateCommand.NotifyCanExecuteChanged(); RecoverGroupCommand.NotifyCanExecuteChanged(); }
    private void ResetCandidates(string? status)
    {
        _candidateScope=null;_pendingGroup=false;
        _candidateLifetime?.Cancel();_candidateLifetime?.Dispose();_candidateLifetime=null;
        AiCandidates.Clear();SelectedAiCandidate=null;
        if(status is not null) AiCandidateStatus=LocalizationManager.Instance[status];
        CandidateCommandsChanged();
    }
    private void InvalidateCandidateScope()
    {
        if (_candidateScope is not null && !SameScope()) ResetCandidates("Objects_AI_Stale");
        else CandidateCommandsChanged();
    }

    [RelayCommand(CanExecute=nameof(CanReadCandidates))]
    private async Task ReadCandidatesAsync()
    {
        if (!CanReadCandidates) return;
        ResetCandidates(null);_aiBusy=true;CandidateCommandsChanged();
        var tab=_chartViewModel!; var key=new DrawingDocumentKey(tab.Symbol,tab.SelectedTimeFrame);
        var context=tab.ObjectManager.CurrentContext;
        _candidateScope=(tab,key,context);
        var lifetime=_candidateLifetime=new();var token=lifetime.Token;
        try
        {
            var doc=await _aiSource!.ReadDocumentAsync(key.Ticker,key.Timeframe.ToCoreTimeFrame(),cancellationToken:token);
            if (!ReferenceEquals(lifetime,_candidateLifetime) || !SameScope()) return;
            if (doc is not null && doc.Key!=key) { ResetCandidates("Objects_AI_Stale");return; }
            _candidateRevision=doc?.Revision??0;
            if(doc is not null)
                foreach(var ctx in doc.Contexts.Where(c=>c.ContextName==context.ToString()))
                    foreach(var record in ctx.Objects)
                        if(record.Owner==DrawingOwnerKind.Ai && record.AdoptionStatus==AiDrawingAdoptionStatus.Pending)
                            AiCandidates.Add(record);
            AiCandidateStatus=LocalizationManager.Instance[!Core.Common.DataStorageGuard.IsWritable(_storage)?"Objects_AI_ReadOnly":
                AiCandidates.Count==0?"Objects_AI_Empty":"Objects_AI_Choose"];
        }
        catch(Exception) when(!token.IsCancellationRequested)
        {
            if(ReferenceEquals(lifetime,_candidateLifetime) && SameScope() && _aiSource is Core.Services.Drawing.AiDrawingWriteService ai &&
                tab.HasPendingGroup(key,ai)) {_pendingGroup=true;AiCandidateStatus=LocalizationManager.Instance["Objects_AI_PendingGroup"];}
            else ResetCandidates("Objects_AI_ReadFailure");
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        finally {_aiBusy=false;InvalidateCandidateScope();}
    }

    [RelayCommand(CanExecute=nameof(CanAdoptCandidate))]
    private async Task AdoptCandidateAsync()
    {
        if(!CanAdoptCandidate)
        {
            if(!_aiBusy && SelectedAiCandidate is not null) ResetCandidates("Objects_AI_Stale");
            return;
        }
        var scope=_candidateScope!.Value;var selected=SelectedAiCandidate!;var lifetime=_candidateLifetime!;var token=lifetime.Token;
        _aiBusy=true;CandidateCommandsChanged();
        try
        {
            var outcome=await _aiAdoption!.AdoptToUserLayerAsync(scope.Key.Ticker,scope.Key.Timeframe.ToCoreTimeFrame(),
                scope.Context.ToString(),selected.ObjectId,scope.Tab.ObjectManager,cancellationToken:token,expectedSourceRevision:_candidateRevision);
            if(ReferenceEquals(lifetime,_candidateLifetime) && SameScope())
                ResetCandidates(outcome.IsSuccess?"Objects_AI_Adopted":"Objects_AI_Stale");
        }
        catch(Exception) when(!token.IsCancellationRequested) {ResetCandidates("Objects_AI_Stale");}
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        finally {_aiBusy=false;InvalidateCandidateScope();}
    }

    private ChartViewModel? _chartViewModel;
    private ChartObjectManager? _directObjectManager;
    private IDrawingLayerService? _directLayerService;
    private readonly IDispatcherService _dispatcherService;
    private readonly IDialogService? _dialogService;
    private readonly IDrawingToolPresetService _presetService;
    private DrawingMoveAxisMode _fallbackMoveAxisMode = DrawingMoveAxisMode.XY;
    private bool _isSyncing;

    // Link availability of every row is derived from one snapshot of all rows. The snapshot is built once per refresh
    // pass (any notification / sync / link operation invalidates it) instead of once per row and command.
    private List<LinkCandidate>? _linkCandidateCache;
    private bool _suppressSelectedNotifications;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private bool _isPropertySectionExpanded = true;

    [ObservableProperty]
    private IChartObject? _activeToolTemplateObject;

    [ObservableProperty]
    private string _activeToolDisplayName = string.Empty;

    [ObservableProperty]
    private string _activeToolIcon = string.Empty;

    [ObservableProperty]
    private bool _hasConfigurableActiveTool;

    [ObservableProperty]
    private Color _activeToolPresetColor = Colors.Yellow;

    [ObservableProperty]
    private double _activeToolPresetThickness = 1.5;

    [ObservableProperty]
    private int _activeToolPresetStrokeStyleIndex;

    [ObservableProperty]
    private bool _isActiveToolThicknessSupported = true;

    [ObservableProperty]
    private bool _isActiveToolStrokeStyleSupported = true;

    public IReadOnlyList<DrawingStrokeStyle> AvailableStrokeStyles { get; } = new[]
    {
        DrawingStrokeStyle.Solid,
        DrawingStrokeStyle.Dash,
        DrawingStrokeStyle.Dot
    };

    public IReadOnlyCollection<string> PresetHiddenParameterTags { get; } = new[]
    {
        DrawingParameterTags.Common,
        DrawingParameterTags.Geometry
    };

    public Geometry? PinIconGeometry => IsPinned
        ? (_pinGeometry ??= SafeParseGeometry(SharedIconGeometries.Pin))
        : (_pinOffGeometry ??= SafeParseGeometry(SharedIconGeometries.PinOff));

    private static Geometry? SafeParseGeometry(string data)
    {
        try
        {
            return Geometry.Parse(data);
        }
        catch
        {
            return null;
        }
    }

    public string PinButtonToolTip => IsPinned
        ? LocalizationManager.Instance["Objects_ToolPreset_Unpin"]
        : LocalizationManager.Instance["Objects_ToolPreset_Pin"];

    public string ExpandButtonToolTip => IsPropertySectionExpanded
        ? LocalizationManager.Instance["Objects_ToolPreset_Collapse"]
        : LocalizationManager.Instance["Objects_ToolPreset_Expand"];

    public string ExpandButtonGlyph => IsPropertySectionExpanded ? "▲" : "▼";

    private readonly IDrawingSettingsPanelRegistry? _injectedPanelRegistry;
    private IDrawingSettingsPanelRegistry? _panelRegistry;

    /// <summary>The registry given to the constructor (the container's registry in the application); an empty registry when none was given.</summary>
    public IDrawingSettingsPanelRegistry? PanelRegistry => _panelRegistry ??= _injectedPanelRegistry ?? new DrawingSettingsPanelRegistry();

    public Action OnPresetParameterChangedCallback => () =>
    {
        if (_chartViewModel != null && HasConfigurableActiveTool)
        {
            _presetService.NotifyPresetModified(_chartViewModel.CurrentTool);
        }
    };

    public bool HasActiveToolSpecificSettings
    {
        get
        {
            if (ActiveToolTemplateObject == null) return false;
            var metadata = DrawingParameterViewBuilder.GetOrReflectMetadata(ActiveToolTemplateObject.GetType());
            if (metadata.Count == 0) return false;
            var hiddenSet = PresetHiddenParameterTags != null && PresetHiddenParameterTags.Count > 0
                ? new HashSet<string>(PresetHiddenParameterTags, StringComparer.OrdinalIgnoreCase)
                : null;
            return metadata.Any(m => hiddenSet == null || !m.Tags.Any(t => hiddenSet.Contains(t)));
        }
    }

    private static Dictionary<DrawingTool, (string Icon, string NameKey)> InitializeToolMetaMap()
    {
        var map = new Dictionary<DrawingTool, (string Icon, string NameKey)>();
        foreach (var cat in DrawingToolCategoryService.GetCategories())
        {
            foreach (var tool in cat.Tools)
            {
                map[tool.Tool] = (tool.Icon, tool.NameKey);
            }
        }
        return map;
    }

    public ObservableCollection<DrawingObjectItemViewModel> Items { get; } = new();
    public ObservableCollection<DrawingLayerItemViewModel> Layers { get; } = new();

    public bool HasItems => Items.Count > 0;
    public bool HasLayers => Layers.Count > 0;

    public ChartObjectManager? ObjectManager => _directObjectManager ?? _chartViewModel?.ObjectManager;

    public DrawingObjectItemViewModel? SelectedObjectItem => Items.FirstOrDefault(it => it.IsSelected);
    public bool HasSelectedObject => SelectedObjectItem != null;
    public bool CanCopySelected => SelectedObjectItem != null && SelectedObjectItem.CanCopy;
    public bool CanOpenSettings => SelectedObjectItem != null && SelectedObjectItem.EffectiveEditAllowed;
    public bool CanBringForwardSelected => SelectedObjectItem?.CanBringForward == true;
    public bool CanSendBackwardSelected => SelectedObjectItem?.CanSendBackward == true;
    public bool CanDeleteSelected => SelectedObjectItem?.CanDelete == true;
    public bool CanToggleVisibilitySelected => SelectedObjectItem != null && SelectedObjectItem.EffectiveEditAllowed;
    public bool CanToggleLockSelected => SelectedObjectItem != null && SelectedObjectItem.EffectiveEditAllowed;
    public bool IsSelectedVisible => SelectedObjectItem?.IsVisible ?? false;
    public bool IsSelectedLocked => SelectedObjectItem?.IsLocked ?? false;

    /// <summary>
    /// Master checkbox state for bulk-action targeting: true if all items are targeted, false if none are,
    /// null (indeterminate) if mixed. Setting this value writes it directly to every item's <see cref="DrawingObjectItemViewModel.IsTargeted"/>.
    /// </summary>
    public bool? AreAllTargeted
    {
        get
        {
            if (Items.Count == 0) return false;
            int targetedCount = Items.Count(i => i.IsTargeted);
            if (targetedCount == 0) return false;
            if (targetedCount == Items.Count) return true;
            return null;
        }
        set
        {
            bool target = value ?? true;
            // Per-item notifications are coalesced into a single one after every checkbox has been written.
            _suppressSelectedNotifications = true;
            try
            {
                foreach (var item in Items)
                {
                    item.IsTargeted = target;
                }
            }
            finally
            {
                _suppressSelectedNotifications = false;
            }
            NotifySelectedProperties();
            OnPropertyChanged();
        }
    }

    public DrawingMoveAxisMode MoveAxisMode
    {
        get => _chartViewModel?.MoveAxisMode ?? _fallbackMoveAxisMode;
        set
        {
            if (MoveAxisMode != value)
            {
                if (_chartViewModel != null)
                {
                    _chartViewModel.MoveAxisMode = value;
                }
                else
                {
                    _fallbackMoveAxisMode = value;
                }
                NotifyMoveModeProperties();
            }
        }
    }

    public bool IsMoveModeXY => MoveAxisMode == DrawingMoveAxisMode.XY;
    public bool IsMoveModeX => MoveAxisMode == DrawingMoveAxisMode.X;
    public bool IsMoveModeY => MoveAxisMode == DrawingMoveAxisMode.Y;

    private readonly StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService? _iconDrawingService;

    public IDrawingLayerService LayerService
    {
        get
        {
            if (_chartViewModel != null)
            {
                return _chartViewModel.LayerService;
            }
            if (_directLayerService == null)
            {
                _directLayerService = new DrawingLayerService();
                _directLayerService.LayerStateChanged += OnLayerStateChanged;
            }
            return _directLayerService;
        }
    }

    public DrawingObjectsViewModel(
        IDispatcherService dispatcherService,
        IDialogService? dialogService = null,
        StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService? iconDrawingService = null,
        IDrawingLayerService? layerService = null,
        IDrawingToolPresetService? presetService = null,
        IDrawingSettingsPanelRegistry? panelRegistry = null,
        Core.Interfaces.IAiDrawingWriteService? aiSource=null, AiDrawingAdoptionService? aiAdoption=null,
        Core.Common.IDataStorageState? storage=null)
    {
        _aiSource=aiSource;_aiAdoption=aiAdoption;_storage=storage;
        _dispatcherService = dispatcherService ?? throw new ArgumentNullException(nameof(dispatcherService));
        _injectedPanelRegistry = panelRegistry;
        _dialogService = dialogService;
        _iconDrawingService = iconDrawingService;
        _directLayerService = layerService;
        _presetService = presetService ?? DrawingToolPresetService.Shared;
        if (_directLayerService != null)
        {
            _directLayerService.LayerStateChanged += OnLayerStateChanged;
        }
    }

    public DrawingObjectsViewModel(
        ChartViewModel chartViewModel,
        IDispatcherService dispatcherService,
        IDialogService? dialogService = null,
        StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService? iconDrawingService = null,
        IDrawingLayerService? layerService = null,
        IDrawingToolPresetService? presetService = null,
        IDrawingSettingsPanelRegistry? panelRegistry = null)
        : this(dispatcherService, dialogService, iconDrawingService, layerService, presetService, panelRegistry)
    {
        SetChartViewModel(chartViewModel);
    }

    public DrawingObjectsViewModel(
        ChartObjectManager objectManager,
        IDispatcherService dispatcherService,
        IDialogService? dialogService = null,
        StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService? iconDrawingService = null,
        IDrawingLayerService? layerService = null,
        IDrawingToolPresetService? presetService = null,
        IDrawingSettingsPanelRegistry? panelRegistry = null)
        : this(dispatcherService, dialogService, iconDrawingService, layerService, presetService, panelRegistry)
    {
        SetObjectManager(objectManager);
    }

    public void SetObjectManager(ChartObjectManager? objectManager)
    {
        if (_directObjectManager == objectManager) return;

        if (_directObjectManager != null)
        {
            _directObjectManager.Synced -= OnManagerChanged;
        }

        _directObjectManager = objectManager;
        InvalidateCandidateScope();

        if (_directObjectManager != null)
        {
            _directObjectManager.Synced += OnManagerChanged;
        }

        SyncFromManager();
    }

    /// <summary>
    /// Brings the chart's drawings up to date with what another tab persisted, before the user works with this list,
    /// so list operations address current objects instead of stale ones.
    /// </summary>
    public void RefreshFromRepositoryIfStale()
    {
        if (_chartViewModel?.RefreshDrawingsIfStale() == true)
        {
            SyncFromManager();
        }
    }

    public void SetChartViewModel(ChartViewModel? chartViewModel)
    {
        if (_chartViewModel == chartViewModel) return;

        if (_chartViewModel != null)
        {
            _chartViewModel.ObjectManager.Synced -= OnManagerChanged;
            _chartViewModel.PropertyChanged -= OnChartViewModelPropertyChanged;
            _chartViewModel.LayerService.LayerStateChanged -= OnLayerStateChanged;
            UnhookCoordinator();
        }

        _chartViewModel = chartViewModel;
        InvalidateCandidateScope();

        if (_chartViewModel != null)
        {
            _chartViewModel.ObjectManager.Synced += OnManagerChanged;
            _chartViewModel.PropertyChanged += OnChartViewModelPropertyChanged;
            _chartViewModel.LayerService.LayerStateChanged += OnLayerStateChanged;
            HookCoordinator();
        }

        SyncFromManager();
        NotifyMoveModeProperties();
        UpdateActiveToolPreset();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    private StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? _activeCoordinator;

    public bool CanUndo => _chartViewModel?.DrawingEditCoordinator?.CanUndo ?? false;
    public bool CanRedo => _chartViewModel?.DrawingEditCoordinator?.CanRedo ?? false;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        var coord = _chartViewModel?.DrawingEditCoordinator;
        if (coord != null && coord.CanUndo)
        {
            var res = coord.Undo();
            if (res.IsSuccess)
            {
                _chartViewModel?.RequestRender(RenderReason.DataChanged);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        var coord = _chartViewModel?.DrawingEditCoordinator;
        if (coord != null && coord.CanRedo)
        {
            var res = coord.Redo();
            if (res.IsSuccess)
            {
                _chartViewModel?.RequestRender(RenderReason.DataChanged);
            }
        }
    }

    private void HookCoordinator()
    {
        var coord = _chartViewModel?.DrawingEditCoordinator;
        if (_activeCoordinator == coord) return;

        if (_activeCoordinator != null)
        {
            _activeCoordinator.StateChanged -= OnCoordinatorStateChanged;
        }

        _activeCoordinator = coord;

        if (_activeCoordinator != null)
        {
            _activeCoordinator.StateChanged += OnCoordinatorStateChanged;
        }
    }

    private void UnhookCoordinator()
    {
        if (_activeCoordinator != null)
        {
            _activeCoordinator.StateChanged -= OnCoordinatorStateChanged;
            _activeCoordinator = null;
        }
    }

    private void OnCoordinatorStateChanged(object? sender, EventArgs e)
    {
        _dispatcherService.Post(static vm =>
        {
            vm.UndoCommand.NotifyCanExecuteChanged();
            vm.RedoCommand.NotifyCanExecuteChanged();
        }, this);
    }

    private void OnChartViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(ChartViewModel.Symbol) or nameof(ChartViewModel.SelectedTimeFrame) or nameof(ChartViewModel.ChartType)) InvalidateCandidateScope();
        if (e.PropertyName == nameof(ChartViewModel.MoveAxisMode))
        {
            NotifyMoveModeProperties();
        }
        else if (e.PropertyName == nameof(ChartViewModel.CurrentTool))
        {
            UpdateActiveToolPreset();
        }
        else if (e.PropertyName == nameof(ChartViewModel.DrawingEditCoordinator))
        {
            HookCoordinator();
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void TogglePin()
    {
        IsPinned = !IsPinned;
        if (IsPinned)
        {
            IsPropertySectionExpanded = true;
        }
        OnPropertyChanged(nameof(PinIconGeometry));
        OnPropertyChanged(nameof(PinButtonToolTip));
        OnPropertyChanged(nameof(ExpandButtonToolTip));
        OnPropertyChanged(nameof(ExpandButtonGlyph));
    }

    [RelayCommand]
    private void TogglePropertySection()
    {
        if (!IsPinned)
        {
            IsPropertySectionExpanded = !IsPropertySectionExpanded;
            OnPropertyChanged(nameof(ExpandButtonGlyph));
            OnPropertyChanged(nameof(ExpandButtonToolTip));
        }
    }

    partial void OnActiveToolPresetColorChanged(Color value)
    {
        if (_activeToolTemplateObject != null && _chartViewModel != null && HasConfigurableActiveTool)
        {
            _activeToolTemplateObject.Color = value;
            DrawingThemeContext.SetDefaultColor(new SkiaSharp.SKColor(value.R, value.G, value.B, value.A));
            _presetService.NotifyPresetModified(_chartViewModel.CurrentTool);
        }
    }

    partial void OnActiveToolPresetThicknessChanged(double value)
    {
        if (_activeToolTemplateObject != null && _chartViewModel != null && HasConfigurableActiveTool)
        {
            double clamped = Math.Clamp(value, 0.5, 50.0);
            _activeToolTemplateObject.Thickness = clamped;
            _presetService.NotifyPresetModified(_chartViewModel.CurrentTool);
        }
    }

    partial void OnActiveToolPresetStrokeStyleIndexChanged(int value)
    {
        if (_activeToolTemplateObject is RelativeGeometricRenderer renderer && _chartViewModel != null && HasConfigurableActiveTool)
        {
            renderer.StrokeStyle = (DrawingStrokeStyle)Math.Clamp(value, 0, 2);
            _presetService.NotifyPresetModified(_chartViewModel.CurrentTool);
        }
    }

    public void UpdateActiveToolPreset()
    {
        var tool = _chartViewModel?.CurrentTool ?? DrawingTool.Pointer;
        if (tool is DrawingTool.Pointer or DrawingTool.Eraser or DrawingTool.Ruler or DrawingTool.Eyedropper)
        {
            HasConfigurableActiveTool = false;
            ActiveToolTemplateObject = null;
            ActiveToolDisplayName = string.Empty;
            ActiveToolIcon = string.Empty;
            OnPropertyChanged(nameof(CanOpenActiveToolSettings));
            OnPropertyChanged(nameof(HasActiveToolSpecificSettings));
            OpenActiveToolSettingsCommand.NotifyCanExecuteChanged();
            return;
        }

        var preset = _presetService.GetOrCreatePresetObject(tool);
        if (preset == null)
        {
            HasConfigurableActiveTool = false;
            ActiveToolTemplateObject = null;
            ActiveToolDisplayName = string.Empty;
            ActiveToolIcon = string.Empty;
            OnPropertyChanged(nameof(CanOpenActiveToolSettings));
            OnPropertyChanged(nameof(HasActiveToolSpecificSettings));
            OpenActiveToolSettingsCommand.NotifyCanExecuteChanged();
            return;
        }

        HasConfigurableActiveTool = true;
        ActiveToolTemplateObject = preset;

        if (ToolMetaMap.TryGetValue(tool, out var meta))
        {
            ActiveToolIcon = meta.Icon;
            ActiveToolDisplayName = LocalizationManager.Instance[meta.NameKey];
        }
        else
        {
            ActiveToolIcon = string.Empty;
            ActiveToolDisplayName = tool.ToString();
        }

        _activeToolPresetColor = preset.Color;
        OnPropertyChanged(nameof(ActiveToolPresetColor));

        _activeToolPresetThickness = preset.Thickness > 0 ? preset.Thickness : DrawingThemeContext.DefaultStrokeThickness;
        OnPropertyChanged(nameof(ActiveToolPresetThickness));

        if (preset is RelativeGeometricRenderer renderer)
        {
            IsActiveToolStrokeStyleSupported = true;
            _activeToolPresetStrokeStyleIndex = (int)renderer.StrokeStyle;
            OnPropertyChanged(nameof(ActiveToolPresetStrokeStyleIndex));
        }
        else
        {
            IsActiveToolStrokeStyleSupported = false;
        }

        IsActiveToolThicknessSupported = true;
        OnPropertyChanged(nameof(CanOpenActiveToolSettings));
        OnPropertyChanged(nameof(HasActiveToolSpecificSettings));
        OpenActiveToolSettingsCommand.NotifyCanExecuteChanged();
    }

    private void OnManagerChanged()
    {
        if(_dispatcherService.CheckAccess()) InvalidateCandidateScope();
        _dispatcherService.Post(static vm =>
        {
            vm.InvalidateCandidateScope();
            vm.SyncFromManager();
            vm.UndoCommand.NotifyCanExecuteChanged();
            vm.RedoCommand.NotifyCanExecuteChanged();
        }, this);
    }

    private void OnLayerStateChanged()
    {
        _chartViewModel?.RequestRender(RenderReason.DataChanged);
        _dispatcherService.Post(static vm => vm.SyncFromManager(), this);
    }

    internal PanelKey ResolvePanelForObject(IChartObject obj)
    {
        if (obj.PanelIndex == -1 || _chartViewModel == null)
        {
            return PanelKey.Main;
        }
        return DrawingPanelResolver.TryResolvePanelKey(obj.PanelIndex, _chartViewModel.Indicators, _chartViewModel.IsSubWindowVisible)
            ?? PanelKey.OverlayGroup(obj.PanelIndex);
    }

    internal string ResolvePanelDisplayName(PanelKey panel)
    {
        if (panel.Kind == PanelKind.Main)
        {
            var loc = LocalizationManager.Instance["Objects_PanelMain"];
            return (!string.IsNullOrEmpty(loc) && !loc.StartsWith("[")) ? loc : "Main";
        }
        if (panel.Kind == PanelKind.Indicator && panel.IndicatorId != null)
        {
            var ind = _chartViewModel?.Indicators?.FirstOrDefault(i => i.Id == panel.IndicatorId);
            if (ind != null)
            {
                if (!string.IsNullOrEmpty(ind.ShortDisplayName)) return ind.ShortDisplayName;
                if (!string.IsNullOrEmpty(ind.DisplayName)) return ind.DisplayName;
                return "Indicator";
            }
            return "Indicator";
        }
        if (panel.Kind == PanelKind.OverlayGroup && panel.OverlayGroupId != null)
        {
            return $"Overlay {panel.OverlayGroupId}";
        }
        return panel.Kind.ToString();
    }

    public void SyncFromManager()
    {
        if (_isSyncing) return;
        _isSyncing = true;
        _linkCandidateCache = null;
        try
        {
            var manager = ObjectManager;
            var layerService = LayerService;

            if (manager == null)
            {
                Items.Clear();
                Layers.Clear();
                OnPropertyChanged(nameof(HasItems));
                OnPropertyChanged(nameof(HasLayers));
                NotifySelectedProperties();
                return;
            }

            var models = manager.Objects; // 0..n-1 (ZIndex ascending)

            // 1. Ensure all objects in manager are registered in layerService
            if (layerService != null)
            {
                foreach (var model in models)
                {
                    if (!layerService.IsObjectRegistered(model.Id))
                    {
                        var panel = ResolvePanelForObject(model);
                        layerService.AddObjectToLayer(model.Id, panel);
                    }
                }
            }

            // 2. Diff sync flat Items collection (UI list is in descending ZIndex order: top-most first)
            var modelIdSet = new HashSet<Guid>(models.Select(m => m.Id));
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                if (!modelIdSet.Contains(Items[i].Id))
                {
                    Items.RemoveAt(i);
                }
            }

            var itemMap = Items.ToDictionary(it => it.Id);
            int targetIndex = 0;
            for (int z = models.Count - 1; z >= 0; z--)
            {
                var model = models[z];
                if (itemMap.TryGetValue(model.Id, out var existingVM))
                {
                    int currentIndex = Items.IndexOf(existingVM);
                    if (currentIndex != targetIndex)
                    {
                        Items.Move(currentIndex, targetIndex);
                    }
                    existingVM.RefreshState();
                }
                else
                {
                    var newVM = new DrawingObjectItemViewModel(model, manager, () => NotifySelectedProperties(), m => OpenSettingsForModelAsync(m), _iconDrawingService, layerService, () => _chartViewModel?.DrawingEditCoordinator,
                        CanLinkAsParent, LinkAsParent, CanUnlink, Unlink, GetLinkRole,
                        () => _chartViewModel?.CreateDrawingCalculationContext() ?? StockAnalyzer.Avalonia.Drawing.DrawingCalculationContext.Empty,
                        clone => _chartViewModel?.OnDrawingFinished(clone),
                        panelIndex => _chartViewModel?.ResolvePanelTransform(panelIndex));
                    Items.Insert(targetIndex, newVM);
                    itemMap[model.Id] = newVM;
                }
                targetIndex++;
            }

            for (int i = 0; i < Items.Count; i++)
            {
                Items[i].RefreshState();
            }

            // 3. Diff sync hierarchical Layers collection
            if (layerService != null)
            {
                bool anyPruned = false;
                var allLayersBefore = layerService.GetAllLayers();
                foreach (var l in allLayersBefore)
                {
                    if (l.Panel.Kind != PanelKind.Main && l.ObjectIds.Count == 0)
                    {
                        bool isPanelActive = DrawingPanelResolver.TryGetPanelIndex(l.Panel, _chartViewModel?.Indicators, _chartViewModel?.IsSubWindowVisible ?? false).HasValue;
                        if (!isPanelActive)
                        {
                            var result = layerService.DeleteLayer(l.LayerId, confirmed: true);
                            if (result.IsSuccess)
                            {
                                anyPruned = true;
                            }
                        }
                    }
                }

                if (anyPruned)
                {
                    _chartViewModel?.PersistCurrentDrawings();
                }

                var allLayers = layerService.GetAllLayers();
                var panels = allLayers.Select(l => l.Panel).Distinct()
                    .OrderBy(p => p.Kind == PanelKind.Main ? 0 : 1)
                    .ThenBy(p => p.IndicatorId ?? p.OverlayGroupId ?? p.OverlayPanelId?.ToString() ?? string.Empty)
                    .ToList();

                var targetLayerRecords = new List<DrawingLayerRecord>();
                foreach (var p in panels)
                {
                    var panelLayers = layerService.GetLayersForPanel(p);
                    for (int i = panelLayers.Count - 1; i >= 0; i--)
                    {
                        targetLayerRecords.Add(panelLayers[i]);
                    }
                }

                var targetLayerIdSet = new HashSet<Guid>(targetLayerRecords.Select(r => r.LayerId));
                for (int i = Layers.Count - 1; i >= 0; i--)
                {
                    if (!targetLayerIdSet.Contains(Layers[i].LayerId))
                    {
                        Layers.RemoveAt(i);
                    }
                }

                var layerMap = Layers.ToDictionary(l => l.LayerId);
                int layerTargetIndex = 0;

                foreach (var record in targetLayerRecords)
                {
                    var panelDisplayName = ResolvePanelDisplayName(record.Panel);
                    DrawingLayerItemViewModel layerVM;
                    if (layerMap.TryGetValue(record.LayerId, out var existingLayerVM))
                    {
                        int currentIndex = Layers.IndexOf(existingLayerVM);
                        if (currentIndex != layerTargetIndex)
                        {
                            Layers.Move(currentIndex, layerTargetIndex);
                        }
                        existingLayerVM.RefreshFromRecord(record, panelDisplayName);
                        layerVM = existingLayerVM;
                    }
                    else
                    {
                        layerVM = new DrawingLayerItemViewModel(
                            record,
                            layerService,
                            () =>
                            {
                                _chartViewModel?.RequestRender(RenderReason.DataChanged);
                                SyncFromManager();
                            },
                            layerItem => OnDeleteLayerRequestedAsync(layerItem),
                            () => _chartViewModel?.DrawingEditCoordinator,
                            panelDisplayName,
                            id => ObjectManager?.GetObject(id),
                            panelIndex => _chartViewModel?.ResolvePanelTransform(panelIndex),
                            panelKey => Drawing.DrawingPanelResolver.TryGetPanelIndex(panelKey, _chartViewModel?.Indicators, _chartViewModel?.EffectiveIsSubWindowVisible ?? false));
                        Layers.Insert(layerTargetIndex, layerVM);
                        layerMap[record.LayerId] = layerVM;
                    }
                    layerTargetIndex++;

                    var activeLayerId = layerService.GetActiveLayerId(record.Panel);
                    layerVM.IsSelected = (activeLayerId == record.LayerId);

                    bool isPanelActive = (record.Panel.Kind == PanelKind.Main) ||
                        DrawingPanelResolver.TryGetPanelIndex(record.Panel, _chartViewModel?.Indicators, _chartViewModel?.IsSubWindowVisible ?? false).HasValue;
                    layerVM.IsDormant = !isPanelActive;

                    // Sync layerVM.Children
                    var layerObjectIds = new HashSet<Guid>(record.ObjectIds);
                    var targetChildren = Items.Where(it => layerObjectIds.Contains(it.Id)).ToList();

                    var targetChildIdSet = new HashSet<Guid>(targetChildren.Select(c => c.Id));
                    for (int c = layerVM.Children.Count - 1; c >= 0; c--)
                    {
                        if (!targetChildIdSet.Contains(layerVM.Children[c].Id))
                        {
                            layerVM.Children.RemoveAt(c);
                        }
                    }

                    int childTargetIndex = 0;
                    foreach (var childVM in targetChildren)
                    {
                        int currentChildIndex = layerVM.Children.IndexOf(childVM);
                        if (currentChildIndex >= 0)
                        {
                            if (currentChildIndex != childTargetIndex)
                            {
                                layerVM.Children.Move(currentChildIndex, childTargetIndex);
                            }
                        }
                        else
                        {
                            layerVM.Children.Insert(childTargetIndex, childVM);
                        }
                        childTargetIndex++;
                    }

                    layerVM.RefreshFromRecord(record, panelDisplayName);
                }
            }

            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(HasLayers));
            NotifySelectedProperties();
        }
        finally
        {
            _isSyncing = false;
            _linkCandidateCache = null;
        }
    }

    private async Task OnDeleteLayerRequestedAsync(DrawingLayerItemViewModel layerItem)
    {
        var layer = LayerService.GetLayer(layerItem.LayerId);
        if (!layer.HasValue) return;
        var record = layer.Value;
        var groupOwner=ObjectManager;var priorRevision=groupOwner?.Revision;var priorLayer=LayerService.Revision;
        if(groupOwner?.RefuseGroupRemoval(record.ObjectIds)==true) return;

        bool confirmed = false;
        if (record.ObjectIds.Count > 0)
        {
            var dialogService = _dialogService ?? _chartViewModel?.DialogService;
            if (dialogService == null)
            {
                // Confirmation cannot be obtained without dialog service
                return;
            }

            var title = LocalizationManager.Instance["Objects_DeleteLayerConfirm_Title"];
            var msgTemplate = LocalizationManager.Instance["Objects_DeleteLayerConfirm_Message"];
            var message = string.Format(msgTemplate, layerItem.Name, record.ObjectIds.Count);
            if (!await dialogService.ShowConfirmationAsync(title, message)) return;
            confirmed = true;
        }

        var manager = ObjectManager;
        var coord = _chartViewModel?.DrawingEditCoordinator;
        if(!ReferenceEquals(groupOwner,manager) || manager?.Revision!=priorRevision || priorLayer!=LayerService.Revision) return;
        bool deleteSuccess = false;

        Action performDelete = () =>
        {
            if(!ReferenceEquals(groupOwner,ObjectManager) || manager?.Revision!=priorRevision || priorLayer!=LayerService.Revision) return;
            var result = LayerService.DeleteLayer(layerItem.LayerId, confirmed: confirmed, id => manager?.GetObject(id)?.IsLocked == true);
            if (result.IsSuccess)
            {
                deleteSuccess = true;
                if (manager != null && record.ObjectIds.Count > 0)
                {
                    using (manager.BeginBatch())
                    {
                        foreach (var objId in record.ObjectIds)
                        {
                            manager.RemoveObject(objId);
                        }
                    }
                }
            }
        };

        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.LayerDelete, performDelete);
        }
        else
        {
            performDelete();
        }

        if (deleteSuccess)
        {
            _chartViewModel?.PersistCurrentDrawings();
            _chartViewModel?.RequestRender(RenderReason.DataChanged);
            SyncFromManager();
        }
    }

    public void NotifySelectedProperties()
    {
        if (_suppressSelectedNotifications) return;
        _linkCandidateCache = null;

        OnPropertyChanged(nameof(SelectedObjectItem));
        OnPropertyChanged(nameof(HasSelectedObject));
        OnPropertyChanged(nameof(CanCopySelected));
        OnPropertyChanged(nameof(CanOpenSettings));
        OnPropertyChanged(nameof(CanBringForwardSelected));
        OnPropertyChanged(nameof(CanSendBackwardSelected));
        OnPropertyChanged(nameof(CanDeleteSelected));
        OnPropertyChanged(nameof(CanToggleVisibilitySelected));
        OnPropertyChanged(nameof(CanToggleLockSelected));
        OnPropertyChanged(nameof(IsSelectedVisible));
        OnPropertyChanged(nameof(IsSelectedLocked));
        OnPropertyChanged(nameof(AreAllTargeted));

        CopySelectedCommand.NotifyCanExecuteChanged();
        OpenSettingsCommand.NotifyCanExecuteChanged();
        ToggleVisibilitySelectedCommand.NotifyCanExecuteChanged();
        ToggleLockSelectedCommand.NotifyCanExecuteChanged();
        BringForwardSelectedCommand.NotifyCanExecuteChanged();
        SendBackwardSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();

        // Link availability depends on which rows are targeted, so it is re-evaluated on every targeting change.
        foreach (var item in Items)
        {
            item.RefreshLinkState();
        }
    }

    private LinkRole GetLinkRole(Guid id) => ObjectManager?.GetLinkRole(id) ?? LinkRole.None;

    /// <summary>Snapshot of every row for <see cref="DrawingLinkEligibility"/>, in display order (cached until the next refresh pass).</summary>
    private List<LinkCandidate> GetLinkCandidates() => _linkCandidateCache ??= BuildLinkCandidates();

    private List<LinkCandidate> BuildLinkCandidates()
    {
        var manager = ObjectManager;
        var layerService = LayerService;
        var candidates = new List<LinkCandidate>(Items.Count);
        foreach (var item in Items)
        {
            var panel = layerService?.GetLayerForObject(item.Id)?.Panel ?? PanelKey.Main;
            candidates.Add(new LinkCandidate(
                item.Id,
                item.IsTargeted,
                DrawingLinkEligibility.IsLinkableType(item.Model),
                item.EffectiveEditAllowed,
                panel,
                manager?.GetLinkRole(item.Id) ?? LinkRole.None,
                Drawing.ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(item.Model, layerService)));
        }
        return candidates;
    }

    private static int IndexOfCandidate(List<LinkCandidate> candidates, Guid id)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Id == id) return i;
        }
        return -1;
    }

    private bool CanLinkAsParent(Guid id)
    {
        var candidates = GetLinkCandidates();
        int index = IndexOfCandidate(candidates, id);
        return index >= 0 && DrawingLinkEligibility.CanLink(candidates[index], candidates);
    }

    private bool CanUnlink(Guid id)
    {
        var candidates = GetLinkCandidates();
        int index = IndexOfCandidate(candidates, id);
        return index >= 0 && DrawingLinkEligibility.CanUnlink(candidates[index], candidates);
    }

    private void LinkAsParent(Guid id)
    {
        var manager = ObjectManager;
        if (manager == null) return;

        _linkCandidateCache = null;
        var candidates = GetLinkCandidates();
        int index = IndexOfCandidate(candidates, id);
        if (index < 0) return;

        var childIds = DrawingLinkEligibility.GetNewChildIds(candidates[index], candidates);
        if (childIds.Count == 0) return;

        // The mode is read once per press and is not stored in the link group.
        bool snapToParentAnchorPoint = DrawingThemeContext.DrawingLinkMode
            == StockAnalyzer.Core.Models.DrawingLinkMode.SnapToParentAnchorPoint;

        // Link and (in snap mode) anchor-point snap form one edit (one Undo step); batching yields a single change
        // notification after the children have been repositioned.
        Action link = () =>
        {
            using (manager.BeginBatch())
            {
                if (manager.LinkObjects(id, childIds) != LinkResult.Ok) return;
                if (snapToParentAnchorPoint)
                {
                    SnapNewChildrenToParentAnchorPoint(manager, id, childIds);
                }
            }
        };
        var coord = _chartViewModel?.DrawingEditCoordinator;
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.LinkObjects, link);
        }
        else
        {
            link();
        }
        NotifySelectedProperties();
    }

    /// <summary>
    /// Moves the newly linked children so their anchor points coincide with the parent's anchor point, then runs the
    /// same post-move recalculation a finished drag would.
    /// </summary>
    private void SnapNewChildrenToParentAnchorPoint(ChartObjectManager manager, Guid parentId, IReadOnlyList<Guid> childIds)
    {
        var parent = manager.GetObject(parentId);
        if (parent == null) return;

        var children = new List<IChartObject>(childIds.Count);
        foreach (var childId in childIds)
        {
            var child = manager.GetObject(childId);
            if (child != null && !DrawingPlacementPolicy.IsMainVisibleStartEnabled(child)) children.Add(child);
        }

        AnchorPointSnapper.SnapChildrenToParent(parent, children, () => _chartViewModel?.Candles?
            .Select(c => new StockAnalyzer.Core.Models.CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume))
            .ToList());

        var context = _chartViewModel?.CreateDrawingCalculationContext() ?? DrawingCalculationContext.Empty;
        bool hasRelPerfChild = false;
        foreach (var child in children)
        {
            // The anchors were moved onto the parent's anchor point: a fixed-period range drawing is put back on exactly its period (a completed move).
            DrawingRecalculation.SnapRangeAfterEdit(child, context.Candles, StockAnalyzer.Core.Drawing.RangeSnapKind.BodyMove);
            DrawingRecalculation.AfterMoveCompleted(child, context);
            if (child is Drawing.RelativePerformanceLineObject)
            {
                hasRelPerfChild = true;
            }
        }

        if (hasRelPerfChild)
        {
            _chartViewModel?.RefreshRelativePerformanceLineDrawingsAsync();
        }
    }

    private void Unlink(Guid id)
    {
        var manager = ObjectManager;
        if (manager == null) return;

        _linkCandidateCache = null;
        var candidates = GetLinkCandidates();
        int index = IndexOfCandidate(candidates, id);
        if (index < 0 || !DrawingLinkEligibility.CanUnlink(candidates[index], candidates)) return;

        var operandIds = DrawingLinkEligibility.GetUnlinkOperandIds(candidates[index], candidates);
        Action unlink = () => manager.UnlinkObjects(operandIds);
        var coord = _chartViewModel?.DrawingEditCoordinator;
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.UnlinkObjects, unlink);
        }
        else
        {
            unlink();
        }
        NotifySelectedProperties();
    }

    public void NotifyMoveModeProperties()
    {
        OnPropertyChanged(nameof(MoveAxisMode));
        OnPropertyChanged(nameof(IsMoveModeXY));
        OnPropertyChanged(nameof(IsMoveModeX));
        OnPropertyChanged(nameof(IsMoveModeY));
    }

    [RelayCommand]
    private void SetMoveAxisMode(DrawingMoveAxisMode mode)
    {
        MoveAxisMode = mode;
    }

    [RelayCommand]
    private void SetMoveAxisModeString(string modeStr)
    {
        if (Enum.TryParse<DrawingMoveAxisMode>(modeStr, true, out var mode))
        {
            MoveAxisMode = mode;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopySelected))]
    private void CopySelected()
    {
        if (SelectedObjectItem != null)
        {
            SelectedObjectItem.CopyCommand.Execute(null);
            NotifySelectedProperties();
        }
    }

    public async Task OpenSettingsForModelAsync(IChartObject model)
    {
        var dialogService = _dialogService ?? _chartViewModel?.DialogService;
        if (model == null || dialogService == null) return;

        // F01/A02 fix: this Layers-Panel entry point shares the same identity risk as the canvas
        // double-click entry point (ChartInteractionController.HandleEditObject) -- an Undo/Redo or a
        // concurrent Cancel elsewhere can materialize a fresh runtime instance (new Id) via
        // ChartObjectManager.LoadSnapshot, orphaning this `model` reference. Re-resolve the live object
        // before binding the dialog so both entry points preserve edits identically (A02). Falling back
        // to model.Id when no persistent mapping exists yet is correct for a just-drawn, never-committed
        // object, not a stale reference.
        var editTarget = model;
        var coordinatorForResolve = _chartViewModel?.DrawingEditCoordinator;
        if (coordinatorForResolve != null)
        {
            var liveId = model.Id;
            if (coordinatorForResolve.TryResolveCurrentRuntimeId(model.Id, out var resolvedLiveId))
            {
                liveId = resolvedLiveId;
            }
            var liveObject = ObjectManager?.GetObject(liveId);
            if (liveObject == null)
            {
                return;
            }
            editTarget = liveObject;
        }

        if (editTarget is StockAnalyzer.Avalonia.Drawing.Objects.InformationObject infoTarget && _chartViewModel?.Candles != null && _chartViewModel.Candles.Count > 0)
        {
            var inspectTime = infoTarget.Snapshot?.Timestamp ?? _chartViewModel.Candles.Last().Timestamp;
            infoTarget.Snapshot = Drawing.ChartInformationDataProvider.Extract(
                _chartViewModel,
                inspectTime,
                _chartViewModel.Candles.Last().Close);
        }

        // Color/Thickness/panel-specific edits are written directly onto the model, bypassing every
        // ChartObjectManager mutator (ToggleLock, RenameObject, etc.), so neither ObjectManager.Changed
        // (persistence) nor .Synced (canvas InvalidateVisual, see ChartBaseControl.OnObjectManagerChanged)
        // fires for them on its own. NotifyObjectChanged fires both explicitly -- both here and below
        // for "Changed" -- or the edit stays invisible on the chart until some unrelated interaction
        // happens to force a repaint.
        //
        // Apply live-commits the dialog's current values without closing it, so the chart must be
        // redrawn and persisted immediately -- the same steps taken below for a "Changed" close.
        var dtwSnapshot = (editTarget as StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject)?.CaptureSearchSettings();
        var result = await dialogService.ShowDrawingSettingsWithPreviewAsync(editTarget, onApply: obj =>
        {
            if (_chartViewModel?.Candles != null)
            {
                Drawing.DeferredComputationRecalculator.TryRecalculate(obj, _chartViewModel.Candles);
            }
            if (obj is Drawing.RelativePerformanceLineObject)
            {
                _chartViewModel?.OnDrawingFinished(obj);
            }
            ObjectManager?.NotifyObjectChanged(obj.Id);
            if (_chartViewModel?.DrawingEditCoordinator == null)
            {
                _chartViewModel?.PersistCurrentDrawings();
            }
            _chartViewModel?.RequestRender(RenderReason.DataChanged);
            SyncFromManager();
        }, coordinator: _chartViewModel?.DrawingEditCoordinator, candles: _chartViewModel?.Candles,
           transformResolver: panelIndex => _chartViewModel?.ResolvePanelTransform(panelIndex), layerService: LayerService,
           eligibilityContext: _chartViewModel?.CreateViewportEligibilityContext(),
           redrawPreview: () => _chartViewModel?.RequestRender(RenderReason.DataChanged),
           resolveTarget: id =>
           {
               var live = ObjectManager?.GetObject(id);
               if (live == null || live.GetType() != editTarget.GetType()) return null;
               return editTarget = live;
           });
        if (result == DrawingSettingsResult.Deleted)
        {
            var coord = _chartViewModel?.DrawingEditCoordinator;
            var targetId = editTarget.Id;
            if(ObjectManager?.RefuseGroupRemoval(targetId)==true) return;
            if (coord != null)
            {
                if (coord.TryResolveCurrentRuntimeId(editTarget.Id, out var resolvedId))
                {
                    targetId = resolvedId;
                }
                coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Delete, () =>
                {
                    if(ObjectManager?.RemoveObject(targetId)==true) LayerService?.RemoveObjectFromLayer(targetId);
                });
            }
            else
            {
                if(ObjectManager?.RemoveObject(targetId)==true) LayerService?.RemoveObjectFromLayer(targetId);
                _chartViewModel?.PersistCurrentDrawings();
            }
            SyncFromManager();
        }
        else if (result == DrawingSettingsResult.Changed)
        {
            if (_chartViewModel?.Candles != null)
            {
                Drawing.DeferredComputationRecalculator.TryRecalculate(editTarget, _chartViewModel.Candles);
            }

            if (editTarget is StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject dtwObj &&
                dtwSnapshot.HasValue &&
                dtwObj.HasSearchSettingsChanged(dtwSnapshot.Value))
            {
                _chartViewModel?.OnDrawingFinished(dtwObj);
            }
            else if (editTarget is Drawing.RelativePerformanceLineObject)
            {
                _chartViewModel?.OnDrawingFinished(editTarget);
            }

            ObjectManager?.NotifyObjectChanged(editTarget.Id);
            if (_chartViewModel?.DrawingEditCoordinator == null)
            {
                _chartViewModel?.PersistCurrentDrawings();
            }
            _chartViewModel?.RequestRender(RenderReason.DataChanged);
            SyncFromManager();
        }
    }

    public bool CanOpenActiveToolSettings => HasConfigurableActiveTool && ActiveToolTemplateObject != null;

    [RelayCommand(CanExecute = nameof(CanOpenActiveToolSettings))]
    public async Task OpenActiveToolSettingsAsync()
    {
        if (ActiveToolTemplateObject == null || _chartViewModel == null) return;
        if (_dialogService == null) return;

        var tool = _chartViewModel.CurrentTool;
        var result = await _dialogService.ShowDrawingSettingsDialogAsync(
            ActiveToolTemplateObject,
            onApply: obj =>
            {
                UpdateActiveToolPreset();
                _presetService.NotifyPresetModified(tool);
            },
            coordinator: _chartViewModel.DrawingEditCoordinator,
            candles: _chartViewModel.Candles,
            transformResolver: panelIndex => _chartViewModel.ResolvePanelTransform(panelIndex),
            layerService: LayerService,
            eligibilityContext: _chartViewModel.CreateViewportEligibilityContext());

        if (result == DrawingSettingsResult.Changed)
        {
            UpdateActiveToolPreset();
            _presetService.NotifyPresetModified(tool);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenSettings))]
    private async Task OpenSettingsAsync()
    {
        var selected = SelectedObjectItem?.Model;
        if (selected != null)
        {
            await OpenSettingsForModelAsync(selected);
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleVisibilitySelected))]
    private void ToggleVisibilitySelected()
    {
        if (SelectedObjectItem != null)
        {
            SelectedObjectItem.ToggleVisibilityCommand.Execute(null);
            NotifySelectedProperties();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleLockSelected))]
    private void ToggleLockSelected()
    {
        if (SelectedObjectItem != null)
        {
            SelectedObjectItem.ToggleLockCommand.Execute(null);
            NotifySelectedProperties();
        }
    }

    [RelayCommand(CanExecute = nameof(CanBringForwardSelected))]
    private void BringForwardSelected()
    {
        if (SelectedObjectItem != null)
        {
            SelectedObjectItem.BringForwardCommand.Execute(null);
            NotifySelectedProperties();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSendBackwardSelected))]
    private void SendBackwardSelected()
    {
        if (SelectedObjectItem != null)
        {
            SelectedObjectItem.SendBackwardCommand.Execute(null);
            NotifySelectedProperties();
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private void DeleteSelected()
    {
        if (SelectedObjectItem != null)
        {
            SelectedObjectItem.DeleteCommand.Execute(null);
            NotifySelectedProperties();
        }
    }

    private IEnumerable<DrawingObjectItemViewModel> TargetedItems => Items.Where(i => i.IsTargeted);

    [RelayCommand]
    public void CreateLayer()
    {
        var targetPanel = PanelKey.Main;
        var selectedLayer = Layers.FirstOrDefault(l => l.IsSelected);
        if (selectedLayer != null)
        {
            targetPanel = selectedLayer.Panel;
        }
        else if (SelectedObjectItem != null)
        {
            var layerRecord = LayerService.GetLayerForObject(SelectedObjectItem.Id);
            if (layerRecord.HasValue)
            {
                targetPanel = layerRecord.Value.Panel;
            }
        }

        var existingLayers = LayerService.GetLayersForPanel(targetPanel);
        var namePrefix = LocalizationManager.Instance["Objects_LayerDefaultName"];
        if (string.IsNullOrEmpty(namePrefix) || namePrefix.StartsWith("["))
        {
            namePrefix = "Layer";
        }
        var newName = $"{namePrefix} {existingLayers.Count + 1}";

        var coord = _chartViewModel?.DrawingEditCoordinator;
        bool created = false;
        Action createAction = () =>
        {
            var result = LayerService.CreateLayer(targetPanel, newName);
            created = result.IsSuccess;
        };

        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.LayerAdd, createAction);
        }
        else
        {
            createAction();
        }

        if (created)
        {
            _chartViewModel?.RequestRender(RenderReason.DataChanged);
            SyncFromManager();
        }
    }

    /// <summary>
    /// Forces any in-progress inline rename to commit immediately. The rename TextBox only writes
    /// its buffered text into the model on Enter/Escape/LostFocus (see <see cref="DrawingObjectItemViewModel.CommitRenameCommand"/>),
    /// so a window closed via the OS close button while still editing would otherwise never fire
    /// that commit, silently discarding the typed name. Called from
    /// <c>MainWindowViewModel.ForceSaveOnShutdown</c> immediately before the drawing-persistence
    /// flush, mirroring how that method already force-flushes other pending drawing state.
    /// </summary>
    public void CommitPendingRename()
    {
        foreach (var item in Items.Where(i => i.IsEditingName).ToList())
        {
            item.CommitRenameCommand.Execute(null);
        }
        foreach (var layer in Layers.Where(l => l.IsEditingName).ToList())
        {
            layer.CommitRenameCommand.Execute(null);
        }
    }

    [RelayCommand]
    private void LockAll()
    {
        if (ObjectManager == null) return;
        var coord = _chartViewModel?.DrawingEditCoordinator;
        Action act = () =>
        {
            using (ObjectManager.BeginBatch())
            {
                foreach (var item in TargetedItems.Where(i => i.EffectiveEditAllowed).ToList()) item.IsLocked = true;
            }
        };
        if (coord != null) coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.BulkLock, act);
        else act();
    }

    [RelayCommand]
    private void UnlockAll()
    {
        if (ObjectManager == null) return;
        var coord = _chartViewModel?.DrawingEditCoordinator;
        Action act = () =>
        {
            using (ObjectManager.BeginBatch())
            {
                foreach (var item in TargetedItems.Where(i => i.EffectiveEditAllowed).ToList()) item.IsLocked = false;
            }
        };
        if (coord != null) coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.BulkLock, act);
        else act();
    }

    [RelayCommand]
    private void ShowAll()
    {
        if (ObjectManager == null) return;
        var coord = _chartViewModel?.DrawingEditCoordinator;
        Action act = () =>
        {
            using (ObjectManager.BeginBatch())
            {
                foreach (var item in TargetedItems.Where(i => i.EffectiveEditAllowed).ToList()) item.IsVisible = true;
            }
        };
        if (coord != null) coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.BulkVisibility, act);
        else act();
    }

    [RelayCommand]
    private void HideAll()
    {
        if (ObjectManager == null) return;
        var coord = _chartViewModel?.DrawingEditCoordinator;
        Action act = () =>
        {
            using (ObjectManager.BeginBatch())
            {
                foreach (var item in TargetedItems.Where(i => i.EffectiveEditAllowed).ToList()) item.IsVisible = false;
            }
        };
        if (coord != null) coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.BulkVisibility, act);
        else act();
    }

    [RelayCommand]
    private async Task DeleteAll()
    {
        if (ObjectManager == null) return;

        var targets = TargetedItems.Where(i => i.CanDelete).ToList();
        var owner=ObjectManager;var revision=owner.Revision;
        if (targets.Count == 0 || owner.RefuseGroupRemoval(targets.Select(i=>i.Id))) return;

        var dialogService = _dialogService ?? _chartViewModel?.DialogService;
        if (dialogService != null)
        {
            var title = LocalizationManager.Instance["Objects_ConfirmDeleteAll_Title"];
            var message = string.Format(LocalizationManager.Instance["Objects_ConfirmDeleteAll_Message"], targets.Count);
            if (!await dialogService.ShowConfirmationAsync(title, message)) return;
        }

        var coord = _chartViewModel?.DrawingEditCoordinator;
        if(!ReferenceEquals(owner,ObjectManager) || owner.Revision!=revision) return;
        Action act = () =>
        {
            if(owner.Revision!=revision || owner.RefuseGroupRemoval(targets.Select(i=>i.Id))) return;
            using (ObjectManager.BeginBatch())
            {
                foreach (var item in targets)
                {
                    if(ObjectManager.RemoveObject(item.Id)) LayerService?.RemoveObjectFromLayer(item.Id);
                }
            }
        };

        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.BulkDelete, act);
        }
        else
        {
            act();
            _chartViewModel?.PersistCurrentDrawings();
        }

        SyncFromManager();
    }

    public void Dispose()
    {
        ResetCandidates(null);
        if (_directLayerService != null)
        {
            _directLayerService.LayerStateChanged -= OnLayerStateChanged;
            _directLayerService = null;
        }

        if (_directObjectManager != null)
        {
            _directObjectManager.Synced -= OnManagerChanged;
            _directObjectManager = null;
        }

        UnhookCoordinator();

        if (_chartViewModel != null)
        {
            _chartViewModel.LayerService.LayerStateChanged -= OnLayerStateChanged;
            _chartViewModel.ObjectManager.Synced -= OnManagerChanged;
            _chartViewModel.PropertyChanged -= OnChartViewModelPropertyChanged;
            _chartViewModel = null;
        }
    }
}

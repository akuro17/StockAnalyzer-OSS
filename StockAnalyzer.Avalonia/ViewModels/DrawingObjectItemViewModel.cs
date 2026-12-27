using System;
using System.Collections.Generic;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Drawing;

namespace StockAnalyzer.Avalonia.ViewModels;

/// <summary>
/// ViewModel representing an individual drawing object in the Objects management list.
/// </summary>
public partial class DrawingObjectItemViewModel : ViewModelBase
{
    public IChartObject Model { get; }
    private readonly ChartObjectManager _manager;
    private readonly Action? _onStateChanged;

    public Guid Id => Model.Id;
    public ChartObjectType Type => Model.Type;
    public string DisplayName => DrawingObjectDisplayNameHelper.GetDisplayName(Model);
    public Color Color => Model.Color;
    private IBrush? _colorBrush;
    private Color _lastBrushColor;
    public IBrush ColorBrush
    {
        get
        {
            var modelColor = Model.Color;
            if (_colorBrush == null || _lastBrushColor != modelColor)
            {
                _lastBrushColor = modelColor;
                _colorBrush = new ImmutableSolidColorBrush(modelColor);
            }
            return _colorBrush;
        }
    }

    public bool IsIconObject => Model is IconObject;

    public global::Avalonia.Media.Imaging.Bitmap? IconThumbnail
    {
        get
        {
            if (Model is IconObject icon && !string.IsNullOrEmpty(icon.IconPath))
            {
                return _iconDrawingService?.GetAvaloniaBitmap(icon.IconPath);
            }
            return null;
        }
    }

    public bool IsVisible
    {
        get => _manager.IsVisible(Model.Id);
        set
        {
            if (!EffectiveEditAllowed) return;
            if (_manager.IsVisible(Model.Id) != value)
            {
                _manager.ToggleVisibility(Model.Id);
                OnPropertyChanged();
                _onStateChanged?.Invoke();
            }
        }
    }

    public bool IsLocked
    {
        get => _manager.IsLocked(Model.Id);
        set
        {
            if (!EffectiveEditAllowed) return;
            if (_manager.IsLocked(Model.Id) != value)
            {
                _manager.ToggleLock(Model.Id);
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanDelete));
                DeleteCommand.NotifyCanExecuteChanged();
                _onStateChanged?.Invoke();
            }
        }
    }

    public bool IsSelected
    {
        get => Model.IsSelected;
        set
        {
            if (Model.IsSelected != value)
            {
                if (value) _manager.SelectObject(Model.Id);
                else _manager.DeselectAll();
                OnPropertyChanged();
                _onStateChanged?.Invoke();
            }
        }
    }

    private bool _isTargeted;

    /// <summary>
    /// Marks this item as a target for the panel's bulk actions (Show/Hide/Lock/Unlock/Delete).
    /// Independent of <see cref="IsVisible"/> (render visibility) and <see cref="IsSelected"/> (canvas selection).
    /// </summary>
    public bool IsTargeted
    {
        get => _isTargeted;
        set
        {
            if (_isTargeted != value)
            {
                _isTargeted = value;
                OnPropertyChanged();
                _onStateChanged?.Invoke();
            }
        }
    }

    private bool _isEditingName;

    /// <summary>Whether the Layers Panel row is currently showing the inline rename TextBox for this item.</summary>
    public bool IsEditingName
    {
        get => _isEditingName;
        private set
        {
            if (_isEditingName != value)
            {
                _isEditingName = value;
                OnPropertyChanged();
            }
        }
    }

    private string _editableName = string.Empty;

    /// <summary>Working buffer bound to the inline rename TextBox; committed to <see cref="Model"/> on confirm.</summary>
    public string EditableName
    {
        get => _editableName;
        set
        {
            if (_editableName != value)
            {
                _editableName = value;
                OnPropertyChanged();
            }
        }
    }

    [RelayCommand]
    private void StartRename()
    {
        EditableName = DisplayName;
        IsEditingName = true;
    }

    [RelayCommand]
    private void CommitRename()
    {
        if (!EffectiveEditAllowed)
        {
            IsEditingName = false;
            return;
        }
        var coord = _coordinatorProvider?.Invoke();
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.SettingsApply, () =>
            {
                _manager.RenameObject(Model.Id, EditableName);
            });
        }
        else
        {
            _manager.RenameObject(Model.Id, EditableName);
        }
        IsEditingName = false;
        OnPropertyChanged(nameof(DisplayName));
        _onStateChanged?.Invoke();
    }

    [RelayCommand]
    private void CancelRename()
    {
        IsEditingName = false;
    }

    public DrawingMoveAxisMode MoveAxisMode
    {
        get => _manager.GetMoveAxisMode(Model.Id);
        set
        {
            if (_manager.GetMoveAxisMode(Model.Id) != value)
            {
                _manager.SetMoveAxisMode(Model.Id, value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsMoveModeXY));
                OnPropertyChanged(nameof(IsMoveModeX));
                OnPropertyChanged(nameof(IsMoveModeY));
                _onStateChanged?.Invoke();
            }
        }
    }

    public bool IsMoveModeXY => MoveAxisMode == DrawingMoveAxisMode.XY;
    public bool IsMoveModeX => MoveAxisMode == DrawingMoveAxisMode.X;
    public bool IsMoveModeY => MoveAxisMode == DrawingMoveAxisMode.Y;

    public int ZIndex => _manager.GetZIndex(Model.Id);

    public bool EffectiveEditAllowed
    {
        get
        {
            if (_layerService == null) return true;
            var layer = _layerService.GetLayerForObject(Model.Id);
            return layer == null || !layer.Value.IsEditLocked;
        }
    }

    public bool CanDelete => !_manager.IsLocked(Model.Id) && EffectiveEditAllowed;
    public bool CanCopy => !_manager.IsLocked(Model.Id) && EffectiveEditAllowed;
    public bool CanBringForward => _manager.CanBringForward(Model.Id) && EffectiveEditAllowed;
    public bool CanSendBackward => _manager.CanSendBackward(Model.Id) && EffectiveEditAllowed;

    private readonly Func<IChartObject, System.Threading.Tasks.Task>? _onOpenSettings;
    private readonly StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService? _iconDrawingService;
    private readonly StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? _layerService;
    private readonly Func<StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator?>? _coordinatorProvider;
    private readonly Func<Guid, bool>? _canLinkAsParent;
    private readonly Action<Guid>? _linkAsParent;
    private readonly Func<Guid, bool>? _canUnlink;
    private readonly Action<Guid>? _unlink;
    private readonly Func<Guid, LinkRole>? _getLinkRole;
    private readonly Func<StockAnalyzer.Avalonia.Drawing.DrawingCalculationContext>? _calculationContextProvider;
    private readonly Action<IChartObject>? _onObjectCloned;
    private readonly Func<int, ICoordinateTransform?>? _panelTransformResolver;

    public DrawingObjectItemViewModel(
        IChartObject model,
        ChartObjectManager manager,
        Action? onStateChanged = null,
        Func<IChartObject, System.Threading.Tasks.Task>? onOpenSettings = null,
        StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService? iconDrawingService = null,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService = null,
        Func<StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator?>? coordinatorProvider = null,
        Func<Guid, bool>? canLinkAsParent = null,
        Action<Guid>? linkAsParent = null,
        Func<Guid, bool>? canUnlink = null,
        Action<Guid>? unlink = null,
        Func<Guid, LinkRole>? getLinkRole = null,
        Func<StockAnalyzer.Avalonia.Drawing.DrawingCalculationContext>? calculationContextProvider = null,
        Action<IChartObject>? onObjectCloned = null,
        Func<int, ICoordinateTransform?>? panelTransformResolver = null)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _onStateChanged = onStateChanged;
        _onOpenSettings = onOpenSettings;
        _panelTransformResolver = panelTransformResolver;
        _iconDrawingService = iconDrawingService;
        _layerService = layerService;
        _coordinatorProvider = coordinatorProvider;
        _calculationContextProvider = calculationContextProvider;
        _onObjectCloned = onObjectCloned;
        _canLinkAsParent = canLinkAsParent;
        _linkAsParent = linkAsParent;
        _canUnlink = canUnlink;
        _unlink = unlink;
        _getLinkRole = getLinkRole;
    }

    /// <summary>Role of this object in its link group (None when not linked).</summary>
    public LinkRole LinkRole => _getLinkRole?.Invoke(Model.Id) ?? LinkRole.None;

    public bool IsLinked => LinkRole != LinkRole.None;
    public bool IsLinkParent => LinkRole == LinkRole.Parent;
    public bool IsLinkChild => LinkRole == LinkRole.Child;

    /// <summary>True when "link as parent" would newly link at least one checked object under this one.</summary>
    public bool CanLinkAsParent => _canLinkAsParent?.Invoke(Model.Id) == true;

    /// <summary>True when this object or any checked object is linked (nothing to unlink otherwise).</summary>
    public bool CanUnlink => _canUnlink?.Invoke(Model.Id) == true;

    /// <summary>Re-evaluates link availability and badges; called whenever targeting or link state may have changed.</summary>
    public void RefreshLinkState()
    {
        OnPropertyChanged(nameof(LinkRole));
        OnPropertyChanged(nameof(IsLinked));
        OnPropertyChanged(nameof(IsLinkParent));
        OnPropertyChanged(nameof(IsLinkChild));
        OnPropertyChanged(nameof(CanLinkAsParent));
        OnPropertyChanged(nameof(CanUnlink));
        LinkAsParentCommand.NotifyCanExecuteChanged();
        UnlinkCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanLinkAsParent))]
    private void LinkAsParent()
    {
        if (!EffectiveEditAllowed) return;
        _linkAsParent?.Invoke(Model.Id);
    }

    [RelayCommand(CanExecute = nameof(CanUnlink))]
    private void Unlink()
    {
        _unlink?.Invoke(Model.Id);
    }

    public void RefreshState()
    {
        OnPropertyChanged(nameof(EffectiveEditAllowed));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(IsSelected));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(MoveAxisMode));
        OnPropertyChanged(nameof(IsMoveModeXY));
        OnPropertyChanged(nameof(IsMoveModeX));
        OnPropertyChanged(nameof(IsMoveModeY));
        OnPropertyChanged(nameof(ZIndex));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanCopy));
        OnPropertyChanged(nameof(CanBringForward));
        OnPropertyChanged(nameof(CanSendBackward));
        OnPropertyChanged(nameof(Color));
        OnPropertyChanged(nameof(ColorBrush));
        OnPropertyChanged(nameof(IsIconObject));
        OnPropertyChanged(nameof(IconThumbnail));
        OnPropertyChanged(nameof(EligibleTargetLayers));
        OnPropertyChanged(nameof(HasEligibleTargetLayers));
        BringForwardCommand.NotifyCanExecuteChanged();
        SendBackwardCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        ToggleVisibilityCommand.NotifyCanExecuteChanged();
        ToggleLockCommand.NotifyCanExecuteChanged();
        RefreshLinkState();
    }

    public bool HasEligibleTargetLayers => EligibleTargetLayers.Count > 0;

    public IReadOnlyList<StockAnalyzer.Core.Models.Drawing.DrawingLayerRecord> EligibleTargetLayers
    {
        get
        {
            if (_layerService == null) return Array.Empty<StockAnalyzer.Core.Models.Drawing.DrawingLayerRecord>();
            var currentLayer = _layerService.GetLayerForObject(Model.Id);
            if (!currentLayer.HasValue) return Array.Empty<StockAnalyzer.Core.Models.Drawing.DrawingLayerRecord>();
            var panelLayers = _layerService.GetLayersForPanel(currentLayer.Value.Panel);
            var list = new List<StockAnalyzer.Core.Models.Drawing.DrawingLayerRecord>();
            for (int i = 0; i < panelLayers.Count; i++)
            {
                var l = panelLayers[i];
                if (l.LayerId != currentLayer.Value.LayerId && !l.IsEditLocked)
                {
                    list.Add(l);
                }
            }
            return list;
        }
    }

    public string? LastConflictNotice { get; private set; }

    [RelayCommand]
    public void MoveToLayer(Guid targetLayerId)
    {
        LastConflictNotice = null;
        if (!EffectiveEditAllowed || _layerService == null) return;

        var sourceLayer = _layerService.GetLayerForObject(Model.Id);
        var targetLayer = _layerService.GetLayer(targetLayerId);
        if (!sourceLayer.HasValue || !targetLayer.HasValue) return;
        if (sourceLayer.Value.LayerId == targetLayer.Value.LayerId || sourceLayer.Value.Panel != targetLayer.Value.Panel) return;
        if (sourceLayer.Value.IsEditLocked || targetLayer.Value.IsEditLocked) return;

        bool prevEffective = Model.IsPinnedToChart || sourceLayer.Value.IsScreenSpace;
        bool nextEffective = Model.IsPinnedToChart || targetLayer.Value.IsScreenSpace;
        bool needsConversion = prevEffective != nextEffective;

        Action? apply = null;
        ICoordinateTransform? chartTransform = null;
        if (needsConversion)
        {
            chartTransform = _panelTransformResolver?.Invoke(Model.PanelIndex);
            if (!ScreenSpaceCoordinateConverter.TryStage(Model, chartTransform, nextEffective, out apply))
            {
                return;
            }
        }

        void ExecuteMove()
        {
            apply?.Invoke();
            _layerService.MoveObjectToLayer(Model.Id, targetLayerId);
        }

        var coord = _coordinatorProvider?.Invoke();
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.ObjectMoveToLayer, ExecuteMove);
            _onStateChanged?.Invoke();
        }
        else
        {
            ExecuteMove();
            _onStateChanged?.Invoke();
        }
    }

    [RelayCommand]
    private void SetMoveAxisMode(DrawingMoveAxisMode mode)
    {
        if (!EffectiveEditAllowed) return;
        MoveAxisMode = mode;
    }

    [RelayCommand]
    private void SetMoveAxisModeString(string modeStr)
    {
        if (!EffectiveEditAllowed) return;
        if (Enum.TryParse<DrawingMoveAxisMode>(modeStr, true, out var mode))
        {
            MoveAxisMode = mode;
        }
    }

    [RelayCommand]
    private void Select()
    {
        IsSelected = !IsSelected;
    }

    [RelayCommand(CanExecute = nameof(EffectiveEditAllowed))]
    private void ToggleVisibility()
    {
        if (!EffectiveEditAllowed) return;
        var coord = _coordinatorProvider?.Invoke();
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.VisibilityToggle, () =>
            {
                _manager.ToggleVisibility(Model.Id);
            });
        }
        else
        {
            _manager.ToggleVisibility(Model.Id);
        }
        OnPropertyChanged(nameof(IsVisible));
        _onStateChanged?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(EffectiveEditAllowed))]
    private void ToggleLock()
    {
        if (!EffectiveEditAllowed) return;
        var coord = _coordinatorProvider?.Invoke();
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.LockToggle, () =>
            {
                _manager.ToggleLock(Model.Id);
            });
        }
        else
        {
            _manager.ToggleLock(Model.Id);
        }
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(CanDelete));
        DeleteCommand.NotifyCanExecuteChanged();
        _onStateChanged?.Invoke();
    }

    [RelayCommand]
    private void AdvanceAnchorPoint()
    {
        if (!EffectiveEditAllowed) return;
        // Always select on click, even for single-point objects where the manager call below is a
        // no-op (nothing to cycle to) -- otherwise the "AP" button appears completely unresponsive
        // for those tools instead of at least revealing which object it belongs to.
        _manager.AdvanceAnchorPoint(Model.Id);
        if (!IsSelected) IsSelected = true;
        _onStateChanged?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void Copy()
    {
        if (!EffectiveEditAllowed) return;
        var coord = _coordinatorProvider?.Invoke();
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Duplicate, () =>
            {
                var clone = _manager.DuplicateObject(Model.Id);
                RecalculateCopy(clone);
                if (clone != null && _layerService != null)
                {
                    var srcLayer = _layerService.GetLayerForObject(Model.Id);
                    if (srcLayer != null)
                    {
                        _layerService.AddObjectToLayer(clone.Id, srcLayer.Value.Panel, srcLayer.Value.LayerId);
                    }
                }
            });
        }
        else
        {
            var clone = _manager.DuplicateObject(Model.Id);
            RecalculateCopy(clone);
            if (clone != null && _layerService != null)
            {
                var srcLayer = _layerService.GetLayerForObject(Model.Id);
                if (srcLayer != null)
                {
                    _layerService.AddObjectToLayer(clone.Id, srcLayer.Value.Panel, srcLayer.Value.LayerId);
                }
            }
        }
    }

    /// <summary>A copy has no candle-dependent derived state yet; derive it so the copy shows the same values as a fresh object.</summary>
    private void RecalculateCopy(IChartObject? clone)
    {
        if (clone == null || _calculationContextProvider == null) return;
        StockAnalyzer.Avalonia.Drawing.DrawingRecalculation.AfterObjectsCreated(new[] { clone }, _calculationContextProvider());
        _onObjectCloned?.Invoke(clone);
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task OpenSettingsAsync()
    {
        if (!EffectiveEditAllowed) return;
        if (_onOpenSettings != null)
        {
            await _onOpenSettings(Model);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        if (!EffectiveEditAllowed || _manager.RefuseGroupRemoval(Model.Id)) return;
        var coord = _coordinatorProvider?.Invoke();
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Delete, () =>
            {
                if(_manager.RemoveObject(Model.Id)) _layerService?.RemoveObjectFromLayer(Model.Id);
            });
        }
        else
        {
            if(_manager.RemoveObject(Model.Id)) _layerService?.RemoveObjectFromLayer(Model.Id);
        }
    }

    [RelayCommand(CanExecute = nameof(CanBringForward))]
    private void BringForward()
    {
        if (!EffectiveEditAllowed) return;
        var coord = _coordinatorProvider?.Invoke();
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.ZOrderChange, () =>
            {
                _layerService?.MoveObjectWithinLayer(Model.Id, +1);
                _manager.BringForward(Model.Id);
            });
        }
        else
        {
            _layerService?.MoveObjectWithinLayer(Model.Id, +1);
            _manager.BringForward(Model.Id);
        }
    }

    [RelayCommand(CanExecute = nameof(CanSendBackward))]
    private void SendBackward()
    {
        if (!EffectiveEditAllowed) return;
        var coord = _coordinatorProvider?.Invoke();
        if (coord != null)
        {
            coord.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.ZOrderChange, () =>
            {
                _layerService?.MoveObjectWithinLayer(Model.Id, -1);
                _manager.SendBackward(Model.Id);
            });
        }
        else
        {
            _layerService?.MoveObjectWithinLayer(Model.Id, -1);
            _manager.SendBackward(Model.Id);
        }
    }
}

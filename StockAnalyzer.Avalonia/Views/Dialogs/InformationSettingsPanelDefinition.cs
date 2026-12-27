using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Avalonia.Views.Backtest;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

public sealed partial class InformationLayoutItemRowViewModel : ObservableObject
{
    private readonly Action<InformationLayoutItemRowViewModel> _clearColor;
    private readonly Action<InformationLayoutItemRowViewModel> _toggleSlotMode;
    private readonly Action<InformationLayoutItemRowViewModel> _remove;
    private bool _suppressColorMark;

    public Guid EntryId { get; }
    public string FieldKey { get; }
    public string DisplayName { get; }
    public bool IsSlot => InformationFieldCatalog.IsSlotKey(FieldKey);
    public bool HasSwatchColor { get; }
    public IBrush? SwatchBrush { get; }

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private Color _pickerColor;

    [ObservableProperty]
    private bool _hasCustomColor;

    [ObservableProperty]
    private InformationSlotLayoutMode _slotMode;

    public string ColorBadgeLabel => HasCustomColor
        ? LocalizeOrFallback("InfoSetting_CustomColor", "Custom")
        : LocalizeOrFallback("InfoSetting_InheritColor", "Default");

    public string SlotModeLabel => SlotMode == InformationSlotLayoutMode.Vertical
        ? LocalizeOrFallback("InfoSetting_SlotVertical", "Vertical")
        : LocalizeOrFallback("InfoSetting_SlotHorizontal", "Horizontal");

    public InformationLayoutItemRowViewModel(
        InformationLayoutItemRecord record,
        Color defaultColor,
        InformationSlotLayoutMode slotMode,
        IndicatorColor? swatchColor,
        Action<InformationLayoutItemRowViewModel> clearColor,
        Action<InformationLayoutItemRowViewModel> toggleSlotMode,
        Action<InformationLayoutItemRowViewModel> remove)
    {
        EntryId = record.EntryId == Guid.Empty ? Guid.NewGuid() : record.EntryId;
        FieldKey = record.FieldKey;
        DisplayName = InformationFieldCatalog.GetDisplayName(FieldKey, k => LocalizationManager.Instance[k]);
        _isVisible = record.IsVisible;
        _slotMode = slotMode;
        _clearColor = clearColor;
        _toggleSlotMode = toggleSlotMode;
        _remove = remove;

        if (swatchColor.HasValue)
        {
            HasSwatchColor = true;
            SwatchBrush = new SolidColorBrush(Color.FromArgb(swatchColor.Value.A, swatchColor.Value.R, swatchColor.Value.G, swatchColor.Value.B));
        }

        _suppressColorMark = true;
        _hasCustomColor = record.CustomFontColorArgb.HasValue;
        _pickerColor = record.CustomFontColorArgb.HasValue
            ? Color.FromUInt32(record.CustomFontColorArgb.Value)
            : defaultColor;
        _suppressColorMark = false;
    }

    partial void OnPickerColorChanged(Color value)
    {
        if (_suppressColorMark) return;
        HasCustomColor = true;
        OnPropertyChanged(nameof(ColorBadgeLabel));
    }

    partial void OnHasCustomColorChanged(bool value) => OnPropertyChanged(nameof(ColorBadgeLabel));

    partial void OnSlotModeChanged(InformationSlotLayoutMode value) => OnPropertyChanged(nameof(SlotModeLabel));

    public void SetInheritedColorPreview(Color defaultColor)
    {
        _suppressColorMark = true;
        PickerColor = defaultColor;
        HasCustomColor = false;
        _suppressColorMark = false;
        OnPropertyChanged(nameof(ColorBadgeLabel));
    }

    [RelayCommand]
    private void ClearColor() => _clearColor(this);

    [RelayCommand]
    private void ToggleSlotMode() => _toggleSlotMode(this);

    [RelayCommand]
    private void Remove() => _remove(this);

    public InformationLayoutItemRecord ToRecord() => new()
    {
        EntryId = EntryId,
        Kind = InformationItemKind.Field,
        FieldKey = FieldKey,
        IsVisible = IsVisible,
        CustomFontColorArgb = HasCustomColor ? PickerColor.ToUInt32() : null
    };

    internal static string LocalizeOrFallback(string key, string fallback)
    {
        string s = LocalizationManager.Instance[key];
        return string.IsNullOrWhiteSpace(s) || (s.StartsWith('[') && s.EndsWith(']')) ? fallback : s;
    }
}

public sealed partial class InformationLineFolderViewModel : ObservableObject
{
    private readonly Action<InformationLineFolderViewModel> _deleteFolder;

    public Guid BreakEntryId { get; }
    public ObservableCollection<InformationLayoutItemRowViewModel> Items { get; } = new();

    [ObservableProperty]
    private int _lineNumber;

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private bool _canDelete;

    public bool IsEmpty => Items.Count == 0;

    public string Title => string.Format(
        InformationLayoutItemRowViewModel.LocalizeOrFallback("InfoSetting_LineFolderFormat", "Line {0}"),
        LineNumber);

    public InformationLineFolderViewModel(int lineNumber, Guid breakEntryId, Action<InformationLineFolderViewModel> deleteFolder)
    {
        _lineNumber = lineNumber;
        BreakEntryId = breakEntryId == Guid.Empty ? Guid.NewGuid() : breakEntryId;
        _deleteFolder = deleteFolder;
        Items.CollectionChanged += OnItemsCollectionChanged;
    }

    partial void OnLineNumberChanged(int value) => OnPropertyChanged(nameof(Title));

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void DeleteFolder() => _deleteFolder(this);
}

public sealed partial class InformationCatalogItemRowViewModel : ObservableObject
{
    private readonly Action<InformationCatalogItemRowViewModel> _addItem;

    public string FieldKey { get; }
    public string DisplayName { get; }
    public IndicatorColor? SwatchColor { get; }
    public bool HasSwatchColor { get; }
    public IBrush? SwatchBrush { get; }

    public InformationCatalogItemRowViewModel(
        string fieldKey,
        string displayName,
        IndicatorColor? swatchColor,
        Action<InformationCatalogItemRowViewModel> addItem)
    {
        FieldKey = fieldKey;
        DisplayName = displayName;
        SwatchColor = swatchColor;
        _addItem = addItem;

        if (swatchColor.HasValue)
        {
            HasSwatchColor = true;
            SwatchBrush = new SolidColorBrush(Color.FromArgb(swatchColor.Value.A, swatchColor.Value.R, swatchColor.Value.G, swatchColor.Value.B));
        }
    }

    [RelayCommand]
    private void AddItem() => _addItem(this);
}

public sealed partial class InformationCatalogFolderViewModel : ObservableObject
{
    public string Title { get; }
    public ObservableCollection<InformationCatalogItemRowViewModel> Items { get; } = new();

    [ObservableProperty]
    private bool _isExpanded = true;

    public bool IsEmpty => Items.Count == 0;
    public string CountText => $"({Items.Count})";

    public InformationCatalogFolderViewModel(string title)
    {
        Title = title;
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(CountText));
        };
    }
}

/// <summary>
/// Settings panel definition for the Information drawing tool.
/// Synchronizes Card Appearance, Line-Folder Display Layout (add/remove, Drag-and-Drop across folders,
/// individual Technical Indicator &amp; Drawing selection), and Data-tab Catalog Folders at bottom.
/// </summary>
public sealed class InformationSettingsPanelDefinition : IDrawingSettingsPanelDefinition
{
    internal const string InfoFieldDragFormat = "StockAnalyzer.InformationLayoutField";
    internal const string InfoCatalogDragFormat = "StockAnalyzer.InformationCatalogField";

    public DrawingSettingsWindowHint? WindowHint => new()
    {
        Width = 760,
        MinWidth = 680,
        CanResize = true
    };

    public bool CanHandle(IChartObject drawing) => drawing is InformationObject;

    private sealed class HiddenLayoutRecordEntry
    {
        public required InformationLayoutItemRecord Record { get; init; }
        public Guid? AfterVisibleEntryId { get; set; }
        public int FallbackFolderIndex { get; set; }
    }

    private sealed class DialogSessionState
    {
        public bool HandlersWired;
        public bool IsPopulating;
        public bool HasCustomFillColor;
        public bool HasCustomFontColor;
        public Color BaseFontColor;
        public ChartType EffectiveChartType = ChartType.Candlestick;
        public ChartInformationSnapshot? Snapshot;
        public ObservableCollection<InformationLineFolderViewModel> Folders { get; } = new();
        public ObservableCollection<InformationCatalogFolderViewModel> CatalogFolders { get; } = new();
        public List<HiddenLayoutRecordEntry> HiddenRecords { get; } = new();

        public InformationLayoutItemRowViewModel? PressedItem;
        public InformationCatalogItemRowViewModel? PressedCatalogItem;
        public global::Avalonia.Point PressPoint;
        public Border? DropHighlightControl;
        public string? DropHighlightClass;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, DialogSessionState> _sessions = new();

    public void Activate(Window dialogWindow)
    {
        var genericColorPanel = dialogWindow.FindControl<StackPanel>("GenericColorPanel");
        var thicknessPanel = dialogWindow.FindControl<StackPanel>("ThicknessPanel");
        var infoPanel = dialogWindow.FindControl<StackPanel>("InformationPanel");

        if (genericColorPanel != null) genericColorPanel.IsVisible = true;
        if (thicknessPanel != null) thicknessPanel.IsVisible = true;
        if (infoPanel != null) infoPanel.IsVisible = true;

        var session = _sessions.GetOrCreateValue(dialogWindow);
        var layoutList = dialogWindow.FindControl<ItemsControl>("InformationLayoutList");
        if (layoutList != null)
        {
            layoutList.ItemsSource = session.Folders;
        }
        var catalogList = dialogWindow.FindControl<ItemsControl>("InformationCatalogList");
        if (catalogList != null)
        {
            catalogList.ItemsSource = session.CatalogFolders;
        }

        WireDialogControlsOnce(dialogWindow, session);
    }

    private void WireDialogControlsOnce(Window dialogWindow, DialogSessionState session)
    {
        if (session.HandlersWired) return;
        session.HandlersWired = true;

        var fillColorPicker = dialogWindow.FindControl<ColorPicker>("InformationFillColorPicker");
        var fontColorPicker = dialogWindow.FindControl<ColorPicker>("InformationFontColorPicker");
        var addLineBtn = dialogWindow.FindControl<Button>("InformationAddLineFolderButton");
        var resetLayoutBtn = dialogWindow.FindControl<Button>("InformationResetLayoutButton");
        var layoutList = dialogWindow.FindControl<ItemsControl>("InformationLayoutList");
        var catalogList = dialogWindow.FindControl<ItemsControl>("InformationCatalogList");

        if (fillColorPicker != null) fillColorPicker.ColorChanged += OnFillColorChanged;
        if (fontColorPicker != null) fontColorPicker.ColorChanged += OnFontColorChanged;
        if (addLineBtn != null) addLineBtn.Click += OnAddLineFolderClick;
        if (resetLayoutBtn != null) resetLayoutBtn.Click += OnResetLayoutClick;

        if (layoutList != null)
        {
            DragDrop.SetAllowDrop(layoutList, true);
            layoutList.AddHandler(InputElement.PointerPressedEvent, OnLayoutPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
            layoutList.AddHandler(InputElement.PointerMovedEvent, OnLayoutPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
            layoutList.AddHandler(InputElement.PointerReleasedEvent, OnLayoutPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
            layoutList.AddHandler(InputElement.PointerCaptureLostEvent, OnLayoutPointerCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
            layoutList.AddHandler(DragDrop.DragOverEvent, OnLayoutDragOver);
            layoutList.AddHandler(DragDrop.DragLeaveEvent, OnLayoutDragLeave);
            layoutList.AddHandler(DragDrop.DropEvent, OnLayoutDrop);
        }

        if (catalogList != null)
        {
            catalogList.AddHandler(InputElement.PointerPressedEvent, OnCatalogPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
            catalogList.AddHandler(InputElement.PointerMovedEvent, OnCatalogPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
            catalogList.AddHandler(InputElement.PointerReleasedEvent, OnCatalogPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
            catalogList.AddHandler(InputElement.PointerCaptureLostEvent, OnCatalogPointerCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
        }

        void OnFillColorChanged(object? sender, ColorChangedEventArgs e)
        {
            if (session.IsPopulating) return;
            session.HasCustomFillColor = true;
        }

        void OnFontColorChanged(object? sender, ColorChangedEventArgs e)
        {
            if (session.IsPopulating) return;
            session.HasCustomFontColor = true;
            session.BaseFontColor = e.NewColor;
            RefreshInheritedRowPreviews(session);
        }

        void OnAddLineFolderClick(object? sender, RoutedEventArgs e)
        {
            var folder = CreateFolder(session, session.Folders.Count + 1, Guid.NewGuid());
            session.Folders.Add(folder);
            UpdateFolderMetadata(session.Folders);
        }

        void OnResetLayoutClick(object? sender, RoutedEventArgs e)
        {
            var defaults = InformationFieldCatalog.CreateDefaultLayout();
            RebuildFolders(session, defaults, InformationSlotLayoutMode.Vertical, InformationSlotLayoutMode.Vertical);
            RefreshCatalogFolders(session);
        }

        void OnLayoutPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not ItemsControl list) return;
            if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) return;
            if (e.Source is not Visual sourceVisual) return;

            var rowBorder = FindRowBorder(sourceVisual);
            if (rowBorder == null || rowBorder.DataContext is not InformationLayoutItemRowViewModel itemRow) return;

            if (sourceVisual is Control sourceControl)
            {
                if (!IndicatorListDragGesture.ShouldStartOnPress(sourceControl, rowBorder) ||
                    sourceControl.FindAncestorOfType<ColorPicker>(includeSelf: true) != null)
                {
                    return;
                }
            }

            session.PressedItem = itemRow;
            session.PressedCatalogItem = null;
            session.PressPoint = e.GetPosition(list);
            e.Pointer.Capture(list);
        }

        void OnLayoutPointerMoved(object? sender, PointerEventArgs e)
        {
            if (session.PressedItem is null || sender is not ItemsControl list) return;
            var point = e.GetCurrentPoint(list);
            if (!point.Properties.IsLeftButtonPressed)
            {
                ResetPressedDrag(session, list, e.Pointer);
                return;
            }

            if (!ConditionDragGesture.HasMovedFarEnough(session.PressPoint, point.Position, ConditionDragGesture.DefaultDragThreshold)) return;

            var itemToDrag = session.PressedItem;
            ResetPressedDrag(session, list, e.Pointer);

#pragma warning disable CS0618
            var data = new DataObject();
            data.Set(InfoFieldDragFormat, itemToDrag);
            _ = RunDragAsync(session, e, data);
#pragma warning restore CS0618
        }

        void OnLayoutPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (sender is ItemsControl list) ResetPressedDrag(session, list, e.Pointer);
        }

        void OnLayoutPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            session.PressedItem = null;
        }

        void OnCatalogPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not ItemsControl list) return;
            if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) return;
            if (e.Source is not Visual sourceVisual) return;

            var rowBorder = FindCatalogRowBorder(sourceVisual);
            if (rowBorder == null || rowBorder.DataContext is not InformationCatalogItemRowViewModel catalogRow) return;

            if (sourceVisual is Control sourceControl && !IndicatorListDragGesture.ShouldStartOnPress(sourceControl, rowBorder))
            {
                return;
            }

            session.PressedCatalogItem = catalogRow;
            session.PressedItem = null;
            session.PressPoint = e.GetPosition(list);
            e.Pointer.Capture(list);
        }

        void OnCatalogPointerMoved(object? sender, PointerEventArgs e)
        {
            if (session.PressedCatalogItem is null || sender is not ItemsControl list) return;
            var point = e.GetCurrentPoint(list);
            if (!point.Properties.IsLeftButtonPressed)
            {
                ResetPressedDrag(session, list, e.Pointer);
                return;
            }

            if (!ConditionDragGesture.HasMovedFarEnough(session.PressPoint, point.Position, ConditionDragGesture.DefaultDragThreshold)) return;

            var catalogToDrag = session.PressedCatalogItem;
            ResetPressedDrag(session, list, e.Pointer);

#pragma warning disable CS0618
            var data = new DataObject();
            data.Set(InfoCatalogDragFormat, catalogToDrag);
            _ = RunDragAsync(session, e, data);
#pragma warning restore CS0618
        }

        void OnCatalogPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (sender is ItemsControl list) ResetPressedDrag(session, list, e.Pointer);
        }

        void OnCatalogPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            session.PressedCatalogItem = null;
        }

        void OnLayoutDragOver(object? sender, DragEventArgs e)
        {
            if (sender is not ItemsControl list || (DraggedField(e) is null && DraggedCatalogItem(e) is null))
            {
                e.DragEffects = DragDropEffects.None;
                ClearDropHighlight(session);
                return;
            }

            if (ResolveDropTarget(list, e) is not { } hit)
            {
                e.DragEffects = DragDropEffects.None;
                ClearDropHighlight(session);
                return;
            }

            e.DragEffects = DragDropEffects.Move;
            if (hit.TargetRow != null)
            {
                string dropClass = hit.Placement == ConditionDropPlacement.Before
                    ? IndicatorListDragGesture.DropBeforeClass
                    : IndicatorListDragGesture.DropAfterClass;
                ShowDropHighlight(session, hit.Control, dropClass);
            }
            else
            {
                ShowDropHighlight(session, hit.Control, ConditionDragGesture.DropInsideClass);
            }
            e.Handled = true;
        }

        void OnLayoutDragLeave(object? sender, DragEventArgs e) => ClearDropHighlight(session);

        void OnLayoutDrop(object? sender, DragEventArgs e)
        {
            ClearDropHighlight(session);
            if (sender is not ItemsControl list || ResolveDropTarget(list, e) is not { } hit) return;

            if (DraggedField(e) is { } dragged)
            {
                if (hit.TargetRow != null)
                {
                    MoveField(session.Folders, dragged, hit.TargetRow, hit.Placement);
                }
                else if (hit.TargetFolder != null)
                {
                    MoveFieldToFolder(session.Folders, dragged, hit.TargetFolder);
                }
                e.Handled = true;
            }
            else if (DraggedCatalogItem(e) is { } catalogItem)
            {
                AddCatalogItemAtDrop(session, catalogItem, hit);
                e.Handled = true;
            }
        }
    }

    public void Populate(Window dialogWindow, IChartObject drawing)
    {
        if (drawing is not InformationObject infoObj) return;

        var session = _sessions.GetOrCreateValue(dialogWindow);
        session.IsPopulating = true;
        try
        {
            session.HasCustomFillColor = infoObj.HasCustomFillColor;
            session.HasCustomFontColor = infoObj.HasCustomFontColor;
            session.BaseFontColor = infoObj.FontColor;
            session.Snapshot = infoObj.Snapshot;
            session.EffectiveChartType = infoObj.Snapshot?.ActiveChartType ?? ChartType.Candlestick;

            var fillColorPicker = dialogWindow.FindControl<ColorPicker>("InformationFillColorPicker");
            var fillOpacitySpin = dialogWindow.FindControl<NumericUpDown>("InformationFillOpacitySpin");
            var fontColorPicker = dialogWindow.FindControl<ColorPicker>("InformationFontColorPicker");
            var fontSizeSpin = dialogWindow.FindControl<NumericUpDown>("InformationFontSizeSpin");

            if (fillColorPicker != null) fillColorPicker.Color = infoObj.FillColor;
            if (fillOpacitySpin != null) fillOpacitySpin.Value = infoObj.FillOpacity;
            if (fontColorPicker != null) fontColorPicker.Color = infoObj.FontColor;
            if (fontSizeSpin != null) fontSizeSpin.Value = (decimal)infoObj.FontSize;

            RebuildFolders(session, InformationFieldCatalog.NormalizeLayout(infoObj.LayoutItems), infoObj.IndicatorsSlotMode, infoObj.DrawingsSlotMode);
            RefreshCatalogFolders(session);
        }
        finally
        {
            session.IsPopulating = false;
        }
    }

    public void Commit(Window dialogWindow, IChartObject drawing)
    {
        if (drawing is not InformationObject infoObj) return;

        var session = _sessions.GetOrCreateValue(dialogWindow);
        var fillColorPicker = dialogWindow.FindControl<ColorPicker>("InformationFillColorPicker");
        var fillOpacitySpin = dialogWindow.FindControl<NumericUpDown>("InformationFillOpacitySpin");
        var fontColorPicker = dialogWindow.FindControl<ColorPicker>("InformationFontColorPicker");
        var fontSizeSpin = dialogWindow.FindControl<NumericUpDown>("InformationFontSizeSpin");

        if (session.HasCustomFillColor && fillColorPicker != null)
        {
            infoObj.FillColor = fillColorPicker.Color;
        }
        else
        {
            infoObj.ResetFillColor();
        }

        if (fillOpacitySpin?.Value != null)
        {
            infoObj.FillOpacity = (int)fillOpacitySpin.Value.Value;
        }

        if (session.HasCustomFontColor && fontColorPicker != null)
        {
            infoObj.FontColor = fontColorPicker.Color;
        }
        else
        {
            infoObj.ResetFontColor();
        }

        if (fontSizeSpin?.Value != null)
        {
            infoObj.FontSize = (double)fontSizeSpin.Value.Value;
        }

        var items = new List<InformationLayoutItemRecord>();
        var emittedHidden = new HashSet<int>();

        void EmitHiddenAnchoredAfter(Guid? anchorId)
        {
            for (int h = 0; h < session.HiddenRecords.Count; h++)
            {
                if (!emittedHidden.Contains(h) && session.HiddenRecords[h].AfterVisibleEntryId == anchorId)
                {
                    items.Add(session.HiddenRecords[h].Record.Clone());
                    emittedHidden.Add(h);
                }
            }
        }

        void EmitHiddenForEmptyFolder(int folderIndex)
        {
            for (int h = 0; h < session.HiddenRecords.Count; h++)
            {
                if (!emittedHidden.Contains(h) &&
                    session.HiddenRecords[h].AfterVisibleEntryId == null &&
                    session.HiddenRecords[h].FallbackFolderIndex == folderIndex)
                {
                    items.Add(session.HiddenRecords[h].Record.Clone());
                    emittedHidden.Add(h);
                }
            }
        }

        for (int f = 0; f < session.Folders.Count; f++)
        {
            var folder = session.Folders[f];
            bool hasVisible = folder.Items.Count > 0;
            bool hasHiddenInFolder = session.HiddenRecords.Any(h =>
                h.AfterVisibleEntryId == null && h.FallbackFolderIndex == f);

            if (!hasVisible && !hasHiddenInFolder)
            {
                continue;
            }

            if (items.Count > 0)
            {
                items.Add(new InformationLayoutItemRecord
                {
                    EntryId = folder.BreakEntryId,
                    Kind = InformationItemKind.LineBreak,
                    FieldKey = InformationFieldCatalog.LineBreakKey,
                    IsVisible = true
                });
            }

            if (hasVisible)
            {
                for (int r = 0; r < folder.Items.Count; r++)
                {
                    var row = folder.Items[r];
                    items.Add(row.ToRecord());
                    if (row.FieldKey == InformationFieldCatalog.Indicators)
                    {
                        infoObj.IndicatorsSlotMode = row.SlotMode;
                    }
                    else if (row.FieldKey == InformationFieldCatalog.Drawings)
                    {
                        infoObj.DrawingsSlotMode = row.SlotMode;
                    }
                    EmitHiddenAnchoredAfter(row.EntryId);
                }
            }
            else
            {
                EmitHiddenForEmptyFolder(f);
            }
        }

        for (int h = 0; h < session.HiddenRecords.Count; h++)
        {
            if (emittedHidden.Add(h))
            {
                items.Add(session.HiddenRecords[h].Record.Clone());
            }
        }

        infoObj.LayoutItems = items;
        infoObj.InvalidateLayoutCache();
    }

    private void RebuildFolders(
        DialogSessionState session,
        IReadOnlyList<InformationLayoutItemRecord> records,
        InformationSlotLayoutMode indicatorsMode,
        InformationSlotLayoutMode drawingsMode)
    {
        session.Folders.Clear();
        session.HiddenRecords.Clear();

        var currentFolder = CreateFolder(session, 1, Guid.NewGuid());
        session.Folders.Add(currentFolder);
        Guid? lastVisibleInFolder = null;

        for (int i = 0; i < records.Count; i++)
        {
            var rec = records[i];
            if (rec == null) continue;

            if (rec.Kind == InformationItemKind.LineBreak)
            {
                bool currentHasContent = currentFolder.Items.Count > 0 ||
                    session.HiddenRecords.Any(h => h.FallbackFolderIndex == session.Folders.Count - 1);
                if (currentHasContent)
                {
                    currentFolder = CreateFolder(session, session.Folders.Count + 1, rec.EntryId);
                    session.Folders.Add(currentFolder);
                    lastVisibleInFolder = null;
                }
                continue;
            }

            if (InformationFieldCatalog.IsFieldApplicable(rec.FieldKey, session.EffectiveChartType))
            {
                var mode = rec.FieldKey == InformationFieldCatalog.Drawings ? drawingsMode : indicatorsMode;
                var row = CreateRow(rec, session, mode, ResolveSwatchColor(session.Snapshot, rec.FieldKey));
                currentFolder.Items.Add(row);
                lastVisibleInFolder = row.EntryId;
            }
            else
            {
                var cloned = rec.Clone();
                if (cloned.EntryId == Guid.Empty) cloned.EntryId = Guid.NewGuid();
                session.HiddenRecords.Add(new HiddenLayoutRecordEntry
                {
                    Record = cloned,
                    AfterVisibleEntryId = lastVisibleInFolder,
                    FallbackFolderIndex = session.Folders.Count - 1
                });
            }
        }

        UpdateFolderMetadata(session.Folders);
    }

    private void RefreshCatalogFolders(DialogSessionState session)
    {
        var activeKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int f = 0; f < session.Folders.Count; f++)
        {
            var items = session.Folders[f].Items;
            for (int r = 0; r < items.Count; r++)
            {
                activeKeys.Add(items[r].FieldKey);
            }
        }

        if (session.CatalogFolders.Count == 0)
        {
            session.CatalogFolders.Add(new InformationCatalogFolderViewModel(
                InformationLayoutItemRowViewModel.LocalizeOrFallback("InfoSetting_Catalog_MarketData", "Market Data")));
            session.CatalogFolders.Add(new InformationCatalogFolderViewModel(
                InformationLayoutItemRowViewModel.LocalizeOrFallback("InfoSetting_Catalog_Indicators", "Technical Indicators")));
            session.CatalogFolders.Add(new InformationCatalogFolderViewModel(
                InformationLayoutItemRowViewModel.LocalizeOrFallback("InfoSetting_Catalog_Drawings", "Drawing Tools")));
        }

        var marketFolder = session.CatalogFolders[0];
        var indicatorsFolder = session.CatalogFolders[1];
        var drawingsFolder = session.CatalogFolders[2];

        marketFolder.Items.Clear();
        indicatorsFolder.Items.Clear();
        drawingsFolder.Items.Clear();

        void AddToCatalog(InformationCatalogFolderViewModel folder, string fieldKey, string displayName, IndicatorColor? swatch)
        {
            folder.Items.Add(new InformationCatalogItemRowViewModel(
                fieldKey,
                displayName,
                swatch,
                addItem: item =>
                {
                    if (session.Folders.Count == 0)
                    {
                        session.Folders.Add(CreateFolder(session, 1, Guid.NewGuid()));
                        UpdateFolderMetadata(session.Folders);
                    }
                    var targetFolder = session.Folders[^1];
                    var rec = InformationFieldCatalog.Field(item.FieldKey);
                    var row = CreateRow(rec, session, InformationSlotLayoutMode.Vertical, item.SwatchColor);
                    targetFolder.Items.Add(row);
                    RefreshCatalogFolders(session);
                }));
        }

        // 1. Market Data
        for (int i = 0; i < InformationFieldCatalog.MarketDataFieldKeys.Count; i++)
        {
            string key = InformationFieldCatalog.MarketDataFieldKeys[i];
            if (!InformationFieldCatalog.IsFieldApplicable(key, session.EffectiveChartType)) continue;
            if (activeKeys.Contains(key)) continue;
            AddToCatalog(marketFolder, key, InformationFieldCatalog.GetDisplayName(key, k => LocalizationManager.Instance[k]), null);
        }

        // 2. Individual Technical Indicators (no longer lumped into a single block)
        if (session.Snapshot?.Indicators != null && session.EffectiveChartType != ChartType.ReverseWatch)
        {
            var seenInd = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < session.Snapshot.Indicators.Count; i++)
            {
                var ind = session.Snapshot.Indicators[i];
                string fieldKey = InformationFieldCatalog.MakeIndicatorKey(ind.ResolvedItemKey);
                if (!seenInd.Add(fieldKey) || activeKeys.Contains(fieldKey)) continue;
                AddToCatalog(indicatorsFolder, fieldKey, ind.Name, ind.Color);
            }
        }

        // 3. Individual Drawing Tools
        if (session.Snapshot?.Drawings != null)
        {
            var seenDrw = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < session.Snapshot.Drawings.Count; i++)
            {
                var drw = session.Snapshot.Drawings[i];
                string fieldKey = InformationFieldCatalog.MakeDrawingKey(drw.ResolvedItemKey);
                if (!seenDrw.Add(fieldKey) || activeKeys.Contains(fieldKey)) continue;
                AddToCatalog(drawingsFolder, fieldKey, drw.FullLabel, drw.Color);
            }
        }
    }

    private static IndicatorColor? ResolveSwatchColor(ChartInformationSnapshot? snapshot, string fieldKey)
    {
        if (snapshot == null) return null;
        if (InformationFieldCatalog.TryGetIndicatorItemKey(fieldKey, out string indKey))
        {
            foreach (var ind in snapshot.Indicators)
            {
                if (string.Equals(ind.ResolvedItemKey, indKey, StringComparison.Ordinal)) return ind.Color;
            }
        }
        else if (InformationFieldCatalog.TryGetDrawingItemKey(fieldKey, out string drwKey))
        {
            foreach (var drw in snapshot.Drawings)
            {
                if (string.Equals(drw.ResolvedItemKey, drwKey, StringComparison.Ordinal)) return drw.Color;
            }
        }
        return null;
    }

    private InformationLineFolderViewModel CreateFolder(DialogSessionState session, int lineNumber, Guid breakEntryId)
    {
        return new InformationLineFolderViewModel(lineNumber, breakEntryId, folder =>
        {
            if (session.Folders.Count <= 1) return;
            int idx = session.Folders.IndexOf(folder);
            if (idx < 0) return;

            var targetFolder = idx > 0 ? session.Folders[idx - 1] : session.Folders[idx + 1];
            foreach (var item in folder.Items.ToList())
            {
                folder.Items.Remove(item);
                targetFolder.Items.Add(item);
            }

            session.Folders.RemoveAt(idx);
            UpdateFolderMetadata(session.Folders);
        });
    }

    private InformationLayoutItemRowViewModel CreateRow(
        InformationLayoutItemRecord record,
        DialogSessionState session,
        InformationSlotLayoutMode slotMode,
        IndicatorColor? swatchColor)
    {
        return new InformationLayoutItemRowViewModel(
            record,
            session.BaseFontColor,
            slotMode,
            swatchColor,
            clearColor: row => row.SetInheritedColorPreview(session.BaseFontColor),
            toggleSlotMode: row =>
            {
                if (row.IsSlot)
                {
                    row.SlotMode = row.SlotMode == InformationSlotLayoutMode.Vertical
                        ? InformationSlotLayoutMode.Horizontal
                        : InformationSlotLayoutMode.Vertical;
                }
            },
            remove: row =>
            {
                var containing = FindContainingFolder(session.Folders, row, out int idx);
                if (containing == null || idx < 0) return;

                Guid? replacementAnchor = idx > 0 ? containing.Items[idx - 1].EntryId : null;
                for (int h = 0; h < session.HiddenRecords.Count; h++)
                {
                    if (session.HiddenRecords[h].AfterVisibleEntryId == row.EntryId)
                    {
                        session.HiddenRecords[h].AfterVisibleEntryId = replacementAnchor;
                    }
                }

                containing.Items.RemoveAt(idx);
                RefreshCatalogFolders(session);
            });
    }

    private void AddCatalogItemAtDrop(DialogSessionState session, InformationCatalogItemRowViewModel catalogItem, DropTargetHit hit)
    {
        var rec = InformationFieldCatalog.Field(catalogItem.FieldKey);
        var newRow = CreateRow(rec, session, InformationSlotLayoutMode.Vertical, catalogItem.SwatchColor);

        if (hit.TargetRow != null)
        {
            var folder = FindContainingFolder(session.Folders, hit.TargetRow, out int targetIdx);
            if (folder != null)
            {
                int insertIdx = hit.Placement == ConditionDropPlacement.Before ? targetIdx : targetIdx + 1;
                insertIdx = Math.Clamp(insertIdx, 0, folder.Items.Count);
                folder.Items.Insert(insertIdx, newRow);
                RefreshCatalogFolders(session);
                return;
            }
        }

        if (hit.TargetFolder != null)
        {
            hit.TargetFolder.Items.Add(newRow);
            RefreshCatalogFolders(session);
        }
    }

    internal static bool MoveField(
        IList<InformationLineFolderViewModel> folders,
        InformationLayoutItemRowViewModel source,
        InformationLayoutItemRowViewModel target,
        ConditionDropPlacement placement)
    {
        if (ReferenceEquals(source, target) || placement == ConditionDropPlacement.Inside) return false;

        InformationLineFolderViewModel? sourceFolder = FindContainingFolder(folders, source, out int oldIdx);
        InformationLineFolderViewModel? targetFolder = FindContainingFolder(folders, target, out int targetIdx);
        if (sourceFolder == null || targetFolder == null) return false;

        if (ReferenceEquals(sourceFolder, targetFolder))
        {
            int rawIdx = placement == ConditionDropPlacement.Before ? targetIdx : targetIdx + 1;
            int newIdx = oldIdx < rawIdx ? rawIdx - 1 : rawIdx;
            newIdx = Math.Clamp(newIdx, 0, targetFolder.Items.Count - 1);
            if (oldIdx == newIdx) return false;
            targetFolder.Items.Move(oldIdx, newIdx);
            return true;
        }

        sourceFolder.Items.RemoveAt(oldIdx);
        int insertIdx = placement == ConditionDropPlacement.Before ? targetIdx : targetIdx + 1;
        insertIdx = Math.Clamp(insertIdx, 0, targetFolder.Items.Count);
        targetFolder.Items.Insert(insertIdx, source);
        return true;
    }

    internal static bool MoveFieldToFolder(
        IList<InformationLineFolderViewModel> folders,
        InformationLayoutItemRowViewModel source,
        InformationLineFolderViewModel targetFolder)
    {
        InformationLineFolderViewModel? sourceFolder = FindContainingFolder(folders, source, out int oldIdx);
        if (sourceFolder == null) return false;

        if (ReferenceEquals(sourceFolder, targetFolder))
        {
            if (oldIdx == targetFolder.Items.Count - 1) return false;
            targetFolder.Items.Move(oldIdx, targetFolder.Items.Count - 1);
            return true;
        }

        sourceFolder.Items.RemoveAt(oldIdx);
        targetFolder.Items.Add(source);
        return true;
    }

    private static InformationLineFolderViewModel? FindContainingFolder(
        IList<InformationLineFolderViewModel> folders,
        InformationLayoutItemRowViewModel item,
        out int index)
    {
        for (int f = 0; f < folders.Count; f++)
        {
            int idx = folders[f].Items.IndexOf(item);
            if (idx >= 0)
            {
                index = idx;
                return folders[f];
            }
        }
        index = -1;
        return null;
    }

    private static void UpdateFolderMetadata(ObservableCollection<InformationLineFolderViewModel> folders)
    {
        bool canDelete = folders.Count > 1;
        for (int i = 0; i < folders.Count; i++)
        {
            folders[i].LineNumber = i + 1;
            folders[i].CanDelete = canDelete;
        }
    }

    private static void RefreshInheritedRowPreviews(DialogSessionState session)
    {
        for (int f = 0; f < session.Folders.Count; f++)
        {
            var items = session.Folders[f].Items;
            for (int i = 0; i < items.Count; i++)
            {
                var row = items[i];
                if (!row.HasCustomColor)
                {
                    row.SetInheritedColorPreview(session.BaseFontColor);
                }
            }
        }
    }

    private static void ResetPressedDrag(DialogSessionState session, ItemsControl list, IPointer? pointer)
    {
        if (pointer != null && ReferenceEquals(pointer.Captured, list))
        {
            pointer.Capture(null);
        }
        session.PressedItem = null;
        session.PressedCatalogItem = null;
    }

#pragma warning disable CS0618
    private static async Task RunDragAsync(DialogSessionState session, PointerEventArgs e, DataObject data)
    {
        try
        {
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
        }
        catch
        {
            // Ignore interrupted or cancelled drags
        }
        finally
        {
            ClearDropHighlight(session);
        }
    }

    private static InformationLayoutItemRowViewModel? DraggedField(DragEventArgs e)
    {
        return e.Data.Contains(InfoFieldDragFormat) ? e.Data.Get(InfoFieldDragFormat) as InformationLayoutItemRowViewModel : null;
    }

    private static InformationCatalogItemRowViewModel? DraggedCatalogItem(DragEventArgs e)
    {
        return e.Data.Contains(InfoCatalogDragFormat) ? e.Data.Get(InfoCatalogDragFormat) as InformationCatalogItemRowViewModel : null;
    }
#pragma warning restore CS0618

    private static Border? FindBorderWithClass(Visual? visual, string className)
    {
        var border = visual?.FindAncestorOfType<Border>(includeSelf: true);
        while (border != null && !border.Classes.Contains(className))
        {
            border = border.GetVisualParent()?.FindAncestorOfType<Border>(includeSelf: true);
        }
        return border;
    }

    private static Border? FindRowBorder(Visual? visual) => FindBorderWithClass(visual, IndicatorListDragGesture.RowClass);
    private static Border? FindCatalogRowBorder(Visual? visual) => FindBorderWithClass(visual, "CatalogRow");
    private static Border? FindFolderCardBorder(Visual? visual) => FindBorderWithClass(visual, "InfoFolderCard");

    private readonly record struct DropTargetHit(
        Border Control,
        InformationLayoutItemRowViewModel? TargetRow,
        InformationLineFolderViewModel? TargetFolder,
        ConditionDropPlacement Placement);

    private static DropTargetHit? ResolveDropTarget(ItemsControl list, DragEventArgs e)
    {
        Visual? source = list.GetVisualAt(e.GetPosition(list)) ?? (e.Source as Visual);
        Border? rowBorder = FindRowBorder(source);
        if (rowBorder?.DataContext is InformationLayoutItemRowViewModel targetRow)
        {
            var inRow = e.GetPosition(rowBorder);
            var placement = IndicatorListDragGesture.GetRowPlacement(inRow.Y, rowBorder.Bounds.Height);
            return new DropTargetHit(rowBorder, targetRow, null, placement);
        }

        Border? folderBorder = FindFolderCardBorder(source);
        if (folderBorder?.DataContext is InformationLineFolderViewModel targetFolder)
        {
            Border? lastRowBorder = folderBorder.GetVisualDescendants()
                .OfType<Border>()
                .LastOrDefault(b => b.Classes.Contains(IndicatorListDragGesture.RowClass));
            if (lastRowBorder?.DataContext is InformationLayoutItemRowViewModel lastRow &&
                e.GetPosition(lastRowBorder).Y >= 0)
            {
                return new DropTargetHit(lastRowBorder, lastRow, null, ConditionDropPlacement.After);
            }

            return new DropTargetHit(folderBorder, null, targetFolder, ConditionDropPlacement.Inside);
        }

        return null;
    }

    private static void ShowDropHighlight(DialogSessionState session, Border control, string dropClass)
    {
        if (ReferenceEquals(session.DropHighlightControl, control) && session.DropHighlightClass == dropClass)
        {
            return;
        }
        ClearDropHighlight(session);
        control.Classes.Add(dropClass);
        session.DropHighlightControl = control;
        session.DropHighlightClass = dropClass;
    }

    private static void ClearDropHighlight(DialogSessionState session)
    {
        if (session.DropHighlightControl != null && session.DropHighlightClass != null)
        {
            session.DropHighlightControl.Classes.Remove(session.DropHighlightClass);
        }
        session.DropHighlightControl = null;
        session.DropHighlightClass = null;
    }
}

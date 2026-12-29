using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Avalonia.Views.Backtest;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

public sealed partial class MetricLayoutRowViewModel : ObservableObject
{
    private readonly Action _onEdited;

    public string Key { get; }
    public string DisplayName { get; }
    public string GroupLabel { get; }
    public bool IsExtended { get; }
    public RegimeCardSection RequiredSection { get; }

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private bool _isAvailable = true;

    public double RowOpacity => IsAvailable ? 1.0 : 0.55;

    public MetricLayoutRowViewModel(
        CanvasMetricDescriptor descriptor,
        bool isVisible,
        bool isAvailable,
        Action onEdited)
    {
        Key = descriptor.Key;
        DisplayName = descriptor.CanvasLabel;
        GroupLabel = CanvasMetricLayoutHelper.GetGroupTitle(descriptor.Group);
        IsExtended = descriptor.IsExtended;
        RequiredSection = descriptor.RequiredSection;
        _isVisible = isVisible;
        _isAvailable = isAvailable;
        _onEdited = onEdited;
    }

    partial void OnIsVisibleChanged(bool value) => _onEdited();

    partial void OnIsAvailableChanged(bool value) => OnPropertyChanged(nameof(RowOpacity));

    public MetricLayoutItemRecord ToRecord() => new()
    {
        Key = Key,
        IsVisible = IsVisible
    };
}

/// <summary>
/// Shared CheckBox + Drag-and-Drop reordering helper for metric layout lists in <see cref="DrawingSettingsDialog"/>.
/// Reuses <see cref="IndicatorListDragGesture"/> and <see cref="ConditionDragGesture"/> without duplicating drag math.
/// </summary>
public static class MetricLayoutListHelper
{
    private sealed class DragSession
    {
        public MetricLayoutRowViewModel? PressedRow;
        public global::Avalonia.Point PressPoint;
        public Border? DropHighlightControl;
        public string? DropHighlightClass;
    }

    public static void PopulateRows(
        ObservableCollection<MetricLayoutRowViewModel> target,
        IReadOnlyList<MetricLayoutItemRecord> layout,
        IReadOnlyList<CanvasMetricDescriptor> catalog,
        Func<CanvasMetricDescriptor, bool> isAvailable,
        Action onEdited)
    {
        target.Clear();
        var normalized = CanvasMetricLayoutHelper.NormalizeLayout(layout, catalog);
        for (int i = 0; i < normalized.Count; i++)
        {
            var rec = normalized[i];
            if (!CanvasMetricLayoutHelper.TryFindDescriptor(catalog, rec.Key, out var desc))
            {
                continue;
            }

            target.Add(new MetricLayoutRowViewModel(desc, rec.IsVisible, isAvailable(desc), onEdited));
        }
    }

    public static void RefreshAvailability(
        ObservableCollection<MetricLayoutRowViewModel> rows,
        IReadOnlyList<CanvasMetricDescriptor> catalog,
        Func<CanvasMetricDescriptor, bool> isAvailable)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (CanvasMetricLayoutHelper.TryFindDescriptor(catalog, rows[i].Key, out var desc))
            {
                rows[i].IsAvailable = isAvailable(desc);
            }
        }
    }

    public static List<MetricLayoutItemRecord> ExportRecords(IReadOnlyList<MetricLayoutRowViewModel> rows)
    {
        var list = new List<MetricLayoutItemRecord>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            list.Add(rows[i].ToRecord());
        }
        return list;
    }

    public static bool MoveRow(
        IList<MetricLayoutRowViewModel> rows,
        MetricLayoutRowViewModel source,
        MetricLayoutRowViewModel target,
        ConditionDropPlacement placement)
    {
        if (ReferenceEquals(source, target) || placement == ConditionDropPlacement.Inside)
        {
            return false;
        }

        int oldIdx = rows.IndexOf(source);
        int targetIdx = rows.IndexOf(target);
        if (oldIdx < 0 || targetIdx < 0)
        {
            return false;
        }

        int rawIdx = placement == ConditionDropPlacement.Before ? targetIdx : targetIdx + 1;
        int newIdx = oldIdx < rawIdx ? rawIdx - 1 : rawIdx;
        newIdx = Math.Clamp(newIdx, 0, rows.Count - 1);
        if (oldIdx == newIdx)
        {
            return false;
        }

        if (rows is ObservableCollection<MetricLayoutRowViewModel> observable)
        {
            observable.Move(oldIdx, newIdx);
        }
        else
        {
            rows.RemoveAt(oldIdx);
            rows.Insert(newIdx, source);
        }

        return true;
    }

    public static void Attach(
        ItemsControl list,
        ObservableCollection<MetricLayoutRowViewModel> rows,
        string dragFormat,
        Action onOrderChanged)
    {
        var session = new DragSession();
        DragDrop.SetAllowDrop(list, true);

        list.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) return;
            if (e.Source is not Visual sourceVisual) return;

            Border? rowBorder = FindRowBorder(sourceVisual);
            if (rowBorder?.DataContext is not MetricLayoutRowViewModel row) return;

            if (sourceVisual is Control sourceControl && !IndicatorListDragGesture.ShouldStartOnPress(sourceControl, rowBorder))
            {
                return;
            }

            session.PressedRow = row;
            session.PressPoint = e.GetPosition(list);
            e.Pointer.Capture(list);
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        list.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (session.PressedRow is null) return;
            var point = e.GetCurrentPoint(list);
            if (!point.Properties.IsLeftButtonPressed)
            {
                ResetPressed(session, list, e.Pointer);
                return;
            }

            if (!ConditionDragGesture.HasMovedFarEnough(session.PressPoint, point.Position, ConditionDragGesture.DefaultDragThreshold))
            {
                return;
            }

            var item = session.PressedRow;
            ResetPressed(session, list, e.Pointer);

#pragma warning disable CS0618
            var data = new DataObject();
            data.Set(dragFormat, item);
            _ = RunDragAsync(session, e, data);
#pragma warning restore CS0618
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        list.AddHandler(InputElement.PointerReleasedEvent, (_, e) => ResetPressed(session, list, e.Pointer), RoutingStrategies.Bubble, handledEventsToo: true);
        list.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => session.PressedRow = null, RoutingStrategies.Bubble, handledEventsToo: true);

        list.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (GetDraggedRow(e, dragFormat) is not { } source || ResolveDropTarget(list, e) is not { } hit || ReferenceEquals(source, hit.Target))
            {
                e.DragEffects = DragDropEffects.None;
                ClearHighlight(session);
                return;
            }

            e.DragEffects = DragDropEffects.Move;
            string dropClass = hit.Placement == ConditionDropPlacement.Before
                ? IndicatorListDragGesture.DropBeforeClass
                : IndicatorListDragGesture.DropAfterClass;
            ShowHighlight(session, hit.Border, dropClass);
            e.Handled = true;
        });

        list.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearHighlight(session));

        list.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            ClearHighlight(session);
            if (GetDraggedRow(e, dragFormat) is not { } source || ResolveDropTarget(list, e) is not { } hit)
            {
                return;
            }

            if (MoveRow(rows, source, hit.Target, hit.Placement))
            {
                onOrderChanged();
            }
            e.Handled = true;
        });
    }

    private static void ResetPressed(DragSession session, ItemsControl list, IPointer? pointer)
    {
        if (pointer != null && ReferenceEquals(pointer.Captured, list))
        {
            pointer.Capture(null);
        }
        session.PressedRow = null;
    }

#pragma warning disable CS0618
    private static async Task RunDragAsync(DragSession session, PointerEventArgs e, DataObject data)
    {
        try
        {
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
        }
        catch
        {
            // Ignore cancelled drags
        }
        finally
        {
            ClearHighlight(session);
        }
    }

    private static MetricLayoutRowViewModel? GetDraggedRow(DragEventArgs e, string dragFormat)
        => e.Data.Contains(dragFormat) ? e.Data.Get(dragFormat) as MetricLayoutRowViewModel : null;
#pragma warning restore CS0618

    private static Border? FindRowBorder(Visual? visual)
    {
        var border = visual?.FindAncestorOfType<Border>(includeSelf: true);
        while (border != null && !border.Classes.Contains(IndicatorListDragGesture.RowClass))
        {
            border = border.GetVisualParent()?.FindAncestorOfType<Border>(includeSelf: true);
        }
        return border;
    }

    private readonly record struct DropTarget(Border Border, MetricLayoutRowViewModel Target, ConditionDropPlacement Placement);

    private static DropTarget? ResolveDropTarget(ItemsControl list, DragEventArgs e)
    {
        Visual? source = list.GetVisualAt(e.GetPosition(list)) ?? (e.Source as Visual);
        Border? border = FindRowBorder(source);
        if (border?.DataContext is not MetricLayoutRowViewModel target)
        {
            return null;
        }

        var inRow = e.GetPosition(border);
        var placement = IndicatorListDragGesture.GetRowPlacement(inRow.Y, border.Bounds.Height);
        return new DropTarget(border, target, placement);
    }

    private static void ShowHighlight(DragSession session, Border control, string dropClass)
    {
        if (ReferenceEquals(session.DropHighlightControl, control) && session.DropHighlightClass == dropClass)
        {
            return;
        }
        ClearHighlight(session);
        control.Classes.Add(dropClass);
        session.DropHighlightControl = control;
        session.DropHighlightClass = dropClass;
    }

    private static void ClearHighlight(DragSession session)
    {
        if (session.DropHighlightControl != null && session.DropHighlightClass != null)
        {
            session.DropHighlightControl.Classes.Remove(session.DropHighlightClass);
        }
        session.DropHighlightControl = null;
        session.DropHighlightClass = null;
    }
}

/// <summary>
/// Shared nullable font/background ColorPicker + theme-default reset helper for range statistics panels.
/// </summary>
internal static class RangeStatsStyleControlsHelper
{
    public sealed class ColorSession
    {
        public bool IsUpdating;
    }

    public static void Attach(
        ColorSession session,
        ColorPicker? fontPicker,
        Button? resetFontBtn,
        ColorPicker? bgPicker,
        Button? resetBgBtn,
        Action<uint?> setFont,
        Action<uint?> setBg)
    {
        if (fontPicker != null)
        {
            fontPicker.ColorChanged += (_, e) =>
            {
                if (session.IsUpdating) return;
                var c = e.NewColor;
                setFont(((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B);
                if (resetFontBtn != null) resetFontBtn.IsEnabled = true;
            };
        }

        if (resetFontBtn != null)
        {
            resetFontBtn.Click += (_, _) =>
            {
                session.IsUpdating = true;
                try
                {
                    setFont(null);
                    if (fontPicker != null) fontPicker.Color = StockAnalyzer.Avalonia.Drawing.DrawingThemeContext.MainTextColor;
                    resetFontBtn.IsEnabled = false;
                }
                finally { session.IsUpdating = false; }
            };
        }

        if (bgPicker != null)
        {
            bgPicker.ColorChanged += (_, e) =>
            {
                if (session.IsUpdating) return;
                var c = e.NewColor;
                setBg((0xFFu << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B);
                if (resetBgBtn != null) resetBgBtn.IsEnabled = true;
            };
        }

        if (resetBgBtn != null)
        {
            resetBgBtn.Click += (_, _) =>
            {
                session.IsUpdating = true;
                try
                {
                    setBg(null);
                    if (bgPicker != null) bgPicker.Color = GetDefaultBackgroundColor();
                    resetBgBtn.IsEnabled = false;
                }
                finally { session.IsUpdating = false; }
            };
        }
    }

    public static void Populate(
        ColorSession session,
        ColorPicker? fontPicker,
        Button? resetFontBtn,
        ColorPicker? bgPicker,
        Button? resetBgBtn,
        uint? customFontArgb,
        uint? customBgArgb)
    {
        session.IsUpdating = true;
        try
        {
            if (fontPicker != null)
            {
                fontPicker.Color = customFontArgb is { } fa
                    ? FromArgb(fa, forceOpaqueIfZero: true)
                    : StockAnalyzer.Avalonia.Drawing.DrawingThemeContext.MainTextColor;
            }
            if (resetFontBtn != null) resetFontBtn.IsEnabled = customFontArgb.HasValue;

            if (bgPicker != null)
            {
                bgPicker.Color = customBgArgb is { } ba
                    ? FromArgb(ba, forceOpaqueIfZero: true, forceOpaque: true)
                    : GetDefaultBackgroundColor();
            }
            if (resetBgBtn != null) resetBgBtn.IsEnabled = customBgArgb.HasValue;
        }
        finally { session.IsUpdating = false; }
    }

    private static global::Avalonia.Media.Color GetDefaultBackgroundColor()
    {
        var bg = StockAnalyzer.Avalonia.Drawing.DrawingThemeContext.ChartBackground;
        return global::Avalonia.Media.Color.FromArgb(255, bg.Red, bg.Green, bg.Blue);
    }

    private static global::Avalonia.Media.Color FromArgb(uint argb, bool forceOpaqueIfZero, bool forceOpaque = false)
    {
        byte a = forceOpaque ? (byte)255 : (byte)((argb >> 24) & 0xFF);
        if (forceOpaqueIfZero && a == 0) a = 255;
        byte r = (byte)((argb >> 16) & 0xFF);
        byte g = (byte)((argb >> 8) & 0xFF);
        byte b = (byte)(argb & 0xFF);
        return global::Avalonia.Media.Color.FromArgb(a, r, g, b);
    }
}

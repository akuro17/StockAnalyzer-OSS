using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Avalonia;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>General Color.A does not control an editable stroke on this tool, even without a panel.</summary>
public interface IIndependentStrokeAlpha { }

/// <summary>
/// Interface for all drawable chart objects (Avalonia Version)
/// </summary>
public interface IChartObject
{
    Guid Id { get; }
    ChartObjectType Type { get; }

    /// <summary>
    /// Optional user-assigned display name shown in the Layers Panel in place of the localized type name.
    /// Null or empty means "use the default localized type name". Must be a real settable property on every
    /// implementer (not a default interface member) so it round-trips through <c>ChartObjectJsonConverter</c>'s
    /// reflection-based serialization.
    /// </summary>
    string? CustomName { get; set; }

    List<ChartPoint> Points { get; }

    [Category("Style")]
    [DisplayName("Color")]
    [ParameterTag(DrawingParameterTags.Common)]
    Color Color { get; set; }

    [Category("Style")]
    [DisplayName("Thickness")]
    [Range(0.1, 10.0)]
    [ParameterTag(DrawingParameterTags.Common)]
    double Thickness { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    bool IsSelected { get; set; }

    /// <summary>
    /// Controls visibility. When false, the object is not rendered and is excluded from hit tests.
    /// </summary>
    [Category("Style")]
    [DisplayName("Visible")]
    [ParameterTag(DrawingParameterTags.Common)]
    bool IsVisible { get; set; }

    /// <summary>
    /// Prevents deletion when locked.
    /// </summary>
    [Category("Style")]
    [DisplayName("Locked")]
    [ParameterTag(DrawingParameterTags.Common)]
    bool IsLocked { get; set; }

    /// <summary>
    /// Whether this object is pinned to screen/viewport coordinates rather than scrolling with chart bars/prices.
    /// Must be a real settable property on every concrete drawing class for reflection-based persistence.
    /// </summary>
    [Category("Style")]
    [DisplayName("Pin to Chart Position")]
    [ParameterTag(DrawingParameterTags.Common)]
    bool IsPinnedToChart { get => false; set { } }

    /// <summary>
    /// Z-order for rendering. Higher values are drawn on top of lower values.
    /// </summary>
    [Category("Style")]
    [DisplayName("Z-Index")]
    [Range(0, 100)]
    [ParameterTag(DrawingParameterTags.Common)]
    int ZIndex { get; set; }

    /// <summary>
    /// Priority level for resolving rendering or signal conflicts.
    /// Higher values carry more weight. Default is 0.
    /// </summary>
    int Priority { get; set; }

    /// <summary>
    /// Movement axis constraint mode (XY, X, Y). Default is XY (free 2D movement). Must be a real
    /// settable property on every implementer (not a default interface member) so it round-trips
    /// through <c>ChartObjectJsonConverter</c>'s reflection-based serialization -- see
    /// <see cref="CustomName"/> for why a DIM here would silently fail to persist.
    /// </summary>
    [Category("Coordinates")]
    [DisplayName("Move Axis Mode")]
    [ParameterTag(DrawingParameterTags.Geometry)]
    DrawingMoveAxisMode MoveAxisMode { get; set; }

    /// <summary>
    /// Whether <see cref="MoveAxisMode"/> was explicitly chosen for this object (via
    /// <c>ChartObjectManager.SetMoveAxisMode</c>), as opposed to still following the chart-wide
    /// default. False by default. Needed because an explicit choice of XY (the same value as the
    /// default) would otherwise be indistinguishable from "never touched" -- see
    /// <c>ChartObjectManager.HasExplicitMoveAxisMode</c>. Must be a real settable property on every
    /// implementer (not a default interface member) so it round-trips through
    /// <c>ChartObjectJsonConverter</c>'s reflection-based serialization -- see
    /// <see cref="CustomName"/> for why a DIM here would silently fail to persist.
    /// </summary>
    bool IsMoveAxisModeExplicit { get; set; }

    /// <summary>
    /// Index into <see cref="Points"/> designating the reference/anchor control point
    /// used as the pivot for future rotation and extension-line operations.
    /// Default is 0 (the start point).
    /// </summary>
    int AnchorPointIndex { get; set; }

    /// <summary>
    /// Index of the target sub-window panel this object belongs to.
    /// -1 represents the Main Chart. Values &gt;= 0 represent sub-window indicator panels (0 to K-1).
    /// Default is -1 (Main Chart).
    /// </summary>
    [Category("Coordinates")]
    [DisplayName("Panel Index")]
    [ParameterTag(DrawingParameterTags.Geometry)]
    int PanelIndex { get => -1; set { } }


    /// <summary>Render object to SKCanvas (SkiaSharp)</summary>
    void Render(SkiaSharp.SKCanvas canvas, ICoordinateTransform transform);

    /// <summary>Get SkiaSharp Color</summary>
    SkiaSharp.SKColor SkiaColor { get; }

    /// <summary>Hit test at screen coordinate</summary>
    bool HitTest(global::Avalonia.Point screenPoint, ICoordinateTransform transform, double tolerance = ChartConstants.DefaultHitTestTolerance);

    /// <summary>Translate object by offset</summary>
    void Translate(TimeSpan timeDelta, decimal priceDelta);
}

/// <summary>
/// Implemented by drawing objects whose deferred recalculation cost scales superlinearly
/// beyond simple bar counts (e.g., SSA SVD trajectory decomposition).
/// </summary>
public interface IComputationalCostAware
{
    long EstimateComputationalCost(int candleCount);
}


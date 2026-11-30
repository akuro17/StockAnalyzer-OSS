using System;
using Avalonia;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// Interactive axis strip regions surrounding the chart plot area.
/// </summary>
public enum AxisHitZone
{
    None = 0,
    RightYAxis = 1,
    LeftYAxis = 2,
    BottomXAxis = 3,
    TopXAxis = 4
}

/// <summary>
/// Immutable result of an axis hit-test against <see cref="ChartLayoutContext"/>.
/// <see cref="PanelIndex"/> is <c>-1</c> for the main chart or <c>0..K-1</c> for sub-window panels.
/// </summary>
public readonly record struct AxisHitResult(AxisHitZone Zone, int PanelIndex)
{
    public static AxisHitResult None => new(AxisHitZone.None, ChartLayoutExtensions.MainChartPanelIndex);
}

/// <summary>
/// Single source of truth for classifying pointer positions into interactive Y/X axis regions
/// and resolving their highlight rectangles from <see cref="ChartLayoutContext"/>.
/// </summary>
public static class AxisHitTest
{
    /// <summary>
    /// Classifies <paramref name="screenPoint"/> against the axis margins of <paramref name="layout"/>.
    /// Left Y-axis and Top X-axis hit regions activate only when their corresponding axis is visible
    /// (<paramref name="isLeftAxisVisible"/> / <paramref name="isTopAxisVisible"/>) and has positive margin.
    /// The bottom-right overlay corner (gear / Auto buttons) is excluded.
    /// </summary>
    public static AxisHitResult HitTest(
        global::Avalonia.Point screenPoint,
        ChartLayoutContext layout,
        bool isLeftAxisVisible = false,
        bool isTopAxisVisible = false)
    {
        double x = screenPoint.X;
        double y = screenPoint.Y;
        var chartArea = layout.ChartArea;
        var total = layout.TotalBounds;

        bool hasMainHeight = chartArea.Height > 0;
        bool hasPanelHeight = HasPositivePanelArea(layout);

        if (chartArea.Width <= 0 || total.Width <= 0 || total.Height <= 0 || (!hasMainHeight && !hasPanelHeight))
        {
            return AxisHitResult.None;
        }

        double axisBottomY = ResolveAxisBottomY(layout);

        // Exclude bottom-right corner where Scale Options gear and Auto Fit ToggleButton sit.
        if (x > chartArea.Right && y > axisBottomY)
        {
            return AxisHitResult.None;
        }

        // Right Y-axis (Main chart + Sub-panels)
        if (layout.MarginRight > 0 && x > chartArea.Right && x <= total.Right)
        {
            if (hasMainHeight && y >= chartArea.Top && y <= chartArea.Bottom)
            {
                return new AxisHitResult(AxisHitZone.RightYAxis, ChartLayoutExtensions.MainChartPanelIndex);
            }

            if (layout.PanelAreas != null)
            {
                for (int i = 0; i < layout.PanelAreas.Count; i++)
                {
                    var pa = layout.PanelAreas[i];
                    if (pa.Height > 0 && y >= pa.Top && y <= pa.Bottom)
                    {
                        return new AxisHitResult(AxisHitZone.RightYAxis, i);
                    }
                }
            }

            return AxisHitResult.None;
        }

        // Left Y-axis (active only when LeftYAxisScale is visible)
        if (isLeftAxisVisible && layout.MarginLeft > 0 && hasMainHeight
            && x >= total.Left && x < chartArea.Left
            && y >= chartArea.Top && y <= chartArea.Bottom)
        {
            return new AxisHitResult(AxisHitZone.LeftYAxis, ChartLayoutExtensions.MainChartPanelIndex);
        }

        // Bottom X-axis
        if (layout.MarginBottom > 0
            && x >= chartArea.Left && x <= chartArea.Right
            && y > axisBottomY && y <= total.Bottom)
        {
            return new AxisHitResult(AxisHitZone.BottomXAxis, ChartLayoutExtensions.MainChartPanelIndex);
        }

        // Top X-axis (active only when TopXAxisScale is visible)
        if (isTopAxisVisible && layout.MarginTop > 0
            && x >= chartArea.Left && x <= chartArea.Right
            && y >= total.Top && y < chartArea.Top)
        {
            return new AxisHitResult(AxisHitZone.TopXAxis, ChartLayoutExtensions.MainChartPanelIndex);
        }

        return AxisHitResult.None;
    }

    /// <summary>
    /// Computes the screen-space highlight rectangle for <paramref name="hit"/>, or <c>null</c> if none/invalid.
    /// </summary>
    public static Rect? TryGetHighlightRect(AxisHitResult hit, ChartLayoutContext layout)
    {
        var chartArea = layout.ChartArea;
        var total = layout.TotalBounds;
        if (chartArea.Width <= 0 || total.Width <= 0 || total.Height <= 0) return null;

        switch (hit.Zone)
        {
            case AxisHitZone.RightYAxis:
            {
                double rightWidth = Math.Max(0.0, total.Right - chartArea.Right);
                if (rightWidth <= 0.0) return null;

                if (hit.PanelIndex == ChartLayoutExtensions.MainChartPanelIndex)
                {
                    return chartArea.Height > 0 ? new Rect(chartArea.Right, chartArea.Top, rightWidth, chartArea.Height) : null;
                }

                if (layout.PanelAreas != null && hit.PanelIndex >= 0 && hit.PanelIndex < layout.PanelAreas.Count)
                {
                    var pa = layout.PanelAreas[hit.PanelIndex];
                    return pa.Height > 0 ? new Rect(chartArea.Right, pa.Top, rightWidth, pa.Height) : null;
                }
                return null;
            }

            case AxisHitZone.LeftYAxis:
            {
                if (chartArea.Height <= 0) return null;
                double leftWidth = Math.Max(0.0, chartArea.Left - total.Left);
                return leftWidth > 0.0 ? new Rect(total.Left, chartArea.Top, leftWidth, chartArea.Height) : null;
            }

            case AxisHitZone.BottomXAxis:
            {
                double axisBottomY = ResolveAxisBottomY(layout);
                double bottomHeight = Math.Max(0.0, total.Bottom - axisBottomY);
                return bottomHeight > 0.0 ? new Rect(chartArea.Left, axisBottomY, chartArea.Width, bottomHeight) : null;
            }

            case AxisHitZone.TopXAxis:
            {
                double topHeight = Math.Max(0.0, chartArea.Top - total.Top);
                return topHeight > 0.0 ? new Rect(chartArea.Left, total.Top, chartArea.Width, topHeight) : null;
            }

            default:
                return null;
        }
    }

    private static bool HasPositivePanelArea(ChartLayoutContext layout)
    {
        if (layout.PanelAreas == null) return false;
        for (int i = 0; i < layout.PanelAreas.Count; i++)
        {
            if (layout.PanelAreas[i].Height > 0) return true;
        }
        return false;
    }

    private static double ResolveAxisBottomY(ChartLayoutContext layout)
    {
        double axisBottomY = layout.ChartArea.Bottom;
        if (layout.VolumeArea.Height > 0)
        {
            axisBottomY = Math.Max(axisBottomY, layout.VolumeArea.Bottom);
        }

        if (layout.PanelAreas != null)
        {
            for (int i = 0; i < layout.PanelAreas.Count; i++)
            {
                axisBottomY = Math.Max(axisBottomY, layout.PanelAreas[i].Bottom);
            }
        }

        return axisBottomY;
    }
}

using System;
using System.Buffers;
using System.Collections.Generic;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.Views.Chart.Renderers;

/// <summary>
/// Renders axis projection labels on the right side of the Y-axis.
/// Collects <see cref="AxisLabelRequest"/> entries and draws them
/// with automatic anti-overlap collision avoidance.
/// </summary>
public sealed class AxisLabelRenderer : IDisposable
{
    private readonly SKPaint _textPaint;
    private readonly SKPaint _backgroundPaint;
    private readonly SKPaint _borderPaint;
    private readonly SKPaint _arrowPaint;
    private readonly SKFont _labelFont;
    private readonly SKPath _arrowPath = new();

    /// <summary>Largest label count whose two Y buffers of <see cref="ResolveOverlaps"/> are placed on the stack (4 bytes each per label); larger counts rent from <see cref="ArrayPool{T}"/>.</summary>
    private const int MaxStackLabelCount = 64;

    // Reusable lists and sets to avoid per-frame allocation (one per edge)
    private readonly List<ResolvedLabel> _resolvedLabels = new();
    private readonly List<ResolvedLabel> _leftLabels = new();
    private readonly List<ResolvedLabel> _bottomLabels = new();
    private readonly List<ResolvedLabel> _topLabels = new();
    private readonly HashSet<int> _seenYCoordinates = new();
    private readonly HashSet<int> _seenLeftYCoordinates = new();
    private readonly HashSet<int> _seenBottomXCoordinates = new();
    private readonly HashSet<int> _seenTopXCoordinates = new();

    public AxisLabelRenderer()
    {
        _textPaint = new SKPaint
        {
            IsAntialias = true
        };

        _backgroundPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _borderPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            IsAntialias = true
        };

        _arrowPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _labelFont = new SKFont(SKTypeface.Default, ChartTheme.AxisLabelFontSize);
    }

    /// <summary>
    /// Resolves positions and renders the given axis label requests.
    /// </summary>
    public void Render(
        SKCanvas canvas,
        ChartLayoutContext layout,
        ChartDataSnapshot snapshot,
        IChartRenderConfig config,
        IReadOnlyList<AxisLabelRequest> labels)
    {
        ResolveLabels(layout, snapshot, config, labels);
        if (_resolvedLabels.Count == 0 && _leftLabels.Count == 0 && _bottomLabels.Count == 0 && _topLabels.Count == 0) return;

        Draw(canvas, layout);
    }

    /// <summary>
    /// Phase 1 & 2 & 3: Resolve screen positions and handle overlaps across all 4 axis edges.
    /// </summary>
    public void ResolveLabels(
        ChartLayoutContext layout,
        ChartDataSnapshot snapshot,
        IChartRenderConfig config,
        IReadOnlyList<AxisLabelRequest> labels,
        IReadOnlyDictionary<int, (decimal Min, decimal Max)>? panelRanges = null)
    {
        _resolvedLabels.Clear();
        _leftLabels.Clear();
        _bottomLabels.Clear();
        _topLabels.Clear();
        _seenYCoordinates.Clear();
        _seenLeftYCoordinates.Clear();
        _seenBottomXCoordinates.Clear();
        _seenTopXCoordinates.Clear();
        if (labels.Count == 0) return;

        var transform = config.Transform;

        for (int i = 0; i < labels.Count; i++)
        {
            var req = labels[i];

            if (req.Edge == AxisEdge.Bottom || req.Edge == AxisEdge.Top)
            {
                float x;
                if (req.Edge == AxisEdge.Top && config.TopXAxisScale is { IsVisible: true } topSpec)
                {
                    x = AxisScaleMath.ValueToScreenX(req.Value, layout.ChartArea, topSpec);
                }
                else
                {
                    if (transform == null) continue;
                    if (config.ChartType == Core.Models.ChartType.ReverseWatch)
                    {
                        x = (float)transform.NumericToScreen((double)req.Value, 0).X + (float)layout.ChartArea.Left;
                    }
                    else if (Core.Models.ChartTypeExtensions.IsIndexBased(config.ChartType))
                    {
                        x = (float)transform.ChartToScreen(GenericCoordinateTransform.SafeIndexPoint((double)req.Value, 0m)).X + (float)layout.ChartArea.Left;
                    }
                    else
                    {
                        long ticks = (long)Math.Clamp(req.Value, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
                        x = (float)transform.ChartToScreen(new ChartPoint(new DateTime(ticks), 0)).X + (float)layout.ChartArea.Left;
                    }
                }

                if (!float.IsFinite(x)) continue;

                var seenX = req.Edge == AxisEdge.Top ? _seenTopXCoordinates : _seenBottomXCoordinates;
                int rx = (int)Math.Round(x);
                if (seenX.Contains(rx)) continue;
                seenX.Add(rx);
                seenX.Add(rx - 1);
                seenX.Add(rx + 1);

                float horizTextWidth = _textPaint.MeasureText(req.Label);
                if (x < (float)layout.ChartArea.Left - horizTextWidth || x > (float)layout.ChartArea.Right + horizTextWidth)
                    continue;

                float boxWidth = horizTextWidth + ChartTheme.AxisLabelPadding * 2f;
                float boxLeftX = MathF.Floor(x - boxWidth / 2f);
                var targetHorizList = req.Edge == AxisEdge.Top ? _topLabels : _bottomLabels;
                targetHorizList.Add(new ResolvedLabel(
                    boxLeftX,
                    x,
                    req.Label,
                    req.Color,
                    req.Style,
                    horizTextWidth));
                continue;
            }

            float y;
            if (req.PanelIndex < 0)
            {
                if (req.Edge == AxisEdge.Left && config.LeftYAxisScale is { IsVisible: true } leftSpec)
                {
                    y = AxisScaleMath.ValueToScreenY(req.Value, layout.ChartArea, leftSpec);
                }
                else
                {
                    if (transform == null || snapshot.PriceRange <= 0) continue;
                    y = (float)transform.ChartToScreen(new ChartPoint(DateTime.MinValue, req.Value)).Y + (float)layout.ChartArea.Top;
                }
            }
            else
            {
                // Sub-window Panel
                if (panelRanges == null || !panelRanges.TryGetValue(req.PanelIndex, out var range)) continue;
                if (req.PanelIndex >= layout.PanelAreas.Count) continue;

                var area = layout.PanelAreas[req.PanelIndex];
                decimal rangeVal = range.Max - range.Min;
                if (rangeVal <= 0) rangeVal = 1m;

                var panelScaleType = AxisScaleMath.ResolveSubPanelScaleType(
                    transform?.PriceScale ?? snapshot.PriceScale,
                    config.InvertOscillator);
                var panelSpec = new AxisScaleSpec(range.Min, range.Min + rangeVal, panelScaleType);
                y = AxisScaleMath.ValueToScreenY(req.Value, area, panelSpec);
            }

            // FINITENESS GUARD: Skip if screen projection is invalid (prevents Sort() crash)
            if (!float.IsFinite(y)) continue;

            // Step 3: Deduplicate identical visual positions (occlusion handling) per edge
            var seenY = req.Edge == AxisEdge.Left ? _seenLeftYCoordinates : _seenYCoordinates;
            int ry = (int)Math.Round(y);
            if (seenY.Contains(ry)) continue;
            seenY.Add(ry);
            // Neighbor suppression to prevent tight clustering
            seenY.Add(ry - 1);
            seenY.Add(ry + 1);

            // Bounds check for clipping
            if (req.PanelIndex < 0)
            {
                if (y < (float)layout.ChartArea.Top - ChartTheme.AxisLabelHeight ||
                    y > (float)layout.ChartArea.Bottom + ChartTheme.AxisLabelHeight)
                    continue;
            }
            else
            {
                var area = layout.PanelAreas[req.PanelIndex];
                if (y < (float)area.Top - 2 || y > (float)area.Bottom + 2)
                    continue;
            }

            float priceY = y;
            float boxTopY = MathF.Floor(priceY - ChartTheme.AxisLabelHeight / 2f);

            float textWidth = _textPaint.MeasureText(req.Label);
            var targetList = req.Edge == AxisEdge.Left ? _leftLabels : _resolvedLabels;
            targetList.Add(new ResolvedLabel(
                boxTopY, // Resolved Box Top
                priceY,  // TRUE Price Anchor (for Arrow Tip)
                req.Label,
                req.Color,
                req.Style,
                textWidth
            ));
        }

        float topLimit = (float)layout.ChartArea.Top;
        float lastBottom = (layout.PanelAreas.Count > 0)
            ? (float)layout.PanelAreas[layout.PanelAreas.Count - 1].Bottom
            : (float)layout.ChartArea.Bottom;

        // Tight clamping to ensure the entire label box (Height) stays within chart area boundaries
        float minTop = topLimit + 1f;
        float maxBottom = lastBottom - ChartTheme.AxisLabelHeight - 1f;

        if (_resolvedLabels.Count > 0)
        {
            _resolvedLabels.Sort();
            ResolveOverlaps(_resolvedLabels, minTop, maxBottom);
        }

        if (_leftLabels.Count > 0)
        {
            _leftLabels.Sort();
            ResolveOverlaps(_leftLabels, minTop, maxBottom);
        }

        if (_bottomLabels.Count > 0)
        {
            _bottomLabels.Sort();
            ResolveHorizontalOverlaps(_bottomLabels, (float)layout.ChartArea.Left, (float)layout.ChartArea.Right);
        }

        if (_topLabels.Count > 0)
        {
            _topLabels.Sort();
            ResolveHorizontalOverlaps(_topLabels, (float)layout.ChartArea.Left, (float)layout.ChartArea.Right);
        }
    }

    /// <summary>
    /// Phase 4: Draw current resolved Right-Y axis labels.
    /// </summary>
    public void Draw(SKCanvas canvas, float axisX)
    {
        for (int i = 0; i < _resolvedLabels.Count; i++)
        {
            DrawAxisLabel(canvas, axisX, _resolvedLabels[i]);
        }
    }

    /// <summary>
    /// Phase 4: Draw all resolved labels across Right-Y, Left-Y, Bottom-X, and Top-X edges.
    /// </summary>
    public void Draw(SKCanvas canvas, ChartLayoutContext layout)
    {
        Draw(canvas, (float)layout.ChartArea.Right);

        float leftX = (float)layout.ChartArea.Left;
        for (int i = 0; i < _leftLabels.Count; i++)
        {
            DrawAxisLabelForEdge(canvas, leftX, _leftLabels[i], AxisEdge.Left, layout);
        }

        float bottomY = (float)layout.ChartArea.Bottom;
        if (layout.VolumeArea.Height > 0) bottomY = MathF.Max(bottomY, (float)layout.VolumeArea.Bottom);
        for (int i = 0; i < layout.PanelAreas.Count; i++)
        {
            bottomY = MathF.Max(bottomY, (float)layout.PanelAreas[i].Bottom);
        }
        for (int i = 0; i < _bottomLabels.Count; i++)
        {
            DrawAxisLabelForEdge(canvas, bottomY, _bottomLabels[i], AxisEdge.Bottom, layout);
        }

        float topY = (float)layout.ChartArea.Top;
        for (int i = 0; i < _topLabels.Count; i++)
        {
            DrawAxisLabelForEdge(canvas, topY, _topLabels[i], AxisEdge.Top, layout);
        }
    }

    /// <summary>
    /// Gets the ranges currently occupied by resolved labels on the specified edge.
    /// Used for background tick occlusion (Step 3).
    /// </summary>
    public IReadOnlyList<ResolvedLabel> GetResolvedLabels(AxisEdge edge = AxisEdge.Right) => edge switch
    {
        AxisEdge.Left => _leftLabels,
        AxisEdge.Bottom => _bottomLabels,
        AxisEdge.Top => _topLabels,
        _ => _resolvedLabels
    };

    /// <summary>
    /// Gets the Y-ranges currently occupied by resolved Right-Y labels.
    /// </summary>
    public IReadOnlyList<ResolvedLabel> GetResolvedLabels() => _resolvedLabels;

    /// <summary>
    /// Resolves overlapping labels using a bidirectional averaging sweep.
    /// This centers the labels around their ideal price targets while respecting boundaries.
    /// </summary>
    internal static void ResolveOverlaps(List<ResolvedLabel> labels, float topLimit, float bottomLimit)
    {
        if (labels.Count <= 1) return;

        // The two sweep buffers (one float per label each) come from the stack up to MaxStackLabelCount labels, otherwise from
        // ArrayPool (SA_RENDERING_PERFORMANCE: a scratch buffer whose length derives from data). The core writes every element of
        // both buffers before it reads it, so a rented (non-zeroed) array is safe.
        int labelCount = labels.Count;
        if (labelCount <= MaxStackLabelCount)
        {
            Span<float> stackBuffer = stackalloc float[labelCount * 2];
            ResolveOverlapsCore(labels, topLimit, bottomLimit, stackBuffer[..labelCount], stackBuffer[labelCount..]);
            return;
        }

        float[] rented = ArrayPool<float>.Shared.Rent(labelCount * 2);
        try
        {
            ResolveOverlapsCore(labels, topLimit, bottomLimit, rented.AsSpan(0, labelCount), rented.AsSpan(labelCount, labelCount));
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rented);
        }
    }

    private static void ResolveOverlapsCore(List<ResolvedLabel> labels, float topLimit, float bottomLimit, Span<float> downY, Span<float> upY)
    {
        float spacing = 2f;
        float totalHeight = ChartTheme.AxisLabelHeight + spacing;

        // 1. Top-Down Sweep (Greedy Downward)
        downY[0] = Math.Max(topLimit, labels[0].Y);
        for (int i = 1; i < labels.Count; i++)
        {
            downY[i] = Math.Max(downY[i - 1] + totalHeight, labels[i].Y);
        }

        // 2. Bottom-Up Sweep (Greedy Upward)
        int last = labels.Count - 1;
        upY[last] = Math.Min(bottomLimit, labels[last].Y);
        for (int i = last - 1; i >= 0; i--)
        {
            upY[i] = Math.Min(upY[i + 1] - totalHeight, labels[i].Y);
        }

        // 3. Average and Clamp
        // The average of down-sweep and up-sweep naturally produces a centered result.
        for (int i = 0; i < labels.Count; i++)
        {
            float avgY = (downY[i] + upY[i]) / 2f;
            labels[i] = labels[i] with { Y = avgY };
        }

        // 4. Final safety pass (ensure no overlap remains due to averaging logic near boundaries)
        for (int i = 1; i < labels.Count; i++)
        {
            if (labels[i].Y < labels[i - 1].Y + totalHeight)
            {
                labels[i] = labels[i] with { Y = labels[i - 1].Y + totalHeight };
            }
        }

        // 5. Final boundary clamp
        if (labels[last].Y > bottomLimit)
        {
            float shift = labels[last].Y - bottomLimit;
            for (int i = 0; i < labels.Count; i++)
            {
                labels[i] = labels[i] with { Y = labels[i].Y - shift };
            }
        }
    }

    /// <summary>
    /// Resolves overlapping horizontal axis labels (Top/Bottom X-axis) using a bidirectional averaging sweep.
    /// </summary>
    internal static void ResolveHorizontalOverlaps(List<ResolvedLabel> labels, float leftLimit, float rightLimit)
    {
        if (labels.Count <= 1) return;

        int labelCount = labels.Count;
        if (labelCount <= MaxStackLabelCount)
        {
            Span<float> stackBuffer = stackalloc float[labelCount * 2];
            ResolveHorizontalOverlapsCore(labels, leftLimit, rightLimit, stackBuffer[..labelCount], stackBuffer[labelCount..]);
            return;
        }

        float[] rented = ArrayPool<float>.Shared.Rent(labelCount * 2);
        try
        {
            ResolveHorizontalOverlapsCore(labels, leftLimit, rightLimit, rented.AsSpan(0, labelCount), rented.AsSpan(labelCount, labelCount));
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rented);
        }
    }

    private static void ResolveHorizontalOverlapsCore(
        List<ResolvedLabel> labels,
        float leftLimit,
        float rightLimit,
        Span<float> leftSweepX,
        Span<float> rightSweepX)
    {
        const float spacing = 2f;
        static float BoxWidth(ResolvedLabel label) => label.TextWidth + ChartTheme.AxisLabelPadding * 2f;

        int last = labels.Count - 1;

        // 1. Left-to-Right Sweep
        leftSweepX[0] = Math.Max(leftLimit, labels[0].Y);
        for (int i = 1; i < labels.Count; i++)
        {
            float prevSpan = BoxWidth(labels[i - 1]) + spacing;
            leftSweepX[i] = Math.Max(leftSweepX[i - 1] + prevSpan, labels[i].Y);
        }

        // 2. Right-to-Left Sweep
        rightSweepX[last] = Math.Min(rightLimit - BoxWidth(labels[last]), labels[last].Y);
        for (int i = last - 1; i >= 0; i--)
        {
            float currSpan = BoxWidth(labels[i]) + spacing;
            rightSweepX[i] = Math.Min(rightSweepX[i + 1] - currSpan, labels[i].Y);
        }

        // 3. Average
        for (int i = 0; i < labels.Count; i++)
        {
            float avgX = (leftSweepX[i] + rightSweepX[i]) / 2f;
            labels[i] = labels[i] with { Y = avgX };
        }

        static void EnforceMinimumSpacing(List<ResolvedLabel> items)
        {
            for (int i = 1; i < items.Count; i++)
            {
                float minX = items[i - 1].Y + BoxWidth(items[i - 1]) + spacing;
                if (items[i].Y < minX)
                {
                    items[i] = items[i] with { Y = minX };
                }
            }
        }

        // 4. Final forward separation pass
        EnforceMinimumSpacing(labels);

        // 5. Final boundary clamp (enforce leftLimit first, then rightLimit, preserving minimum spacing)
        if (labels[0].Y < leftLimit)
        {
            labels[0] = labels[0] with { Y = leftLimit };
            EnforceMinimumSpacing(labels);
        }

        float lastRight = labels[last].Y + BoxWidth(labels[last]);
        if (lastRight > rightLimit)
        {
            float shift = lastRight - rightLimit;
            for (int i = 0; i < labels.Count; i++)
            {
                labels[i] = labels[i] with { Y = Math.Max(leftLimit, labels[i].Y - shift) };
            }
            EnforceMinimumSpacing(labels);
        }
    }

    private void DrawAxisLabel(SKCanvas canvas, float axisX, ResolvedLabel label)
    {
        DrawAxisLabelForEdge(canvas, axisX, label, AxisEdge.Right, layout: null);
    }

    private void DrawAxisLabelForEdge(SKCanvas canvas, float axisCoord, ResolvedLabel label, AxisEdge edge, ChartLayoutContext? layout)
    {
        float labelWidth = label.TextWidth + ChartTheme.AxisLabelPadding * 2;

        // Determine colors based on style
        SKColor bgColor;
        SKColor textColor;

        switch (label.Style)
        {
            case AxisLabelStyle.CurrentPrice:
                bgColor = label.Color;
                textColor = GetContrastTextColor(label.Color);
                break;
            case AxisLabelStyle.TargetPrice:
                bgColor = label.Color.WithAlpha(40);
                textColor = label.Color;
                break;
            default:
                bgColor = label.Color.WithAlpha(200);
                textColor = GetContrastTextColor(label.Color);
                break;
        }

        float labelX;
        float labelY;
        float arrowTipX;
        float arrowTipY;

        _arrowPaint.Color = bgColor;
        _arrowPath.Reset();

        switch (edge)
        {
            case AxisEdge.Left:
                labelX = MathF.Max(0f, axisCoord - ChartTheme.AxisLabelArrowWidth - labelWidth);
                labelY = label.Y;
                arrowTipX = MathF.Floor(axisCoord) + 0.5f;
                arrowTipY = MathF.Floor(label.OriginalY) + 0.5f;
                float leftBoxRight = MathF.Floor(labelX + labelWidth) + 0.5f;
                float leftTopY = MathF.Floor(labelY) + 0.5f;
                _arrowPath.MoveTo(arrowTipX, arrowTipY);
                _arrowPath.LineTo(leftBoxRight, leftTopY);
                _arrowPath.LineTo(leftBoxRight, leftTopY + ChartTheme.AxisLabelHeight);
                _arrowPath.Close();
                break;

            case AxisEdge.Bottom:
                labelX = label.Y; // .Y stores resolved X for horizontal edges
                labelY = axisCoord + ChartTheme.AxisLabelArrowWidth;
                if (layout is { TotalBounds.Height: > 0 } ctxBottom &&
                    labelY + ChartTheme.AxisLabelHeight > (float)ctxBottom.TotalBounds.Bottom)
                {
                    labelY = MathF.Max((float)ctxBottom.ChartArea.Top, (float)ctxBottom.TotalBounds.Bottom - ChartTheme.AxisLabelHeight - 1f);
                }
                arrowTipX = MathF.Floor(label.OriginalY) + 0.5f; // .OriginalY stores anchor X
                arrowTipY = MathF.Floor(axisCoord) + 0.5f;
                float bottomBoxTop = MathF.Floor(labelY) + 0.5f;
                float bottomBoxLeft = MathF.Floor(labelX) + 0.5f;
                _arrowPath.MoveTo(arrowTipX, arrowTipY);
                _arrowPath.LineTo(bottomBoxLeft, bottomBoxTop);
                _arrowPath.LineTo(bottomBoxLeft + labelWidth, bottomBoxTop);
                _arrowPath.Close();
                break;

            case AxisEdge.Top:
                labelX = label.Y; // .Y stores resolved X for horizontal edges
                labelY = MathF.Max(0f, axisCoord - ChartTheme.AxisLabelArrowWidth - ChartTheme.AxisLabelHeight);
                arrowTipX = MathF.Floor(label.OriginalY) + 0.5f; // .OriginalY stores anchor X
                arrowTipY = MathF.Floor(axisCoord) + 0.5f;
                float topBoxBottom = MathF.Floor(labelY + ChartTheme.AxisLabelHeight) + 0.5f;
                float topBoxLeft = MathF.Floor(labelX) + 0.5f;
                _arrowPath.MoveTo(arrowTipX, arrowTipY);
                _arrowPath.LineTo(topBoxLeft, topBoxBottom);
                _arrowPath.LineTo(topBoxLeft + labelWidth, topBoxBottom);
                _arrowPath.Close();
                break;

            default: // AxisEdge.Right
                labelX = axisCoord + ChartTheme.AxisLabelArrowWidth;
                labelY = label.Y;
                arrowTipX = MathF.Floor(axisCoord) + 0.5f;
                arrowTipY = MathF.Floor(label.OriginalY) + 0.5f;
                float snappedLabelX = MathF.Floor(labelX) + 0.5f;
                float snappedLabelTopY = MathF.Floor(labelY) + 0.5f;
                _arrowPath.MoveTo(arrowTipX, arrowTipY);
                _arrowPath.LineTo(snappedLabelX, snappedLabelTopY);
                _arrowPath.LineTo(snappedLabelX, snappedLabelTopY + ChartTheme.AxisLabelHeight);
                _arrowPath.Close();
                break;
        }

        canvas.DrawPath(_arrowPath, _arrowPaint);

        var rect = new SKRect(
            MathF.Floor(labelX) + 0.5f,
            MathF.Floor(labelY) + 0.5f,
            MathF.Floor(labelX + labelWidth) + 0.5f,
            MathF.Floor(labelY + ChartTheme.AxisLabelHeight) + 0.5f);

        _backgroundPaint.Color = bgColor;
        canvas.DrawRoundRect(rect, ChartTheme.AxisLabelCornerRadius, ChartTheme.AxisLabelCornerRadius, _backgroundPaint);

        if (label.Style == AxisLabelStyle.TargetPrice)
        {
            _borderPaint.Color = label.Color;
            canvas.DrawRoundRect(rect, ChartTheme.AxisLabelCornerRadius, ChartTheme.AxisLabelCornerRadius, _borderPaint);
        }

        _textPaint.Color = textColor;
        float textX = labelX + ChartTheme.AxisLabelPadding;
        float textY = labelY + ChartTheme.AxisLabelHeight - ChartTheme.AxisLabelPadding;
        canvas.DrawText(label.Label, textX, textY, _labelFont, _textPaint);
    }

    /// <summary>
    /// Returns white or black text color based on the luminance of the background.
    /// </summary>
    private static SKColor GetContrastTextColor(SKColor background)
    {
        // Relative luminance calculation (simplified)
        float luminance = (0.299f * background.Red + 0.587f * background.Green + 0.114f * background.Blue) / 255f;
        return luminance > 0.5f ? SKColors.Black : SKColors.White;
    }

    public void Dispose()
    {
        _textPaint.Dispose();
        _backgroundPaint.Dispose();
        _borderPaint.Dispose();
        _arrowPaint.Dispose();
        _labelFont.Dispose();
        _arrowPath.Dispose();
    }

    /// <summary>
    /// Internal struct representing a label with its resolved screen position.
    /// </summary>
    public record struct ResolvedLabel(
        float Y,
        float OriginalY,
        string Label,
        SKColor Color,
        AxisLabelStyle Style,
        float TextWidth
    ) : IComparable<ResolvedLabel>
    {
        public int CompareTo(ResolvedLabel other) => Y.CompareTo(other.Y);
    }
}

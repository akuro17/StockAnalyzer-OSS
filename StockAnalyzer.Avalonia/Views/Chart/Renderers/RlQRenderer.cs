using System;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Renderers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.Views.Chart.Renderers;

/// <summary>Reusable paints and cached UI strings; no model work or formatting in either draw path.</summary>
public sealed class RlQRenderer : IDisposable
{
    [ThreadStatic] private static ScopedRenderScratch? t_scratch;
    private readonly SKPaint _paint = new() { IsAntialias = true, StrokeWidth = (float)RlContract.StrokeThickness };
    private readonly SKFont _font = new();
    private readonly object _gate = new();
    private bool _disposed;
    // Before the overlay had its own scratch, its scalar paint settings were visible to the
    // next cached panel/HUD draw. Preserve that order without borrowing their native paint.
    private readonly record struct OverlayScalars(SKColor Color, SKPaintStyle Style, float StrokeWidth, float? TextSize, float? FontSize);
    private OverlayScalars? _pendingOverlayScalars;

    private void RememberOverlayScalars(SKPaint paint, SKFont? textFont = null)
    {
        var previous = _pendingOverlayScalars;
        _pendingOverlayScalars = new OverlayScalars(paint.Color, paint.Style, paint.StrokeWidth,
            textFont == null ? previous?.TextSize : paint.TextSize,
            textFont == null ? previous?.FontSize : textFont.Size);
    }

    private void ApplyPendingOverlayScalars()
    {
        if (_pendingOverlayScalars is not { } pending) return;
        _paint.Color = pending.Color;
        _paint.Style = pending.Style;
        _paint.StrokeWidth = pending.StrokeWidth;
        if (pending.TextSize.HasValue) _paint.TextSize = pending.TextSize.Value;
        if (pending.FontSize.HasValue) _font.Size = pending.FontSize.Value;
        _pendingOverlayScalars = null;
    }

    private RlPresentation? _hudPresentation, _panelPresentation;
    private float _hudSize, _baseSize, _helperSize;
    private CachedText? _hud, _minimum, _maximum, _units, _legend, _hold, _buy, _sell;
    private sealed class CachedText : IDisposable
    {
        public readonly SKTextBlob Blob;
        public readonly float Width;
        public CachedText(string text, SKFont font, SKPaint paint)
        { Blob = SKTextBlob.Create(text, font); Width = paint.MeasureText(text); }
        public void Dispose() => Blob.Dispose();
    }
    /// <summary>Called on presentation/font changes, outside the render path.</summary>
    public void PrepareHud(RlPresentation? p, float size) { lock (_gate) { if (!_disposed) PrepareHudCore(p, size); } }
    private void PrepareHudCore(RlPresentation? p, float size)
    {
        ApplyPendingOverlayScalars();
        if (ReferenceEquals(p, _hudPresentation) && size == _hudSize) return;
        _hud?.Dispose(); _hud = null; _hudPresentation = p; _hudSize = size;
        if (p is null || size <= 0) return;
        _font.Size = size; _paint.TextSize = size; _hud = new(p.HudText, _font, _paint);
    }
    /// <summary>Creates immutable text blobs before Avalonia schedules the drawing operation.</summary>
    public void PreparePanel(RlPresentation? p, float baseSize, float helperSize) { lock (_gate) { if (!_disposed) PreparePanelCore(p, baseSize, helperSize); } }
    private void PreparePanelCore(RlPresentation? p, float baseSize, float helperSize)
    {
        ApplyPendingOverlayScalars();
        if (ReferenceEquals(p, _panelPresentation) && baseSize == _baseSize && helperSize == _helperSize) return;
        ClearPanel(); _panelPresentation = p; _baseSize = baseSize; _helperSize = helperSize;
        if (p is null || baseSize <= 0 || helperSize <= 0) return;
        _font.Size = helperSize; _paint.TextSize = helperSize;
        _minimum = new(p.AxisMinimumText, _font, _paint); _maximum = new(p.AxisMaximumText, _font, _paint);
        _units = new(p.Units, _font, _paint); _legend = new(p.Legend, _font, _paint);
        _font.Size = baseSize; _paint.TextSize = baseSize;
        _hold = new(p.HoldText, _font, _paint); _buy = new(p.BuyText, _font, _paint); _sell = new(p.SellText, _font, _paint);
    }
    private void ClearPanel()
    {
        _minimum?.Dispose(); _maximum?.Dispose(); _units?.Dispose(); _legend?.Dispose(); _hold?.Dispose(); _buy?.Dispose(); _sell?.Dispose();
        _minimum = _maximum = _units = _legend = _hold = _buy = _sell = null;
    }
    public void DrawHud(SKCanvas canvas, Rect area, RlPresentation? p, float fontSize, SKColor foreground)
    { lock (_gate) { if (!_disposed) DrawHudCore(canvas, area, p, fontSize, foreground); } }
    private void DrawHudCore(SKCanvas canvas, Rect area, RlPresentation? p, float fontSize, SKColor foreground)
    {
        ApplyPendingOverlayScalars();
        if (p is null || _hud is null || !ReferenceEquals(p, _hudPresentation) || fontSize != _hudSize) return;
        _paint.Color = foreground;
        float inset = (float)RlContract.HudInset;
        float width = _hud.Width;
        if (width + inset * 2 > area.Width || fontSize + inset * 2 > area.Height) return;
        canvas.Save(); canvas.ClipRect(new SKRect((float)area.Left, (float)area.Top, (float)area.Right, (float)area.Bottom));
        canvas.DrawText(_hud.Blob, (float)area.Right - inset - width, (float)area.Top + inset + fontSize, _paint);
        canvas.Restore();
    }
    public void DrawPanel(SKCanvas canvas, Rect area, RlPresentation p, float baseSize, float helperSize,
        SKColor foreground, SKColor hold, SKColor buy, SKColor sell)
    { lock (_gate) { if (!_disposed) DrawPanelCore(canvas, area, p, baseSize, helperSize, foreground, hold, buy, sell); } }
    private void DrawPanelCore(SKCanvas canvas, Rect area, RlPresentation p, float baseSize, float helperSize,
        SKColor foreground, SKColor hold, SKColor buy, SKColor sell)
    {
        ApplyPendingOverlayScalars();
        if (area.Width <= 0 || area.Height <= 0 || _hold is null || !ReferenceEquals(p, _panelPresentation)
            || baseSize != _baseSize || helperSize != _helperSize) return;
        float margin = (float)RlContract.PanelVerticalMargin;
        _paint.Color = foreground;
        float axisWidth = Math.Max(_minimum!.Width, _maximum!.Width) + margin;
        float left = (float)area.Left + axisWidth, right = (float)area.Right - margin;
        float top = (float)area.Top + margin + baseSize, bottom = (float)area.Bottom - margin - baseSize;
        if (right <= left || bottom <= top) return;
        canvas.Save(); canvas.ClipRect(new SKRect((float)area.Left, (float)area.Top, (float)area.Right, (float)area.Bottom));
        float Y(float q) => (float)(bottom - ((double)q - p.AxisMinimum) / (p.AxisMaximum - p.AxisMinimum) * (bottom - top));
        float zero = Y(0); _paint.Style = SKPaintStyle.Stroke;
        canvas.DrawLine(left, zero, right, zero, _paint); _paint.Style = SKPaintStyle.Fill;
        canvas.DrawText(_maximum.Blob, (float)area.Left, top, _paint);
        canvas.DrawText(_minimum.Blob, (float)area.Left, bottom, _paint);
        canvas.DrawText(_units!.Blob, left, (float)area.Top + margin, _paint);
        float legendWidth = _legend!.Width;
        if (legendWidth < right - left) canvas.DrawText(_legend.Blob, right - legendWidth, (float)area.Top + margin, _paint);
        float slot = (right - left) / RlContract.ActionCount;
        DrawBar(canvas, left, slot, zero, Y(p.Hold), hold, _hold, bottom + baseSize, foreground, p.SelectedAction == RlAction.Hold);
        DrawBar(canvas, left + slot, slot, zero, Y(p.Buy), buy, _buy!, bottom + baseSize, foreground, p.SelectedAction == RlAction.Buy);
        DrawBar(canvas, left + slot * 2, slot, zero, Y(p.Sell), sell, _sell!, bottom + baseSize, foreground, p.SelectedAction == RlAction.Sell);
        canvas.Restore();
    }
    public void DrawOverlay(SKCanvas canvas, Rect area, RlPresentation? p, ICoordinateTransform transform, ThemeColors theme)
    { lock (_gate) { if (!_disposed) DrawOverlayCore(canvas, area, p, transform, theme); } }
    private void DrawOverlayCore(SKCanvas canvas, Rect area, RlPresentation? p, ICoordinateTransform transform, ThemeColors theme)
    {
        if (p is null || !p.AnchorDate.HasValue || area.Width <= 0 || area.Height <= 0) return;
        using var scratchLease = ScopedRenderScratch.Rent(canvas, ref t_scratch);
        var scratch = scratchLease.Value;

        double anchorX;
        try { anchorX = transform.GetXFromTime(p.AnchorDate.Value) + area.Left; }
        catch { return; }
        if (!double.IsFinite(anchorX) || anchorX < area.Left - 100 || anchorX > area.Right + 100) return;

        var paint = scratch.Paint(ScopedRenderScratch.PaintRole.Fill);
        paint.IsAntialias = true;
        var font = scratch.Font;

        canvas.Save();
        canvas.ClipRect(new SKRect((float)area.Left, (float)area.Top, (float)area.Right, (float)area.Bottom));

        float x = (float)anchorX;

        // 1. Draw Entry Price horizontal guide line if active
        if (p.EntryPrice.HasValue && p.PositionQuantity > 0)
        {
            float entryY = (float)transform.GetYFromPrice(p.EntryPrice.Value) + (float)area.Top;
            if (entryY >= area.Top && entryY <= area.Bottom)
            {
                var dash = scratch.Dash(4f);
                paint.Color = new SKColor(33, 150, 243, 160);
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = 1.5f;
                paint.PathEffect = dash;
                RememberOverlayScalars(paint);
                canvas.DrawLine((float)area.Left, entryY, (float)area.Right, entryY, paint);
                paint.PathEffect = null;
                paint.Style = SKPaintStyle.Fill;
                font.Size = 10f;
                paint.TextSize = 10f;
                RememberOverlayScalars(paint, font);
                canvas.DrawText($"Entry {p.EntryPrice.Value:F2}", (float)area.Left + 8, entryY - 4, font, paint);
            }
        }

        // 2. Draw Stop Price horizontal guide line if active
        if (p.StopPrice.HasValue)
        {
            float stopY = (float)transform.GetYFromPrice(p.StopPrice.Value) + (float)area.Top;
            if (stopY >= area.Top && stopY <= area.Bottom)
            {
                var dash = scratch.Dash(3f);
                paint.Color = new SKColor(239, 83, 80, 180);
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = 1.5f;
                paint.PathEffect = dash;
                RememberOverlayScalars(paint);
                canvas.DrawLine((float)area.Left, stopY, (float)area.Right, stopY, paint);
                paint.PathEffect = null;
                paint.Style = SKPaintStyle.Fill;
                font.Size = 10f;
                paint.TextSize = 10f;
                RememberOverlayScalars(paint, font);
                canvas.DrawText($"Stop {p.StopPrice.Value:F2}", (float)area.Left + 8, stopY - 4, font, paint);
            }
        }

        // 3. Draw Anchor Marker & Action Badge at decision candle
        float targetY = p.CurrentPrice.HasValue
            ? (float)transform.GetYFromPrice(p.CurrentPrice.Value) + (float)area.Top
            : (float)(area.Top + area.Height * 0.5);

        // Vertical anchor line
        {
            var anchorDash = scratch.Dash(2f);
            paint.Color = new SKColor(255, 255, 255, 60);
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = 1f;
            paint.PathEffect = anchorDash;
            RememberOverlayScalars(paint);
            canvas.DrawLine(x, (float)area.Top, x, (float)area.Bottom, paint);
            paint.PathEffect = null;
        }

        // Action badge
        SKColor actionColor = p.SelectedAction switch
        {
            RlAction.Buy => new SKColor(38, 166, 154),
            RlAction.Sell => new SKColor(239, 83, 80),
            _ => new SKColor(255, 179, 0)
        };

        float badgeWidth = 46f;
        float badgeHeight = 20f;
        float badgeY = p.SelectedAction == RlAction.Buy ? targetY + 14f : targetY - 14f - badgeHeight;
        if (badgeY < area.Top + 4) badgeY = targetY + 14f;
        if (badgeY + badgeHeight > area.Bottom - 4) badgeY = targetY - 14f - badgeHeight;

        using var badgeRect = new SKRoundRect(new SKRect(x - badgeWidth / 2, badgeY, x + badgeWidth / 2, badgeY + badgeHeight), 4f, 4f);
        paint.Style = SKPaintStyle.Fill;
        paint.Color = actionColor;
        RememberOverlayScalars(paint);
        canvas.DrawRoundRect(badgeRect, paint);

        paint.Style = SKPaintStyle.Stroke;
        paint.Color = SKColors.White;
        paint.StrokeWidth = 1f;
        RememberOverlayScalars(paint);
        canvas.DrawRoundRect(badgeRect, paint);

        paint.Style = SKPaintStyle.Fill;
        paint.Color = SKColors.White;
        font.Size = 11f;
        paint.TextSize = 11f;
        RememberOverlayScalars(paint, font);
        string label = !string.IsNullOrEmpty(p.ActionLabel) ? p.ActionLabel : p.SelectedAction.ToString();
        float textWidth = paint.MeasureText(label);
        canvas.DrawText(label, x - textWidth / 2, badgeY + 14f, font, paint);

        canvas.Restore();
    }
    private void DrawBar(SKCanvas canvas, float x, float slot, float zero, float qY, SKColor color, CachedText label, float labelY, SKColor foreground, bool selected)
    {
        float inset = (float)RlContract.PanelVerticalMargin;
        _paint.Color = color;
        if (slot > inset * 2)
        {
            var bar = new SKRect(x + inset, Math.Min(zero, qY), x + slot - inset, Math.Max(zero, qY));
            canvas.DrawRect(bar, _paint);
            if (selected) { _paint.Color = foreground; _paint.Style = SKPaintStyle.Stroke; _paint.StrokeWidth = (float)RlContract.StrokeThickness; canvas.DrawRect(bar, _paint); _paint.Style = SKPaintStyle.Fill; }
        }
        _paint.Color = foreground; float width = label.Width;
        if (width < slot) canvas.DrawText(label.Blob, x + (slot - width) / 2, labelY, _paint);
    }
    public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; _hud?.Dispose(); ClearPanel(); _paint.Dispose(); _font.Dispose(); } }
}

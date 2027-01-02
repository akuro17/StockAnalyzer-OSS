using System;
using System.Collections.Generic;
using SkiaSharp;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Zero-per-frame-allocation SkiaSharp renderer for read-only pending AI drawing overlays.
/// Reuses instance-scoped <see cref="SKPaint"/>, <see cref="SKPath"/> (via <see cref="SKPath.Rewind"/>),
/// cached <see cref="SKTypeface"/> instances, static <see cref="VectorPathLimits.DashIntervals"/>
/// <see cref="SKPathEffect"/>, and geometrically grown projection scratch buffers.
/// Never calls <c>DrawingDeclarationRenderer.Draw</c> or <c>AiVectorPathRenderer.Render</c> per frame.
/// </summary>
public sealed class AiDrawingOverlayRenderer : IDisposable
{
    public const float AiOverlayAlphaMultiplier = 0.78f;
    public const byte AiOverlayMinAlpha = 32;
    private const float DefaultStrokeWidthPx = 1.5f;
    private const float PointMarkerRadiusPx = 3.5f;
    private const float TextCardCornerRadiusPx = 4f;
    private const float TextCardPaddingPx = 6f;
    private const float TextCardBgAlpha = 220f;
    private const float MinTextSizePx = 8f;
    private const float BaselineCenterFactor = 0.35f;
    private const byte RectangleFillBaseAlpha = 48;
    private const int MaxCachedTypefaces = 32;
    private const int InitialScratchCapacity = 64;
    private const float NormalizedEpsilon = 1e-6f;
    private const double MinFillOpacity = 0.0;
    private const double MaxFillOpacity = 1.0;

    // Shared immutable path effects (never disposed by instance Dispose).
    private static readonly SKPathEffect s_dashEffect = SKPathEffect.CreateDash(VectorPathLimits.DashIntervals, 0f);
    private static readonly SKPathEffect s_dotEffect = SKPathEffect.CreateDash(VectorPathLimits.DotIntervals, 0f);
    private static readonly SKColor s_defaultStrokeColor = SKColor.Parse(ChartSettingsConstants.DefaultDrawingColor);

    private readonly SKPaint _strokePaint;
    private readonly SKPaint _fillPaint;
    private readonly SKPaint _textPaint;
    private readonly SKPaint _cardBgPaint;
    private readonly SKPaint _cardBorderPaint;
    private readonly SKPath _path;
    private readonly Dictionary<(string Family, bool Bold, bool Italic), SKTypeface> _typefaceCache = new();
    private SKPoint[] _projectedBuffer = new SKPoint[InitialScratchCapacity];
    private bool _disposed;

    public AiDrawingOverlayRenderer()
    {
        _strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            StrokeWidth = DefaultStrokeWidthPx,
        };
        _fillPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };
        _textPaint = new SKPaint
        {
            IsAntialias = true,
            Color = SKColors.Black,
        };
        _cardBgPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
            Color = SKColors.White.WithAlpha(ApplyAiAlpha((byte)TextCardBgAlpha)),
        };
        _cardBorderPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeWidth = 1f,
        };
        _path = new SKPath();
        NativeResourceCreateCount = 1;
    }

    /// <summary>Counts initial native paint/path pool creation (remains constant across steady frames).</summary>
    internal int NativeResourceCreateCount { get; private set; }

    /// <summary>Counts how many times <see cref="RenderPanel"/> rendered at least one object.</summary>
    internal long RenderedFrameCount { get; private set; }

    /// <summary>Applies the mandatory 0.78x alpha attenuation clamped to [32, 255].</summary>
    public static byte ApplyAiAlpha(byte baseAlpha)
        => (byte)Math.Clamp((int)Math.Round(baseAlpha * AiOverlayAlphaMultiplier), AiOverlayMinAlpha, 255);

    /// <summary>Applies the mandatory 0.78x alpha attenuation to an <see cref="SKColor"/>.</summary>
    public static SKColor ApplyAiAlpha(SKColor color)
        => color.WithAlpha(ApplyAiAlpha(color.Alpha));

    /// <summary>
    /// Renders pending AI-owned drawings targeting <paramref name="panelKey"/> into the already
    /// clipped and translated panel canvas. Performs zero per-frame native paint/path allocations.
    /// </summary>
    public void RenderPanel(
        SKCanvas canvas,
        AiOverlaySceneSnapshot? snapshot,
        PanelKey panelKey,
        ICoordinateTransform dataTransform,
        ICoordinateTransform screenSpaceTransform,
        float panelWidth,
        float panelHeight,
        SKColor fallbackStrokeColor = default)
    {
        if (_disposed || snapshot is null || snapshot.PendingRecords.Count == 0 || panelWidth <= 0f || panelHeight <= 0f)
        {
            return;
        }

        SKColor baseColor = fallbackStrokeColor == default ? s_defaultStrokeColor : fallbackStrokeColor;
        IReadOnlyList<AiDrawingRecord> records = snapshot.PendingRecords;
        bool drewAny = false;

        for (int i = 0; i < records.Count; i++)
        {
            AiDrawingRecord record = records[i];
            if (record.Owner != DrawingOwnerKind.Ai || record.AdoptionStatus != AiDrawingAdoptionStatus.Pending)
            {
                continue;
            }

            if (!record.Panel.Equals(panelKey))
            {
                continue;
            }

            DrawingDeclaration? declaration = record.Declaration;
            if (declaration?.Path is { } vectorPath)
            {
                DrawVectorPath(canvas, vectorPath, dataTransform, screenSpaceTransform);
                drewAny = true;
                continue;
            }

            if (declaration?.TextStyle is { } textStyle && declaration.Text is { } text && declaration.Controls.Count > 0)
            {
                DrawTextCard(canvas, declaration.Controls[0], text, textStyle, baseColor, dataTransform, screenSpaceTransform);
                drewAny = true;
                continue;
            }

            IReadOnlyList<DrawingStoredPoint> points = declaration is { Controls.Count: > 0 }
                ? declaration.Controls
                : record.Points;

            if (points.Count == 0)
            {
                continue;
            }

            DrawPointsGeometry(canvas, record.TypeName, points, baseColor, dataTransform, screenSpaceTransform, panelWidth, panelHeight);
            drewAny = true;
        }

        if (drewAny)
        {
            RenderedFrameCount++;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _strokePaint.Dispose();
        _fillPaint.Dispose();
        _textPaint.Dispose();
        _cardBgPaint.Dispose();
        _cardBorderPaint.Dispose();
        _path.Dispose();

        foreach (var pair in _typefaceCache)
        {
            if (!ReferenceEquals(pair.Value, SKTypeface.Default))
            {
                pair.Value.Dispose();
            }
        }

        _typefaceCache.Clear();
    }

    private void DrawVectorPath(
        SKCanvas canvas,
        VectorPathDocument doc,
        ICoordinateTransform dataTransform,
        ICoordinateTransform screenSpaceTransform)
    {
        IReadOnlyList<VectorPathCommand> commands = doc.Commands;
        if (commands.Count == 0)
        {
            return;
        }

        _path.Rewind();
        _path.FillType = doc.Style.FillRule == VectorPathFillRule.EvenOdd
            ? SKPathFillType.EvenOdd
            : SKPathFillType.Winding;

        bool isViewport = doc.Domain == VectorPathCoordinateDomain.NormalizedViewport;
        VectorPathTransform tx = doc.Transform;

        for (int i = 0; i < commands.Count; i++)
        {
            VectorPathCommand cmd = commands[i];
            switch (cmd.Kind)
            {
                case VectorPathCommandKind.MoveTo when cmd.Point is not null:
                {
                    SKPoint p = ProjectVectorPoint(cmd.Point, isViewport, tx, dataTransform, screenSpaceTransform);
                    _path.MoveTo(p);
                    break;
                }
                case VectorPathCommandKind.LineTo when cmd.Point is not null:
                {
                    SKPoint p = ProjectVectorPoint(cmd.Point, isViewport, tx, dataTransform, screenSpaceTransform);
                    _path.LineTo(p);
                    break;
                }
                case VectorPathCommandKind.QuadTo when cmd.Control1 is not null && cmd.Point is not null:
                {
                    SKPoint c1 = ProjectVectorPoint(cmd.Control1, isViewport, tx, dataTransform, screenSpaceTransform);
                    SKPoint p = ProjectVectorPoint(cmd.Point, isViewport, tx, dataTransform, screenSpaceTransform);
                    _path.QuadTo(c1, p);
                    break;
                }
                case VectorPathCommandKind.CubicTo when cmd.Control1 is not null && cmd.Control2 is not null && cmd.Point is not null:
                {
                    SKPoint c1 = ProjectVectorPoint(cmd.Control1, isViewport, tx, dataTransform, screenSpaceTransform);
                    SKPoint c2 = ProjectVectorPoint(cmd.Control2, isViewport, tx, dataTransform, screenSpaceTransform);
                    SKPoint p = ProjectVectorPoint(cmd.Point, isViewport, tx, dataTransform, screenSpaceTransform);
                    _path.CubicTo(c1, c2, p);
                    break;
                }
                case VectorPathCommandKind.ArcTo when cmd.Point is not null:
                {
                    SKPoint p = ProjectVectorPoint(cmd.Point, isViewport, tx, dataTransform, screenSpaceTransform);
                    float rx = (float)Math.Max(0.0, cmd.Rx * (isViewport ? screenSpaceTransform.CanvasWidth : 1.0));
                    float ry = (float)Math.Max(0.0, cmd.Ry * (isViewport ? screenSpaceTransform.CanvasHeight : 1.0));
                    SKPathArcSize arcSize = cmd.LargeArc ? SKPathArcSize.Large : SKPathArcSize.Small;
                    SKPathDirection sweep = cmd.SweepClockwise ? SKPathDirection.Clockwise : SKPathDirection.CounterClockwise;
                    _path.ArcTo(rx, ry, (float)cmd.XAxisRotationDeg, arcSize, sweep, p.X, p.Y);
                    break;
                }
                case VectorPathCommandKind.Close:
                    _path.Close();
                    break;
            }
        }

        if (doc.Style.IsFilled)
        {
            SKColor fillColor = new SKColor(doc.Style.FillArgb);
            double clampedOpacity = Math.Clamp(doc.Style.FillOpacity, MinFillOpacity, MaxFillOpacity);
            byte scaledFillAlpha = (byte)Math.Clamp((int)Math.Round(fillColor.Alpha * clampedOpacity), 0, 255);
            _fillPaint.Color = fillColor.WithAlpha(ApplyAiAlpha(scaledFillAlpha));
            canvas.DrawPath(_path, _fillPaint);
        }

        SKColor strokeColor = new SKColor(doc.Style.StrokeArgb);
        double strokeOpacity = Math.Clamp(doc.Style.StrokeOpacity, MinFillOpacity, MaxFillOpacity);
        byte scaledStrokeAlpha = (byte)Math.Clamp((int)Math.Round(strokeColor.Alpha * strokeOpacity), 0, 255);
        _strokePaint.Color = strokeColor.WithAlpha(ApplyAiAlpha(scaledStrokeAlpha));
        _strokePaint.StrokeWidth = (float)Math.Clamp(doc.Style.StrokeWidthPx, VectorPathLimits.MinStrokeWidthPx, VectorPathLimits.MaxStrokeWidthPx);
        _strokePaint.StrokeCap = doc.Style.LineCap switch
        {
            VectorPathLineCap.Round => SKStrokeCap.Round,
            VectorPathLineCap.Square => SKStrokeCap.Square,
            _ => SKStrokeCap.Butt,
        };
        _strokePaint.StrokeJoin = doc.Style.LineJoin switch
        {
            VectorPathLineJoin.Round => SKStrokeJoin.Round,
            VectorPathLineJoin.Bevel => SKStrokeJoin.Bevel,
            _ => SKStrokeJoin.Miter,
        };
        _strokePaint.StrokeMiter = doc.Style.MiterLimit;
        _strokePaint.PathEffect = doc.Style.StrokeDash switch
        {
            VectorPathStrokeDash.Dot => s_dotEffect,
            VectorPathStrokeDash.Solid => null,
            _ => s_dashEffect,
        };
        canvas.DrawPath(_path, _strokePaint);
    }

    private void DrawTextCard(
        SKCanvas canvas,
        DrawingStoredPoint anchorPoint,
        string text,
        TextStyleContract style,
        SKColor borderColor,
        ICoordinateTransform dataTransform,
        ICoordinateTransform screenSpaceTransform)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        SKPoint anchor = ProjectStoredPoint(anchorPoint, dataTransform, screenSpaceTransform);
        if (!IsFinite(anchor))
        {
            return;
        }

        SKTypeface typeface = ResolveCachedTypeface(style.FontFamily, style.IsBold, style.IsItalic);
        _textPaint.Typeface = typeface;
        _textPaint.TextSize = Math.Max(MinTextSizePx, style.FontSizePx);
        _textPaint.Color = ApplyAiAlpha(SKColors.Black);
        _textPaint.FakeBoldText = style.IsBold && !typeface.IsBold;
        _textPaint.TextSkewX = style.IsItalic && !typeface.IsItalic ? TextLayoutLimits.SyntheticItalicSkewX : 0f;

        float textWidth = _textPaint.MeasureText(text);
        float textHeight = _textPaint.TextSize;
        float halfW = (textWidth * 0.5f) + TextCardPaddingPx;
        float halfH = (textHeight * 0.5f) + TextCardPaddingPx;
        var rect = new SKRect(-halfW, -halfH, halfW, halfH);

        _cardBorderPaint.Color = ApplyAiAlpha(borderColor);

        canvas.Save();
        try
        {
            canvas.Translate(anchor.X, anchor.Y);
            if (Math.Abs(style.RotationDegrees) > NormalizedEpsilon)
            {
                canvas.RotateDegrees(style.RotationDegrees);
            }

            canvas.DrawRoundRect(rect, TextCardCornerRadiusPx, TextCardCornerRadiusPx, _cardBgPaint);
            canvas.DrawRoundRect(rect, TextCardCornerRadiusPx, TextCardCornerRadiusPx, _cardBorderPaint);
            canvas.DrawText(text, -textWidth * 0.5f, textHeight * BaselineCenterFactor, _textPaint);
        }
        finally
        {
            canvas.Restore();
        }
    }

    private void DrawPointsGeometry(
        SKCanvas canvas,
        string typeName,
        IReadOnlyList<DrawingStoredPoint> points,
        SKColor baseColor,
        ICoordinateTransform dataTransform,
        ICoordinateTransform screenSpaceTransform,
        float panelWidth,
        float panelHeight)
    {
        EnsureProjectedCapacity(points.Count);
        int validCount = 0;
        for (int i = 0; i < points.Count; i++)
        {
            SKPoint projected = ProjectStoredPoint(points[i], dataTransform, screenSpaceTransform);
            if (IsFinite(projected))
            {
                _projectedBuffer[validCount++] = projected;
            }
        }

        if (validCount == 0)
        {
            return;
        }

        _strokePaint.Color = ApplyAiAlpha(baseColor);
        _strokePaint.StrokeWidth = DefaultStrokeWidthPx;
        _strokePaint.StrokeCap = SKStrokeCap.Round;
        _strokePaint.StrokeJoin = SKStrokeJoin.Round;
        _strokePaint.PathEffect = s_dashEffect;

        ReadOnlySpan<char> normalizedType = NormalizeTypeName(typeName);
        if (normalizedType.Equals("HorizontalLine", StringComparison.OrdinalIgnoreCase))
        {
            float y = _projectedBuffer[0].Y;
            canvas.DrawLine(0f, y, panelWidth, y, _strokePaint);
            return;
        }

        if (normalizedType.Equals("VerticalLine", StringComparison.OrdinalIgnoreCase))
        {
            float x = _projectedBuffer[0].X;
            canvas.DrawLine(x, 0f, x, panelHeight, _strokePaint);
            return;
        }

        if (normalizedType.Equals("CrossLine", StringComparison.OrdinalIgnoreCase))
        {
            SKPoint center = _projectedBuffer[0];
            canvas.DrawLine(0f, center.Y, panelWidth, center.Y, _strokePaint);
            canvas.DrawLine(center.X, 0f, center.X, panelHeight, _strokePaint);
            return;
        }

        if (normalizedType.Equals("Rectangle", StringComparison.OrdinalIgnoreCase) && validCount >= 2)
        {
            SKPoint a = _projectedBuffer[0];
            SKPoint b = _projectedBuffer[1];
            var rect = new SKRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            _fillPaint.Color = baseColor.WithAlpha(ApplyAiAlpha(RectangleFillBaseAlpha));
            canvas.DrawRect(rect, _fillPaint);
            canvas.DrawRect(rect, _strokePaint);
            return;
        }

        if (validCount == 1)
        {
            _fillPaint.Color = ApplyAiAlpha(baseColor);
            canvas.DrawCircle(_projectedBuffer[0], PointMarkerRadiusPx, _fillPaint);
            return;
        }

        _path.Rewind();
        _path.MoveTo(_projectedBuffer[0]);
        for (int i = 1; i < validCount; i++)
        {
            _path.LineTo(_projectedBuffer[i]);
        }

        canvas.DrawPath(_path, _strokePaint);
    }

    private SKTypeface ResolveCachedTypeface(string? requestedFamily, bool bold, bool italic)
    {
        string keyFamily = string.IsNullOrWhiteSpace(requestedFamily) ? string.Empty : requestedFamily.Trim();
        var key = (keyFamily, bold, italic);
        if (_typefaceCache.TryGetValue(key, out SKTypeface? cached))
        {
            return cached;
        }

        if (_typefaceCache.Count >= MaxCachedTypefaces)
        {
            return SKTypeface.Default;
        }

        var weight = bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;
        var slant = italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright;
        SKTypeface? face = string.IsNullOrEmpty(keyFamily)
            ? SKTypeface.FromFamilyName(SKTypeface.Default.FamilyName, weight, SKFontStyleWidth.Normal, slant)
            : SKTypeface.FromFamilyName(keyFamily, weight, SKFontStyleWidth.Normal, slant);
        SKTypeface resolved = face ?? SKTypeface.Default;
        _typefaceCache[key] = resolved;
        return resolved;
    }

    private void EnsureProjectedCapacity(int required)
    {
        if (_projectedBuffer.Length >= required)
        {
            return;
        }

        int newSize = Math.Max(_projectedBuffer.Length * 2, required);
        Array.Resize(ref _projectedBuffer, newSize);
    }

    private static SKPoint ProjectVectorPoint(
        VectorPathPoint point,
        bool isViewport,
        VectorPathTransform tx,
        ICoordinateTransform dataTransform,
        ICoordinateTransform screenSpaceTransform)
    {
        if (isViewport || point.Domain == VectorPathCoordinateDomain.NormalizedViewport)
        {
            (double ux, double uy) = tx.IsIdentity ? (point.X, point.Y) : tx.Apply(point.X, point.Y);
            var screen = screenSpaceTransform.NumericToScreen(ux, uy);
            return new SKPoint((float)screen.X, (float)screen.Y);
        }

        DateTime utcTime = point.Time ?? DateTime.UnixEpoch;
        decimal price = point.Price ?? 0m;
        double x = dataTransform.GetXFromTime(utcTime);
        double y = dataTransform.GetYFromPrice(price);
        if (!tx.IsIdentity)
        {
            (x, y) = tx.Apply(x, y);
        }

        return new SKPoint((float)x, (float)y);
    }

    private static SKPoint ProjectStoredPoint(
        DrawingStoredPoint point,
        ICoordinateTransform dataTransform,
        ICoordinateTransform screenSpaceTransform)
    {
        return point.Kind switch
        {
            DrawingCoordinateKind.ViewportNormalized => new SKPoint(
                (float)screenSpaceTransform.GetXFromIndex((double)(point.XValue ?? 0m)),
                (float)screenSpaceTransform.GetYFromPrice(point.YValue)),
            DrawingCoordinateKind.UtcTime when point.UtcTime.HasValue => new SKPoint(
                (float)dataTransform.GetXFromTime(point.UtcTime.Value),
                (float)dataTransform.GetYFromPrice(point.YValue)),
            DrawingCoordinateKind.LogicalIndex or DrawingCoordinateKind.VolumePosition => new SKPoint(
                (float)dataTransform.GetXFromIndex((double)(point.XValue ?? 0m)),
                (float)dataTransform.GetYFromPrice(point.YValue)),
            _ => new SKPoint(float.NaN, float.NaN),
        };
    }

    private static bool IsFinite(SKPoint point) => float.IsFinite(point.X) && float.IsFinite(point.Y);

    private static ReadOnlySpan<char> NormalizeTypeName(string typeName)
    {
        const string objectSuffix = "Object";
        ReadOnlySpan<char> span = typeName.AsSpan();
        return span.EndsWith(objectSuffix.AsSpan(), StringComparison.OrdinalIgnoreCase)
            ? span[..^objectSuffix.Length]
            : span;
    }
}

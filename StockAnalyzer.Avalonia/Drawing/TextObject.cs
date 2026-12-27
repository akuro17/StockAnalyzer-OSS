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
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Free-form multiline editable text drawing object supporting font family fallback diagnostics,
/// bold/italic, letter/line spacing, max-width wrapping, rotation transform, and ZeroAllocation caching.
/// </summary>
public class TextObject : IChartObject, IDisposable, ITextAnnotatedObject
{
    public string? CustomName { get; set; }

    [Category("Coordinates")]
    [DisplayName("Move Axis Mode")]
    [ParameterTag(DrawingParameterTags.Geometry)]
    public DrawingMoveAxisMode MoveAxisMode { get; set; } = DrawingMoveAxisMode.XY;

    public bool IsMoveAxisModeExplicit { get; set; } = false;
    public Guid Id { get; } = Guid.NewGuid();
    public ChartObjectType Type => ChartObjectType.Text;
    public List<ChartPoint> Points { get; private set; }

    private Color _color = DrawingThemeContext.DefaultColor;

    [Category("Style")]
    [DisplayName("Color")]
    [ParameterTag(DrawingParameterTags.Common)]
    public Color Color
    {
        get => _color;
        set
        {
            if (_color == value) return;
            _color = value;
            _borderPaint.Color = SkiaColor;
        }
    }

    private double _thickness = DrawingThemeContext.DefaultStrokeThickness;

    [Category("Style")]
    [DisplayName("Thickness")]
    [Range(0.1, 10.0)]
    [ParameterTag(DrawingParameterTags.Common)]
    public double Thickness
    {
        get => _thickness;
        set
        {
            if (Math.Abs(_thickness - value) < 1e-6) return;
            _thickness = value;
            _borderPaint.StrokeWidth = (float)value;
        }
    }

    private double _fontSize = DrawingThemeContext.DrawingFontSize;

    [Category("Typography")]
    [DisplayName("Font Size")]
    [Range(1.0, 120.0)]
    [ParameterTag(DrawingParameterTags.Typography)]
    public double FontSize
    {
        get => _fontSize;
        set
        {
            double clamped = double.IsFinite(value)
                ? Math.Clamp(value, TextLayoutLimits.MinFontSizePx, TextLayoutLimits.MaxFontSizePx)
                : DrawingThemeContext.DrawingFontSize;
            if (Math.Abs(_fontSize - clamped) < 1e-6) return;
            _fontSize = clamped;
            _textPaint.TextSize = (float)clamped;
            InvalidateCache();
        }
    }

    private string? _fontFamily;

    [Category("Typography")]
    [DisplayName("Font Family")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public string? FontFamily
    {
        get => _fontFamily;
        set
        {
            if (_fontFamily == value) return;
            _fontFamily = value;
            ApplyTypefaceAndDiagnostics();
            InvalidateCache();
        }
    }

    private bool _isBold;

    [Category("Typography")]
    [DisplayName("Bold")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public bool IsBold
    {
        get => _isBold;
        set
        {
            if (_isBold == value) return;
            _isBold = value;
            ApplyTypefaceAndDiagnostics();
            InvalidateCache();
        }
    }

    private bool _isItalic;

    [Category("Typography")]
    [DisplayName("Italic")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public bool IsItalic
    {
        get => _isItalic;
        set
        {
            if (_isItalic == value) return;
            _isItalic = value;
            ApplyTypefaceAndDiagnostics();
            InvalidateCache();
        }
    }

    private float _letterSpacingPx;

    [Category("Typography")]
    [DisplayName("Letter Spacing (px)")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public float LetterSpacingPx
    {
        get => _letterSpacingPx;
        set
        {
            float sanitized = float.IsFinite(value)
                ? Math.Clamp(value, TextLayoutLimits.MinLetterSpacingPx, TextLayoutLimits.MaxLetterSpacingPx)
                : 0f;
            if (Math.Abs(_letterSpacingPx - sanitized) < 1e-6f) return;
            _letterSpacingPx = sanitized;
            InvalidateCache();
        }
    }

    private float _lineSpacingFactor = TextLayoutLimits.DefaultLineSpacingFactor;

    [Category("Typography")]
    [DisplayName("Line Spacing")]
    [Range(0.5, 3.0)]
    [ParameterTag(DrawingParameterTags.Typography)]
    public float LineSpacingFactor
    {
        get => _lineSpacingFactor;
        set
        {
            float clamped = float.IsFinite(value)
                ? Math.Clamp(value, TextLayoutLimits.MinLineSpacingFactor, TextLayoutLimits.MaxLineSpacingFactor)
                : TextLayoutLimits.DefaultLineSpacingFactor;
            if (Math.Abs(_lineSpacingFactor - clamped) < 1e-6f) return;
            _lineSpacingFactor = clamped;
            InvalidateCache();
        }
    }

    private float? _maxWidthPx;

    [Category("Typography")]
    [DisplayName("Max Width (px)")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public float? MaxWidthPx
    {
        get => _maxWidthPx;
        set
        {
            float? normalized = value.HasValue && float.IsFinite(value.Value)
                ? Math.Clamp(value.Value, TextLayoutLimits.MinMaxWidthPx, TextLayoutLimits.MaxMaxWidthPx)
                : null;
            if (_maxWidthPx == normalized) return;
            _maxWidthPx = normalized;
            InvalidateCache();
        }
    }

    private float _rotationDegrees;

    [Category("Typography")]
    [DisplayName("Rotation (deg)")]
    [Range(-360.0, 360.0)]
    [ParameterTag(DrawingParameterTags.Typography)]
    public float RotationDegrees
    {
        get => _rotationDegrees;
        set
        {
            if (!float.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(nameof(RotationDegrees), value, "RotationDegrees must be finite.");
            }
            float normalized = Math.Clamp(value, TextLayoutLimits.MinRotationDegrees, TextLayoutLimits.MaxRotationDegrees);
            if (Math.Abs(_rotationDegrees - normalized) < 1e-6f) return;
            _rotationDegrees = normalized;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public FontResolutionReport? LastFontReport { get; private set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSelected { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEditing { get; set; }

    [Category("Style")]
    [DisplayName("Visible")]
    [ParameterTag(DrawingParameterTags.Common)]
    public bool IsVisible { get; set; } = true;

    [Category("Style")]
    [DisplayName("Locked")]
    [ParameterTag(DrawingParameterTags.Common)]
    public bool IsLocked { get; set; } = false;
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Common)]
    public bool IsPinnedToChart { get; set; } = false;
    public int PanelIndex { get; set; } = -1;

    [Category("Style")]
    [DisplayName("Z-Index")]
    [Range(0, 100)]
    [ParameterTag(DrawingParameterTags.Common)]
    public int ZIndex { get; set; } = 0;

    public int Priority { get; set; } = 0;
    public int AnchorPointIndex { get; set; } = 0;

    private string _text = "Text";

    [Category("Typography")]
    [DisplayName("Text")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public string Text
    {
        get => _text;
        set
        {
            string capped = TextBlockLayoutEngine.SanitizeAndCap(value ?? string.Empty);
            if (_text == capped) return;
            _text = capped;
            ApplyTypefaceAndDiagnostics();
            InvalidateCache();
        }
    }

    private TextHorizontalAlignment _alignment = TextHorizontalAlignment.Left;

    [Category("Typography")]
    [DisplayName("Alignment")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public TextHorizontalAlignment Alignment
    {
        get => _alignment;
        set
        {
            if (_alignment == value) return;
            _alignment = value;
            InvalidateCache();
        }
    }

    private bool _showBackgroundBox = true;

    [Category("Typography")]
    [DisplayName("Show Background")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public bool ShowBackgroundBox
    {
        get => _showBackgroundBox;
        set => _showBackgroundBox = value;
    }

    private Color _backgroundColor = Color.FromArgb(220, DrawingThemeContext.AppBackgroundColor.R, DrawingThemeContext.AppBackgroundColor.G, DrawingThemeContext.AppBackgroundColor.B);

    [Category("Typography")]
    [DisplayName("Background Color")]
    [ParameterTag(DrawingParameterTags.Typography)]
    public Color BackgroundColor
    {
        get => _backgroundColor;
        set
        {
            if (_backgroundColor == value) return;
            _backgroundColor = value;
            _bgPaint.Color = new SKColor(value.R, value.G, value.B, value.A);
        }
    }

    private float _backgroundPadding = ChartConstants.DefaultTextBackgroundPadding;
    public float BackgroundPadding
    {
        get => _backgroundPadding;
        set
        {
            if (Math.Abs(_backgroundPadding - value) < 1e-6f) return;
            _backgroundPadding = value;
            InvalidateCache();
        }
    }

    private float _cornerRadius = ChartConstants.DefaultDrawingCornerRadius;
    public float CornerRadius
    {
        get => _cornerRadius;
        set => _cornerRadius = value;
    }

    public SKColor SkiaColor => new SKColor(Color.R, Color.G, Color.B, Color.A);

    internal Serialization.DrawingDocumentCodec.DeclaredControls? OriginalControls { get; set; }
    private global::Avalonia.Point ProjectAnchor(ICoordinateTransform tf) => OriginalControls?.Project(Points[0],0,tf) ?? tf.ChartToScreen(Points[0]);
    internal ScreenSpaceCoordinateTransform? DeclarationViewport { get; set; }
    private readonly NativeResourceGate _gate = new();
    private readonly SKPaint _textPaint;
    private readonly SKPaint _bgPaint;
    private readonly SKPaint _borderPaint;

    private string[]? _cachedLines;
    private SKSize? _cachedBlockSize;

    public TextObject(ChartPoint point, string text = "Text")
    {
        Points = new List<ChartPoint> { point };
        _text = TextBlockLayoutEngine.SanitizeAndCap(text ?? string.Empty);
        _color = DrawingThemeContext.DefaultColor;
        _fontSize = DrawingThemeContext.DrawingFontSize;

        _textPaint = new SKPaint
        {
            Color = DrawingThemeContext.MainTextSkColor,
            IsAntialias = true,
            TextSize = (float)_fontSize,
            Typeface = DrawingThemeContext.DefaultTextTypeface
        };

        _bgPaint = new SKPaint
        {
            Color = new SKColor(_backgroundColor.R, _backgroundColor.G, _backgroundColor.B, _backgroundColor.A),
            Style = SKPaintStyle.Fill
        };

        _borderPaint = new SKPaint
        {
            Color = SkiaColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)_thickness,
            IsAntialias = true
        };

        ApplyTypefaceAndDiagnostics();
    }

    private void ApplyTypefaceAndDiagnostics()
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || _textPaint is null)
            {
                return;
            }

            (SKTypeface typeface, FontResolutionReport report) = DrawingFontHelper.ResolveTypefaceWithReport(
                _fontFamily,
                _text,
                _isBold,
                _isItalic);
            _textPaint.Typeface = typeface;
            _textPaint.FakeBoldText = _isBold && !typeface.IsBold;
            _textPaint.TextSkewX = (_isItalic && !typeface.IsItalic) ? TextLayoutLimits.SyntheticItalicSkewX : 0f;
            LastFontReport = report;
        }
    }

    private string[] GetLines() =>
        _cachedLines ??= MultilineTextRenderer.SplitAndWrapLines(_text, _textPaint, _maxWidthPx, _letterSpacingPx);

    private SKSize GetBlockSize() =>
        _cachedBlockSize ??= MultilineTextRenderer.MeasureBlock(_textPaint, GetLines(), _lineSpacingFactor, _letterSpacingPx);

    public void InvalidateCache()
    {
        _cachedLines = null;
        _cachedBlockSize = null;
    }

    public void Render(SKCanvas canvas, ICoordinateTransform transform)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || canvas == null || transform == null || Points.Count == 0 || IsEditing || !IsVisible) return;
            transform=Serialization.DrawingDocumentCodec.EffectiveViewport(DeclarationViewport,transform);

            var pt = ProjectAnchor(transform);
            var lines = GetLines();
            var blockSize = GetBlockSize();

            float w = blockSize.Width + (_backgroundPadding * 2f);
            float h = blockSize.Height + (_backgroundPadding * 2f);

            float x = (float)pt.X;
            float y = (float)pt.Y;

            var group=(transform as TransformedGroupRegistry.GroupFrame)?.World;
            float angle=_rotationDegrees+(group?.Angle??0);
            bool hasRotation = Math.Abs(angle) > 1e-6f;
            canvas.Save();
            try
            {
                canvas.Translate(x, y);
                if (hasRotation)
                {
                    canvas.RotateDegrees(angle);
                }

                if(group?.Reflected==true)canvas.Scale(1,-1);
                SKRect localRect = new SKRect(-w / 2f, -h / 2f, w / 2f, h / 2f);

                if (_showBackgroundBox)
                {
                    canvas.DrawRoundRect(localRect, _cornerRadius, _cornerRadius, _bgPaint);
                }

                canvas.DrawRoundRect(localRect, _cornerRadius, _cornerRadius, _borderPaint);

                float textLeftX = localRect.Left + _backgroundPadding;
                MultilineTextRenderer.DrawBlock(
                    canvas,
                    lines,
                    textLeftX,
                    0f,
                    _textPaint,
                    Alignment,
                    blockSize.Width,
                    _lineSpacingFactor,
                    _letterSpacingPx);
            }
            finally
            {
                canvas.Restore();
            }
        }
    }

    public bool HitTest(global::Avalonia.Point screenPoint, ICoordinateTransform transform, double tolerance = ChartConstants.DefaultHitTestTolerance)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || transform == null || Points.Count == 0 || string.IsNullOrEmpty(Text) || !IsVisible) return false;
            transform=Serialization.DrawingDocumentCodec.EffectiveViewport(DeclarationViewport,transform);
            var pt = ProjectAnchor(transform);

            var blockSize = GetBlockSize();
            float w = blockSize.Width + (_backgroundPadding * 2f);
            float h = blockSize.Height + (_backgroundPadding * 2f);

            if(transform is TransformedGroupRegistry.GroupFrame group)
            {
                double theta=(_rotationDegrees+group.World.Angle)*Math.PI/180d;
                double dx=screenPoint.X-pt.X,dy=screenPoint.Y-pt.Y;
                double ex=Math.Max(0,Math.Abs(dx*Math.Cos(theta)+dy*Math.Sin(theta))-w/2d);
                double ey=Math.Max(0,Math.Abs(-dx*Math.Sin(theta)+dy*Math.Cos(theta))-h/2d);
                return ex*ex+ey*ey<=tolerance*tolerance;
            }
            return TextBlockLayoutEngine.ContainsRotatedBoxPoint(
                screenPoint.X,
                screenPoint.Y,
                pt.X,
                pt.Y,
                w,
                h,
                _rotationDegrees);
        }
    }

    public void Translate(TimeSpan timeDelta, decimal priceDelta)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || Points.Count == 0) return;
            Points[0] = new ChartPoint(Points[0].Time.Add(timeDelta), Points[0].Price + priceDelta);
        }
    }

    public void Dispose()
    {
        lock (_gate.SyncRoot)
        {
            if (!_gate.TryMarkDisposed()) return;
            _textPaint.Dispose();
            _bgPaint.Dispose();
            _borderPaint.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}

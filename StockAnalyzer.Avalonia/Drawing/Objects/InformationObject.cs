using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Drawing.Objects;

/// <summary>
/// Information drawing tool object.
/// Displays a configurable on-chart HUD card synchronized with the Data tab.
/// Supports toggleable viewport pinning (IsPinnedToChart), draggable chart/viewport placement,
/// explicit LineBreak-driven flow layout, default-vertical Indicator/Drawing slots, and 3-tier font colors.
/// </summary>
public class InformationObject : RelativeGeometricRenderer, IDisposable
{
    public override ChartObjectType Type => ChartObjectType.Information;

    private Color? _customFillColor;
    /// <summary>
    /// Background fill color. Defaults to theme application background.
    /// </summary>
    [JsonPropertyOrder(0)]
    public Color FillColor
    {
        get => _customFillColor ?? DrawingThemeContext.AppBackgroundColor;
        set => _customFillColor = value;
    }
    public bool HasCustomFillColor => _customFillColor.HasValue;

    [JsonPropertyOrder(1)]
    public uint? CustomFillColorArgb
    {
        get => _customFillColor.HasValue ? _customFillColor.Value.ToUInt32() : null;
        set => _customFillColor = value.HasValue ? Color.FromUInt32(value.Value) : null;
    }

    public void ResetFillColor() => _customFillColor = null;

    /// <summary>
    /// Background opacity (0 to 100%). Default is 10%.
    /// </summary>
    public int FillOpacity { get; set; } = 10;

    private int _borderOpacity = 100;
    /// <summary>
    /// Border opacity (0 to 100%). Default is 100%.
    /// </summary>
    public int BorderOpacity
    {
        get => _borderOpacity;
        set => _borderOpacity = Math.Clamp(value, 0, 100);
    }

    private Color? _customFontColor;
    /// <summary>
    /// Card default text font color. Defaults to theme main text color when unset.
    /// </summary>
    [JsonPropertyOrder(0)]
    public Color FontColor
    {
        get => _customFontColor ?? DrawingThemeContext.MainTextColor;
        set
        {
            _customFontColor = value;
            _layoutVersion++;
        }
    }
    public bool HasCustomFontColor => _customFontColor.HasValue;

    [JsonPropertyOrder(1)]
    public uint? CustomFontColorArgb
    {
        get => _customFontColor.HasValue ? _customFontColor.Value.ToUInt32() : null;
        set
        {
            _customFontColor = value.HasValue ? Color.FromUInt32(value.Value) : null;
            _layoutVersion++;
        }
    }

    public void ResetFontColor()
    {
        _customFontColor = null;
        _layoutVersion++;
    }

    private double? _customFontSize;
    /// <summary>
    /// Detail text font size. Defaults to theme detail font size.
    /// </summary>
    public double FontSize
    {
        get => _customFontSize ?? (double)DrawingThemeContext.DetailFontSize;
        set
        {
            _customFontSize = value;
            _layoutVersion++;
        }
    }
    public bool HasCustomFontSize => _customFontSize.HasValue;

    private InformationSlotLayoutMode _indicatorsSlotMode = InformationSlotLayoutMode.Vertical;
    public InformationSlotLayoutMode IndicatorsSlotMode
    {
        get => _indicatorsSlotMode;
        set
        {
            if (_indicatorsSlotMode != value)
            {
                _indicatorsSlotMode = value;
                _layoutVersion++;
            }
        }
    }

    private InformationSlotLayoutMode _drawingsSlotMode = InformationSlotLayoutMode.Vertical;
    public InformationSlotLayoutMode DrawingsSlotMode
    {
        get => _drawingsSlotMode;
        set
        {
            if (_drawingsSlotMode != value)
            {
                _drawingsSlotMode = value;
                _layoutVersion++;
            }
        }
    }

    private List<InformationLayoutItemRecord> _layoutItems = InformationFieldCatalog.CreateDefaultLayout();
    /// <summary>
    /// Ordered list of Data-tab fields, category slots, and explicit LineBreak items.
    /// </summary>
    public List<InformationLayoutItemRecord> LayoutItems
    {
        get => _layoutItems;
        set
        {
            _layoutItems = InformationFieldCatalog.NormalizeLayout(value);
            _layoutVersion++;
        }
    }

    public void InvalidateLayoutCache() => _layoutVersion++;

    private ChartInformationSnapshot? _snapshot;
    /// <summary>
    /// Current displayed snapshot conforming to DataWindow presentation values.
    /// Ephemeral runtime data, ignored during JSON serialization.
    /// </summary>
    [JsonIgnore]
    public ChartInformationSnapshot? Snapshot
    {
        get => _snapshot;
        set
        {
            _snapshot = value;
            _layoutVersion++;
        }
    }

    /// <summary>
    /// Transient flag set after switching symbols while unpinned so an off-range anchor
    /// renders safely clamped inside the new viewport without mutating Points[0].
    /// </summary>
    [JsonIgnore]
    internal bool ClampToViewportOnSymbolSwitch { get; set; }

    /// <summary>
    /// Last rendered bounds in local chart coordinates (used for hit testing).
    /// </summary>
    [JsonIgnore]
    public Rect LastRenderedBounds { get; internal set; }

    // Cached SkiaSharp rendering resources
    private readonly SKPaint _bgPaint;
    private readonly SKPaint _borderPaint;
    private readonly SKPaint _textPaint;
    private readonly SKPaint _itemDotPaint;
    private readonly SKFont _detailFont;
    // A removed object is disposed at once while a frame that still holds it may render it on another thread (see NativeResourceGate).
    private readonly NativeResourceGate _gate = new();

    // ZeroAllocation pre-built layout caches (rebuilt only on snapshot/layout/style change)
    private readonly record struct RenderToken(
        string Text,
        string ValueText,
        bool HasDot,
        SKColor DotColor,
        SKColor TextColor,
        bool IsVerticalSlotRow,
        float TextWidth,
        float ValueWidth,
        float TotalWidth
    );

    private readonly record struct RenderLine(int StartIndex, int Count, float Width);

    private readonly List<RenderToken> _builtTokens = new();
    private readonly List<RenderLine> _builtLines = new();
    private readonly List<RenderToken> _currentLineScratch = new();
    private readonly List<(float MaxWidth, string Label)> _truncatedLabelCache = new();
    private long _layoutVersion = 1;
    private long _builtLayoutVersion = -1;
    private double _builtFontSize = double.NaN;
    private Color _builtFontColor;
    private float _builtMaxLineWidth;

    private const float PadX = 10f;
    private const float PadY = 8f;
    private const float ItemGapX = 10f;
    private const float LineGapY = 5f;
    private const float DotRadius = 3f;
    private const float DotTextGap = 6f;
    private const float SlotValueGap = 12f;
    private const float MinCardWidth = 120f;

    public InformationObject() : base()
    {
        Color = DrawingThemeContext.DefaultColor;
        Thickness = 1.0;
        IsPinnedToChart = true;

        _bgPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _borderPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            IsAntialias = true
        };

        _textPaint = new SKPaint
        {
            IsAntialias = true
        };

        _itemDotPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _detailFont = new SKFont(SKTypeface.Default, (float)FontSize);
    }

    private void EnsureLayoutBuilt(float detailFontSize, SKColor defaultFontSk, Color effectiveFontColor)
    {
        if (_builtLayoutVersion == _layoutVersion &&
            _builtFontSize == detailFontSize &&
            _builtFontColor == effectiveFontColor)
        {
            return;
        }

        _builtTokens.Clear();
        _builtLines.Clear();
        _currentLineScratch.Clear();
        _truncatedLabelCache.Clear();
        _builtMaxLineWidth = 0f;

        if (_snapshot == null)
        {
            _builtLayoutVersion = _layoutVersion;
            _builtFontSize = detailFontSize;
            _builtFontColor = effectiveFontColor;
            return;
        }

        _textPaint.TextSize = detailFontSize;

        void CommitCurrentLine()
        {
            int start = _builtTokens.Count;
            float lineWidth = 0f;
            for (int t = 0; t < _currentLineScratch.Count; t++)
            {
                var tok = _currentLineScratch[t];
                _builtTokens.Add(tok);
                lineWidth += tok.TotalWidth;
                if (t > 0) lineWidth += ItemGapX;
            }
            _builtLines.Add(new RenderLine(start, _currentLineScratch.Count, lineWidth));
            if (lineWidth > _builtMaxLineWidth) _builtMaxLineWidth = lineWidth;
            _currentLineScratch.Clear();
        }

        void CommitSingleVerticalToken(RenderToken tok)
        {
            int start = _builtTokens.Count;
            _builtTokens.Add(tok);
            _builtLines.Add(new RenderLine(start, 1, tok.TotalWidth));
            if (tok.TotalWidth > _builtMaxLineWidth) _builtMaxLineWidth = tok.TotalWidth;
        }

        for (int i = 0; i < _layoutItems.Count; i++)
        {
            var item = _layoutItems[i];
            if (item == null || !item.IsVisible) continue;

            if (item.Kind == InformationItemKind.LineBreak)
            {
                CommitCurrentLine();
                continue;
            }

            if (string.Equals(item.FieldKey, InformationFieldCatalog.Indicators, StringComparison.Ordinal))
            {
                var indicators = _snapshot.Indicators;
                if (indicators == null || indicators.Count == 0) continue;

                SKColor slotColor = item.CustomFontColorArgb.HasValue
                    ? new SKColor(item.CustomFontColorArgb.Value)
                    : defaultFontSk;

                if (_indicatorsSlotMode == InformationSlotLayoutMode.Vertical)
                {
                    if (_currentLineScratch.Count > 0) CommitCurrentLine();
                    for (int k = 0; k < indicators.Count; k++)
                    {
                        var ind = indicators[k];
                        float lblW = _textPaint.MeasureText(ind.Name);
                        float valW = _textPaint.MeasureText(ind.FormattedValue);
                        float dotSpace = DotRadius * 2f + DotTextGap;
                        float totalW = dotSpace + lblW + SlotValueGap + valW;
                        CommitSingleVerticalToken(new RenderToken(
                            ind.Name,
                            ind.FormattedValue,
                            HasDot: true,
                            DotColor: ind.Color.ToSkColor(),
                            TextColor: slotColor,
                            IsVerticalSlotRow: true,
                            TextWidth: lblW,
                            ValueWidth: valW,
                            TotalWidth: totalW));
                    }
                }
                else
                {
                    for (int k = 0; k < indicators.Count; k++)
                    {
                        var ind = indicators[k];
                        string text = $"{ind.Name}: {ind.FormattedValue}";
                        float w = _textPaint.MeasureText(text);
                        float dotSpace = DotRadius * 2f + DotTextGap;
                        _currentLineScratch.Add(new RenderToken(
                            text,
                            string.Empty,
                            HasDot: true,
                            DotColor: ind.Color.ToSkColor(),
                            TextColor: slotColor,
                            IsVerticalSlotRow: false,
                            TextWidth: w,
                            ValueWidth: 0f,
                            TotalWidth: dotSpace + w));
                    }
                }
                continue;
            }

            if (string.Equals(item.FieldKey, InformationFieldCatalog.Drawings, StringComparison.Ordinal))
            {
                var drawings = _snapshot.Drawings;
                if (drawings == null || drawings.Count == 0) continue;

                SKColor slotColor = item.CustomFontColorArgb.HasValue
                    ? new SKColor(item.CustomFontColorArgb.Value)
                    : defaultFontSk;

                if (_drawingsSlotMode == InformationSlotLayoutMode.Vertical)
                {
                    if (_currentLineScratch.Count > 0) CommitCurrentLine();
                    for (int k = 0; k < drawings.Count; k++)
                    {
                        var drw = drawings[k];
                        float lblW = _textPaint.MeasureText(drw.FullLabel);
                        float valW = _textPaint.MeasureText(drw.FormattedValue);
                        float dotSpace = DotRadius * 2f + DotTextGap;
                        float totalW = dotSpace + lblW + SlotValueGap + valW;
                        CommitSingleVerticalToken(new RenderToken(
                            drw.FullLabel,
                            drw.FormattedValue,
                            HasDot: true,
                            DotColor: drw.Color.ToSkColor(),
                            TextColor: slotColor,
                            IsVerticalSlotRow: true,
                            TextWidth: lblW,
                            ValueWidth: valW,
                            TotalWidth: totalW));
                    }
                }
                else
                {
                    for (int k = 0; k < drawings.Count; k++)
                    {
                        var drw = drawings[k];
                        string text = $"{drw.FullLabel}: {drw.FormattedValue}";
                        float w = _textPaint.MeasureText(text);
                        float dotSpace = DotRadius * 2f + DotTextGap;
                        _currentLineScratch.Add(new RenderToken(
                            text,
                            string.Empty,
                            HasDot: true,
                            DotColor: drw.Color.ToSkColor(),
                            TextColor: slotColor,
                            IsVerticalSlotRow: false,
                            TextWidth: w,
                            ValueWidth: 0f,
                            TotalWidth: dotSpace + w));
                    }
                }
                continue;
            }

            if (InformationFieldCatalog.TryGetIndicatorItemKey(item.FieldKey, out string indKey))
            {
                var ind = FindIndicatorItem(_snapshot.Indicators, indKey);
                if (ind != null)
                {
                    SKColor textColor = item.CustomFontColorArgb.HasValue
                        ? new SKColor(item.CustomFontColorArgb.Value)
                        : defaultFontSk;
                    string text = $"{ind.Name}: {ind.FormattedValue}";
                    float w = _textPaint.MeasureText(text);
                    float dotSpace = DotRadius * 2f + DotTextGap;
                    _currentLineScratch.Add(new RenderToken(
                        text,
                        string.Empty,
                        HasDot: true,
                        DotColor: ind.Color.ToSkColor(),
                        TextColor: textColor,
                        IsVerticalSlotRow: false,
                        TextWidth: w,
                        ValueWidth: 0f,
                        TotalWidth: dotSpace + w));
                }
                continue;
            }

            if (InformationFieldCatalog.TryGetDrawingItemKey(item.FieldKey, out string drwKey))
            {
                var drw = FindDrawingItem(_snapshot.Drawings, drwKey);
                if (drw != null)
                {
                    SKColor textColor = item.CustomFontColorArgb.HasValue
                        ? new SKColor(item.CustomFontColorArgb.Value)
                        : defaultFontSk;
                    string text = $"{drw.FullLabel}: {drw.FormattedValue}";
                    float w = _textPaint.MeasureText(text);
                    float dotSpace = DotRadius * 2f + DotTextGap;
                    _currentLineScratch.Add(new RenderToken(
                        text,
                        string.Empty,
                        HasDot: true,
                        DotColor: drw.Color.ToSkColor(),
                        TextColor: textColor,
                        IsVerticalSlotRow: false,
                        TextWidth: w,
                        ValueWidth: 0f,
                        TotalWidth: dotSpace + w));
                }
                continue;
            }

            if (TryResolveScalarField(_snapshot, item.FieldKey, out string valueText, out IndicatorColor? semanticColor))
            {
                string displayText = string.Concat(InformationFieldCatalog.GetPrefix(item.FieldKey), valueText);
                SKColor resolvedColor = item.CustomFontColorArgb.HasValue
                    ? new SKColor(item.CustomFontColorArgb.Value)
                    : (semanticColor.HasValue ? semanticColor.Value.ToSkColor() : defaultFontSk);
                float w = _textPaint.MeasureText(displayText);
                _currentLineScratch.Add(new RenderToken(
                    displayText,
                    string.Empty,
                    HasDot: false,
                    DotColor: default,
                    TextColor: resolvedColor,
                    IsVerticalSlotRow: false,
                    TextWidth: w,
                    ValueWidth: 0f,
                    TotalWidth: w));
            }
        }

        if (_currentLineScratch.Count > 0 || _builtLines.Count == 0)
        {
            CommitCurrentLine();
        }

        for (int i = 0; i < _builtTokens.Count; i++)
        {
            _truncatedLabelCache.Add((-1f, string.Empty));
        }

        _builtLayoutVersion = _layoutVersion;
        _builtFontSize = detailFontSize;
        _builtFontColor = effectiveFontColor;
    }

    private static IndicatorInformationItem? FindIndicatorItem(IReadOnlyList<IndicatorInformationItem>? items, string itemKey)
    {
        if (items == null) return null;
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].ResolvedItemKey, itemKey, StringComparison.Ordinal)) return items[i];
        }
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].Name, itemKey, StringComparison.Ordinal)) return items[i];
        }
        return null;
    }

    private static DrawingInformationItem? FindDrawingItem(IReadOnlyList<DrawingInformationItem>? items, string itemKey)
    {
        if (items == null) return null;
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].ResolvedItemKey, itemKey, StringComparison.Ordinal)) return items[i];
        }
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].FullLabel, itemKey, StringComparison.Ordinal)) return items[i];
        }
        return null;
    }

    private static bool TryResolveScalarField(
        ChartInformationSnapshot snapshot,
        string fieldKey,
        out string valueText,
        out IndicatorColor? semanticColor)
    {
        valueText = string.Empty;
        semanticColor = null;

        var c = snapshot.Candle;
        var s = snapshot.Specialized;

        switch (fieldKey)
        {
            case InformationFieldCatalog.Symbol:
                valueText = snapshot.Symbol ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.Date:
                valueText = c?.DateText ?? DisplayFormat.Timestamp(snapshot.Timestamp);
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.Open:
                if (s != null && !s.IsOpenVisible) return false;
                valueText = c?.OpenText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.High:
                if (s != null && !s.IsHighVisible) return false;
                valueText = c?.HighText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.Low:
                if (s != null && !s.IsLowVisible) return false;
                valueText = c?.LowText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.Close:
                if (s != null && !s.IsCloseVisible) return false;
                valueText = c?.CloseText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.Volume:
                if (s != null && !s.IsVolumeVisible) return false;
                valueText = c?.VolumeText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.Change:
                valueText = c?.YesterdayChangeText ?? string.Empty;
                if (string.IsNullOrEmpty(valueText)) return false;
                semanticColor = c!.YesterdayChangeColor;
                return true;
            case InformationFieldCatalog.Ratio:
                valueText = c?.YesterdayChangeRatioText ?? string.Empty;
                if (string.IsNullOrEmpty(valueText)) return false;
                semanticColor = c!.YesterdayChangeColor;
                return true;
            case InformationFieldCatalog.ThreeLineBreakCount:
                valueText = s?.ThreeLineBreakCountText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.KagiMove:
                valueText = s?.KagiMoveText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.ReversalPrice:
                valueText = s?.ReversalPriceText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.RenkoCount:
                valueText = s?.RenkoCountText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.UpdatePrice:
                valueText = s?.UpdatePriceText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.PointAndFigureBoxCount:
                valueText = s?.PointAndFigureBoxCountText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.ReverseWatchValue:
                valueText = s?.ReverseWatchValueText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.ReverseWatchVolumeAverage:
                valueText = s?.ReverseWatchVolumeText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.TrendReversalDate:
                valueText = s?.TrendReversalDateText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.TrendUpdateDate:
                valueText = s?.TrendUpdateDateText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            case InformationFieldCatalog.TrendDays:
                valueText = s?.TrendDaysText ?? string.Empty;
                return !string.IsNullOrEmpty(valueText);
            default:
                return false;
        }
    }

    protected override void DrawGeometry(SKCanvas canvas, ICoordinateTransform transform)
    {
        if (transform == null) return;

        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || _snapshot == null) return;

            float detailFontSize = (float)Math.Max(8.0, FontSize);
            _detailFont.Size = detailFontSize;
            _textPaint.TextSize = detailFontSize;

            Color effectiveFontColor = FontColor;
            var fontSk = new SKColor(effectiveFontColor.R, effectiveFontColor.G, effectiveFontColor.B, effectiveFontColor.A);
            var fillAlpha = (byte)Math.Clamp((int)Math.Round(FillOpacity * 255.0 / 100.0), 0, 255);
            var borderAlpha = (byte)Math.Clamp((int)Math.Round(SkiaColor.Alpha * BorderOpacity / 100.0), 0, 255);

            _bgPaint.Color = new SKColor(FillColor.R, FillColor.G, FillColor.B, fillAlpha);
            _borderPaint.Color = new SKColor(SkiaColor.Red, SkiaColor.Green, SkiaColor.Blue, borderAlpha);
            _borderPaint.StrokeWidth = (float)Thickness;

            EnsureLayoutBuilt(detailFontSize, fontSk, effectiveFontColor);

            float lineHeight = detailFontSize + LineGapY;
            float cardWidth = Math.Max(MinCardWidth, _builtMaxLineWidth + PadX * 2f);
            if (transform.CanvasWidth > 0 && cardWidth > (float)transform.CanvasWidth)
            {
                cardWidth = (float)transform.CanvasWidth;
            }
            float cardHeight = Math.Max(PadY * 2f + lineHeight, PadY * 2f + _builtLines.Count * lineHeight);

            if (Points.Count == 0)
            {
                Points.Add(transform.ScreenToChart(new global::Avalonia.Point(10, 10)));
            }

            var anchorScreen = transform.ChartToScreen(Points[0]);
            float boxX = (float)anchorScreen.X;
            float boxY = (float)anchorScreen.Y;

            var chartArea = new Rect(0, 0, transform.CanvasWidth, transform.CanvasHeight);
            bool isScreenSpace = transform is ScreenSpaceCoordinateTransform;
            if (isScreenSpace && transform.CanvasWidth > 0 && transform.CanvasHeight > 0)
            {
                var clamped = InformationRenderer.ClampCardPosition(chartArea, boxX, boxY, cardWidth, cardHeight, 0f);
                boxX = clamped.X;
                boxY = clamped.Y;
            }
            else if (ClampToViewportOnSymbolSwitch && transform.CanvasWidth > 0 && transform.CanvasHeight > 0)
            {
                bool outOfView = !float.IsFinite(boxX) || !float.IsFinite(boxY) ||
                                 boxX < 0f || boxY < 0f ||
                                 boxX + cardWidth > (float)transform.CanvasWidth ||
                                 boxY + cardHeight > (float)transform.CanvasHeight;
                if (outOfView)
                {
                    var clamped = InformationRenderer.ClampCardPosition(chartArea, boxX, boxY, cardWidth, cardHeight, 10f);
                    boxX = clamped.X;
                    boxY = clamped.Y;
                }
                else
                {
                    ClampToViewportOnSymbolSwitch = false;
                }
            }

            LastRenderedBounds = new Rect(boxX, boxY, cardWidth, cardHeight);

            var cardRect = new SKRect(boxX, boxY, boxX + cardWidth, boxY + cardHeight);
            if (fillAlpha > 0)
            {
                canvas.DrawRoundRect(cardRect, 6f, 6f, _bgPaint);
            }
            if (borderAlpha > 0 && Thickness > 0)
            {
                canvas.DrawRoundRect(cardRect, 6f, 6f, _borderPaint);
            }

            canvas.Save();
            canvas.ClipRect(cardRect);

            float baselineY = boxY + PadY + detailFontSize;
            float leftTextX = boxX + PadX;
            float rightTextX = boxX + cardWidth - PadX;

            for (int lineIdx = 0; lineIdx < _builtLines.Count; lineIdx++)
            {
                var line = _builtLines[lineIdx];
                float cursorX = leftTextX;

                for (int offset = 0; offset < line.Count; offset++)
                {
                    int tokenIdx = line.StartIndex + offset;
                    var tok = _builtTokens[tokenIdx];
                    if (tok.IsVerticalSlotRow)
                    {
                        if (tok.HasDot)
                        {
                            _itemDotPaint.Color = tok.DotColor;
                            canvas.DrawCircle(leftTextX + DotRadius, baselineY - detailFontSize * 0.35f, DotRadius, _itemDotPaint);
                        }

                        _textPaint.Color = tok.TextColor;
                        float valW = tok.ValueWidth;
                        canvas.DrawText(tok.ValueText, rightTextX - valW, baselineY, _detailFont, _textPaint);

                        float labelStartX = leftTextX + (tok.HasDot ? DotRadius * 2f + DotTextGap : 0f);
                        float maxLabelW = Math.Max(0f, (rightTextX - valW - SlotValueGap) - labelStartX);
                        string label;
                        if (tok.TextWidth <= maxLabelW)
                        {
                            label = tok.Text;
                        }
                        else
                        {
                            var cached = _truncatedLabelCache[tokenIdx];
                            if (Math.Abs(cached.MaxWidth - maxLabelW) > 0.01f)
                            {
                                cached = (maxLabelW, InformationRenderer.TruncateWithEllipsis(tok.Text, maxLabelW, _textPaint));
                                _truncatedLabelCache[tokenIdx] = cached;
                            }
                            label = cached.Label;
                        }
                        canvas.DrawText(label, labelStartX, baselineY, _detailFont, _textPaint);
                    }
                    else
                    {
                        if (tok.HasDot)
                        {
                            _itemDotPaint.Color = tok.DotColor;
                            canvas.DrawCircle(cursorX + DotRadius, baselineY - detailFontSize * 0.35f, DotRadius, _itemDotPaint);
                            cursorX += DotRadius * 2f + DotTextGap;
                        }

                        _textPaint.Color = tok.TextColor;
                        canvas.DrawText(tok.Text, cursorX, baselineY, _detailFont, _textPaint);
                        cursorX += tok.TextWidth + ItemGapX;
                    }
                }

                baselineY += lineHeight;
            }

            canvas.Restore();
        }
    }

    public override bool HitTest(global::Avalonia.Point screenPoint, ICoordinateTransform transform, double tolerance = ChartConstants.DefaultHitTestTolerance)
    {
        if (!IsVisible) return false;

        if (LastRenderedBounds.Width > 0 && LastRenderedBounds.Height > 0)
        {
            var inflated = LastRenderedBounds.Inflate(tolerance);
            if (inflated.Contains(screenPoint)) return true;
        }

        if (Points.Count > 0)
        {
            var anchor = transform.ChartToScreen(Points[0]);
            double dx = screenPoint.X - anchor.X;
            double dy = screenPoint.Y - anchor.Y;
            if (Math.Sqrt(dx * dx + dy * dy) <= tolerance + 4.0) return true;
        }

        return false;
    }

    public override void Translate(TimeSpan timeDelta, decimal priceDelta)
    {
        ClampToViewportOnSymbolSwitch = false;
        base.Translate(timeDelta, priceDelta);
    }

    /// <summary>
    /// Exports this object's state into a Core-agnostic <see cref="InformationHudSettings"/> DTO for WorkspaceSettings persistence.
    /// </summary>
    public InformationHudSettings ToHudSettings()
    {
        ChartPoint anchor = Points.Count > 0
            ? Points[0]
            : new ChartPoint(ScreenSpaceCoordinateTransform.NormalizedTimeBase, 0.02m);

        var items = new List<InformationLayoutItemRecord>(_layoutItems.Count);
        for (int i = 0; i < _layoutItems.Count; i++)
        {
            if (_layoutItems[i] != null) items.Add(_layoutItems[i].Clone());
        }

        return new InformationHudSettings
        {
            IsActive = true,
            IsPinnedToChart = IsPinnedToChart,
            AnchorTimeTicks = anchor.Time.Ticks,
            AnchorTimeKind = anchor.Time.Kind,
            AnchorPrice = anchor.Price,
            CustomName = CustomName,
            StrokeColorArgb = Color.ToUInt32(),
            Thickness = Thickness,
            FillColorArgb = _customFillColor.HasValue ? _customFillColor.Value.ToUInt32() : null,
            FillOpacity = FillOpacity,
            BorderOpacity = BorderOpacity,
            FontColorArgb = _customFontColor.HasValue ? _customFontColor.Value.ToUInt32() : null,
            FontSize = _customFontSize,
            IsVisible = IsVisible,
            IsLocked = IsLocked,
            IndicatorsSlotMode = IndicatorsSlotMode,
            DrawingsSlotMode = DrawingsSlotMode,
            LayoutItems = items
        };
    }

    /// <summary>
    /// Materializes an <see cref="InformationObject"/> from a persisted <see cref="InformationHudSettings"/> DTO.
    /// </summary>
    public static InformationObject FromHudSettings(InformationHudSettings hud)
    {
        if (hud == null) throw new ArgumentNullException(nameof(hud));

        var obj = new InformationObject
        {
            IsPinnedToChart = hud.IsPinnedToChart,
            CustomName = hud.CustomName,
            Color = hud.StrokeColorArgb != 0 ? Color.FromUInt32(hud.StrokeColorArgb) : DrawingThemeContext.DefaultColor,
            Thickness = double.IsFinite(hud.Thickness) && hud.Thickness > 0 ? hud.Thickness : 1.0,
            FillOpacity = Math.Clamp(hud.FillOpacity, 0, 100),
            BorderOpacity = Math.Clamp(hud.BorderOpacity, 0, 100),
            IsVisible = hud.IsVisible,
            IsLocked = hud.IsLocked,
            IndicatorsSlotMode = hud.IndicatorsSlotMode,
            DrawingsSlotMode = hud.DrawingsSlotMode,
            LayoutItems = hud.LayoutItems
        };

        if (hud.FillColorArgb.HasValue)
        {
            obj.FillColor = Color.FromUInt32(hud.FillColorArgb.Value);
        }
        if (hud.FontColorArgb.HasValue)
        {
            obj.FontColor = Color.FromUInt32(hud.FontColorArgb.Value);
        }
        if (hud.FontSize.HasValue && double.IsFinite(hud.FontSize.Value) && hud.FontSize.Value >= 8.0)
        {
            obj.FontSize = hud.FontSize.Value;
        }

        long safeTicks = Math.Clamp(hud.AnchorTimeTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        var kind = Enum.IsDefined(hud.AnchorTimeKind) ? hud.AnchorTimeKind : DateTimeKind.Utc;
        obj.Points.Add(new ChartPoint(new DateTime(safeTicks, kind), hud.AnchorPrice));
        return obj;
    }

    public override void Dispose()
    {
        lock (_gate.SyncRoot)
        {
            if (!_gate.TryMarkDisposed()) return;

            _bgPaint.Dispose();
            _borderPaint.Dispose();
            _textPaint.Dispose();
            _itemDotPaint.Dispose();
            _detailFont.Dispose();
        }

        GC.SuppressFinalize(this);
        base.Dispose();
    }
}

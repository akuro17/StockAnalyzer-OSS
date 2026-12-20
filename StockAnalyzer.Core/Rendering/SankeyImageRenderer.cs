using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Analysis.Sankey;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Stateless headless SkiaSharp renderer producing deterministic PNG images of Sankey diagrams.
/// Always uses a local <see cref="UnicodeChartTextPolicy"/> so CJK/Japanese labels render cleanly under both
/// <c>AiRecognitionV1</c> and <c>UserSettings</c> styles without modifying <see cref="ChartRenderProfile.CreateAiRecognitionV1"/>.
/// </summary>
public static class SankeyImageRenderer
{
    public const string WarningClampedMicroBands = "CLAMPED_MICRO_BANDS";
    public const string WarningLabelsOmittedSmallHeight = "LABELS_OMITTED_SMALL_HEIGHT";

    internal const byte RibbonAlpha = 0x66;
    internal const double MinSideLabelPadPx = 64.0;
    internal const double MaxSideLabelPadPx = 160.0;
    internal const double SideLabelPadRatio = 0.16;
    internal const double LabelGapPx = 6.0;
    internal const double MinLabelNodeHeightPx = 12.0;
    internal const double MinFlipSpacePx = 24.0;
    private const float LabelBackdropPadX = 3f;
    private const float LabelBackdropPadY = 1.5f;
    private const float LabelBackdropCornerRadius = 2f;
    private const float HeaderTitleFontSizePx = 13f;
    private const double MicroExpandEpsilonPx = 1e-9;
    private const double WcagMidLuminanceThreshold = 0.179;
    private const uint DarkNeutralLinkRgb = 0xFF607D8B;
    private const uint LightNeutralLinkRgb = 0xFF90A4AE;
    private const uint HighContrastDarkTextRgb = 0xFF111111;
    private const uint HighContrastLightTextRgb = 0xFFF5F5F5;

    /// <summary>
    /// Renders a decomposed Sankey snapshot to a lossless RGBA8888 PNG byte array.
    /// </summary>
    public static SankeyImageResult Render(
        in SankeyImageRequest request,
        ChartRenderProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request.Nodes);
        ArgumentNullException.ThrowIfNull(request.Edges);
        ArgumentNullException.ThrowIfNull(request.NodeMetaById);
        ArgumentNullException.ThrowIfNull(request.Options);

        cancellationToken.ThrowIfCancellationRequested();

        SankeyRenderOptions options = request.Options;
        int widthPx = options.WidthPx;
        int heightPx = options.HeightPx;
        if (widthPx < AiChartImageStyle.MinImageWidthPx || heightPx < AiChartImageStyle.MinImageHeightPx)
        {
            throw new SankeyRenderException(
                SankeyLayoutStatus.Invalid,
                SankeyLayoutError.InvalidViewport,
                $"Image dimensions ({widthPx}x{heightPx}) must be at least {AiChartImageStyle.MinImageWidthPx}x{AiChartImageStyle.MinImageHeightPx}.");
        }

        int nodeCount = request.Nodes.Count;
        int edgeCount = request.Edges.Count;
        if (nodeCount == 0 || edgeCount == 0)
        {
            throw new SankeyRenderException(
                SankeyLayoutStatus.NoPositiveFlow,
                SankeyLayoutError.None,
                "Sankey graph has no positive flow to render.");
        }

        double margin = SankeyConstants.MarginDip;
        double headerH = profile.HeaderHeightPx;
        double sideLabelPad = Math.Min(MaxSideLabelPadPx, Math.Max(MinSideLabelPadPx, SideLabelPadRatio * widthPx));
        double plotX = margin + sideLabelPad;
        double plotW = widthPx - (2.0 * (margin + sideLabelPad));
        double plotY = headerH + margin;
        double plotH = heightPx - headerH - (2.0 * margin);

        int layerCount = request.LayerCount;
        double requiredPlotW = (layerCount * options.NodeWidthPx) + ((layerCount - 1) * SankeyConstants.MinColumnSpacingDip);
        if (plotW < requiredPlotW)
        {
            double minImageWidth = Math.Ceiling(requiredPlotW + (2.0 * (margin + MinSideLabelPadPx)));
            throw new SankeyRenderException(
                SankeyLayoutStatus.Invalid,
                SankeyLayoutError.InsufficientViewport,
                $"Plot width ({plotW:0.##} px) is insufficient for {layerCount} layers (requires >= {requiredPlotW:0.##} px; suggested width >= {minImageWidth:0}).");
        }

        SankeyNodeValue[] rentedNodes = ArrayPool<SankeyNodeValue>.Shared.Rent(nodeCount);
        SankeyEdgeValue[] rentedEdges = ArrayPool<SankeyEdgeValue>.Shared.Rent(edgeCount);
        SankeyNodeGeometry[] rentedNodeGeoms = ArrayPool<SankeyNodeGeometry>.Shared.Rent(nodeCount);
        SankeyBandGeometry[] rentedBandGeoms = ArrayPool<SankeyBandGeometry>.Shared.Rent(edgeCount);

        try
        {
            for (int i = 0; i < nodeCount; i++)
            {
                rentedNodes[i] = request.Nodes[i];
            }

            for (int i = 0; i < edgeCount; i++)
            {
                rentedEdges[i] = request.Edges[i];
            }

            SankeyLayoutOptions? layoutOptions = new SankeyLayoutOptions(
                NodeWidthDip: options.NodeWidthPx,
                LayerNodeSpacingDip: options.NodePaddingPx,
                MarginLeftDip: plotX,
                MarginRightDip: margin + sideLabelPad,
                MarginTopDip: plotY,
                MarginBottomDip: margin,
                MinColumnSpacingDip: SankeyConstants.MinColumnSpacingDip);

            var viewport = new SankeyViewport(widthPx, heightPx);
            SankeyLayoutResult layoutResult;
            using (var workspace = new SankeyLayoutWorkspace())
            {
                SankeyLayoutEngine.Layout(
                    rentedNodes.AsSpan(0, nodeCount),
                    rentedEdges.AsSpan(0, edgeCount),
                    in viewport,
                    rentedNodeGeoms.AsSpan(0, nodeCount),
                    rentedBandGeoms.AsSpan(0, edgeCount),
                    workspace,
                    out layoutResult,
                    in layoutOptions);
            }

            if (layoutResult.Status != SankeyLayoutStatus.Ready)
            {
                throw new SankeyRenderException(
                    layoutResult.Status,
                    layoutResult.Error,
                    $"Sankey layout failed with status={layoutResult.Status}, error={layoutResult.Error}.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            var warnings = new List<string>();
            int clampedBandCount = 0;
            int omittedLabelCount = 0;

            var nodeGeomById = new Dictionary<int, SankeyNodeGeometry>(layoutResult.NodeCount);
            for (int i = 0; i < layoutResult.NodeCount; i++)
            {
                SankeyNodeGeometry g = rentedNodeGeoms[i];
                nodeGeomById[g.NodeId] = g;
            }

            var nodeValueById = new Dictionary<int, SankeyNodeValue>(nodeCount);
            for (int i = 0; i < nodeCount; i++)
            {
                nodeValueById[rentedNodes[i].Id] = rentedNodes[i];
            }

            // Map each logical edge ID to its original real source/target endpoints (preserves color across dummy segments).
            var logicalEndpoints = new Dictionary<int, (int SourceId, int TargetId, decimal Weight, double WidthPx)>();
            for (int i = 0; i < edgeCount; i++)
            {
                SankeyEdgeValue edge = rentedEdges[i];
                int origEdgeId = SankeyConstants.GetOriginalEdgeId(edge.Id);
                bool hasExisting = logicalEndpoints.TryGetValue(origEdgeId, out var existing);
                int srcId = hasExisting ? existing.SourceId : edge.SourceId;
                int tgtId = hasExisting ? existing.TargetId : edge.TargetId;
                double wPx = hasExisting ? existing.WidthPx : rentedBandGeoms[i].WidthDip;

                if (!SankeyConstants.IsDummyNode(edge.SourceId))
                {
                    srcId = edge.SourceId;
                }

                if (!SankeyConstants.IsDummyNode(edge.TargetId))
                {
                    tgtId = edge.TargetId;
                }

                logicalEndpoints[origEdgeId] = (srcId, tgtId, edge.Weight, wPx);
            }

            // Always use a Sankey-local Unicode text policy (Gap 1: preserves CJK labels under AiRecognitionV1 too).
            using var textPolicy = new UnicodeChartTextPolicy(
                new SkiaSystemFontResolver(),
                options.PreferredFontFamily,
                ownsResolver: true);

            ChartRenderPalette palette = profile.Palette;
            var imageInfo = new SKImageInfo(widthPx, heightPx, SKColorType.Rgba8888, SKAlphaType.Premul);
            using SKSurface surface = SKSurface.Create(imageInfo)
                ?? throw new InvalidOperationException("SkiaSharp could not create the Sankey image surface.");
            SKCanvas canvas = surface.Canvas;

            // Layer 0: Background (skipped if fully transparent)
            if (!palette.IsTransparentBackground)
            {
                canvas.Clear(palette.Background.ToSKColor());
            }
            else
            {
                canvas.Clear(SKColors.Transparent);
            }

            // Layer 1: Optional Header
            if (profile.HeaderHeightPx > 0)
            {
                DrawHeader(canvas, widthPx, profile.HeaderHeightPx, palette, textPolicy, options.Title);
            }

            // Layer 2: Ribbon bands in ascending EdgeId order (rentedEdges are sorted by EdgeId from Analyze)
            using (var bandPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true })
            using (var bandPath = new SKPath())
            {
                for (int i = 0; i < layoutResult.BandCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    SankeyEdgeValue edge = rentedEdges[i];
                    SankeyBandGeometry band = rentedBandGeoms[i];
                    if (!nodeGeomById.TryGetValue(edge.SourceId, out SankeyNodeGeometry srcGeom) ||
                        !nodeGeomById.TryGetValue(edge.TargetId, out SankeyNodeGeometry tgtGeom))
                    {
                        continue;
                    }

                    (double a, double b, double c, double d, bool expanded) = ClampMicroBandEndpoints(
                        band.WidthDip,
                        options.MinVisibleBandWidthPx,
                        band.Upper.P0.Y,
                        band.Upper.P3.Y,
                        srcGeom.Y0,
                        srcGeom.Y1,
                        tgtGeom.Y0,
                        tgtGeom.Y1);

                    if (expanded)
                    {
                        clampedBandCount++;
                    }

                    float x0 = (float)band.Upper.P0.X;
                    float x1 = (float)band.Upper.P3.X;
                    float xm = x0 + (0.5f * (x1 - x0));

                    bandPath.Reset();
                    bandPath.MoveTo(x0, (float)a);
                    bandPath.CubicTo(xm, (float)a, xm, (float)c, x1, (float)c);
                    bandPath.LineTo(x1, (float)d);
                    bandPath.CubicTo(xm, (float)d, xm, (float)b, x0, (float)b);
                    bandPath.Close();

                    int origEdgeId = SankeyConstants.GetOriginalEdgeId(edge.Id);
                    var endpoints = logicalEndpoints[origEdgeId];
                    uint linkArgb = ResolveLinkColorArgb(
                        origEdgeId,
                        endpoints.SourceId,
                        endpoints.TargetId,
                        request.EdgeColorArgbById,
                        request.NodeMetaById,
                        options.LinkColorMode,
                        palette.IsDark);

                    bandPaint.Color = WithAlpha(ToSKColor(linkArgb), RibbonAlpha);
                    canvas.DrawPath(bandPath, bandPaint);
                }
            }

            if (clampedBandCount > 0)
            {
                AddWarningOnce(warnings, WarningClampedMicroBands);
            }

            // Layer 3: Real node rectangles (pixel-snapped, IsAntialias = false) + 1 px border
            using (var nodeFill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false })
            using (var nodeBorder = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                IsAntialias = false,
                Color = palette.Border.ToSKColor(),
            })
            {
                for (int i = 0; i < layoutResult.NodeCount; i++)
                {
                    SankeyNodeGeometry geom = rentedNodeGeoms[i];
                    if (SankeyConstants.IsDummyNode(geom.NodeId))
                    {
                        continue;
                    }

                    uint nodeColor = ResolveNodeColorArgb(geom.NodeId, request.NodeMetaById, palette.IsDark);
                    float left = (float)Math.Round(geom.X0);
                    float top = (float)Math.Round(geom.Y0);
                    float right = (float)Math.Round(geom.X1);
                    float bottom = (float)Math.Round(geom.Y1);
                    if (right <= left) right = left + 1f;
                    if (bottom <= top) bottom = top + 1f;

                    var rect = new SKRect(left, top, right, bottom);
                    nodeFill.Color = ToSKColor(nodeColor);
                    canvas.DrawRect(rect, nodeFill);
                    canvas.DrawRect(rect.Left + 0.5f, rect.Top + 0.5f, rect.Width - 1f, rect.Height - 1f, nodeBorder);
                }
            }

            // Layer 4: Real node labels via Sankey-local UnicodeChartTextPolicy
            SKColor labelColor = ResolveAccessibleTextColor(palette);
            float fontSizePx = AiChartImageStyle.FontSizePx;
            float plotRight = (float)(plotX + plotW);
            float imageRightEdge = (float)(widthPx - margin);
            float imageLeftEdge = (float)margin;

            int realNodeCount = 0;
            decimal totalSourceFlow = 0m;
            decimal totalSinkFlow = 0m;
            var renderedNodes = new List<SankeyRenderedNode>(nodeCount);
            using var backdropPaint = layerCount > 2
                ? new SKPaint
                {
                    Style = SKPaintStyle.Fill,
                    IsAntialias = true,
                    Color = palette.LegendFill.ToSKColor(),
                }
                : null;

            for (int i = 0; i < layoutResult.NodeCount; i++)
            {
                SankeyNodeGeometry geom = rentedNodeGeoms[i];
                if (SankeyConstants.IsDummyNode(geom.NodeId))
                {
                    continue;
                }

                realNodeCount++;
                SankeyNodeValue nodeVal = nodeValueById[geom.NodeId];
                if (nodeVal.Incoming == 0m)
                {
                    totalSourceFlow = checked(totalSourceFlow + nodeVal.Outgoing);
                }

                if (nodeVal.Outgoing == 0m)
                {
                    totalSinkFlow = checked(totalSinkFlow + nodeVal.Incoming);
                }

                SankeyNodeMeta meta = request.NodeMetaById.TryGetValue(geom.NodeId, out SankeyNodeMeta found)
                    ? found
                    : new SankeyNodeMeta(
                        geom.NodeId.ToString(CultureInfo.InvariantCulture),
                        geom.NodeId.ToString(CultureInfo.InvariantCulture),
                        ResolveNodeColorArgb(geom.NodeId, request.NodeMetaById, palette.IsDark));

                string colorHex = ToRgbHex(meta.ColorArgb);
                renderedNodes.Add(new SankeyRenderedNode(
                    Id: meta.Id,
                    Label: meta.Label,
                    Layer: nodeVal.Layer,
                    Order: nodeVal.Order,
                    Incoming: nodeVal.Incoming,
                    Outgoing: nodeVal.Outgoing,
                    Capacity: nodeVal.Capacity,
                    Balance: nodeVal.Balance,
                    X0: geom.X0,
                    Y0: geom.Y0,
                    X1: geom.X1,
                    Y1: geom.Y1,
                    ColorHex: colorHex));

                if (geom.Height < MinLabelNodeHeightPx)
                {
                    omittedLabelCount++;
                    continue;
                }

                string rawText = options.ShowValues
                    ? $"{meta.Label} ({FormatFlowValue(nodeVal.Capacity)})"
                    : meta.Label;
                rawText = textPolicy.Sanitize(rawText);
                if (rawText.Length == 0)
                {
                    continue;
                }

                float baselineY = (float)(geom.Y0 + (geom.Height * 0.5) + (fontSizePx * AiChartImageStyle.TextCentreRatio));
                float textWidth = textPolicy.MeasureText(rawText, fontSizePx);

                bool drawOnLeft;
                float maxAvailWidth;
                if (nodeVal.Layer == 0)
                {
                    double leftSpace = geom.X0 - LabelGapPx - imageLeftEdge;
                    if (leftSpace >= MinFlipSpacePx)
                    {
                        drawOnLeft = true;
                        maxAvailWidth = (float)leftSpace;
                    }
                    else
                    {
                        drawOnLeft = false;
                        maxAvailWidth = Math.Max(0f, imageRightEdge - (float)(geom.X1 + LabelGapPx));
                    }
                }
                else if (nodeVal.Layer >= layerCount - 1)
                {
                    drawOnLeft = false;
                    maxAvailWidth = Math.Max(0f, imageRightEdge - (float)(geom.X1 + LabelGapPx));
                }
                else
                {
                    double rightInsidePlot = plotRight - (geom.X1 + LabelGapPx);
                    if (textWidth <= rightInsidePlot || rightInsidePlot >= (geom.X0 - LabelGapPx - plotX))
                    {
                        drawOnLeft = false;
                        maxAvailWidth = Math.Max(0f, imageRightEdge - (float)(geom.X1 + LabelGapPx));
                    }
                    else
                    {
                        drawOnLeft = true;
                        maxAvailWidth = Math.Max(0f, (float)(geom.X0 - LabelGapPx - imageLeftEdge));
                    }
                }

                string drawn = textPolicy.TruncateWithEllipsis(rawText, fontSizePx, maxAvailWidth);
                if (drawn.Length == 0)
                {
                    omittedLabelCount++;
                    continue;
                }

                float drawnWidth = textPolicy.MeasureText(drawn, fontSizePx);
                float drawX = drawOnLeft
                    ? (float)(geom.X0 - LabelGapPx) - drawnWidth
                    : (float)(geom.X1 + LabelGapPx);

                // For interior layers (0 < layer < layerCount - 1), draw a subtle backdrop reusing
                // palette.LegendFill so labels stay legible when crossing ribbons (e.g., terminal nodes
                // before the final layer).
                if (backdropPaint is not null && nodeVal.Layer > 0 && nodeVal.Layer < layerCount - 1)
                {
                    float centerY = (float)(geom.Y0 + (geom.Height * 0.5));
                    var backdropRect = new SKRect(
                        drawX - LabelBackdropPadX,
                        centerY - (fontSizePx * 0.5f) - LabelBackdropPadY,
                        drawX + drawnWidth + LabelBackdropPadX,
                        centerY + (fontSizePx * 0.5f) + LabelBackdropPadY);
                    canvas.DrawRoundRect(backdropRect, LabelBackdropCornerRadius, LabelBackdropCornerRadius, backdropPaint);
                }

                textPolicy.DrawText(canvas, drawn, drawX, baselineY, fontSizePx, labelColor);
            }

            if (omittedLabelCount > 0)
            {
                AddWarningOnce(warnings, WarningLabelsOmittedSmallHeight);
            }

            // Build logical link list sorted by original EdgeId ascending
            var sortedOrigEdgeIds = new List<int>(logicalEndpoints.Keys);
            sortedOrigEdgeIds.Sort();
            var renderedLinks = new List<SankeyRenderedLink>(sortedOrigEdgeIds.Count);
            foreach (int origEdgeId in sortedOrigEdgeIds)
            {
                var ep = logicalEndpoints[origEdgeId];
                string srcLabelId = request.NodeMetaById.TryGetValue(ep.SourceId, out SankeyNodeMeta sm)
                    ? sm.Id
                    : ep.SourceId.ToString(CultureInfo.InvariantCulture);
                string tgtLabelId = request.NodeMetaById.TryGetValue(ep.TargetId, out SankeyNodeMeta tm)
                    ? tm.Id
                    : ep.TargetId.ToString(CultureInfo.InvariantCulture);
                uint linkArgb = ResolveLinkColorArgb(
                    origEdgeId,
                    ep.SourceId,
                    ep.TargetId,
                    request.EdgeColorArgbById,
                    request.NodeMetaById,
                    options.LinkColorMode,
                    palette.IsDark);

                renderedLinks.Add(new SankeyRenderedLink(
                    Source: srcLabelId,
                    Target: tgtLabelId,
                    Value: ep.Weight,
                    WidthPx: ep.WidthPx,
                    ColorHex: ToRgbHex(linkArgb)));
            }

            byte[] png = EncodeSurfaceToPng(surface);

            return new SankeyImageResult(
                Png: png,
                WidthPx: widthPx,
                HeightPx: heightPx,
                NodeCount: realNodeCount,
                LinkCount: renderedLinks.Count,
                LayerCount: layerCount,
                DummyNodeCount: request.DummyNodeCount,
                ClampedBandCount: clampedBandCount,
                OmittedLabelCount: omittedLabelCount,
                TotalSourceFlow: totalSourceFlow,
                TotalSinkFlow: totalSinkFlow,
                Warnings: warnings,
                RenderedNodes: renderedNodes,
                RenderedLinks: renderedLinks);
        }
        finally
        {
            ArrayPool<SankeyNodeValue>.Shared.Return(rentedNodes);
            ArrayPool<SankeyEdgeValue>.Shared.Return(rentedEdges);
            ArrayPool<SankeyNodeGeometry>.Shared.Return(rentedNodeGeoms);
            ArrayPool<SankeyBandGeometry>.Shared.Return(rentedBandGeoms);
        }
    }

    /// <summary>
    /// Computes clamped micro-band endpoints strictly contained inside both endpoint node vertical bounds <c>[y0, y1]</c>.
    /// Expands downward first, then allocates any remaining deficit upward.
    /// </summary>
    internal static (double A, double B, double C, double D, bool Expanded) ClampMicroBandEndpoints(
        double nominalWidth,
        double minVisibleBandWidthPx,
        double srcTop,
        double tgtTop,
        double srcNodeY0,
        double srcNodeY1,
        double tgtNodeY0,
        double tgtNodeY1)
    {
        double a = srcTop;
        double b = srcTop + nominalWidth;
        double c = tgtTop;
        double d = tgtTop + nominalWidth;

        double srcHeight = Math.Max(0.0, srcNodeY1 - srcNodeY0);
        double tgtHeight = Math.Max(0.0, tgtNodeY1 - tgtNodeY0);
        double desired = Math.Min(Math.Max(nominalWidth, minVisibleBandWidthPx), Math.Min(srcHeight, tgtHeight));
        double delta = Math.Max(0.0, desired - nominalWidth);

        bool expanded = false;
        if (delta > MicroExpandEpsilonPx)
        {
            double srcDown = Math.Min(delta, Math.Max(0.0, srcNodeY1 - b));
            double srcUp = Math.Min(delta - srcDown, Math.Max(0.0, a - srcNodeY0));
            a -= srcUp;
            b += srcDown;

            double tgtDown = Math.Min(delta, Math.Max(0.0, tgtNodeY1 - d));
            double tgtUp = Math.Min(delta - tgtDown, Math.Max(0.0, c - tgtNodeY0));
            c -= tgtUp;
            d += tgtDown;

            expanded = srcDown > MicroExpandEpsilonPx
                || srcUp > MicroExpandEpsilonPx
                || tgtDown > MicroExpandEpsilonPx
                || tgtUp > MicroExpandEpsilonPx;
        }

        // Guard against floating-point rounding drift at node boundaries.
        a = Math.Clamp(a, srcNodeY0, srcNodeY1);
        b = Math.Clamp(b, a, srcNodeY1);
        c = Math.Clamp(c, tgtNodeY0, tgtNodeY1);
        d = Math.Clamp(d, c, tgtNodeY1);

        return (a, b, c, d, expanded);
    }

    /// <summary>
    /// Computes WCAG 2.1 linearized sRGB relative luminance in <c>[0, 1]</c> via <see cref="WcagColorContrast"/>.
    /// Separate from <c>IndicatorColor.Luma()</c>.
    /// </summary>
    internal static double ComputeRelativeLuminance(IndicatorColor color)
        => WcagColorContrast.RelativeLuminance(color);

    /// <summary>
    /// Computes the WCAG 2.1 contrast ratio in <c>[1, 21]</c> via <see cref="WcagColorContrast"/>.
    /// </summary>
    internal static double ComputeContrastRatio(IndicatorColor a, IndicatorColor b)
        => WcagColorContrast.ContrastRatio(a, b);

    private static SKColor ResolveAccessibleTextColor(ChartRenderPalette palette)
    {
        if (palette.IsTransparentBackground)
        {
            return palette.Text.ToSKColor();
        }

        double ratio = ComputeContrastRatio(palette.Text, palette.Background);
        if (ratio >= WcagColorContrast.MinimumAaNormalTextRatio)
        {
            return palette.Text.ToSKColor();
        }

        double bgLum = ComputeRelativeLuminance(palette.Background);
        return ToSKColor(bgLum > WcagMidLuminanceThreshold ? HighContrastDarkTextRgb : HighContrastLightTextRgb);
    }

    private static void DrawHeader(
        SKCanvas canvas,
        int widthPx,
        int headerHeightPx,
        ChartRenderPalette palette,
        IChartTextPolicy textPolicy,
        string? title)
    {
        using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false };
        if (palette.HeaderBackground.A > 0)
        {
            fill.Color = palette.HeaderBackground.ToSKColor();
            canvas.DrawRect(0, 0, widthPx, headerHeightPx, fill);
        }

        fill.Color = palette.HeaderBorder.ToSKColor();
        canvas.DrawRect(0, headerHeightPx - 1, widthPx, 1, fill);

        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        string cleaned = textPolicy.Sanitize(title).Trim();
        if (cleaned.Length == 0)
        {
            return;
        }

        float leftX = AiChartImageStyle.MarginLeftPx;
        float maxWidth = Math.Max(0f, widthPx - (2f * leftX));
        string drawn = textPolicy.TruncateWithEllipsis(cleaned, HeaderTitleFontSizePx, maxWidth, bold: true);
        if (drawn.Length == 0)
        {
            return;
        }

        float baselineY = (headerHeightPx * 0.5f) + (HeaderTitleFontSizePx * AiChartImageStyle.TextCentreRatio);
        textPolicy.DrawText(canvas, drawn, leftX, baselineY, HeaderTitleFontSizePx, palette.HeaderPrimaryText.ToSKColor(), bold: true);
    }

    private static uint ResolveNodeColorArgb(int nodeId, IReadOnlyDictionary<int, SankeyNodeMeta> metaById, bool isDark)
    {
        if (metaById.TryGetValue(nodeId, out SankeyNodeMeta meta))
        {
            return meta.ColorArgb;
        }

        IndicatorColor fallback = ChartColorPalette.Get(Math.Abs(nodeId), isDark);
        return ToArgb(fallback);
    }

    private static uint ResolveLinkColorArgb(
        int origEdgeId,
        int srcNodeId,
        int tgtNodeId,
        IReadOnlyDictionary<int, uint>? edgeColorById,
        IReadOnlyDictionary<int, SankeyNodeMeta> metaById,
        SankeyLinkColorMode colorMode,
        bool isDark)
    {
        if (edgeColorById is not null && edgeColorById.TryGetValue(origEdgeId, out uint explicitArgb))
        {
            return explicitArgb;
        }

        return colorMode switch
        {
            SankeyLinkColorMode.Target => ResolveNodeColorArgb(tgtNodeId, metaById, isDark),
            SankeyLinkColorMode.Neutral => isDark ? DarkNeutralLinkRgb : LightNeutralLinkRgb,
            _ => ResolveNodeColorArgb(srcNodeId, metaById, isDark),
        };
    }

    private static string FormatFlowValue(decimal value)
    {
        decimal abs = Math.Abs(value);
        foreach ((decimal unit, string suffix) in AiChartImageStyle.VolumeUnits)
        {
            if (abs >= unit)
            {
                return (value / unit).ToString(AiChartImageStyle.VolumeScaledFormat, CultureInfo.InvariantCulture) + suffix;
            }
        }

        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static SKColor ToSKColor(uint argb)
        => new(
            red: (byte)((argb >> 16) & 0xFF),
            green: (byte)((argb >> 8) & 0xFF),
            blue: (byte)(argb & 0xFF),
            alpha: (byte)((argb >> 24) & 0xFF));

    private static SKColor WithAlpha(SKColor color, byte alpha)
        => new(color.Red, color.Green, color.Blue, alpha);

    private static uint ToArgb(IndicatorColor color)
        => ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private static string ToRgbHex(uint argb)
        => IndicatorColor.FromUInt(argb).ToHexString();

    private static void AddWarningOnce(List<string> warnings, string code)
    {
        for (int i = 0; i < warnings.Count; i++)
        {
            if (string.Equals(warnings[i], code, StringComparison.Ordinal))
            {
                return;
            }
        }

        warnings.Add(code);
    }

    private static byte[] EncodeSurfaceToPng(SKSurface surface)
    {
        using SKImage image = surface.Snapshot()
            ?? throw new InvalidOperationException("SkiaSharp could not snapshot the rendered Sankey surface.");
        using SKData data = image.Encode(SKEncodedImageFormat.Png, AiChartImageStyle.PngQuality)
            ?? throw new InvalidOperationException("SkiaSharp could not encode the rendered Sankey image as PNG.");
        return data.ToArray();
    }
}

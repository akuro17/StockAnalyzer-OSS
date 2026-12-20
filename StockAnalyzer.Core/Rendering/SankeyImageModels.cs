using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Analysis.Sankey;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Color assignment strategy for Sankey ribbon bands when no explicit per-link color override is applied.
/// </summary>
public enum SankeyLinkColorMode
{
    Source,
    Target,
    Neutral
}

/// <summary>
/// Display metadata mapped to a dense integer node ID in <see cref="SankeyImageRequest"/>.
/// </summary>
public readonly record struct SankeyNodeMeta(
    string Id,
    string Label,
    uint ColorArgb);

/// <summary>
/// Rendering options for headless SkiaSharp Sankey PNG generation.
/// </summary>
public sealed record SankeyRenderOptions(
    int WidthPx = 1200,
    int HeightPx = 800,
    string? Title = null,
    string? PreferredFontFamily = null,
    bool ShowValues = true,
    SankeyLinkColorMode LinkColorMode = SankeyLinkColorMode.Source,
    double NodeWidthPx = SankeyConstants.NodeWidthDip,
    double NodePaddingPx = SankeyConstants.LayerNodeSpacingDip,
    double MinVisibleBandWidthPx = SankeyConstants.MinVisibleBandWidthDip,
    bool IncludeCoordinates = false);

/// <summary>
/// Input bundle for <see cref="SankeyImageRenderer.Render"/>.
/// </summary>
public sealed record SankeyImageRequest(
    IReadOnlyList<SankeyNodeValue> Nodes,
    IReadOnlyList<SankeyEdgeValue> Edges,
    IReadOnlyDictionary<int, SankeyNodeMeta> NodeMetaById,
    SankeyRenderOptions Options,
    int LayerCount,
    int DummyNodeCount,
    IReadOnlyDictionary<int, uint>? EdgeColorArgbById = null);

/// <summary>
/// Rendered coordinate and exact flow summary for a single real Sankey node.
/// </summary>
public readonly record struct SankeyRenderedNode(
    string Id,
    string Label,
    int Layer,
    int Order,
    decimal Incoming,
    decimal Outgoing,
    decimal Capacity,
    decimal Balance,
    double X0,
    double Y0,
    double X1,
    double Y1,
    string ColorHex);

/// <summary>
/// Rendered width and exact flow summary for a single logical Sankey link.
/// </summary>
public readonly record struct SankeyRenderedLink(
    string Source,
    string Target,
    decimal Value,
    double WidthPx,
    string ColorHex);

/// <summary>
/// Output of <see cref="SankeyImageRenderer.Render"/>: lossless PNG bytes and layout/diagnostic metadata.
/// </summary>
public sealed record SankeyImageResult(
    byte[] Png,
    int WidthPx,
    int HeightPx,
    int NodeCount,
    int LinkCount,
    int LayerCount,
    int DummyNodeCount,
    int ClampedBandCount,
    int OmittedLabelCount,
    decimal TotalSourceFlow,
    decimal TotalSinkFlow,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<SankeyRenderedNode> RenderedNodes,
    IReadOnlyList<SankeyRenderedLink> RenderedLinks);

/// <summary>
/// Exception thrown by <see cref="SankeyImageRenderer.Render"/> when layout fails.
/// </summary>
public sealed class SankeyRenderException : Exception
{
    public SankeyRenderException(SankeyLayoutStatus status, SankeyLayoutError error, string message)
        : base(message)
    {
        Status = status;
        Error = error;
    }

    public SankeyLayoutStatus Status { get; }
    public SankeyLayoutError Error { get; }
}

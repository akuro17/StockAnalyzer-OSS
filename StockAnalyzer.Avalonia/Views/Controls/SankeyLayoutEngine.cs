using System;
using System.Buffers;
using StockAnalyzer.Core.Analysis.Sankey;
using CoreSankey = StockAnalyzer.Core.Analysis.Sankey;

namespace StockAnalyzer.Avalonia.Views.Controls;

/// <summary>
/// Compatibility forwarding wrapper delegating to <see cref="CoreSankey.SankeyLayoutEngine"/>.
/// </summary>
public static class SankeyLayoutEngine
{
    /// <summary>
    /// Computes the visual geometry for a valid Sankey decomposition snapshot into caller-owned buffers.
    /// </summary>
    public static void Layout(
        ReadOnlySpan<SankeyNodeValue> nodes,
        ReadOnlySpan<SankeyEdgeValue> edges,
        in SankeyViewport viewport,
        Span<SankeyNodeGeometry> nodeOutput,
        Span<SankeyBandGeometry> bandOutput,
        SankeyLayoutWorkspace workspace,
        out SankeyLayoutResult result)
        => Layout(nodes, edges, in viewport, nodeOutput, bandOutput, workspace, out result, options: null);

    /// <summary>
    /// Computes the visual geometry for a valid Sankey decomposition snapshot into caller-owned buffers with optional layout parameter overrides.
    /// </summary>
    public static void Layout(
        ReadOnlySpan<SankeyNodeValue> nodes,
        ReadOnlySpan<SankeyEdgeValue> edges,
        in SankeyViewport viewport,
        Span<SankeyNodeGeometry> nodeOutput,
        Span<SankeyBandGeometry> bandOutput,
        SankeyLayoutWorkspace workspace,
        out SankeyLayoutResult result,
        in SankeyLayoutOptions? options)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        CoreSankey.SankeyNodeGeometry[] coreNodes = nodeOutput.Length > 0
            ? ArrayPool<CoreSankey.SankeyNodeGeometry>.Shared.Rent(nodeOutput.Length)
            : Array.Empty<CoreSankey.SankeyNodeGeometry>();
        CoreSankey.SankeyBandGeometry[] coreBands = bandOutput.Length > 0
            ? ArrayPool<CoreSankey.SankeyBandGeometry>.Shared.Rent(bandOutput.Length)
            : Array.Empty<CoreSankey.SankeyBandGeometry>();

        try
        {
            var coreViewport = viewport.ToCore();
            CoreSankey.SankeyLayoutEngine.Layout(
                nodes,
                edges,
                in coreViewport,
                coreNodes.AsSpan(0, nodeOutput.Length),
                coreBands.AsSpan(0, bandOutput.Length),
                workspace.Inner,
                out CoreSankey.SankeyLayoutResult coreResult,
                in options);

            for (int i = 0; i < coreResult.NodeCount; i++)
            {
                nodeOutput[i] = SankeyNodeGeometry.FromCore(coreNodes[i]);
            }

            for (int i = 0; i < coreResult.BandCount; i++)
            {
                bandOutput[i] = SankeyBandGeometry.FromCore(coreBands[i]);
            }

            result = SankeyLayoutResult.FromCore(coreResult);
        }
        finally
        {
            if (coreNodes.Length > 0)
            {
                ArrayPool<CoreSankey.SankeyNodeGeometry>.Shared.Return(coreNodes);
            }

            if (coreBands.Length > 0)
            {
                ArrayPool<CoreSankey.SankeyBandGeometry>.Shared.Return(coreBands);
            }
        }
    }
}

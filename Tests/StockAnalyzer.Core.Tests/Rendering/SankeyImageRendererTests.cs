using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using SkiaSharp;
using StockAnalyzer.Core.Analysis.Sankey;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class SankeyImageRendererTests
{
    private static readonly SankeyMeasure TestMeasure = new(
        SankeyMeasureKind.Amount,
        "JPY",
        SankeyProvenance.Observed,
        "unit_test_v1");

    private static (SankeyNodeValue[] Nodes, SankeyEdgeValue[] Edges, int LayerCount, int DummyCount) Decompose(
        SankeyNode[] rawNodes,
        SankeyEdge[] rawEdges)
    {
        var routedNodes = new SankeyNode[SankeyConstants.MaxNodes];
        var routedEdges = new SankeyEdge[SankeyConstants.MaxEdges];
        SankeySkipLinkRouter.Route(rawNodes, rawEdges, routedNodes, routedEdges, out var routing);
        Assert.True(routing.Status is SankeyRoutingStatus.Success or SankeyRoutingStatus.NoSkipLinks,
            $"Unexpected routing status: {routing.Status}");

        var nodeOut = new SankeyNodeValue[routing.NodeCount];
        var edgeOut = new SankeyEdgeValue[routing.EdgeCount];
        using var ws = new SankeyLayoutWorkspace();
        using var decompWs = new SankeyWorkspace();
        SankeyDecompositionEngine.Analyze(
            routedNodes.AsSpan(0, routing.NodeCount),
            routedEdges.AsSpan(0, routing.EdgeCount),
            in TestMeasure,
            nodeOut,
            edgeOut,
            decompWs,
            out var runResult);

        Assert.Equal(SankeyStatus.Success, runResult.Status);
        return (nodeOut, edgeOut, runResult.LayerCount, routing.DummyNodeCount);
    }

    private static Dictionary<int, SankeyNodeMeta> BuildMeta(params (int Id, string Key, string Label, uint Argb)[] items)
    {
        var dict = new Dictionary<int, SankeyNodeMeta>(items.Length);
        foreach (var item in items)
        {
            dict[item.Id] = new SankeyNodeMeta(item.Key, item.Label, item.Argb);
        }

        return dict;
    }

    [Fact]
    public void Render_AiRecognitionV1_ProducesDeterministicPngWithValidDimensions()
    {
        var (nodes, edges, layers, dummies) = Decompose(
            new[] { new SankeyNode(0), new SankeyNode(1), new SankeyNode(2) },
            new[] { new SankeyEdge(0, 0, 1, 70m), new SankeyEdge(1, 0, 2, 30m) });

        var meta = BuildMeta(
            (0, "rev", "Revenue", 0xFF185FA5),
            (1, "cogs", "COGS", 0xFF0F6E56),
            (2, "profit", "Profit", 0xFF854F0B));

        var request = new SankeyImageRequest(
            nodes,
            edges,
            meta,
            new SankeyRenderOptions(WidthPx: 640, HeightPx: 400, ShowValues: true),
            layers,
            dummies);

        using var profile = ChartRenderProfile.CreateAiRecognitionV1(AiChartBackground.White);
        SankeyImageResult first = SankeyImageRenderer.Render(in request, profile);
        SankeyImageResult second = SankeyImageRenderer.Render(in request, profile);

        // PNG magic bytes: 89 50 4E 47 0D 0A 1A 0A
        byte[] magic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Assert.Equal(magic, first.Png.Take(8).ToArray());
        Assert.Equal(640, first.WidthPx);
        Assert.Equal(400, first.HeightPx);
        Assert.Equal(3, first.NodeCount);
        Assert.Equal(2, first.LinkCount);
        Assert.Equal(100m, first.TotalSourceFlow);
        Assert.Equal(100m, first.TotalSinkFlow);

        using var bitmap = SKBitmap.Decode(first.Png);
        Assert.NotNull(bitmap);
        Assert.Equal(640, bitmap.Width);
        Assert.Equal(400, bitmap.Height);

        Assert.Equal(SHA256.HashData(first.Png), SHA256.HashData(second.Png));
    }

    [Fact]
    public void Render_AiRecognitionV1_PreservesAndDrawsJapaneseLabels()
    {
        var (nodes, edges, layers, dummies) = Decompose(
            new[] { new SankeyNode(0), new SankeyNode(1), new SankeyNode(2) },
            new[] { new SankeyEdge(0, 0, 1, 600m), new SankeyEdge(1, 0, 2, 400m) });

        var meta = BuildMeta(
            (0, "sales", "売上高", 0xFF185FA5),
            (1, "op_profit", "営業利益", 0xFF0F6E56),
            (2, "sga", "販管費", 0xFF993C1D));

        var request = new SankeyImageRequest(
            nodes,
            edges,
            meta,
            new SankeyRenderOptions(WidthPx: 800, HeightPx: 480, ShowValues: false),
            layers,
            dummies);

        using var profile = ChartRenderProfile.CreateAiRecognitionV1(AiChartBackground.White);
        SankeyImageResult result = SankeyImageRenderer.Render(in request, profile);

        Assert.Contains(result.RenderedNodes, n => n.Label == "売上高");
        Assert.Contains(result.RenderedNodes, n => n.Label == "営業利益");
        Assert.Contains(result.RenderedNodes, n => n.Label == "販管費");
        Assert.Equal(0, result.OmittedLabelCount);

        using var bitmap = SKBitmap.Decode(result.Png);
        Assert.NotNull(bitmap);

        // Verify left label region (left of layer-0 node) and right label region (right of layer-1 nodes) have non-white glyph pixels.
        SankeyRenderedNode salesNode = result.RenderedNodes.Single(n => n.Id == "sales");
        SankeyRenderedNode profitNode = result.RenderedNodes.Single(n => n.Id == "op_profit");

        int leftDarkPixels = CountNonWhitePixels(
            bitmap,
            left: (int)SankeyConstants.MarginDip,
            top: Math.Max(0, (int)salesNode.Y0),
            right: Math.Max(0, (int)salesNode.X0 - 4),
            bottom: Math.Min(bitmap.Height, (int)salesNode.Y1));
        int rightDarkPixels = CountNonWhitePixels(
            bitmap,
            left: Math.Min(bitmap.Width, (int)profitNode.X1 + 4),
            top: Math.Max(0, (int)profitNode.Y0),
            right: bitmap.Width - (int)SankeyConstants.MarginDip,
            bottom: Math.Min(bitmap.Height, (int)profitNode.Y1));

        Assert.True(leftDarkPixels > 0, "Expected Japanese label pixels left of '売上高' node.");
        Assert.True(rightDarkPixels > 0, "Expected Japanese label pixels right of '営業利益' node.");
    }

    [Theory]
    [InlineData(0.2, 4.0, 100.0, 100.0, 100.0, 200.0, 100.0, 200.0)] // top edge
    [InlineData(0.2, 4.0, 199.8, 199.8, 100.0, 200.0, 100.0, 200.0)] // bottom edge: expands upward
    [InlineData(0.2, 4.0, 150.0, 199.8, 100.0, 200.0, 100.0, 200.0)] // asymmetric src/tgt
    [InlineData(0.2, 8.0, 100.0, 100.0, 100.0, 102.0, 100.0, 200.0)] // src shorter than minVisibleBandWidthPx
    [InlineData(1.0, 4.0, 50.0, 50.0, 50.0, 51.0, 20.0, 100.0)]     // dummy node height == nominalWidth -> no expansion
    public void ClampMicroBandEndpoints_StrictlyContainsWithinNodeBounds(
        double nominalWidth,
        double minVisible,
        double srcTop,
        double tgtTop,
        double srcY0,
        double srcY1,
        double tgtY0,
        double tgtY1)
    {
        var (a, b, c, d, _) = SankeyImageRenderer.ClampMicroBandEndpoints(
            nominalWidth, minVisible, srcTop, tgtTop, srcY0, srcY1, tgtY0, tgtY1);

        Assert.InRange(a, srcY0, srcY1);
        Assert.InRange(b, a, srcY1);
        Assert.InRange(c, tgtY0, tgtY1);
        Assert.InRange(d, c, tgtY1);
    }

    [Fact]
    public void Render_MicroFlowClamped_ReportsWarningAndNeverProtrudesOutsideNodeBounds()
    {
        // Case 1: Genuine micro-band expansion where BOTH endpoints are taller than nominalWidth (0.2 px -> 4.0 px):
        // src1 (10010m) sends 10m to big (100010m) and 10000m to mid (10000m); src2 (100000m) feeds big.
        var (nodes, edges, layers, dummies) = Decompose(
            new[] { new SankeyNode(0), new SankeyNode(1), new SankeyNode(2), new SankeyNode(3) },
            new[]
            {
                new SankeyEdge(0, 0, 2, 10000m),
                new SankeyEdge(1, 0, 3, 10m),
                new SankeyEdge(2, 1, 3, 100000m)
            });

        var meta = BuildMeta(
            (0, "src1", "Source1", 0xFF185FA5),
            (1, "src2", "Source2", 0xFF534AB7),
            (2, "mid", "Mid", 0xFF0F6E56),
            (3, "big", "Big", 0xFF993C1D));

        var request = new SankeyImageRequest(
            nodes,
            edges,
            meta,
            new SankeyRenderOptions(WidthPx: 800, HeightPx: 480, MinVisibleBandWidthPx: 4.0, ShowValues: false),
            layers,
            dummies);

        using var profile = ChartRenderProfile.CreateAiRecognitionV1(AiChartBackground.White);
        SankeyImageResult result = SankeyImageRenderer.Render(in request, profile);

        Assert.True(result.ClampedBandCount > 0);
        Assert.Contains(SankeyImageRenderer.WarningClampedMicroBands, result.Warnings);

        // Verify zero non-white pixels above min(Y0)-1 or below max(Y1)+1 in the horizontal gap between layers.
        double minY0 = result.RenderedNodes.Min(n => n.Y0);
        double maxY1 = result.RenderedNodes.Max(n => n.Y1);
        double srcX1 = result.RenderedNodes.Single(n => n.Id == "src1").X1;
        double tgtX0 = result.RenderedNodes.Single(n => n.Id == "big").X0;

        using var bitmap = SKBitmap.Decode(result.Png);
        Assert.NotNull(bitmap);

        int gapLeft = (int)Math.Ceiling(srcX1 + 2);
        int gapRight = (int)Math.Floor(tgtX0 - 2);
        int aboveCount = CountNonWhitePixels(bitmap, gapLeft, 0, gapRight, Math.Max(0, (int)Math.Floor(minY0) - 2));
        int belowCount = CountNonWhitePixels(bitmap, gapLeft, Math.Min(bitmap.Height, (int)Math.Ceiling(maxY1) + 2), gapRight, bitmap.Height);

        Assert.Equal(0, aboveCount);
        Assert.Equal(0, belowCount);

        // Case 2: No false-positive CLAMPED_MICRO_BANDS when sink height equals nominalWidth (1-ULP rounding guard).
        var (nodes2, edges2, layers2, dummies2) = Decompose(
            new[] { new SankeyNode(0), new SankeyNode(1), new SankeyNode(2) },
            new[] { new SankeyEdge(0, 0, 1, 100000m), new SankeyEdge(1, 0, 2, 0.01m) });

        var meta2 = BuildMeta(
            (0, "src", "Source", 0xFF185FA5),
            (1, "big", "Big", 0xFF0F6E56),
            (2, "tiny", "Tiny", 0xFF993C1D));

        var request2 = new SankeyImageRequest(
            nodes2,
            edges2,
            meta2,
            new SankeyRenderOptions(WidthPx: 800, HeightPx: 480, MinVisibleBandWidthPx: 4.0, ShowValues: false),
            layers2,
            dummies2);

        SankeyImageResult result2 = SankeyImageRenderer.Render(in request2, profile);
        Assert.Equal(0, result2.ClampedBandCount);
        Assert.DoesNotContain(SankeyImageRenderer.WarningClampedMicroBands, result2.Warnings);
        Assert.True(result2.OmittedLabelCount > 0);
        Assert.Contains(SankeyImageRenderer.WarningLabelsOmittedSmallHeight, result2.Warnings);
    }

    [Fact]
    public void Render_SkipLink_HidesDummyNodesAndPreservesSingleLogicalLink()
    {
        // 0 -> 1 -> 2, plus skip link 0 -> 2
        var (nodes, edges, layers, dummies) = Decompose(
            new[] { new SankeyNode(0), new SankeyNode(1), new SankeyNode(2) },
            new[] { new SankeyEdge(0, 0, 1, 50m), new SankeyEdge(1, 1, 2, 50m), new SankeyEdge(2, 0, 2, 25m) });

        Assert.Equal(1, dummies);
        var meta = BuildMeta(
            (0, "a", "Start", 0xFF185FA5),
            (1, "b", "Middle", 0xFF0F6E56),
            (2, "c", "End", 0xFF854F0B));

        var request = new SankeyImageRequest(
            nodes,
            edges,
            meta,
            new SankeyRenderOptions(WidthPx: 800, HeightPx: 480),
            layers,
            dummies);

        using var profile = ChartRenderProfile.CreateAiRecognitionV1(AiChartBackground.White);
        SankeyImageResult result = SankeyImageRenderer.Render(in request, profile);

        Assert.Equal(3, result.NodeCount);
        Assert.Equal(1, result.DummyNodeCount);
        Assert.Equal(3, result.RenderedNodes.Count);
        Assert.Equal(3, result.LinkCount);
        Assert.Contains(result.RenderedLinks, l => l.Source == "a" && l.Target == "c" && l.Value == 25m);
    }

    [Theory]
    [InlineData(AppThemeMode.Dark, AiChartBackground.White, true)]
    [InlineData(AppThemeMode.Light, AiChartBackground.White, true)]
    [InlineData(AppThemeMode.Dark, AiChartBackground.Transparent, false)]
    public void Render_UserSettings_SupportsThemesTransparencyAndHeader(
        AppThemeMode themeMode,
        AiChartBackground background,
        bool includeHeader)
    {
        var (nodes, edges, layers, dummies) = Decompose(
            new[] { new SankeyNode(0), new SankeyNode(1) },
            new[] { new SankeyEdge(0, 0, 1, 100m) });

        var meta = BuildMeta(
            (0, "in", "Input", 0xFF5B9CF6),
            (1, "out", "Output", 0xFF4ECBA1));

        ThemeColors theme = themeMode == AppThemeMode.Dark ? ThemeColors.Dark : ThemeColors.Light;
        var snapshot = new ChartAppearanceSnapshot(
            ChartSettings: new GlobalChartSettings(),
            EffectiveThemeMode: themeMode,
            ThemeColors: theme,
            IndicatorDefaults: new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Warnings: Array.Empty<string>());

        using var profile = ChartRenderProfile.CreateUserSettings(snapshot, preferredFontFamily: null, includeHeader, background);
        var request = new SankeyImageRequest(
            nodes,
            edges,
            meta,
            new SankeyRenderOptions(WidthPx: 640, HeightPx: 400, Title: includeHeader ? "売上構成 / Revenue" : null),
            layers,
            dummies);

        SankeyImageResult result = SankeyImageRenderer.Render(in request, profile);
        using var bitmap = SKBitmap.Decode(result.Png);
        Assert.NotNull(bitmap);

        SKColor corner = bitmap.GetPixel(1, 1);
        if (background == AiChartBackground.Transparent)
        {
            Assert.Equal(0, corner.Alpha);
        }
        else
        {
            Assert.Equal(255, corner.Alpha);
        }
    }

    [Fact]
    public void WcagLuminanceAndContrast_MatchesStandardValues()
    {
        double whiteLum = SankeyImageRenderer.ComputeRelativeLuminance(IndicatorColor.FromArgb(255, 255, 255, 255));
        double blackLum = SankeyImageRenderer.ComputeRelativeLuminance(IndicatorColor.FromArgb(255, 0, 0, 0));
        double ratio = SankeyImageRenderer.ComputeContrastRatio(
            IndicatorColor.FromArgb(255, 255, 255, 255),
            IndicatorColor.FromArgb(255, 0, 0, 0));

        Assert.InRange(whiteLum, 0.9999, 1.0001);
        Assert.InRange(blackLum, 0.0, 0.0001);
        Assert.InRange(ratio, 20.99, 21.01);
    }

    [Fact]
    public void SankeyLayoutEngine_DefaultOptionsOverload_MatchesSevenArgOverload()
    {
        var (nodes, edges, _, _) = Decompose(
            new[] { new SankeyNode(0), new SankeyNode(1), new SankeyNode(2) },
            new[] { new SankeyEdge(0, 0, 1, 80m), new SankeyEdge(1, 0, 2, 20m) });

        var viewport = new SankeyViewport(800, 600);
        var nodesA = new SankeyNodeGeometry[nodes.Length];
        var bandsA = new SankeyBandGeometry[edges.Length];
        var nodesB = new SankeyNodeGeometry[nodes.Length];
        var bandsB = new SankeyBandGeometry[edges.Length];

        using var ws = new SankeyLayoutWorkspace();
        SankeyLayoutEngine.Layout(nodes, edges, in viewport, nodesA, bandsA, ws, out var resA);
        SankeyLayoutOptions? defaultOpts = SankeyLayoutOptions.Default;
        SankeyLayoutEngine.Layout(nodes, edges, in viewport, nodesB, bandsB, ws, out var resB, in defaultOpts);

        Assert.Equal(resA, resB);
        Assert.Equal(nodesA, nodesB);
        Assert.Equal(bandsA, bandsB);
    }

    private static int CountNonWhitePixels(SKBitmap bitmap, int left, int top, int right, int bottom)
    {
        int count = 0;
        int xStart = Math.Clamp(left, 0, bitmap.Width);
        int xEnd = Math.Clamp(right, 0, bitmap.Width);
        int yStart = Math.Clamp(top, 0, bitmap.Height);
        int yEnd = Math.Clamp(bottom, 0, bitmap.Height);

        for (int y = yStart; y < yEnd; y++)
        {
            for (int x = xStart; x < xEnd; x++)
            {
                SKColor c = bitmap.GetPixel(x, y);
                if (c.Alpha > 0 && (c.Red < 250 || c.Green < 250 || c.Blue < 250))
                {
                    count++;
                }
            }
        }

        return count;
    }
}

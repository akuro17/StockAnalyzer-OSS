using System;
using SkiaSharp;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>Compatibility façade for the shared stroke geometry implementation.</summary>
public static class StrokeSimplifier
{
    public static double PerpendicularDistance(SKPoint p, SKPoint a, SKPoint b)
        => StockAnalyzer.Core.Drawing.Geometry.StrokeSimplifier.PerpendicularDistance(p,a,b);

    public static double ComputeInteriorAngleDeg(SKPoint prev, SKPoint curr, SKPoint next)
        => StockAnalyzer.Core.Drawing.Geometry.StrokeSimplifier.ComputeInteriorAngleDeg(prev,curr,next);

    public static int Simplify(
        ReadOnlySpan<SKPoint> input,
        Span<SKPoint> output,
        double epsilonPx,
        double? cornerAngleThresholdDeg = null,
        Span<bool> outputIsCorner = default)
        => StockAnalyzer.Core.Drawing.Geometry.StrokeSimplifier.Simplify(input,output,epsilonPx,cornerAngleThresholdDeg,outputIsCorner);

}

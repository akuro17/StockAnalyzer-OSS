using System;
using System.Buffers;
using SkiaSharp;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Non-recursive iterative Ramer-Douglas-Peucker polyline simplifier and corner detector.
/// Uses <see cref="DrawingBufferLimits.StackAllocElementThreshold"/> and <see cref="ArrayPool{T}.Shared"/>
/// to handle up to <see cref="Core.Models.Drawing.DrawingInteractionLimits.MaxStrokeSamples"/> without recursion.
/// </summary>
public static class StrokeSimplifier
{
    private const double DegenerateSegmentLengthSquared = 1e-12;

    /// <summary>
    /// Computes perpendicular Euclidean distance from <paramref name="p"/> to segment [<paramref name="a"/>, <paramref name="b"/>].
    /// Falls back to distance to <paramref name="a"/> when segment length squared is at or below <c>1e-12</c>.
    /// </summary>
    public static double PerpendicularDistance(SKPoint p, SKPoint a, SKPoint b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = (dx * dx) + (dy * dy);
        if (lenSq <= DegenerateSegmentLengthSquared)
        {
            double px = p.X - a.X;
            double py = p.Y - a.Y;
            return Math.Sqrt((px * px) + (py * py));
        }

        double cross = Math.Abs((dx * (a.Y - p.Y)) - ((a.X - p.X) * dy));
        return cross / Math.Sqrt(lenSq);
    }

    /// <summary>
    /// Computes the interior turn angle (degrees in [0, 180]) at vertex <paramref name="curr"/>
    /// between incoming arm <paramref name="prev"/>->curr and outgoing arm <paramref name="next"/>->curr.
    /// Straight lines return 180 degrees; sharp hairpins approach 0 degrees.
    /// </summary>
    public static double ComputeInteriorAngleDeg(SKPoint prev, SKPoint curr, SKPoint next)
    {
        double ux = prev.X - curr.X;
        double uy = prev.Y - curr.Y;
        double vx = next.X - curr.X;
        double vy = next.Y - curr.Y;

        double uLen = Math.Sqrt((ux * ux) + (uy * uy));
        double vLen = Math.Sqrt((vx * vx) + (vy * vy));
        if (uLen <= 1e-6 || vLen <= 1e-6)
        {
            return 180.0;
        }

        double cosTheta = Math.Clamp(((ux * vx) + (uy * vy)) / (uLen * vLen), -1.0, 1.0);
        return Math.Acos(cosTheta) * MathConstants.RadToDeg;
    }

    /// <summary>
    /// Simplifies <paramref name="input"/> into <paramref name="output"/> using iterative RDP when
    /// <paramref name="epsilonPx"/> &gt; 0, preserving endpoints and optional sharp corners whose
    /// interior angle is &lt;= <paramref name="cornerAngleThresholdDeg"/>.
    /// Returns the number of vertices written into <paramref name="output"/>.
    /// </summary>
    public static int Simplify(
        ReadOnlySpan<SKPoint> input,
        Span<SKPoint> output,
        double epsilonPx,
        double? cornerAngleThresholdDeg = null,
        Span<bool> outputIsCorner = default)
    {
        if (!double.IsFinite(epsilonPx) || epsilonPx < StrokeSmoothingLimits.MinEpsilonPx || epsilonPx > StrokeSmoothingLimits.MaxEpsilonPx)
        {
            throw new ArgumentOutOfRangeException(nameof(epsilonPx), epsilonPx, "epsilonPx must be finite and within [0, 50].");
        }

        if (cornerAngleThresholdDeg.HasValue &&
            (!double.IsFinite(cornerAngleThresholdDeg.Value) ||
             cornerAngleThresholdDeg.Value <= StrokeSmoothingLimits.MinCornerAngleDeg ||
             cornerAngleThresholdDeg.Value >= StrokeSmoothingLimits.MaxCornerAngleDeg))
        {
            throw new ArgumentOutOfRangeException(nameof(cornerAngleThresholdDeg), cornerAngleThresholdDeg, "Corner angle must be strictly within (0, 180).");
        }

        int count = input.Length;
        if (output.Length < count)
        {
            throw new ArgumentException("Output span must be at least as long as input.", nameof(output));
        }

        if (!outputIsCorner.IsEmpty && outputIsCorner.Length < count)
        {
            throw new ArgumentException("Corner marker span must be at least as long as input.", nameof(outputIsCorner));
        }

        if (count == 0)
        {
            return 0;
        }

        if (count <= 2 || epsilonPx <= 0.0)
        {
            input.CopyTo(output);
            if (!outputIsCorner.IsEmpty)
            {
                MarkCorners(output.Slice(0, count), cornerAngleThresholdDeg, outputIsCorner.Slice(0, count));
            }
            return count;
        }

        byte[]? rentedKeep = null;
        byte[]? rentedCornerLock = null;
        int[]? rentedStack = null;

        Span<byte> keep = count <= DrawingBufferLimits.StackAllocElementThreshold
            ? stackalloc byte[count]
            : (rentedKeep = ArrayPool<byte>.Shared.Rent(count)).AsSpan(0, count);

        Span<byte> cornerLock = count <= DrawingBufferLimits.StackAllocElementThreshold
            ? stackalloc byte[count]
            : (rentedCornerLock = ArrayPool<byte>.Shared.Rent(count)).AsSpan(0, count);

        // Iterative RDP uses pairs of indices (start, end). In worst case at most 2 * count ints are needed.
        int stackCapacity = count * 2;
        Span<int> stack = stackCapacity <= DrawingBufferLimits.StackAllocElementThreshold * 2
            ? stackalloc int[stackCapacity]
            : (rentedStack = ArrayPool<int>.Shared.Rent(stackCapacity)).AsSpan(0, stackCapacity);

        try
        {
            keep.Clear();
            cornerLock.Clear();
            keep[0] = 1;
            keep[count - 1] = 1;

            if (cornerAngleThresholdDeg.HasValue)
            {
                double threshold = cornerAngleThresholdDeg.Value;
                for (int i = 1; i < count - 1; i++)
                {
                    if (ComputeInteriorAngleDeg(input[i - 1], input[i], input[i + 1]) <= threshold)
                    {
                        keep[i] = 1;
                        cornerLock[i] = 1;
                    }
                }
            }

            // Seed RDP intervals between consecutive locked anchors (endpoints and detected sharp corners).
            int sp = 0;
            int segStart = 0;
            for (int i = 1; i < count; i++)
            {
                if (i == count - 1 || cornerLock[i] == 1)
                {
                    if (i - segStart > 1)
                    {
                        stack[sp++] = segStart;
                        stack[sp++] = i;
                    }
                    segStart = i;
                }
            }

            while (sp >= 2)
            {
                int end = stack[--sp];
                int start = stack[--sp];

                double maxDist = -1.0;
                int maxIndex = -1;
                SKPoint a = input[start];
                SKPoint b = input[end];

                for (int i = start + 1; i < end; i++)
                {
                    double dist = PerpendicularDistance(input[i], a, b);
                    if (dist > maxDist)
                    {
                        maxDist = dist;
                        maxIndex = i;
                    }
                }

                if (maxIndex > start && maxDist > epsilonPx)
                {
                    keep[maxIndex] = 1;
                    if (maxIndex - start > 1)
                    {
                        stack[sp++] = start;
                        stack[sp++] = maxIndex;
                    }
                    if (end - maxIndex > 1)
                    {
                        stack[sp++] = maxIndex;
                        stack[sp++] = end;
                    }
                }
            }

            int outCount = 0;
            for (int i = 0; i < count; i++)
            {
                if (keep[i] == 1)
                {
                    output[outCount] = input[i];
                    if (!outputIsCorner.IsEmpty)
                    {
                        outputIsCorner[outCount] = cornerLock[i] == 1;
                    }
                    outCount++;
                }
            }

            if (!outputIsCorner.IsEmpty)
            {
                if (cornerAngleThresholdDeg.HasValue)
                {
                    MarkCorners(output.Slice(0, outCount), cornerAngleThresholdDeg, outputIsCorner.Slice(0, outCount));
                }
                else
                {
                    outputIsCorner.Slice(0, outCount).Clear();
                }
            }

            return outCount;
        }
        finally
        {
            if (rentedKeep is not null) ArrayPool<byte>.Shared.Return(rentedKeep);
            if (rentedCornerLock is not null) ArrayPool<byte>.Shared.Return(rentedCornerLock);
            if (rentedStack is not null) ArrayPool<int>.Shared.Return(rentedStack);
        }
    }

    private static void MarkCorners(ReadOnlySpan<SKPoint> points, double? thresholdDeg, Span<bool> corners)
    {
        corners.Clear();
        if (!thresholdDeg.HasValue || points.Length < 3)
        {
            return;
        }

        double threshold = thresholdDeg.Value;
        for (int i = 1; i < points.Length - 1; i++)
        {
            if (ComputeInteriorAngleDeg(points[i - 1], points[i], points[i + 1]) <= threshold)
            {
                corners[i] = true;
            }
        }
    }
}

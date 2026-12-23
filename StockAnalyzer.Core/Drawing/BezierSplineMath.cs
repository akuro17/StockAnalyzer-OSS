using System;
using System.Buffers;
using SkiaSharp;
namespace StockAnalyzer.Core.Drawing.Geometry;

public static class BezierSplineMath
{
    public const double DefaultTension = 0.5;
    public const float EpsilonSquared = 1e-12f;
    public static void CalculateControlPoints(
        SKPoint pPrev,
        SKPoint pCurr,
        SKPoint pNext,
        SKPoint pNextNext,
        double tension,
        out SKPoint c1,
        out SKPoint c2)
    {
        float factor = (float)(tension / 3.0);
        c1 = new SKPoint(
            pCurr.X + factor * (pNext.X - pPrev.X),
            pCurr.Y + factor * (pNext.Y - pPrev.Y)
        );
        c2 = new SKPoint(
            pNext.X - factor * (pNextNext.X - pCurr.X),
            pNext.Y - factor * (pNextNext.Y - pCurr.Y)
        );
    }

    public static void BuildCentripetalCatmullRomSplinePath(
        SKPath destinationPath,
        ReadOnlySpan<SKPoint> points,
        double tension = 0.0,
        bool emitInitialMoveTo = true)
    {
        if (destinationPath == null) throw new ArgumentNullException(nameof(destinationPath));
        if (tension < 0.0 || tension > 1.0 || double.IsNaN(tension) || double.IsInfinity(tension))
            throw new ArgumentOutOfRangeException(nameof(tension), "Tension must be a finite number between 0.0 and 1.0.");

        int count = points.Length;
        if (count < 2) return;

        for (int i = 0; i < count; i++)
        {
            if (float.IsNaN(points[i].X) || float.IsNaN(points[i].Y) ||
                float.IsInfinity(points[i].X) || float.IsInfinity(points[i].Y))
                return;
        }

        SKPoint[]? rented = null;
        Span<SKPoint> deduped = count <= StrokeSimplifier.StackAllocElementThreshold
            ? stackalloc SKPoint[count]
            : (rented = ArrayPool<SKPoint>.Shared.Rent(count)).AsSpan(0, count);

        try
        {
            int m = DeduplicatePoints(points, deduped);
            if (m < 2) return;

            if (emitInitialMoveTo)
            {
                destinationPath.MoveTo(deduped[0]);
            }

            if (m == 2)
            {
                destinationPath.LineTo(deduped[1]);
                return;
            }

            double scale = 1.0 - tension;
            const double minDt = 1e-6;

            for (int i = 0; i < m - 1; i++)
            {
                SKPoint p1 = deduped[i];
                SKPoint p2 = deduped[i + 1];
                SKPoint p0 = i == 0
                    ? new SKPoint((2f * deduped[0].X) - deduped[1].X, (2f * deduped[0].Y) - deduped[1].Y)
                    : deduped[i - 1];
                SKPoint p3 = i == m - 2
                    ? new SKPoint((2f * deduped[m - 1].X) - deduped[m - 2].X, (2f * deduped[m - 1].Y) - deduped[m - 2].Y)
                    : deduped[i + 2];

                double d01 = Math.Sqrt(DistanceSquared(p0, p1));
                double d12 = Math.Sqrt(DistanceSquared(p1, p2));
                double d23 = Math.Sqrt(DistanceSquared(p2, p3));

                double dt01 = Math.Max(Math.Sqrt(d01), minDt);
                double dt12 = Math.Max(Math.Sqrt(d12), minDt);
                double dt23 = Math.Max(Math.Sqrt(d23), minDt);

                double dt02 = Math.Max(dt01 + dt12, minDt);
                double dt13 = Math.Max(dt12 + dt23, minDt);

                double m1x = dt12 * (((p1.X - p0.X) / dt01) - ((p2.X - p0.X) / dt02) + ((p2.X - p1.X) / dt12));
                double m1y = dt12 * (((p1.Y - p0.Y) / dt01) - ((p2.Y - p0.Y) / dt02) + ((p2.Y - p1.Y) / dt12));

                double m2x = dt12 * (((p2.X - p1.X) / dt12) - ((p3.X - p1.X) / dt13) + ((p3.X - p2.X) / dt23));
                double m2y = dt12 * (((p2.Y - p1.Y) / dt12) - ((p3.Y - p1.Y) / dt13) + ((p3.Y - p2.Y) / dt23));

                double factor = scale / 3.0;
                var c1 = new SKPoint((float)(p1.X + (factor * m1x)), (float)(p1.Y + (factor * m1y)));
                var c2 = new SKPoint((float)(p2.X - (factor * m2x)), (float)(p2.Y - (factor * m2y)));

                destinationPath.CubicTo(c1, c2, p2);
            }
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<SKPoint>.Shared.Return(rented);
            }
        }
    }

    public static void AppendUniformCatmullRomSplineRun(
        SKPath destinationPath,
        ReadOnlySpan<SKPoint> points,
        double tension = DefaultTension,
        bool emitInitialMoveTo = true)
    {
        if (destinationPath == null) throw new ArgumentNullException(nameof(destinationPath));
        if (tension < 0.0 || tension > 1.0 || double.IsNaN(tension) || double.IsInfinity(tension))
            throw new ArgumentOutOfRangeException(nameof(tension), "Tension must be a finite number between 0.0 and 1.0.");

        int count = points.Length;
        if (count < 2) return;

        for (int i = 0; i < count; i++)
        {
            if (float.IsNaN(points[i].X) || float.IsNaN(points[i].Y) ||
                float.IsInfinity(points[i].X) || float.IsInfinity(points[i].Y))
                return;
        }

        if (emitInitialMoveTo)
        {
            destinationPath.MoveTo(points[0]);
        }

        if (count == 2)
        {
            destinationPath.LineTo(points[1]);
            return;
        }

        for (int i = 0; i < count - 1; i++)
        {
            SKPoint pCurr = points[i];
            SKPoint pNext = points[i + 1];
            if (DistanceSquared(pCurr, pNext) < EpsilonSquared)
                continue;

            SKPoint pPrev = (i == 0)
                ? new SKPoint((2f * points[0].X) - points[1].X, (2f * points[0].Y) - points[1].Y)
                : points[i - 1];
            SKPoint pNextNext = (i == count - 2)
                ? new SKPoint((2f * points[count - 1].X) - points[count - 2].X, (2f * points[count - 1].Y) - points[count - 2].Y)
                : points[i + 2];

            CalculateControlPoints(pPrev, pCurr, pNext, pNextNext, tension, out var c1, out var c2);
            destinationPath.CubicTo(c1, c2, pNext);
        }
    }

    private static int DeduplicatePoints(ReadOnlySpan<SKPoint> input, Span<SKPoint> output)
    {
        if (input.Length == 0) return 0;
        int written = 0;
        output[written++] = input[0];
        SKPoint last = input[0];
        for (int i = 1; i < input.Length; i++)
        {
            if (DistanceSquared(last, input[i]) >= EpsilonSquared)
            {
                last = input[i];
                output[written++] = last;
            }
        }
        return written;
    }

    public static float DistanceSquared(SKPoint a, SKPoint b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    public static void BuildSmoothedPath(
        SKPath targetPath,
        ReadOnlySpan<SKPoint> points,
        ReadOnlySpan<bool> cornerFlags,
        StrokeSmoothingSettings settings)
    {
        if (points.Length < 2)
        {
            return;
        }

        if (settings.Mode == StrokeSmoothingMode.None || points.Length == 2)
        {
            targetPath.MoveTo(points[0]);
            for (int i = 1; i < points.Length; i++)
            {
                targetPath.LineTo(points[i]);
            }
            return;
        }

        int runStart = 0;
        bool isFirstRun = true;
        for (int i = 1; i < points.Length; i++)
        {
            bool splitAtCorner = settings.CornerAngleThresholdDeg.HasValue && i < points.Length - 1 && cornerFlags[i];
            if (splitAtCorner || i == points.Length - 1)
            {
                ReadOnlySpan<SKPoint> run = points.Slice(runStart, i - runStart + 1);
                if (settings.Mode == StrokeSmoothingMode.CatmullRomCentripetal)
                {
                    BezierSplineMath.BuildCentripetalCatmullRomSplinePath(targetPath, run, settings.Tension, emitInitialMoveTo: isFirstRun);
                }
                else
                {
                    BezierSplineMath.AppendUniformCatmullRomSplineRun(targetPath, run, settings.Tension, emitInitialMoveTo: isFirstRun);
                }

                isFirstRun = false;
                runStart = i;
            }
        }
    }
}

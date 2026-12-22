using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Models.Drawing;

/// <summary>
/// Hard upper bounds and parameter limits for declarative <see cref="VectorPathDocument"/> streams.
/// Enforced prior to any native Skia path or managed array allocation.
/// </summary>
public static class VectorPathLimits
{
    public const int MaxCommands = 4_096;
    public const int MaxSubpaths = 256;
    public const int MaxControlPoints = 16_384;
    public const int MaxFlattenedVertices = 65_536;

    public const double MinStrokeWidthPx = 0.1;
    public const double MaxStrokeWidthPx = 50.0;
    public const double DefaultStrokeWidthPx = 1.5;

    public const float MinMiterLimit = 1.0f;
    public const float MaxMiterLimit = 10.0f;
    public const float DefaultMiterLimit = 4.0f;

    public const double MinOpacity = 0.0;
    public const double MaxOpacity = 1.0;

    public const double MaxNormalizedCoordinateMagnitude = 1_000.0;
    public const decimal MaxDataPriceMagnitude = 1_000_000_000_000m;
    public const double MaxAffineComponentMagnitude = 1_000_000.0;
    public const int MaxMetadataStringLength = 128;

    public const int EstimatedVerticesPerQuadOrCubic = 16;
    public const int EstimatedVerticesPerArc = 64;

    public static readonly float[] DashIntervals = { 6f, 4f };
    public static readonly float[] DotIntervals = { 2f, 3f };
}

/// <summary>
/// Coordinate domain of a <see cref="VectorPathDocument"/> (DEC-C09 strict isolation).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VectorPathCoordinateDomain
{
    DataTimePrice = 0,
    NormalizedViewport = 1
}

/// <summary>
/// Declarative path command kind supported by <see cref="VectorPathDocument"/> (DEC-C08 typed DTO).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VectorPathCommandKind
{
    MoveTo = 0,
    LineTo = 1,
    QuadTo = 2,
    CubicTo = 3,
    ArcTo = 4,
    Close = 5
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VectorPathFillRule
{
    Winding = 0,
    EvenOdd = 1
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VectorPathLineCap
{
    Butt = 0,
    Round = 1,
    Square = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VectorPathLineJoin
{
    Miter = 0,
    Round = 1,
    Bevel = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VectorPathStrokeDash
{
    Solid = 0,
    Dash = 1,
    Dot = 2
}

/// <summary>
/// Domain-tagged coordinate used by declarative vector path commands.
/// Mixing <see cref="VectorPathCoordinateDomain.DataTimePrice"/> and
/// <see cref="VectorPathCoordinateDomain.NormalizedViewport"/> inside the same document is rejected.
/// </summary>
public sealed record VectorPathPoint
{
    public VectorPathCoordinateDomain Domain { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public DateTime? Time { get; init; }
    public decimal? Price { get; init; }

    public static VectorPathPoint Viewport(double x, double y) => new()
    {
        Domain = VectorPathCoordinateDomain.NormalizedViewport,
        X = x,
        Y = y,
        Time = null,
        Price = null
    };

    public static VectorPathPoint Data(DateTime time, decimal price) => new()
    {
        Domain = VectorPathCoordinateDomain.DataTimePrice,
        X = 0.0,
        Y = 0.0,
        Time = time,
        Price = price
    };
}

/// <summary>
/// Typed declarative segment inside a vector path stream.
/// </summary>
public sealed record VectorPathCommand
{
    public VectorPathCommandKind Kind { get; init; }
    public VectorPathPoint? Point { get; init; }
    public VectorPathPoint? Control1 { get; init; }
    public VectorPathPoint? Control2 { get; init; }
    public double Rx { get; init; }
    public double Ry { get; init; }
    public double XAxisRotationDeg { get; init; }
    public bool LargeArc { get; init; }
    public bool SweepClockwise { get; init; }

    public static VectorPathCommand MoveTo(VectorPathPoint point) => new()
    {
        Kind = VectorPathCommandKind.MoveTo,
        Point = point
    };

    public static VectorPathCommand LineTo(VectorPathPoint point) => new()
    {
        Kind = VectorPathCommandKind.LineTo,
        Point = point
    };

    public static VectorPathCommand QuadTo(VectorPathPoint control, VectorPathPoint end) => new()
    {
        Kind = VectorPathCommandKind.QuadTo,
        Control1 = control,
        Point = end
    };

    public static VectorPathCommand CubicTo(VectorPathPoint control1, VectorPathPoint control2, VectorPathPoint end) => new()
    {
        Kind = VectorPathCommandKind.CubicTo,
        Control1 = control1,
        Control2 = control2,
        Point = end
    };

    public static VectorPathCommand ArcTo(
        double rx,
        double ry,
        double xAxisRotationDeg,
        bool largeArc,
        bool sweepClockwise,
        VectorPathPoint end) => new()
    {
        Kind = VectorPathCommandKind.ArcTo,
        Rx = rx,
        Ry = ry,
        XAxisRotationDeg = xAxisRotationDeg,
        LargeArc = largeArc,
        SweepClockwise = sweepClockwise,
        Point = end
    };

    public static VectorPathCommand Close() => new()
    {
        Kind = VectorPathCommandKind.Close
    };
}

/// <summary>
/// 2D affine transform [x', y'] = [M11*x + M12*y + OffsetX, M21*x + M22*y + OffsetY].
/// </summary>
public readonly record struct VectorPathTransform(
    double M11,
    double M12,
    double M21,
    double M22,
    double OffsetX,
    double OffsetY)
{
    public static VectorPathTransform Identity => new(1.0, 0.0, 0.0, 1.0, 0.0, 0.0);

    [JsonIgnore]
    public bool IsIdentity =>
        M11 == 1.0 && M12 == 0.0 && M21 == 0.0 && M22 == 1.0 && OffsetX == 0.0 && OffsetY == 0.0;

    [JsonIgnore]
    public bool IsTranslationOnly =>
        M11 == 1.0 && M12 == 0.0 && M21 == 0.0 && M22 == 1.0;

    [JsonIgnore]
    public bool HasRotationOrShear =>
        M12 != 0.0 || M21 != 0.0;

    public (double X, double Y) Apply(double x, double y) =>
        ((M11 * x) + (M12 * y) + OffsetX, (M21 * x) + (M22 * y) + OffsetY);
}

public sealed record VectorPathStyle
{
    public uint StrokeArgb { get; init; } = 0xFF4DA6FF;
    public double StrokeWidthPx { get; init; } = VectorPathLimits.DefaultStrokeWidthPx;
    public double StrokeOpacity { get; init; } = 1.0;
    public VectorPathStrokeDash StrokeDash { get; init; } = VectorPathStrokeDash.Solid;
    public VectorPathLineCap LineCap { get; init; } = VectorPathLineCap.Butt;
    public VectorPathLineJoin LineJoin { get; init; } = VectorPathLineJoin.Miter;
    public float MiterLimit { get; init; } = VectorPathLimits.DefaultMiterLimit;

    public bool IsFilled { get; init; }
    public uint FillArgb { get; init; } = 0xFF4DA6FF;
    public double FillOpacity { get; init; } = 0.25;
    public VectorPathFillRule FillRule { get; init; } = VectorPathFillRule.Winding;
}

/// <summary>
/// Declarative vector path specification consumed by both Avalonia <c>VectorPathObject</c>
/// and headless Core <see cref="Rendering.AiVectorPathRenderer"/>.
/// </summary>
public sealed record VectorPathDocument
{
    public string? Id { get; init; }
    public string? Label { get; init; }
    public VectorPathCoordinateDomain Domain { get; init; } = VectorPathCoordinateDomain.NormalizedViewport;
    public IReadOnlyList<VectorPathCommand> Commands { get; init; } = Array.Empty<VectorPathCommand>();
    public VectorPathTransform Transform { get; init; } = VectorPathTransform.Identity;
    public VectorPathStyle Style { get; init; } = new();
}

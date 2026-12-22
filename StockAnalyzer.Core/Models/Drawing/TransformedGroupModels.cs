using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Models.Drawing;

/// <summary>
/// Hard resource, transform-singularity, and catalog limits for hierarchical transformed groups.
/// </summary>
public static class TransformedGroupLimits
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxNestingDepth = 8;
    public const int MaxChildrenPerGroup = 64;
    public const int MaxFlattenedObjects = 512;

    public const double MinScaleMagnitude = 1e-4;
    public const double MaxScaleMagnitude = 1_000.0;
    public const double MinDeterminantMagnitude = 1e-8;
    public const double MaxTranslationMagnitude = 1_000_000.0;
    public const double MaxPivotMagnitude = 1_000_000.0;
    public const double MinRotationDegrees = -360_000.0;
    public const double MaxRotationDegrees = 360_000.0;

    public const int MaxSvgBytes = 262_144;
    public const int MaxCatalogFileBytes = 524_288;
    public const int CatalogNameMaxLength = 64;
    public const string GroupsFolderRelativePath = "Data/Drawings/Groups";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GroupCoordinateDomain
{
    NormalizedScreenOverlay = 0,
    DataTimePriceLinear = 1
}

/// <summary>
/// Exact 2D affine matrix in column-vector form:
/// <c>[x', y', 1]^T = M * [x, y, 1]^T</c>.
/// </summary>
public readonly record struct AffineMatrix2D(
    double M11,
    double M12,
    double M21,
    double M22,
    double OffsetX,
    double OffsetY)
{
    public static AffineMatrix2D Identity => new(1.0, 0.0, 0.0, 1.0, 0.0, 0.0);

    [JsonIgnore]
    public double Determinant => (M11 * M22) - (M12 * M21);

    public (double X, double Y) TransformPoint(double x, double y) =>
        ((M11 * x) + (M12 * y) + OffsetX, (M21 * x) + (M22 * y) + OffsetY);

    public static AffineMatrix2D Multiply(AffineMatrix2D a, AffineMatrix2D b) => new(
        (a.M11 * b.M11) + (a.M12 * b.M21),
        (a.M11 * b.M12) + (a.M12 * b.M22),
        (a.M21 * b.M11) + (a.M22 * b.M21),
        (a.M21 * b.M12) + (a.M22 * b.M22),
        (a.M11 * b.OffsetX) + (a.M12 * b.OffsetY) + a.OffsetX,
        (a.M21 * b.OffsetX) + (a.M22 * b.OffsetY) + a.OffsetY);

    public bool TryInvert(out AffineMatrix2D inverse)
    {
        double det = Determinant;
        if (!double.IsFinite(det) || Math.Abs(det) < TransformedGroupLimits.MinDeterminantMagnitude)
        {
            inverse = default;
            return false;
        }

        double invDet = 1.0 / det;
        double im11 = M22 * invDet;
        double im12 = -M12 * invDet;
        double im21 = -M21 * invDet;
        double im22 = M11 * invDet;
        double iox = -((im11 * OffsetX) + (im12 * OffsetY));
        double ioy = -((im21 * OffsetX) + (im22 * OffsetY));

        if (!double.IsFinite(im11) || !double.IsFinite(im12) ||
            !double.IsFinite(im21) || !double.IsFinite(im22) ||
            !double.IsFinite(iox) || !double.IsFinite(ioy))
        {
            inverse = default;
            return false;
        }

        inverse = new AffineMatrix2D(im11, im12, im21, im22, iox, ioy);
        return true;
    }
}

/// <summary>
/// Canonical group local transform composed in exact order:
/// <c>M = T(px + tx, py + ty) * R(theta) * S(sx, sy) * T(-px, -py)</c>.
/// </summary>
public readonly record struct GroupTransform2D(
    double PivotX = 0.0,
    double PivotY = 0.0,
    double TranslateX = 0.0,
    double TranslateY = 0.0,
    double RotationDeg = 0.0,
    double ScaleX = 1.0,
    double ScaleY = 1.0)
{
    public static GroupTransform2D Identity => new(0.0, 0.0, 0.0, 0.0, 0.0, 1.0, 1.0);

    public AffineMatrix2D ToMatrix()
    {
        double theta = RotationDeg * MathConstants.DegToRad;
        (double sinTheta, double cosTheta) = Math.SinCos(theta);

        double m11 = ScaleX * cosTheta;
        double m12 = -ScaleY * sinTheta;
        double m21 = ScaleX * sinTheta;
        double m22 = ScaleY * cosTheta;

        double ox = PivotX + TranslateX - (PivotX * m11) - (PivotY * m12);
        double oy = PivotY + TranslateY - (PivotX * m21) - (PivotY * m22);

        return new AffineMatrix2D(m11, m12, m21, m22, ox, oy);
    }
}

public sealed record TransformedGroupChildRef(
    Guid ChildId,
    bool IsSubgroup,
    GroupCoordinateDomain Domain,
    DrawingOwnerKind Owner = DrawingOwnerKind.User);

public sealed record TransformedGroupRecord(
    Guid GroupId,
    string Name,
    DrawingOwnerKind Owner,
    GroupCoordinateDomain Domain,
    GroupTransform2D Transform,
    IReadOnlyList<TransformedGroupChildRef> Children,
    int SchemaVersion = TransformedGroupLimits.CurrentSchemaVersion);

public sealed record ReusableGroupCatalogEntry(
    string CatalogName,
    int SchemaVersion,
    IReadOnlyList<TransformedGroupRecord> Groups,
    string? OptionalSafeSvgXml = null);

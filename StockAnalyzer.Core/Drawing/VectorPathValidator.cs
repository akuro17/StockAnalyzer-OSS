using System;
using System.Collections.Generic;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services.ChartSpec;

namespace StockAnalyzer.Core.Drawing;

public sealed record VectorPathValidationError(string Code, string Message, int CommandIndex = -1);

public sealed record VectorPathValidationResult(
    bool IsValid,
    IReadOnlyList<VectorPathValidationError> Errors,
    int SubpathCount,
    int ControlPointCount,
    int EstimatedFlattenedVertices)
{
    public static VectorPathValidationResult Success(int subpaths, int controlPoints, int estimatedVertices) =>
        new(true, Array.Empty<VectorPathValidationError>(), subpaths, controlPoints, estimatedVertices);

    public static VectorPathValidationResult Failure(IReadOnlyList<VectorPathValidationError> errors) =>
        new(false, errors, 0, 0, 0);
}

public enum VectorPathArcResolutionKind
{
    NoOp = 0,
    LineTo = 1,
    Arc = 2
}

public readonly record struct VectorPathArcResolution(
    VectorPathArcResolutionKind Kind,
    double Rx,
    double Ry,
    double Lambda);

/// <summary>
/// W3C SVG 1.1 Appendix F.6.5/F.6.6 endpoint-to-center normalization and degeneracy handling.
/// Guarantees zero NaN radii and scales out-of-range radii up by <c>sqrt(Lambda)</c>.
/// </summary>
public static class VectorPathArcMath
{
    private const double Epsilon = 1e-12;

    public static VectorPathArcResolution NormalizeEndpointArc(
        double x1,
        double y1,
        double x2,
        double y2,
        double rx,
        double ry,
        double xAxisRotationDeg)
    {
        if (!double.IsFinite(x1) || !double.IsFinite(y1) ||
            !double.IsFinite(x2) || !double.IsFinite(y2) ||
            !double.IsFinite(rx) || !double.IsFinite(ry) ||
            !double.IsFinite(xAxisRotationDeg))
        {
            return new VectorPathArcResolution(VectorPathArcResolutionKind.NoOp, 0.0, 0.0, 0.0);
        }

        // F.6.2: coincident endpoints produce no segment.
        if (Math.Abs(x1 - x2) <= Epsilon && Math.Abs(y1 - y2) <= Epsilon)
        {
            return new VectorPathArcResolution(VectorPathArcResolutionKind.NoOp, 0.0, 0.0, 0.0);
        }

        double absRx = Math.Abs(rx);
        double absRy = Math.Abs(ry);

        // F.6.2: zero semi-axis degenerates to a straight line segment.
        if (absRx <= Epsilon || absRy <= Epsilon)
        {
            return new VectorPathArcResolution(VectorPathArcResolutionKind.LineTo, 0.0, 0.0, 0.0);
        }

        // F.6.5.1: align to ellipse coordinate axes.
        double phiRad = xAxisRotationDeg * MathConstants.DegToRad;
        (double sinPhi, double cosPhi) = Math.SinCos(phiRad);
        double dx2 = (x1 - x2) * 0.5;
        double dy2 = (y1 - y2) * 0.5;
        double x1p = (cosPhi * dx2) + (sinPhi * dy2);
        double y1p = (-sinPhi * dx2) + (cosPhi * dy2);

        // F.6.6.2: check whether radii are large enough to reach both endpoints.
        double lambda = ((x1p * x1p) / (absRx * absRx)) + ((y1p * y1p) / (absRy * absRy));
        if (lambda > 1.0)
        {
            double scale = Math.Sqrt(lambda);
            absRx *= scale;
            absRy *= scale;
        }

        return new VectorPathArcResolution(VectorPathArcResolutionKind.Arc, absRx, absRy, lambda);
    }
}

/// <summary>
/// Pre-allocates zero native Skia objects; validates entire declarative vector path
/// streams (domain isolation, numerical finiteness, SVG/script safety, resource limits,
/// and coordinate/scale compatibility) before rendering.
/// </summary>
public static class VectorPathValidator
{
    public const string NullDocumentCode = "VP_NULL_DOCUMENT";
    public const string EmptyCommandsCode = "VP_EMPTY_COMMANDS";
    public const string ResourceLimitCode = "VP_RESOURCE_LIMIT";
    public const string UnsafeTokenCode = "VP_UNSAFE_PAYLOAD";
    public const string DomainMismatchCode = "VP_DOMAIN_MIXING";
    public const string InvalidGeometryCode = "VP_INVALID_GEOMETRY";
    public const string NonFiniteValueCode = "VP_NON_FINITE";
    public const string InvalidTransformCode = "VP_INVALID_TRANSFORM";
    public const string NonLinearAxisMixingCode = "VP_NON_LINEAR_AXIS_MIXING";
    public const string InvalidStyleCode = "VP_INVALID_STYLE";

    public static VectorPathValidationResult Validate(
        VectorPathDocument? document,
        PriceScaleType priceScale = PriceScaleType.Linear)
    {
        if (document is null)
        {
            return VectorPathValidationResult.Failure(new[]
            {
                new VectorPathValidationError(NullDocumentCode, "VectorPathDocument must not be null.")
            });
        }

        var errors = new List<VectorPathValidationError>();

        ValidateSafeMetadata(document.Id, nameof(document.Id), errors);
        ValidateSafeMetadata(document.Label, nameof(document.Label), errors);

        if (!Enum.IsDefined(document.Domain))
        {
            errors.Add(new VectorPathValidationError(DomainMismatchCode, $"Unknown coordinate domain '{document.Domain}'."));
        }

        if (!Enum.IsDefined(priceScale))
        {
            errors.Add(new VectorPathValidationError(InvalidTransformCode, $"Unknown PriceScale '{priceScale}'."));
        }

        ValidateTransform(document.Domain, document.Transform, priceScale, errors);
        ValidateStyle(document.Style, errors);

        if (document.Commands is null || document.Commands.Count == 0)
        {
            errors.Add(new VectorPathValidationError(EmptyCommandsCode, "Commands must contain at least one MoveTo command."));
            return VectorPathValidationResult.Failure(errors);
        }

        if (document.Commands.Count > VectorPathLimits.MaxCommands)
        {
            errors.Add(new VectorPathValidationError(
                ResourceLimitCode,
                $"Command count {document.Commands.Count} exceeds limit {VectorPathLimits.MaxCommands}."));
            return VectorPathValidationResult.Failure(errors);
        }

        int subpaths = 0;
        int controlPoints = 0;
        int estimatedVertices = 0;
        bool hasCurrentPoint = false;

        for (int i = 0; i < document.Commands.Count; i++)
        {
            VectorPathCommand? cmd = document.Commands[i];
            if (cmd is null)
            {
                errors.Add(new VectorPathValidationError(InvalidGeometryCode, "Command must not be null.", i));
                continue;
            }

            if (!Enum.IsDefined(cmd.Kind))
            {
                errors.Add(new VectorPathValidationError(InvalidGeometryCode, $"Unknown command kind '{cmd.Kind}'.", i));
                continue;
            }

            if (i == 0 && cmd.Kind != VectorPathCommandKind.MoveTo)
            {
                errors.Add(new VectorPathValidationError(
                    InvalidGeometryCode,
                    $"First command must be MoveTo; found {cmd.Kind}.",
                    i));
            }

            switch (cmd.Kind)
            {
                case VectorPathCommandKind.MoveTo:
                    ValidatePoint(cmd.Point, document.Domain, "Point", i, errors);
                    subpaths++;
                    controlPoints += 1;
                    estimatedVertices += 1;
                    hasCurrentPoint = true;
                    break;

                case VectorPathCommandKind.LineTo:
                    if (!hasCurrentPoint)
                    {
                        errors.Add(new VectorPathValidationError(InvalidGeometryCode, "LineTo requires an open subpath.", i));
                    }

                    ValidatePoint(cmd.Point, document.Domain, "Point", i, errors);
                    controlPoints += 1;
                    estimatedVertices += 1;
                    break;

                case VectorPathCommandKind.QuadTo:
                    if (!hasCurrentPoint)
                    {
                        errors.Add(new VectorPathValidationError(InvalidGeometryCode, "QuadTo requires an open subpath.", i));
                    }

                    ValidatePoint(cmd.Control1, document.Domain, "Control1", i, errors);
                    ValidatePoint(cmd.Point, document.Domain, "Point", i, errors);
                    controlPoints += 2;
                    estimatedVertices += VectorPathLimits.EstimatedVerticesPerQuadOrCubic;
                    break;

                case VectorPathCommandKind.CubicTo:
                    if (!hasCurrentPoint)
                    {
                        errors.Add(new VectorPathValidationError(InvalidGeometryCode, "CubicTo requires an open subpath.", i));
                    }

                    ValidatePoint(cmd.Control1, document.Domain, "Control1", i, errors);
                    ValidatePoint(cmd.Control2, document.Domain, "Control2", i, errors);
                    ValidatePoint(cmd.Point, document.Domain, "Point", i, errors);
                    controlPoints += 3;
                    estimatedVertices += VectorPathLimits.EstimatedVerticesPerQuadOrCubic;
                    break;

                case VectorPathCommandKind.ArcTo:
                    if (!hasCurrentPoint)
                    {
                        errors.Add(new VectorPathValidationError(InvalidGeometryCode, "ArcTo requires an open subpath.", i));
                    }

                    ValidatePoint(cmd.Point, document.Domain, "Point", i, errors);
                    if (!double.IsFinite(cmd.Rx) || !double.IsFinite(cmd.Ry) || !double.IsFinite(cmd.XAxisRotationDeg))
                    {
                        errors.Add(new VectorPathValidationError(NonFiniteValueCode, "ArcTo radii and rotation must be finite.", i));
                    }
                    else
                    {
                        if (Math.Abs(cmd.Rx) > VectorPathLimits.MaxAffineComponentMagnitude ||
                            Math.Abs(cmd.Ry) > VectorPathLimits.MaxAffineComponentMagnitude ||
                            Math.Abs(cmd.XAxisRotationDeg) > 360_000.0)
                        {
                            errors.Add(new VectorPathValidationError(InvalidGeometryCode, "ArcTo parameters exceed numeric bounds.", i));
                        }

                        if (document.Domain == VectorPathCoordinateDomain.DataTimePrice &&
                            (priceScale != PriceScaleType.Linear || Math.Abs(cmd.XAxisRotationDeg) > 1e-9))
                        {
                            errors.Add(new VectorPathValidationError(
                                NonLinearAxisMixingCode,
                                "Rotated ArcTo or non-linear PriceScale ArcTo is prohibited in DataTimePrice domain.",
                                i));
                        }
                    }

                    controlPoints += 1;
                    estimatedVertices += VectorPathLimits.EstimatedVerticesPerArc;
                    break;

                case VectorPathCommandKind.Close:
                    if (!hasCurrentPoint)
                    {
                        errors.Add(new VectorPathValidationError(InvalidGeometryCode, "Close requires an active subpath.", i));
                    }

                    estimatedVertices += 1;
                    break;
            }

            if (subpaths > VectorPathLimits.MaxSubpaths)
            {
                errors.Add(new VectorPathValidationError(
                    ResourceLimitCode,
                    $"Subpath count exceeded limit {VectorPathLimits.MaxSubpaths}.",
                    i));
                break;
            }

            if (controlPoints > VectorPathLimits.MaxControlPoints)
            {
                errors.Add(new VectorPathValidationError(
                    ResourceLimitCode,
                    $"Control point count exceeded limit {VectorPathLimits.MaxControlPoints}.",
                    i));
                break;
            }

            if (estimatedVertices > VectorPathLimits.MaxFlattenedVertices)
            {
                errors.Add(new VectorPathValidationError(
                    ResourceLimitCode,
                    $"Estimated flattened vertex count exceeded limit {VectorPathLimits.MaxFlattenedVertices}.",
                    i));
                break;
            }
        }

        return errors.Count == 0
            ? VectorPathValidationResult.Success(subpaths, controlPoints, estimatedVertices)
            : VectorPathValidationResult.Failure(errors);
    }

    public static bool ContainsDisallowedPayload(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (ChartSpecValidator.ContainsUnsafeToken(text))
        {
            return true;
        }

        return text.Contains("<svg", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<?xml", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<!doctype", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<html", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<foreignobject", StringComparison.OrdinalIgnoreCase)
            || text.Contains("data:image/", StringComparison.OrdinalIgnoreCase)
            || text.Contains("base64,", StringComparison.OrdinalIgnoreCase)
            || text.Contains("sksl", StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateSafeMetadata(string? value, string fieldName, List<VectorPathValidationError> errors)
    {
        if (value is null)
        {
            return;
        }

        if (value.Length > VectorPathLimits.MaxMetadataStringLength)
        {
            errors.Add(new VectorPathValidationError(
                ResourceLimitCode,
                $"{fieldName} length {value.Length} exceeds limit {VectorPathLimits.MaxMetadataStringLength}."));
            return;
        }

        if (ContainsDisallowedPayload(value))
        {
            errors.Add(new VectorPathValidationError(
                UnsafeTokenCode,
                $"{fieldName} contains disallowed markup, URL, script, or binary/shader payload."));
        }
    }

    private static void ValidateTransform(
        VectorPathCoordinateDomain domain,
        VectorPathTransform transform,
        PriceScaleType priceScale,
        List<VectorPathValidationError> errors)
    {
        double m11 = transform.M11;
        double m12 = transform.M12;
        double m21 = transform.M21;
        double m22 = transform.M22;
        double ox = transform.OffsetX;
        double oy = transform.OffsetY;

        if (!double.IsFinite(m11) || !double.IsFinite(m12) ||
            !double.IsFinite(m21) || !double.IsFinite(m22) ||
            !double.IsFinite(ox) || !double.IsFinite(oy))
        {
            errors.Add(new VectorPathValidationError(NonFiniteValueCode, "Transform matrix components must be finite."));
            return;
        }

        if (Math.Abs(m11) > VectorPathLimits.MaxAffineComponentMagnitude ||
            Math.Abs(m12) > VectorPathLimits.MaxAffineComponentMagnitude ||
            Math.Abs(m21) > VectorPathLimits.MaxAffineComponentMagnitude ||
            Math.Abs(m22) > VectorPathLimits.MaxAffineComponentMagnitude ||
            Math.Abs(ox) > VectorPathLimits.MaxAffineComponentMagnitude ||
            Math.Abs(oy) > VectorPathLimits.MaxAffineComponentMagnitude)
        {
            errors.Add(new VectorPathValidationError(InvalidTransformCode, "Transform matrix components exceed numeric limits."));
            return;
        }

        if (domain == VectorPathCoordinateDomain.DataTimePrice)
        {
            if (transform.HasRotationOrShear)
            {
                errors.Add(new VectorPathValidationError(
                    NonLinearAxisMixingCode,
                    "Rotation or shear transform is prohibited in DataTimePrice domain."));
            }
            else if (priceScale != PriceScaleType.Linear && !transform.IsIdentity)
            {
                errors.Add(new VectorPathValidationError(
                    NonLinearAxisMixingCode,
                    $"Non-identity affine transform is prohibited in DataTimePrice domain when PriceScale is {priceScale}."));
            }
        }
    }

    private static void ValidateStyle(VectorPathStyle? style, List<VectorPathValidationError> errors)
    {
        if (style is null)
        {
            errors.Add(new VectorPathValidationError(InvalidStyleCode, "VectorPathStyle must not be null."));
            return;
        }

        if (!double.IsFinite(style.StrokeWidthPx) ||
            style.StrokeWidthPx < VectorPathLimits.MinStrokeWidthPx ||
            style.StrokeWidthPx > VectorPathLimits.MaxStrokeWidthPx)
        {
            errors.Add(new VectorPathValidationError(
                InvalidStyleCode,
                $"StrokeWidthPx must be within [{VectorPathLimits.MinStrokeWidthPx}, {VectorPathLimits.MaxStrokeWidthPx}]."));
        }

        if (!double.IsFinite(style.StrokeOpacity) ||
            style.StrokeOpacity < VectorPathLimits.MinOpacity ||
            style.StrokeOpacity > VectorPathLimits.MaxOpacity)
        {
            errors.Add(new VectorPathValidationError(InvalidStyleCode, "StrokeOpacity must be within [0.0, 1.0]."));
        }

        if (!double.IsFinite(style.FillOpacity) ||
            style.FillOpacity < VectorPathLimits.MinOpacity ||
            style.FillOpacity > VectorPathLimits.MaxOpacity)
        {
            errors.Add(new VectorPathValidationError(InvalidStyleCode, "FillOpacity must be within [0.0, 1.0]."));
        }

        if (!float.IsFinite(style.MiterLimit) ||
            style.MiterLimit < VectorPathLimits.MinMiterLimit ||
            style.MiterLimit > VectorPathLimits.MaxMiterLimit)
        {
            errors.Add(new VectorPathValidationError(
                InvalidStyleCode,
                $"MiterLimit must be within [{VectorPathLimits.MinMiterLimit}, {VectorPathLimits.MaxMiterLimit}]."));
        }

        if (!Enum.IsDefined(style.StrokeDash) ||
            !Enum.IsDefined(style.LineCap) ||
            !Enum.IsDefined(style.LineJoin) ||
            !Enum.IsDefined(style.FillRule))
        {
            errors.Add(new VectorPathValidationError(InvalidStyleCode, "Style contains an undefined enum value."));
        }
    }

    private static void ValidatePoint(
        VectorPathPoint? point,
        VectorPathCoordinateDomain expectedDomain,
        string pointRole,
        int commandIndex,
        List<VectorPathValidationError> errors)
    {
        if (point is null)
        {
            errors.Add(new VectorPathValidationError(InvalidGeometryCode, $"{pointRole} is required.", commandIndex));
            return;
        }

        if (point.Domain != expectedDomain)
        {
            errors.Add(new VectorPathValidationError(
                DomainMismatchCode,
                $"{pointRole} domain '{point.Domain}' does not match document domain '{expectedDomain}'.",
                commandIndex));
            return;
        }

        if (expectedDomain == VectorPathCoordinateDomain.NormalizedViewport)
        {
            if (point.Time.HasValue || point.Price.HasValue)
            {
                errors.Add(new VectorPathValidationError(
                    DomainMismatchCode,
                    $"{pointRole} in NormalizedViewport must not carry Time or Price.",
                    commandIndex));
                return;
            }

            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            {
                errors.Add(new VectorPathValidationError(
                    NonFiniteValueCode,
                    $"{pointRole} normalized coordinates must be finite.",
                    commandIndex));
                return;
            }

            if (Math.Abs(point.X) > VectorPathLimits.MaxNormalizedCoordinateMagnitude ||
                Math.Abs(point.Y) > VectorPathLimits.MaxNormalizedCoordinateMagnitude)
            {
                errors.Add(new VectorPathValidationError(
                    InvalidGeometryCode,
                    $"{pointRole} normalized coordinate exceeds magnitude limit {VectorPathLimits.MaxNormalizedCoordinateMagnitude}.",
                    commandIndex));
            }
        }
        else
        {
            if (!point.Time.HasValue || !point.Price.HasValue)
            {
                errors.Add(new VectorPathValidationError(
                    DomainMismatchCode,
                    $"{pointRole} in DataTimePrice must define both Time and Price.",
                    commandIndex));
                return;
            }

            if (point.X != 0.0 || point.Y != 0.0)
            {
                errors.Add(new VectorPathValidationError(
                    DomainMismatchCode,
                    $"{pointRole} in DataTimePrice must not mix raw viewport X/Y values.",
                    commandIndex));
                return;
            }

            if (Math.Abs(point.Price.Value) > VectorPathLimits.MaxDataPriceMagnitude)
            {
                errors.Add(new VectorPathValidationError(
                    InvalidGeometryCode,
                    $"{pointRole} Price exceeds magnitude limit {VectorPathLimits.MaxDataPriceMagnitude}.",
                    commandIndex));
            }
        }
    }
}

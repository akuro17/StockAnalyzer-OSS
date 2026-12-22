using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services.ChartSpec;

namespace StockAnalyzer.Core.Drawing;

public sealed record TransformedGroupValidationError(string Code, string Message, Guid? GroupId = null);

public sealed record TransformedGroupValidationResult(
    bool IsValid,
    IReadOnlyList<TransformedGroupValidationError> Errors,
    int MaxDepthObserved,
    int TotalFlattenedObjects)
{
    public static TransformedGroupValidationResult Success(int maxDepth, int flattenedCount) =>
        new(true, Array.Empty<TransformedGroupValidationError>(), maxDepth, flattenedCount);

    public static TransformedGroupValidationResult Failure(IReadOnlyList<TransformedGroupValidationError> errors) =>
        new(false, errors, 0, 0);
}

/// <summary>
/// Strict DAG, transform-invertibility, resource-cap, domain-isolation, and AI/User ownership
/// validator for <see cref="TransformedGroupRecord"/> hierarchies.
/// </summary>
public static class TransformedGroupValidator
{
    public const string EmptyGuidCode = "EMPTY_GUID";
    public const string SelfLoopCode = "SELF_LOOP";
    public const string CycleDetectedCode = "CYCLE_DETECTED";
    public const string SingleParentViolationCode = "SINGLE_PARENT_VIOLATION";
    public const string MaxDepthExceededCode = "MAX_DEPTH_EXCEEDED";
    public const string MaxChildrenExceededCode = "MAX_CHILDREN_EXCEEDED";
    public const string MaxFlattenedObjectsExceededCode = "MAX_FLATTENED_OBJECTS_EXCEEDED";
    public const string DomainMismatchCode = "DOMAIN_MISMATCH";
    public const string NonLinearAxisTransformCode = "NONLINEAR_AXIS_TRANSFORM_UNSUPPORTED";
    public const string SingularOrInvalidTransformCode = "SINGULAR_OR_INVALID_TRANSFORM";
    public const string PermissionDeniedCode = "PERMISSION_DENIED";
    public const string InvalidNameCode = "INVALID_NAME";
    public const string DanglingSubgroupCode = "DANGLING_SUBGROUP";

    private enum VisitColor : byte
    {
        White = 0,
        Gray = 1,
        Black = 2
    }

    public static TransformedGroupValidationResult ValidateTransform(
        GroupTransform2D transform,
        GroupCoordinateDomain domain,
        PriceScaleType priceScale = PriceScaleType.Linear,
        Guid? groupId = null)
    {
        var errors = new List<TransformedGroupValidationError>();
        ValidateTransformCore(transform, domain, priceScale, groupId, errors);
        return errors.Count == 0
            ? TransformedGroupValidationResult.Success(0, 0)
            : TransformedGroupValidationResult.Failure(errors);
    }

    public static TransformedGroupValidationResult ValidateGraph(
        IReadOnlyList<TransformedGroupRecord>? groups,
        PriceScaleType priceScale = PriceScaleType.Linear)
    {
        if (groups is null)
        {
            return TransformedGroupValidationResult.Failure(new[]
            {
                new TransformedGroupValidationError(InvalidNameCode, "Group collection must not be null.")
            });
        }

        if (groups.Count == 0)
        {
            return TransformedGroupValidationResult.Success(0, 0);
        }

        var errors = new List<TransformedGroupValidationError>();
        var groupMap = new Dictionary<Guid, TransformedGroupRecord>(groups.Count);
        var childParents = new Dictionary<Guid, Guid>();

        for (int i = 0; i < groups.Count; i++)
        {
            TransformedGroupRecord? grp = groups[i];
            if (grp is null)
            {
                errors.Add(new TransformedGroupValidationError(InvalidNameCode, "Group record must not be null."));
                continue;
            }

            if (grp.GroupId == Guid.Empty)
            {
                errors.Add(new TransformedGroupValidationError(EmptyGuidCode, "GroupId must not be Guid.Empty.", grp.GroupId));
                continue;
            }

            if (!groupMap.TryAdd(grp.GroupId, grp))
            {
                errors.Add(new TransformedGroupValidationError(SingleParentViolationCode, $"Duplicate GroupId '{grp.GroupId}'.", grp.GroupId));
                continue;
            }

            if (string.IsNullOrWhiteSpace(grp.Name) ||
                grp.Name.Length > TransformedGroupLimits.CatalogNameMaxLength ||
                ChartSpecValidator.ContainsUnsafeToken(grp.Name))
            {
                errors.Add(new TransformedGroupValidationError(InvalidNameCode, "Group name is invalid or contains unsafe tokens.", grp.GroupId));
            }

            if (!Enum.IsDefined(grp.Owner) || !Enum.IsDefined(grp.Domain))
            {
                errors.Add(new TransformedGroupValidationError(DomainMismatchCode, "Group owner or domain is undefined.", grp.GroupId));
            }

            ValidateTransformCore(grp.Transform, grp.Domain, priceScale, grp.GroupId, errors);

            if (grp.Children is null)
            {
                errors.Add(new TransformedGroupValidationError(InvalidNameCode, "Group Children list must not be null.", grp.GroupId));
                continue;
            }

            if (grp.Children.Count > TransformedGroupLimits.MaxChildrenPerGroup)
            {
                errors.Add(new TransformedGroupValidationError(
                    MaxChildrenExceededCode,
                    $"Group children count {grp.Children.Count} exceeds limit {TransformedGroupLimits.MaxChildrenPerGroup}.",
                    grp.GroupId));
            }

            var seenWithinGroup = new HashSet<Guid>();
            for (int c = 0; c < grp.Children.Count; c++)
            {
                TransformedGroupChildRef? child = grp.Children[c];
                if (child is null || child.ChildId == Guid.Empty)
                {
                    errors.Add(new TransformedGroupValidationError(EmptyGuidCode, "ChildId must not be empty.", grp.GroupId));
                    continue;
                }

                if (child.ChildId == grp.GroupId)
                {
                    errors.Add(new TransformedGroupValidationError(SelfLoopCode, "Group cannot reference itself.", grp.GroupId));
                    continue;
                }

                if (!seenWithinGroup.Add(child.ChildId))
                {
                    errors.Add(new TransformedGroupValidationError(SingleParentViolationCode, $"Duplicate child '{child.ChildId}' inside group.", grp.GroupId));
                    continue;
                }

                if (!childParents.TryAdd(child.ChildId, grp.GroupId))
                {
                    errors.Add(new TransformedGroupValidationError(SingleParentViolationCode, $"Child '{child.ChildId}' already belongs to another group.", grp.GroupId));
                }

                if (child.Domain != grp.Domain)
                {
                    errors.Add(new TransformedGroupValidationError(
                        DomainMismatchCode,
                        $"Child domain '{child.Domain}' does not match parent group domain '{grp.Domain}'.",
                        grp.GroupId));
                }

                if (grp.Owner == DrawingOwnerKind.Ai && child.Owner == DrawingOwnerKind.User)
                {
                    errors.Add(new TransformedGroupValidationError(
                        PermissionDeniedCode,
                        "AI-owned group cannot reference User-owned object or subgroup.",
                        grp.GroupId));
                }
            }
        }

        // Verify subgroup targets exist and check subgroup domain/ownership consistency against target group definitions.
        foreach (TransformedGroupRecord grp in groupMap.Values)
        {
            if (grp.Children is null) continue;
            foreach (TransformedGroupChildRef child in grp.Children)
            {
                if (child is null || !child.IsSubgroup) continue;
                if (!groupMap.TryGetValue(child.ChildId, out TransformedGroupRecord? subGroup))
                {
                    errors.Add(new TransformedGroupValidationError(DanglingSubgroupCode, $"Subgroup '{child.ChildId}' does not exist.", grp.GroupId));
                    continue;
                }

                if (subGroup.Domain != grp.Domain)
                {
                    errors.Add(new TransformedGroupValidationError(DomainMismatchCode, $"Subgroup domain '{subGroup.Domain}' differs from '{grp.Domain}'.", grp.GroupId));
                }

                if (grp.Owner == DrawingOwnerKind.Ai && subGroup.Owner == DrawingOwnerKind.User)
                {
                    errors.Add(new TransformedGroupValidationError(PermissionDeniedCode, "AI-owned group cannot contain User-owned subgroup.", grp.GroupId));
                }
            }
        }

        if (errors.Count > 0)
        {
            return TransformedGroupValidationResult.Failure(errors);
        }

        var colors = new Dictionary<Guid, VisitColor>(groupMap.Count);
        var memoDepth = new Dictionary<Guid, int>(groupMap.Count);
        var memoLeaves = new Dictionary<Guid, int>(groupMap.Count);

        int maxDepth = 0;
        int totalRootLeaves = 0;

        foreach (Guid gid in groupMap.Keys)
        {
            if (!TryInspectSubtree(gid, groupMap, colors, memoDepth, memoLeaves, errors, out int depth, out int leaves))
            {
                return TransformedGroupValidationResult.Failure(errors);
            }

            if (depth > maxDepth) maxDepth = depth;
            if (!childParents.ContainsKey(gid))
            {
                totalRootLeaves += leaves;
            }
        }

        if (maxDepth > TransformedGroupLimits.MaxNestingDepth)
        {
            errors.Add(new TransformedGroupValidationError(
                MaxDepthExceededCode,
                $"Group hierarchy depth {maxDepth} exceeds limit {TransformedGroupLimits.MaxNestingDepth}."));
        }

        if (totalRootLeaves > TransformedGroupLimits.MaxFlattenedObjects)
        {
            errors.Add(new TransformedGroupValidationError(
                MaxFlattenedObjectsExceededCode,
                $"Flattened object count {totalRootLeaves} exceeds limit {TransformedGroupLimits.MaxFlattenedObjects}."));
        }

        return errors.Count == 0
            ? TransformedGroupValidationResult.Success(maxDepth, totalRootLeaves)
            : TransformedGroupValidationResult.Failure(errors);
    }

    private static bool TryInspectSubtree(
        Guid groupId,
        Dictionary<Guid, TransformedGroupRecord> groupMap,
        Dictionary<Guid, VisitColor> colors,
        Dictionary<Guid, int> memoDepth,
        Dictionary<Guid, int> memoLeaves,
        List<TransformedGroupValidationError> errors,
        out int depth,
        out int leaves)
    {
        if (colors.TryGetValue(groupId, out VisitColor color))
        {
            if (color == VisitColor.Gray)
            {
                errors.Add(new TransformedGroupValidationError(CycleDetectedCode, $"Cycle detected involving group '{groupId}'.", groupId));
                depth = 0;
                leaves = 0;
                return false;
            }

            depth = memoDepth[groupId];
            leaves = memoLeaves[groupId];
            return true;
        }

        colors[groupId] = VisitColor.Gray;
        TransformedGroupRecord grp = groupMap[groupId];

        int maxChildSubtreeDepth = 0;
        int leafCount = 0;
        foreach (TransformedGroupChildRef child in grp.Children)
        {
            if (child.IsSubgroup)
            {
                if (!TryInspectSubtree(child.ChildId, groupMap, colors, memoDepth, memoLeaves, errors, out int childDepth, out int childLeaves))
                {
                    depth = 0;
                    leaves = 0;
                    return false;
                }

                maxChildSubtreeDepth = Math.Max(maxChildSubtreeDepth, 1 + childDepth);
                leafCount += childLeaves;
            }
            else
            {
                leafCount += 1;
            }

            if (leafCount > TransformedGroupLimits.MaxFlattenedObjects)
            {
                errors.Add(new TransformedGroupValidationError(
                    MaxFlattenedObjectsExceededCode,
                    $"Flattened object count exceeded limit {TransformedGroupLimits.MaxFlattenedObjects}.",
                    groupId));
                depth = 0;
                leaves = 0;
                return false;
            }
        }

        colors[groupId] = VisitColor.Black;
        memoDepth[groupId] = maxChildSubtreeDepth;
        memoLeaves[groupId] = leafCount;
        depth = maxChildSubtreeDepth;
        leaves = leafCount;
        return true;
    }

    private static void ValidateTransformCore(
        GroupTransform2D transform,
        GroupCoordinateDomain domain,
        PriceScaleType priceScale,
        Guid? groupId,
        List<TransformedGroupValidationError> errors)
    {
        if (!double.IsFinite(transform.PivotX) || !double.IsFinite(transform.PivotY) ||
            !double.IsFinite(transform.TranslateX) || !double.IsFinite(transform.TranslateY) ||
            !double.IsFinite(transform.RotationDeg) ||
            !double.IsFinite(transform.ScaleX) || !double.IsFinite(transform.ScaleY))
        {
            errors.Add(new TransformedGroupValidationError(SingularOrInvalidTransformCode, "All transform parameters must be finite.", groupId));
            return;
        }

        if (Math.Abs(transform.PivotX) > TransformedGroupLimits.MaxPivotMagnitude ||
            Math.Abs(transform.PivotY) > TransformedGroupLimits.MaxPivotMagnitude ||
            Math.Abs(transform.TranslateX) > TransformedGroupLimits.MaxTranslationMagnitude ||
            Math.Abs(transform.TranslateY) > TransformedGroupLimits.MaxTranslationMagnitude ||
            Math.Abs(transform.RotationDeg) > TransformedGroupLimits.MaxRotationDegrees ||
            Math.Abs(transform.ScaleX) > TransformedGroupLimits.MaxScaleMagnitude ||
            Math.Abs(transform.ScaleY) > TransformedGroupLimits.MaxScaleMagnitude)
        {
            errors.Add(new TransformedGroupValidationError(SingularOrInvalidTransformCode, "Transform parameters exceed finite bounds.", groupId));
            return;
        }

        if (Math.Abs(transform.ScaleX) < TransformedGroupLimits.MinScaleMagnitude ||
            Math.Abs(transform.ScaleY) < TransformedGroupLimits.MinScaleMagnitude)
        {
            errors.Add(new TransformedGroupValidationError(
                SingularOrInvalidTransformCode,
                $"Scale magnitudes must be at least {TransformedGroupLimits.MinScaleMagnitude}.",
                groupId));
            return;
        }

        AffineMatrix2D matrix = transform.ToMatrix();
        if (!matrix.TryInvert(out _))
        {
            errors.Add(new TransformedGroupValidationError(
                SingularOrInvalidTransformCode,
                $"Transform matrix is near-singular (|det| < {TransformedGroupLimits.MinDeterminantMagnitude}).",
                groupId));
            return;
        }

        if (domain == GroupCoordinateDomain.DataTimePriceLinear &&
            priceScale != PriceScaleType.Linear &&
            (Math.Abs(transform.RotationDeg) > 1e-9 || Math.Abs(transform.ScaleX - transform.ScaleY) > 1e-9))
        {
            errors.Add(new TransformedGroupValidationError(
                NonLinearAxisTransformCode,
                $"Rotation or non-uniform scale on DataTimePriceLinear is unsupported under {priceScale}.",
                groupId));
        }
    }
}

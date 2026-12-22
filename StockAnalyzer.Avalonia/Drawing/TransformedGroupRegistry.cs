using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Drawing;

public readonly record struct FlattenedGroupObject(
    Guid ObjectId,
    AffineMatrix2D WorldTransform,
    int Depth);

/// <summary>
/// Pure-logic hierarchical registry for transformed groups (<see cref="TransformedGroupRecord"/>).
/// Validates DAG structure, max depth (8), max children (64), max flattened objects (512),
/// invertible affine matrices, domain isolation, and AI/User ownership atomically before commit.
/// Keeps legacy <see cref="ObjectLinkGroupRegistry"/> untouched.
/// </summary>
public sealed class TransformedGroupRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, TransformedGroupRecord> _groups = new();
    private readonly Dictionary<Guid, Guid> _parentByChild = new();

    public int GroupCount
    {
        get
        {
            lock (_gate)
            {
                return _groups.Count;
            }
        }
    }

    public IReadOnlyList<TransformedGroupRecord> SnapshotGroups()
    {
        lock (_gate)
        {
            return _groups.Values.ToArray();
        }
    }

    public bool TryGetGroup(Guid groupId, out TransformedGroupRecord? group)
    {
        lock (_gate)
        {
            return _groups.TryGetValue(groupId, out group);
        }
    }

    public TransformedGroupValidationResult TryAddOrUpdateGroup(
        TransformedGroupRecord record,
        PriceScaleType priceScale = PriceScaleType.Linear)
    {
        ArgumentNullException.ThrowIfNull(record);

        lock (_gate)
        {
            var candidateList = new List<TransformedGroupRecord>(_groups.Count + 1);
            foreach (var existing in _groups.Values)
            {
                if (existing.GroupId != record.GroupId)
                {
                    candidateList.Add(existing);
                }
            }
            candidateList.Add(record);

            TransformedGroupValidationResult validation = TransformedGroupValidator.ValidateGraph(candidateList, priceScale);
            if (!validation.IsValid)
            {
                return validation;
            }

            if (_groups.TryGetValue(record.GroupId, out TransformedGroupRecord? oldRecord))
            {
                foreach (TransformedGroupChildRef oldChild in oldRecord.Children)
                {
                    _parentByChild.Remove(oldChild.ChildId);
                }
            }

            _groups[record.GroupId] = record;
            foreach (TransformedGroupChildRef child in record.Children)
            {
                _parentByChild[child.ChildId] = record.GroupId;
            }

            return validation;
        }
    }

    public bool TryRemoveGroup(Guid groupId)
    {
        lock (_gate)
        {
            if (!_groups.Remove(groupId, out TransformedGroupRecord? removed))
            {
                return false;
            }

            foreach (TransformedGroupChildRef child in removed.Children)
            {
                _parentByChild.Remove(child.ChildId);
            }

            return true;
        }
    }

    public bool TryResolveWorldTransform(Guid nodeId, out AffineMatrix2D worldTransform)
    {
        lock (_gate)
        {
            worldTransform = AffineMatrix2D.Identity;
            if (nodeId == Guid.Empty)
            {
                return false;
            }

            // Collect ancestor chain [nodeGroup -> ... -> root] up to MaxNestingDepth + 2 hops.
            Span<AffineMatrix2D> chain = stackalloc AffineMatrix2D[TransformedGroupLimits.MaxNestingDepth + 2];
            int count = 0;

            if (_groups.TryGetValue(nodeId, out TransformedGroupRecord? selfGroup))
            {
                chain[count++] = selfGroup.Transform.ToMatrix();
            }

            Guid current = nodeId;
            while (_parentByChild.TryGetValue(current, out Guid parentId) &&
                   _groups.TryGetValue(parentId, out TransformedGroupRecord? parentGroup))
            {
                if (count >= chain.Length)
                {
                    return false;
                }

                chain[count++] = parentGroup.Transform.ToMatrix();
                current = parentId;
            }

            if (count == 0)
            {
                return false;
            }

            AffineMatrix2D composed = AffineMatrix2D.Identity;
            for (int i = count - 1; i >= 0; i--)
            {
                composed = AffineMatrix2D.Multiply(composed, chain[i]);
            }

            worldTransform = composed;
            return true;
        }
    }

    public bool TryHitTestInverseTransform(
        Guid nodeId,
        double worldX,
        double worldY,
        out double localX,
        out double localY)
    {
        localX = 0.0;
        localY = 0.0;
        if (!TryResolveWorldTransform(nodeId, out AffineMatrix2D world))
        {
            return false;
        }

        if (!world.TryInvert(out AffineMatrix2D inverse))
        {
            return false;
        }

        (localX, localY) = inverse.TransformPoint(worldX, worldY);
        return double.IsFinite(localX) && double.IsFinite(localY);
    }

    public IReadOnlyList<FlattenedGroupObject> FlattenObjects(Guid rootGroupId)
    {
        lock (_gate)
        {
            if (!_groups.TryGetValue(rootGroupId, out TransformedGroupRecord? root))
            {
                return Array.Empty<FlattenedGroupObject>();
            }

            var output = new List<FlattenedGroupObject>();
            FlattenPreOrder(root, root.Transform.ToMatrix(), depth: 0, output);
            return output;
        }
    }

    private void FlattenPreOrder(
        TransformedGroupRecord group,
        AffineMatrix2D groupWorld,
        int depth,
        List<FlattenedGroupObject> output)
    {
        if (depth > TransformedGroupLimits.MaxNestingDepth ||
            output.Count >= TransformedGroupLimits.MaxFlattenedObjects)
        {
            return;
        }

        foreach (TransformedGroupChildRef child in group.Children)
        {
            if (output.Count >= TransformedGroupLimits.MaxFlattenedObjects)
            {
                return;
            }

            if (child.IsSubgroup)
            {
                if (_groups.TryGetValue(child.ChildId, out TransformedGroupRecord? subgroup))
                {
                    AffineMatrix2D childWorld = AffineMatrix2D.Multiply(groupWorld, subgroup.Transform.ToMatrix());
                    FlattenPreOrder(subgroup, childWorld, depth + 1, output);
                }
            }
            else
            {
                output.Add(new FlattenedGroupObject(child.ChildId, groupWorld, depth));
            }
        }
    }
}

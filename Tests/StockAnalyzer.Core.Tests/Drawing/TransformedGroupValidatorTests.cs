using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

public sealed class TransformedGroupValidatorTests
{
    [Fact]
    public void GroupTransform2D_ComposesPivotScaleRotateTranslate_AndInvertsAccurately()
    {
        var t = new GroupTransform2D(
            PivotX: 10.0,
            PivotY: 20.0,
            TranslateX: 5.0,
            TranslateY: -3.0,
            RotationDeg: 90.0,
            ScaleX: 2.0,
            ScaleY: -1.0);

        AffineMatrix2D m = t.ToMatrix();
        Assert.Equal(-2.0, m.Determinant, 6);
        Assert.True(m.TryInvert(out AffineMatrix2D inv));

        (double wx, double wy) = m.TransformPoint(14.0, 22.0);
        (double rx, double ry) = inv.TransformPoint(wx, wy);
        Assert.Equal(14.0, rx, 6);
        Assert.Equal(22.0, ry, 6);
    }

    [Fact]
    public void ValidateTransform_RejectsSingularity_AndNonLinearAxisMixing()
    {
        TransformedGroupValidationResult zeroScale = TransformedGroupValidator.ValidateTransform(
            new GroupTransform2D(ScaleX: 0.0, ScaleY: 1.0),
            GroupCoordinateDomain.NormalizedScreenOverlay);
        Assert.False(zeroScale.IsValid);
        Assert.Contains(zeroScale.Errors, e => e.Code == TransformedGroupValidator.SingularOrInvalidTransformCode);

        TransformedGroupValidationResult tinyDet = TransformedGroupValidator.ValidateTransform(
            new GroupTransform2D(ScaleX: 1e-4, ScaleY: 5e-5),
            GroupCoordinateDomain.NormalizedScreenOverlay);
        Assert.False(tinyDet.IsValid);

        TransformedGroupValidationResult nonLinearRotate = TransformedGroupValidator.ValidateTransform(
            new GroupTransform2D(RotationDeg: 30.0),
            GroupCoordinateDomain.DataTimePriceLinear,
            PriceScaleType.Log);
        Assert.False(nonLinearRotate.IsValid);
        Assert.Contains(nonLinearRotate.Errors, e => e.Code == TransformedGroupValidator.NonLinearAxisTransformCode);

        TransformedGroupValidationResult linearRotate = TransformedGroupValidator.ValidateTransform(
            new GroupTransform2D(RotationDeg: 30.0),
            GroupCoordinateDomain.DataTimePriceLinear,
            PriceScaleType.Linear);
        Assert.True(linearRotate.IsValid);
    }

    [Fact]
    public void ValidateGraph_RejectsCycle_SelfLoop_SingleParentViolation_AndAiOwningUser()
    {
        Guid g1 = Guid.NewGuid();
        Guid g2 = Guid.NewGuid();
        Guid leaf = Guid.NewGuid();

        // Cycle g1 -> g2 -> g1
        var cycle = new[]
        {
            new TransformedGroupRecord(g1, "G1", DrawingOwnerKind.User, GroupCoordinateDomain.NormalizedScreenOverlay, GroupTransform2D.Identity,
                new[] { new TransformedGroupChildRef(g2, true, GroupCoordinateDomain.NormalizedScreenOverlay, DrawingOwnerKind.User) }),
            new TransformedGroupRecord(g2, "G2", DrawingOwnerKind.User, GroupCoordinateDomain.NormalizedScreenOverlay, GroupTransform2D.Identity,
                new[] { new TransformedGroupChildRef(g1, true, GroupCoordinateDomain.NormalizedScreenOverlay, DrawingOwnerKind.User) })
        };
        Assert.Contains(TransformedGroupValidator.ValidateGraph(cycle).Errors, e => e.Code == TransformedGroupValidator.CycleDetectedCode);

        // Self loop
        var selfLoop = new[]
        {
            new TransformedGroupRecord(g1, "G1", DrawingOwnerKind.User, GroupCoordinateDomain.NormalizedScreenOverlay, GroupTransform2D.Identity,
                new[] { new TransformedGroupChildRef(g1, true, GroupCoordinateDomain.NormalizedScreenOverlay, DrawingOwnerKind.User) })
        };
        Assert.Contains(TransformedGroupValidator.ValidateGraph(selfLoop).Errors, e => e.Code == TransformedGroupValidator.SelfLoopCode);

        // Single parent violation
        var sharedChild = new[]
        {
            new TransformedGroupRecord(g1, "G1", DrawingOwnerKind.User, GroupCoordinateDomain.NormalizedScreenOverlay, GroupTransform2D.Identity,
                new[] { new TransformedGroupChildRef(leaf, false, GroupCoordinateDomain.NormalizedScreenOverlay, DrawingOwnerKind.User) }),
            new TransformedGroupRecord(g2, "G2", DrawingOwnerKind.User, GroupCoordinateDomain.NormalizedScreenOverlay, GroupTransform2D.Identity,
                new[] { new TransformedGroupChildRef(leaf, false, GroupCoordinateDomain.NormalizedScreenOverlay, DrawingOwnerKind.User) })
        };
        Assert.Contains(TransformedGroupValidator.ValidateGraph(sharedChild).Errors, e => e.Code == TransformedGroupValidator.SingleParentViolationCode);

        // AI-owned group referencing User-owned child
        var aiOwnsUser = new[]
        {
            new TransformedGroupRecord(g1, "AiGroup", DrawingOwnerKind.Ai, GroupCoordinateDomain.NormalizedScreenOverlay, GroupTransform2D.Identity,
                new[] { new TransformedGroupChildRef(leaf, false, GroupCoordinateDomain.NormalizedScreenOverlay, DrawingOwnerKind.User) })
        };
        Assert.Contains(TransformedGroupValidator.ValidateGraph(aiOwnsUser).Errors, e => e.Code == TransformedGroupValidator.PermissionDeniedCode);
    }

    [Fact]
    public void ValidateGraph_EnforcesDepthChildrenAndFlattenedCaps_AndDomainIsolation()
    {
        // Depth = 9 (> MaxNestingDepth 8)
        var chain = new List<TransformedGroupRecord>();
        Guid[] ids = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToArray();
        for (int i = 0; i < 9; i++)
        {
            chain.Add(new TransformedGroupRecord(
                ids[i],
                $"Level{i}",
                DrawingOwnerKind.User,
                GroupCoordinateDomain.NormalizedScreenOverlay,
                GroupTransform2D.Identity,
                new[] { new TransformedGroupChildRef(ids[i + 1], true, GroupCoordinateDomain.NormalizedScreenOverlay) }));
        }
        chain.Add(new TransformedGroupRecord(
            ids[9],
            "Level9",
            DrawingOwnerKind.User,
            GroupCoordinateDomain.NormalizedScreenOverlay,
            GroupTransform2D.Identity,
            new[] { new TransformedGroupChildRef(Guid.NewGuid(), false, GroupCoordinateDomain.NormalizedScreenOverlay) }));

        Assert.Contains(TransformedGroupValidator.ValidateGraph(chain).Errors, e => e.Code == TransformedGroupValidator.MaxDepthExceededCode);

        // > 64 children
        var tooManyChildren = Enumerable.Range(0, TransformedGroupLimits.MaxChildrenPerGroup + 1)
            .Select(_ => new TransformedGroupChildRef(Guid.NewGuid(), false, GroupCoordinateDomain.NormalizedScreenOverlay))
            .ToArray();
        var oversizedGroup = new[]
        {
            new TransformedGroupRecord(Guid.NewGuid(), "Huge", DrawingOwnerKind.User, GroupCoordinateDomain.NormalizedScreenOverlay, GroupTransform2D.Identity, tooManyChildren)
        };
        Assert.Contains(TransformedGroupValidator.ValidateGraph(oversizedGroup).Errors, e => e.Code == TransformedGroupValidator.MaxChildrenExceededCode);

        // Domain mixing
        var mixed = new[]
        {
            new TransformedGroupRecord(Guid.NewGuid(), "Mixed", DrawingOwnerKind.User, GroupCoordinateDomain.NormalizedScreenOverlay, GroupTransform2D.Identity,
                new[] { new TransformedGroupChildRef(Guid.NewGuid(), false, GroupCoordinateDomain.DataTimePriceLinear) })
        };
        Assert.Contains(TransformedGroupValidator.ValidateGraph(mixed).Errors, e => e.Code == TransformedGroupValidator.DomainMismatchCode);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class TransformedGroupRegistryTests
{
    [Fact]
    public void Registry_ComposesHierarchicalTransforms_InvertsForHitTesting_AndFlattensDeterministically()
    {
        var registry = new TransformedGroupRegistry();
        Guid leafId = Guid.NewGuid();
        Guid subGroupId = Guid.NewGuid();
        Guid rootGroupId = Guid.NewGuid();

        var subGroup = new TransformedGroupRecord(
            subGroupId,
            "Sub",
            DrawingOwnerKind.User,
            GroupCoordinateDomain.NormalizedScreenOverlay,
            new GroupTransform2D(TranslateX: 5.0, TranslateY: 0.0, RotationDeg: 0.0, ScaleX: 2.0, ScaleY: 2.0),
            new[] { new TransformedGroupChildRef(leafId, false, GroupCoordinateDomain.NormalizedScreenOverlay) });

        var rootGroup = new TransformedGroupRecord(
            rootGroupId,
            "Root",
            DrawingOwnerKind.User,
            GroupCoordinateDomain.NormalizedScreenOverlay,
            new GroupTransform2D(TranslateX: 100.0, TranslateY: 50.0, RotationDeg: 90.0, ScaleX: 1.0, ScaleY: 1.0),
            new[] { new TransformedGroupChildRef(subGroupId, true, GroupCoordinateDomain.NormalizedScreenOverlay) });

        Assert.True(registry.TryAddOrUpdateGroup(subGroup).IsValid);
        Assert.True(registry.TryAddOrUpdateGroup(rootGroup).IsValid);

        Assert.True(registry.TryResolveWorldTransform(leafId, out AffineMatrix2D world));
        // Local (1, 0) -> Sub: (2*1 + 5, 0) = (7, 0) -> Root rotate 90 + translate (100,50): (100 - 0, 50 + 7) = (100, 57)
        (double wx, double wy) = world.TransformPoint(1.0, 0.0);
        Assert.Equal(100.0, wx, 6);
        Assert.Equal(57.0, wy, 6);

        Assert.True(registry.TryHitTestInverseTransform(leafId, wx, wy, out double lx, out double ly));
        Assert.Equal(1.0, lx, 6);
        Assert.Equal(0.0, ly, 6);

        IReadOnlyList<FlattenedGroupObject> flattened = registry.FlattenObjects(rootGroupId);
        FlattenedGroupObject item = Assert.Single(flattened);
        Assert.Equal(leafId, item.ObjectId);
        Assert.Equal(1, item.Depth);
        Assert.Equal(world, item.WorldTransform);
    }

    [Fact]
    public void SvgIconDecoder_RejectsMaliciousSvgBeforeParsing()
    {
        const string xssSvg = "<svg viewBox=\"0 0 24 24\"><script>alert(1)</script><path d=\"M 2 2 L 20 20\" /></svg>";
        Assert.Null(SvgIconDecoder.RenderToSkBitmapFromXml(xssSvg));

        const string foreignObjSvg = "<svg viewBox=\"0 0 24 24\"><foreignObject /><path d=\"M 2 2 L 20 20\" /></svg>";
        Assert.Null(SvgIconDecoder.RenderToSkBitmapFromXml(foreignObjSvg));
    }

    [Fact]
    public void GroupCatalogService_EnforcesPlainNameContainment_AndRoundtripsValidEntry()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SA_GroupCatalog_" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new GroupCatalogService(tempDir);
            Guid gId = Guid.NewGuid();
            var entry = new ReusableGroupCatalogEntry(
                "fibonacci_badge_01",
                TransformedGroupLimits.CurrentSchemaVersion,
                new[]
                {
                    new TransformedGroupRecord(
                        gId,
                        "FibBadge",
                        DrawingOwnerKind.User,
                        GroupCoordinateDomain.NormalizedScreenOverlay,
                        GroupTransform2D.Identity,
                        new[] { new TransformedGroupChildRef(Guid.NewGuid(), false, GroupCoordinateDomain.NormalizedScreenOverlay) })
                },
                OptionalSafeSvgXml: "<svg viewBox=\"0 0 32 32\"><path d=\"M 4 16 L 28 16\" /></svg>");

            GroupCatalogOperationResult<string> saved = service.Save(entry);
            Assert.True(saved.IsSuccess);
            Assert.True(File.Exists(saved.Value!));
            byte[] savedBytes = File.ReadAllBytes(saved.Value!);
            Assert.False(savedBytes.Length >= 3 && savedBytes[0] == 0xEF && savedBytes[1] == 0xBB && savedBytes[2] == 0xBF);
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            // Re-save atomically preserves BOM-free integrity
            GroupCatalogOperationResult<string> resaved = service.Save(entry);
            Assert.True(resaved.IsSuccess);
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            // Oversized SVG file is rejected cleanly without full read
            string oversizedSvgPath = Path.Combine(tempDir, "too_large.svg");
            File.WriteAllText(oversizedSvgPath, "<svg><path d=\"" + new string('M', TransformedGroupLimits.MaxSvgBytes) + "\" /></svg>");
            Assert.Null(SvgIconDecoder.RenderToSkBitmap(oversizedSvgPath));

            GroupCatalogOperationResult<ReusableGroupCatalogEntry> loaded = service.Load("fibonacci_badge_01");
            Assert.True(loaded.IsSuccess);
            Assert.Equal("fibonacci_badge_01", loaded.Value!.CatalogName);
            Assert.Single(loaded.Value.Groups);

            // Path traversal rejection
            GroupCatalogOperationResult<ReusableGroupCatalogEntry> traversal = service.Load("..\\..\\evil");
            Assert.False(traversal.IsSuccess);
            Assert.Equal(TransformedGroupValidator.InvalidNameCode, traversal.ErrorCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}

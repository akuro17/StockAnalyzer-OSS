#nullable enable
using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class KnowledgeLayerMergerTests
{
    private static readonly DateTime T1 = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T2 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void MergeRelations_ExactTiesAndStrictlyHigherPriorityPreserveExistingResult()
    {
        var day = new DateOnly(2026, 12, 1);
        var row = new RelationEdge(1, "AAA", "BBB", "supplier", 0.2m, RelationValueUnit.Ratio, day, "auto", 0.8m, null, T1);
        var lowerConflict = row with { Value = 0.8m };
        var laterWinner = row with { Value = 0.4m, UpdatedAtUtc = T2 };
        Assert.Equal(row, Assert.Single(KnowledgeLayerMerger.MergeRelations(new[] { row, row with { } }, Array.Empty<RelationEdge>())));
        Assert.Equal(laterWinner, Assert.Single(KnowledgeLayerMerger.MergeRelations(
            new[] { row, lowerConflict, laterWinner }, Array.Empty<RelationEdge>())));
        Assert.Equal(laterWinner, Assert.Single(KnowledgeLayerMerger.MergeRelations(
            new[] { row, lowerConflict }, new[] { laterWinner })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MergeRelations_EqualRankTombstonesDisagreeOnlyIfEffectiveBaseVisibilityDiffers(bool reverse)
    {
        var day = new DateOnly(2026, 12, 1);
        var row = new RelationEdge(1, "AAA", "BBB", "supplier", 0.2m, RelationValueUnit.Ratio, day, "auto", 0.8m, null, T1);
        var hide = new RelationEdge(1, "AAA", "BBB", "supplier", null, RelationValueUnit.None, day, "manual", 0m,
            null, T2, IsDeleted: true, TombstoneAsOfMax: day);
        var expose = hide with { TombstoneAsOfMax = day.AddDays(-1) };
        var overrides = reverse ? new[] { expose, hide } : new[] { hide, expose };

        Assert.Throws<System.IO.InvalidDataException>(() => KnowledgeLayerMerger.MergeRelations(new[] { row }, overrides));
        Assert.Throws<System.IO.InvalidDataException>(() => KnowledgeLayerMerger.MergeRelations(
            new[] { row }, overrides, KnowledgeQueryLayerScope.Override));
        Assert.Equal(row, Assert.Single(KnowledgeLayerMerger.MergeRelations(new[] { row }, overrides, KnowledgeQueryLayerScope.Base)));
        Assert.Empty(KnowledgeLayerMerger.MergeRelations(new[] { row }, overrides, asOf: day.AddDays(-1)));
        Assert.Empty(KnowledgeLayerMerger.MergeRelations(new[] { row }, new[] { hide, hide with { TombstoneAsOfMax = null } }));
        Assert.Equal(row, Assert.Single(KnowledgeLayerMerger.MergeRelations(
            new[] { row }, new[] { expose, expose with { TombstoneAsOfMax = day.AddDays(-2) } })));
        Assert.Empty(KnowledgeLayerMerger.MergeRelations(Array.Empty<RelationEdge>(), overrides));
    }

    [Fact]
    public void MergeRelations_SameDayReRegistration_BeatsOlderTombstone()
    {
        var day = new DateOnly(2026, 12, 1);
        var baseRows = new List<RelationEdge>
        {
            new(1, "7203-T", "6902-T", "supplier", 0.25m, RelationValueUnit.Ratio, day, "auto", 0.8m, null, T1)
        };
        var overrideRows = new List<RelationEdge>
        {
            new(1, "7203-T", "6902-T", "supplier", null, RelationValueUnit.None, day, "manual", 0m, null, T1, IsDeleted: true, TombstoneAsOfMax: day),
            new(1, "7203-T", "6902-T", "supplier", 0.30m, RelationValueUnit.Ratio, day, "manual", 0.95m, "re-added", T2, IsDeleted: false)
        };

        IReadOnlyList<RelationEdge> effective = KnowledgeLayerMerger.MergeRelations(baseRows, overrideRows, KnowledgeQueryLayerScope.Effective);

        RelationEdge winner = Assert.Single(effective);
        Assert.Equal(0.30m, winner.Value);
        Assert.False(winner.IsDeleted);
    }

    [Fact]
    public void MergeRelations_TemporaryTombstone_HidesOlderBaseButAllowsNewerBase()
    {
        var d1 = new DateOnly(2026, 6, 1);
        var d2 = new DateOnly(2026, 12, 1);
        var baseRows = new List<RelationEdge>
        {
            new(1, "7203-T", "6902-T", "supplier", 0.20m, RelationValueUnit.Ratio, d1, "auto", 0.8m, null, T1),
            new(1, "7203-T", "6902-T", "supplier", 0.40m, RelationValueUnit.Ratio, d2, "auto", 0.9m, null, T2)
        };
        var overrideRows = new List<RelationEdge>
        {
            new(1, "7203-T", "6902-T", "supplier", null, RelationValueUnit.None, d1, "manual", 0m, null, T1, IsDeleted: true, TombstoneAsOfMax: d1)
        };

        // As of d1: hidden by tombstone
        Assert.Empty(KnowledgeLayerMerger.MergeRelations(baseRows, overrideRows, KnowledgeQueryLayerScope.Effective, asOf: d1));

        // As of d2: newer base (d2 > tombstoneAsOfMax d1) resurfaces
        IReadOnlyList<RelationEdge> atD2 = KnowledgeLayerMerger.MergeRelations(baseRows, overrideRows, KnowledgeQueryLayerScope.Effective, asOf: d2);
        RelationEdge row = Assert.Single(atD2);
        Assert.Equal(0.40m, row.Value);
    }

    [Fact]
    public void MergeRelations_PermanentTombstone_HidesAllBaseDates()
    {
        var d2 = new DateOnly(2026, 12, 1);
        var baseRows = new List<RelationEdge>
        {
            new(1, "7203-T", "6902-T", "supplier", 0.40m, RelationValueUnit.Ratio, d2, "auto", 0.9m, null, T2)
        };
        var overrideRows = new List<RelationEdge>
        {
            new(1, "7203-T", "6902-T", "supplier", null, RelationValueUnit.None, new DateOnly(1, 1, 1), "manual", 0m, null, T1, IsDeleted: true, TombstoneAsOfMax: null)
        };

        Assert.Empty(KnowledgeLayerMerger.MergeRelations(baseRows, overrideRows, KnowledgeQueryLayerScope.Effective, asOf: d2));
        Assert.Single(KnowledgeLayerMerger.MergeRelations(baseRows, overrideRows, KnowledgeQueryLayerScope.Base, asOf: d2));
        RelationEdge ov = Assert.Single(KnowledgeLayerMerger.MergeRelations(baseRows, overrideRows, KnowledgeQueryLayerScope.Override, asOf: d2));
        Assert.True(ov.IsDeleted);
    }

    [Fact]
    public void MergeStructuredTags_ThreeLayerModesAndTombstone()
    {
        var d1 = new DateOnly(2026, 10, 1);
        var baseRows = new List<StructuredTagRecord>
        {
            new(1, "7203-T", StructuredTagAxis.Sensitivity, "fx_usdjpy", 1, d1, "auto", "auto", 0.85m, null, T1)
        };
        var overrideRows = new List<StructuredTagRecord>
        {
            new(1, "7203-T", StructuredTagAxis.Sensitivity, "fx_usdjpy", -1, d1, "manual", "manual", 1.0m, null, T2)
        };

        StructuredTagRecord eff = Assert.Single(KnowledgeLayerMerger.MergeStructuredTags(baseRows, overrideRows, KnowledgeQueryLayerScope.Effective));
        Assert.Equal((sbyte)-1, eff.SensitivitySign);

        StructuredTagRecord bas = Assert.Single(KnowledgeLayerMerger.MergeStructuredTags(baseRows, overrideRows, KnowledgeQueryLayerScope.Base));
        Assert.Equal((sbyte)1, bas.SensitivitySign);
    }
}
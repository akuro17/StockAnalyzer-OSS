using System;

namespace StockAnalyzer.Core.Models.Search;

public sealed record RelationEdge(
    int SchemaVersion,
    string FromEntityId,
    string ToEntityId,
    string RelationType,
    decimal? Value,
    RelationValueUnit ValueUnit,
    DateOnly AsOf,
    string Source,
    decimal Confidence,
    string? EvidenceSnippet,
    DateTime UpdatedAtUtc,
    bool IsDeleted = false,
    DateOnly? TombstoneAsOfMax = null,
    string? Note = null)
{
    public const int CurrentSchemaVersion = 1;

    public static bool IsValidValueAndUnit(decimal? value, RelationValueUnit unit, bool isDeleted)
    {
        if (isDeleted)
        {
            return value is null && unit == RelationValueUnit.None;
        }

        if (value is null)
        {
            return unit == RelationValueUnit.None;
        }

        if (unit == RelationValueUnit.None)
        {
            return false;
        }

        return unit switch
        {
            RelationValueUnit.Ratio => value.Value >= 0m && value.Value <= 1m,
            RelationValueUnit.Count => value.Value >= 0m && decimal.Truncate(value.Value) == value.Value,
            RelationValueUnit.Jpy or RelationValueUnit.Usd => true,
            _ => false
        };
    }

    public static decimal PercentToRatio(decimal percent)
    {
        if (percent < 0m || percent > 100m)
        {
            throw new ArgumentOutOfRangeException(nameof(percent), "Percent must be within [0, 100].");
        }

        return Math.Round(percent / 100m, 6, MidpointRounding.AwayFromZero);
    }

    public static decimal RatioToPercent(decimal ratio) => ratio * 100m;
}
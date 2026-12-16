using System;

namespace StockAnalyzer.Core.Models.Search;

public sealed record StructuredTagRecord(
    int SchemaVersion,
    string CanonicalSymbol,
    StructuredTagAxis Axis,
    string TagId,
    sbyte? SensitivitySign,
    DateOnly AsOf,
    string Source,
    string AssignedBy,
    decimal Confidence,
    string? EvidenceSnippet,
    DateTime UpdatedAtUtc,
    bool IsDeleted = false,
    DateOnly? TombstoneAsOfMax = null,
    string? Note = null)
{
    public const int CurrentSchemaVersion = 1;

    public static bool IsValidSensitivitySign(StructuredTagAxis axis, sbyte? sign, bool isDeleted)
    {
        if (isDeleted || axis != StructuredTagAxis.Sensitivity)
        {
            return sign is null;
        }

        return sign is -1 or 0 or 1;
    }
}
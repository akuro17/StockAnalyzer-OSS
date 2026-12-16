using System;

namespace StockAnalyzer.Core.Models.Search;

public sealed record SummaryProvenanceRecord(
    int SchemaVersion,
    string CanonicalSymbol,
    bool? SummaryIsTruncated,
    string? SummarySource,
    DateOnly? SummaryAsOf,
    string? SummaryEdinetDocId,
    DateTime UpdatedAtUtc)
{
    public const int CurrentSchemaVersion = 1;
}
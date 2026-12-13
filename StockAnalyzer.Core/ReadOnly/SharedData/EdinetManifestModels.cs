namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed record EdinetFilingRecord(
    string Code,
    string CanonicalSymbol,
    string DocId,
    string DocTypeCode,
    string FiledDate,
    string PeriodStart,
    string PeriodEnd,
    string FilerName,
    string? Path,
    bool FileAvailable,
    string AsOf,
    string Source,
    string SchemaVersion,
    string Bundle);

public sealed record EdinetFreshnessMetadata(
    string? MaxDisclosedDate,
    int? DataDelayDays,
    string FreshnessPolicy,
    string DataSourceNote);

public sealed record EdinetFilingsQuery(
    string? Symbol = null,
    string Bundle = "all",
    string? DocTypeCode = null,
    int Limit = 100,
    int Offset = 0,
    string? JQuantsMaxDisclosedDate = null,
    DateOnly? ReferenceJstDate = null);

public sealed record EdinetFilingsResult(
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<EdinetFilingRecord> Filings,
    int TotalCount,
    int SkippedInvalidLines,
    string? AsOf,
    EdinetFreshnessMetadata Freshness);

public sealed record EdinetArtifactPathResult(
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    string? RelativePath);

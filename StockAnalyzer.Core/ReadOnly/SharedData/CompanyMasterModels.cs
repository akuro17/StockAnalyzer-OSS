namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed record CompanyMasterRecord(
    string Code,
    string CanonicalSymbol,
    string Name,
    string Market,
    string? Sector33,
    string? Sector17,
    string? Scale,
    bool IsStock,
    bool Registered,
    int? FiscalMonth,
    string? EdinetCode,
    string? AccountingStandard,
    string? ConsolidatedFlag,
    string? ListingDate,
    string? DelistingDate,
    string AsOf,
    string Source,
    string SchemaVersion);

public sealed record CompanyMasterQuery(
    string? Symbol = null,
    string? Market = null,
    string? Sector33 = null,
    string? Sector17 = null,
    int? FiscalMonth = null,
    string? AccountingStandard = null,
    bool? IsStock = null,
    int Limit = 100,
    int Offset = 0);

public sealed record CompanyMasterResult(
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<CompanyMasterRecord> Companies,
    int TotalCount,
    string? AsOf,
    string DataSourceNote);

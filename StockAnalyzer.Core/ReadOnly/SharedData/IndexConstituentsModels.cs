namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed record IndexConstituentRecord(
    string IndexOrEtfCode,
    string ConstituentCode,
    string? CanonicalSymbol,
    decimal? Weight,
    string AsOf,
    string Source,
    string SchemaVersion);

public sealed record IndexConstituentsQuery(
    string IndexCode,
    bool IncludeCanonicalSymbol = true);

public sealed record IndexConstituentsResult(
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    string IndexCode,
    IReadOnlyList<IndexConstituentRecord> Constituents,
    int Count,
    bool WeightAvailable,
    string? AsOf);

public sealed record WeightedCalculationGuardResult(
    bool IsAllowed,
    string? ErrorCode,
    string? ErrorMessage);

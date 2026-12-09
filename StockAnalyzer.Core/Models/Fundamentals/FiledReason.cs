using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Models.Fundamentals;

/// <summary>
/// Reason why a point-in-time fundamental raw fact or derived metric is unavailable or could not be computed.
/// </summary>
public enum FiledReason
{
    None = 0,
    NoStore,
    NoFilingAsOf,
    Stale,
    NotReported,
    NonAnnualPeriod,
    MissingPriorYear,
    ZeroDivisor,
    NonPositiveDenominator,
    NotApplicableSector,
    CurrencyMismatch,
    MissingMetadataCurrency,
    NoPriceAsOf,
    SplitHistoryIncomplete,
    DividendHistoryIncomplete,
    Overflow
}

/// <summary>
/// Evaluated point-in-time fundamental value paired with its missing reason and U-24 zero-substitution indicator.
/// </summary>
public readonly record struct FiledValue(
    decimal? Value,
    FiledReason Reason,
    bool AssumedZero = false,
    bool IsLowerBound = false)
{
    public static FiledValue Of(decimal value, bool assumedZero = false, bool isLowerBound = false)
        => new(value, FiledReason.None, assumedZero, isLowerBound);

    public static FiledValue AssumedZeroValue()
        => new(0m, FiledReason.None, true, false);

    public static FiledValue Missing(FiledReason reason)
        => new(null, reason, false, false);
}

/// <summary>
/// One normalized row read from <c>Data/Fundamentals/{canonicalSymbol}.facts.parquet</c>.
/// </summary>
public readonly record struct FiledFact(
    int SchemaVersion,
    int MappingVersion,
    string Symbol,
    string Item,
    DateOnly? PeriodStart,
    DateOnly PeriodEnd,
    DateOnly SplitBasisDate,
    decimal Value,
    string Unit,
    string Consolidation,
    string Standard,
    string Source,
    string DocId,
    string Form,
    string Element,
    DateOnly FiledDate,
    DateTime IngestedAt);

/// <summary>
/// Point-in-time resolution result carrying both the <see cref="FiledValue"/> and optional winning <see cref="FiledFact"/> provenance.
/// </summary>
public readonly record struct FiledFactResolution(
    FiledValue Value,
    FiledFact? Fact = null,
    DateOnly? FiscalPeriodEnd = null);

/// <summary>
/// One daily bar row with corporate action columns preserved as nullable (null means not fetched, never 0.0).
/// </summary>
public readonly record struct SplitDividendRow(
    DateOnly Date,
    decimal? Dividends,
    decimal? StockSplits,
    decimal? Close = null);

/// <summary>
/// Daily price and corporate-action history loaded from a symbol's daily Parquet file.
/// </summary>
public sealed record SplitDividendHistory(
    bool Exists,
    bool IsReadable,
    IReadOnlyList<SplitDividendRow> Rows)
{
    public static SplitDividendHistory Missing { get; } =
        new(Exists: false, IsReadable: true, Rows: Array.Empty<SplitDividendRow>());

    public static SplitDividendHistory Unreadable { get; } =
        new(Exists: true, IsReadable: false, Rows: Array.Empty<SplitDividendRow>());
}

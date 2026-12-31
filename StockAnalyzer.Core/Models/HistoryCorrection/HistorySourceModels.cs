using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Models.HistoryCorrection;

/// <summary>Outcome of loading and classifying the raw daily Parquet snapshot for History inspection.</summary>
public enum HistorySourceLoadStatus
{
    Unavailable = 0,
    NoData = 1,
    Empty = 2,
    Loaded = 3,
    Blocked = 4,
    SourceChanged = 5,
    Error = 6,
}

/// <summary>Ownership classification for the displayed symbol at snapshot load time.</summary>
public enum HistoryOwnershipClass
{
    Vendor = 0,
    UserOwned = 1,
    Blocked = 2,
}

/// <summary>Raw storage state of an individual OHLCV cell before any display rounding or imputation.</summary>
public enum HistoryCellState
{
    Valid = 0,
    Missing = 1,
    NonFinite = 2,
    Unconvertible = 3,
}

/// <summary>Preserves the raw price value and any non-finite or unconvertible state for a single OHLC field.</summary>
public readonly record struct HistoryPriceCell(
    HistoryCellState State,
    decimal? DecimalValue,
    uint? RawFloat32Bits = null,
    string? RawText = null)
{
    public bool IsValid => State == HistoryCellState.Valid && DecimalValue.HasValue;
}

/// <summary>Preserves the raw volume value, fractional raw representation, negative detection, and invalid states.</summary>
public readonly record struct HistoryVolumeCell(
    HistoryCellState State,
    long? Int64Value,
    decimal? RawDecimalValue = null,
    bool HasFractionalRawValue = false,
    bool IsNegativeRawVolume = false,
    string? RawText = null)
{
    public bool IsValid => State == HistoryCellState.Valid && (Int64Value.HasValue || RawDecimalValue.HasValue);
}

/// <summary>Read-only raw daily row with stable snapshot ordinal, diagnostics, and separate ambiguity flags.</summary>
public sealed record HistorySourceRow(
    int SnapshotOrdinal,
    DateOnly? Day,
    DateTime? OriginalTimestamp,
    bool IsDateMissingOrUnsupported,
    HistoryPriceCell Open,
    HistoryPriceCell High,
    HistoryPriceCell Low,
    HistoryPriceCell Close,
    HistoryVolumeCell Volume,
    bool IsInvalid,
    bool IsNonMonotonic,
    bool IsAmbiguousDay,
    IReadOnlyList<string> ReasonCodes)
{
    /// <summary>True when the physical row participates in any invalid, non-monotonic, or repeated-day anomaly.</summary>
    public bool IsAbnormal => IsInvalid || IsNonMonotonic || IsAmbiguousDay;
}

/// <summary>Immutable pinned snapshot of a symbol's daily Parquet source file and non-mutating diagnostics.</summary>
public sealed record HistorySourceSnapshot(
    string RootIdentity,
    string CanonicalSymbol,
    string FilePath,
    long FileSizeBytes,
    long LastWriteTimeUtcTicks,
    string Sha256Digest,
    string SchemaDigest,
    long SnapshotGeneration,
    IReadOnlyList<string> SchemaColumns,
    IReadOnlyList<HistorySourceRow> Rows,
    int InvalidBarCount,
    int NonMonotonicBarCount,
    int AmbiguousDayRowCount,
    int AmbiguousDayGroupCount,
    int AbnormalRowCount,
    IReadOnlyList<string> StoreReasonCodes)
{
    public bool HasAmbiguousDays => AmbiguousDayRowCount > 0;
    public bool HasAnyAbnormalRows => AbnormalRowCount > 0;
}

/// <summary>Result wrapper returned by <see cref="Services.HistoryCorrection.IHistorySourceReader"/>.</summary>
public sealed record HistorySourceLoadResult(
    HistorySourceLoadStatus Status,
    HistorySourceSnapshot? Snapshot = null,
    string? ErrorDetail = null)
{
    public static HistorySourceLoadResult Unavailable(string? detail = null) =>
        new(HistorySourceLoadStatus.Unavailable, null, detail);

    public static HistorySourceLoadResult NoData(string? detail = null) =>
        new(HistorySourceLoadStatus.NoData, null, detail);

    public static HistorySourceLoadResult Empty(HistorySourceSnapshot snapshot) =>
        new(HistorySourceLoadStatus.Empty, snapshot, null);

    public static HistorySourceLoadResult Loaded(HistorySourceSnapshot snapshot) =>
        new(HistorySourceLoadStatus.Loaded, snapshot, null);

    public static HistorySourceLoadResult Blocked(string detail) =>
        new(HistorySourceLoadStatus.Blocked, null, detail);

    public static HistorySourceLoadResult SourceChanged(string detail) =>
        new(HistorySourceLoadStatus.SourceChanged, null, detail);

    public static HistorySourceLoadResult Error(string detail) =>
        new(HistorySourceLoadStatus.Error, null, detail);
}

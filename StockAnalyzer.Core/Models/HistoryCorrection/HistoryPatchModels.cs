using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Models.HistoryCorrection;

[Flags]
public enum HistoryFieldMask
{
    None = 0,
    Open = 1,
    High = 2,
    Low = 4,
    Close = 8,
    Volume = 16,
}

public enum HistoryPatchOrigin
{
    ManualEdit = 1,
    ManualInsert = 2,
    FileImport = 3,
    IndexVolumeMissing = 4,
}

public sealed record HistoryPatch(
    DateOnly Day,
    HistoryFieldMask FieldMask,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal? Close,
    long? Volume,
    HistoryPatchOrigin Origin,
    int? SourceLine = null,
    string? RawOpen = null,
    string? RawHigh = null,
    string? RawLow = null,
    string? RawClose = null,
    string? RawVolume = null,
    bool IndexMissingVolumeFallback = false);

public sealed record HistoryImportError(
    int Line,
    string ReasonCode,
    string Detail);

public sealed record HistoryParsedImportResult(
    bool Succeeded,
    IReadOnlyList<HistoryPatch> Patches,
    IReadOnlyList<string> IgnoredExtraColumns,
    IReadOnlyList<HistoryImportError> Errors);

public sealed record HistoryReviewPriceComparison(
    string FieldName,
    string InputText,
    string StoredDecimalText,
    string HexBits,
    uint StoredBits,
    bool PrecisionChanged);

public sealed record HistoryDiffRow(
    DateOnly Day,
    bool IsInsert,
    bool IsDateExtension,
    bool IsNoChange,
    HistoryFieldMask EffectiveMask,
    HistoryPatchOrigin Origin,
    string OldSummary,
    string NewSummary,
    IReadOnlyList<HistoryReviewPriceComparison> PriceConversions,
    bool HasCollapsedComparison,
    bool IsCandidateValid,
    IReadOnlyList<string> CandidateViolations,
    bool UsesIndexMissingVolumeFallback);

public sealed record HistoryCorrectionPlan(
    bool CanCommit,
    string LogicalRootId,
    string CanonicalSymbol,
    string SourceSha256,
    string SchemaDigest,
    long SnapshotGeneration,
    HistoryOwnershipClass Ownership,
    IReadOnlyList<HistoryDiffRow> Rows,
    IReadOnlyList<HistoryPatch> EffectivePatches,
    int InsertedCount,
    int UpdatedCount,
    int UnchangedCount,
    IReadOnlyList<string> UnresolvedIssues,
    IReadOnlyList<string> RequiredWarnings,
    IReadOnlyList<string> IgnoredExtraColumns,
    IReadOnlyList<string> DiagnosticDetails);

public sealed record HistoryCorrectionSaveResult(
    bool Succeeded,
    StorageBrokerErrorCode ErrorCode,
    string? Message,
    string? TransactionId,
    long? ResultingGeneration,
    string? ResultingD1Sha256);

public sealed record HistoryInlineRowEdit(
    DateOnly Day,
    HistoryFieldMask FieldMask,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal? Close,
    long? Volume,
    bool IsInsert);

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Draft session merging manual edits, manual inserts, and CSV/TSV imports for one pinned snapshot
/// in a single O(m log m + n) forward pass, producing an exact IEEE-754 binary32 review plan.
/// </summary>
public sealed class HistoryCorrectionDraftSession
{
    private readonly SortedDictionary<DateOnly, HistoryPatch> _patchesByDay = new();
    private readonly List<string> _ignoredExtraColumns = new();

    public HistoryCorrectionDraftSession(
        string logicalRootId,
        string canonicalSymbol,
        string sourceSha256,
        string schemaDigest,
        long snapshotGeneration,
        HistoryOwnershipClass ownership)
    {
        LogicalRootId = logicalRootId ?? "default";
        CanonicalSymbol = canonicalSymbol;
        SourceSha256 = sourceSha256;
        SchemaDigest = schemaDigest;
        SnapshotGeneration = snapshotGeneration;
        Ownership = ownership;
    }

    public string LogicalRootId { get; }
    public string CanonicalSymbol { get; }
    public string SourceSha256 { get; }
    public string SchemaDigest { get; }
    public long SnapshotGeneration { get; }
    public HistoryOwnershipClass Ownership { get; }
    public bool IsDirty => _patchesByDay.Count > 0;
    public IReadOnlyDictionary<DateOnly, HistoryPatch> Patches => _patchesByDay;

    public bool MatchesSnapshot(HistorySourceSnapshot snapshot, HistoryOwnershipClass ownership) =>
        snapshot is not null
        && string.Equals(CanonicalSymbol, snapshot.CanonicalSymbol, StringComparison.Ordinal)
        && string.Equals(SourceSha256, snapshot.Sha256Digest, StringComparison.Ordinal)
        && string.Equals(SchemaDigest, snapshot.SchemaDigest, StringComparison.Ordinal)
        && Ownership == ownership;

    public bool TryGetPendingPatch(DateOnly day, out HistoryPatch? patch) => _patchesByDay.TryGetValue(day, out patch);

    public void UpsertManualPatch(HistoryPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        _patchesByDay[patch.Day] = patch;
    }

    public (bool Accepted, string? ErrorMessage) ApplyImportResult(HistoryParsedImportResult parsed)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        if (!parsed.Succeeded)
        {
            return (false, parsed.Errors.FirstOrDefault()?.Detail ?? "Import validation failed.");
        }

        // S2.7: A second import overlapping any already-pending day is rejected in full until reverted/edited.
        var overlapping = parsed.Patches
            .Where(p => _patchesByDay.ContainsKey(p.Day))
            .Select(p => $"{p.Day:yyyy-MM-dd}")
            .ToArray();
        if (overlapping.Length > 0)
        {
            return (false, $"Import overlaps already-pending draft day(s): {string.Join(", ", overlapping)}. Revert or edit those days first.");
        }

        foreach (HistoryPatch patch in parsed.Patches)
        {
            _patchesByDay[patch.Day] = patch;
        }

        foreach (string extra in parsed.IgnoredExtraColumns)
        {
            if (!_ignoredExtraColumns.Contains(extra, StringComparer.OrdinalIgnoreCase))
            {
                _ignoredExtraColumns.Add(extra);
            }
        }

        return (true, null);
    }

    public bool RevertDay(DateOnly day) => _patchesByDay.Remove(day);

    public void Clear()
    {
        _patchesByDay.Clear();
        _ignoredExtraColumns.Clear();
    }

    public HistoryCorrectionPlan BuildPlan(HistorySourceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        bool isIndex = TickerSymbol.IsIndexSymbolFormat(CanonicalSymbol.AsSpan(), TickerSymbolLimits.FileSafetyMaxLength);
        bool isFutures = TickerSymbol.IsContinuousFuturesFormat(CanonicalSymbol.AsSpan(), TickerSymbolLimits.FileSafetyMaxLength);

        var ascendingSource = snapshot.Rows
            .Where(r => r.Day.HasValue)
            .OrderBy(r => r.Day!.Value)
            .ToArray();

        DateOnly? earliestOrig = ascendingSource.Length > 0 ? ascendingSource[0].Day : null;
        DateOnly? latestOrig = ascendingSource.Length > 0 ? ascendingSource[^1].Day : null;
        var sortedPatches = _patchesByDay.Values.OrderBy(p => p.Day).ToArray();

        var diffRows = new List<HistoryDiffRow>(sortedPatches.Length);
        var effectivePatches = new List<HistoryPatch>(sortedPatches.Length);
        var unresolvedIssues = new List<string>();
        var diagnosticDetails = new List<string>();

        if (snapshot.HasAmbiguousDays || snapshot.Rows.Any(r => !r.Day.HasValue))
        {
            unresolvedIssues.Add("Source contains undated or duplicate calendar-day rows requiring identity repair.");
        }

        int srcIdx = 0;
        int patchIdx = 0;
        int insertedCount = 0;
        int updatedCount = 0;
        int unchangedCount = 0;
        int totalCandidateRows = 0;

        // O(m log m + n) forward merge consuming source and sorted patches in one ordered pass.
        while (srcIdx < ascendingSource.Length || patchIdx < sortedPatches.Length)
        {
            if (srcIdx < ascendingSource.Length && patchIdx < sortedPatches.Length)
            {
                DateOnly sDay = ascendingSource[srcIdx].Day!.Value;
                DateOnly pDay = sortedPatches[patchIdx].Day;

                if (sDay < pDay)
                {
                    ValidateUntouchedSourceRow(ascendingSource[srcIdx], isFutures, unresolvedIssues);
                    totalCandidateRows++;
                    srcIdx++;
                    continue;
                }

                if (sDay == pDay)
                {
                    ProcessMatchedExistingRow(
                        ascendingSource[srcIdx],
                        sortedPatches[patchIdx],
                        isIndex,
                        isFutures,
                        diffRows,
                        effectivePatches,
                        unresolvedIssues,
                        ref updatedCount,
                        ref unchangedCount);
                    totalCandidateRows++;
                    srcIdx++;
                    patchIdx++;
                    continue;
                }

                // pDay < sDay -> Insert
                ProcessInsertedRow(
                    sortedPatches[patchIdx],
                    earliestOrig,
                    latestOrig,
                    isIndex,
                    isFutures,
                    diffRows,
                    effectivePatches,
                    unresolvedIssues,
                    ref insertedCount);
                totalCandidateRows++;
                patchIdx++;
            }
            else if (srcIdx < ascendingSource.Length)
            {
                ValidateUntouchedSourceRow(ascendingSource[srcIdx], isFutures, unresolvedIssues);
                totalCandidateRows++;
                srcIdx++;
            }
            else
            {
                ProcessInsertedRow(
                    sortedPatches[patchIdx],
                    earliestOrig,
                    latestOrig,
                    isIndex,
                    isFutures,
                    diffRows,
                    effectivePatches,
                    unresolvedIssues,
                    ref insertedCount);
                totalCandidateRows++;
                patchIdx++;
            }
        }

        if (Ownership == HistoryOwnershipClass.UserOwned && totalCandidateRows > UserSeriesImportLimits.MaxTotalSeriesRows)
        {
            unresolvedIssues.Add($"Resulting series row count {totalCandidateRows:N0} exceeds user series limit ({UserSeriesImportLimits.MaxTotalSeriesRows:N0}).");
        }
        else if (Ownership == HistoryOwnershipClass.Blocked)
        {
            unresolvedIssues.Add($"Symbol '{CanonicalSymbol}' ownership is blocked.");
        }

        var warnings = new List<string>();
        if (Ownership == HistoryOwnershipClass.UserOwned)
        {
            warnings.Add("This directly updates your protected user series. Provider sync is disabled.");
        }
        else
        {
            warnings.Add("A later overlapping download or forced fetch may replace these edits. A split resync may replace the entire corrected history.");
        }

        if (snapshot.SchemaColumns.Count >= 9)
        {
            if (insertedCount > 0)
            {
                warnings.Add("Adjusted close, dividends and splits will be unknown. Incomplete dividend or split history may make affected metrics, including market capitalization, unavailable.");
                diagnosticDetails.Add("SplitHistoryIncomplete / SPLIT_ADJUSTMENT_REQUIRED: inserted rows carry null adj_close, dividends, and stock_splits.");
            }
            else
            {
                diagnosticDetails.Add("Nine-column schema preserves existing untouched adj_close, dividends, and stock_splits values.");
            }
        }
        else
        {
            diagnosticDetails.Add("Six-column OHLCV schema preserved.");
        }

        bool canCommit = unresolvedIssues.Count == 0
            && effectivePatches.Count > 0
            && Ownership is HistoryOwnershipClass.Vendor or HistoryOwnershipClass.UserOwned;

        return new HistoryCorrectionPlan(
            canCommit,
            LogicalRootId,
            CanonicalSymbol,
            SourceSha256,
            SchemaDigest,
            SnapshotGeneration,
            Ownership,
            diffRows,
            effectivePatches,
            insertedCount,
            updatedCount,
            unchangedCount,
            unresolvedIssues,
            warnings,
            _ignoredExtraColumns.ToArray(),
            diagnosticDetails);
    }

    private static void ValidateUntouchedSourceRow(
        HistorySourceRow orig,
        bool isFutures,
        List<string> unresolvedIssues)
    {
        if (orig.IsAbnormal)
        {
            string codes = orig.ReasonCodes.Count > 0 ? string.Join(", ", orig.ReasonCodes) : "InvalidOhlcv";
            unresolvedIssues.Add($"{orig.Day:yyyy-MM-dd} (untouched): {codes}");
            return;
        }

        if (orig.Open.DecimalValue is not { } o || orig.High.DecimalValue is not { } h
            || orig.Low.DecimalValue is not { } l || orig.Close.DecimalValue is not { } c
            || orig.Volume.Int64Value is not { } v)
        {
            unresolvedIssues.Add($"{orig.Day:yyyy-MM-dd} (untouched): Missing cell.");
            return;
        }

        decimal oe = (decimal)BitConverter.UInt32BitsToSingle(ResolveOriginalBits(orig.Open, o));
        decimal he = (decimal)BitConverter.UInt32BitsToSingle(ResolveOriginalBits(orig.High, h));
        decimal le = (decimal)BitConverter.UInt32BitsToSingle(ResolveOriginalBits(orig.Low, l));
        decimal ce = (decimal)BitConverter.UInt32BitsToSingle(ResolveOriginalBits(orig.Close, c));

        var bar = CandleData.CreateUnchecked(orig.Day!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), oe, he, le, ce, v);
        List<CandleViolationCode> active = DescribeActiveViolations(bar, isFutures);
        if (active.Count > 0)
        {
            unresolvedIssues.Add($"{orig.Day:yyyy-MM-dd} (untouched): {string.Join(", ", active)}");
        }
    }

    private static void ProcessMatchedExistingRow(
        HistorySourceRow orig,
        HistoryPatch patch,
        bool isIndex,
        bool isFutures,
        List<HistoryDiffRow> diffRows,
        List<HistoryPatch> effectivePatches,
        List<string> unresolvedIssues,
        ref int updatedCount,
        ref int unchangedCount)
    {
        var conversions = new List<HistoryReviewPriceComparison>(4);
        var violations = new List<string>();
        HistoryFieldMask mask = patch.FieldMask;

        (bool oOk, float oF, uint oBits, decimal oDec) = ResolvePriceOperand("Open", orig.Open, (mask & HistoryFieldMask.Open) != 0 ? patch.Open : null, patch.RawOpen, conversions, violations);
        (bool hOk, float hF, uint hBits, decimal hDec) = ResolvePriceOperand("High", orig.High, (mask & HistoryFieldMask.High) != 0 ? patch.High : null, patch.RawHigh, conversions, violations);
        (bool lOk, float lF, uint lBits, decimal lDec) = ResolvePriceOperand("Low", orig.Low, (mask & HistoryFieldMask.Low) != 0 ? patch.Low : null, patch.RawLow, conversions, violations);
        (bool cOk, float cF, uint cBits, decimal cDec) = ResolvePriceOperand("Close", orig.Close, (mask & HistoryFieldMask.Close) != 0 ? patch.Close : null, patch.RawClose, conversions, violations);

        long candidateVol;
        bool vOk;
        if ((mask & HistoryFieldMask.Volume) != 0 && patch.Volume.HasValue)
        {
            candidateVol = patch.Volume.Value;
            vOk = candidateVol >= 0;
            if (!vOk) violations.Add("NegativeVolume");
        }
        else if (orig.Volume.IsValid && orig.Volume.Int64Value.HasValue)
        {
            candidateVol = orig.Volume.Int64Value.Value;
            vOk = candidateVol >= 0;
            if (!vOk) violations.Add("NegativeVolume");
        }
        else
        {
            candidateVol = -1L;
            vOk = false;
            violations.Add(isIndex ? "InvalidExistingIndexVolume" : "MissingVolume");
        }

        if (oOk && hOk && lOk && cOk && vOk)
        {
            var bar = CandleData.CreateUnchecked(
                patch.Day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                (decimal)oF, (decimal)hF, (decimal)lF, (decimal)cF, candidateVol);
            foreach (CandleViolationCode code in DescribeActiveViolations(bar, isFutures))
            {
                violations.Add(code.ToString());
            }
        }

        bool collapsed = CheckCollapsedComparisons((oDec, oF), (hDec, hF), (lDec, lF), (cDec, cF), oOk && hOk && lOk && cOk);
        bool candidateValid = violations.Count == 0;

        bool sameO = (mask & HistoryFieldMask.Open) == 0 || (orig.Open.IsValid && orig.Open.RawFloat32Bits.HasValue && orig.Open.RawFloat32Bits.Value == oBits);
        bool sameH = (mask & HistoryFieldMask.High) == 0 || (orig.High.IsValid && orig.High.RawFloat32Bits.HasValue && orig.High.RawFloat32Bits.Value == hBits);
        bool sameL = (mask & HistoryFieldMask.Low) == 0 || (orig.Low.IsValid && orig.Low.RawFloat32Bits.HasValue && orig.Low.RawFloat32Bits.Value == lBits);
        bool sameC = (mask & HistoryFieldMask.Close) == 0 || (orig.Close.IsValid && orig.Close.RawFloat32Bits.HasValue && orig.Close.RawFloat32Bits.Value == cBits);
        bool sameV = (mask & HistoryFieldMask.Volume) == 0 || (orig.Volume.IsValid && orig.Volume.Int64Value == candidateVol);

        // If original bits came without cached uint32, compare exact resolved bits safely.
        if ((mask & HistoryFieldMask.Open) != 0 && orig.Open.IsValid && !orig.Open.RawFloat32Bits.HasValue && orig.Open.DecimalValue.HasValue)
            sameO = ResolveOriginalBits(orig.Open, orig.Open.DecimalValue.Value) == oBits;
        if ((mask & HistoryFieldMask.High) != 0 && orig.High.IsValid && !orig.High.RawFloat32Bits.HasValue && orig.High.DecimalValue.HasValue)
            sameH = ResolveOriginalBits(orig.High, orig.High.DecimalValue.Value) == hBits;
        if ((mask & HistoryFieldMask.Low) != 0 && orig.Low.IsValid && !orig.Low.RawFloat32Bits.HasValue && orig.Low.DecimalValue.HasValue)
            sameL = ResolveOriginalBits(orig.Low, orig.Low.DecimalValue.Value) == lBits;
        if ((mask & HistoryFieldMask.Close) != 0 && orig.Close.IsValid && !orig.Close.RawFloat32Bits.HasValue && orig.Close.DecimalValue.HasValue)
            sameC = ResolveOriginalBits(orig.Close, orig.Close.DecimalValue.Value) == cBits;

        bool isNoChange = sameO && sameH && sameL && sameC && sameV;
        if (!candidateValid)
        {
            unresolvedIssues.Add($"{patch.Day:yyyy-MM-dd}: {string.Join(", ", violations)}");
        }
        else if (isNoChange)
        {
            unchangedCount++;
        }
        else
        {
            updatedCount++;
            effectivePatches.Add(patch);
        }

        string oldSummary = FormatRowSummary(
            FormatOrigCell(orig.Open), FormatOrigCell(orig.High), FormatOrigCell(orig.Low), FormatOrigCell(orig.Close),
            orig.Volume.IsValid && orig.Volume.Int64Value.HasValue ? orig.Volume.Int64Value.Value.ToString(CultureInfo.InvariantCulture) : orig.Volume.State.ToString());
        string newSummary = FormatRowSummary(
            oOk ? HistoryBinary32Codec.FormatExactBinary32Decimal(oBits) : "missing",
            hOk ? HistoryBinary32Codec.FormatExactBinary32Decimal(hBits) : "missing",
            lOk ? HistoryBinary32Codec.FormatExactBinary32Decimal(lBits) : "missing",
            cOk ? HistoryBinary32Codec.FormatExactBinary32Decimal(cBits) : "missing",
            vOk ? candidateVol.ToString(CultureInfo.InvariantCulture) : "missing");

        diffRows.Add(new HistoryDiffRow(
            patch.Day,
            IsInsert: false,
            IsDateExtension: false,
            isNoChange,
            mask,
            patch.Origin,
            oldSummary,
            newSummary,
            conversions,
            collapsed,
            candidateValid,
            violations,
            UsesIndexMissingVolumeFallback: false));
    }

    private static void ProcessInsertedRow(
        HistoryPatch patch,
        DateOnly? earliestOrig,
        DateOnly? latestOrig,
        bool isIndex,
        bool isFutures,
        List<HistoryDiffRow> diffRows,
        List<HistoryPatch> effectivePatches,
        List<string> unresolvedIssues,
        ref int insertedCount)
    {
        var conversions = new List<HistoryReviewPriceComparison>(4);
        var violations = new List<string>();
        HistoryFieldMask mask = patch.FieldMask;

        (bool oOk, float oF, uint oBits, decimal oDec) = ResolveInsertedPrice("Open", (mask & HistoryFieldMask.Open) != 0 ? patch.Open : null, patch.RawOpen, conversions, violations);
        (bool hOk, float hF, uint hBits, decimal hDec) = ResolveInsertedPrice("High", (mask & HistoryFieldMask.High) != 0 ? patch.High : null, patch.RawHigh, conversions, violations);
        (bool lOk, float lF, uint lBits, decimal lDec) = ResolveInsertedPrice("Low", (mask & HistoryFieldMask.Low) != 0 ? patch.Low : null, patch.RawLow, conversions, violations);
        (bool cOk, float cF, uint cBits, decimal cDec) = ResolveInsertedPrice("Close", (mask & HistoryFieldMask.Close) != 0 ? patch.Close : null, patch.RawClose, conversions, violations);

        bool indexVolumeMissing = false;
        long candidateVol = 0L;
        bool vOk;
        HistoryPatchOrigin effectiveOrigin = patch.Origin;
        if ((mask & HistoryFieldMask.Volume) != 0 && patch.Volume.HasValue)
        {
            candidateVol = patch.Volume.Value;
            vOk = candidateVol >= 0;
            if (!vOk) violations.Add("NegativeVolume");
        }
        else if (isIndex)
        {
            indexVolumeMissing = true;
            candidateVol = 0L;
            vOk = true;
            effectiveOrigin = HistoryPatchOrigin.IndexVolumeMissing;
        }
        else
        {
            vOk = false;
            violations.Add("MissingVolume");
        }

        DateOnly minDay = DateOnly.FromDateTime(UserSeriesImportLimits.MinDate);
        DateOnly maxDay = DateOnly.FromDateTime(UserSeriesImportLimits.MaxDate);
        if (patch.Day < minDay || patch.Day > maxDay)
        {
            violations.Add("DateOutOfRange");
        }

        if (oOk && hOk && lOk && cOk && vOk)
        {
            var bar = CandleData.CreateUnchecked(
                patch.Day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                (decimal)oF, (decimal)hF, (decimal)lF, (decimal)cF, candidateVol);
            foreach (CandleViolationCode code in DescribeActiveViolations(bar, isFutures))
            {
                violations.Add(code.ToString());
            }
        }

        bool collapsed = CheckCollapsedComparisons((oDec, oF), (hDec, hF), (lDec, lF), (cDec, cF), oOk && hOk && lOk && cOk);
        bool candidateValid = violations.Count == 0;
        bool isExtension = (earliestOrig.HasValue && patch.Day < earliestOrig.Value) || (latestOrig.HasValue && patch.Day > latestOrig.Value);

        if (!candidateValid)
        {
            unresolvedIssues.Add($"{patch.Day:yyyy-MM-dd} (insert): {string.Join(", ", violations)}");
        }
        else
        {
            insertedCount++;
            HistoryPatch effectivePatch = indexVolumeMissing
                ? patch with
                {
                    FieldMask = mask | HistoryFieldMask.Volume,
                    Volume = 0L,
                    Origin = HistoryPatchOrigin.IndexVolumeMissing,
                    IndexMissingVolumeFallback = true,
                }
                : patch;
            effectivePatches.Add(effectivePatch);
        }

        string newSummary = FormatRowSummary(
            oOk ? HistoryBinary32Codec.FormatExactBinary32Decimal(oBits) : "missing",
            hOk ? HistoryBinary32Codec.FormatExactBinary32Decimal(hBits) : "missing",
            lOk ? HistoryBinary32Codec.FormatExactBinary32Decimal(lBits) : "missing",
            cOk ? HistoryBinary32Codec.FormatExactBinary32Decimal(cBits) : "missing",
            vOk ? (indexVolumeMissing ? "0 (IndexVolumeMissing)" : candidateVol.ToString(CultureInfo.InvariantCulture)) : "missing");

        diffRows.Add(new HistoryDiffRow(
            patch.Day,
            IsInsert: true,
            IsDateExtension: isExtension,
            IsNoChange: false,
            mask,
            effectiveOrigin,
            "(none)",
            newSummary,
            conversions,
            collapsed,
            candidateValid,
            violations,
            UsesIndexMissingVolumeFallback: indexVolumeMissing));
    }

    private static (bool Ok, float FloatVal, uint Bits, decimal DecVal) ResolvePriceOperand(
        string fieldName,
        HistoryPriceCell orig,
        decimal? supplied,
        string? rawInputText,
        List<HistoryReviewPriceComparison> conversions,
        List<string> violations)
    {
        if (supplied.HasValue)
        {
            if (!HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(supplied.Value, out float f, out uint bits, out string? err))
            {
                violations.Add($"{fieldName}: {err}");
                return (false, 0f, 0u, 0m);
            }

            string inputText = rawInputText ?? supplied.Value.ToString(CultureInfo.InvariantCulture);
            string exactStored = HistoryBinary32Codec.FormatExactBinary32Decimal(bits);
            HistoryBinary32Codec.TryCanonicalizePlainDecimalText(inputText, out string canonicalInput);
            bool precisionChanged = !string.Equals(canonicalInput, exactStored, StringComparison.Ordinal);
            conversions.Add(new HistoryReviewPriceComparison(fieldName, inputText, exactStored, HistoryBinary32Codec.FormatHex(bits), bits, precisionChanged));
            return (true, f, bits, supplied.Value);
        }

        if (orig.IsValid && orig.DecimalValue.HasValue)
        {
            uint bits = ResolveOriginalBits(orig, orig.DecimalValue.Value);
            return (true, BitConverter.UInt32BitsToSingle(bits), bits, orig.DecimalValue.Value);
        }

        violations.Add($"Missing{fieldName}");
        return (false, 0f, 0u, 0m);
    }

    private static (bool Ok, float FloatVal, uint Bits, decimal DecVal) ResolveInsertedPrice(
        string fieldName,
        decimal? supplied,
        string? rawInputText,
        List<HistoryReviewPriceComparison> conversions,
        List<string> violations)
    {
        if (!supplied.HasValue)
        {
            violations.Add($"Missing{fieldName}");
            return (false, 0f, 0u, 0m);
        }

        if (!HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(supplied.Value, out float f, out uint bits, out string? err))
        {
            violations.Add($"{fieldName}: {err}");
            return (false, 0f, 0u, 0m);
        }

        string inputText = rawInputText ?? supplied.Value.ToString(CultureInfo.InvariantCulture);
        string exactStored = HistoryBinary32Codec.FormatExactBinary32Decimal(bits);
        HistoryBinary32Codec.TryCanonicalizePlainDecimalText(inputText, out string canonicalInput);
        bool precisionChanged = !string.Equals(canonicalInput, exactStored, StringComparison.Ordinal);
        conversions.Add(new HistoryReviewPriceComparison(fieldName, inputText, exactStored, HistoryBinary32Codec.FormatHex(bits), bits, precisionChanged));
        return (true, f, bits, supplied.Value);
    }

    private static uint ResolveOriginalBits(HistoryPriceCell cell, decimal fallbackValue)
    {
        if (cell.RawFloat32Bits.HasValue)
        {
            return cell.RawFloat32Bits.Value;
        }

        HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(fallbackValue, out _, out uint bits, out _);
        return bits;
    }

    private static bool CheckCollapsedComparisons(
        (decimal Dec, float F32) o,
        (decimal Dec, float F32) h,
        (decimal Dec, float F32) l,
        (decimal Dec, float F32) c,
        bool allValid)
    {
        if (!allValid) return false;

        static bool Collapsed((decimal Dec, float F32) a, (decimal Dec, float F32) b) =>
            a.Dec != b.Dec && BitConverter.SingleToUInt32Bits(a.F32) == BitConverter.SingleToUInt32Bits(b.F32);

        return Collapsed(h, o) || Collapsed(h, c) || Collapsed(h, l) || Collapsed(l, o) || Collapsed(l, c) || Collapsed(o, c);
    }

    private static List<CandleViolationCode> DescribeActiveViolations(CandleData bar, bool isContinuousFutures)
    {
        var active = new List<CandleViolationCode>();
        foreach (CandleViolationCode code in CandleInvariant.Describe(bar))
        {
            if (isContinuousFutures && code == CandleViolationCode.NonPositivePrice)
            {
                continue;
            }
            active.Add(code);
        }
        return active;
    }

    private static string FormatOrigCell(HistoryPriceCell cell) =>
        cell.IsValid && cell.DecimalValue.HasValue
            ? (cell.RawFloat32Bits.HasValue ? HistoryBinary32Codec.FormatExactBinary32Decimal(cell.RawFloat32Bits.Value) : cell.DecimalValue.Value.ToString(CultureInfo.InvariantCulture))
            : cell.State.ToString();

    private static string FormatRowSummary(string o, string h, string l, string c, string v) =>
        $"O={o}, H={h}, L={l}, C={c}, V={v}";
}

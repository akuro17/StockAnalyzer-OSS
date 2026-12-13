namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed record JQuantsSummaryRawRow(
    string Code,
    string DisclosedDate,
    string CurrentFiscalYearEnd,
    string CurrentPeriodType,
    decimal? SharesOutstandingFy,
    decimal? TreasurySharesFy,
    decimal? DividendAnnual,
    decimal? Eps,
    decimal? Bps);

public sealed record JQuantsLatestFyRecord(
    string Code,
    string CanonicalSymbol,
    string FiscalYearEnd,
    string DisclosedDate,
    decimal? SharesOutstandingFy,
    decimal? TreasurySharesFy,
    decimal? DividendAnnual,
    decimal? Eps,
    decimal? Bps,
    bool SplitAdjusted);

public sealed record MultiYearComparisonGuardResult(
    bool IsAllowed,
    string? ErrorCode,
    string? ErrorMessage);

public static class JQuantsSummaryLatestFyExtractor
{
    public const string SplitUnadjustedErrorCode = "SPLIT_ADJUSTMENT_REQUIRED";

    /// <summary>
    /// Spec §5.2: Groups by (code, CurFYEn), keeps only CurPerType == "FY" with actuals
    /// (ShOutFY != null || DivAnn != null), and selects the single latest row by DiscDate DESC.
    /// Always sets SplitAdjusted = false.
    /// </summary>
    public static IReadOnlyList<JQuantsLatestFyRecord> ExtractLatestConfirmedFyRows(
        IEnumerable<JQuantsSummaryRawRow> rawRows)
    {
        ArgumentNullException.ThrowIfNull(rawRows);

        var latestByKey = new Dictionary<(string Canonical, string FyEnd), JQuantsSummaryRawRow>();

        foreach (var row in rawRows)
        {
            if (string.IsNullOrWhiteSpace(row.Code) ||
                string.IsNullOrWhiteSpace(row.CurrentFiscalYearEnd) ||
                string.IsNullOrWhiteSpace(row.DisclosedDate))
            {
                continue;
            }

            if (!string.Equals(row.CurrentPeriodType?.Trim(), "FY", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!row.SharesOutstandingFy.HasValue && !row.DividendAnnual.HasValue)
            {
                continue;
            }

            if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(row.Code, out var canonical))
            {
                continue;
            }

            var fyEnd = row.CurrentFiscalYearEnd.Trim();
            var key = (canonical, fyEnd);

            if (!latestByKey.TryGetValue(key, out var existing) ||
                string.CompareOrdinal(row.DisclosedDate.Trim(), existing.DisclosedDate.Trim()) > 0)
            {
                latestByKey[key] = row;
            }
        }

        var results = new List<JQuantsLatestFyRecord>(latestByKey.Count);
        foreach (var kvp in latestByKey)
        {
            var r = kvp.Value;
            results.Add(new JQuantsLatestFyRecord(
                r.Code.Trim(),
                kvp.Key.Canonical,
                kvp.Key.FyEnd,
                r.DisclosedDate.Trim(),
                r.SharesOutstandingFy,
                r.TreasurySharesFy,
                r.DividendAnnual,
                r.Eps,
                r.Bps,
                SplitAdjusted: false));
        }

        results.Sort(static (a, b) =>
        {
            var cmp = string.CompareOrdinal(a.CanonicalSymbol, b.CanonicalSymbol);
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(b.FiscalYearEnd, a.FiscalYearEnd);
        });

        return results;
    }

    /// <summary>
    /// Spec §5.2 contrapositive invariant: prohibits automatic multi-year growth or consecutive dividend
    /// calculation on unadjusted (SplitAdjusted == false) J-Quants series.
    /// </summary>
    public static MultiYearComparisonGuardResult EnsureSplitAdjustedForMultiYearComparison(
        IReadOnlyList<JQuantsLatestFyRecord> series)
    {
        ArgumentNullException.ThrowIfNull(series);

        foreach (var item in series)
        {
            if (!item.SplitAdjusted)
            {
                return new MultiYearComparisonGuardResult(
                    false,
                    SplitUnadjustedErrorCode,
                    $"Series for {item.CanonicalSymbol} is not split-adjusted (split_adjusted=false). Multi-year comparison is prohibited without split reconciliation.");
            }
        }

        return new MultiYearComparisonGuardResult(true, null, null);
    }
}

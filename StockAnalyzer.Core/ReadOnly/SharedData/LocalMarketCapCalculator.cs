using System.Globalization;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Services.Fundamentals;

namespace StockAnalyzer.Core.ReadOnly.SharedData;

public static class MarketCapUnavailableReasons
{
    public const string PriceUnavailable = "PRICE_UNAVAILABLE";
    public const string SharesUnavailable = "SHARES_UNAVAILABLE";
    public const string TreasurySharesUnavailable = "TREASURY_SHARES_UNAVAILABLE";
    public const string InvalidNetShares = "INVALID_NET_SHARES";
    public const string SplitAdjustmentRequired = JQuantsSummaryLatestFyExtractor.SplitUnadjustedErrorCode;
    public const string DecimalOverflow = "DECIMAL_OVERFLOW";
}

public sealed record LocalPricePoint(
    string CanonicalSymbol,
    decimal ClosePrice,
    string CloseDate);

public sealed record LocalMarketCapItem(
    string Symbol,
    string CanonicalSymbol,
    decimal? ClosePrice,
    string? CloseDate,
    decimal? SharesOut,
    decimal? TreasuryShares,
    decimal? NetShares,
    decimal? MarketCap,
    string? Reason,
    bool PriceDataAvailable,
    bool SplitAdjusted);

public sealed record LocalMarketCapBatchResult(
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<LocalMarketCapItem> Items);

public static class LocalMarketCapCalculator
{
    public const int MaxSymbolsPerRequest = 200;

    /// <summary>
    /// Spec §6.2 & §8.1: Computes net_shares = ShOutFY - TrShFY and market_cap = close_price * net_shares
    /// using System.Decimal. Never falls back to 0m on missing or invalid inputs.
    /// </summary>
    public static LocalMarketCapBatchResult CalculateBatch(
        IReadOnlyList<string> symbols,
        IReadOnlyDictionary<string, LocalPricePoint> localPrices,
        IReadOnlyDictionary<string, JQuantsLatestFyRecord> latestFyByCanonical)
        => CalculateBatch(symbols, localPrices, latestFyByCanonical, splitHistoriesByCanonical: null);

    /// <summary>
    /// Split-aware overload: when <paramref name="splitHistoriesByCanonical"/> is provided and the FY record
    /// is unadjusted (<c>SplitAdjusted == false</c>), applies <see cref="FiledMetricsCalculator.ComputeSplitFactorAfter"/>
    /// from the FY end date through the latest Yahoo Finance daily bar, failing closed with
    /// <see cref="MarketCapUnavailableReasons.SplitAdjustmentRequired"/> if split history is incomplete.
    /// </summary>
    public static LocalMarketCapBatchResult CalculateBatch(
        IReadOnlyList<string> symbols,
        IReadOnlyDictionary<string, LocalPricePoint> localPrices,
        IReadOnlyDictionary<string, JQuantsLatestFyRecord> latestFyByCanonical,
        IReadOnlyDictionary<string, SplitDividendHistory>? splitHistoriesByCanonical)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(localPrices);
        ArgumentNullException.ThrowIfNull(latestFyByCanonical);

        if (symbols.Count < 1 || symbols.Count > MaxSymbolsPerRequest)
        {
            return new LocalMarketCapBatchResult(
                false,
                SharedDataErrorCodes.InvalidArgument,
                $"Symbols count must be between 1 and {MaxSymbolsPerRequest}.",
                Array.Empty<LocalMarketCapItem>());
        }

        var enforceSplitHistory = splitHistoriesByCanonical is not null;
        var items = new List<LocalMarketCapItem>(symbols.Count);
        foreach (var rawSymbol in symbols)
        {
            var canonical = SharedDataSymbolNormalizer.NormalizeToCanonical(rawSymbol);
            SplitDividendHistory? splitHistory = null;
            if (splitHistoriesByCanonical is not null)
            {
                splitHistoriesByCanonical.TryGetValue(canonical, out splitHistory);
            }

            items.Add(CalculateSingle(rawSymbol, canonical, localPrices, latestFyByCanonical, splitHistory, enforceSplitHistory));
        }

        return new LocalMarketCapBatchResult(true, null, null, items);
    }

    private static LocalMarketCapItem CalculateSingle(
        string rawSymbol,
        string canonical,
        IReadOnlyDictionary<string, LocalPricePoint> localPrices,
        IReadOnlyDictionary<string, JQuantsLatestFyRecord> latestFyByCanonical,
        SplitDividendHistory? splitHistory,
        bool enforceSplitHistory)
    {
        var hasPrice = localPrices.TryGetValue(canonical, out var pricePoint);
        var hasFy = latestFyByCanonical.TryGetValue(canonical, out var fyRecord);

        var sharesOut = hasFy ? fyRecord!.SharesOutstandingFy : null;
        var treasuryShares = hasFy ? fyRecord!.TreasurySharesFy : null;
        var splitAdjusted = hasFy && fyRecord!.SplitAdjusted;

        if (!hasPrice || pricePoint!.ClosePrice <= 0m)
        {
            return new LocalMarketCapItem(
                rawSymbol,
                canonical,
                hasPrice ? pricePoint!.ClosePrice : null,
                hasPrice ? pricePoint!.CloseDate : null,
                sharesOut,
                treasuryShares,
                null,
                null,
                MarketCapUnavailableReasons.PriceUnavailable,
                PriceDataAvailable: hasPrice,
                SplitAdjusted: splitAdjusted);
        }

        if (!sharesOut.HasValue || sharesOut.Value <= 0m)
        {
            return new LocalMarketCapItem(
                rawSymbol,
                canonical,
                pricePoint.ClosePrice,
                pricePoint.CloseDate,
                sharesOut,
                treasuryShares,
                null,
                null,
                MarketCapUnavailableReasons.SharesUnavailable,
                PriceDataAvailable: true,
                SplitAdjusted: splitAdjusted);
        }

        if (!treasuryShares.HasValue)
        {
            return new LocalMarketCapItem(
                rawSymbol,
                canonical,
                pricePoint.ClosePrice,
                pricePoint.CloseDate,
                sharesOut,
                null,
                null,
                null,
                MarketCapUnavailableReasons.TreasurySharesUnavailable,
                PriceDataAvailable: true,
                SplitAdjusted: splitAdjusted);
        }

        var netSharesRaw = sharesOut.Value - treasuryShares.Value;
        if (netSharesRaw <= 0m)
        {
            return new LocalMarketCapItem(
                rawSymbol,
                canonical,
                pricePoint.ClosePrice,
                pricePoint.CloseDate,
                sharesOut,
                treasuryShares,
                netSharesRaw,
                null,
                MarketCapUnavailableReasons.InvalidNetShares,
                PriceDataAvailable: true,
                SplitAdjusted: splitAdjusted);
        }

        var netShares = netSharesRaw;
        if (enforceSplitHistory && !splitAdjusted)
        {
            if (splitHistory is null ||
                !DateOnly.TryParseExact(
                    fyRecord!.FiscalYearEnd,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var fyEndDate))
            {
                return new LocalMarketCapItem(
                    rawSymbol,
                    canonical,
                    pricePoint.ClosePrice,
                    pricePoint.CloseDate,
                    sharesOut,
                    treasuryShares,
                    null,
                    null,
                    MarketCapUnavailableReasons.SplitAdjustmentRequired,
                    PriceDataAvailable: true,
                    SplitAdjusted: false);
            }

            var splitFactor = FiledMetricsCalculator.ComputeSplitFactorAfter(splitHistory, fyEndDate);
            if (splitFactor.Reason == FiledReason.Overflow)
            {
                return new LocalMarketCapItem(
                    rawSymbol,
                    canonical,
                    pricePoint.ClosePrice,
                    pricePoint.CloseDate,
                    sharesOut,
                    treasuryShares,
                    null,
                    null,
                    MarketCapUnavailableReasons.DecimalOverflow,
                    PriceDataAvailable: true,
                    SplitAdjusted: false);
            }

            if (splitFactor.Reason != FiledReason.None || !splitFactor.Value.HasValue || splitFactor.Value.Value <= 0m)
            {
                return new LocalMarketCapItem(
                    rawSymbol,
                    canonical,
                    pricePoint.ClosePrice,
                    pricePoint.CloseDate,
                    sharesOut,
                    treasuryShares,
                    null,
                    null,
                    MarketCapUnavailableReasons.SplitAdjustmentRequired,
                    PriceDataAvailable: true,
                    SplitAdjusted: false);
            }

            try
            {
                netShares = checked(netSharesRaw * splitFactor.Value.Value);
                splitAdjusted = true;
            }
            catch (OverflowException)
            {
                return new LocalMarketCapItem(
                    rawSymbol,
                    canonical,
                    pricePoint.ClosePrice,
                    pricePoint.CloseDate,
                    sharesOut,
                    treasuryShares,
                    null,
                    null,
                    MarketCapUnavailableReasons.DecimalOverflow,
                    PriceDataAvailable: true,
                    SplitAdjusted: false);
            }
        }

        try
        {
            var marketCap = checked(pricePoint.ClosePrice * netShares);
            return new LocalMarketCapItem(
                rawSymbol,
                canonical,
                pricePoint.ClosePrice,
                pricePoint.CloseDate,
                sharesOut,
                treasuryShares,
                netShares,
                marketCap,
                null,
                PriceDataAvailable: true,
                SplitAdjusted: splitAdjusted);
        }
        catch (OverflowException)
        {
            return new LocalMarketCapItem(
                rawSymbol,
                canonical,
                pricePoint.ClosePrice,
                pricePoint.CloseDate,
                sharesOut,
                treasuryShares,
                netShares,
                null,
                MarketCapUnavailableReasons.DecimalOverflow,
                PriceDataAvailable: true,
                SplitAdjusted: splitAdjusted);
        }
    }
}

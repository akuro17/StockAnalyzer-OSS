#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Shared read-only market data loader and statistical preprocessing helper for pair-trading sub-services.
/// Provides per-request unique-symbol caching (one read per unique symbol per request) while remaining
/// stateless and thread-safe as a singleton.
/// </summary>
public sealed class PairMarketDataLoader
{
    internal const double MaxAllowedMissingRatio = 0.05;
    internal const int MaxAllowedConsecutiveMissingDays = 3;

    private readonly IPairRawBarSource _rawBarSource;
    private readonly IReadOnlyMarketDataSource? _marketDataSource;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PairMarketDataLoader>? _logger;
    private readonly IOhlcQuarantineStore? _quarantineStore;

    public PairMarketDataLoader(
        IPairRawBarSource rawBarSource,
        IReadOnlyMarketDataSource? marketDataSource = null,
        TimeProvider? timeProvider = null,
        ILogger<PairMarketDataLoader>? logger = null,
        IOhlcQuarantineStore? quarantineStore = null)
    {
        _rawBarSource = rawBarSource ?? throw new ArgumentNullException(nameof(rawBarSource));
        _marketDataSource = marketDataSource;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
        _quarantineStore = quarantineStore;
    }

    /// <summary>Gets whether an optional read-only market metadata source is configured.</summary>
    public bool HasMarketDataSource => _marketDataSource is not null;

    /// <summary>Gets the underlying read-only raw bar source.</summary>
    public IPairRawBarSource RawBarSource => _rawBarSource;

    /// <summary>Creates a fresh per-request data cache scope so each unique symbol is loaded at most once.</summary>
    public PairRequestDataScope CreateRequestScope() => new(this);

    /// <summary>
    /// Reads raw bars for <paramref name="symbol"/> and defensively enforces causal date bounds
    /// even if the underlying <see cref="IPairRawBarSource"/> ignores date filters.
    /// </summary>
    public async Task<ImmutableArray<PairRawBar>> ReadRawBarsNormalizedAsync(
        string symbol,
        DateOnly? startDate,
        DateOnly? endDate,
        CancellationToken cancellationToken)
    {
        if (_quarantineStore is not null)
        {
            await _quarantineStore.ThrowIfQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
        }

        ImmutableArray<PairRawBar> raw = await _rawBarSource
            .ReadPairRawBarsAsync(symbol, startDate: startDate, endDate: endDate, cancellationToken)
            .ConfigureAwait(false);

        if (raw.IsDefaultOrEmpty)
        {
            return ImmutableArray<PairRawBar>.Empty;
        }

        if (!startDate.HasValue && !endDate.HasValue)
        {
            return raw;
        }

        bool needsFilter = false;
        for (int i = 0; i < raw.Length; i++)
        {
            DateOnly date = raw[i].TradingDate;
            if ((startDate.HasValue && date < startDate.Value)
                || (endDate.HasValue && date > endDate.Value))
            {
                needsFilter = true;
                break;
            }
        }

        if (!needsFilter)
        {
            return raw;
        }

        var filtered = ImmutableArray.CreateBuilder<PairRawBar>(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            PairRawBar bar = raw[i];
            if (startDate.HasValue && bar.TradingDate < startDate.Value)
            {
                continue;
            }

            if (endDate.HasValue && bar.TradingDate > endDate.Value)
            {
                continue;
            }

            filtered.Add(bar);
        }

        return filtered.ToImmutable();
    }

    /// <summary>Attempts to read stored ticker metadata without throwing on <see cref="DataUnavailableException"/>.</summary>
    public async Task<(TickerMetadata? Metadata, bool ReadFailed)> TryLoadMetadataAsync(
        string symbol,
        CancellationToken cancellationToken)
    {
        if (_marketDataSource is null)
        {
            return (null, false);
        }

        try
        {
            TickerMetadata? meta = await _marketDataSource
                .TryGetStoredMetadataAsync(symbol, cancellationToken)
                .ConfigureAwait(false);
            return (meta, false);
        }
        catch (DataUnavailableException ex)
        {
            _logger?.LogDebug(ex, "Stored market metadata unavailable for symbol {Symbol}.", symbol);
            return (null, true);
        }
    }

    /// <summary>Resolves the effective as-of date from explicit request date, latest observed bar, or UTC today.</summary>
    public DateOnly ResolveAsOfDate(DateOnly? requestedAsOfDate, DateOnly? latestObservedDate)
    {
        if (requestedAsOfDate.HasValue)
        {
            return requestedAsOfDate.Value;
        }

        if (latestObservedDate.HasValue)
        {
            return latestObservedDate.Value;
        }

        return DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
    }

    /// <summary>Computes the cumulative positive split multiplier across a raw bar series.</summary>
    public static decimal ComputeCumulativeSplitMultiplier(ReadOnlySpan<PairRawBar> rawBars)
    {
        decimal cumulative = 1m;
        for (int i = 0; i < rawBars.Length; i++)
        {
            if (rawBars[i].SplitFactor is { } factor && factor > 0m && factor != 1m)
            {
                cumulative *= factor;
            }
        }

        return cumulative;
    }

    internal static string NormalizeSymbol(string symbol) => symbol.Trim().ToUpperInvariant();

    internal static string ValidateSingleSymbol(string raw, string paramName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ArgumentException("Symbol must not be null or whitespace.", paramName);
        }

        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsControl(raw[i]))
            {
                throw new ArgumentException("Symbol must not contain control characters.", paramName);
            }
        }

        string normalized = NormalizeSymbol(raw);
        if (normalized.Contains("__", StringComparison.Ordinal))
        {
            throw new ArgumentException("Symbol must not contain the canonical pair delimiter '__'.", paramName);
        }

        for (int i = 0; i < normalized.Length; i++)
        {
            if (char.IsWhiteSpace(normalized[i]))
            {
                throw new ArgumentException("Symbol must not contain internal whitespace.", paramName);
            }
        }

        if (!TickerSymbol.TryCanonicalizeNonSynthetic(normalized, out string canonical))
        {
            throw new ArgumentException("Symbol must be a valid non-synthetic ticker symbol.", paramName);
        }

        return canonical;
    }

    internal static List<string> NormalizeDistinctSymbols(ImmutableArray<string> rawSymbols)
    {
        if (rawSymbols.IsDefaultOrEmpty)
        {
            return new List<string>();
        }

        var unique = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < rawSymbols.Length; i++)
        {
            string normalized = ValidateSingleSymbol(rawSymbols[i], nameof(rawSymbols));
            unique.Add(normalized);
        }

        var sorted = new List<string>(unique);
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    internal static bool HasCorporateActionMetadata(ReadOnlySpan<PairRawBar> rawBars)
    {
        for (int i = 0; i < rawBars.Length; i++)
        {
            if (rawBars[i].SplitFactor is not null || rawBars[i].RawDividend is not null)
            {
                return true;
            }
        }

        return false;
    }

    internal static DateOnly? ResolveLatestRawDate(ReadOnlySpan<PairRawBar> rawY, ReadOnlySpan<PairRawBar> rawX)
    {
        DateOnly? latest = null;
        if (!rawY.IsEmpty)
        {
            latest = rawY[^1].TradingDate;
        }

        if (!rawX.IsEmpty)
        {
            DateOnly lastX = rawX[^1].TradingDate;
            if (!latest.HasValue || lastX > latest.Value)
            {
                latest = lastX;
            }
        }

        return latest;
    }

    internal static bool TryAlignPairSeriesSafe(
        string symbolY,
        ReadOnlySpan<PairRawBar> rawY,
        string symbolX,
        ReadOnlySpan<PairRawBar> rawX,
        bool strictPriceBasis,
        out AlignedPairData? aligned,
        out string? failureReason)
    {
        try
        {
            aligned = PairPriceReconstructor.AlignPairSeries(symbolY, rawY, symbolX, rawX, strictPriceBasis);
            failureReason = null;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            aligned = null;
            failureReason = PairTradingService.NonPositivePriceReason;
            return false;
        }
        catch (InvalidOperationException)
        {
            aligned = null;
            failureReason = strictPriceBasis
                ? PairTradingService.StrictPriceBasisUnavailableReason
                : PairTradingService.PriceReconstructionFailedReason;
            return false;
        }
    }

    internal static bool TryReconstructDualPricesSafe(
        ReadOnlySpan<PairRawBar> rawBars,
        bool strictPriceBasis,
        out ImmutableArray<DualPriceBar> dualBars,
        out string? failureReason,
        decimal postDateSplitMultiplier = 1m)
    {
        try
        {
            dualBars = PairPriceReconstructor.ReconstructDualPrices(rawBars, strictPriceBasis, postDateSplitMultiplier);
            failureReason = null;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            dualBars = ImmutableArray<DualPriceBar>.Empty;
            failureReason = PairTradingService.NonPositivePriceReason;
            return false;
        }
        catch (InvalidOperationException)
        {
            dualBars = ImmutableArray<DualPriceBar>.Empty;
            failureReason = strictPriceBasis
                ? PairTradingService.StrictPriceBasisUnavailableReason
                : PairTradingService.PriceReconstructionFailedReason;
            return false;
        }
    }

    internal static AlignedPairData CreateEmptyAlignedPairData(
        PairCanonicalKey pair,
        string symbolY,
        string symbolX)
    {
        return new AlignedPairData(
            Pair: pair,
            SymbolY: symbolY,
            SymbolX: symbolX,
            StatisticalBarsY: ImmutableArray<DualPriceBar>.Empty,
            StatisticalBarsX: ImmutableArray<DualPriceBar>.Empty,
            BacktestBarsY: ImmutableArray<DualPriceBar>.Empty,
            BacktestBarsX: ImmutableArray<DualPriceBar>.Empty,
            InnerJoinCount: 0,
            UnionCount: 0,
            MissingRatio: 1.0,
            MaxConsecutiveMissingDays: 0);
    }

    internal static (double MissingRatio, int MaxConsecutiveMissingDays) ComputeWindowMissingness(
        ReadOnlySpan<DualPriceBar> backtestY,
        ReadOnlySpan<DualPriceBar> backtestX,
        DateOnly windowStart,
        DateOnly windowEnd)
    {
        int unionCount = 0;
        int missingDays = 0;
        int currentStreak = 0;
        int maxStreak = 0;

        int len = Math.Min(backtestY.Length, backtestX.Length);
        for (int i = 0; i < len; i++)
        {
            DateOnly date = backtestY[i].TradingDate;
            if (date < windowStart || date > windowEnd)
            {
                continue;
            }

            unionCount++;
            bool bothObserved = backtestY[i].IsObserved && backtestX[i].IsObserved;
            if (!bothObserved)
            {
                missingDays++;
                currentStreak++;
                if (currentStreak > maxStreak)
                {
                    maxStreak = currentStreak;
                }
            }
            else
            {
                currentStreak = 0;
            }
        }

        double ratio = unionCount > 0 ? (double)missingDays / unionCount : 1.0;
        return (ratio, maxStreak);
    }

    internal static bool TryBuildLogPrices(
        ReadOnlySpan<DualPriceBar> barsY,
        ReadOnlySpan<DualPriceBar> barsX,
        out double[] logY,
        out double[] logX)
    {
        int n = Math.Min(barsY.Length, barsX.Length);
        logY = new double[n];
        logX = new double[n];

        for (int i = 0; i < n; i++)
        {
            double py = barsY[i].ForwardAdjustedClose;
            double px = barsX[i].ForwardAdjustedClose;
            if (!double.IsFinite(py) || py <= 0.0 || !double.IsFinite(px) || px <= 0.0)
            {
                return false;
            }

            logY[i] = Math.Log(py);
            logX[i] = Math.Log(px);
        }

        return true;
    }

    internal static bool TryComputeOlsResiduals(
        ReadOnlySpan<double> logY,
        ReadOnlySpan<double> logX,
        EngleGrangerDirectionResult yOnX,
        out double[] residuals)
    {
        if (!yOnX.Intercept.HasValue || !yOnX.Intercept.Value.HasValue
            || !yOnX.HedgeRatio.HasValue || !yOnX.HedgeRatio.Value.HasValue
            || logY.Length != logX.Length
            || logY.Length == 0)
        {
            residuals = Array.Empty<double>();
            return false;
        }

        double intercept = yOnX.Intercept.Value.Value;
        double hedgeRatio = yOnX.HedgeRatio.Value.Value;
        residuals = new double[logY.Length];
        for (int i = 0; i < logY.Length; i++)
        {
            double r = logY[i] - (intercept + (hedgeRatio * logX[i]));
            if (!double.IsFinite(r))
            {
                residuals = Array.Empty<double>();
                return false;
            }

            residuals[i] = r;
        }

        return true;
    }

    internal static KpssResult CreateUnassessedKpss(string reason)
    {
        HonestValue<double?> u = HonestValue<double?>.Unassessed(reason);
        return new KpssResult(u, u, false, 0, false);
    }

    internal static OuHalfLifeResult CreateUnassessedOuHalfLife(int sampleSize, string reason)
    {
        HonestValue<double?> u = HonestValue<double?>.Unassessed(reason);
        return new OuHalfLifeResult(u, u, false, sampleSize);
    }

    internal static LaggedZScoreSnapshot CreateUnassessedZScore(DateOnly date, int window, string reason)
    {
        HonestValue<double?> u = HonestValue<double?>.Unassessed(reason);
        return new LaggedZScoreSnapshot(date, window, u, u, u, u);
    }

    internal static OlsCusumResult CreateUnassessedCusum(int sampleSize, string reason)
    {
        HonestValue<double?> u = HonestValue<double?>.Unassessed(reason);
        return new OlsCusumResult(u, u, u, false, sampleSize);
    }

    internal static void AddUniqueWarning(List<string> warnings, string warning)
    {
        for (int i = 0; i < warnings.Count; i++)
        {
            if (string.Equals(warnings[i], warning, StringComparison.Ordinal))
            {
                return;
            }
        }

        warnings.Add(warning);
    }

    internal static ImmutableArray<string> MergeWarningsUnique(
        ImmutableArray<string> existing,
        IReadOnlyList<string> additions)
    {
        var merged = new List<string>((existing.IsDefault ? 0 : existing.Length) + additions.Count);
        if (!existing.IsDefault)
        {
            for (int i = 0; i < existing.Length; i++)
            {
                AddUniqueWarning(merged, existing[i]);
            }
        }

        for (int i = 0; i < additions.Count; i++)
        {
            AddUniqueWarning(merged, additions[i]);
        }

        return merged.ToImmutableArray();
    }

    /// <summary>
    /// Per-request in-memory cache guaranteeing each unique symbol is read at most once per request.
    /// </summary>
    public sealed class PairRequestDataScope
    {
        private readonly PairMarketDataLoader _loader;
        private readonly Dictionary<SymbolDateRangeKey, ImmutableArray<PairRawBar>> _rawBarsCache = new(SymbolDateRangeKeyComparer.Instance);
        private readonly Dictionary<SymbolDateRangeKey, decimal> _postDateSplitCache = new(SymbolDateRangeKeyComparer.Instance);
        private readonly Dictionary<string, (TickerMetadata? Metadata, bool ReadFailed)> _metadataCache = new(StringComparer.OrdinalIgnoreCase);

        internal PairRequestDataScope(PairMarketDataLoader loader)
        {
            _loader = loader;
        }

        public async Task<ImmutableArray<PairRawBar>> ReadRawBarsNormalizedAsync(
            string symbol,
            DateOnly? startDate,
            DateOnly? endDate,
            CancellationToken cancellationToken)
        {
            var key = new SymbolDateRangeKey(symbol, startDate, endDate);
            if (_rawBarsCache.TryGetValue(key, out ImmutableArray<PairRawBar> cached))
            {
                return cached;
            }

            ImmutableArray<PairRawBar> loaded = await _loader
                .ReadRawBarsNormalizedAsync(symbol, startDate, endDate, cancellationToken)
                .ConfigureAwait(false);
            _rawBarsCache[key] = loaded;
            return loaded;
        }

        public async Task<decimal> GetPostDateSplitMultiplierAsync(
            string symbol,
            DateOnly endDate,
            CancellationToken cancellationToken)
        {
            var key = new SymbolDateRangeKey(symbol, null, endDate);
            if (_postDateSplitCache.TryGetValue(key, out decimal cached))
            {
                return cached;
            }

            decimal multiplier = await _loader._rawBarSource
                .GetPostDateSplitMultiplierAsync(symbol, endDate, cancellationToken)
                .ConfigureAwait(false);
            _postDateSplitCache[key] = multiplier;
            return multiplier;
        }

        public async Task<(TickerMetadata? Metadata, bool ReadFailed)> TryLoadMetadataAsync(
            string symbol,
            CancellationToken cancellationToken)
        {
            if (_metadataCache.TryGetValue(symbol, out (TickerMetadata? Metadata, bool ReadFailed) cached))
            {
                return cached;
            }

            (TickerMetadata? Metadata, bool ReadFailed) loaded = await _loader
                .TryLoadMetadataAsync(symbol, cancellationToken)
                .ConfigureAwait(false);
            _metadataCache[symbol] = loaded;
            return loaded;
        }
    }

    private readonly record struct SymbolDateRangeKey(string Symbol, DateOnly? StartDate, DateOnly? EndDate);

    private sealed class SymbolDateRangeKeyComparer : IEqualityComparer<SymbolDateRangeKey>
    {
        public static readonly SymbolDateRangeKeyComparer Instance = new();

        public bool Equals(SymbolDateRangeKey x, SymbolDateRangeKey y)
        {
            return StringComparer.OrdinalIgnoreCase.Equals(x.Symbol, y.Symbol)
                && x.StartDate == y.StartDate
                && x.EndDate == y.EndDate;
        }

        public int GetHashCode(SymbolDateRangeKey obj)
        {
            return HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Symbol),
                obj.StartDate,
                obj.EndDate);
        }
    }
}

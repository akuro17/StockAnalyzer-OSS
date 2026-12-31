using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Manages multi-timeframe candle data with an LRU-like cache.
/// Supports lazy loading, local aggregation (daily → weekly/monthly),
/// and CancellationToken-based task cancellation for rapid timeframe switching.
/// </summary>
public interface ITimeFrameSourceCutoff
{
    Task<CandleBatchWithSourceCutoff> GetCandlesWithSourceCutoffAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken);
}

public readonly record struct CandleBatchWithSourceCutoff(IReadOnlyList<CandleData> Candles, DateTime? LastSourceDailyTimestamp);

public class TimeFrameManager : ITimeFrameManager, ITimeFrameSourceCutoff
{
    // Upper bounds of the daily bars of one period (trading days are fewer), used to size the daily load for a weekly or monthly list.
    private const int DailyBarsPerWeekBound = 7;
    private const int DailyBarsPerMonthBound = 30;

    private readonly IDataService _dataService;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();
    private readonly int _maxCacheEntries;
    private readonly ISymbolLookupSnapshotProvider? _snapshotProvider;
    private readonly IDatasetGenerationVerifier? _generationVerifier;
    private volatile SymbolLookupSnapshot? _lastSnapshot;

    /// <summary>
    /// Initializes a new instance of TimeFrameManager.
    /// </summary>
    /// <param name="dataService">Underlying data service for loading candle data.</param>
    /// <param name="maxCacheEntries">Maximum number of cache entries before eviction.</param>
    /// <param name="snapshotProvider">Optional provider for literal-first symbol classification.</param>
    /// <param name="generationVerifier">
    /// Optional D13 A generation verifier. When supplied, both cache lookup and insertion are bypassed unless verified
    /// cross-writer generation evidence matches. Desktop consumers omit this (<see langword="null"/>) to preserve legacy behavior.
    /// </param>
    public TimeFrameManager(
        IDataService dataService,
        int maxCacheEntries = 20,
        ISymbolLookupSnapshotProvider? snapshotProvider = null,
        IDatasetGenerationVerifier? generationVerifier = null)
    {
        _dataService = dataService ?? throw new ArgumentNullException(nameof(dataService));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCacheEntries, 1);
        _maxCacheEntries = maxCacheEntries;
        _snapshotProvider = snapshotProvider;
        _generationVerifier = generationVerifier;
    }

    /// <summary>
    /// Validates <paramref name="maxCacheEntries"/> against <see cref="Models.Settings.TimeFrameCacheLimits"/> at composition time
    /// so hard-band violations fail fast regardless of DI resolution order.
    /// </summary>
    public static TimeFrameManager CreateConfigured(
        IDataService dataService,
        int maxCacheEntries,
        Microsoft.Extensions.Logging.ILogger<TimeFrameManager>? logger = null,
        ISymbolLookupSnapshotProvider? snapshotProvider = null,
        IDatasetGenerationVerifier? generationVerifier = null)
    {
        var warnings = Models.Settings.TimeFrameCacheSettingsValidator.Validate(maxCacheEntries);
        if (logger is not null)
        {
            foreach (var warning in warnings)
            {
                Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, "{SettingWarning}", warning);
            }
        }

        return new TimeFrameManager(dataService, maxCacheEntries, snapshotProvider, generationVerifier);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CandleData>> GetCandlesAsync(
        string symbol,
        TimeFrame timeFrame,
        int count = 200,
        CancellationToken cancellationToken = default)
    {
        return (await GetCandlesWithSourceCutoffAsync(symbol, timeFrame, count, cancellationToken)).Candles;
    }

    public async Task<CandleBatchWithSourceCutoff> GetCandlesWithSourceCutoffAsync(
        string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(symbol))
        {
            return new(Array.Empty<CandleData>(), null);
        }

        SymbolLookupSnapshot? snapshot = SymbolLookupSnapshotScope.Current;
        if (snapshot is null && _snapshotProvider is not null && SymbolLookupSnapshot.IsAmbiguousHyphenatedCandidate(symbol))
        {
            snapshot = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        }

        if (snapshot is not null)
        {
            _lastSnapshot = snapshot;
        }

        string effectiveSymbol = symbol;
        if (snapshot is not null)
        {
            SymbolClassification classified = snapshot.Classify(symbol);
            if (classified.Kind != SymbolClassificationKind.Unresolved)
            {
                effectiveSymbol = classified.CanonicalSymbol;
            }
        }

        using IDisposable? scopeGuard = snapshot is not null ? SymbolLookupSnapshotScope.Enter(snapshot) : null;
        string cacheKey = BuildCacheKey(effectiveSymbol, timeFrame);
        DatasetGenerationEvidence? targetEvidence = null;
        bool targetLookupAllowed = TryCheckGenerationForLookup(cacheKey, out targetEvidence);

        // 1. Check cache for exact match. An entry answers a request only when it holds enough AND (when generation-gated) matches verified evidence.
        if (targetLookupAllowed
            && _cache.TryGetValue(cacheKey, out var cached)
            && cached.Covers(count)
            && cached.MatchesGeneration(_generationVerifier, targetEvidence))
        {
            cached.LastAccessed = DateTime.UtcNow;
            // Ensure we only return up to the requested count from the cache
            return new((count > 0 && cached.Data.Count > count)
                ? cached.Data.Skip(cached.Data.Count - count).ToList()
                : cached.Data, cached.LastSourceDailyTimestamp);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. For weekly/monthly: always aggregate from daily data
        if (TimeFrameAggregator.IsPeriodFrame(timeFrame))
        {
            string dailyKey = BuildCacheKey(effectiveSymbol, TimeFrame.D1);

            // Daily bars the period count needs (generously: a week or month holds fewer than 7 or 30 daily bars); the whole history for count <= 0.
            int dailyCount = count <= 0 ? 0 : (int)Math.Min((long)count * (timeFrame == TimeFrame.MN1 ? DailyBarsPerMonthBound : DailyBarsPerWeekBound), int.MaxValue);
            IReadOnlyList<CandleData> dailyData;
            bool dailyComplete;
            bool dailyCacheable = TryCheckGenerationForLookup(dailyKey, out DatasetGenerationEvidence? dailyEvidence);

            if (dailyCacheable
                && _cache.TryGetValue(dailyKey, out var dailyCached)
                && dailyCached.Covers(dailyCount)
                && dailyCached.MatchesGeneration(_generationVerifier, dailyEvidence))
            {
                dailyCached.LastAccessed = DateTime.UtcNow;
                dailyData = dailyCached.Data;
                dailyComplete = dailyCached.Complete;
            }
            else
            {
                // No daily list in the cache, unverified generation, or too short for this count: load from authoritative source.
                dailyData = await _dataService.LoadCandlesAsync(effectiveSymbol, TimeFrame.D1, dailyCount);
                dailyComplete = dailyCount <= 0 || dailyData.Count < dailyCount;
                if (ShouldStoreForGeneration(dailyKey, dailyEvidence))
                {
                    StoreInCache(dailyKey, dailyData, dailyCount, dailyComplete, dailyData.Count > 0 ? dailyData[^1].Timestamp : null, dailyEvidence);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var periodBars = TimeFrameAggregator.AggregateWithMetadata(dailyData, timeFrame);
            var aggregated = new CandleData[periodBars.Count];
            for (int i = 0; i < aggregated.Length; i++) aggregated[i] = periodBars[i].Candle;
            DateTime? cutoff = periodBars.Count == 0 ? null : periodBars[^1].LastTradingDay;
            // A period list built from a truncated daily list is only as long as that list allows.
            if (targetLookupAllowed
                && ShouldStoreForGeneration(cacheKey, targetEvidence)
                && (_generationVerifier is null || ShouldStoreForGeneration(dailyKey, dailyEvidence)))
            {
                StoreInCache(cacheKey, aggregated, dailyComplete ? count : Math.Min(count, aggregated.Length), dailyComplete, cutoff, targetEvidence);
            }

            // Ensure we only return up to the requested count
            return new((count > 0 && aggregated.Length > count)
                ? aggregated.Skip(aggregated.Length - count).ToList()
                : aggregated, cutoff);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 3. Load from data service directly (Daily or lower timeframes)
        var data = await _dataService.LoadCandlesAsync(effectiveSymbol, timeFrame, count);

        cancellationToken.ThrowIfCancellationRequested();

        DateTime? dailyCutoff = timeFrame == TimeFrame.D1 && data.Count > 0 ? data[^1].Timestamp : null;
        if (targetLookupAllowed && ShouldStoreForGeneration(cacheKey, targetEvidence))
        {
            StoreInCache(cacheKey, data, count, count <= 0 || data.Count < count, dailyCutoff, targetEvidence);
        }

        // Ensure we only return up to the requested count (defensive check)
        return new((count > 0 && data.Count > count)
            ? data.Skip(data.Count - count).ToList()
            : data, dailyCutoff);
    }

    /// <inheritdoc />
    public void InvalidateCache(string? symbol = null)
        => InvalidateCache(symbol, SymbolLookupSnapshotScope.Current ?? _lastSnapshot);

    /// <inheritdoc />
    public void InvalidateCache(string? symbol, SymbolLookupSnapshot? snapshot)
    {
        if (symbol == null)
        {
            _cache.Clear();
            return;
        }

        if (snapshot is not null)
        {
            _lastSnapshot = snapshot;
        }

        SymbolLookupSnapshot? effectiveSnapshot = snapshot ?? _lastSnapshot;
        string trimmedSymbol = symbol.Trim();
        string normTrimmed = TickerHelper.NormalizeTicker(trimmedSymbol);
        string? canonicalSynthetic = null;
        string? canonicalLiteral = null;

        if (effectiveSnapshot is not null)
        {
            SymbolClassification inputClassified = effectiveSnapshot.Classify(trimmedSymbol);
            if (inputClassified.Kind == SymbolClassificationKind.Synthetic)
            {
                canonicalSynthetic = inputClassified.CanonicalSymbol;
            }
            else if (inputClassified.IsLiteral)
            {
                canonicalLiteral = inputClassified.CanonicalSymbol;
            }
        }
        else if (SyntheticSymbolParser.TryParse(trimmedSymbol, out var inputExpr))
        {
            canonicalSynthetic = inputExpr.CanonicalExpression;
        }

        // Remove all entries for the specified symbol, including synthetic expressions containing it
        var keysToRemove = _cache.Keys
            .Where(k =>
            {
                if (k.StartsWith(trimmedSymbol + ":", StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(normTrimmed) && k.StartsWith(normTrimmed + ":", StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(canonicalLiteral) && k.StartsWith(canonicalLiteral + ":", StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(canonicalSynthetic) && k.StartsWith(canonicalSynthetic + ":", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                int colonIdx = k.LastIndexOf(':');
                string keySymbol = colonIdx > 0 ? k[..colonIdx] : k;

                SyntheticSymbolExpression? keyExpr = null;
                if (effectiveSnapshot is not null)
                {
                    SymbolClassification keyClassified = effectiveSnapshot.Classify(keySymbol);
                    if (keyClassified.Kind == SymbolClassificationKind.Synthetic)
                    {
                        keyExpr = keyClassified.ParsedExpression;
                    }
                }
                else if (SyntheticSymbolParser.TryParse(keySymbol, out var parsedExpr))
                {
                    keyExpr = parsedExpr;
                }

                if (keyExpr is { } expr)
                {
                    return string.Equals(expr.LeftSymbol, trimmedSymbol, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(expr.RightSymbol, trimmedSymbol, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(expr.LeftSymbol, normTrimmed, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(expr.RightSymbol, normTrimmed, StringComparison.OrdinalIgnoreCase) ||
                           (!string.IsNullOrEmpty(canonicalLiteral) &&
                            (string.Equals(expr.LeftSymbol, canonicalLiteral, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(expr.RightSymbol, canonicalLiteral, StringComparison.OrdinalIgnoreCase)));
                }

                return false;
            })
            .ToList();

        foreach (var key in keysToRemove)
        {
            _cache.TryRemove(key, out _);
        }
    }

    private static string BuildCacheKey(string symbol, TimeFrame timeFrame)
    {
        return $"{symbol}:{timeFrame}";
    }

    internal int CacheEntryCount => _cache.Count;

    internal void SeedEntryForTest(
        string symbol,
        TimeFrame timeFrame,
        IReadOnlyList<CandleData> data,
        int requestedCount = 0,
        bool complete = true,
        DateTime? cutoff = null,
        string? datasetIdentity = null,
        string? generationId = null)
    {
        string key = BuildCacheKey(symbol, timeFrame);
        _cache[key] = new CacheEntry(data, requestedCount, complete, cutoff, datasetIdentity, generationId);
    }

    private bool TryCheckGenerationForLookup(string datasetIdentity, out DatasetGenerationEvidence? evidence)
    {
        if (_generationVerifier is null)
        {
            evidence = null;
            return true;
        }

        return DatasetGenerationIdentity.TryVerify(_generationVerifier, datasetIdentity, out evidence);
    }

    private bool ShouldStoreForGeneration(string datasetIdentity, DatasetGenerationEvidence? expectedBefore)
    {
        if (_generationVerifier is null)
        {
            return true;
        }

        if (expectedBefore is null)
        {
            return false;
        }

        if (!DatasetGenerationIdentity.TryVerify(_generationVerifier, datasetIdentity, out DatasetGenerationEvidence? after))
        {
            return false;
        }

        return string.Equals(after.DatasetIdentity, expectedBefore.DatasetIdentity, StringComparison.Ordinal)
               && string.Equals(after.GenerationId, expectedBefore.GenerationId, StringComparison.Ordinal);
    }

    private void StoreInCache(
        string key,
        IReadOnlyList<CandleData> data,
        int requestedCount,
        bool complete,
        DateTime? cutoff,
        DatasetGenerationEvidence? evidence)
    {
        var entry = new CacheEntry(data, requestedCount, complete, cutoff, evidence?.DatasetIdentity, evidence?.GenerationId);
        _cache[key] = entry;

        // Evict oldest entries if cache exceeds max size
        while (_cache.Count > _maxCacheEntries)
        {
            var oldest = _cache
                .OrderBy(kvp => kvp.Value.LastAccessed)
                .FirstOrDefault();

            if (!string.IsNullOrEmpty(oldest.Key))
            {
                _cache.TryRemove(oldest.Key, out _);
            }
        }
    }

    private sealed class CacheEntry
    {
        public IReadOnlyList<CandleData> Data { get; }
        public DateTime LastAccessed { get; set; }

        /// <summary>The count the list was loaded for (0 = the whole history was asked for).</summary>
        public int RequestedCount { get; }

        /// <summary>True when the list holds the whole stored history: it was asked for, or the source returned fewer bars than asked.</summary>
        public bool Complete { get; }

        public DateTime? LastSourceDailyTimestamp { get; }

        public string? DatasetIdentity { get; }

        public string? GenerationId { get; }

        public CacheEntry(
            IReadOnlyList<CandleData> data,
            int requestedCount,
            bool complete,
            DateTime? cutoff,
            string? datasetIdentity = null,
            string? generationId = null)
        {
            Data = data;
            RequestedCount = requestedCount;
            Complete = complete;
            LastSourceDailyTimestamp = cutoff;
            DatasetIdentity = datasetIdentity;
            GenerationId = generationId;
            LastAccessed = DateTime.UtcNow;
        }

        /// <summary>Whether this list can answer a request for <paramref name="count"/> bars (count <= 0 asks for everything).</summary>
        public bool Covers(int count) => Complete || (count > 0 && RequestedCount >= count);

        public bool MatchesGeneration(IDatasetGenerationVerifier? verifier, DatasetGenerationEvidence? expected)
        {
            if (verifier is null)
            {
                return true;
            }

            return expected is not null
                   && expected.IsVerifiedFor(expected.DatasetIdentity)
                   && string.Equals(DatasetIdentity, expected.DatasetIdentity, StringComparison.Ordinal)
                   && string.Equals(GenerationId, expected.GenerationId, StringComparison.Ordinal);
        }
    }
}

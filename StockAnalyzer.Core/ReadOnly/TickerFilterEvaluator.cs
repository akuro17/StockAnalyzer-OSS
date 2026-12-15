using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Watchlist;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Evaluates a set of <see cref="FilterRule"/> (all rules AND-ed through <see cref="FilterRuleEvaluator"/>) over symbols, building each
/// <see cref="TickerRow"/> from stored metadata and, only when a rule needs it, the latest daily bars.
/// One instance is one evaluation session: it caches metadata and rows per symbol, so a symbol that is evaluated by several rule sets
/// (stacked filter nodes) is read from the gateway once. Not thread-safe.
/// </summary>
public sealed class TickerFilterEvaluator
{
    /// <summary>Daily bars read per symbol: the latest bar and the one before it, the input of Change and ChangePercent in <see cref="TickerRowCalculator.Compute"/>.</summary>
    private const int RowCandleCount = 2;

    private static readonly HashSet<string> SnapshotLightFields = new(StringComparer.Ordinal)
    {
        "symbol",
        "name",
        "shortname",
        "sector",
        "industry",
        "region",
        "tag",
        "metadatalastupdated",
    };

    private static readonly HashSet<string> SnapshotLongTextFields = new(StringComparer.Ordinal)
    {
        "longbusinesssummary",
        "businesssummary",
        "notes",
        "reminder",
    };

    private static readonly HashSet<string> SnapshotPureCandleFields = new(StringComparer.Ordinal)
    {
        "open",
        "high",
        "low",
        "close",
        "volume",
        "change",
        "changepercent",
        "lastupdatedutc",
    };

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly Dictionary<string, TickerMetadata> _metadataCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TickerRow> _rowWithoutCandlesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TickerRow> _rowWithCandlesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TickerRow> _projectedRowWithoutCandlesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TickerRow> _projectedRowWithCandlesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _hasBarsCache = new(StringComparer.OrdinalIgnoreCase);

    private MetadataSearchSnapshot? _snapshot;
    private bool _snapshotLoaded;

    public TickerFilterEvaluator(IReadOnlyStockAnalyzerGateway gateway)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    /// <summary>
    /// True when any rule reads a candle-dependent <see cref="TickerRow"/> field, either as its <see cref="FilterRule.Field"/> or, for a
    /// field comparison, as its <see cref="FilterRule.Value"/>.
    /// </summary>
    public static bool NeedsCandles(IReadOnlyList<FilterRule>? rules)
    {
        if (rules == null || rules.Count == 0) return false;
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (TickerRow.RequiresCandles(rule.Field))
            {
                return true;
            }
            if (rule.IsCompareToField && TickerRow.RequiresCandles(rule.Value))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The row of <paramref name="symbol"/>. A row that already holds candle data is reused even when <paramref name="needsCandles"/> is false;
    /// otherwise a metadata-only row is built when no candle field is needed, and the latest daily bars are read when it is.
    /// A bar read that fails with <see cref="ArgumentException"/> counts as "no bars"; <see cref="DataUnavailableException"/> propagates.
    /// </summary>
    public async Task<TickerRow> GetRowAsync(string symbol, bool needsCandles, CancellationToken cancellationToken = default)
    {
        if (_rowWithCandlesCache.TryGetValue(symbol, out var fullRow))
        {
            return fullRow;
        }

        if (!needsCandles)
        {
            if (!_rowWithoutCandlesCache.TryGetValue(symbol, out var metaRow))
            {
                var meta = await GetMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
                metaRow = TickerRowCalculator.Compute(symbol, meta, Array.Empty<CandleData>());
                _rowWithoutCandlesCache[symbol] = metaRow;
            }
            return metaRow;
        }

        var metadata = await GetMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<CandleData> candles = await LoadCandlesForRowAsync(symbol, cancellationToken).ConfigureAwait(false);

        fullRow = TickerRowCalculator.Compute(symbol, metadata, candles);
        _rowWithCandlesCache[symbol] = fullRow;
        _hasBarsCache[symbol] = candles.Count > 0;
        return fullRow;
    }

    /// <summary>
    /// True when at least one daily bar of <paramref name="symbol"/> is stored. The bars are read the way <see cref="GetRowAsync"/> reads them
    /// for a candle-dependent rule and kept, so a symbol that is checked here and then evaluated with such a rule is read once.
    /// </summary>
    public async Task<bool> HasStoredBarsAsync(string symbol, CancellationToken cancellationToken = default)
    {
        if (!_hasBarsCache.TryGetValue(symbol, out bool hasBars))
        {
            await GetRowAsync(symbol, needsCandles: true, cancellationToken).ConfigureAwait(false);
            hasBars = _hasBarsCache[symbol];
        }

        return hasBars;
    }

    /// <summary>
    /// The symbols of <paramref name="symbols"/> for which every rule holds, in ordinal ascending order. Symbols are evaluated in input
    /// order and cancellation is checked before each one. An empty rule list matches every symbol but still builds each row, so a caller
    /// that wants to avoid the reads for "no rules" short-circuits before calling, as <see cref="TickerGroupResolver"/> does.
    /// </summary>
    public async Task<IReadOnlyList<string>> FilterAsync(IReadOnlyList<string> symbols, IReadOnlyList<FilterRule> rules, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(rules);

        if (symbols.Count == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Array.Empty<string>();
        }

        var ruleList = new List<FilterRule>(rules.Count);
        for (int i = 0; i < rules.Count; i++)
        {
            ruleList.Add(rules[i]);
        }

        var filterSettings = new FilterSettings { Rules = ruleList };
        bool needsCandles = NeedsCandles(rules);

        MetadataSearchSnapshot? snapshot = null;
        bool useSnapshotProjection = false;
        if (rules.Count > 0 && CanEvaluateFromSnapshot(rules, MetadataLongTextMode.Full))
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = await GetSnapshotOnceAsync(cancellationToken).ConfigureAwait(false);
            useSnapshotProjection = snapshot.RecordsBySymbol.Count > 0 && CanEvaluateFromSnapshot(rules, snapshot);
        }

        var matched = new List<string>();

        for (int i = 0; i < symbols.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string symbol = symbols[i];

            TickerRow row;
            if (useSnapshotProjection
                && snapshot is not null
                && TryGetSnapshotRecord(snapshot, symbol, out TickerSearchRecord? record))
            {
                row = await GetProjectedRowAsync(symbol, record!, needsCandles, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                row = await GetRowAsync(symbol, needsCandles, cancellationToken).ConfigureAwait(false);
            }

            if (FilterRuleEvaluator.Evaluate(row, filterSettings))
            {
                matched.Add(symbol);
            }
        }

        matched.Sort(StringComparer.Ordinal);
        return matched;
    }

    internal static bool CanEvaluateFromSnapshot(IReadOnlyList<FilterRule> rules, MetadataSearchSnapshot snapshot)
        => CanEvaluateFromSnapshot(rules, snapshot.Diagnostics.LongTextMode);

    internal static bool CanEvaluateFromSnapshot(IReadOnlyList<FilterRule> rules, MetadataLongTextMode longTextMode)
    {
        if (rules.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < rules.Count; i++)
        {
            FilterRule rule = rules[i];
            if (!IsFieldSupportedBySnapshot(rule.Field, longTextMode))
            {
                return false;
            }

            if (rule.IsCompareToField && !IsFieldSupportedBySnapshot(rule.Value, longTextMode))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsFieldSupportedBySnapshot(string? fieldName, MetadataLongTextMode longTextMode)
    {
        if (string.IsNullOrWhiteSpace(fieldName))
        {
            return false;
        }

        string normalized = NormalizeFieldName(fieldName);
        if (SnapshotLightFields.Contains(normalized) || SnapshotPureCandleFields.Contains(normalized))
        {
            return true;
        }

        if (longTextMode == MetadataLongTextMode.Full && SnapshotLongTextFields.Contains(normalized))
        {
            return true;
        }

        return false;
    }

    private static string NormalizeFieldName(string s)
    {
        return s.Replace(" ", "")
            .Replace("-", "")
            .Replace("_", "")
            .Replace("/", "")
            .Replace("%", "")
            .Replace("(TTM)", "")
            .Replace("Ratio", "")
            .ToLowerInvariant();
    }

    private static bool TryGetSnapshotRecord(
        MetadataSearchSnapshot snapshot,
        string symbol,
        out TickerSearchRecord? record)
    {
        string canonical = TickerSymbol.Canonicalize(symbol);
        if (snapshot.UnreadableSymbols.Contains(canonical))
        {
            record = null;
            return false;
        }

        return snapshot.RecordsBySymbol.TryGetValue(canonical, out record);
    }

    private async Task<MetadataSearchSnapshot> GetSnapshotOnceAsync(CancellationToken cancellationToken)
    {
        if (!_snapshotLoaded)
        {
            _snapshot = await _gateway.GetMetadataSearchSnapshotAsync(cancellationToken).ConfigureAwait(false);
            _snapshotLoaded = true;
        }

        return _snapshot ?? MetadataSearchSnapshot.Empty;
    }

    private async Task<TickerRow> GetProjectedRowAsync(
        string symbol,
        TickerSearchRecord record,
        bool needsCandles,
        CancellationToken cancellationToken)
    {
        if (_rowWithCandlesCache.TryGetValue(symbol, out var fullRow))
        {
            return fullRow;
        }

        if (!needsCandles && _rowWithoutCandlesCache.TryGetValue(symbol, out var fullMetaRow))
        {
            return fullMetaRow;
        }

        if (_projectedRowWithCandlesCache.TryGetValue(symbol, out var projectedFullRow))
        {
            return projectedFullRow;
        }

        if (!needsCandles)
        {
            if (!_projectedRowWithoutCandlesCache.TryGetValue(symbol, out var projectedMetaRow))
            {
                projectedMetaRow = BuildProjectedRow(symbol, record, Array.Empty<CandleData>());
                _projectedRowWithoutCandlesCache[symbol] = projectedMetaRow;
            }

            return projectedMetaRow;
        }

        IReadOnlyList<CandleData> candles = await LoadCandlesForRowAsync(symbol, cancellationToken).ConfigureAwait(false);
        if (candles.Count == 0)
        {
            // Without stored bars, TickerRowCalculator.Compute falls back to metadata.CurrentPrice / LastClose.
            // Hydrate from full metadata once while reusing the empty candle list to avoid double bar reads.
            TickerMetadata metadata = await GetMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
            TickerRow fallbackRow = TickerRowCalculator.Compute(symbol, metadata, candles);
            _rowWithCandlesCache[symbol] = fallbackRow;
            _hasBarsCache[symbol] = false;
            return fallbackRow;
        }

        projectedFullRow = BuildProjectedRow(symbol, record, candles);
        _projectedRowWithCandlesCache[symbol] = projectedFullRow;
        _hasBarsCache[symbol] = true;
        return projectedFullRow;
    }

    private static TickerRow BuildProjectedRow(
        string symbol,
        TickerSearchRecord record,
        IReadOnlyList<CandleData> candles)
    {
        var projectedMetadata = new TickerMetadata
        {
            ShortName = record.ShortName ?? string.Empty,
            Region = record.Region,
            Sector = record.Sector ?? string.Empty,
            Industry = record.Industry ?? string.Empty,
            Tag = record.Tag,
            MetadataLastUpdated = record.MetadataLastUpdatedUtc,
            LongBusinessSummary = record.LongBusinessSummary,
            Reminder = record.Reminder,
            Notes = record.NotesCache,
        };

        return TickerRowCalculator.Compute(symbol, projectedMetadata, candles);
    }

    private async Task<IReadOnlyList<CandleData>> LoadCandlesForRowAsync(string symbol, CancellationToken cancellationToken)
    {
        try
        {
            return await _gateway.GetCandlesAsync(symbol, TimeFrame.D1, RowCandleCount, cancellationToken).ConfigureAwait(false);
        }
        catch (DataUnavailableException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            return Array.Empty<CandleData>();
        }
    }

    private async Task<TickerMetadata> GetMetadataAsync(string symbol, CancellationToken cancellationToken)
    {
        if (!_metadataCache.TryGetValue(symbol, out var meta))
        {
            meta = await _gateway.GetStoredTickerMetadataAsync(symbol, cancellationToken).ConfigureAwait(false) ?? TickerMetadata.Unknown;
            _metadataCache[symbol] = meta;
        }
        return meta;
    }
}

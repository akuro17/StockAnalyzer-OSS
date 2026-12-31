using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services;

public sealed record UserStrategyItem
{
    public decimal? Long { get; init; }
    public decimal? ExitLong { get; init; }
    public decimal? StopLossLong { get; init; }
    public decimal? Short { get; init; }
    public decimal? ExitShort { get; init; }
    public decimal? StopLossShort { get; init; }

    // Signal Flags
    public bool? IsLong { get; init; }
    public bool? IsTPLong { get; init; }
    public bool? IsSLLong { get; init; }
    public bool? IsShort { get; init; }
    public bool? IsTPShort { get; init; }
    public bool? IsSLShort { get; init; }

    // Legacy support for older JSON persistence
    public decimal? EntryPrice { get; init; }
    public decimal? TargetPrice { get; init; }
    public decimal? StopLoss { get; init; }

    public string? Notes { get; init; }
    public string? Reminder { get; init; }

    public decimal? EffectiveLong => Long ?? EntryPrice;
    public decimal? EffectiveExitLong => ExitLong ?? TargetPrice;
    public decimal? EffectiveStopLossLong => StopLossLong ?? StopLoss;
}

/// <summary>
/// Manages user strategy metadata (Long, ExitLong, StopLossLong, Short, ExitShort, StopLossShort, Notes, Signal Flags)
/// persisting directly to Data/Metadata/{ticker}.meta.parquet.
/// </summary>
public class UserStrategyMetadataRepository
{
    private static readonly Lazy<UserStrategyMetadataRepository> _instance = new(() => new UserStrategyMetadataRepository());
    public static UserStrategyMetadataRepository Instance => _instance.Value;

    /// <summary>
    /// The app's real <see cref="ParquetMarketDataProvider"/>, explicitly wired once at composition-root
    /// startup (see App.axaml.cs) - the same "static field set from Services.GetRequiredService" pattern
    /// already used for <see cref="StockAnalyzer.Core.Services.IDispatcherService"/> elsewhere. Replaces
    /// the previous <c>AppDomain.CurrentDomain.SetData/GetData("MarketDataProvider")</c> self-registration,
    /// which let ANY <see cref="ParquetMarketDataProvider"/> constructed anywhere (including in unrelated
    /// unit tests) silently become reachable here, since that registration happened as a side effect of
    /// construction rather than an explicit app-startup wiring step.
    /// </summary>
    public static ParquetMarketDataProvider? MarketDataProvider { get; set; }

    private const string MetadataFolder = "Data/Metadata";

    /// <summary>
    /// Folder of the per-ticker signal-bundle files (<c>{ticker}.signals.json</c>). <see langword="null"/> (the app) means the
    /// Data/Metadata folder. A test assembly sets it once to a temporary folder, like <see cref="MarketDataProvider"/> is set once
    /// at startup: without it a test that saves signal bundles writes into the user's real Data/Metadata, replacing the real
    /// <c>MSFT.signals.json</c> when the test uses MSFT as its ticker.
    /// </summary>
    public static string? SignalBundlesDirectory { get; set; }

    private static string ResolveSignalBundlesDirectory()
        => SignalBundlesDirectory ?? Common.PathDiscovery.ResolveDataPath(null, MetadataFolder);

    private static readonly JsonSerializerOptions SignalBundlesJsonOptions = new() { WriteIndented = true };

    private readonly ConcurrentDictionary<string, UserStrategyItem> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Tickers whose strategy this session has saved. Their cache entry is the newest truth: a disk read that began before the save
    /// (the background persist itself reads the file first) would otherwise register the older stored values over it.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _savedTickers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised after <see cref="SaveStrategy(string, decimal?, decimal?, decimal?, decimal?, decimal?, decimal?, string?, bool?, bool?, bool?, bool?, bool?, bool?, string?)"/>
    /// updates the in-memory cache for a ticker, so UI already displaying that ticker (e.g. the
    /// Tickers grid's Notes column) can refresh without waiting for a restart. May fire on a
    /// background thread - subscribers must marshal to the UI thread themselves.</summary>
    public event Action<string>? StrategyChanged;

    private static string CanonicalKey(string ticker) => Models.TickerSymbol.Canonicalize(ticker);
    private static string StrategyChangedKey(string ticker) => ticker.Trim().Replace('.', '-');

    /// <summary>
    /// True when <paramref name="changedTicker"/>, the argument of <see cref="StrategyChanged"/>, stands for <paramref name="symbol"/>: case and '.' versus '-'
    /// do not matter. A subscriber that keys its rows by their own spelling matches them with this.
    /// </summary>
    public static bool IsChangedTicker(string symbol, string changedTicker)
        => string.Equals(StrategyChangedKey(symbol), changedTicker, StringComparison.OrdinalIgnoreCase);

    private static bool TryNormalizePlainStrategyKey(string? ticker, out string canonicalKey, out string fileStem)
    {
        canonicalKey = string.Empty;
        fileStem = string.Empty;
        if (string.IsNullOrWhiteSpace(ticker)) return false;

        string trimmed = ticker.Trim();
        if (!AttestedFileNames.IsPlain(trimmed)) return false;

        string stem = StrategyChangedKey(trimmed);
        if (!AttestedFileNames.IsPlain(stem)) return false;

        string canonical = CanonicalKey(trimmed);
        if (!AttestedFileNames.IsPlain(canonical)) return false;

        canonicalKey = canonical;
        fileStem = stem;
        return true;
    }

    /// <summary>
    /// True when strategy data (the Notes cache included) can be stored for <paramref name="ticker"/>. False means every strategy
    /// call for it returns without doing anything (reserved characters, a trailing dot, a Windows device name).
    /// </summary>
    public static bool CanStoreNotes(string? ticker) => TryNormalizePlainStrategyKey(ticker, out _, out _);

    private static string? ResolveSignalBundlesFilePath(string dir, string canonicalKey, string fileStem)
    {
        string primary = Path.Combine(dir, $"{fileStem}.signals.json");
        if (File.Exists(primary)) return primary;

        if (!string.Equals(canonicalKey, fileStem, StringComparison.Ordinal))
        {
            string canonicalPath = Path.Combine(dir, $"{canonicalKey}.signals.json");
            if (File.Exists(canonicalPath)) return canonicalPath;
        }

        if (canonicalKey.Contains('-'))
        {
            string dotStem = fileStem.Contains('-') ? fileStem.Replace('-', '.') : canonicalKey.Replace('-', '.');
            string dotPath = Path.Combine(dir, $"{dotStem}.signals.json");
            if (File.Exists(dotPath)) return dotPath;

            if (!string.Equals(canonicalKey, fileStem, StringComparison.Ordinal))
            {
                string canonicalDotPath = Path.Combine(dir, $"{canonicalKey.Replace('-', '.')}.signals.json");
                if (File.Exists(canonicalDotPath)) return canonicalDotPath;
            }
        }

        return null;
    }

    public UserStrategyItem? GetCachedStrategy(string ticker)
    {
        if (!TryNormalizePlainStrategyKey(ticker, out var key, out _)) return null;
        return _cache.TryGetValue(key, out var item) ? item : null;
    }

    public UserStrategyItem? GetStrategy(string ticker)
    {
        if (!TryNormalizePlainStrategyKey(ticker, out var key, out _)) return null;
        var cached = _cache.TryGetValue(key, out var cachedItem) ? cachedItem : null;
        if (cached != null) return cached;

        try
        {
            var provider = MarketDataProvider;
            if (provider != null)
            {
                var metaTask = provider.GetMetadataAsync(key);
                if (metaTask.IsCompleted)
                {
                    if (TryCreateItemFromMetadata(metaTask.Result, out var item))
                    {
                        return _cache.GetOrAdd(key, item); // a save that won the race stays
                    }
                }
                else
                {
                    // Asynchronously fetch in background to avoid blocking the calling UI thread
                    _ = Task.Run(async () => await provider.GetMetadataAsync(key));
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load strategy from Parquet for {key}: {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// Like <see cref="GetStrategy"/>, but waits for the persisted metadata to finish loading when the ticker is
    /// not in the in-memory cache yet, so a null result means "this ticker has no stored strategy data" rather than
    /// "not loaded yet". A caller that read-modifies-writes the strategy (<see cref="SaveStrategy(string, decimal?, decimal?, decimal?, decimal?, decimal?, decimal?, string?, bool?, bool?, bool?, bool?, bool?, bool?, string?)"/>
    /// replaces every field it is given) must use this instead of <see cref="GetStrategy"/>: on an unloaded ticker
    /// <see cref="GetStrategy"/> returns null immediately, and writing that back would erase the stored values.
    /// Without a <see cref="MarketDataProvider"/> it behaves exactly like <see cref="GetStrategy"/>.
    /// </summary>
    /// <exception cref="StrategyLoadFailedException">The stored data exists but could not be read, so "no data" would be
    /// a false answer; the caller must not write.</exception>
    public async Task<UserStrategyItem?> GetStrategyAsync(string ticker, CancellationToken ct = default)
    {
        if (!TryNormalizePlainStrategyKey(ticker, out var key, out _)) return null;

        var cached = _cache.TryGetValue(key, out var cachedItem) ? cachedItem : null;
        if (cached != null) return cached;

        var provider = MarketDataProvider;
        if (provider == null) return GetStrategy(key);

        ct.ThrowIfCancellationRequested();
        var load = await provider.TryLoadStoredMetadataAsync(key).ConfigureAwait(false);
        if (load.ReadFailed) throw new StrategyLoadFailedException(ticker);

        // The load registers what it found with UserStrategyMetadataRepository.Instance; this instance may be another one.
        cached = GetCachedStrategy(key);
        if (cached != null) return cached;
        if (!TryCreateItemFromMetadata(load.Meta, out var item)) return null;

        return _cache.GetOrAdd(key, item);
    }

    /// <summary>
    /// The strategy item a persisted metadata row stands for, or false when the row holds no strategy data at all
    /// (every strategy field null). The single field mapping shared by <see cref="GetStrategy"/> and
    /// <see cref="GetStrategyAsync"/>.
    /// </summary>
    private static bool TryCreateItemFromMetadata(StockAnalyzer.Core.Models.Portfolio.TickerMetadata meta, out UserStrategyItem item)
    {
        if (meta.Long != null || meta.ExitLong != null || meta.StopLossLong != null ||
            meta.Short != null || meta.ExitShort != null || meta.StopLossShort != null || meta.Notes != null || meta.Reminder != null ||
            meta.IsLong != null || meta.IsTPLong != null || meta.IsSLLong != null ||
            meta.IsShort != null || meta.IsTPShort != null || meta.IsSLShort != null)
        {
            item = new UserStrategyItem
            {
                Long = meta.Long,
                ExitLong = meta.ExitLong,
                StopLossLong = meta.StopLossLong,
                Short = meta.Short,
                ExitShort = meta.ExitShort,
                StopLossShort = meta.StopLossShort,
                IsLong = meta.IsLong,
                IsTPLong = meta.IsTPLong,
                IsSLLong = meta.IsSLLong,
                IsShort = meta.IsShort,
                IsTPShort = meta.IsTPShort,
                IsSLShort = meta.IsSLShort,
                EntryPrice = meta.Long ?? meta.EntryPrice,
                TargetPrice = meta.ExitLong ?? meta.TargetPrice,
                StopLoss = meta.StopLossLong ?? meta.StopLoss,
                Notes = meta.Notes,
                Reminder = meta.Reminder
            };
            return true;
        }

        item = null!;
        return false;
    }

    /// <summary>
    /// Sets only <see cref="UserStrategyItem.Notes"/> of the ticker's strategy and leaves every other field as it is:
    /// the stored strategy is loaded first (<see cref="GetStrategyAsync"/>), the in-memory update is one atomic
    /// AddOrUpdate on the cache (a concurrent edit of another field is merged, never overwritten) and the persisted
    /// write goes through the same ordered, latest-wins queue as <c>SaveStrategy</c>. Raises <see cref="StrategyChanged"/>.
    /// </summary>
    /// <exception cref="StrategyLoadFailedException">The stored strategy could not be read; nothing is changed.</exception>
    public async Task SetNotesAsync(string ticker, string? notes, CancellationToken ct = default)
    {
        if (!TryNormalizePlainStrategyKey(ticker, out var key, out var fileStem)) return;

        await GetStrategyAsync(key, ct).ConfigureAwait(false);

        _savedTickers[key] = 0;
        var updated = _cache.AddOrUpdate(
            key,
            _ => new UserStrategyItem { Notes = notes },
            (_, current) => current with { Notes = notes });
        // Persist before notifying: a subscriber that throws must not leave the in-memory value ahead of the disk.
        SchedulePersist(key, updated, notesOnly: true);
        StrategyChanged?.Invoke(fileStem);
    }

    /// <summary>Latest-wins persistence slot of one ticker (see <see cref="SchedulePersist"/>).</summary>
    private sealed class PersistSlot
    {
        public UserStrategyItem? Pending;
        public bool NotesOnly;
        public bool Running;
    }

    private readonly ConcurrentDictionary<string, PersistSlot> _persistSlots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Persists <paramref name="item"/> in the background, one write at a time per ticker and in call order: while a
    /// write runs, newer items replace the pending one, so the file always ends with the newest item. Independent
    /// fire-and-forget writes used to race for the DuckDB lock, so an older item could land after a newer one.
    /// </summary>
    private void SchedulePersist(string ticker, UserStrategyItem item, bool notesOnly = false)
    {
        var slot = _persistSlots.GetOrAdd(ticker, _ => new PersistSlot());
        bool startDrain;
        lock (slot)
        {
            // A Notes write that coalesces with a waiting strategy edit must carry both intents.
            slot.NotesOnly = notesOnly && (slot.Pending is null || slot.NotesOnly);
            slot.Pending = item;
            startDrain = !slot.Running;
            slot.Running = true;
        }

        if (startDrain)
        {
            _ = Task.Run(() => DrainPersistAsync(ticker, slot));
        }
    }

    private async Task DrainPersistAsync(string ticker, PersistSlot slot)
    {
        while (true)
        {
            UserStrategyItem? item;
            bool notesOnly;
            lock (slot)
            {
                item = slot.Pending;
                notesOnly = slot.NotesOnly;
                slot.Pending = null;
                if (item is null)
                {
                    slot.Running = false;
                    return;
                }
            }

            try
            {
                var provider = MarketDataProvider;
                if (provider != null && notesOnly)
                {
                    await provider.SaveNotesOnlyAsync(ticker, item.Notes);
                }
                else if (provider != null)
                {
                    await provider.SaveStrategyMetadataAsync(ticker, item.Long, item.ExitLong, item.StopLossLong, item.Short, item.ExitShort, item.StopLossShort, item.Notes,
                        item.IsLong, item.IsTPLong, item.IsSLLong, item.IsShort, item.IsTPShort, item.IsSLShort, item.Reminder);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to persist strategy to Parquet for {ticker}: {ex.Message}");
            }
        }
    }

    public void SaveStrategy(string ticker, decimal? longVal, decimal? exitLong, decimal? stopLossLong, decimal? shortVal, decimal? exitShort, decimal? stopLossShort, string? notes,
        bool? isLong = null, bool? isTPLong = null, bool? isSLLong = null, bool? isShort = null, bool? isTPShort = null, bool? isSLShort = null, string? reminder = null)
    {
        if (!TryNormalizePlainStrategyKey(ticker, out var key, out var fileStem)) return;

        var item = new UserStrategyItem
        {
            Long = longVal,
            ExitLong = exitLong,
            StopLossLong = stopLossLong,
            Short = shortVal,
            ExitShort = exitShort,
            StopLossShort = stopLossShort,
            IsLong = isLong,
            IsTPLong = isTPLong,
            IsSLLong = isSLLong,
            IsShort = isShort,
            IsTPShort = isTPShort,
            IsSLShort = isSLShort,
            EntryPrice = longVal,
            TargetPrice = exitLong,
            StopLoss = stopLossLong,
            Notes = notes,
            Reminder = reminder
        };
        _savedTickers[key] = 0;
        _cache[key] = item;
        StrategyChanged?.Invoke(fileStem);

        // Persist into Data/Metadata/{ticker}.meta.parquet (ordered per ticker, latest item wins)
        SchedulePersist(key, item);
    }

    public void SaveStrategy(string ticker, decimal? entryPrice, decimal? targetPrice, decimal? stopLoss, string? notes)
    {
        SaveStrategy(ticker, entryPrice, targetPrice, stopLoss, null, null, null, notes);
    }

    public void RegisterLoadedStrategy(string ticker, decimal? longVal, decimal? exitLong, decimal? stopLossLong, decimal? shortVal, decimal? exitShort, decimal? stopLossShort, string? notes,
        bool? isLong = null, bool? isTPLong = null, bool? isSLLong = null, bool? isShort = null, bool? isTPShort = null, bool? isSLShort = null, string? reminder = null)
    {
        if (!TryNormalizePlainStrategyKey(ticker, out var key, out _)) return;
        if (_savedTickers.ContainsKey(key)) return; // saved in this session: the cache is newer than anything a load read from the file
        _cache.AddOrUpdate(key,
            _ => new UserStrategyItem
            {
                Long = longVal,
                ExitLong = exitLong,
                StopLossLong = stopLossLong,
                Short = shortVal,
                ExitShort = exitShort,
                StopLossShort = stopLossShort,
                IsLong = isLong,
                IsTPLong = isTPLong,
                IsSLLong = isSLLong,
                IsShort = isShort,
                IsTPShort = isTPShort,
                IsSLShort = isSLShort,
                EntryPrice = longVal,
                TargetPrice = exitLong,
                StopLoss = stopLossLong,
                Notes = notes,
                Reminder = reminder
            },
            (_, existing) => new UserStrategyItem
            {
                Long = longVal ?? existing.Long ?? existing.EntryPrice,
                ExitLong = exitLong ?? existing.ExitLong ?? existing.TargetPrice,
                StopLossLong = stopLossLong ?? existing.StopLossLong ?? existing.StopLoss,
                Short = shortVal ?? existing.Short,
                ExitShort = exitShort ?? existing.ExitShort,
                StopLossShort = stopLossShort ?? existing.StopLossShort,
                IsLong = isLong ?? existing.IsLong,
                IsTPLong = isTPLong ?? existing.IsTPLong,
                IsSLLong = isSLLong ?? existing.IsSLLong,
                IsShort = isShort ?? existing.IsShort,
                IsTPShort = isTPShort ?? existing.IsTPShort,
                IsSLShort = isSLShort ?? existing.IsSLShort,
                EntryPrice = longVal ?? existing.EntryPrice ?? existing.Long,
                TargetPrice = exitLong ?? existing.TargetPrice ?? existing.ExitLong,
                StopLoss = stopLossLong ?? existing.StopLoss ?? existing.StopLossLong,
                Notes = notes ?? existing.Notes,
                Reminder = reminder ?? existing.Reminder
            });
    }

    public void RegisterLoadedStrategy(string ticker, decimal? entryPrice, decimal? targetPrice, decimal? stopLoss, string? notes)
    {
        RegisterLoadedStrategy(ticker, entryPrice, targetPrice, stopLoss, null, null, null, notes);
    }

    private readonly ConcurrentDictionary<string, List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition>> _signalBundlesCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One edit of a ticker's bundles: the list the cache holds, its revision and (new awaited path only) the bytes snapshotted when it was made.</summary>
    private sealed record SignalBundlesVersion(long Revision, List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition> List, byte[]? Payload);

    private readonly ConcurrentDictionary<string, SignalBundlesVersion> _signalBundleVersions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Newest revision per ticker whose bytes were published to disk. A cache update or a scheduled write never sets it.</summary>
    private readonly ConcurrentDictionary<string, long> _signalBundlesCommitted = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _signalBundleVersionLock = new();
    private long _signalBundleRevision;

    /// <summary>Sink of the redacted diagnostics of the awaited save, wired once at startup like <see cref="MarketDataProvider"/>; null (tests) logs nothing.</summary>
    public static ILogger? Logger { get; set; }

    private static readonly Action<ILogger, string, string, int, Exception?> LogSignalBundlesSaveFailed = LoggerMessage.Define<string, string, int>(
        LogLevel.Warning,
        new EventId(4101, "SignalBundlesSaveFailed"),
        "Signal bundles save failed. Stage={Stage} Reason={Reason} Attempts={Attempts}");

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Publishes a new edit (cache + version) atomically and returns its revision.</summary>
    private SignalBundlesVersion RegisterSignalBundles(string key, List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition> list, byte[]? payload)
    {
        lock (_signalBundleVersionLock)
        {
            var version = new SignalBundlesVersion(++_signalBundleRevision, list, payload);
            _signalBundlesCache[key] = list;
            _signalBundleVersions[key] = version;
            return version;
        }
    }

    private void MarkSignalBundlesCommitted(string key, long revision)
        => _signalBundlesCommitted.AddOrUpdate(key, revision, (_, current) => Math.Max(current, revision));

    public List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition> GetSignalBundles(string ticker)
    {
        if (!TryNormalizePlainStrategyKey(ticker, out var key, out var fileStem))
            return new List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition>();
        if (_signalBundlesCache.TryGetValue(key, out var cached)) return cached;

        try
        {
            string dir = ResolveSignalBundlesDirectory();
            string? path = ResolveSignalBundlesFilePath(dir, key, fileStem);
            if (path == null && SignalBundlesDirectory is null)
            {
                string fallbackDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "Metadata");
                path = ResolveSignalBundlesFilePath(fallbackDir, key, fileStem);
            }
            if (path != null && File.Exists(path))
            {
                string json = AtomicJsonFile.ReadAllText(path);
                var list = JsonSerializer.Deserialize<List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition>>(json);
                if (list != null)
                {
                    foreach (var bundle in list)
                    {
                        if (bundle.Conditions != null)
                        {
                            foreach (var cond in bundle.Conditions)
                            {
                                if (cond.LeftHand != null) NormalizeParameters(cond.LeftHand.Parameters);
                                if (cond.RightHand != null) NormalizeParameters(cond.RightHand.Parameters);
                            }
                        }
                    }
                    // Add-if-absent: a save that filled the cache while the file was being read keeps its newer list.
                    return _signalBundlesCache.GetOrAdd(key, list);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load signal bundles for {key}: {ex.Message}");
        }

        return new List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition>();
    }

    private static void NormalizeParameters(Dictionary<string, object>? parameters)
    {
        if (parameters == null) return;
        var keys = parameters.Keys.ToList();
        foreach (var key in keys)
        {
            if (parameters[key] is JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.Number)
                {
                    if (element.TryGetInt32(out int intVal))
                        parameters[key] = intVal;
                    else if (element.TryGetInt64(out long longVal))
                        parameters[key] = longVal;
                    else if (element.TryGetDouble(out double dblVal))
                        parameters[key] = dblVal;
                    else if (element.TryGetDecimal(out decimal decVal))
                        parameters[key] = decVal;
                }
                else if (element.ValueKind == JsonValueKind.String)
                {
                    parameters[key] = element.GetString() ?? string.Empty;
                }
                else if (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False)
                {
                    parameters[key] = element.GetBoolean();
                }
            }
        }
    }

    public void SaveSignalBundles(string ticker, IEnumerable<StockAnalyzer.Core.Models.Screener.BundledSignalCondition> bundles)
    {
        if (!TryNormalizePlainStrategyKey(ticker, out var key, out var fileStem)) return;
        var list = bundles?.ToList() ?? new List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition>();
        RegisterSignalBundles(key, list, payload: null);

        // The target is fixed on the caller's thread so a later change of SignalBundlesDirectory cannot redirect a queued save.
        string path = Path.Combine(ResolveSignalBundlesDirectory(), $"{fileStem}.signals.json");
        Task.Run(() =>
        {
            try
            {
                // Saves of one file run one at a time (they share one temporary file) and each writes the newest bundles of the
                // ticker, so quick repeated saves can neither fail on the shared temporary file nor end with an older list.
                // The same per-path gate serializes the awaited SaveSignalBundlesAsync, so both entry points keep one order per file.
                using (SerializedPathGate.AcquireAsync(path).AsTask().GetAwaiter().GetResult())
                {
                    var newest = _signalBundleVersions.TryGetValue(key, out var current) ? current : null;
                    AtomicJsonFile.Save(path, newest?.List ?? list, SignalBundlesJsonOptions, preserveBackup: true);
                    if (newest != null) MarkSignalBundlesCommitted(key, newest.Revision);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save signal bundles for {key}: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Awaited counterpart of <see cref="SaveSignalBundles"/> for the editor: snapshots <paramref name="bundles"/> once (ordered), updates the
    /// cache like the legacy entry point, then returns only after the bytes were published to disk. The returned revision is the newest
    /// revision that is on disk (it can be newer than this call's own edit when a later edit was saved while this one waited); a caller
    /// clears its dirty state only when that is the revision of its own latest edit. Returns 0 (nothing to persist) for a ticker that cannot
    /// be stored, as the legacy entry point does. The legacy <see cref="SaveSignalBundles"/> is unchanged apart from sharing the per-file gate.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="bundles"/> or one of its elements is null (nothing is changed).</exception>
    /// <exception cref="SignalBundlesSaveException">The edit stays in the cache but is not on disk; no path or content in the message.</exception>
    /// <exception cref="OperationCanceledException">Cancelled before the commit; a commit that already happened is reported as published.</exception>
    public async Task<long> SaveSignalBundlesAsync(string ticker, IReadOnlyList<StockAnalyzer.Core.Models.Screener.BundledSignalCondition> bundles, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bundles);
        var list = new List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition>(bundles.Count);
        foreach (var bundle in bundles)
        {
            ArgumentNullException.ThrowIfNull(bundle, nameof(bundles));
            list.Add(bundle);
        }

        if (!TryNormalizePlainStrategyKey(ticker, out var key, out var fileStem)) return 0;
        ct.ThrowIfCancellationRequested();

        string path = Path.Combine(ResolveSignalBundlesDirectory(), $"{fileStem}.signals.json");
        var mine = RegisterSignalBundles(key, list, SerializeSignalBundles(list));

        using (await SerializedPathGate.AcquireAsync(path, ct).ConfigureAwait(false))
        {
            var newest = _signalBundleVersions.TryGetValue(key, out var current) ? current : mine;
            if (_signalBundlesCommitted.TryGetValue(key, out long committed) && committed >= newest.Revision) return newest.Revision;

            try
            {
                await StrictAtomicFile.WriteAllBytesAsync(path, newest.Payload ?? SerializeSignalBundles(newest.List), new StrictWriteOptions(), ct).ConfigureAwait(false);
            }
            catch (StrictWriteException ex)
            {
                var failure = SignalBundlesSaveException.Map(ex.Failure);
                if (Logger is { } logger) LogSignalBundlesSaveFailed(logger, "Commit", failure.ToString(), ex.Attempts, null);
                throw new SignalBundlesSaveException(failure, mine.Revision, ex.Attempts, ex);
            }

            MarkSignalBundlesCommitted(key, newest.Revision);
            return newest.Revision;
        }
    }

    /// <summary>Invariant, UTF-8 without BOM, LF line breaks: byte-identical under every culture.</summary>
    private static byte[] SerializeSignalBundles(List<StockAnalyzer.Core.Models.Screener.BundledSignalCondition> list)
        => Utf8NoBom.GetBytes(JsonSerializer.Serialize(list, SignalBundlesJsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal));
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Services.Drawing;

/// <summary>
/// File-backed IChartDrawingRepository. One JSON file per ticker+timeframe under
/// Data\Drawings\{ticker}.{timeframe}.json, mirroring the atomic-write pattern used by
/// StockAnalyzer.Core.Services.UserStrategyMetadataRepository (.tmp write + File.Replace/Move).
///
/// This repository is registered as a DI singleton and is shared by every ChartViewModel
/// instance (e.g. multiple open chart tabs). Two tabs can independently target the same
/// ticker+timeframe file at the same time, so all file access for a given path is serialized
/// via a per-path lock to prevent concurrent-write IOExceptions ("file is being used by another
/// process") that were observed to silently drop saves.
/// </summary>
public class ChartDrawingRepository : IChartDrawingRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters =
        {
            new ChartObjectJsonConverter(),
            new AvaloniaColorJsonConverter(),
            new JsonStringEnumConverter()
        }
    };

    private readonly ILogger<ChartDrawingRepository> _logger;
    private readonly ISymbolLookupSnapshotProvider? _snapshotProvider;
    private volatile SymbolLookupSnapshot? _lastSnapshot;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _fileLocks = new();

    public ChartDrawingRepository(
        ILogger<ChartDrawingRepository>? logger = null,
        ISymbolLookupSnapshotProvider? snapshotProvider = null)
    {
        _logger = logger ?? NullLogger<ChartDrawingRepository>.Instance;
        _snapshotProvider = snapshotProvider;
    }

    internal void SetLookupSnapshot(SymbolLookupSnapshot? snapshot)
    {
        if (snapshot is not null)
        {
            _lastSnapshot = snapshot;
        }
    }

    internal async Task RefreshLookupSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (_snapshotProvider is not null)
        {
            _lastSnapshot = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private SemaphoreSlim GetLock(string path) => _fileLocks.GetOrAdd(path, static _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// Per-file save bookkeeping. Revision is bumped under Gate when a save is accepted, and LastWrite chains
    /// the background writes so they reach disk in acceptance order and a Load can wait for them.
    /// </summary>
    private sealed class PathState
    {
        public readonly object Gate = new();
        public long Revision;
        public Task LastWrite = Task.CompletedTask;
    }

    /// <summary>Suffix of the sibling file that preserves a save payload rejected because its base revision was stale.</summary>
    public const string ConflictFileSuffix = ".conflict";

    private readonly ConcurrentDictionary<string, PathState> _pathStates = new();
    private readonly ConcurrentDictionary<(string Ticker, TimeframeType Timeframe), string> _resolvedPaths = new();

    private PathState GetState(string path) => _pathStates.GetOrAdd(path, static _ => new PathState());

    public long GetRevision(string ticker, TimeframeType timeframe)
    {
        if (!TryResolvePath(ticker, timeframe, out var path)) return 0;
        var state = GetState(path);
        lock (state.Gate) return state.Revision;
    }

    public ChartDrawingPayload? LoadPayload(string ticker, TimeframeType timeframe, out long revision)
    {
        revision = 0;
        if (!TryResolvePath(ticker, timeframe, out var path)) return null;

        var state = GetState(path);
        Task pendingWrites;
        lock (state.Gate)
        {
            revision = state.Revision;
            pendingWrites = state.LastWrite;
        }

        // Accepted saves are written by background tasks; wait for them so the read reflects revision.
        // Write failures are logged inside the write and never fault this task. The chain is built with
        // TaskScheduler.Default and plain synchronous actions (QueueWrite), so it captures no SynchronizationContext
        // and blocking a UI thread here cannot deadlock.
        pendingWrites.GetAwaiter().GetResult();
        var guard=GroupAdoptionFileTransaction.FromUserPath(path);
        return guard.Guard(()=>
        {
            guard.EnsureOrdinary(true);
            var payload=ReadPayloadCore(ticker,timeframe);
            if(payload is not null) payload.SourceImage=GroupAdoptionFileTransaction.Observe(path);
            return payload;
        });
    }

    public ChartDrawingPayload? LoadPayload(string ticker, TimeframeType timeframe) =>
        LoadPayload(ticker, timeframe, out _);

    private ChartDrawingPayload? ReadPayloadCore(string ticker, TimeframeType timeframe)
    {
        if (!TryResolvePath(ticker, timeframe, out var path)) return null;

        var fileLock = GetLock(path);
        fileLock.Wait();
        try
        {
            if (!File.Exists(path)) return null;

            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                // 1. V2 DrawingDocumentState schema check
                if (root.TryGetProperty("version", out var verEl) && verEl.GetInt32() == DrawingDocumentState.CurrentSchemaVersion)
                {
                    var docState = DrawingDocumentCodec.DeserializeFromJson(json);
                    var mat = DrawingDocumentCodec.Materialize(docState);
                    mat.DetachObjects();

                    // The payload addresses link members by position because runtime ids are regenerated on every load.
                    var linkGroups = new Dictionary<ChartDrawingContextType, List<DrawingLinkGroupIndexRecord>>();
                    foreach (var (context, records) in mat.LinkGroups)
                    {
                        if (!mat.Objects.TryGetValue(context, out var contextObjects)) continue;
                        var indexRecords = ObjectLinkGroupRegistry.ToIndexRecords(records, mat.PersistentToRuntimeIds, contextObjects);
                        if (indexRecords.Count > 0) linkGroups[context] = new List<DrawingLinkGroupIndexRecord>(indexRecords);
                    }

                    return new ChartDrawingPayload
                    {
                        SchemaVersion = DrawingDocumentState.CurrentSchemaVersion,
                        Objects = new Dictionary<ChartDrawingContextType, List<IChartObject>>(mat.Objects),
                        Layers = new Dictionary<ChartDrawingContextType, List<DrawingLayerRecord>>(mat.Layers),
                        LinkGroups = linkGroups
                    };
                }

                // 2. ChartDrawingPayload container format check
                if (root.TryGetProperty("objects", out _) || root.TryGetProperty("Objects", out _))
                {
                    var payload = JsonSerializer.Deserialize<ChartDrawingPayload>(json, SerializerOptions);
                    return payload;
                }

                // 3. Legacy Dictionary<ChartDrawingContextType, List<IChartObject>> format
                var dict = JsonSerializer.Deserialize<Dictionary<ChartDrawingContextType, List<IChartObject>>>(json, SerializerOptions);
                if (dict != null)
                {
                    return new ChartDrawingPayload
                    {
                        SchemaVersion = 0,
                        Objects = dict,
                        Layers = new()
                    };
                }

                return null;
            }
            catch (JsonException)
            {
                // Fallback attempt as legacy dictionary
                var dict = JsonSerializer.Deserialize<Dictionary<ChartDrawingContextType, List<IChartObject>>>(json, SerializerOptions);
                return dict != null ? new ChartDrawingPayload { SchemaVersion = 0, Objects = dict, Layers = new() } : null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Chart drawings file corrupted or unreadable for {Ticker}/{Timeframe}, falling back to empty", ticker, timeframe);

            // Preserve the corrupted file for diagnosis (mirrors ChartSettingsManager's
            // corruption-recovery pattern) instead of silently discarding it on next save.
            try
            {
                var backupPath = StockAnalyzer.Core.Common.CorruptedFile.PathFor(path);
                File.Copy(path, backupPath, overwrite: true);
            }
            catch { /* best-effort; a failed backup must not prevent falling back to empty */ }

            return null;
        }
        finally
        {
            fileLock.Release();
        }
    }

    public Dictionary<ChartDrawingContextType, List<IChartObject>>? Load(string ticker, TimeframeType timeframe)
    {
        var payload = LoadPayload(ticker, timeframe);
        return payload?.Objects;
    }

    public void Save(string ticker, TimeframeType timeframe, Dictionary<ChartDrawingContextType, List<IChartObject>> data)
    {
        SavePayload(ticker, timeframe, new ChartDrawingPayload { Objects = data });
    }

    public Task SaveAsync(string ticker, TimeframeType timeframe, Dictionary<ChartDrawingContextType, List<IChartObject>> data)
    {
        return SavePayloadAsync(ticker, timeframe, new ChartDrawingPayload { Objects = data });
    }

    public void SavePayload(string ticker, TimeframeType timeframe, ChartDrawingPayload payload)
    {
        _ = SavePayloadAsync(ticker, timeframe, payload);
    }

    public Task SavePayloadAsync(string ticker, TimeframeType timeframe, ChartDrawingPayload payload)
    {
        if (!TryResolvePath(ticker, timeframe, out var path)) return Task.CompletedTask;

        var state = GetState(path);
        lock (state.Gate)
        {
            state.Revision++;
            var write=QueueWrite(state.LastWrite,()=>WritePayload(path,ticker,timeframe,payload));
            state.LastWrite=write.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return write;
        }
    }

    public DrawingSaveOutcome SavePayloadIfCurrent(string ticker, TimeframeType timeframe, ChartDrawingPayload payload, long expectedRevision)
    {
        if (!TryResolvePath(ticker, timeframe, out var path))
            return new DrawingSaveOutcome(false, expectedRevision, Task.CompletedTask);

        var state = GetState(path);
        lock (state.Gate)
        {
            if (state.Revision != expectedRevision)
            {
                _logger.LogWarning(
                    "Rejected stale chart drawings save for {Ticker}/{Timeframe}: expected revision {Expected}, current {Current}. Preserving rejected payload as {ConflictSuffix}.",
                    ticker, timeframe, expectedRevision, state.Revision, ConflictFileSuffix);
                var backup = QueueWrite(state.LastWrite, () => WritePayload(path + ConflictFileSuffix, ticker, timeframe, payload, skipEmptyGuard: true));
                state.LastWrite = backup;
                return new DrawingSaveOutcome(false, state.Revision, backup);
            }

            state.Revision++;
            var write=state.LastWrite.ContinueWith(_=>WritePayload(path,ticker,timeframe,payload),CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
            // Callers awaiting this typed commit must see a failure. Reads and later writes wait
            // for its completion, not its success, so the previous intact file remains readable.
            state.LastWrite=write.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return new DrawingSaveOutcome(true, state.Revision, write){WrittenImage=write};
        }
    }

    internal bool HasPendingGroup(DrawingDocumentKey key, Core.Services.Drawing.AiDrawingWriteService ai)
    {
        if(!TryResolveDocumentPath(key.Ticker,key.Timeframe,out var path)) return false;
        var tx=GroupAdoptionFileTransaction.FromUserPath(path);
        return ai.MatchesGroupOwner(key,_lastSnapshot,tx) && tx.HasRecoveryMarker;
    }

    internal Task RecoverGroup(DrawingDocumentKey key,Core.Services.Drawing.AiDrawingWriteService ai,
        Func<bool> canWrite,CancellationToken ct)
    {
        if(!TryResolveDocumentPath(key.Ticker,key.Timeframe,out var path)) throw new IOException("Invalid recovery key.");
        var tx=GroupAdoptionFileTransaction.FromUserPath(path);
        var state=GetState(path);
        lock(state.Gate)
        {
            var work=state.LastWrite.ContinueWith(async _=>await tx.GuardAsync(()=>ai.WithGroupLocks(key,_lastSnapshot,tx,(_,__)=>
            {
                ct.ThrowIfCancellationRequested();
                if(!canWrite() || !tx.HasRecoveryMarker) throw new IOException("Recovery is no longer available.");
                tx.RecoverUnderGuard();
                long persisted=0;
                if(tx.CurrentUser!=GroupAdoptionFileTransaction.Image.Missing)
                {
                    using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    using var document=JsonDocument.Parse(stream);
                    if(document.RootElement.TryGetProperty("version",out var version) && version.GetInt32()==DrawingDocumentState.CurrentSchemaVersion &&
                        document.RootElement.TryGetProperty("revision",out var rev)) persisted=rev.GetInt64();
                }
                lock(state.Gate) state.Revision=Math.Max(checked(state.Revision+1),persisted);
                return true;
            },ct),ct).ConfigureAwait(false),CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default).Unwrap();
            state.LastWrite=work.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return work;
        }
    }

    internal sealed record GroupCommit(long Revision,GroupAdoptionFileTransaction.Image Image);
    internal Task<GroupCommit> CommitGroup(DrawingDocumentKey key,long expectedRevision,Task<GroupAdoptionFileTransaction.Image> expectedBase,
        DrawingDocumentState user,AiDrawingGroupGraph.AdoptionDraft draft,StockAnalyzer.Core.Services.Drawing.AiDrawingWriteService ai,SymbolLookupSnapshot? snapshot,CancellationToken ct)
    {
        if(!TryResolveDocumentPath(key.Ticker,key.Timeframe,out var path)) throw new IOException("Cannot resolve user drawing key.");
        var tx=GroupAdoptionFileTransaction.FromUserPath(path);
        byte[] bytes=System.Text.Encoding.UTF8.GetBytes(DrawingDocumentCodec.SerializeToJson(user));
        var state=GetState(path);
        lock(state.Gate)
        {
            if(state.Revision!=expectedRevision) throw new IOException("User drawing revision changed before adoption.");
            var reserved=checked(expectedRevision+1);
            state.Revision=reserved;
            var work=state.LastWrite.ContinueWith(async _=>
            {
                bool committed=false;
                try
                {
                    var source=await expectedBase.ConfigureAwait(false);
                    return await tx.GuardAsync(()=>ai.WithGroupLocks(key,snapshot,tx,(recoverPair,prepare)=>
                    {
                        tx.RecoverUnderGuard(); recoverPair();
                        if(tx.CurrentUser!=source) throw new IOException("User drawing bytes changed; reload before adoption.");
                        var pair=prepare(draft);
                        try {tx.CommitUnderGuard(new(source,bytes,pair.OldD,pair.D,pair.OldL,pair.L),ct);}
                        catch(GroupAdoptionFileTransaction.CommittedException){throw;}
                        catch {tx.RecoverUnderGuard();throw;}
                        committed=true;
                        return new GroupCommit(reserved,GroupAdoptionFileTransaction.Image.For(bytes));
                    },ct),ct).ConfigureAwait(false);
                }
                catch(GroupAdoptionFileTransaction.CommittedException){committed=true;throw;}
                finally {if(!committed) lock(state.Gate) if(state.Revision==reserved) state.Revision=expectedRevision;}
            },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default).Unwrap();
            state.LastWrite=work.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return work;
        }
    }
    private static Task QueueWrite(Task previous, Action write) =>
        previous.ContinueWith(_ => write(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    private GroupAdoptionFileTransaction.Image WritePayload(string path, string ticker, TimeframeType timeframe, ChartDrawingPayload payload, bool skipEmptyGuard = false)
    {
        var primary=skipEmptyGuard && path.EndsWith(ConflictFileSuffix,StringComparison.Ordinal)?path[..^ConflictFileSuffix.Length]:path;
        var guard=GroupAdoptionFileTransaction.FromUserPath(primary);
        var expected=payload.ExpectedImage?.GetAwaiter().GetResult(); // prior queued image, before G
        bool succeeded=true;
        return guard.Guard(()=>
        {
            guard.EnsureOrdinary(true);
            if(!skipEmptyGuard) RequireCurrentGraph(path,payload.AdoptedDocument,expected);
            WriteLocked();
            return succeeded?GroupAdoptionFileTransaction.Observe(path):new GroupAdoptionFileTransaction.Image(-2,null);
        });
        void WriteLocked()
        {
        var fileLock = GetLock(path);
        fileLock.Wait();
        try
        {
            // Don't create a file for a ticker/timeframe that has never had anything drawn on
            // it (e.g. the app's default startup symbol, or a symbol briefly passed through).
            // If a file already exists, still overwrite it so a user clearing their last
            // drawing is correctly reflected rather than resurrecting stale data on next load.
            bool isObjectsEmpty = payload.Objects == null || payload.Objects.Values.All(list => list.Count == 0);
            bool isLayersEmpty = payload.Layers == null || payload.Layers.Values.All(list => list.Count == 0 || (list.Count == 1 && list[0].Name == "Layer 1" && list[0].IsVisible && !list[0].IsEditLocked));
            if (!skipEmptyGuard && isObjectsEmpty && isLayersEmpty && !File.Exists(path)) return;

            var dir = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            var json = payload.AdoptedDocument is {} adopted
                ? DrawingDocumentCodec.SerializeToJson(adopted) : JsonSerializer.Serialize(payload, SerializerOptions);
            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json);

            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tempPath, path, null);
                }
                catch (IOException)
                {
                    // File.Replace can fail on drive roots / virtual volume boundaries
                    // (e.g. Y:\); fall back to File.Move so the save is never silently lost.
                    File.Move(tempPath, path, overwrite: true);
                }
            }
            else
            {
                File.Move(tempPath, path, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save chart drawings payload for {Ticker}/{Timeframe}", ticker, timeframe);
            succeeded=false;
            if (payload.AdoptedDocument.HasValue) throw;
        }
        finally
        {
            fileLock.Release();
        }
    }

    }

    internal static void RequireCurrentGraph(string path,DrawingDocumentState? candidate,GroupAdoptionFileTransaction.Image? expected)
    {
        if(!File.Exists(path)) return;
        string old=File.ReadAllText(path);
        // Old files without adopted groups retain their original write path, format and semantics.
        using var header=TryHeader(old);
        if(header is null || header.RootElement.ValueKind!=JsonValueKind.Object || !header.RootElement.TryGetProperty("contexts",out var contexts) ||
            contexts.ValueKind!=JsonValueKind.Array || !contexts.EnumerateArray().Any(c=>c.TryGetProperty("transformedGroups",out var g) && g.ValueKind==JsonValueKind.Array && g.GetArrayLength()!=0)) return;
        if(expected is null || GroupAdoptionFileTransaction.Observe(path)!=expected.Value || candidate is null)
            throw new IOException("The group-aware user base is stale or absent. Reload before saving.");
        var previous=DrawingDocumentCodec.DeserializeFromJson(old);
        foreach(var ctx in previous.Contexts.Where(c=>c.TransformedGroups is not null))
        {
            var after=candidate.Value.Contexts.SingleOrDefault(c=>c.ContextName==ctx.ContextName);
            if(after.TransformedGroups is null || after.TransformedGroups.Count!=ctx.TransformedGroups!.Count ||
                JsonSerializer.Serialize(after.TransformedGroups)!=JsonSerializer.Serialize(ctx.TransformedGroups)) throw new IOException("Existing user group graph would be lost.");
            foreach(var prior in ctx.Objects.Where(o=>o.StoredLineage is not null))
                if(!after.Objects.Any(o=>o.ObjectId==prior.ObjectId && o.StoredLineage==prior.StoredLineage)) throw new IOException("Stored adoption identity would be lost.");
        }
        static JsonDocument? TryHeader(string text)
        {
            try{return JsonDocument.Parse(text);}catch(JsonException){if(text.Contains("transformedGroups",StringComparison.Ordinal)) throw;return null;}
        }
    }

    /// <summary>
    /// Resolves the file path for a ticker+timeframe, rejecting tickers that would produce an
    /// unsafe/invalid file name. Defense-in-depth: ChartViewModel.OnSymbolChanged already
    /// validates Symbol against a strict regex before it ever reaches this repository, but this
    /// repository has its own public interface and must not assume every caller does the same.
    /// </summary>
    private bool TryResolvePath(string ticker, TimeframeType timeframe, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(ticker)) return false;

        SymbolLookupSnapshot? snapshot = SymbolLookupSnapshotScope.Current ?? _lastSnapshot;

        if (snapshot is not null && SymbolLookupSnapshot.IsAmbiguousHyphenatedCandidate(ticker))
        {
            if (snapshot.Classify(ticker).IsSynthetic)
            {
                return false;
            }
        }

        // The file name rule (synthetic expressions, invalid characters, reserved device names) is DrawingFileNames, shared with the read-only reader.
        // Keyed by the normalized ticker so spelling variants share one entry; the checks run once per key (GetRevision is called on every pointer press).
        var normalized = TickerHelper.NormalizeTicker(ticker);
        if (_resolvedPaths.TryGetValue((normalized, timeframe), out var cached)
            && !SymbolLookupSnapshot.IsAmbiguousHyphenatedCandidate(ticker))
        {
            path = cached;
            return true;
        }

        DrawingFileNameRefusal refusal = DrawingFileNames.TryCreate(ticker, timeframe, snapshot, out _, out string fileName);
        if (refusal != DrawingFileNameRefusal.None)
        {
            if (refusal == DrawingFileNameRefusal.InvalidCharacters)
            {
                _logger.LogWarning("Refusing to resolve chart drawings path: ticker '{Ticker}' normalizes to an invalid file name", ticker);
            }
            else if (refusal == DrawingFileNameRefusal.ReservedDeviceName)
            {
                _logger.LogWarning("Refusing to resolve chart drawings path: ticker '{Ticker}' normalizes to a Windows-reserved device name", ticker);
            }

            return false;
        }

        var dir = PathDiscovery.ResolveDataPathWithoutCreating(null, DrawingFileNames.FolderName);
        path = Path.Combine(dir, fileName);
        _resolvedPaths[(normalized, timeframe)] = path;
        return true;
    }

    /// <summary>
    /// Internal accessor for V2 DrawingDocumentRepository to resolve drawing document file paths
    /// using the single source of truth path resolution rules without duplication.
    /// </summary>
    internal bool TryResolveDocumentPath(string ticker, TimeframeType timeframe, out string path)
        => TryResolvePath(ticker, timeframe, out path);
}

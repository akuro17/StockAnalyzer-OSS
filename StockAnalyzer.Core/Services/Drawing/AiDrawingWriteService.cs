using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.ChartSpec;

namespace StockAnalyzer.Core.Services.Drawing;

/// <summary>
/// Thread-safe, cross-process-locked persistence service for isolated AI-owned drawings and append-only audit trails.
/// Enforces channel-derived ownership, expected-revision CAS, All-Or-Nothing batch validation, and atomic swaps.
/// </summary>
public sealed class AiDrawingWriteService : IAiDrawingWriteService, IDisposable
{
    private static readonly decimal MaxCoordinatePriceMagnitude = 1_000_000_000_000_000m; // 1e15

    private readonly string _aiDrawingsDirectory;
    private readonly AiDrawingWriteSettings _settings;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _inProcessLocks = new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;

    internal Func<DateTime> UtcNowProvider { get; init; } = static () => DateTime.UtcNow;
    internal int LockTimeoutMs { get; init; } = AiDrawingLimits.LockTimeoutMs;
    internal enum ReadPoint { BeforeDocumentOpen, DocumentOpened, PairCaptured }
    internal Action<ReadPoint>? ObserveRead { get; init; }
    internal Action? BeforeAtomicSwap { get; init; }
    internal enum ExchangePoint { MarkerDurable, DocumentInstalled, AuditInstalled, DocumentRestored }
    internal Action<ExchangePoint>? ObserveExchange { get; init; }

    public AiDrawingWriteService(string? aiDrawingsDirectory = null, AiDrawingWriteSettings? settings = null)
    {
        _aiDrawingsDirectory = string.IsNullOrWhiteSpace(aiDrawingsDirectory)
            ? PathDiscovery.ResolveDataPathWithoutCreating(null, AiDrawingFileNames.FolderName)
            : aiDrawingsDirectory;
        _settings = settings ?? new AiDrawingWriteSettings();
        _jsonOptions = DrawingDocumentJsonOptions.Create();
        _jsonOptions.WriteIndented = true;
    }

    public static AiDrawingWriteService ForApplicationData(AiDrawingWriteSettings? settings = null)
        => new(PathDiscovery.ResolveDataPathWithoutCreating(null, AiDrawingFileNames.FolderName), settings);

    public async Task<AiDrawingDocumentState?> ReadDocumentAsync(string symbol, TimeFrame timeFrame,
        SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default) =>
        (await ReadSnapshotAsync(symbol,timeFrame,0,snapshot,cancellationToken).ConfigureAwait(false)).Document;

    /// <summary>Pin immutable file handles, without creating, repairing, or deleting any filesystem entry.</summary>
    public async Task<(AiDrawingDocumentState? Document, IReadOnlyList<AiDrawingAuditEntry> Audit)> ReadSnapshotAsync(
        string symbol, TimeFrame timeFrame, int auditLimit, SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0,this);
        if (!TryResolvePaths(symbol,timeFrame,snapshot,out var key,out string d,out string l))
            return (null,Array.Empty<AiDrawingAuditEntry>());
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var groupGuard=GroupAdoptionFileTransaction.FromAiPath(d,l);
            // Speculative handle is never trusted on its own; re-identify it at the guarded pair pivot.
            ThrowIfPending(d);
            ObserveRead?.Invoke(ReadPoint.BeforeDocumentOpen);
            const FileShare share=FileShare.ReadWrite | FileShare.Delete;
            using var speculative=OperatingSystem.IsWindows()?OpenExisting(d,share):null;
            ObserveRead?.Invoke(ReadPoint.DocumentOpened);
            var captured=await Task.Run(()=>groupGuard.Guard(()=>
            {
                groupGuard.EnsureOrdinary(requireStablePair:true);
                using var unixCapture=OpenUnixExchangeDirectory(d,exclusive:false);
                if (!OperatingSystem.IsWindows() && unixCapture is null)
                    return ((FileStream?)null,(FileStream?)null,false);
                FileStream? first=OpenExisting(d,share),second=null;
                try
                {
                    second=OpenExisting(l,share);
                    if (OperatingSystem.IsWindows() && !SameImage(speculative,first))
                        throw new DataUnavailableException("Drawing generations changed while obtaining a snapshot.");
                    return (first,second,Present(d+".bak") || Present(l+".bak"));
                }
                catch { first?.Dispose(); second?.Dispose(); throw; }
            },cancellationToken),cancellationToken).ConfigureAwait(false);
            using var anchor=captured.Item1;
            using var audit=captured.Item2;
            bool unmarkedBackup=captured.Item3;
            ObserveRead?.Invoke(ReadPoint.PairCaptured);
            if (anchor is null && audit is null) return (null,Array.Empty<AiDrawingAuditEntry>());
            if (anchor is null || audit is null) throw new DataUnavailableException("AI drawing document and audit presence disagree.");
            var doc=CheckDocumentBytes(ReadBounded(anchor,AiDrawingLimits.MaxFileBytes),key);
            if (auditLimit <= 0 && !unmarkedBackup) return (doc,Array.Empty<AiDrawingAuditEntry>());
            var tail = new Queue<AiDrawingAuditEntry>();
            AiDrawingAuditEntry? last=null;
            using var reader = OpenAuditReader(audit);
            string? line;
            while ((line=await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var entry = ParseAuditLine(line);
                last=entry;
                if (entry.AfterRevision > doc.Revision) throw new DataUnavailableException("Drawing audit is ahead of its document.");
                if (auditLimit<=0) continue;
                if (tail.Count == auditLimit) tail.Dequeue();
                tail.Enqueue(entry);
            }
            if (unmarkedBackup && last?.AfterRevision != doc.Revision)
                throw new DataUnavailableException("The live drawing and audit do not prove a committed generation.");
            return (doc,tail.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        { throw new DataUnavailableException("Cannot obtain a consistent AI drawing snapshot.",ex); }
    }

    private static void ThrowIfPending(string d)
    {
        if (Present(d+".swap")) throw new DataUnavailableException("AI drawing exchange is pending; read-only access does not recover it.");
    }

    private static FileStream? OpenExisting(string path, FileShare share)
    {
        try { return new FileStream(path,FileMode.Open,FileAccess.Read,share); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FileIdInfo { internal ulong Volume, Low, High; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError=true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        int infoClass,out FileIdInfo info,uint size);

    private static bool SameImage(FileStream? pinned,FileStream? current)
    {
        if (pinned is null || current is null) return pinned is null && current is null;
        return Identity(pinned).Equals(Identity(current));

        static (ulong,ulong,ulong) Identity(FileStream stream)
        {
            const int fileIdInfo=18;
            if (!GetFileInformationByHandleEx(stream.SafeFileHandle,fileIdInfo,out var id,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<FileIdInfo>()) || (id.Low==0 && id.High==0))
                throw new IOException("The identity of an open AI drawing image could not be established.",
                    System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
            return (id.Volume,id.Low,id.High);
        }
    }

    // flock on the already-existing parent directory is a capture/publication latch, not a
    // storage file. No reader creates a lock, and no lease is held while parsing the audit.
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint="open", SetLastError=true)]
    private static extern int OpenDirectory(string path,int flags);
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint="flock", SetLastError=true)]
    private static extern int NativeFlock(Microsoft.Win32.SafeHandles.SafeFileHandle fd,int operation);

    private static Microsoft.Win32.SafeHandles.SafeFileHandle? OpenUnixExchangeDirectory(string d,bool exclusive)
    {
        if (OperatingSystem.IsWindows()) return null;
        const int sharedLock=1,exclusiveLock=2,nonBlocking=4,notFound=2,interrupted=4;
        // O_RDONLY | O_CLOEXEC. Linux and Darwin/FreeBSD assign different O_CLOEXEC values.
        int closeOnExec=OperatingSystem.IsMacOS()?0x01000000:OperatingSystem.IsFreeBSD()?0x00100000:0x00080000;
        int fd=OpenDirectory(Path.GetDirectoryName(d)!,closeOnExec);
        if (fd<0)
        {
            int error=System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            if (!exclusive && error==notFound) return null;
            throw new IOException("Cannot open the drawing directory for snapshot coordination.",error);
        }
        var handle=new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)fd,ownsHandle:true);
        for (;;)
        {
            if (NativeFlock(handle,exclusive?exclusiveLock:sharedLock|nonBlocking)==0) return handle;
            int error=System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            if (error==interrupted) continue;
            handle.Dispose();
            throw new IOException("The AI drawing exchange is in progress.",error);
        }
    }

    public async Task<AiDrawingWriteResult> ApplyBatchAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        long expectedRevision,
        string actorChannel,
        IReadOnlyList<AiDrawingWriteOperation> operations,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (string.IsNullOrWhiteSpace(actorChannel))
        {
            return Failed(AiDrawingWriteStatus.PermissionDenied, 0, "PERMISSION_DENIED", "Actor channel is required.");
        }

        if (string.IsNullOrWhiteSpace(contextName) || ChartSpecValidator.ContainsUnsafeToken(contextName))
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "Drawing context name is invalid.");
        }

        if (operations is null || operations.Count == 0)
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "At least one operation is required.");
        }

        if (operations.Count > AiDrawingLimits.MaxOperationsPerCall)
        {
            return Failed(AiDrawingWriteStatus.LimitExceeded, 0, "LIMIT_EXCEEDED", $"Operation count {operations.Count} exceeds limit {AiDrawingLimits.MaxOperationsPerCall}.");
        }

        if (!TryResolvePaths(symbol, timeFrame, snapshot, out DrawingDocumentKey key, out string aiPath, out string auditPath))
        {
            return Failed(AiDrawingWriteStatus.PermissionDenied, 0, "INVALID_SYMBOL", "Symbol or timeframe is invalid or synthetic expressions are not permitted.");
        }

        if (expectedRevision < 0)
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "expectedRevision must be >= 0.");
        }

        // Pre-validate every operation before acquiring disk locks (All-Or-Nothing)
        for (int i = 0; i < operations.Count; i++)
        {
            AiDrawingWriteResult? validationError = ValidateOperationInput(operations[i], i);
            if (validationError is not null)
            {
                return validationError;
            }
        }

        var groupGuard=GroupAdoptionFileTransaction.FromAiPath(aiPath,auditPath);
        SemaphoreSlim gate = _inProcessLocks.GetOrAdd(aiPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using FileStream? lockStream = await TryAcquireCrossProcessLockAsync(aiPath + ".lock", cancellationToken).ConfigureAwait(false);
            if (lockStream is null)
            {
                return Failed(AiDrawingWriteStatus.Busy, 0, "SERVER_BUSY", "AI drawing document is locked by another process.");
            }

            AiDrawingDocumentState currentDoc;
            try
            {
                await Task.Run(() => groupGuard.Guard(() =>
                {
                    groupGuard.EnsureOrdinary();
                    Recover(aiPath, auditPath, key);
                    return true;
                }, cancellationToken), cancellationToken).ConfigureAwait(false);
                currentDoc = await ReadAndValidateExistingAsync(aiPath, key, cancellationToken).ConfigureAwait(false)
                    ?? new AiDrawingDocumentState(AiDrawingLimits.CurrentSchemaVersion, key, 0, Array.Empty<AiDrawingContextState>());
            }
            catch (IOException ex)
            {
                return Failed(AiDrawingWriteStatus.Unavailable, 0, "DATA_UNAVAILABLE", ex.Message);
            }
            catch (DataUnavailableException ex)
            {
                return Failed(AiDrawingWriteStatus.Unavailable, 0, "DATA_UNAVAILABLE", ex.Message);
            }

            if (currentDoc.Revision != expectedRevision)
            {
                return Failed(
                    AiDrawingWriteStatus.Conflict,
                    currentDoc.Revision,
                    "REVISION_CONFLICT",
                    $"Stale revision: expected {expectedRevision}, current {currentDoc.Revision}.");
            }

            return await ExecuteMutationUnderLockAsync(
                currentDoc,
                contextName,
                actorChannel,
                operations,
                aiPath,
                auditPath,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<AiDrawingWriteResult> RecordUserDecisionAsync(string symbol, TimeFrame timeFrame, string contextName,
        Guid aiObjectId, AiDrawingAdoptionStatus decision, Guid? adoptedUserObjectId = null,
        SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default)
        => RecordDecisionCoreAsync(symbol,timeFrame,contextName,aiObjectId,decision,adoptedUserObjectId,null,snapshot,cancellationToken);

    public Task<AiDrawingWriteResult> RecordUserDecisionAtRevisionAsync(string symbol, TimeFrame timeFrame, string contextName,
        Guid aiObjectId, AiDrawingAdoptionStatus decision, Guid? adoptedUserObjectId, long expectedRevision,
        SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default)
        => RecordDecisionCoreAsync(symbol,timeFrame,contextName,aiObjectId,decision,adoptedUserObjectId,expectedRevision,snapshot,cancellationToken);

    private async Task<AiDrawingWriteResult> RecordDecisionCoreAsync(string symbol, TimeFrame timeFrame, string contextName,
        Guid aiObjectId, AiDrawingAdoptionStatus decision, Guid? adoptedUserObjectId, long? expectedRevision,
        SymbolLookupSnapshot? snapshot, CancellationToken cancellationToken)
    {        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (decision == AiDrawingAdoptionStatus.Pending)
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "Decision must be Adopted or Rejected.");
        }

        if (decision == AiDrawingAdoptionStatus.Adopted && (!adoptedUserObjectId.HasValue || adoptedUserObjectId.Value == Guid.Empty))
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "Adopted decision requires a non-empty adoptedUserObjectId.");
        }

        if (!TryResolvePaths(symbol, timeFrame, snapshot, out DrawingDocumentKey key, out string aiPath, out string auditPath))
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_SYMBOL", "Invalid symbol or timeframe.");
        }

        var groupGuard=GroupAdoptionFileTransaction.FromAiPath(aiPath,auditPath);
        SemaphoreSlim gate = _inProcessLocks.GetOrAdd(aiPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using FileStream? lockStream = await TryAcquireCrossProcessLockAsync(aiPath + ".lock", cancellationToken).ConfigureAwait(false);
            if (lockStream is null)
            {
                return Failed(AiDrawingWriteStatus.Busy, 0, "SERVER_BUSY", "AI drawing document is locked by another process.");
            }

            AiDrawingDocumentState? existing;
            try
            {
                await Task.Run(() => groupGuard.Guard(() =>
                {
                    groupGuard.EnsureOrdinary();
                    Recover(aiPath, auditPath, key);
                    return true;
                }, cancellationToken), cancellationToken).ConfigureAwait(false);
                existing = await ReadAndValidateExistingAsync(aiPath, key, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                return Failed(AiDrawingWriteStatus.Unavailable, 0, "DATA_UNAVAILABLE", ex.Message);
            }
            catch (DataUnavailableException ex)
            {
                return Failed(AiDrawingWriteStatus.Unavailable, 0, "DATA_UNAVAILABLE", ex.Message);
            }

            if (existing is null)
            {
                return Failed(AiDrawingWriteStatus.NotFound, 0, "NOT_FOUND", "AI drawing document does not exist.");
            }

            if (expectedRevision.HasValue && expectedRevision != existing.Revision)
                return Failed(AiDrawingWriteStatus.Conflict,existing.Revision,"REVISION_CONFLICT","AI drawing changed before the GUI decision.");
            DateTime nowUtc = UtcNowProvider();
            var contexts = existing.Contexts.ToList();
            int ctxIndex = contexts.FindIndex(c => string.Equals(c.ContextName, contextName, StringComparison.Ordinal));
            if (ctxIndex < 0)
            {
                return Failed(AiDrawingWriteStatus.NotFound, existing.Revision, "NOT_FOUND", $"Context '{contextName}' not found.");
            }

            var objects = contexts[ctxIndex].Objects.ToList();
            int objIndex = objects.FindIndex(o => o.ObjectId == aiObjectId);
            if (objIndex < 0)
            {
                return Failed(AiDrawingWriteStatus.NotFound, existing.Revision, "NOT_FOUND", $"AI object '{aiObjectId}' not found.");
            }

            AiDrawingRecord target = objects[objIndex];
            if (target.Owner != DrawingOwnerKind.Ai)
            {
                return Failed(AiDrawingWriteStatus.PermissionDenied, existing.Revision, "PERMISSION_DENIED", "Target record is not AI-owned.");
            }

            if (decision==AiDrawingAdoptionStatus.Adopted && target.Declaration?.GroupTemplate is not null)
                return Failed(AiDrawingWriteStatus.InvalidArgument,existing.Revision,"INVALID_ARGUMENT","A group requires a whole-graph adoption.");
            if (target.AdoptionStatus != AiDrawingAdoptionStatus.Pending)
                return Failed(AiDrawingWriteStatus.AlreadyDecided,existing.Revision,"ALREADY_DECIDED","AI drawing is no longer pending.");

            objects[objIndex] = new AiDrawingRecord(
                target.ObjectId,
                target.Owner,
                target.TypeName,
                target.Panel,
                target.CoordinateKind,
                target.Points,
                target.StyleAndParameters,
                target.Evidence,
                decision,
                decision == AiDrawingAdoptionStatus.Adopted ? adoptedUserObjectId : null,
                nowUtc, target.Declaration);

            contexts[ctxIndex] = new AiDrawingContextState(contextName, objects);
            long nextRevision = existing.Revision + 1;
            var nextDoc = new AiDrawingDocumentState(AiDrawingLimits.CurrentSchemaVersion, key, nextRevision, contexts);


            var audit = new AiDrawingAuditEntry(
                nextRevision,
                nowUtc,
                decision == AiDrawingAdoptionStatus.Adopted ? "Adopt" : "Reject",
                "GuiUser",
                "User",
                aiObjectId,
                existing.Revision,
                nextRevision,
                target.Evidence.IsRetrospective,
                decision == AiDrawingAdoptionStatus.Adopted ? $"Adopted as user object {adoptedUserObjectId}" : "Rejected by user");
            var error = await Task.Run(() => WritePair(aiPath, auditPath, nextDoc, new[] { audit }, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (error is not null) return error;

            return new AiDrawingWriteResult(AiDrawingWriteStatus.Succeeded, nextRevision, new[] { aiObjectId }, target.Evidence.IsRetrospective)
            {
                CommittedLineage=decision==AiDrawingAdoptionStatus.Adopted && adoptedUserObjectId is {} userId
                    ? new(aiObjectId,existing.Revision,nowUtc,userId) : null
            };
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<AiDrawingAuditEntry>> ReadAuditAsync(string symbol, TimeFrame timeFrame, int limit = 100,
        SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default) =>
        (await ReadSnapshotAsync(symbol,timeFrame,limit,snapshot,cancellationToken).ConfigureAwait(false)).Audit;
    public async Task<int> PurgeAuditAsync(string symbol, TimeFrame timeFrame, int? keepMaxEntries = null, int? maxAgeDays = null,
        SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0,this);
        if (!TryResolvePaths(symbol,timeFrame,snapshot,out var key,out string d,out string l)) return 0;
        var groupGuard=GroupAdoptionFileTransaction.FromAiPath(d,l);
        int keep = Math.Max(0,keepMaxEntries ?? _settings.MaxAuditEntriesPerDocument);
        int days = Math.Max(0,maxAgeDays ?? _settings.MaxAuditAgeDays);
        DateTime cutoff = UtcNowProvider().AddDays(-days);
        var gate = _inProcessLocks.GetOrAdd(d,static _ => new SemaphoreSlim(1,1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var held = await TryAcquireCrossProcessLockAsync(d+".lock",cancellationToken).ConfigureAwait(false);
            if (held is null) throw new IOException("Timed out acquiring AI drawing lock for audit purge.");
            await Task.Run(() => groupGuard.Guard(() =>
            {
                groupGuard.EnsureOrdinary();
                if (!Present(l) && !Present(d+".swap") && !Present(d+".bak") && !Present(l+".bak") && !Present(d)) return false;
                Recover(d,l,key);
                return true;
            }, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (!Present(l))
            {
                if (Present(d)) throw new DataUnavailableException("Audit missing; drawing evidence preserved.");
                return 0;
            }

            // Pass 1 validates the entire history, including discarded rows. No full-history list.
            long total=0, eligible=0;
            bool first=true;
            using (var source = File.OpenRead(l))
                foreach (var (raw,length) in AuditRows(source,cancellationToken))
                {
                    var row = DecodeAudit(raw,length,first); first=false;
                    if (row is null) continue;
                    total++;
                    if (days==0 || row.TimestampUtc >= cutoff) eligible++;
                }
            long take = Math.Min(eligible,keep), skip = eligible - take;
            int removed = checked((int)(total-take));
            if (removed==0) return 0;

            // Pass 2 copies retained bytes, rather than changing JSON escapes, whitespace or line endings.
            using var candidate = new MemoryStream();
            first=true;
            using (var source = File.OpenRead(l))
                foreach (var (raw,length) in AuditRows(source,cancellationToken))
                {
                    var row = DecodeAudit(raw,length,first); first=false;
                    if (row is null || (days>0 && row.TimestampUtc<cutoff)) continue;
                    if (skip>0) { skip--; continue; }
                    if (candidate.Length+raw.Length>AiDrawingLimits.MaxAuditFileBytes)
                        throw new DataUnavailableException("Purged AI drawing audit still exceeds its byte limit.");
                    candidate.Write(raw);
                }
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                DurableNew(l+".tmp",candidate.GetBuffer().AsSpan(0,(int)candidate.Length));
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Run(() => groupGuard.Guard(() =>
                {
                    groupGuard.EnsureOrdinary();
                    File.Replace(l+".tmp",l,null);
                    return true;
                }, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            finally { TryDeleteBestEffort(l+".tmp"); }
            return removed;
        }
        finally { gate.Release(); }
    }

    private static AiDrawingAuditEntry? DecodeAudit(byte[] bytes,int contentLength,bool first)
    {
        string line;
        try
        {
            var data=bytes.AsSpan(0,contentLength);
            if(first && data.StartsWith(Encoding.UTF8.Preamble)) data=data[Encoding.UTF8.Preamble.Length..];
            line=StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException ex) { throw new DataUnavailableException("Existing AI drawing audit is not UTF-8.",ex); }
        return string.IsNullOrWhiteSpace(line) ? null : ParseAuditLine(line);
    }

    // Iterate physical records so explicit maintenance preserves CR, LF, CRLF and an unterminated final row.
    private static IEnumerable<(byte[] Raw,int ContentLength)> AuditRows(Stream input,CancellationToken ct)
    {
        int b=input.ReadByte();
        using var row = new MemoryStream();
        while (b>=0)
        {
            ct.ThrowIfCancellationRequested();
            row.SetLength(0);
            while (b>=0 && b!='\r' && b!='\n')
            {
                row.WriteByte((byte)b);
                if ((row.Length & 4095)==0) ct.ThrowIfCancellationRequested();
                b=input.ReadByte();
            }
            int length=checked((int)row.Length);
            if (b=='\r') { row.WriteByte((byte)b); b=input.ReadByte(); }
            if (b=='\n') { row.WriteByte((byte)b); b=input.ReadByte(); }
            yield return (row.ToArray(),length);
        }
    }
    private async Task<AiDrawingWriteResult> ExecuteMutationUnderLockAsync(
        AiDrawingDocumentState currentDoc,
        string contextName,
        string actorChannel,
        IReadOnlyList<AiDrawingWriteOperation> operations,
        string aiPath,
        string auditPath,
        CancellationToken cancellationToken)
    {
        DateTime nowUtc = UtcNowProvider();
        var contexts = currentDoc.Contexts.ToList();
        int ctxIndex = contexts.FindIndex(c => string.Equals(c.ContextName, contextName, StringComparison.Ordinal));
        List<AiDrawingRecord> objects = ctxIndex >= 0
            ? contexts[ctxIndex].Objects.ToList()
            : new List<AiDrawingRecord>();

        var affectedIds = new List<Guid>(operations.Count);
        var auditEvents = new List<AiDrawingAuditEntry>(operations.Count);
        var warnings = new List<string>();
        bool anyRetrospective = false;
        long nextRevision = currentDoc.Revision + 1;

        for (int i = 0; i < operations.Count; i++)
        {
            AiDrawingWriteOperation op = operations[i];
            int existingIdx = objects.FindIndex(o => o.ObjectId == op.ObjectId);

            switch (op.Kind)
            {
                case AiDrawingOperationKind.Create:
                    if (existingIdx >= 0)
                    {
                        return Failed(AiDrawingWriteStatus.Conflict, currentDoc.Revision, "DUPLICATE_OBJECT_ID", $"Object '{op.ObjectId}' already exists.");
                    }

                    if (objects.Count >= _settings.MaxObjectsPerContext)
                    {
                        return Failed(AiDrawingWriteStatus.LimitExceeded, currentDoc.Revision, "LIMIT_EXCEEDED", $"Context object count exceeds {_settings.MaxObjectsPerContext}.");
                    }

                    bool isRetrospectiveCreate = IsRetrospective(op.Declaration?.Controls ?? op.Points!, op.Evidence!.AsOfDate);
                    anyRetrospective |= isRetrospectiveCreate;
                    var createdEvidence = op.Evidence with
                    {
                        IsRetrospective = isRetrospectiveCreate,
                        CreatedAtUtc = nowUtc,
                        UpdatedAtUtc = nowUtc,
                    };
                    var createdRecord = new AiDrawingRecord(
                        op.ObjectId,
                        DrawingOwnerKind.Ai,
                        op.TypeName!,
                        op.Panel ?? PanelKey.Main,
                        op.Declaration?.CoordinateKind ?? op.CoordinateKind ?? DrawingCoordinateKind.UtcTime,
                        op.Points,
                        op.StyleAndParameters,
                        createdEvidence,
                        AiDrawingAdoptionStatus.Pending, declaration: op.Declaration);
                    objects.Add(createdRecord);
                    affectedIds.Add(op.ObjectId);
                    auditEvents.Add(new AiDrawingAuditEntry(
                        nextRevision,
                        nowUtc,
                        "Create",
                        actorChannel,
                        createdEvidence.CreatedBy,
                        op.ObjectId,
                        currentDoc.Revision,
                        nextRevision,
                        isRetrospectiveCreate,
                        createdEvidence.Reason));
                    break;

                case AiDrawingOperationKind.Update:
                    if (existingIdx < 0)
                    {
                        return Failed(AiDrawingWriteStatus.NotFound, currentDoc.Revision, "NOT_FOUND", $"Object '{op.ObjectId}' not found in context '{contextName}'.");
                    }

                    AiDrawingRecord prev = objects[existingIdx];
                    if (prev.Owner != DrawingOwnerKind.Ai)
                    {
                        return Failed(AiDrawingWriteStatus.PermissionDenied, currentDoc.Revision, "PERMISSION_DENIED", $"Object '{op.ObjectId}' is not AI-owned.");
                    }

                    if (prev.AdoptionStatus != AiDrawingAdoptionStatus.Pending)
                    {
                        return Failed(AiDrawingWriteStatus.AlreadyDecided, currentDoc.Revision, "ALREADY_DECIDED", $"Object '{op.ObjectId}' has status '{prev.AdoptionStatus}' and cannot be mutated by AI.");
                    }

                    var declaration = op.Declaration ?? prev.Declaration;
                    if (prev.Declaration is not null &&
                        (op.Points is not null || op.StyleAndParameters is not null ||
                         (op.TypeName is not null && op.TypeName != prev.TypeName)))
                        return Failed(AiDrawingWriteStatus.InvalidArgument, currentDoc.Revision, "INVALID_ARGUMENT", "A typed drawing cannot be updated with a mismatched type or legacy controls.");
                    IReadOnlyList<DrawingStoredPoint> nextPoints = declaration is null ? op.Points ?? prev.Points : Array.Empty<DrawingStoredPoint>();
                    AiEvidenceMetadata nextEvidence = op.Evidence is not null
                        ? op.Evidence with { CreatedAtUtc = prev.Evidence.CreatedAtUtc, UpdatedAtUtc = nowUtc }
                        : prev.Evidence with { UpdatedAtUtc = nowUtc };
                    bool isRetrospectiveUpdate = IsRetrospective(declaration?.Controls ?? nextPoints, nextEvidence.AsOfDate);
                    anyRetrospective |= isRetrospectiveUpdate;
                    nextEvidence = nextEvidence with { IsRetrospective = isRetrospectiveUpdate };

                    objects[existingIdx] = new AiDrawingRecord(
                        prev.ObjectId,
                        DrawingOwnerKind.Ai,
                        op.TypeName ?? prev.TypeName,
                        op.Panel ?? prev.Panel,
                        declaration?.CoordinateKind ?? op.CoordinateKind ?? prev.CoordinateKind,
                        nextPoints,
                        declaration is null ? op.StyleAndParameters ?? prev.StyleAndParameters : null,
                        nextEvidence,
                        AiDrawingAdoptionStatus.Pending, declaration: declaration);
                    affectedIds.Add(op.ObjectId);
                    auditEvents.Add(new AiDrawingAuditEntry(
                        nextRevision,
                        nowUtc,
                        "Update",
                        actorChannel,
                        nextEvidence.CreatedBy,
                        op.ObjectId,
                        currentDoc.Revision,
                        nextRevision,
                        isRetrospectiveUpdate,
                        nextEvidence.Reason));
                    break;

                case AiDrawingOperationKind.Delete:
                    if (existingIdx < 0)
                    {
                        return Failed(AiDrawingWriteStatus.NotFound, currentDoc.Revision, "NOT_FOUND", $"Object '{op.ObjectId}' not found in context '{contextName}'.");
                    }

                    AiDrawingRecord target = objects[existingIdx];
                    if (target.Owner != DrawingOwnerKind.Ai)
                    {
                        return Failed(AiDrawingWriteStatus.PermissionDenied, currentDoc.Revision, "PERMISSION_DENIED", $"Object '{op.ObjectId}' is not AI-owned.");
                    }

                    if (target.AdoptionStatus != AiDrawingAdoptionStatus.Pending)
                    {
                        return Failed(AiDrawingWriteStatus.AlreadyDecided, currentDoc.Revision, "ALREADY_DECIDED", $"Object '{op.ObjectId}' has status '{target.AdoptionStatus}' and cannot be deleted by AI.");
                    }

                    objects.RemoveAt(existingIdx);
                    affectedIds.Add(op.ObjectId);
                    auditEvents.Add(new AiDrawingAuditEntry(
                        nextRevision,
                        nowUtc,
                        "Delete",
                        actorChannel,
                        op.Evidence?.CreatedBy ?? target.Evidence.CreatedBy,
                        op.ObjectId,
                        currentDoc.Revision,
                        nextRevision,
                        target.Evidence.IsRetrospective,
                        op.Evidence?.Reason ?? "Deleted by AI"));
                    break;
            }
        }

        if (AiDrawingGroupGraph.Validate(objects) is {} graphError)
            return Failed(AiDrawingWriteStatus.InvalidArgument,currentDoc.Revision,"INVALID_ARGUMENT",graphError);
        if (anyRetrospective)
        {
            warnings.Add("One or more AI drawings contain anchor points dated after the declared asOfDate (isRetrospective = true).");
        }

        if (ctxIndex >= 0)
        {
            contexts[ctxIndex] = new AiDrawingContextState(contextName, objects);
        }
        else
        {
            contexts.Add(new AiDrawingContextState(contextName, objects));
        }

        var nextDoc = new AiDrawingDocumentState(AiDrawingLimits.CurrentSchemaVersion, currentDoc.Key, nextRevision, contexts);
        var error = await Task.Run(() => WritePair(aiPath, auditPath, nextDoc, auditEvents, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (error is not null) return error;

        return new AiDrawingWriteResult(
            AiDrawingWriteStatus.Succeeded,
            nextRevision,
            affectedIds,
            anyRetrospective,
            Warnings: warnings.Count > 0 ? warnings : null);
    }

    private AiDrawingWriteResult? ValidateOperationInput(AiDrawingWriteOperation op, int index)
    {
        if (op.RequestedOwner is { } requested && requested != DrawingOwnerKind.Ai)
        {
            return Failed(AiDrawingWriteStatus.PermissionDenied, 0, "PERMISSION_DENIED", $"operations[{index}] cannot specify owner '{requested}'; MCP writes are strictly AI-owned.");
        }

        if (op.ObjectId == Guid.Empty)
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].objectId must be a non-empty UUID.");
        }

        if(op.TypeName==AiDrawingGroupGraph.TypeName && op.Kind!=AiDrawingOperationKind.Delete && op.Declaration?.GroupTemplate is null)
            return Failed(AiDrawingWriteStatus.InvalidArgument,0,"INVALID_ARGUMENT","TransformedGroup requires its group declaration.");
        if (op.Declaration is { } typed)
        {
            if (op.Kind == AiDrawingOperationKind.Delete || op.TypeName != typed.TypeName || op.Points is not null ||
                op.StyleAndParameters is not null || (op.CoordinateKind is { } k && k != typed.CoordinateKind))
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}] mixes incompatible drawing fields.");
            try { typed.ValidateAi(); }
            catch (ArgumentOutOfRangeException ex) { return Failed(AiDrawingWriteStatus.LimitExceeded,0,"LIMIT_EXCEEDED",ex.Message); }
            catch (System.Text.Json.JsonException ex) { return Failed(AiDrawingWriteStatus.InvalidArgument,0,"INVALID_ARGUMENT",ex.Message); }
            if ((typed.Text is { } text && ChartSpecValidator.ContainsUnsafeToken(text)) ||
                typed.Controls.Any(p => p.YValue > MaxCoordinatePriceMagnitude || p.YValue < -MaxCoordinatePriceMagnitude))
                return Failed(AiDrawingWriteStatus.InvalidArgument,0,"INVALID_ARGUMENT","Unsafe text or out-of-range control price.");
        }

        if (op.Kind == AiDrawingOperationKind.Create)
        {
            if (string.IsNullOrWhiteSpace(op.TypeName) || ChartSpecValidator.ContainsUnsafeToken(op.TypeName))
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].typeName is invalid.");
            }

            if (op.Declaration is null && (op.Points is null || op.Points.Count == 0))
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].points must be non-empty.");
            }

            if (op.Evidence is null)
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].evidence is required.");
            }
        }

        if (op.Points is not null)
        {
            if (op.Points.Count > AiDrawingLimits.MaxControlPointsPerObject)
            {
                return Failed(AiDrawingWriteStatus.LimitExceeded, 0, "LIMIT_EXCEEDED", $"operations[{index}].points count {op.Points.Count} exceeds {AiDrawingLimits.MaxControlPointsPerObject}.");
            }

            for (int p = 0; p < op.Points.Count; p++)
            {
                if (Math.Abs(op.Points[p].YValue) > MaxCoordinatePriceMagnitude)
                {
                    return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].points[{p}].yValue exceeds magnitude limit.");
                }
            }
        }

        if (op.StyleAndParameters is not null)
        {
            foreach ((string k, object? v) in op.StyleAndParameters)
            {
                if (string.IsNullOrWhiteSpace(k) || ChartSpecValidator.ContainsUnsafeToken(k))
                {
                    return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}] has unsafe style/parameter key.");
                }

                if (v is string text)
                {
                    if (text.Length > AiDrawingLimits.MaxTextLength || ChartSpecValidator.ContainsUnsafeToken(text))
                    {
                        return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].{k} exceeds {AiDrawingLimits.MaxTextLength} chars or contains unsafe tokens.");
                    }
                }
            }
        }

        if (op.Evidence is not null)
        {
            if (string.IsNullOrWhiteSpace(op.Evidence.CreatedBy) || op.Evidence.CreatedBy.Length > AiDrawingLimits.MaxCreatedByLength || ChartSpecValidator.ContainsUnsafeToken(op.Evidence.CreatedBy))
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].evidence.createdBy is invalid.");
            }

            if (string.IsNullOrWhiteSpace(op.Evidence.Reason) || op.Evidence.Reason.Length > AiDrawingLimits.MaxReasonLength || ChartSpecValidator.ContainsUnsafeToken(op.Evidence.Reason))
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].evidence.reason is invalid.");
            }

            if (op.Evidence.References is not null)
            {
                if (op.Evidence.References.Count > AiDrawingLimits.MaxReferences)
                {
                    return Failed(AiDrawingWriteStatus.LimitExceeded, 0, "LIMIT_EXCEEDED", $"operations[{index}].evidence.references exceeds {AiDrawingLimits.MaxReferences}.");
                }

                for (int r = 0; r < op.Evidence.References.Count; r++)
                {
                    string reference = op.Evidence.References[r];
                    if (reference.Length > AiDrawingLimits.MaxReferenceLength || ChartSpecValidator.ContainsUnsafeToken(reference))
                    {
                        return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].evidence.references[{r}] is invalid.");
                    }
                }
            }
        }

        return null;
    }

    private static bool IsRetrospective(IReadOnlyList<DrawingStoredPoint> points, DateOnly? asOfDate)
    {
        if (asOfDate is not { } asOf)
        {
            return false;
        }

        for (int i = 0; i < points.Count; i++)
        {
            if (points[i].UtcTime is { } utc && DateOnly.FromDateTime(utc) > asOf)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<AiDrawingDocumentState?> ReadAndValidateExistingAsync(string aiPath, DrawingDocumentKey expectedKey, CancellationToken cancellationToken)
    {
        if (!File.Exists(aiPath))
        {
            return null;
        }

        string json;
        try
        {
            await using var stream = new FileStream(aiPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
            if (stream.Length > AiDrawingLimits.MaxFileBytes)
            {
                throw new DataUnavailableException($"AI drawing file exceeds limit {AiDrawingLimits.MaxFileBytes} bytes.");
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DataUnavailableException("AI drawing file is unreadable.", ex);
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            throw new DataUnavailableException("AI drawing file is empty or corrupt.");
        }

        try
        {
            AiDrawingDocumentState? parsed = JsonSerializer.Deserialize<AiDrawingDocumentState>(json, _jsonOptions);
            if (parsed is null || parsed.Version != AiDrawingLimits.CurrentSchemaVersion)
            {
                throw new DataUnavailableException($"AI drawing file has unsupported schema version {parsed?.Version}.");
            }

            if (parsed.Key != expectedKey)
            {
                throw new DataUnavailableException("AI drawing file key mismatch.");
            }

            ValidateStoredGroups(parsed);
            return parsed;
        }
        catch (JsonException ex)
        {
            throw new DataUnavailableException("AI drawing file contains corrupt JSON and will not be overwritten.", ex);
        }
    }

    // The marker lists only this key's two known file names, never paths supplied by a caller.
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions Compact = new(DrawingDocumentJsonOptions.Create()) { WriteIndented = false };

    private static bool Present(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.Directory) == 0
            ? true : throw new DataUnavailableException($"Expected a regular drawing file: {Path.GetFileName(path)}."); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static string MarkerText(string d, string l, bool hadD, bool hadL)
        => $"{(hadD ? 1 : 0)}|{Path.GetFileName(d)}\n{(hadL ? 1 : 0)}|{Path.GetFileName(l)}\n";

    private static void DurableNew(string path, ReadOnlySpan<byte> bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(true);
    }

    private static AiDrawingAuditEntry ParseAuditLine(string text)
    {
        try
        {
            var item = JsonSerializer.Deserialize<AiDrawingAuditEntry>(text, Compact);
            if (item is null || item.Operation is null || item.ActorChannel is null ||
                item.CreatedBy is null || item.Reason is null || item.TimestampUtc == default ||
                item.BeforeRevision < 0 || item.AfterRevision <= item.BeforeRevision || item.Sequence != item.AfterRevision)
                throw new DataUnavailableException("Existing AI drawing audit contains an invalid event.");
            return item;
        }
        catch (JsonException ex) { throw new DataUnavailableException("Existing AI drawing audit contains corrupt JSON.", ex); }
    }

    private static StreamReader OpenAuditReader(Stream stream)
    {
        Span<byte> preamble=stackalloc byte[3];
        int read=stream.ReadAtLeast(preamble,preamble.Length,throwOnEndOfStream:false);
        if (read!=3 || !preamble.SequenceEqual(Encoding.UTF8.Preamble)) stream.Position=0;
        return new StreamReader(stream,StrictUtf8,detectEncodingFromByteOrderMarks:false);
    }

    private static AiDrawingAuditEntry? CheckAuditBytes(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var reader = OpenAuditReader(input);
            AiDrawingAuditEntry? last = null;
            string? line;
            while ((line = reader.ReadLine()) is not null)
                if (!string.IsNullOrWhiteSpace(line)) last = ParseAuditLine(line);
            return last;
        }
        catch (DecoderFallbackException ex) { throw new DataUnavailableException("Existing AI drawing audit is not UTF-8.", ex); }
    }

    private static void Install(string path, bool existed)
    {
        if (existed) File.Replace(path + ".tmp", path, path + ".bak");
        else File.Move(path + ".tmp", path);
    }

    // In a rollback a .tmp always denotes the as-yet uninstalled (or uninstalled again) candidate.
    // Keeping it until after the marker disappears makes rollback itself restartable.
    private static string? PreviousImage(string path, bool existed)
    {
        bool tmp = Present(path + ".tmp"), bak = Present(path + ".bak"), live = Present(path);
        if (existed && live && (tmp ^ bak)) return bak ? path + ".bak" : path;
        if (!existed && !bak && (tmp ^ live)) return null;
        throw new DataUnavailableException($"Cannot prove the previous state of {Path.GetFileName(path)}; transaction evidence preserved.");
    }

    private static void UndoInstall(string path, bool existed)
    {
        if (Present(path + ".tmp")) return;
        if (existed) File.Replace(path + ".bak", path, path + ".tmp");
        else File.Move(path, path + ".tmp");
    }

    private static byte[] ReadBounded(string path, int limit)
    {
        using var stream = File.OpenRead(path);
        return ReadBounded(stream,limit);
    }

    private static byte[] ReadBounded(FileStream stream,int limit)
    {
        if (stream.Length > limit) throw new DataUnavailableException("Drawing transaction evidence exceeds its byte limit.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private AiDrawingDocumentState CheckDocumentBytes(byte[] bytes, DrawingDocumentKey key)
    {
        try
        {
            ReadOnlySpan<byte> utf8=bytes;
            if (utf8.StartsWith(Encoding.UTF8.Preamble)) utf8=utf8[Encoding.UTF8.Preamble.Length..];
            var value = JsonSerializer.Deserialize<AiDrawingDocumentState>(utf8, _jsonOptions);
            if (value is null || value.Version != AiDrawingLimits.CurrentSchemaVersion || value.Key != key || value.Revision < 0 || value.Contexts is null)
                throw new DataUnavailableException("Invalid AI drawing document version, key or revision.");
            ValidateStoredGroups(value);
            return value;
        }
        catch (JsonException ex) { throw new DataUnavailableException("AI drawing file contains corrupt JSON.", ex); }
    }

    private static void ValidateStoredGroups(AiDrawingDocumentState document)
    {
        foreach(var context in document.Contexts)
            if(AiDrawingGroupGraph.Validate(context.Objects) is {} error)
                throw new DataUnavailableException("Invalid stored group graph: "+error);
    }

    private void Recover(string d, string l, DrawingDocumentKey key)
    {
        try { RecoverCore(d,l,key); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        { throw new DataUnavailableException("Incomplete AI drawing exchange cannot be recovered; evidence preserved.",ex); }
    }

    private void RecoverCore(string d, string l, DrawingDocumentKey key)
    {
        if (Present(d + ".swap"))
        {
            string marker = StrictUtf8.GetString(ReadBounded(d + ".swap", StrictUtf8.GetByteCount(MarkerText(d,l,true,true))));
            bool? hadD = null, hadL = null;
            foreach (bool de in new[]{ false,true }) foreach (bool le in new[]{ false,true })
                if (marker == MarkerText(d,l,de,le)) { hadD=de; hadL=le; }
            if (!hadD.HasValue || !hadL.HasValue) throw new DataUnavailableException("Incomplete or unknown AI drawing swap marker; original evidence preserved.");
            string? oldD = PreviousImage(d,hadD.Value), oldL = PreviousImage(l,hadL.Value);
            if ((oldD is null) != (oldL is null))
                throw new DataUnavailableException("The marker does not identify a consistent prior drawing/audit pair.");
            var prior=oldD is null ? null : CheckDocumentBytes(ReadBounded(oldD,AiDrawingLimits.MaxFileBytes),key);
            var priorAudit=oldL is null ? null : CheckAuditBytes(ReadBounded(oldL,AiDrawingLimits.MaxAuditFileBytes));
            if (priorAudit is not null && priorAudit.AfterRevision > prior!.Revision)
                throw new DataUnavailableException("Prior drawing and audit generations conflict; evidence preserved.");
            using var publication = OpenUnixExchangeDirectory(d,exclusive:true);
            UndoInstall(d, hadD.Value);
            ObserveExchange?.Invoke(ExchangePoint.DocumentRestored);
            UndoInstall(l, hadL.Value);
            File.Delete(d + ".swap");
        }
        else if (Present(d + ".bak") || Present(l + ".bak"))
        {
            // Absence of a marker commits the live pair; it does not prove the provenance of a
            // leftover backup after a process restart. A revision number is not proof of identity.
            throw new DataUnavailableException("Unmarked drawing backup has no recovery provenance; the committed files and backup were preserved.");
        }        if (Present(d+".tmp")) File.Delete(d+".tmp");
        if (Present(l+".tmp")) File.Delete(l+".tmp");
    }

    private AiDrawingWriteResult? WritePair(string d, string l, AiDrawingDocumentState next, IReadOnlyList<AiDrawingAuditEntry> events, CancellationToken ct)
    {
        try { return WritePairCore(d,l,next,events,ct); }
        catch (Exception ex) when (ex is DataUnavailableException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        { return Failed(AiDrawingWriteStatus.Unavailable,next.Revision-1,"DATA_UNAVAILABLE",ex.Message); }
    }

    // Candidate creation and AI lock ownership do not grant this service write access to user drawings.
    internal bool MatchesGroupOwner(DrawingDocumentKey key, SymbolLookupSnapshot? snapshot,GroupAdoptionFileTransaction transaction) =>
        TryResolvePaths(key.Ticker,MonitoringTimeframes.ToCoreTimeFrame(key.Timeframe),snapshot,out var resolved,out var d,out var l) &&
        resolved==key && transaction.MatchesAi(d,l);

    internal async Task<R> WithGroupLocks<R>(DrawingDocumentKey key,SymbolLookupSnapshot? snapshot,
        GroupAdoptionFileTransaction userTransaction,Func<Action,Func<AiDrawingGroupGraph.AdoptionDraft,GroupPair>,R> owner,CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed)!=0,this);
        if(!TryResolvePaths(key.Ticker,MonitoringTimeframes.ToCoreTimeFrame(key.Timeframe),snapshot,out var resolved,out var d,out var l) ||
            resolved!=key || !userTransaction.MatchesAi(d,l))
            throw new InvalidDataException("The isolated AI and user drawing roots do not match.");
        var gate=_inProcessLocks.GetOrAdd(d,static _=>new SemaphoreSlim(1,1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var held=await TryAcquireCrossProcessLockAsync(d+".lock",ct).ConfigureAwait(false);
            if(held is null) throw new IOException("Drawing file is busy.");
            return owner(()=>Recover(d,l,key),draft=>
            {
                var oldDoc=ReadBounded(d,AiDrawingLimits.MaxFileBytes);
                var doc=CheckDocumentBytes(oldDoc,key);
                if(doc.Revision!=draft.Revision) throw new InvalidDataException("The AI group has changed. Reload before adoption.");
                var ctx=doc.Contexts.Single(c=>c.ContextName==draft.Context);
                if(AiDrawingGroupGraph.Validate(ctx.Objects) is {} bad) throw new InvalidDataException(bad);
                var byId=ctx.Objects.ToDictionary(r=>r.ObjectId);
                var order=new List<AiDrawingRecord>();
                void Visit(Guid id)
                {
                    var r=byId[id];
                    if(r.Owner!=DrawingOwnerKind.Ai || r.AdoptionStatus!=AiDrawingAdoptionStatus.Pending) throw new InvalidDataException("Group node is no longer pending.");
                    order.Add(r);
                    if(r.Declaration?.GroupTemplate is not null) foreach(var child in r.Declaration.GroupRecord(id).Children) Visit(child.ChildId);
                }
                Visit(draft.Root);
                if(!order.Select(r=>r.ObjectId).SequenceEqual(draft.Ordered.Select(r=>r.ObjectId)) ||
                    !JsonSerializer.SerializeToUtf8Bytes(order,_jsonOptions).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(draft.Ordered,_jsonOptions)))
                    throw new InvalidDataException("The original AI group declaration changed.");
                long rev=checked(doc.Revision+1);
                var events=new List<AiDrawingAuditEntry>(order.Count);
                foreach(var r in order)
                {
                    Guid user=draft.Ids[r.ObjectId];
                    byId[r.ObjectId]=new(r.ObjectId,r.Owner,r.TypeName,r.Panel,r.CoordinateKind,r.Points,r.StyleAndParameters,r.Evidence,
                        AiDrawingAdoptionStatus.Adopted,user,draft.Utc,r.Declaration);
                    events.Add(new(rev,draft.Utc,"Adopt","GuiUser","User",r.ObjectId,doc.Revision,rev,r.Evidence.IsRetrospective,$"Adopted as user object {user}"));
                }
                var next=doc with {Revision=rev,Contexts=doc.Contexts.Select(c=>c==ctx ? new AiDrawingContextState(c.ContextName,c.Objects.Select(r=>byId[r.ObjectId]).ToArray()):c).ToArray()};
                var error=PreparePair(d,l,next,events,ct,out var document,out var audit,out var oldAudit,out _,out _);
                if(error is not null) throw new InvalidDataException(error.Message);
                return new(GroupAdoptionFileTransaction.Image.For(oldDoc),document,GroupAdoptionFileTransaction.Image.For(oldAudit),audit);
            });
        }
        finally {gate.Release();}
    }
    internal sealed record GroupPair(GroupAdoptionFileTransaction.Image OldD,byte[] D,GroupAdoptionFileTransaction.Image OldL,byte[] L);
    private AiDrawingWriteResult? PreparePair(string d,string l,AiDrawingDocumentState next,IReadOnlyList<AiDrawingAuditEntry> events,CancellationToken ct,
        out byte[] document,out byte[] bytes,out byte[] before,out bool hadD,out bool hadL)
    {
        hadD=false; hadL=false;
        document=Array.Empty<byte>(); bytes=Array.Empty<byte>(); before=Array.Empty<byte>();
        long revision = next.Revision - 1;
        AiDrawingWriteResult Limit(string file) => Failed(AiDrawingWriteStatus.LimitExceeded, revision, "LIMIT_EXCEEDED", $"AI drawing {file} exceeds its independent byte limit.");
        document = JsonSerializer.SerializeToUtf8Bytes(next,_jsonOptions);
        if (document.Length > AiDrawingLimits.MaxFileBytes) return Limit("document");
        hadD=Present(d); hadL=Present(l);
        if (hadL && new FileInfo(l).Length > AiDrawingLimits.MaxAuditFileBytes) return Limit("audit");
        if (hadD != hadL) throw new DataUnavailableException("Drawing document and audit presence disagree; original evidence preserved.");
        before = hadL ? ReadBounded(l,AiDrawingLimits.MaxAuditFileBytes) : Array.Empty<byte>();
        var previousEvent=CheckAuditBytes(before);
        if (previousEvent is not null && previousEvent.AfterRevision > revision)
            throw new DataUnavailableException("Drawing audit is ahead of its document.");
        using var audit = new MemoryStream();
        audit.Write(before);
        if (before.Length>0 && before[^1] != '\n' && before[^1] != '\r') audit.Write(StrictUtf8.GetBytes(Environment.NewLine));
        foreach (var ev in events)
        {
            ct.ThrowIfCancellationRequested();
            audit.Write(JsonSerializer.SerializeToUtf8Bytes(ev,Compact));
            audit.Write(StrictUtf8.GetBytes(Environment.NewLine));
            if (audit.Length>AiDrawingLimits.MaxAuditFileBytes) return Limit("audit");
        }
        bytes=audit.ToArray();
        return null;
    }

    private AiDrawingWriteResult? WritePairCore(string d, string l, AiDrawingDocumentState next, IReadOnlyList<AiDrawingAuditEntry> events, CancellationToken ct)
    {
        var error=PreparePair(d,l,next,events,ct,out var document,out var audit,out _,out bool hadD,out bool hadL);
        if(error is not null) return error;

        Directory.CreateDirectory(Path.GetDirectoryName(l)!);
        try
        {
            ct.ThrowIfCancellationRequested();
            DurableNew(d+".tmp",document);
            DurableNew(l+".tmp",audit);
            BeforeAtomicSwap?.Invoke();
            ct.ThrowIfCancellationRequested();
            var groupGuard = GroupAdoptionFileTransaction.FromAiPath(d, l);
            groupGuard.Guard(() =>
            {
                try
                {
                    groupGuard.EnsureOrdinary();
                    using var publication = OpenUnixExchangeDirectory(d, exclusive: true);
                    DurableNew(d+".swap",StrictUtf8.GetBytes(MarkerText(d,l,hadD,hadL)));
                    ObserveExchange?.Invoke(ExchangePoint.MarkerDurable);
                    Install(d,hadD);
                    ObserveExchange?.Invoke(ExchangePoint.DocumentInstalled);
                    ct.ThrowIfCancellationRequested();
                    Install(l,hadL);
                    ObserveExchange?.Invoke(ExchangePoint.AuditInstalled);
                    ct.ThrowIfCancellationRequested();
                    File.Delete(d+".swap");
                    return true;
                }
                catch
                {
                    Recover(d,l,next.Key);
                    throw;
                }
            }, ct);
        }
        catch
        {
            TryDeleteBestEffort(d+".tmp");
            TryDeleteBestEffort(l+".tmp");
            throw;
        }
        // From this point the pair is committed. Only this lock owner knows the backups'
        // provenance; a post-crash writer must preserve an unmarked backup and stop.
        TryDeleteBestEffort(d+".bak"); TryDeleteBestEffort(l+".bak");
        return null;
    }
    private static void TryDeleteBestEffort(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of temp artifact
        }
    }

    private async Task<FileStream?> TryAcquireCrossProcessLockAsync(string lockPath, CancellationToken cancellationToken)
    {
        string dir = Path.GetDirectoryName(lockPath)!;
        Directory.CreateDirectory(dir);

        long deadlineTicks = Environment.TickCount64 + Math.Max(1, LockTimeoutMs);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
                if (Environment.TickCount64 >= deadlineTicks)
                {
                    return null;
                }

                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private bool TryResolvePaths(
        string symbol,
        TimeFrame timeFrame,
        SymbolLookupSnapshot? snapshot,
        out DrawingDocumentKey key,
        out string aiPath,
        out string auditPath)
    {
        key = default;
        aiPath = string.Empty;
        auditPath = string.Empty;

        if (!MonitoringTimeframes.TryFrom(timeFrame, out TimeframeType timeframeType))
        {
            return false;
        }

        if (AiDrawingFileNames.TryCreate(symbol, timeframeType, snapshot, out string normalizedTicker, out string aiFileName, out string auditFileName) != DrawingFileNameRefusal.None)
        {
            return false;
        }

        if (!AiDrawingFileNames.TryResolveContainedPath(_aiDrawingsDirectory, aiFileName, out aiPath))
        {
            return false;
        }

        string auditRelative = Path.Combine(AiDrawingFileNames.AuditSubfolderName, auditFileName);
        if (!AiDrawingFileNames.TryResolveContainedPath(_aiDrawingsDirectory, auditRelative, out auditPath))
        {
            return false;
        }

        key = new DrawingDocumentKey(normalizedTicker, timeframeType);
        return true;
    }

    private static AiDrawingWriteResult Failed(AiDrawingWriteStatus status, long revision, string errorCode, string message)
        => new(status, revision, Array.Empty<Guid>(), false, errorCode, message);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            foreach (SemaphoreSlim gate in _inProcessLocks.Values)
            {
                gate.Dispose();
            }

            _inProcessLocks.Clear();
        }
    }
}

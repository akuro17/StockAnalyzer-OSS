using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Common;

/// <summary>What a strict save found at the target before it staged anything.</summary>
public enum StrictTargetState
{
    /// <summary>No file: the first save may initialise it.</summary>
    Missing,
    /// <summary>A parseable non-null JSON document.</summary>
    Valid,
    /// <summary>Zero bytes.</summary>
    Empty,
    /// <summary>Only a UTF-8 byte-order mark.</summary>
    BomOnly,
    /// <summary>Only JSON white space.</summary>
    Whitespace,
    /// <summary>The JSON literal <c>null</c>.</summary>
    JsonNull,
    /// <summary>Not parseable as JSON (truncated or damaged).</summary>
    Truncated,
}

/// <summary>Why a strict save did not publish.</summary>
public enum StrictWriteFailure
{
    /// <summary>The existing file is empty, white space, <c>null</c> or truncated; it was not overwritten.</summary>
    TargetUnreadable,
    /// <summary>Sharing/lock violations persisted until the attempts or the deadline ran out.</summary>
    LockedAfterRetries,
    /// <summary>The commit call failed and neither the target nor the temporary file proves what happened; nothing was replayed.</summary>
    AmbiguousCommit,
    /// <summary>Access was denied.</summary>
    AccessDenied,
    /// <summary>Any other I/O failure (missing parent, disk full, replace unsupported, concurrent creation...).</summary>
    Io,
}

/// <summary>How a successful strict save was published.</summary>
public enum StrictWriteOutcome
{
    /// <summary>The commit call returned normally.</summary>
    Published,
    /// <summary>The commit call failed, but the target was verified to hold exactly the new bytes.</summary>
    PublishedAfterVerification,
    /// <summary>Published by a non-atomic move because replace is unsupported; only when explicitly allowed and no backup was required.</summary>
    PublishedDegraded,
}

/// <summary>Result of a successful strict save.</summary>
public readonly record struct StrictWriteResult(StrictWriteOutcome Outcome, int Attempts);

/// <summary>
/// A strict save failed. The message is fixed text: no path, no content and no inner message, so it is safe in release diagnostics.
/// Cancellation is never wrapped (it surfaces as <see cref="OperationCanceledException"/>).
/// </summary>
public sealed class StrictWriteException : IOException
{
    public StrictWriteFailure Failure { get; }
    public StrictTargetState TargetState { get; }
    public int Attempts { get; }

    public StrictWriteException(StrictWriteFailure failure, StrictTargetState targetState, int attempts, Exception? inner = null)
        : base($"Strict save failed: {failure}.", inner)
    {
        Failure = failure;
        TargetState = targetState;
        Attempts = attempts;
    }
}

/// <summary>Options of <see cref="StrictAtomicFile"/>; every member has a production default.</summary>
public sealed class StrictWriteOptions
{
    /// <summary>Keep the replaced file as <c>&lt;file&gt;.bak</c>. A required backup forbids the move fallback.</summary>
    public bool RequireBackup { get; init; }

    /// <summary>Allow a non-atomic move when replace throws <see cref="PlatformNotSupportedException"/>. Ignored when <see cref="RequireBackup"/> is set.</summary>
    public bool AllowDegradedReplace { get; init; }

    /// <summary>Total time the operation may spend waiting between attempts; null means unlimited.</summary>
    public TimeSpan? Deadline { get; init; }

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Returns the jitter multiplier for one wait; clamped to [0.8, 1.2]. Default: uniform random.</summary>
    public Func<double>? JitterFactor { get; init; }

    /// <summary>Waits between attempts. Default: <see cref="Task.Delay(TimeSpan, TimeProvider, CancellationToken)"/> on <see cref="TimeProvider"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task>? DelayAsync { get; init; }

    /// <summary>Preserves a damaged target before refusing to overwrite it. Default: a preserver without a logger (the diagnostics stay redacted).</summary>
    public CorruptFilePreserver? CorruptPreserver { get; init; }

    internal Action<string, string, string?>? ReplaceFile { get; init; }
    internal Action<string, string, bool>? MoveFile { get; init; }
}

/// <summary>
/// Strict, observable replacement of one file, a separate operation next to <see cref="AtomicJsonFile"/> (whose behavior is unchanged).
/// Contract: missing target permits initialisation; an empty, BOM-only, white-space-only, JSON-null or truncated target blocks the overwrite
/// (a copy is preserved first); the content is written to an exclusive sibling temp file, flushed to disk and closed, then published with a
/// no-overwrite move (creation) or <see cref="File.Replace(string, string, string?)"/> (update); there is no move fallback unless explicitly
/// allowed; only confirmed Windows sharing/lock violations (0x80070020 / 0x80070021) are retried, with the D10 schedule; an ambiguous commit is
/// verified and never replayed; cancellation before the commit propagates and a commit that happened is reported as published; only a temp file
/// this call created and did not publish is deleted.
/// </summary>
public static class StrictAtomicFile
{
    public const int MaxAttempts = 5;
    public const int BaseDelayMilliseconds = 20;
    public const double JitterMinimum = 0.8;
    public const double JitterMaximum = 1.2;

    private const int Win32SharingViolation = unchecked((int)0x80070020);
    private const int Win32LockViolation = unchecked((int)0x80070021);
    private const int Utf8Bom0 = 0xEF;
    private const int Utf8Bom1 = 0xBB;
    private const int Utf8Bom2 = 0xBF;

    /// <summary>Wait after failed attempt <paramref name="failedAttempt"/> (1..4): 20 x 2^(k-1) ms times the clamped jitter, rounded to the nearest ms, ties away from zero.</summary>
    public static int DelayMilliseconds(int failedAttempt, double jitterFactor)
    {
        if (failedAttempt < 1 || failedAttempt >= MaxAttempts) throw new ArgumentOutOfRangeException(nameof(failedAttempt));
        double factor = Math.Clamp(jitterFactor, JitterMinimum, JitterMaximum);
        double nominal = BaseDelayMilliseconds * (1 << (failedAttempt - 1));
        return (int)Math.Round(nominal * factor, MidpointRounding.AwayFromZero);
    }

    /// <summary>True only for the Windows sharing (0x80070020) and lock (0x80070021) violations.</summary>
    public static bool IsSharingOrLockViolation(Exception error)
        => OperatingSystem.IsWindows() && error is IOException && error.HResult is Win32SharingViolation or Win32LockViolation;

    /// <summary>Classifies the current content of <paramref name="filePath"/> without modifying anything.</summary>
    public static StrictTargetState InspectTarget(string filePath)
    {
        byte[] data;
        try
        {
            using var stream = AtomicJsonFile.OpenForRead(filePath);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            data = buffer.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return StrictTargetState.Missing;
        }

        if (data.Length == 0) return StrictTargetState.Empty;
        int start = data.Length >= 3 && data[0] == Utf8Bom0 && data[1] == Utf8Bom1 && data[2] == Utf8Bom2 ? 3 : 0;
        var body = new ReadOnlySpan<byte>(data, start, data.Length - start);
        if (body.Length == 0) return StrictTargetState.BomOnly;
        if (IsJsonWhiteSpace(body)) return StrictTargetState.Whitespace;
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            return document.RootElement.ValueKind == JsonValueKind.Null ? StrictTargetState.JsonNull : StrictTargetState.Valid;
        }
        catch (JsonException)
        {
            return StrictTargetState.Truncated;
        }
    }

    private static bool IsJsonWhiteSpace(ReadOnlySpan<byte> body)
    {
        foreach (byte b in body)
        {
            if (b is not (0x20 or 0x09 or 0x0A or 0x0D)) return false;
        }
        return true;
    }

    public static async Task<StrictWriteResult> WriteAllBytesAsync(
        string filePath,
        ReadOnlyMemory<byte> content,
        StrictWriteOptions? options = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path must not be empty.", nameof(filePath));
        options ??= new StrictWriteOptions();
        ct.ThrowIfCancellationRequested();

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        try
        {
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory)) Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Wrap(ex, StrictTargetState.Missing, 0);
        }

        StrictTargetState state;
        try
        {
            state = InspectTarget(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Wrap(ex, StrictTargetState.Missing, 0);
        }

        if (state is not (StrictTargetState.Missing or StrictTargetState.Valid))
        {
            (options.CorruptPreserver ?? new CorruptFilePreserver(timeProvider: options.TimeProvider)).TryPreserve(filePath, out _);
            throw new StrictWriteException(StrictWriteFailure.TargetUnreadable, state, 0);
        }

        long startedAt = options.TimeProvider.GetTimestamp();
        string tempPath = $"{filePath}.{Guid.NewGuid():N}{AtomicJsonFile.TemporarySuffix}";
        bool ownsTemp = false;
        bool published = false;
        int attempt = 0;
        try
        {
            try
            {
                await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, AtomicJsonFile.StreamBufferSize, useAsync: true))
                {
                    ownsTemp = true;
                    await stream.WriteAsync(content, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw Wrap(ex, state, 0);
            }

            while (true)
            {
                attempt++;
                ct.ThrowIfCancellationRequested();
                try
                {
                    var outcome = Commit(tempPath, filePath, state, options);
                    published = true;
                    return new StrictWriteResult(outcome, attempt);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    if (TargetHolds(filePath, content.Span))
                    {
                        published = true;
                        return new StrictWriteResult(StrictWriteOutcome.PublishedAfterVerification, attempt);
                    }

                    if (!File.Exists(tempPath))
                    {
                        // The commit consumed the temp file but the target does not hold the new bytes: never replay.
                        throw new StrictWriteException(StrictWriteFailure.AmbiguousCommit, state, attempt, ex);
                    }

                    if (!IsSharingOrLockViolation(ex))
                    {
                        throw Wrap(ex, state, attempt);
                    }

                    if (attempt >= MaxAttempts)
                    {
                        throw new StrictWriteException(StrictWriteFailure.LockedAfterRetries, state, attempt, ex);
                    }

                    var wait = TimeSpan.FromMilliseconds(DelayMilliseconds(attempt, options.JitterFactor?.Invoke() ?? NextJitter()));
                    if (options.Deadline is { } deadline && deadline - options.TimeProvider.GetElapsedTime(startedAt) <= wait)
                    {
                        throw new StrictWriteException(StrictWriteFailure.LockedAfterRetries, state, attempt, ex);
                    }

                    await (options.DelayAsync is { } delay ? delay(wait, ct) : Task.Delay(wait, options.TimeProvider, ct)).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (ownsTemp && !published) BestEffortFile.TryDelete(tempPath);
        }
    }

    private static double NextJitter() => JitterMinimum + Random.Shared.NextDouble() * (JitterMaximum - JitterMinimum);

    private static StrictWriteOutcome Commit(string tempPath, string filePath, StrictTargetState state, StrictWriteOptions options)
    {
        var move = options.MoveFile ?? ((from, to, overwrite) => File.Move(from, to, overwrite));
        if (state == StrictTargetState.Missing)
        {
            move(tempPath, filePath, false);
            return StrictWriteOutcome.Published;
        }

        var replace = options.ReplaceFile ?? ((source, destination, backup) => File.Replace(source, destination, backup));
        try
        {
            replace(tempPath, filePath, options.RequireBackup ? filePath + AtomicJsonFile.BackupSuffix : null);
            return StrictWriteOutcome.Published;
        }
        catch (PlatformNotSupportedException) when (options.AllowDegradedReplace && !options.RequireBackup)
        {
            move(tempPath, filePath, true);
            return StrictWriteOutcome.PublishedDegraded;
        }
    }

    private static bool TargetHolds(string filePath, ReadOnlySpan<byte> expected)
    {
        try
        {
            using var stream = AtomicJsonFile.OpenForRead(filePath);
            if (stream.Length != expected.Length) return false;
            using var buffer = new MemoryStream(expected.Length);
            stream.CopyTo(buffer);
            return buffer.GetBuffer().AsSpan(0, expected.Length).SequenceEqual(expected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static StrictWriteException Wrap(Exception ex, StrictTargetState state, int attempts)
        => new(ex is UnauthorizedAccessException ? StrictWriteFailure.AccessDenied : StrictWriteFailure.Io, state, attempts, ex);
}

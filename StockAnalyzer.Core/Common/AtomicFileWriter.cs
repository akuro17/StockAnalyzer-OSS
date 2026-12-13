using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Common;

/// <summary>
/// Publishes a finished byte block or stream as a file: the content goes to a temporary file next to the target and replaces the target in
/// one step, so a failure (disk full, cancellation, crash) leaves either the old file or the complete new one, never a half-written
/// file. This is the binary counterpart of <see cref="AtomicJsonFile"/> (SA_ARCHITECTURE_RULES section 3, "Atomic Archive &amp;
/// Binary Export Packaging") and uses the same replace-or-move step (<see cref="AtomicJsonFile.Commit"/>).
/// </summary>
public static class AtomicFileWriter
{
    private const string TemporarySuffix = AtomicJsonFile.TemporarySuffix;
    private const int Win32ErrorFileExists = unchecked((int)0x80070050);
    private const int Win32ErrorAlreadyExists = unchecked((int)0x800700B7);
    private const int UnixErrorExists = 17; // EEXIST

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="filePath"/> atomically. Creates the directory when it is missing,
    /// replaces an existing file without leaving a <c>.bak</c> copy, and removes the temporary file on every failure.
    /// An empty <paramref name="content"/> writes an empty file.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="filePath"/> is null, empty or white space.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled; the target is unchanged.</exception>
    public static Task WriteAllBytesAsync(string filePath, ReadOnlyMemory<byte> content, CancellationToken ct = default)
        => WriteStreamAsync(
            filePath,
            static (stream, token) => Task.CompletedTask,
            ct,
            content);

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="filePath"/> atomically only when <paramref name="filePath"/> does not already exist.
    /// Returns <see langword="true"/> when the file was created, or <see langword="false"/> when an existing file prevented overwrite.
    /// Assumes in-process coordination via <see cref="SerializedPathGate"/>; on POSIX, <c>File.Move(..., overwrite: false)</c> checks existence before <c>rename</c> so cross-process non-overwrite is best-effort.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="filePath"/> is null, empty or white space.</exception>
    /// <exception cref="IOException"><paramref name="filePath"/> is an existing directory or an I/O error other than file-already-exists occurred.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled; the target is unchanged.</exception>
    public static async Task<bool> WriteAllBytesIfNotExistsAsync(string filePath, ReadOnlyMemory<byte> content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path must not be empty.", nameof(filePath));

        ct.ThrowIfCancellationRequested();
        if (Directory.Exists(filePath))
        {
            throw new IOException($"Target path '{filePath}' is an existing directory.");
        }

        if (File.Exists(filePath))
        {
            return false;
        }

        string tempPath = $"{filePath}.{Guid.NewGuid():N}{TemporarySuffix}";
        bool moved = false;
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, AtomicJsonFile.StreamBufferSize, useAsync: true))
            {
                await stream.WriteAsync(content, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            try
            {
                File.Move(tempPath, filePath, overwrite: false);
                moved = true;
                return true;
            }
            catch (IOException ex) when (IsAlreadyExists(ex) && !Directory.Exists(filePath))
            {
                return false;
            }
        }
        finally
        {
            if (!moved && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* Ignore cleanup errors */ }
            }
        }
    }

    private static bool IsAlreadyExists(IOException ex)
        => OperatingSystem.IsWindows()
            ? ex.HResult is Win32ErrorAlreadyExists or Win32ErrorFileExists
            : ex.HResult == UnixErrorExists;

    /// <summary>
    /// Streams content written by <paramref name="writeAsync"/> to a sibling temporary file and atomically replaces <paramref name="filePath"/>.
    /// </summary>
    public static async Task WriteStreamAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(writeAsync);
        await WriteStreamCoreAsync(filePath, writeAsync, ReadOnlyMemory<byte>.Empty, hasMemoryPayload: false, ct).ConfigureAwait(false);
    }

    private static Task WriteStreamAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> _,
        CancellationToken ct,
        ReadOnlyMemory<byte> content)
        => WriteStreamCoreAsync(filePath, null, content, hasMemoryPayload: true, ct);

    private static async Task WriteStreamCoreAsync(
        string filePath,
        Func<Stream, CancellationToken, Task>? writeAsync,
        ReadOnlyMemory<byte> content,
        bool hasMemoryPayload,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path must not be empty.", nameof(filePath));

        string tempPath = $"{filePath}.{Guid.NewGuid():N}{TemporarySuffix}";
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, AtomicJsonFile.StreamBufferSize, useAsync: true))
            {
                if (hasMemoryPayload)
                {
                    await stream.WriteAsync(content, ct).ConfigureAwait(false);
                }
                else
                {
                    await writeAsync!(stream, ct).ConfigureAwait(false);
                }

                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            AtomicJsonFile.Commit(tempPath, filePath, backupPath: null, File.Replace);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* Ignore cleanup errors */ }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Execution;

/// <summary>
/// Allowlisted durable audit record emitted before any MCP execution worker, probe, or ONNX inference runs.
/// Carries only fixed/opaque metadata: never arguments, tokens, real paths, account names, or configuration values.
/// </summary>
public sealed record ExecutionAdmissionAuditRecord(
    DateTimeOffset Utc,
    string PrincipalId,
    string OperationId,
    string Platform,
    string Policy,
    string Reason,
    string Result);

/// <summary>Raised when durable execution admission auditing cannot be initialized, rotated, written, or flushed.</summary>
public sealed class ExecutionAuditException : IOException
{
    public ExecutionAuditException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

public interface IExecutionAdmissionAuditLog
{
    /// <summary>Appends one allowlisted record and synchronously flushes it to disk before returning.</summary>
    void RecordAndFlush(ExecutionAdmissionAuditRecord record);
}

/// <summary>
/// Append-only, flush-acknowledged JSONL audit sink for MCP execution admission.
/// Default path: <c>LocalApplicationData/StockAnalyzer/audit/mcp_execution.jsonl</c>; admin override must reject <c>Data/</c>,
/// OS temp, and symlinks/ReparsePoints. Rotates sequentially at 10 MiB up to 100 MiB total (10 files); fails closed on saturation or any I/O failure.
/// </summary>
public sealed class ExecutionAdmissionAuditLog : IExecutionAdmissionAuditLog, IDisposable
{
    public const string DefaultFolderName = "audit";
    public const string DefaultFileName = "mcp_execution.jsonl";
    public const long DefaultMaxFileBytes = 10L * 1024 * 1024;
    public const long DefaultMaxTotalBytes = 100L * 1024 * 1024;
    public const int DefaultMaxFiles = 10;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly string _directory;
    private readonly string _stem;
    private readonly string _extension;
    private readonly long _maxFileBytes;
    private readonly long _maxTotalBytes;
    private readonly int _maxFiles;
    private readonly bool _allowTempForTests;
    private readonly Action<FileStream>? _flushOverride;

    private FileStream? _stream;
    private Exception? _stickyFailure;
    private bool _disposed;

    public ExecutionAdmissionAuditLog(string? explicitPath = null)
        : this(
            explicitPath ?? ResolveDefaultPath(),
            DefaultMaxFileBytes,
            DefaultMaxTotalBytes,
            DefaultMaxFiles,
            allowTempForTests: false,
            flushOverride: null)
    {
    }

    internal ExecutionAdmissionAuditLog(
        string filePath,
        long maxFileBytes = DefaultMaxFileBytes,
        long maxTotalBytes = DefaultMaxTotalBytes,
        int maxFiles = DefaultMaxFiles,
        bool allowTempForTests = false,
        Action<FileStream>? flushOverride = null)
    {
        if (maxFileBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxFileBytes));
        if (maxTotalBytes < maxFileBytes) throw new ArgumentOutOfRangeException(nameof(maxTotalBytes));
        if (maxFiles < 1) throw new ArgumentOutOfRangeException(nameof(maxFiles));

        ValidateAuditPath(filePath, allowTempForTests);

        _filePath = Path.GetFullPath(filePath);
        _directory = Path.GetDirectoryName(_filePath)!;
        _stem = Path.GetFileNameWithoutExtension(_filePath);
        _extension = Path.GetExtension(_filePath);
        _maxFileBytes = maxFileBytes;
        _maxTotalBytes = maxTotalBytes;
        _maxFiles = maxFiles;
        _allowTempForTests = allowTempForTests;
        _flushOverride = flushOverride;
    }

    public string FilePath => _filePath;

    public static string ResolveDefaultPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new ExecutionAuditException("LocalApplicationData folder is unavailable for execution admission audit.");
        }

        return Path.Combine(localAppData, PathDiscovery.TempFolderName, DefaultFolderName, DefaultFileName);
    }

    public static void ValidateAuditPath(string? filePath, bool allowTempDirectory = false)
    {
        if (string.IsNullOrWhiteSpace(filePath)
            || !string.Equals(filePath, filePath.Trim(), StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(filePath)
            || filePath.EndsWith(Path.DirectorySeparatorChar)
            || filePath.EndsWith(Path.AltDirectorySeparatorChar))
        {
            throw new ExecutionAuditException("Execution audit path must be a trimmed, fully qualified file path.");
        }

        string fullPath = Path.GetFullPath(filePath);
        if (Directory.Exists(fullPath))
        {
            throw new ExecutionAuditException("Execution audit path must not reference an existing directory.");
        }

        // Reject Data/ roots (never mutate or store audit files under Data/).
        RejectIfInsideRoot(fullPath, PathDiscovery.ResolveDataPathWithoutCreating(null, "Data"), "Data directory");
        RejectIfInsideRoot(fullPath, Path.Combine(AppContext.BaseDirectory, "Data"), "application Data directory");

        // Reject OS temporary folder (ephemeral startup cleanup / shared temp risk).
        if (!allowTempDirectory)
        {
            RejectIfInsideRoot(fullPath, Path.GetTempPath(), "OS temporary directory");
        }

        RejectReparsePointsInChain(fullPath);
    }

    public void RecordAndFlush(ExecutionAdmissionAuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        ValidateRecord(record);

        byte[] lineBytes = SerializeLine(record);
        if (lineBytes.Length > _maxFileBytes)
        {
            throw new ExecutionAuditException("Serialized audit record exceeds single-file limit.");
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stickyFailure is not null)
            {
                throw new ExecutionAuditException("Execution admission audit sink is stopped after a prior failure.", _stickyFailure);
            }

            try
            {
                ValidateAuditPath(_filePath, _allowTempForTests);
                Directory.CreateDirectory(_directory);
                RejectReparsePointsInChain(_filePath);

                EnsureOpenAndWithinCapacity(lineBytes.Length);

                _stream!.Write(lineBytes, 0, lineBytes.Length);
                if (_flushOverride is not null)
                {
                    _flushOverride(_stream);
                }
                else
                {
                    _stream.Flush(flushToDisk: true);
                }
            }
            catch (Exception ex)
            {
                _stickyFailure = ex;
                CloseStreamQuietly();
                if (ex is ExecutionAuditException auditEx)
                {
                    throw auditEx;
                }

                throw new ExecutionAuditException("Execution admission audit write or flush failed.", ex);
            }
        }
    }

    private void EnsureOpenAndWithinCapacity(int nextLineBytes)
    {
        List<string> archives = EnumerateArchives();
        bool activeExists = File.Exists(_filePath);
        int activeFileCount = activeExists ? 1 : 0;
        if ((activeFileCount == 0 && archives.Count >= _maxFiles) || archives.Count + activeFileCount > _maxFiles)
        {
            throw new ExecutionAuditException("Execution audit retention file limit reached; refusing further execution.");
        }

        long archivedBytes = archives.Sum(p => new FileInfo(p).Length);
        long currentBytes = _stream is not null ? _stream.Length : (activeExists ? new FileInfo(_filePath).Length : 0L);

        if (currentBytes + nextLineBytes > _maxFileBytes)
        {
            if (archives.Count + 1 >= _maxFiles)
            {
                throw new ExecutionAuditException("Execution audit retention file limit reached; refusing further execution.");
            }

            long totalAfterRotation = checked(archivedBytes + currentBytes + nextLineBytes);
            if (totalAfterRotation > _maxTotalBytes)
            {
                throw new ExecutionAuditException("Execution audit retention byte limit reached; refusing further execution.");
            }

            CloseStreamQuietly();
            int nextIndex = NextArchiveIndex(archives);
            string archivePath = Path.Combine(_directory, $"{_stem}.{nextIndex:D3}{_extension}");
            File.Move(_filePath, archivePath, overwrite: false);
            currentBytes = 0L;
            archivedBytes += new FileInfo(archivePath).Length;
        }

        long totalBytes = checked(archivedBytes + currentBytes + nextLineBytes);
        if (totalBytes > _maxTotalBytes)
        {
            throw new ExecutionAuditException("Execution audit retention byte limit reached; refusing further execution.");
        }

        _stream ??= new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, useAsync: false);
    }

    private List<string> EnumerateArchives()
    {
        if (!Directory.Exists(_directory))
        {
            return new List<string>();
        }

        string pattern = $"{_stem}.*{_extension}";
        var archives = new List<string>();
        foreach (string candidate in Directory.EnumerateFiles(_directory, pattern))
        {
            if (string.Equals(Path.GetFullPath(candidate), _filePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryParseArchiveIndex(Path.GetFileName(candidate), out _))
            {
                archives.Add(candidate);
            }
        }

        return archives;
    }

    private int NextArchiveIndex(List<string> archives)
    {
        int max = 0;
        foreach (string path in archives)
        {
            if (TryParseArchiveIndex(Path.GetFileName(path), out int index) && index > max)
            {
                max = index;
            }
        }

        return max + 1;
    }

    private bool TryParseArchiveIndex(string fileName, out int index)
    {
        index = 0;
        string prefix = _stem + ".";
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(_extension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string middle = fileName.Substring(prefix.Length, fileName.Length - prefix.Length - _extension.Length);
        return middle.Length > 0
            && middle.All(char.IsAsciiDigit)
            && int.TryParse(middle, NumberStyles.None, CultureInfo.InvariantCulture, out index)
            && index >= 1;
    }

    private static void ValidateRecord(ExecutionAdmissionAuditRecord record)
    {
        ValidateField(record.PrincipalId, nameof(record.PrincipalId));
        ValidateField(record.OperationId, nameof(record.OperationId));
        ValidateField(record.Platform, nameof(record.Platform));
        ValidateField(record.Policy, nameof(record.Policy));
        ValidateField(record.Reason, nameof(record.Reason));
        ValidateField(record.Result, nameof(record.Result));
    }

    private static void ValidateField(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Audit field '{name}' must not be blank.", name);
        }

        foreach (char c in value)
        {
            if (char.IsControl(c))
            {
                throw new ArgumentException($"Audit field '{name}' must not contain control characters.", name);
            }
        }
    }

    private static byte[] SerializeLine(ExecutionAdmissionAuditRecord record)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("utc", record.Utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("principalId", record.PrincipalId);
            writer.WriteString("operationId", record.OperationId);
            writer.WriteString("platform", record.Platform);
            writer.WriteString("policy", record.Policy);
            writer.WriteString("reason", record.Reason);
            writer.WriteString("result", record.Result);
            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    private static void RejectIfInsideRoot(string fullPath, string? rootCandidate, string label)
    {
        if (string.IsNullOrWhiteSpace(rootCandidate))
        {
            return;
        }

        string root = Path.GetFullPath(rootCandidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(fullPath, root, comparison)
            || fullPath.StartsWith(root + Path.DirectorySeparatorChar, comparison))
        {
            throw new ExecutionAuditException($"Execution audit path must not reside inside {label}.");
        }
    }

    internal static void RejectReparsePointsInChain(string fullPath)
    {
        if (PathDiscovery.HasReparsePointOrSymlinkInChain(fullPath))
        {
            throw new ExecutionAuditException("Execution audit path must not traverse symbolic links or reparse points.");
        }
    }

    private void CloseStreamQuietly()
    {
        try { _stream?.Dispose(); } catch { }
        _stream = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            CloseStreamQuietly();
        }
    }
}

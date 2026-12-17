using System;
using System.Threading;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Singleton state tracking whether the Notes subsystem has entered degraded read-only mode
/// (e.g. when opening a future schema version or after an unrecoverable migration failure).
/// </summary>
public interface INoteSchemaState
{
    /// <summary>True when Notes writes and background external polling must be suspended.</summary>
    bool IsDegradedReadOnly { get; }

    /// <summary>Diagnostic reason explaining why degraded read-only mode was entered.</summary>
    string? DegradedReason { get; }

    /// <summary>Transitions the Notes subsystem into degraded read-only mode.</summary>
    void MarkDegradedReadOnly(string reason);
}

/// <summary>
/// Thread-safe default implementation of <see cref="INoteSchemaState"/>.
/// Preserves the first captured degradation reason under concurrent calls.
/// </summary>
public sealed class NoteSchemaState : INoteSchemaState
{
    private volatile bool _isDegradedReadOnly;
    private string? _degradedReason;

    public bool IsDegradedReadOnly => _isDegradedReadOnly;

    public string? DegradedReason => Volatile.Read(ref _degradedReason);

    public void MarkDegradedReadOnly(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        Interlocked.CompareExchange(ref _degradedReason, reason, null);
        _isDegradedReadOnly = true;
    }
}

/// <summary>
/// Thrown when the Notes database reports a schema version newer than this binary supports.
/// </summary>
public sealed class NoteSchemaUnsupportedException : InvalidOperationException
{
    public long DetectedVersion { get; }

    public long SupportedVersion { get; }

    public NoteSchemaUnsupportedException(long detectedVersion, long supportedVersion)
        : base($"Notes database schema version {detectedVersion} is newer than supported version {supportedVersion}.")
    {
        DetectedVersion = detectedVersion;
        SupportedVersion = supportedVersion;
    }
}

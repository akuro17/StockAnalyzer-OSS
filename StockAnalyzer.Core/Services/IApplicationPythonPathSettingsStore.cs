using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services;

/// <summary>A read receipt, not a mutable copy of the configuration document.</summary>
public sealed record ApplicationPythonPathSnapshot(string? PythonPath, bool Exists, string Version,
    DateTime? CreationUtc = null, DateTime? LastWriteUtc = null, UnixFileMode? UnixMode = null,
    bool IsExplicitNull = false);

public interface IApplicationPythonPathSettingsStore
{
    ApplicationPythonPathSnapshot Read();
    Task<ApplicationPythonPathSnapshot> SaveAsync(string? path, ApplicationPythonPathSnapshot expected, CancellationToken ct = default);
}

public enum PythonPathSettingsFailure { InvalidPath, InvalidDocument, Conflict }

public sealed class PythonPathSettingsException(PythonPathSettingsFailure failure, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public PythonPathSettingsFailure Failure { get; } = failure;
}

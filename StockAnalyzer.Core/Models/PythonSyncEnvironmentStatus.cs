using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Models;

/// <summary>
/// Outcome of checking whether the Python interpreter and required packages for market data sync are ready.
/// </summary>
public enum PythonSyncEnvironmentState
{
    Ready,
    ConfiguredPythonPathInvalid,
    PythonExecutableMissing,
    MissingRequiredPackages,
    ProbeTimedOut,
    ProbeFailed
}

/// <summary>
/// Platform-agnostic diagnostic snapshot produced by pre-sync Python environment validation.
/// </summary>
public sealed record PythonSyncEnvironmentStatus(
    PythonSyncEnvironmentState State,
    string? ResolvedExecutablePath,
    string? ConfiguredPythonPath,
    IReadOnlyList<string> MissingPackages,
    string DiagnosticMessage)
{
    public bool IsReady => State == PythonSyncEnvironmentState.Ready;

    public static PythonSyncEnvironmentStatus Ready(string? executablePath = null) =>
        new(PythonSyncEnvironmentState.Ready, executablePath, null, Array.Empty<string>(), string.Empty);
}

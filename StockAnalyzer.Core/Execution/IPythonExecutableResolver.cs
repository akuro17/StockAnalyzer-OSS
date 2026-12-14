using System;
using System.IO;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Execution;

/// <summary>
/// Locates an installed Python interpreter without installing or initialising anything. A caller that must not provoke a Python setup (the
/// sandboxed execution gateway) uses it instead of <c>IPythonService.ResolvePythonExecutablePathAsync</c>.
/// </summary>
public interface IPythonExecutableResolver
{
    /// <summary>True when the interpreter named by the settings is the only candidate.</summary>
    bool UsesConfiguredPath => false;

    /// <summary>True and the interpreter's path when one is installed; false (never an exception) otherwise.</summary>
    bool TryResolve(out string executablePath);
}

/// <summary>The embedded interpreter the application installs (<see cref="PythonInterpreterLocator.TryResolveExecutable"/>).</summary>
public sealed class EmbeddedPythonExecutableResolver : IPythonExecutableResolver
{
    public bool TryResolve(out string executablePath) => PythonInterpreterLocator.TryResolveExecutable(out executablePath);
}

/// <summary>
/// The interpreter set in <see cref="PythonSettings.PythonPath"/>; <paramref name="fallback"/> only while that setting is blank. A set path that cannot be
/// used is never replaced by another interpreter.
/// </summary>
public sealed class ConfiguredPythonExecutableResolver(IOptions<PythonSettings> options, IPythonExecutableResolver fallback) : IPythonExecutableResolver
{
    public bool UsesConfiguredPath => !string.IsNullOrWhiteSpace(options.Value.PythonPath);

    public bool TryResolve(out string executablePath)
    {
        if (!UsesConfiguredPath)
        {
            return fallback.TryResolve(out executablePath);
        }

        string configured = options.Value.PythonPath!;
        bool usable = IsValidConfiguredPath(configured);
        executablePath = usable ? configured : string.Empty;
        return usable;
    }

    /// <summary>
    /// Single source of truth validating that a configured <c>Python:PythonPath</c> has no leading or
    /// trailing whitespace, is fully qualified (<see cref="Path.IsPathFullyQualified(string)"/>), and
    /// exists on disk.
    /// </summary>
    public static bool IsValidConfiguredPath(string? configuredPath, Func<string, bool>? fileExists = null)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return false;
        }

        // The Trim comparison is needed because Windows File.Exists accepts a trailing space or dot.
        Func<string, bool> exists = fileExists ?? File.Exists;
        return string.Equals(configuredPath, configuredPath.Trim(), StringComparison.Ordinal)
            && Path.IsPathFullyQualified(configuredPath)
            && exists(configuredPath);
    }
}

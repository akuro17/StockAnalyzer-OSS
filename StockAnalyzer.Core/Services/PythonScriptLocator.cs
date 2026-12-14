using System;
using System.IO;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Resolves the on-disk location of a script under <c>StockAnalyzer.Python/</c>, tolerating the
/// different working directories of a dev run (repo checkout), a published build (Python sources
/// copied beside the executable) and the test host.
/// </summary>
/// <remarks>
/// Extracted from two byte-identical resolution blocks previously inlined in
/// <see cref="PythonService"/> so a second caller — the training-orchestrator launcher — shares
/// exactly one search strategy. The behavior is unchanged: try
/// <see cref="PathDiscovery.ResolveFilePath(string?, string)"/> first, then walk up from the app
/// base directory looking for <c>&lt;dir&gt;/StockAnalyzer.Python/&lt;script&gt;</c>.
/// </remarks>
public static class PythonScriptLocator
{
    /// <summary>Folder, relative to the solution root, that holds the Python sources.</summary>
    public const string PythonRootFolderName = "StockAnalyzer.Python";

    /// <summary>
    /// Attempts to locate the <see cref="PythonRootFolderName"/> directory starting from
    /// <see cref="PathDiscovery"/> or <see cref="AppDomain.CurrentDomain.BaseDirectory"/> without throwing.
    /// </summary>
    internal static bool TryResolvePythonRoot(out string pythonRootPath)
    {
        try
        {
            var discovered = PathDiscovery.ResolveFilePath(null, PythonRootFolderName);
            if (Directory.Exists(discovered))
            {
                pythonRootPath = discovered;
                return true;
            }
        }
        catch
        {
            // Non-throwing contract: fall back to walking ancestors from BaseDirectory.
        }

        return TryResolvePythonRoot(AppDomain.CurrentDomain.BaseDirectory, out pythonRootPath);
    }

    /// <summary>
    /// Attempts to locate the <see cref="PythonRootFolderName"/> directory by walking ancestors from
    /// <paramref name="baseDirectory"/> without throwing. Returns <c>false</c> on null/blank input or error.
    /// </summary>
    internal static bool TryResolvePythonRoot(string? baseDirectory, out string pythonRootPath)
    {
        pythonRootPath = string.Empty;
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return false;
        }

        try
        {
            var current = Path.GetFullPath(baseDirectory);
            while (!string.IsNullOrEmpty(current))
            {
                var candidate = Path.Combine(current, PythonRootFolderName);
                if (Directory.Exists(candidate))
                {
                    pythonRootPath = candidate;
                    return true;
                }

                var parent = Directory.GetParent(current);
                if (parent == null)
                {
                    break;
                }

                current = parent.FullName;
            }
        }
        catch
        {
            pythonRootPath = string.Empty;
            return false;
        }

        return false;
    }

    /// <summary>
    /// Returns the absolute path of the script named by <paramref name="relativeScriptPath"/>
    /// (relative to <see cref="PythonRootFolderName"/>, e.g. <c>update_pipeline.py</c> or
    /// <c>training/run_training.py</c>).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="relativeScriptPath"/> is null or blank.</exception>
    /// <exception cref="FileNotFoundException">No candidate path exists on disk.</exception>
    public static string Resolve(string relativeScriptPath)
    {
        if (string.IsNullOrWhiteSpace(relativeScriptPath))
        {
            throw new ArgumentException("Script path must be provided.", nameof(relativeScriptPath));
        }

        var normalized = relativeScriptPath.Replace('\\', '/').TrimStart('/');
        var resolved = PathDiscovery.ResolveFilePath(null, $"{PythonRootFolderName}/{normalized}");

        if (!File.Exists(resolved))
        {
            var current = AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(current))
            {
                var candidate = Path.Combine(current, PythonRootFolderName, normalized);
                if (File.Exists(candidate))
                {
                    resolved = candidate;
                    break;
                }

                var parent = Directory.GetParent(current);
                if (parent == null)
                {
                    break;
                }

                current = parent.FullName;
            }
        }

        if (!File.Exists(resolved))
        {
            throw new FileNotFoundException($"Python script not found: {resolved}");
        }

        return resolved;
    }
}

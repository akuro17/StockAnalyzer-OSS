using System;
using System.IO;
using System.Runtime.InteropServices;

namespace StockAnalyzer.Core.Services
{
    /// <summary>
    /// Resolves the absolute path of the pinned embedded CPython interpreter <b>without triggering
    /// installation</b>. Shared by components that only need to read the local environment (currently
    /// <see cref="PythonEnvironmentInspector"/>). The interpreter is looked up only in the exact folder
    /// <see cref="PythonEmbeddedDistribution.FolderName"/> (see <see cref="PythonEmbeddedInstaller"/>).
    /// </summary>
    public static class PythonInterpreterLocator
    {
        /// <summary>Platform-specific interpreter file name.</summary>
        public static string ExecutableName =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "python.exe" : "python3";

        /// <summary>
        /// Attempts to locate the interpreter executable. On Windows, checks only the pinned embedded
        /// folder (never falling back to other Python installations). On non-Windows platforms where the
        /// embedded bundle is not installed, searches:
        /// 1) embedded CPython (<c>python3</c>),
        /// 2) active <c>VIRTUAL_ENV</c> (<c>bin/python3</c>, <c>bin/python</c>),
        /// 3) bundled <c>StockAnalyzer.Python/.venv</c> (<c>bin/python</c>, <c>bin/python3</c>),
        /// 4) <c>PATH</c> (<c>python3</c>).
        /// </summary>
        public static bool TryResolveExecutable(out string executablePath)
            => TryResolveExecutableCore(
                isWindows: RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
                resolveEmbeddedExecutable: PythonEmbeddedInstaller.ExecutablePath,
                getEnvironmentVariable: Environment.GetEnvironmentVariable,
                tryResolveBundledPythonRoot: static () =>
                    PythonScriptLocator.TryResolvePythonRoot(out var root) ? root : null,
                fileExists: File.Exists,
                out executablePath);

        internal static bool TryResolveExecutableCore(
            bool isWindows,
            Func<string, string?> resolveEmbeddedExecutable,
            Func<string, string?> getEnvironmentVariable,
            Func<string?> tryResolveBundledPythonRoot,
            Func<string, bool> fileExists,
            out string executablePath)
        {
            executablePath = string.Empty;
            string embeddedExeName = isWindows ? "python.exe" : "python3";

            // 1. Pinned embedded CPython (Windows and non-Windows).
            try
            {
                var embeddedCandidate = resolveEmbeddedExecutable(embeddedExeName);
                if (TryAcceptCandidate(embeddedCandidate, fileExists, out executablePath))
                {
                    return true;
                }
            }
            catch
            {
                if (isWindows)
                {
                    return false;
                }
            }

            if (isWindows)
            {
                return false;
            }

            // 2. Active VIRTUAL_ENV (bin/python3 -> bin/python).
            var virtualEnv = getEnvironmentVariable("VIRTUAL_ENV");
            if (!string.IsNullOrWhiteSpace(virtualEnv))
            {
                try
                {
                    var trimmedVenv = virtualEnv.Trim();
                    if (TryAcceptCandidate(Path.Combine(trimmedVenv, "bin", "python3"), fileExists, out executablePath) ||
                        TryAcceptCandidate(Path.Combine(trimmedVenv, "bin", "python"), fileExists, out executablePath))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Skip malformed VIRTUAL_ENV entries.
                }
            }

            // 3. Bundled StockAnalyzer.Python/.venv (bin/python -> bin/python3).
            try
            {
                var pythonRoot = tryResolveBundledPythonRoot();
                if (!string.IsNullOrWhiteSpace(pythonRoot))
                {
                    var venvBin = Path.Combine(pythonRoot.Trim(), ".venv", "bin");
                    if (TryAcceptCandidate(Path.Combine(venvBin, "python"), fileExists, out executablePath) ||
                        TryAcceptCandidate(Path.Combine(venvBin, "python3"), fileExists, out executablePath))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Skip inaccessible or malformed bundled root paths.
            }

            // 4. PATH directories (python3).
            var pathVar = getEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathVar))
            {
                foreach (var rawDir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var dir = rawDir.Trim();
                    if (dir.Length == 0) continue;

                    if (TryAcceptCandidate(Path.Combine(dir, "python3"), fileExists, out executablePath))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryAcceptCandidate(string? rawCandidate, Func<string, bool> fileExists, out string resolvedPath)
        {
            resolvedPath = string.Empty;
            if (string.IsNullOrWhiteSpace(rawCandidate))
            {
                return false;
            }

            try
            {
                var full = Path.GetFullPath(rawCandidate);
                if (Path.IsPathFullyQualified(full) && fileExists(full))
                {
                    resolvedPath = full;
                    return true;
                }
            }
            catch
            {
                // Skip malformed paths or invalid characters.
            }

            return false;
        }
    }
}

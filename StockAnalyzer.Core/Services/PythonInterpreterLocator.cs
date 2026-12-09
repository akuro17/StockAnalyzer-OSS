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
        /// embedded bundle is not installed, resolves an existing <c>python3</c> binary from the active
        /// virtual environment or <c>PATH</c> as a fully-qualified path.
        /// </summary>
        public static bool TryResolveExecutable(out string executablePath)
        {
            executablePath = string.Empty;

            try
            {
                var embeddedCandidate = PythonEmbeddedInstaller.ExecutablePath(ExecutableName);
                if (File.Exists(embeddedCandidate))
                {
                    executablePath = embeddedCandidate;
                    return true;
                }
            }
            catch
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    return false;
                }
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return false;
            }

            var virtualEnv = Environment.GetEnvironmentVariable("VIRTUAL_ENV");
            if (!string.IsNullOrWhiteSpace(virtualEnv))
            {
                var venvCandidate = Path.Combine(virtualEnv.Trim(), "bin", ExecutableName);
                if (File.Exists(venvCandidate))
                {
                    executablePath = Path.GetFullPath(venvCandidate);
                    return true;
                }
            }

            var pathVar = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathVar))
            {
                foreach (var rawDir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var dir = rawDir.Trim();
                    if (dir.Length == 0) continue;

                    try
                    {
                        var candidate = Path.Combine(dir, ExecutableName);
                        if (File.Exists(candidate))
                        {
                            executablePath = Path.GetFullPath(candidate);
                            return true;
                        }
                    }
                    catch
                    {
                        // Skip malformed PATH entries.
                    }
                }
            }

            return false;
        }
    }
}

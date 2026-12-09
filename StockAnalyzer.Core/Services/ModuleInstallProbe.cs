using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services
{
    /// <summary>Result of an import check of an installed package.</summary>
    internal enum ModuleInstallState
    {
        /// <summary>The import succeeded.</summary>
        Installed,

        /// <summary>The import ran and failed (non-zero exit): treated as not installed.</summary>
        Missing,

        /// <summary>The check could not be run (for example the process could not start).</summary>
        Failed,

        /// <summary>The import did not finish within the time limit.</summary>
        TimedOut
    }

    /// <summary>
    /// Runs an import check and classifies the outcome. A check that timed out or failed says nothing about whether the
    /// package is installed, so it must not lead to an install or upgrade (that would replace a newer version with the pin).
    /// </summary>
    internal static class ModuleInstallProbe
    {
        /// <summary>Maps the outcome of a finished or aborted check to its state.</summary>
        public static ModuleInstallState Classify(bool startFailed, bool timedOut, int? exitCode)
        {
            if (timedOut) return ModuleInstallState.TimedOut;
            if (startFailed || exitCode is null) return ModuleInstallState.Failed;
            return exitCode == 0 ? ModuleInstallState.Installed : ModuleInstallState.Missing;
        }

        /// <summary>True when the state tells whether the package is installed, so the install step may decide.</summary>
        public static bool IsConclusive(ModuleInstallState state)
            => state is ModuleInstallState.Installed or ModuleInstallState.Missing;

        private const string BatchProbeScript = """
            import importlib.util, json, sys
            result = {}
            for name in sys.argv[1:]:
                try:
                    result[name] = importlib.util.find_spec(name) is not None
                except Exception:
                    result[name] = False
            print(json.dumps(result))
            """;

        /// <summary>Maps a finished or aborted batch probe run to per-module states (missing/unparseable entries fail closed).</summary>
        public static IReadOnlyDictionary<string, ModuleInstallState> ClassifyBatch(
            IReadOnlyList<string> importNames,
            bool startFailed,
            bool timedOut,
            int? exitCode,
            string? output)
        {
            var results = new Dictionary<string, ModuleInstallState>(StringComparer.Ordinal);
            if (importNames == null || importNames.Count == 0)
            {
                return results;
            }

            if (timedOut)
            {
                foreach (var name in importNames) results[name] = ModuleInstallState.TimedOut;
                return results;
            }

            if (startFailed || exitCode is null || exitCode != 0 || string.IsNullOrWhiteSpace(output))
            {
                foreach (var name in importNames) results[name] = ModuleInstallState.Failed;
                return results;
            }

            try
            {
                using var doc = JsonDocument.Parse(output.Trim());
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    foreach (var name in importNames) results[name] = ModuleInstallState.Failed;
                    return results;
                }

                foreach (var name in importNames)
                {
                    if (doc.RootElement.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        results[name] = prop.GetBoolean() ? ModuleInstallState.Installed : ModuleInstallState.Missing;
                    }
                    else
                    {
                        results[name] = ModuleInstallState.Failed;
                    }
                }
            }
            catch (JsonException)
            {
                foreach (var name in importNames) results[name] = ModuleInstallState.Failed;
            }

            return results;
        }

        /// <summary>
        /// Checks all <paramref name="importNames"/> in one interpreter process via <c>importlib.util.find_spec</c>.
        /// Only the internal timeout produces <see cref="ModuleInstallState.TimedOut"/>; caller cancellation propagates.
        /// </summary>
        public static async Task<IReadOnlyDictionary<string, ModuleInstallState>> RunBatchAsync(
            string fileName,
            IReadOnlyList<string> importNames,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            if (importNames == null || importNames.Count == 0)
            {
                return new Dictionary<string, ModuleInstallState>(StringComparer.Ordinal);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("-");
            for (int i = 0; i < importNames.Count; i++)
            {
                startInfo.ArgumentList.Add(importNames[i]);
            }

            try
            {
                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    return ClassifyBatch(importNames, startFailed: true, timedOut: false, exitCode: null, output: null);
                }

                using var cts = new CancellationTokenSource(timeout);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, cts.Token);
                try
                {
                    var stdoutTask = ProbeOutput.ReadBoundedAsync(process.StandardOutput, ProbeOutputLimits.BatchModuleProbeKeptChars, linkedCts.Token);
                    var stderrTask = ProbeOutput.ReadBoundedAsync(process.StandardError, ProbeOutput.KeepNothing, linkedCts.Token);

                    await process.StandardInput.WriteAsync(BatchProbeScript.AsMemory(), linkedCts.Token).ConfigureAwait(false);
                    process.StandardInput.Close();

                    await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
                    var output = await stdoutTask.ConfigureAwait(false);
                    _ = await stderrTask.ConfigureAwait(false);
                    return ClassifyBatch(importNames, startFailed: false, timedOut: false, exitCode: process.ExitCode, output);
                }
                catch (OperationCanceledException)
                {
                    try { if (!process.HasExited) process.Kill(true); } catch { }
                    if (cancellationToken.IsCancellationRequested) throw;
                    return ClassifyBatch(importNames, startFailed: false, timedOut: true, exitCode: null, output: null);
                }
                catch
                {
                    try { if (!process.HasExited) process.Kill(true); } catch { }
                    throw;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return ClassifyBatch(importNames, startFailed: true, timedOut: false, exitCode: null, output: null);
            }
        }

        /// <summary>
        /// Starts the process, waits up to <paramref name="timeout"/>, and classifies the result. The process tree is killed on timeout or
        /// cancellation. Only the internal timeout is <see cref="ModuleInstallState.TimedOut"/>; cancellation through
        /// <paramref name="cancellationToken"/> is rethrown (N-07).
        /// </summary>
        public static Task<ModuleInstallState> RunAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            return ExecuteProbeProcessAsync(startInfo, timeout, cancellationToken);
        }

        /// <summary>
        /// Starts the process using <see cref="ProcessStartInfo.ArgumentList"/> to isolate arguments against shell injection.
        /// </summary>
        public static Task<ModuleInstallState> RunWithArgumentsAsync(
            string fileName,
            System.Collections.Generic.IReadOnlyList<string> argumentList,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            if (argumentList != null)
            {
                for (int i = 0; i < argumentList.Count; i++)
                {
                    startInfo.ArgumentList.Add(argumentList[i]);
                }
            }

            return ExecuteProbeProcessAsync(startInfo, timeout, cancellationToken);
        }

        private static async Task<ModuleInstallState> ExecuteProbeProcessAsync(
            ProcessStartInfo startInfo,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            try
            {
                using var process = Process.Start(startInfo);
                if (process == null) return Classify(startFailed: true, timedOut: false, exitCode: null);

                using var cts = new CancellationTokenSource(timeout);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, cts.Token);
                try
                {
                    // Only the exit code is used: the output is drained so the child cannot block on a full pipe, and none of it is kept.
                    var stdoutTask = ProbeOutput.ReadBoundedAsync(process.StandardOutput, ProbeOutput.KeepNothing, linkedCts.Token);
                    var stderrTask = ProbeOutput.ReadBoundedAsync(process.StandardError, ProbeOutput.KeepNothing, linkedCts.Token);

                    await process.WaitForExitAsync(linkedCts.Token);
                    _ = await stdoutTask;
                    _ = await stderrTask;
                    return Classify(startFailed: false, timedOut: false, exitCode: process.ExitCode);
                }
                catch (OperationCanceledException)
                {
                    try { if (!process.HasExited) process.Kill(true); } catch { }
                    if (cancellationToken.IsCancellationRequested) throw;
                    return Classify(startFailed: false, timedOut: true, exitCode: null);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return Classify(startFailed: true, timedOut: false, exitCode: null);
            }
        }
    }
}

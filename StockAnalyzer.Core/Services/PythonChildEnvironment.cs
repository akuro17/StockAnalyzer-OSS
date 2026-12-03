using System;
using System.Diagnostics;
using System.Globalization;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services;

/// <summary>The environment variables every Python child process of the application is started with (names and values in one place).</summary>
internal static class PythonChildEnvironment
{
    public const string OmpNumThreadsVariable = "OMP_NUM_THREADS";
    public const string OpenBlasNumThreadsVariable = "OPENBLAS_NUM_THREADS";
    public const string MklNumThreadsVariable = "MKL_NUM_THREADS";
    public const string PolarsMaxThreadsVariable = "POLARS_MAX_THREADS";
    public const string SingleThreadValue = "1";
    public const int MinPolarsThreads = 1;
    public const int MaxInteractivePolarsThreads = 4;
    public const int MinTrainingThreads = 1;
    public const int MaxTrainingThreads = 8;

    /// <summary>Makes the child write its standard streams as UTF-8, which is what the readers of the application decode.</summary>
    public const string IoEncodingVariable = "PYTHONIOENCODING";

    public const string IoEncodingValue = "utf-8";

    /// <summary>Stops the interpreter from writing <c>__pycache__</c> folders next to the scripts it imports.</summary>
    public const string NoBytecodeVariable = "PYTHONDONTWRITEBYTECODE";

    public const string NoBytecodeValue = "1";

    /// <summary>
    /// Thread profile for persistent interactive/sync Python workers: caps native BLAS/OpenMP at 1 and scales Polars
    /// from <paramref name="profileResources"/> (or [1, 4] on legacy fallback) so background sync does not contend with UI rendering.
    /// Applies only variables not already set (Tier 1 wins).
    /// </summary>
    public static void ApplyInteractiveWorkerThreadCaps(
        ProcessStartInfo startInfo,
        int? processorCountOverride = null,
        ResolvedPerformanceResources? profileResources = null)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        int cores = Math.Max(MinPolarsThreads, processorCountOverride ?? Environment.ProcessorCount);
        int polarsCount = profileResources is not null &&
                          profileResources.EffectiveParallelism.Source != EffectiveResourceSource.LegacyFallback
            ? Math.Max(MinPolarsThreads, profileResources.EffectiveParallelism.Value / 2)
            : Math.Clamp(cores / 2, MinPolarsThreads, MaxInteractivePolarsThreads);
        string polarsThreads = polarsCount.ToString(CultureInfo.InvariantCulture);

        SetIfAbsent(startInfo, OmpNumThreadsVariable, SingleThreadValue);
        SetIfAbsent(startInfo, OpenBlasNumThreadsVariable, SingleThreadValue);
        SetIfAbsent(startInfo, MklNumThreadsVariable, SingleThreadValue);
        SetIfAbsent(startInfo, PolarsMaxThreadsVariable, polarsThreads);
    }

    /// <summary>
    /// Thread profile for background training workers (LightGBM / PyTorch): uses Tier 2 <paramref name="profileResources"/>
    /// worker parallelism when present, otherwise falls back to <c>clamp(cores - 2, 1, 8)</c>.
    /// Caps BLAS/OpenMP threads at <c>min(cores, 32)</c> and Polars at <c>min(cores, 16)</c> using <c>requested / 2</c>.
    /// Applies only variables not already set (Tier 1 wins) and does not modify <c>RlWorkerProcess</c> (<c>RlContract.CpuThreads = 1</c>).
    /// </summary>
    public static void ApplyTrainingWorkerThreadCaps(
        ProcessStartInfo startInfo,
        int? processorCountOverride = null,
        ResolvedPerformanceResources? profileResources = null)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        int cores = Math.Max(MinTrainingThreads, processorCountOverride ?? Environment.ProcessorCount);
        int requested = profileResources is not null &&
                        profileResources.EffectiveParallelism.Source != EffectiveResourceSource.LegacyFallback
            ? profileResources.EffectiveParallelism.Value
            : Math.Clamp(cores - Optimization.HardwareConcurrencyPolicy.DefaultReservedCores, MinTrainingThreads, MaxTrainingThreads);
        int blasThreads = Math.Clamp(requested, 1, Math.Min(cores, 32));
        int polarsThreads = Math.Clamp(requested / 2, 1, Math.Min(cores, 16));
        string blasValue = blasThreads.ToString(CultureInfo.InvariantCulture);
        string polarsValue = polarsThreads.ToString(CultureInfo.InvariantCulture);

        SetIfAbsent(startInfo, OmpNumThreadsVariable, blasValue);
        SetIfAbsent(startInfo, OpenBlasNumThreadsVariable, blasValue);
        SetIfAbsent(startInfo, MklNumThreadsVariable, blasValue);
        SetIfAbsent(startInfo, PolarsMaxThreadsVariable, polarsValue);
    }

    private static void SetIfAbsent(ProcessStartInfo startInfo, string name, string value)
    {
        if (!startInfo.Environment.ContainsKey(name))
        {
            startInfo.Environment[name] = value;
        }
    }
}

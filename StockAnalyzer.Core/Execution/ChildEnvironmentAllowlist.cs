using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Execution;

/// <summary>
/// Clears the inherited parent process environment and populates only minimal allowlisted OS variables,
/// StockAnalyzer Python/resource contract variables, and job-scoped temporary/home directories.
/// </summary>
public static class ChildEnvironmentAllowlist
{
    private const string TempFolderName = ".tmp";
    private const string HomeFolderName = ".home";

    internal static readonly string[] WindowsEssentialVariables =
    {
        "SystemRoot",
        "WINDIR",
        "OS",
        "NUMBER_OF_PROCESSORS",
        "PROCESSOR_ARCHITECTURE",
        "PROCESSOR_ARCHITEW6432",
        "PATHEXT",
        "COMSPEC",
    };

    internal static readonly IReadOnlySet<string> ForbiddenVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "HTTP_PROXY",
        "HTTPS_PROXY",
        "ALL_PROXY",
        "NO_PROXY",
        "PYTHONPATH",
        "PYTHONHOME",
        "PYTHONSTARTUP",
        "PYTHONUSERBASE",
        "LD_PRELOAD",
        "LD_LIBRARY_PATH",
        "DYLD_INSERT_LIBRARIES",
        "DYLD_LIBRARY_PATH",
        "AWS_ACCESS_KEY_ID",
        "AWS_SECRET_ACCESS_KEY",
        "AZURE_CLIENT_SECRET",
        "GITHUB_TOKEN",
        "OPENAI_API_KEY",
        "ANTHROPIC_API_KEY",
    };

    public static void Apply(
        ProcessStartInfo startInfo,
        string jobDirectory,
        ExecutionOperationKind kind,
        string? pythonExecutable = null,
        ResolvedPerformanceResources? profileResources = null,
        TrainingResourceLimits? resourceLimits = null)
    {
        ApplyCore(
            startInfo,
            jobDirectory,
            kind,
            pythonExecutable,
            profileResources,
            resourceLimits,
            Environment.GetEnvironmentVariable);
    }

    internal static void ApplyCore(
        ProcessStartInfo startInfo,
        string jobDirectory,
        ExecutionOperationKind kind,
        string? pythonExecutable,
        ResolvedPerformanceResources? profileResources,
        TrainingResourceLimits? resourceLimits,
        Func<string, string?> getHostVariable)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (string.IsNullOrWhiteSpace(jobDirectory))
        {
            throw new ArgumentException("Job directory must not be blank.", nameof(jobDirectory));
        }

        _ = ExecutionJobCaps.GetRequiredSubprocessCap(kind);

        string fullJobDir = Path.GetFullPath(jobDirectory);
        string jobTemp = Path.Combine(fullJobDir, TempFolderName);
        string jobHome = Path.Combine(fullJobDir, HomeFolderName);
        Directory.CreateDirectory(jobTemp);
        Directory.CreateDirectory(jobHome);

        startInfo.Environment.Clear();

        if (OperatingSystem.IsWindows())
        {
            foreach (string name in WindowsEssentialVariables)
            {
                string? value = getHostVariable(name);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    startInfo.Environment[name] = value;
                }
            }

            startInfo.Environment["PATH"] = BuildWindowsMinimalPath(pythonExecutable, getHostVariable);
            startInfo.Environment["TEMP"] = jobTemp;
            startInfo.Environment["TMP"] = jobTemp;
            startInfo.Environment["USERPROFILE"] = jobHome;
            startInfo.Environment["HOME"] = jobHome;
        }
        else
        {
            startInfo.Environment["PATH"] = BuildUnixMinimalPath(pythonExecutable);
            startInfo.Environment["TMPDIR"] = jobTemp;
            startInfo.Environment["TEMP"] = jobTemp;
            startInfo.Environment["TMP"] = jobTemp;
            startInfo.Environment["HOME"] = jobHome;
            startInfo.Environment["LANG"] = "C.UTF-8";
            startInfo.Environment["LC_ALL"] = "C.UTF-8";
        }

        startInfo.Environment[PythonChildEnvironment.IoEncodingVariable] = PythonChildEnvironment.IoEncodingValue;
        startInfo.Environment[PythonChildEnvironment.NoBytecodeVariable] = PythonChildEnvironment.NoBytecodeValue;

        if (kind == ExecutionOperationKind.SupervisedTraining)
        {
            PythonChildEnvironment.ApplyTrainingWorkerThreadCaps(startInfo, profileResources: profileResources);
            if (resourceLimits is not null)
            {
                TrainingResourceGuard.ApplyToChild(startInfo, resourceLimits);
            }
        }
        else
        {
            startInfo.Environment[PythonChildEnvironment.OmpNumThreadsVariable] = PythonChildEnvironment.SingleThreadValue;
            startInfo.Environment[PythonChildEnvironment.OpenBlasNumThreadsVariable] = PythonChildEnvironment.SingleThreadValue;
            startInfo.Environment[PythonChildEnvironment.MklNumThreadsVariable] = PythonChildEnvironment.SingleThreadValue;
            startInfo.Environment[PythonChildEnvironment.PolarsMaxThreadsVariable] = PythonChildEnvironment.SingleThreadValue;
        }
    }

    private static string BuildWindowsMinimalPath(string? pythonExecutable, Func<string, string?> getHostVariable)
    {
        var entries = new List<string>();
        string? pythonDir = string.IsNullOrWhiteSpace(pythonExecutable) ? null : Path.GetDirectoryName(Path.GetFullPath(pythonExecutable));
        if (!string.IsNullOrWhiteSpace(pythonDir))
        {
            entries.Add(pythonDir);
            string libraryBin = Path.Combine(pythonDir, "Library", "bin");
            if (Directory.Exists(libraryBin))
            {
                entries.Add(libraryBin);
            }
        }

        string? systemRoot = getHostVariable("SystemRoot") ?? getHostVariable("WINDIR");
        if (!string.IsNullOrWhiteSpace(systemRoot))
        {
            entries.Add(Path.Combine(systemRoot, "System32"));
            entries.Add(systemRoot);
            entries.Add(Path.Combine(systemRoot, "System32", "Wbem"));
        }

        return string.Join(';', entries);
    }

    private static string BuildUnixMinimalPath(string? pythonExecutable)
    {
        var entries = new List<string>();
        string? pythonDir = string.IsNullOrWhiteSpace(pythonExecutable) ? null : Path.GetDirectoryName(Path.GetFullPath(pythonExecutable));
        if (!string.IsNullOrWhiteSpace(pythonDir))
        {
            entries.Add(pythonDir);
        }

        entries.Add("/usr/bin");
        entries.Add("/bin");
        return string.Join(':', entries);
    }
}

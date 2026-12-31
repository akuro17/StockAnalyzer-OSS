using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace StockAnalyzer.Core.Execution;

public enum ExecutionOperationKind
{
    Unclassified = 0,
    SupervisedTraining = 1,
    PortfolioRlTraining = 2,
    RlTraining = 3,
    RlEnvironmentProbe = 4,
    OnnxPrediction = 5,
}

public sealed record ExecutionJobCap(
    ExecutionOperationKind Kind,
    int WallClockSeconds,
    int MemoryMiB,
    int MaxActiveProcesses);

/// <summary>Raised when mandatory enforceable job-tree limits cannot be prepared or assigned, or when an operation is unclassified/over-cap.</summary>
public sealed class ExecutionEnforcementException : InvalidOperationException
{
    public ExecutionEnforcementException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>Fixed per-kind resource and wall-clock caps for MCP execution; unclassified operations and over-cap requests are denied.</summary>
public static class ExecutionJobCaps
{
    public static ExecutionJobCap SupervisedTraining { get; } = new(ExecutionOperationKind.SupervisedTraining, WallClockSeconds: 1800, MemoryMiB: 2048, MaxActiveProcesses: 16);
    public static ExecutionJobCap PortfolioRlTraining { get; } = new(ExecutionOperationKind.PortfolioRlTraining, WallClockSeconds: 1800, MemoryMiB: 2048, MaxActiveProcesses: 16);
    public static ExecutionJobCap RlTraining { get; } = new(ExecutionOperationKind.RlTraining, WallClockSeconds: 300, MemoryMiB: 1024, MaxActiveProcesses: 8);
    public static ExecutionJobCap RlEnvironmentProbe { get; } = new(ExecutionOperationKind.RlEnvironmentProbe, WallClockSeconds: 20, MemoryMiB: 512, MaxActiveProcesses: 4);

    public static ExecutionJobCap GetRequiredSubprocessCap(ExecutionOperationKind kind) => kind switch
    {
        ExecutionOperationKind.SupervisedTraining => SupervisedTraining,
        ExecutionOperationKind.PortfolioRlTraining => PortfolioRlTraining,
        ExecutionOperationKind.RlTraining => RlTraining,
        ExecutionOperationKind.RlEnvironmentProbe => RlEnvironmentProbe,
        _ => throw new ExecutionEnforcementException($"Operation kind '{kind}' is unclassified or ineligible for subprocess execution."),
    };

    public static void ValidateWithinCap(ExecutionOperationKind kind, int? requestedSeconds = null, long? requestedMemoryMiB = null)
    {
        ExecutionJobCap cap = GetRequiredSubprocessCap(kind);
        if (requestedSeconds is { } seconds && (seconds < 1 || seconds > cap.WallClockSeconds))
        {
            throw new ExecutionEnforcementException($"Requested duration {seconds}s exceeds {kind} limit ({cap.WallClockSeconds}s).");
        }

        if (requestedMemoryMiB is { } memoryMiB && (memoryMiB < 1 || memoryMiB > cap.MemoryMiB))
        {
            throw new ExecutionEnforcementException($"Requested memory {memoryMiB} MiB exceeds {kind} limit ({cap.MemoryMiB} MiB).");
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class ExecutionJobObjectHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ExecutionJobObjectHandle(IntPtr handle) : base(true)
    {
        SetHandle(handle);
    }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);
    }
}

/// <summary>
/// MCP-execution-only enforceable Job Object boundary (separate from <c>WindowsJobObject.TryAssign</c> under <c>SA_PYTHON_IPC.md</c> 0002).
/// Enforces <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>, job-tree memory ceiling, and active-process cap.
/// Any setup, assignment, or unsupported-platform failure fails closed (and kills the started process tree on assignment failure).
/// </summary>
public static class ExecutionJobObjectEnforcer
{
    public static ExecutionJobObjectHandle PrepareForSubprocess(ExecutionJobCap cap)
    {
        ArgumentNullException.ThrowIfNull(cap);
        if (cap.MemoryMiB <= 0 || cap.MaxActiveProcesses <= 0)
        {
            throw new ExecutionEnforcementException("Job cap memory and process count must be positive.");
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new ExecutionEnforcementException("Enforceable job-tree resource limits are unavailable on this platform.");
        }

        var jobHandle = new ExecutionJobObjectHandle(NativeMethods.CreateJobObjectW(IntPtr.Zero, null));
        if (jobHandle.IsInvalid)
        {
            jobHandle.Dispose();
            throw new ExecutionEnforcementException("Failed to create enforceable Windows Job Object.");
        }

        ulong memoryBytes = checked((ulong)cap.MemoryMiB * 1024UL * 1024UL);
        var info = new NativeMethods.JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                | NativeMethods.JOB_OBJECT_LIMIT_JOB_MEMORY
                | NativeMethods.JOB_OBJECT_LIMIT_ACTIVE_PROCESS,
            ActiveProcessLimit = (uint)cap.MaxActiveProcesses,
        };
        var extended = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = info,
            JobMemoryLimit = (UIntPtr)memoryBytes,
        };

        int length = Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        IntPtr ptr = Marshal.AllocHGlobal(length);
        try
        {
            Marshal.StructureToPtr(extended, ptr, fDeleteOld: false);
            if (!NativeMethods.SetInformationJobObject(jobHandle, NativeMethods.JobObjectExtendedLimitInformation, ptr, (uint)length))
            {
                jobHandle.Dispose();
                throw new ExecutionEnforcementException("Failed to configure mandatory Windows Job Object resource limits.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        return jobHandle;
    }

    public static void AssignOrTerminateTree(ExecutionJobObjectHandle jobHandle, Process process)
    {
        ArgumentNullException.ThrowIfNull(jobHandle);
        ArgumentNullException.ThrowIfNull(process);

        if (!OperatingSystem.IsWindows())
        {
            TryKillTree(process);
            jobHandle.Dispose();
            throw new ExecutionEnforcementException("Enforceable job-tree resource limits are unavailable on this platform.");
        }

        bool assigned = false;
        try
        {
            assigned = NativeMethods.AssignProcessToJobObject(jobHandle, process.Handle);
        }
        catch (Exception ex)
        {
            TryKillTree(process);
            jobHandle.Dispose();
            throw new ExecutionEnforcementException("Failed to assign child process to mandatory Job Object.", ex);
        }

        if (!assigned)
        {
            TryKillTree(process);
            jobHandle.Dispose();
            throw new ExecutionEnforcementException("AssignProcessToJobObject refused child process under mandatory execution policy.");
        }
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    [SupportedOSPlatform("windows")]
    private static class NativeMethods
    {
        public const int JobObjectExtendedLimitInformation = 9;
        public const uint JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 0x0008;
        public const uint JOB_OBJECT_LIMIT_JOB_MEMORY = 0x0200;
        public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetInformationJobObject(ExecutionJobObjectHandle hJob, int jobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AssignProcessToJobObject(ExecutionJobObjectHandle hJob, IntPtr hProcess);
    }
}

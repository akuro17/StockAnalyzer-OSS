using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Execution;

/// <summary>Raised when the private sandbox work root fails symlink, permission, ownership, or path-length checks.</summary>
public sealed class PrivateWorkLocationException : IOException
{
    public PrivateWorkLocationException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Validates and prepares the private, non-symlink, owner-exclusive work root for MCP execution.
/// Windows locks onto <see cref="EphemeralSandbox.Root"/> with ancestor/target ReparsePoint rejection, current-user owner ACL check,
/// and <see cref="ExecutionLimits.PathCharsLimit"/> preflight.
/// Unix aligns with M04 (ESC-04 B): uses <c>XDG_RUNTIME_DIR</c> when present (invalid fails closed without fallback) and falls back
/// under OS temp only when absent, verifying effective UID, mode 0700, no symlinks, and exclusive ownership.
/// </summary>
public static class PrivateWorkLocationValidator
{
    public static string EnsureVerifiedRoot(
        string? explicitWindowsRoot = null,
        int requiredRelativeBudget = ExecutionLimits.SupervisedLongestRelativePathChars)
    {
        if (OperatingSystem.IsWindows())
        {
            return EnsureWindowsRoot(explicitWindowsRoot ?? EphemeralSandbox.Root, requiredRelativeBudget);
        }

        return EnsureUnixRoot(
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
            Path.GetTempPath(),
            requiredRelativeBudget);
    }

    internal static string EnsureWindowsRoot(string rootPath, int requiredRelativeBudget)
    {
        ValidateCommonPath(rootPath, requiredRelativeBudget);
        string full = Path.GetFullPath(rootPath);
        RejectWindowsReparsePointsInChain(full);

        try
        {
            Directory.CreateDirectory(full);
            RejectWindowsReparsePointsInChain(full);

            var info = new DirectoryInfo(full);
            DirectorySecurity security = info.GetAccessControl(AccessControlSections.Owner);
            IdentityReference? owner = security.GetOwner(typeof(SecurityIdentifier));
            using WindowsIdentity current = WindowsIdentity.GetCurrent(ifImpersonating: false);
            if (current.User is null || owner is not SecurityIdentifier ownerSid || !ownerSid.Equals(current.User))
            {
                throw new PrivateWorkLocationException("Execution work root is not owned by the current Windows user.");
            }
        }
        catch (PrivateWorkLocationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new PrivateWorkLocationException("Execution work root failed Windows ownership or ACL verification.", ex);
        }

        return full;
    }

    internal static string EnsureUnixRoot(string? xdgRuntimeDir, string osTempRoot, int requiredRelativeBudget)
    {
        uint currentUid = UnixPrivateDirectoryValidator.GetEffectiveUserId();
        return EnsureUnixRootCore(
            xdgRuntimeDir,
            osTempRoot,
            requiredRelativeBudget,
            currentUid,
            static path => ToEntryMetadata(UnixPrivateDirectoryValidator.InspectEntry(path)),
            UnixPrivateDirectoryValidator.CreatePrivateDirectory);
    }

    internal readonly record struct UnixEntryMetadata(bool Exists, bool IsDirectory, bool IsSymlink, uint OwnerUid, UnixFileMode Mode);

    internal static string EnsureUnixRootCore(
        string? xdgRuntimeDir,
        string osTempRoot,
        int requiredRelativeBudget,
        uint currentUid,
        Func<string, UnixEntryMetadata> inspect,
        Action<string> createPrivateDir)
    {
        Func<string, UnixDirEntry> inspectCore = path => ToDirEntry(inspect(path));
        string baseRoot = UnixPrivateDirectoryValidator.ResolveEsc04BBaseRoot(
            xdgRuntimeDir,
            osTempRoot,
            currentUid,
            inspectCore,
            static msg => new PrivateWorkLocationException(msg));

        string appDir = UnixPrivateDirectoryValidator.JoinUnixPath(baseRoot, PathDiscovery.TempFolderName);
        UnixPrivateDirectoryValidator.EnsureExclusiveUnixDirectory(
            appDir,
            currentUid,
            inspectCore,
            createPrivateDir,
            static msg => new PrivateWorkLocationException(msg));

        string sandboxRoot = UnixPrivateDirectoryValidator.JoinUnixPath(appDir, EphemeralSandbox.FolderName);
        UnixPrivateDirectoryValidator.EnsureExclusiveUnixDirectory(
            sandboxRoot,
            currentUid,
            inspectCore,
            createPrivateDir,
            static msg => new PrivateWorkLocationException(msg));

        ValidateProjectedPathLength(sandboxRoot, requiredRelativeBudget);
        return sandboxRoot;
    }

    private static UnixEntryMetadata ToEntryMetadata(UnixDirEntry e) => new(e.Exists, e.IsDirectory, e.IsSymlink, e.OwnerUid, e.Mode);
    private static UnixDirEntry ToDirEntry(UnixEntryMetadata m) => new(m.Exists, m.IsDirectory, m.IsSymlink, m.OwnerUid, m.Mode);

    private static void ValidateCommonPath(string rootPath, int requiredRelativeBudget)
    {
        if (string.IsNullOrWhiteSpace(rootPath)
            || !string.Equals(rootPath, rootPath.Trim(), StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(rootPath))
        {
            throw new PrivateWorkLocationException("Execution work root must be a trimmed, fully qualified path.");
        }

        string full = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        ValidateProjectedPathLength(full, requiredRelativeBudget);
    }

    private static void ValidateProjectedPathLength(string fullRoot, int requiredRelativeBudget)
    {
        // Reserve space for <sessionId (12)>/<jobId (27)>/<relativeBudget> plus separators.
        int projectedLength = fullRoot.Length + 1 + EphemeralArtifactStore.SessionIdLength + 1 + 27 + 1 + requiredRelativeBudget;
        if (projectedLength >= ExecutionLimits.PathCharsLimit)
        {
            throw new PrivateWorkLocationException("Execution work root exceeds safe path-length margin below PathCharsLimit.");
        }
    }

    private static void RejectWindowsReparsePointsInChain(string fullPath)
    {
        if (PathDiscovery.HasReparsePointOrSymlinkInChain(fullPath))
        {
            throw new PrivateWorkLocationException("Execution work root must not traverse symbolic links or reparse points.");
        }

        if (File.Exists(fullPath))
        {
            throw new PrivateWorkLocationException("Execution work root collides with an existing file.");
        }
    }
}

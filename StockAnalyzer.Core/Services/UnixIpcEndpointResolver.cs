using System;
using System.IO;
using System.Text;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Resolves and validates explicit, private AF_UNIX socket paths for <see cref="PythonProcessManager"/>
/// in strict alignment with ESC-04 B without inferring paths from named-pipe basenames or deleting foreign sockets.
/// </summary>
internal static class UnixIpcEndpointResolver
{
    public static string PreparePrivateSocketPath(string? socketToken = null)
    {
        uint uid = UnixPrivateDirectoryValidator.GetEffectiveUserId();
        string token = string.IsNullOrEmpty(socketToken) ? Guid.NewGuid().ToString("N")[..16] : socketToken;
        return PreparePrivateSocketPathCore(
            token,
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
            Path.GetTempPath(),
            uid,
            UnixPrivateDirectoryValidator.InspectEntry,
            UnixPrivateDirectoryValidator.CreatePrivateDirectory);
    }

    internal static string PreparePrivateSocketPathCore(
        string socketToken,
        string? xdgRuntimeDir,
        string osTempRoot,
        uint currentUid,
        Func<string, UnixDirEntry> inspect,
        Action<string> createPrivateDir)
    {
        ValidateSocketToken(socketToken);

        string baseRoot = UnixPrivateDirectoryValidator.ResolveEsc04BBaseRoot(
            xdgRuntimeDir,
            osTempRoot,
            currentUid,
            inspect,
            static msg => new IOException(msg));

        string ipcDir = UnixPrivateDirectoryValidator.JoinUnixPath(baseRoot, $"sa-ipc-{currentUid}");
        UnixPrivateDirectoryValidator.EnsureExclusiveUnixDirectory(
            ipcDir,
            currentUid,
            inspect,
            createPrivateDir,
            static msg => new IOException(msg));

        string socketPath = UnixPrivateDirectoryValidator.JoinUnixPath(ipcDir, $"py-{socketToken}.sock");
        if (Encoding.UTF8.GetByteCount(socketPath) > PythonIpcLimits.MaxUnixSocketPathBytes)
        {
            throw new IOException(
                $"Unix IPC socket path exceeds the {PythonIpcLimits.MaxUnixSocketPathBytes}-byte AF_UNIX sun_path ceiling.");
        }

        // Never delete pre-existing files, symlinks, or foreign sockets at the target endpoint.
        UnixDirEntry targetEntry = inspect(socketPath);
        if (targetEntry.Exists)
        {
            throw new IOException("Refusing to overwrite or remove an existing entry at the Unix IPC socket endpoint.");
        }

        return socketPath;
    }

    internal static void ValidateSocketForConnect(string socketPath)
    {
        uint uid = UnixPrivateDirectoryValidator.GetEffectiveUserId();
        ValidateSocketForConnectCore(socketPath, uid, UnixPrivateDirectoryValidator.InspectEntry);
    }

    internal static void ValidateSocketForConnectCore(
        string socketPath,
        uint expectedUid,
        Func<string, UnixDirEntry> inspect)
    {
        if (!UnixPrivateDirectoryValidator.IsValidUnixAbsolutePath(socketPath)
            || Encoding.UTF8.GetByteCount(socketPath) > PythonIpcLimits.MaxUnixSocketPathBytes)
        {
            throw new IOException("Unix IPC socket path is malformed or exceeds length bounds.");
        }

        UnixDirEntry entry = inspect(socketPath);
        if (!entry.Exists || entry.IsDirectory || entry.IsSymlink)
        {
            throw new IOException("Unix IPC socket endpoint does not exist as a regular non-symlink endpoint.");
        }

        if (entry.OwnerUid != uint.MaxValue && entry.OwnerUid != expectedUid)
        {
            throw new UnauthorizedAccessException("Unix IPC socket endpoint is not owned by the current effective user.");
        }
    }

    internal static void TryCleanupOwnedSocket(
        string? socketPath,
        uint expectedUid,
        Func<string, UnixDirEntry>? inspect = null,
        Action<string>? unlink = null)
    {
        if (string.IsNullOrEmpty(socketPath))
        {
            return;
        }

        inspect ??= UnixPrivateDirectoryValidator.InspectEntry;
        unlink ??= static p => File.Delete(p);

        try
        {
            UnixDirEntry entry = inspect(socketPath);
            if (!entry.Exists || entry.IsDirectory || entry.IsSymlink)
            {
                return;
            }

            // Never delete a socket when owner UID can be verified as foreign.
            if (entry.OwnerUid != uint.MaxValue && entry.OwnerUid != expectedUid)
            {
                return;
            }

            unlink(socketPath);
        }
        catch
        {
            // Best-effort cleanup after worker exit.
        }
    }

    private static void ValidateSocketToken(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 32)
        {
            throw new ArgumentException("Invalid Unix IPC socket token length.", nameof(token));
        }

        foreach (char c in token)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                throw new ArgumentException("Unix IPC socket token contains invalid characters.", nameof(token));
            }
        }
    }
}

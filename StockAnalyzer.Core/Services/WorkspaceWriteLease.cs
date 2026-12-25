using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Interfaces;

namespace StockAnalyzer.Core.Services;

/// <summary>The marker is permanent. Its open handles, never its existence, confer ownership.</summary>
public sealed class WorkspaceWriteLease : IDisposable
{
    internal const string Suffix = ".watchlist-v1.lock";
    internal const string BusyHint = "Close the StockAnalyzer GUI and retry after any other workspace write finishes.";
    internal const string InitHint = "Start the updated GUI once for this data folder, close it, then retry.";
    private readonly FileStream? _handle;
    private readonly string _path;

    private WorkspaceWriteLease(string path, FileStream? handle) => (_path, _handle) = (Path.GetFullPath(path), handle);

    internal static string DefaultPath => PathDiscovery.ResolveConfigPathWithoutCreating(LayoutConstants.DefaultWorkspaceFileName);

    internal static async Task<WorkspaceWriteLease> StartGuiAsync(string path, bool writable, CancellationToken token = default)
    {
        if (!writable) return new(path, null);
        RejectLink(new FileInfo(path).Directory!);
        try { return await AcquireAsync(path, false, TimeProvider.System, token).ConfigureAwait(false); }
        catch (WatchlistFailureException ex) when (ex.Reason == WatchlistFailure.Busy)
        {
            throw new IOException("Wait for the workspace write to finish, close other StockAnalyzer windows and retry.");
        }
    }

    internal static async Task<WorkspaceWriteLease> AcquireAsync(string path, bool writer, TimeProvider clock, CancellationToken token)
    {
        string marker = path + Suffix;
        long start = clock.GetTimestamp();
        while (clock.GetElapsedTime(start) < PortfolioStorageLimits.ExternalLockTimeout)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!writer && !File.Exists(marker))
                {
                    try { using var created = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                    catch (IOException) when (File.Exists(marker)) { } // Another GUI won creation.
                }
                if (!CheckMarker(path)) throw new WatchlistFailureException(WatchlistFailure.Uninitialized);
                var handle = new FileStream(marker, FileMode.Open, writer ? FileAccess.ReadWrite : FileAccess.Read,
                    writer ? FileShare.None : FileShare.Read);
                try
                {
                    if (handle.Length != 0) throw new InvalidDataException("Invalid workspace protocol marker.");
                    token.ThrowIfCancellationRequested();
                    if (clock.GetElapsedTime(start) >= PortfolioStorageLimits.ExternalLockTimeout)
                        throw new WatchlistFailureException(WatchlistFailure.Busy);
                    // Some filesystems or runtimes silently ignore advisory sharing.
                    if (writer) VerifyExclusion(marker);
                    return new(path, handle);
                }
                catch { handle.Dispose(); throw; }
            }
            catch (IOException ex) when (SharingViolation(ex))
            {
                var remaining = PortfolioStorageLimits.ExternalLockTimeout - clock.GetElapsedTime(start);
                if (remaining <= TimeSpan.Zero) break;
                var interval = PortfolioStorageLimits.LockRetryInterval;
                await Task.Delay(remaining < interval ? remaining : interval, clock, token).ConfigureAwait(false);
            }
        }
        token.ThrowIfCancellationRequested();
        throw new WatchlistFailureException(WatchlistFailure.Busy);
    }

    private static void VerifyExclusion(string marker)
    {
        try
        {
            using var unexpected = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (IOException ex) when (SharingViolation(ex)) { return; }
        throw new IOException("This filesystem does not enforce workspace exclusion.");
    }

    private static bool SharingViolation(IOException error) =>
        OperatingSystem.IsWindows() ? (error.HResult & 0xffff) is 32 or 33 :
        error.HResult == (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD() ? 35 : 11);

    internal static bool CheckMarker(string path)
    {
        var file = new FileInfo(path + Suffix);
        RejectLink(file);
        if (!file.Exists) return false;
        if (file.Length != 0) throw new InvalidDataException("Invalid workspace protocol marker.");
        return true;
    }

    internal static void RejectLink(FileSystemInfo entry)
    {
        if (entry.LinkTarget != null || (entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new IOException("Linked workspace entries are unsupported.");
    }

    // An explicit export may use a second directory entry (hard link or short path).
    // Compare Windows file identities before export or before a save can use an alias as its temp.
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    private static (uint, uint, uint) Identity(string path)
    {
        using var file = AtomicJsonFile.OpenForRead(path);
        if (!GetFileInformationByHandle(file.SafeFileHandle, out var info) || (info.IndexHigh | info.IndexLow) == 0)
            throw new IOException("Cannot establish workspace file identity.");
        return (info.Volume, info.IndexHigh, info.IndexLow);
    }

    private void RefuseWindowsAlias(string full)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(full)) return;
        var destination = Identity(full);
        foreach (string suffix in new[] { string.Empty, Suffix, LayoutConstants.BackupWorkspaceExtension })
        {
            var protectedPath = _path + suffix;
            if (File.Exists(protectedPath) && Identity(protectedPath) == destination)
                throw new UnauthorizedAccessException("Use the canonical workspace destination.");
        }
    }

    public void GuardDestination(string path)
    {
        string full = Path.GetFullPath(path);
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (OperatingSystem.IsWindows() && (full.EndsWith('.') || full.EndsWith(' ')))
            throw new UnauthorizedAccessException("Ambiguous workspace destination.");
        if (full.Equals(_path, comparison))
        {
            if (_handle == null || _handle.SafeFileHandle.IsClosed)
                throw new UnauthorizedAccessException("Default workspace saving requires a writable GUI session.");
            RejectLink(new FileInfo(full));
            return;
        }
        if (full.Equals(_path + Suffix, comparison) || full.Equals(_path + LayoutConstants.BackupWorkspaceExtension, comparison)
            || (full.StartsWith(_path + ".", comparison) && full.EndsWith(".tmp", comparison)))
            throw new UnauthorizedAccessException("Reserved workspace path.");
        RejectLink(new FileInfo(full));
        for (var parent = Directory.GetParent(full); parent != null; parent = parent.Parent)
            RejectLink(parent);
        RefuseWindowsAlias(full);
    }

    public void Dispose() => _handle?.Dispose();
}

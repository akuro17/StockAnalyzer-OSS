using System;
using System.IO;
using System.Threading;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services.Search.Indexing;

/// <summary>One immediate cross-process write lease for the canonical Search directory.</summary>
public static class SearchStoreWriteLease
{
    public const string LockFileName = "search_store.lock";
    public const string BusyMessage = "SEARCH_STORE_BUSY: another writer holds the search store lock.";

    public static string GetSearchRoot(string dataRoot) =>
        Path.Combine(Path.GetFullPath(dataRoot), PathDiscovery.SearchFolderName);

    internal static IDisposable? TryAcquire(string searchRoot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(searchRoot);
        RejectReparsePoints(root);
        Directory.CreateDirectory(root);
        string path = GetContainedPath(root, LockFileName);
        cancellationToken.ThrowIfCancellationRequested();
        return SchedulerFileLease.TryAcquire(path);
    }

    internal static string GetContainedPath(string searchRoot, string fileName)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(searchRoot));
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".."
            || !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal))
        {
            throw new IOException("Invalid search-store destination.");
        }

        string child = Path.GetFullPath(Path.Combine(root, fileName));
        if (!string.Equals(Path.GetDirectoryName(child), root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new IOException("Search-store path does not stay within the intended root.");
        }

        RejectReparsePoints(child);
        return child;
    }

    private static void RejectReparsePoints(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(current);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }

            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Search-store writes do not follow filesystem links or junctions.");
            }
        }
    }
}

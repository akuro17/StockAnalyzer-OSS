using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Manages pre-swap backups under <c>&lt;dataRoot&gt;/PortfolioBackups/&lt;n:D8&gt;_&lt;yyyyMMddTHHmmssfffZ&gt;/</c>
/// and numeric-order retention of the latest <see cref="DefaultRetentionCount"/> backups (D-10).
/// </summary>
internal static partial class PortfolioBackupManager
{
    internal const string BackupsFolderName = "PortfolioBackups";
    internal const int DefaultRetentionCount = 20;

    private static readonly string[] CoreFileNames =
    {
        UserPortfolioRepository.PositionsFileName,
        UserPortfolioRepository.TransactionsFileName,
        UserPortfolioRepository.CashFileName,
    };

    private static readonly string[] BackupFileNames =
    {
        UserPortfolioRepository.PositionsFileName,
        UserPortfolioRepository.TransactionsFileName,
        UserPortfolioRepository.CashFileName,
        UserPortfolioRepository.CashBalancesFileName,
        UserPortfolioRepository.ExternalChangesFileName,
    };

    [GeneratedRegex(@"^(\d{8,})_(\d{8}T\d{9}Z)$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupFolderPattern();

    public static string? CreateBackupIfAnyCoreExists(
        string portfolioDirectory,
        DateTimeOffset utcNow,
        ILogger logger,
        Action<string, string>? copyFileOverride = null)
    {
        bool anyCoreExists = CoreFileNames.Any(name => File.Exists(Path.Combine(portfolioDirectory, name)));
        if (!anyCoreExists)
        {
            return null;
        }

        string dataRootDir = UserPortfolioRepository.GetDataRootDirectory(portfolioDirectory);
        string backupsRoot = Path.Combine(dataRootDir, BackupsFolderName);

        long nextNumber = 1;
        if (Directory.Exists(backupsRoot))
        {
            foreach (var (_, number) in EnumerateMatchingBackups(backupsRoot))
            {
                if (number >= nextNumber)
                {
                    nextNumber = number + 1;
                }
            }
        }

        string stamp = utcNow.ToUniversalTime().ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        string folderName = string.Create(CultureInfo.InvariantCulture, $"{nextNumber:D8}_{stamp}");
        string backupDir = Path.Combine(backupsRoot, folderName);

        Action<string, string> copy = copyFileOverride ?? (static (src, dst) => File.Copy(src, dst, overwrite: false));

        try
        {
            Directory.CreateDirectory(backupDir);
            foreach (string fileName in BackupFileNames)
            {
                string sourcePath = Path.Combine(portfolioDirectory, fileName);
                if (File.Exists(sourcePath))
                {
                    copy(sourcePath, Path.Combine(backupDir, fileName));
                }
            }

            return backupDir;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Portfolio pre-write backup failed; removing partial backup folder.");
            DeleteBackupBestEffort(backupDir, logger);
            throw;
        }
    }

    public static void DeleteBackupBestEffort(string? backupDirectory, ILogger logger)
    {
        if (string.IsNullOrEmpty(backupDirectory) || !Directory.Exists(backupDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(backupDirectory, recursive: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not delete incomplete portfolio backup folder {BackupFolder}.", Path.GetFileName(backupDirectory));
        }
    }

    public static void PruneOldBackupsBestEffort(string portfolioDirectory, int keepCount, ILogger logger)
    {
        try
        {
            string dataRootDir = UserPortfolioRepository.GetDataRootDirectory(portfolioDirectory);
            string backupsRoot = Path.Combine(dataRootDir, BackupsFolderName);
            if (!Directory.Exists(backupsRoot))
            {
                return;
            }

            var ordered = EnumerateMatchingBackups(backupsRoot)
                .OrderByDescending(item => item.Number)
                .ToList();

            for (int i = keepCount; i < ordered.Count; i++)
            {
                Directory.Delete(ordered[i].FullPath, recursive: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to prune old portfolio backup folders.");
        }
    }

    private static IEnumerable<(string FullPath, long Number)> EnumerateMatchingBackups(string backupsRoot)
    {
        foreach (string dirPath in Directory.EnumerateDirectories(backupsRoot))
        {
            string name = Path.GetFileName(dirPath);
            Match match = BackupFolderPattern().Match(name);
            if (!match.Success)
            {
                continue;
            }

            if (!long.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long number) || number <= 0)
            {
                continue;
            }

            if (!DateTimeOffset.TryParseExact(
                    match.Groups[2].Value,
                    "yyyyMMdd'T'HHmmssfff'Z'",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out _))
            {
                continue;
            }

            yield return (dirPath, number);
        }
    }
}

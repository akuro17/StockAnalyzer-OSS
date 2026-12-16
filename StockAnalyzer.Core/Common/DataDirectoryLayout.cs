using System;
using System.Collections.Generic;
using System.IO;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;

namespace StockAnalyzer.Core.Common;

/// <summary>
/// Single source of truth for the persistent subdirectory hierarchy created under the application <c>Data/</c> root
/// on fresh installation and writable GUI startup.
/// </summary>
public static class DataDirectoryLayout
{
    private const string DataPrefix = "Data/";

    /// <summary>
    /// Ordered list of persistent relative subdirectories under <c>Data/</c> (forward-slash separated, no leading or trailing slash).
    /// Excludes transient per-run directories (such as <c>RlReplay</c> and <c>TrainingArtifacts/retraining</c>).
    /// </summary>
    public static IReadOnlyList<string> RequiredRelativeDirectories { get; } = BuildRequiredRelativeDirectories();

    private static IReadOnlyList<string> BuildRequiredRelativeDirectories()
    {
        var dirs = new List<string>
        {
            PathDiscovery.BacktestFolderName,
            PathDiscovery.BacktestFolderName + "/" + PathDiscovery.BacktestReportsFolderName,
            PathDiscovery.ConfigFolderName,
            StripDataPrefix(MarketDataSettings.DefaultDailyDataPath),
            StripDataPrefix(DrawingFileNames.FolderName),
            StripDataPrefix(DrawingFileNames.FolderName) + "/" + PathDiscovery.DrawingIconFolderName,
            PathDiscovery.DynamicPeriodDriversFolderName,
            PathDiscovery.ExperimentsFolderName,
            PathDiscovery.FundamentalsFolderName,
            PathDiscovery.IndicatorDefaultsFolderName,
            StripDataPrefix(MarketDataSettings.DefaultMetadataDataPath),
            PathDiscovery.ModelsFolderName,
            PathDiscovery.ModelsFolderName + "/" + PathDiscovery.ModelGenerationsFolderName,
            StripDataPrefix(MarketDataSettings.DefaultMonthlyDataPath),
            PathDiscovery.NotesFolderName,
            PathDiscovery.NotesFolderName + "/" + PathDiscovery.AttachmentsFolderName,
            PathDiscovery.PortfoliosFolderName,
            PredictionMonitoringSettings.DataFolderName,
            GetScreeningFolderRelativePath(),
            PathDiscovery.SearchFolderName,
            PathDiscovery.SourceIndicatorsFolderName,
            PathDiscovery.TemplatesFolderName,
        };

        foreach (string templateFolder in Enum.GetNames<TemplateType>())
        {
            dirs.Add(PathDiscovery.TemplatesFolderName + "/" + templateFolder);
        }

        dirs.Add(RlFiles.TrainingFolder);
        dirs.Add(RlFiles.TrainingFolder + "/" + RlFiles.RlFolder);
        dirs.Add(RlFiles.TrainingFolder + "/" + RlPortfolioContract.ArtifactFolder);
        dirs.Add(RlFiles.TrainingFolder + "/" + PathDiscovery.TrainingWizardArtifactsFolderName);
        dirs.Add(StripDataPrefix(MarketDataSettings.DefaultWeeklyDataPath));

        return dirs.AsReadOnly();
    }

    private static string StripDataPrefix(string path) =>
        path.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase)
            ? path.Substring(DataPrefix.Length)
            : path;

    private static string GetScreeningFolderRelativePath()
    {
        string withoutPrefix = StripDataPrefix(SmartScreenerSettings.DefaultScreeningDataPath.Replace('\\', '/'));
        int lastSlash = withoutPrefix.LastIndexOf('/');
        return lastSlash > 0 ? withoutPrefix.Substring(0, lastSlash) : withoutPrefix;
    }

    /// <summary>
    /// Idempotently creates <paramref name="dataRoot"/> and every directory in <see cref="RequiredRelativeDirectories"/>.
    /// Existing files and directories are left untouched. Storage exceptions on individual subdirectories are ignored
    /// outside UI test mode so a single restricted subfolder does not prevent startup.
    /// </summary>
    public static void EnsureAllDirectories(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        bool throwOnFailure = Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable) == "1";
        EnsureSingleDirectory(dataRoot, throwOnFailure);

        foreach (string relativeDir in RequiredRelativeDirectories)
        {
            string fullPath = Path.Combine(dataRoot, relativeDir.Replace('/', Path.DirectorySeparatorChar));
            EnsureSingleDirectory(fullPath, throwOnFailure);
        }
    }

    private static void EnsureSingleDirectory(string path, bool throwOnFailure)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }
        }
        catch (Exception ex) when (!throwOnFailure && ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            // Keep resilient behavior consistent with PathDiscovery.EnsureDirectory: individual subfolder writes fail on their own.
        }
    }
}

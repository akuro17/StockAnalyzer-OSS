using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Common;

public sealed class DataDirectoryLayoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_data_layout_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void RequiredRelativeDirectories_MatchesMsBuildTargetsAndCoversAllDomainFolders()
    {
        string repoRoot = TestRepositoryRoot.Find();
        string targetsPath = Path.Combine(repoRoot, "StockAnalyzer.Core", "FreshInstallLayout.targets");
        Assert.True(File.Exists(targetsPath));

        XDocument doc = XDocument.Load(targetsPath);
        string[] msbuildDirs = doc.Descendants("_StockAnalyzerDataDirectory")
            .Select(element => ((string)element.Attribute("Include")!).Replace('\\', '/'))
            .ToArray();

        Assert.Equal(DataDirectoryLayout.RequiredRelativeDirectories, msbuildDirs);
        Assert.Equal(40, DataDirectoryLayout.RequiredRelativeDirectories.Count);
        Assert.Equal(40, msbuildDirs.Length);
        Assert.Equal(40, DataDirectoryLayout.RequiredRelativeDirectories.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(40, msbuildDirs.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(msbuildDirs.Except(DataDirectoryLayout.RequiredRelativeDirectories, StringComparer.Ordinal));
        Assert.Empty(DataDirectoryLayout.RequiredRelativeDirectories.Except(msbuildDirs, StringComparer.Ordinal));
        Assert.DoesNotContain(DataDirectoryLayout.RequiredRelativeDirectories, d =>
            string.Equals(d, "Audit", StringComparison.OrdinalIgnoreCase)
            || string.Equals(d, "Quarantine", StringComparison.OrdinalIgnoreCase));

        // Probe exact parity guard behavior on same-count name substitution and duplicate entry
        var substituted = (string[])msbuildDirs.Clone();
        substituted[0] = substituted[0] + "_Other";
        Assert.NotEqual(DataDirectoryLayout.RequiredRelativeDirectories, substituted);
        Assert.NotEmpty(substituted.Except(DataDirectoryLayout.RequiredRelativeDirectories, StringComparer.Ordinal));

        var duplicated = (string[])msbuildDirs.Clone();
        duplicated[1] = duplicated[0];
        Assert.NotEqual(40, duplicated.Distinct(StringComparer.Ordinal).Count());

        Assert.Contains("Daily", DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains("Weekly", DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains("Monthly", DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains("Metadata", DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains(PathDiscovery.FundamentalsFolderName, DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains(PathDiscovery.NotesFolderName, DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains(PathDiscovery.PortfoliosFolderName, DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains(PathDiscovery.SearchFolderName, DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains(PredictionMonitoringSettings.DataFolderName, DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains(RlFiles.TrainingFolder + "/" + RlFiles.RlFolder, DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.Contains(RlFiles.TrainingFolder + "/" + RlPortfolioContract.ArtifactFolder, DataDirectoryLayout.RequiredRelativeDirectories);

        foreach (string templateType in Enum.GetNames<TemplateType>())
        {
            Assert.Contains($"Templates/{templateType}", DataDirectoryLayout.RequiredRelativeDirectories);
        }

        Assert.DoesNotContain("RlReplay", DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.DoesNotContain(MarketDataSettings.DefaultDailyDataPath, DataDirectoryLayout.RequiredRelativeDirectories);
        Assert.DoesNotContain(DrawingFileNames.FolderName, DataDirectoryLayout.RequiredRelativeDirectories);
    }

    [Fact]
    public void EnsureAllDirectories_IsIdempotentAndPreservesExistingFiles()
    {
        string sentinelDir = Path.Combine(_root, "Config");
        Directory.CreateDirectory(sentinelDir);
        string sentinelFile = Path.Combine(sentinelDir, "sentinel.json");
        File.WriteAllText(sentinelFile, "{\"ok\":true}");

        DataDirectoryLayout.EnsureAllDirectories(_root);
        DataDirectoryLayout.EnsureAllDirectories(_root);

        foreach (string relDir in DataDirectoryLayout.RequiredRelativeDirectories)
        {
            Assert.True(Directory.Exists(Path.Combine(_root, relDir.Replace('/', Path.DirectorySeparatorChar))), $"Missing {relDir}");
        }

        Assert.Equal("{\"ok\":true}", File.ReadAllText(sentinelFile));
    }

    [Fact]
    public void TickerListDefaults_SeedsSp500OnlyAndIsImmutable()
    {
        Assert.Equal("^GSPC", TickerListDefaults.DefaultTickerSymbol);
        Assert.Equal(new[] { "^GSPC" }, TickerListDefaults.DefaultSymbols);
        Assert.False(TickerListDefaults.DefaultSymbols is string[]);
        Assert.Throws<NotSupportedException>(() => ((System.Collections.Generic.IList<string>)TickerListDefaults.DefaultSymbols)[0] = "MSFT");
        Assert.Equal(new[] { "^GSPC" }, TickerListDefaults.CreateDefaultList());
    }

    [Fact]
    public void Io02_ResolveDataPathWithoutCreating_CreatesNoDirectoriesSidecarsOrTempEntries()
    {
        string isolatedBase = Path.Combine(_root, "noncreating_base");
        Directory.CreateDirectory(isolatedBase);
        string[] before = Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories);

        string resolved = PathDiscovery.ResolveDataPathWithoutCreating(null, "Data/Quarantine", baseDirectory: isolatedBase);

        Assert.False(Directory.Exists(resolved));
        Assert.Equal(before, Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories));
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class FreshInstallLayoutConfigurationTests : IDisposable
{
    private static readonly Lazy<string> RepoRoot = new(TestRepositoryRoot.Find);
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "sa_fresh_install_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void TickerExampleJson_ExistsWithoutBomAndContainsOnlySp500()
    {
        string examplePath = Path.Combine(RepoRoot.Value, "StockAnalyzer.Python", "tickers.example.json");
        Assert.True(File.Exists(examplePath), $"Missing {examplePath}");

        byte[] bytes = File.ReadAllBytes(examplePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "tickers.example.json must be UTF-8 without a byte order mark.");

        string[]? symbols = JsonSerializer.Deserialize<string[]>(bytes);
        Assert.Equal(TickerListDefaults.DefaultSymbols, symbols);
    }

    [Theory]
    [InlineData("StockAnalyzer.Core/StockAnalyzer.Core.csproj")]
    [InlineData("StockAnalyzer.Avalonia/StockAnalyzer.Avalonia.csproj")]
    [InlineData("StockAnalyzer.McpServer/StockAnalyzer.McpServer.csproj")]
    public void ProjectsImportFreshInstallLayoutTargets(string relativeProjectPath)
    {
        string content = File.ReadAllText(Path.Combine(RepoRoot.Value, relativeProjectPath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Contains("FreshInstallLayout.targets", content, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultDrawingAssetCopies_WriteToBuildAndPublishOutputsOnly()
    {
        var project = XDocument.Load(Path.Combine(RepoRoot.Value, "StockAnalyzer.Avalonia", "StockAnalyzer.Avalonia.csproj"));
        foreach (var (targetName, destination) in new[] {
            ("CopyDefaultDrawingAssets", @"$(TargetDir)Data\Drawings\%(RecursiveDir)"),
            ("CopyDefaultDrawingAssetsToPublish", @"$(PublishDir)Data\Drawings\%(RecursiveDir)") })
        {
            XElement target = Assert.Single(project.Root!.Elements("Target"), e => (string?)e.Attribute("Name") == targetName);
            XElement copy = Assert.Single(target.Elements("Copy"));
            Assert.Equal(destination, (string?)copy.Attribute("DestinationFolder"));
            Assert.Null(copy.Attribute("DestinationFiles"));
        }
    }

    [Fact]
    public void RepoSeedTarget_OnlyCopiesMissingSourceAppSettings()
    {
        XElement seed = FindTarget("EnsureFreshInstallRepoSeedFiles");
        Assert.Equal("PrepareForBuild", (string?)seed.Attribute("BeforeTargets"));
        Assert.Equal("'$(IsFreshInstallRepoRootOwner)' == 'true'", (string?)seed.Attribute("Condition"));

        // Assert the entire write surface: a second task could provision the source Data tree.
        XElement copy = Assert.Single(seed.Elements());
        Assert.Equal("Copy", copy.Name.LocalName);
        const string example = "$(_FreshInstallRepoRoot)/StockAnalyzer.Avalonia/appsettings.example.json";
        const string destination = "$(_FreshInstallRepoRoot)/StockAnalyzer.Avalonia/appsettings.json";
        Assert.Equal(example, (string?)copy.Attribute("SourceFiles"));
        Assert.Equal(destination, (string?)copy.Attribute("DestinationFiles"));
        Assert.Equal($"Exists('{example}') And !Exists('{destination}')", (string?)copy.Attribute("Condition"));
    }

    [Theory]
    [InlineData("EnsureFreshInstallBuildOutput", "Build", "$(TargetDir)")]
    [InlineData("EnsureFreshInstallPublishOutput", "Publish", "$(PublishDir)")]
    public void OutputTarget_ProvisionsSharedLayoutAndOnlyCopiesMissingSettings(
        string name, string afterTarget, string output)
    {
        XElement target = FindTarget(name);
        Assert.Equal(afterTarget, (string?)target.Attribute("AfterTargets"));
        Assert.Equal($"'$(IsFreshInstallAppHost)' == 'true' And '{output}' != ''", (string?)target.Attribute("Condition"));

        string[] directories = target.Elements("MakeDir").Select(e => (string)e.Attribute("Directories")!).ToArray();
        Assert.Equal(new[] { $"@(_StockAnalyzerDataDirectory->'{output}Data/%(Identity)')", $"{output}StockAnalyzer.Python" }
            .Order(StringComparer.Ordinal), directories.Order(StringComparer.Ordinal));
        XElement copy = Assert.Single(target.Elements("Copy"));
        const string source = "$(_FreshInstallAppSettingsSource)";
        Assert.Equal(source, (string?)copy.Attribute("SourceFiles"));
        Assert.Equal($"{output}appsettings.json", (string?)copy.Attribute("DestinationFiles"));
        Assert.Equal($"Exists('{source}') And !Exists('{output}appsettings.json')", (string?)copy.Attribute("Condition"));
    }

    private static XElement FindTarget(string name) =>
        XDocument.Load(Path.Combine(RepoRoot.Value, "StockAnalyzer.Core", "FreshInstallLayout.targets"))
            .Root!.Elements("Target").Single(element => (string?)element.Attribute("Name") == name);

    [Fact]
    public void FreshInstallLayoutTargets_ExcludesTickersJsonAndDoesNotSeedOrCopyIt()
    {
        string targetsPath = Path.Combine(RepoRoot.Value, "StockAnalyzer.Core", "FreshInstallLayout.targets");
        string targets = File.ReadAllText(targetsPath);
        Assert.Contains(@"..\StockAnalyzer.Python\tickers.json", targets, StringComparison.Ordinal);
        Assert.DoesNotContain(@"DestinationFiles=""$(_FreshInstallRepoRoot)/StockAnalyzer.Python/tickers.json""", targets, StringComparison.Ordinal);
        Assert.DoesNotContain(@"DestinationFiles=""$(TargetDir)StockAnalyzer.Python/tickers.json""", targets, StringComparison.Ordinal);
        Assert.DoesNotContain(@"DestinationFiles=""$(PublishDir)StockAnalyzer.Python/tickers.json""", targets, StringComparison.Ordinal);

        XDocument targetsDoc = XDocument.Load(targetsPath);
        string? sharedExcludesRaw = targetsDoc.Descendants("_FreshInstallPythonExcludes").FirstOrDefault()?.Value;
        Assert.False(string.IsNullOrWhiteSpace(sharedExcludesRaw));

        XDocument avaloniaDoc = XDocument.Load(Path.Combine(RepoRoot.Value, "StockAnalyzer.Avalonia", "StockAnalyzer.Avalonia.csproj"));
        XElement pythonNone = Assert.Single(avaloniaDoc.Descendants("None"), e => (string?)e.Attribute("Include") == @"..\StockAnalyzer.Python\**\*");
        string? avaloniaExcludesRaw = (string?)pythonNone.Attribute("Exclude");
        Assert.False(string.IsNullOrWhiteSpace(avaloniaExcludesRaw));

        string[] sharedExcludes = sharedExcludesRaw!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] avaloniaExcludes = avaloniaExcludesRaw!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(sharedExcludes.Order(StringComparer.Ordinal), avaloniaExcludes.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(".github/workflows/publish-dev.yml")]
    [InlineData(".github/workflows/publish-release.yml")]
    public void PublishWorkflows_VerifyFreshInstallDataTreeAndAbsenceOfTickersJsonInZipEntries(string relativeWorkflowPath)
    {
        string content = File.ReadAllText(Path.Combine(RepoRoot.Value, relativeWorkflowPath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Contains("Verify fresh install Data directories and absence of tickers.json in publish output", content, StringComparison.Ordinal);
        Assert.Contains("Verify fresh install entries in ZIP archive", content, StringComparison.Ordinal);
        Assert.Contains("StockAnalyzer.Python/tickers.json must not be bundled in ./publish", content, StringComparison.Ordinal);
        Assert.Contains("StockAnalyzer.Python/tickers.json must not be included in ZIP archive", content, StringComparison.Ordinal);
        Assert.Contains("if ($entries.Contains('StockAnalyzer.Python/tickers.json'))", content, StringComparison.Ordinal);
        Assert.Contains("StockAnalyzer.Python/tickers.example.json", content, StringComparison.Ordinal);
        Assert.Contains("StockAnalyzer.Core/FreshInstallLayout.targets", content, StringComparison.Ordinal);
        Assert.Contains("_StockAnalyzerDataDirectory", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AvaloniaProject_DoesNotDuplicateCopyAppSettingsTarget()
    {
        string avaloniaCsproj = File.ReadAllText(Path.Combine(RepoRoot.Value, "StockAnalyzer.Avalonia", "StockAnalyzer.Avalonia.csproj"));
        Assert.DoesNotContain("CopyAppSettings", avaloniaCsproj, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FreshInstallLayout_RequiresStartupCreationForTickersJsonAndReturnsSp500WithoutMutationsAfterInit()
    {
        string dataRoot = Path.Combine(_tempRoot, "Data");
        DataDirectoryLayout.EnsureAllDirectories(dataRoot);
        string pythonDir = Path.Combine(_tempRoot, "StockAnalyzer.Python");
        Directory.CreateDirectory(pythonDir);
        string tickersPath = Path.Combine(pythonDir, "tickers.json");

        var settings = new MarketDataSettings
        {
            DailyDataPath = Path.Combine(dataRoot, "Daily"),
            WeeklyDataPath = Path.Combine(dataRoot, "Weekly"),
            MonthlyDataPath = Path.Combine(dataRoot, "Monthly"),
            MetadataPath = Path.Combine(dataRoot, "Metadata"),
            TickerListPath = tickersPath,
        };

        // Pre-launch fresh package: tickers.json does not exist yet and ReadOnlyDataTree must not create it.
        ReadOnlyDataTree beforeLaunch = ReadOnlyDataTree.Probe(settings);
        Assert.False(beforeLaunch.IsComplete);
        Assert.Equal(new[] { nameof(MarketDataSettings.TickerListPath) }, beforeLaunch.MissingItems);
        Assert.False(File.Exists(tickersPath));

        // Writable GUI startup creates tickers.json with ["^GSPC"] when missing.
        using (var db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance))
        {
            _ = new ParquetMarketDataProvider(
                db,
                UnavailablePythonService.Instance,
                Options.Create(settings),
                NullLogger<ParquetMarketDataProvider>.Instance);
        }
        Assert.True(File.Exists(tickersPath));

        ReadOnlyDataTree tree = ReadOnlyDataTree.Probe(settings);
        Assert.True(tree.IsComplete);
        Assert.Empty(tree.MissingItems);

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MarketDataSettings:DailyDataPath"] = settings.DailyDataPath,
                ["MarketDataSettings:WeeklyDataPath"] = settings.WeeklyDataPath,
                ["MarketDataSettings:MonthlyDataPath"] = settings.MonthlyDataPath,
                ["MarketDataSettings:MetadataPath"] = settings.MetadataPath,
                ["MarketDataSettings:TickerListPath"] = settings.TickerListPath,
            })
            .Build();

        IReadOnlyList<string> snapshotBefore = ReadOnlyDataTreeFixture.SnapshotOf(_tempRoot);

        using ServiceProvider provider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(configuration).BuildServiceProvider();
        var gateway = provider.GetRequiredService<IReadOnlyStockAnalyzerGateway>();

        IReadOnlyList<string> tickers = await gateway.GetAvailableTickersAsync();
        Assert.Equal(new[] { "^GSPC" }, tickers);

        IReadOnlyList<CandleData> candles = await gateway.GetCandlesAsync("^GSPC", TimeFrame.D1, 10);
        Assert.Empty(candles);

        Assert.Equal(snapshotBefore, ReadOnlyDataTreeFixture.SnapshotOf(_tempRoot));
    }

    [Fact]
    public async Task FreshInstallLayout_ReadOnlyHostWithoutTickersJson_NeverCreatesTickersJsonAndServesStoredData()
    {
        string dataRoot = Path.Combine(_tempRoot, "Data");
        DataDirectoryLayout.EnsureAllDirectories(dataRoot);
        string pythonDir = Path.Combine(_tempRoot, "StockAnalyzer.Python");
        Directory.CreateDirectory(pythonDir);
        string tickersPath = Path.Combine(pythonDir, "tickers.json");

        var settings = new MarketDataSettings
        {
            DailyDataPath = Path.Combine(dataRoot, "Daily"),
            WeeklyDataPath = Path.Combine(dataRoot, "Weekly"),
            MonthlyDataPath = Path.Combine(dataRoot, "Monthly"),
            MetadataPath = Path.Combine(dataRoot, "Metadata"),
            TickerListPath = tickersPath,
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MarketDataSettings:DailyDataPath"] = settings.DailyDataPath,
                ["MarketDataSettings:WeeklyDataPath"] = settings.WeeklyDataPath,
                ["MarketDataSettings:MonthlyDataPath"] = settings.MonthlyDataPath,
                ["MarketDataSettings:MetadataPath"] = settings.MetadataPath,
                ["MarketDataSettings:TickerListPath"] = settings.TickerListPath,
            })
            .Build();

        // 1. Fresh install with empty Data/Daily and no tickers.json: returns empty without creating tickers.json.
        IReadOnlyList<string> emptySnapshot = ReadOnlyDataTreeFixture.SnapshotOf(_tempRoot);
        using (ServiceProvider provider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(configuration).BuildServiceProvider())
        {
            var tree = provider.GetRequiredService<ReadOnlyDataTree>();
            Assert.False(tree.IsComplete);
            Assert.True(tree.AreDataDirectoriesComplete);

            var gateway = provider.GetRequiredService<IReadOnlyStockAnalyzerGateway>();
            Assert.Empty(await gateway.GetAvailableTickersAsync());
        }

        Assert.False(File.Exists(tickersPath));
        Assert.Equal(emptySnapshot, ReadOnlyDataTreeFixture.SnapshotOf(_tempRoot));

        // 2. Stored Data/Daily parquet without tickers.json: discovers stored symbols and serves bars without creating tickers.json.
        ParquetFixtureBuilder.SeedDailyOhlcv(settings.DailyDataPath, "MSFT", days: 10);
        IReadOnlyList<string> seededSnapshot = ReadOnlyDataTreeFixture.SnapshotOf(_tempRoot);
        using (ServiceProvider provider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(configuration).BuildServiceProvider())
        {
            var gateway = provider.GetRequiredService<IReadOnlyStockAnalyzerGateway>();
            Assert.Equal(new[] { "MSFT" }, await gateway.GetAvailableTickersAsync());
            Assert.Equal(10, (await gateway.GetCandlesAsync("MSFT", TimeFrame.D1, 10)).Count);
        }

        Assert.False(File.Exists(tickersPath));
        Assert.Equal(seededSnapshot, ReadOnlyDataTreeFixture.SnapshotOf(_tempRoot));
    }
}

public sealed class FreshInstallLayoutPrivateReleaseTests
{
    [PrerequisiteFact]
    public void OssExportScript_ScrubsLocalTickersWithoutSeedingTickersJson()
    {
        string scriptPath = TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
            ".agent", "skills", "sa_release_file", "scripts", "prepare_oss_files.ps1");
        string script = File.ReadAllText(scriptPath);
        Assert.Contains("tickers.example.json", script, StringComparison.Ordinal);
        Assert.Contains("Remove-Item -Path $TickersJsonPath -Force", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Copy-Item -Path $TickersExamplePath -Destination $TickersJsonPath", script, StringComparison.Ordinal);
    }
}

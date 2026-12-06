using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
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
    public void OssExportScript_SeedsDefaultTickersFromExampleAfterScrubbingLocalTickers()
    {
        string script = File.ReadAllText(Path.Combine(RepoRoot.Value, ".agent", "skills", "sa_release_file", "scripts", "prepare_oss_files.ps1"));
        Assert.Contains("tickers.example.json", script, StringComparison.Ordinal);
        Assert.Contains("Remove-Item -Path $TickersJsonPath -Force", script, StringComparison.Ordinal);
        Assert.Contains("Copy-Item -Path $TickersExamplePath -Destination $TickersJsonPath -Force", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".github/workflows/publish-dev.yml")]
    [InlineData(".github/workflows/publish-release.yml")]
    public void PublishWorkflows_VerifyFreshInstallDataTreeAndZipEntries(string relativeWorkflowPath)
    {
        string content = File.ReadAllText(Path.Combine(RepoRoot.Value, relativeWorkflowPath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Contains("Verify fresh install Data directories and tickers.json in publish output", content, StringComparison.Ordinal);
        Assert.Contains("Verify fresh install entries in ZIP archive", content, StringComparison.Ordinal);
        Assert.Contains("StockAnalyzer.Python/tickers.json", content, StringComparison.Ordinal);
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
    public async Task FreshInstallLayout_IsCompleteForReadOnlyMcpGatewayAndReturnsSp500WithoutMutations()
    {
        string dataRoot = Path.Combine(_tempRoot, "Data");
        DataDirectoryLayout.EnsureAllDirectories(dataRoot);
        string pythonDir = Path.Combine(_tempRoot, "StockAnalyzer.Python");
        Directory.CreateDirectory(pythonDir);
        string tickersPath = Path.Combine(pythonDir, "tickers.json");
        File.Copy(Path.Combine(RepoRoot.Value, "StockAnalyzer.Python", "tickers.example.json"), tickersPath);

        var settings = new MarketDataSettings
        {
            DailyDataPath = Path.Combine(dataRoot, "Daily"),
            WeeklyDataPath = Path.Combine(dataRoot, "Weekly"),
            MonthlyDataPath = Path.Combine(dataRoot, "Monthly"),
            MetadataPath = Path.Combine(dataRoot, "Metadata"),
            TickerListPath = tickersPath,
        };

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
}

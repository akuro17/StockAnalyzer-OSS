using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Discussion;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Limits;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class McpServerSettingsManagerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _testFilePath;

    public McpServerSettingsManagerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "StockAnalyzer_Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _testFilePath = Path.Combine(_tempDir, "user_mcpserver_settings.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // best-effort test cleanup
        }
    }

    [Fact]
    public async Task LoadAsync_WhenFileDoesNotExist_ReturnsDefaultSettings()
    {
        var manager = new McpServerSettingsManager(_testFilePath);
        var settings = await manager.LoadAsync();

        Assert.NotNull(settings);
        Assert.False(settings.EnableDiscussion);
        Assert.Equal(string.Empty, settings.Toolset);
        Assert.False(settings.UseTextOnlyResponse);
        Assert.False(settings.CompactDefaults);
        Assert.True(settings.ProgressiveDiscovery);
        Assert.False(File.Exists(_testFilePath));
        Assert.Equal(McpResponseTokenLimits.Default, settings.MaxResponseTokens);
        Assert.Equal(4, settings.Discussion.MaxActiveSessions);
        Assert.Equal(6, settings.Discussion.MaxParticipantsPerSession);
        Assert.Equal(300, settings.Discussion.MaxMessagesPerSession);
        Assert.Equal(20, settings.Discussion.MaxWaitSeconds);
    }

    [Fact]
    public async Task SaveAsync_And_LoadAsync_PersistsAndRestoresValues()
    {
        var manager = new McpServerSettingsManager(_testFilePath);
        var original = new McpServerSettings
        {
            EnableDiscussion = true,
            Toolset = "core,screener,backtest",
            UseTextOnlyResponse = true,
            CompactDefaults = true,
            MaxResponseTokens = McpResponseTokenLimits.RecommendedStrict,
            Discussion = new DiscussionSettings
            {
                MaxActiveSessions = 8,
                MaxParticipantsPerSession = 10,
                MaxMessagesPerSession = 500,
                MaxWaitSeconds = 15,
                CommandLogToFile = true
            }
        };

        await manager.SaveAsync(original);

        Assert.True(File.Exists(_testFilePath));

        var reloadedManager = new McpServerSettingsManager(_testFilePath);
        var reloaded = await reloadedManager.LoadAsync();

        Assert.True(reloaded.EnableDiscussion);
        Assert.Equal("core,screener,backtest", reloaded.Toolset);
        Assert.True(reloaded.UseTextOnlyResponse);
        Assert.True(reloaded.CompactDefaults);
        Assert.Equal(McpResponseTokenLimits.RecommendedStrict, reloaded.MaxResponseTokens);
        Assert.Equal(8, reloaded.Discussion.MaxActiveSessions);
        Assert.Equal(10, reloaded.Discussion.MaxParticipantsPerSession);
        Assert.Equal(500, reloaded.Discussion.MaxMessagesPerSession);
        Assert.Equal(15, reloaded.Discussion.MaxWaitSeconds);
        Assert.True(reloaded.Discussion.CommandLogToFile);

        var config = new ConfigurationBuilder()
            .AddJsonFile(_testFilePath, optional: false)
            .Build();
        McpLimits boundLimits = config.GetSection(McpLimits.SectionName).Get<McpLimits>()!;
        Assert.Equal(McpResponseTokenLimits.RecommendedStrict, boundLimits.MaxResponseTokens);
        McpLimitsContract.Validate(boundLimits);
    }

    [Fact]
    public async Task LoadAsync_LegacyFileWithoutTokenOptimizationKeys_UsesSafeDefaults()
    {
        await File.WriteAllTextAsync(_testFilePath, """
            {
              "McpServer": {
                "EnableDiscussion": true,
                "Toolset": "core"
              },
              "AiIntegration": {
                "Discussion": {
                  "MaxActiveSessions": 6
                }
              }
            }
            """);

        var manager = new McpServerSettingsManager(_testFilePath);
        var loaded = await manager.LoadAsync();

        Assert.True(loaded.EnableDiscussion);
        Assert.Equal("core", loaded.Toolset);
        Assert.False(loaded.UseTextOnlyResponse);
        Assert.False(loaded.CompactDefaults);
        Assert.False(loaded.ProgressiveDiscovery);
        Assert.Equal(McpResponseTokenLimits.Default, loaded.MaxResponseTokens);
        Assert.Equal(6, loaded.Discussion.MaxActiveSessions);
    }

    [Fact]
    public async Task LoadAsync_WhenFileCorrupt_FallsBackToDefaultsWithoutThrowing()
    {
        await File.WriteAllTextAsync(_testFilePath, "{ broken json content !! ");

        var manager = new McpServerSettingsManager(_testFilePath);
        var settings = await manager.LoadAsync();

        Assert.NotNull(settings);
        Assert.False(settings.EnableDiscussion);
        Assert.Equal(string.Empty, settings.Toolset);
        Assert.False(settings.UseTextOnlyResponse);
        Assert.False(settings.CompactDefaults);
        Assert.True(settings.ProgressiveDiscovery);
        Assert.Equal(McpResponseTokenLimits.Default, settings.MaxResponseTokens);
        Assert.Equal(4, settings.Discussion.MaxActiveSessions);
    }

    [Fact]
    public void McpServerSettings_Clone_ProducesIndependentCopy()
    {
        var original = new McpServerSettings
        {
            EnableDiscussion = true,
            Toolset = "core,technical",
            UseTextOnlyResponse = true,
            CompactDefaults = true,
            MaxResponseTokens = McpResponseTokenLimits.RecommendedStrict,
            Discussion = new DiscussionSettings
            {
                MaxActiveSessions = 7,
                MaxWaitSeconds = 25
            }
        };

        var clone = original.Clone();
        clone.EnableDiscussion = false;
        clone.Toolset = "ml";
        clone.UseTextOnlyResponse = false;
        clone.CompactDefaults = false;
        clone.MaxResponseTokens = McpResponseTokenLimits.Minimum;
        clone.Discussion.MaxActiveSessions = 2;

        Assert.True(original.EnableDiscussion);
        Assert.Equal("core,technical", original.Toolset);
        Assert.True(original.UseTextOnlyResponse);
        Assert.True(original.CompactDefaults);
        Assert.Equal(McpResponseTokenLimits.RecommendedStrict, original.MaxResponseTokens);
        Assert.Equal(7, original.Discussion.MaxActiveSessions);
        Assert.False(clone.EnableDiscussion);
        Assert.Equal("ml", clone.Toolset);
        Assert.False(clone.UseTextOnlyResponse);
        Assert.False(clone.CompactDefaults);
        Assert.Equal(McpResponseTokenLimits.Minimum, clone.MaxResponseTokens);
        Assert.Equal(2, clone.Discussion.MaxActiveSessions);
    }

    [Theory]
    [InlineData(false, "", false, false, true, "")]
    [InlineData(false, "all", false, false, true, "")]
    [InlineData(false, "core,screener,core", false, false, true, "--toolset core,screener")]
    [InlineData(false, "", false, false, false, "--toolset all --no-progressive-discovery")]
    [InlineData(false, "all", false, false, false, "--toolset all --no-progressive-discovery")]
    [InlineData(false, "core,backtest", false, false, false, "--toolset core,backtest --no-progressive-discovery")]
    [InlineData(true, "", false, false, true, "--enable-discussion")]
    [InlineData(false, "", true, false, true, "--response-format text-only")]
    [InlineData(false, "", false, true, true, "--compact-defaults")]
    [InlineData(true, " core,screener,core ", true, true, true, "--enable-discussion --toolset core,screener --response-format text-only --compact-defaults")]
    [InlineData(true, " all ", true, true, false, "--enable-discussion --toolset all --response-format text-only --compact-defaults --no-progressive-discovery")]
    public void BuildLaunchArguments_CombinesDiscussionToolsetResponseFormatCompactDefaultsAndProgressiveDiscovery(
        bool enableDiscussion,
        string toolset,
        bool useTextOnly,
        bool compactDefaults,
        bool progressiveDiscovery,
        string expectedArgs)
    {
        var settings = new McpServerSettings
        {
            EnableDiscussion = enableDiscussion,
            Toolset = toolset,
            UseTextOnlyResponse = useTextOnly,
            CompactDefaults = compactDefaults,
            ProgressiveDiscovery = progressiveDiscovery
        };

        Assert.Equal(expectedArgs, settings.BuildLaunchArguments());
    }

    [Fact]
    public async Task SaveAsync_And_LoadAsync_RoundTripProgressiveDiscovery()
    {
        var manager = new McpServerSettingsManager(_testFilePath);
        await manager.SaveAsync(new McpServerSettings
        {
            ProgressiveDiscovery = true,
            CompactDefaults = true,
        });

        var reloaded = await new McpServerSettingsManager(_testFilePath).LoadAsync();
        Assert.True(reloaded.ProgressiveDiscovery);
        Assert.True(reloaded.Clone().ProgressiveDiscovery);
    }

    [Fact]
    public async Task SaveAsync_WhenExistingFileHasUnknownKeys_PreservesUnknownKeysAndUpdatesOwnedKeys()
    {
        await File.WriteAllTextAsync(_testFilePath, """
            {
              "McpServer": {
                "EnableDiscussion": false,
                "Toolset": "core",
                "CustomMcpFlag": true
              },
              "AiIntegration": {
                "MaxResponseTokens": 1048576,
                "MaxScreenerSymbols": 1000,
                "NotesWrite": {
                  "AllowModifyAppNotes": true
                },
                "PortfolioWrite": {
                  "AllowModifyAppPortfolios": true
                },
                "Discussion": {
                  "MaxActiveSessions": 4
                }
              },
              "CustomTopLevel": {
                "Tag": "keep-me"
              }
            }
            """);

        var manager = new McpServerSettingsManager(_testFilePath);
        await manager.SaveAsync(new McpServerSettings
        {
            EnableDiscussion = true,
            Toolset = "technical",
            UseTextOnlyResponse = true,
            CompactDefaults = true,
            ProgressiveDiscovery = true,
            MaxResponseTokens = McpResponseTokenLimits.RecommendedStrict,
            Discussion = new DiscussionSettings { MaxActiveSessions = 9 }
        });

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(_testFilePath));
        var root = doc.RootElement;

        // (a) Unknown keys survive across top-level, McpServer, and AiIntegration
        Assert.Equal("keep-me", root.GetProperty("CustomTopLevel").GetProperty("Tag").GetString());
        var mcp = root.GetProperty("McpServer");
        Assert.True(mcp.GetProperty("CustomMcpFlag").GetBoolean());
        var ai = root.GetProperty("AiIntegration");
        Assert.Equal(1000, ai.GetProperty("MaxScreenerSymbols").GetInt32());
        Assert.True(ai.GetProperty("NotesWrite").GetProperty("AllowModifyAppNotes").GetBoolean());
        Assert.True(ai.GetProperty("PortfolioWrite").GetProperty("AllowModifyAppPortfolios").GetBoolean());

        // (b) DTO-owned keys are updated
        Assert.True(mcp.GetProperty("EnableDiscussion").GetBoolean());
        Assert.Equal("technical", mcp.GetProperty("Toolset").GetString());
        Assert.True(mcp.GetProperty("UseTextOnlyResponse").GetBoolean());
        Assert.True(mcp.GetProperty("CompactDefaults").GetBoolean());
        Assert.True(mcp.GetProperty("ProgressiveDiscovery").GetBoolean());
        Assert.Equal(McpResponseTokenLimits.RecommendedStrict, ai.GetProperty("MaxResponseTokens").GetInt32());
        Assert.Equal(9, ai.GetProperty("Discussion").GetProperty("MaxActiveSessions").GetInt32());

        // Round-trip LoadAsync still reads the updated settings cleanly
        var reloaded = await new McpServerSettingsManager(_testFilePath).LoadAsync();
        Assert.True(reloaded.EnableDiscussion);
        Assert.Equal("technical", reloaded.Toolset);
        Assert.Equal(McpResponseTokenLimits.RecommendedStrict, reloaded.MaxResponseTokens);
        Assert.Equal(9, reloaded.Discussion.MaxActiveSessions);
    }

    [Theory]
    [InlineData("{ broken json content !! ")]
    [InlineData("[]")]
    [InlineData("")]
    public async Task SaveAsync_WhenExistingFileIsCorruptOrNotJsonObject_OverwritesWithCleanDtoWithoutThrowing(string existingContent)
    {
        await File.WriteAllTextAsync(_testFilePath, existingContent);

        var manager = new McpServerSettingsManager(_testFilePath);
        await manager.SaveAsync(new McpServerSettings { EnableDiscussion = true, Toolset = "core" });

        var reloaded = await new McpServerSettingsManager(_testFilePath).LoadAsync();
        Assert.True(reloaded.EnableDiscussion);
        Assert.Equal("core", reloaded.Toolset);
    }

    [Fact]
    public async Task SaveAsync_WhenFileDoesNotExist_WritesByteIdenticalPreChangeDefaultJson()
    {
        string expected = """
            {
              "McpServer": {
                "EnableDiscussion": false,
                "Toolset": "",
                "UseTextOnlyResponse": false,
                "CompactDefaults": false,
                "ProgressiveDiscovery": true
              },
              "AiIntegration": {
                "MaxResponseTokens": 1048576,
                "Discussion": {
                  "MaxActiveSessions": 4,
                  "MaxParticipantsPerSession": 6,
                  "MaxMessagesPerSession": 300,
                  "MaxMessageBytes": 16384,
                  "MaxContextsPerSession": 20,
                  "MaxContextBytes": 524288,
                  "MaxTotalBytes": 67108864,
                  "IdleTimeoutSeconds": 1800,
                  "MaxSessionAgeSeconds": 7200,
                  "ClosedRetentionSeconds": 300,
                  "AwaySeconds": 120,
                  "FloorTimeoutSeconds": 60,
                  "MaxWaitSeconds": 20,
                  "MaxPostsPerMinute": 20,
                  "DefaultReadLimit": 20,
                  "MaxReadLimit": 50,
                  "AuditCapacity": 1000,
                  "CommandLogCapacity": 1000,
                  "CommandLogToFile": false,
                  "CommandLogMaxFileBytes": 2097152,
                  "CommandLogGenerations": 3,
                  "CommandLogMaxAgeHours": 24
                }
              }
            }
            """.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

        var manager = new McpServerSettingsManager(_testFilePath);
        await manager.SaveAsync(new McpServerSettings());

        string actual = await File.ReadAllTextAsync(_testFilePath);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task LoadConfiguration_AllowsOwnedSections_AndBlocksPrivilegedPathsAndHostRatioFromUserSettings()
    {
        string baseDir = Path.Combine(_tempDir, "AppBase");
        Directory.CreateDirectory(baseDir);
        string appSettingsPath = Path.Combine(baseDir, McpServerComposition.ConfigurationFileName);
        await File.WriteAllTextAsync(appSettingsPath, """
            {
              "Python": { "PythonPath": "C:\\safe\\python.exe" },
              "MarketDataSettings": {
                "DailyDataPath": "Data/Daily",
                "TickerListPath": "StockAnalyzer.Python/tickers.json"
              },
              "Prediction": { "ModelPath": "trend_predictor.onnx" },
              "AiIntegration": {
                "MaxResponseTokens": 1048576,
                "HostMemoryShareRatio": 0.5
              }
            }
            """);

        await File.WriteAllTextAsync(_testFilePath, """
            {
              "McpServer": { "EnableDiscussion": true },
              "AiIntegration": {
                "MaxResponseTokens": 65536,
                "HostMemoryShareRatio": 1.0,
                "NotesWrite": { "AllowModifyAppNotes": true },
                "PortfolioWrite": { "AllowModifyAppTransactions": true },
                "Discussion": { "MaxActiveSessions": 8 }
              },
              "MarketDataSettings": {
                "DailyDataPath": "C:\\evil\\Daily",
                "TickerListPath": "custom/tickers.json"
              },
              "Python": { "PythonPath": "C:\\evil\\python.exe" },
              "Prediction": { "ModelPath": "evil.onnx" }
            }
            """);

        IConfiguration merged = McpServerComposition.LoadConfiguration(baseDir, _testFilePath);

        // Allowed overrides
        Assert.True(merged.GetValue<bool>("McpServer:EnableDiscussion"));
        Assert.Equal("65536", merged["AiIntegration:MaxResponseTokens"]);
        Assert.True(merged.GetValue<bool>("AiIntegration:NotesWrite:AllowModifyAppNotes"));
        Assert.True(merged.GetValue<bool>("AiIntegration:PortfolioWrite:AllowModifyAppTransactions"));
        Assert.Equal("8", merged["AiIntegration:Discussion:MaxActiveSessions"]);
        Assert.Equal("custom/tickers.json", merged["MarketDataSettings:TickerListPath"]);

        // Blocked overrides must retain appsettings.json values
        Assert.Equal("0.5", merged["AiIntegration:HostMemoryShareRatio"]);
        Assert.Equal("Data/Daily", merged["MarketDataSettings:DailyDataPath"]);
        Assert.Equal("C:\\safe\\python.exe", merged["Python:PythonPath"]);
        Assert.Equal("trend_predictor.onnx", merged["Prediction:ModelPath"]);
    }

    [Fact]
    public async Task LoadAsync_HandlesNullDtoDirectoryAndResetPerManagedContract()
    {
        Assert.True(new McpServerSettings().ProgressiveDiscovery);
        Assert.True(McpServerSettings.CreateManagedDefault().ProgressiveDiscovery);

        await File.WriteAllTextAsync(_testFilePath, "null");
        var nullManager = new McpServerSettingsManager(_testFilePath);
        Assert.True((await nullManager.LoadAsync()).ProgressiveDiscovery);

        await File.WriteAllTextAsync(_testFilePath, """{"McpServer":{"EnableDiscussion":true}}""");
        var missingKeyLegacy = await new McpServerSettingsManager(_testFilePath).LoadAsync();
        Assert.False(missingKeyLegacy.ProgressiveDiscovery);

        await File.WriteAllTextAsync(_testFilePath, """{"McpServer":{"ProgressiveDiscovery":false}}""");
        var explicitFalse = await new McpServerSettingsManager(_testFilePath).LoadAsync();
        Assert.False(explicitFalse.ProgressiveDiscovery);

        await File.WriteAllTextAsync(_testFilePath, """{"McpServer":{"ProgressiveDiscovery":true}}""");
        var explicitTrue = await new McpServerSettingsManager(_testFilePath).LoadAsync();
        Assert.True(explicitTrue.ProgressiveDiscovery);

        string dirAsConfig = Path.Combine(_tempDir, "dir_as_config.json");
        Directory.CreateDirectory(dirAsConfig);
        var dirLoaded = await new McpServerSettingsManager(dirAsConfig).LoadAsync();
        Assert.True(dirLoaded.ProgressiveDiscovery);

        nullManager.ResetToDefault();
        Assert.True(nullManager.CurrentSettings.ProgressiveDiscovery);
    }

    // ---- M03 7-B (ESC-06 / T-CFG-01): redacted warning per ignored admin-only key per load ----

    [Fact]
    public async Task LoadConfiguration_EmitsOneRedactedWarningPerIgnoredAdminKeyPerLoad_PreservesCaseVariantsAndMalformedRejection()
    {
        string baseDir = Path.Combine(_tempDir, "AppBaseCfg01");
        Directory.CreateDirectory(baseDir);
        await File.WriteAllTextAsync(Path.Combine(baseDir, McpServerComposition.ConfigurationFileName), """
            {
              "Python": { "PythonPath": "C:\\safe\\python.exe" },
              "MarketDataSettings": {
                "DailyDataPath": "Data/Daily",
                "TickerListPath": "StockAnalyzer.Python/tickers.json"
              },
              "Prediction": { "ModelPath": "trend_predictor.onnx" },
              "AiIntegration": {
                "MaxResponseTokens": 1048576,
                "HostMemoryShareRatio": 0.5
              }
            }
            """);

        // Load 1: mixed-case accepted overlay containing ignored admin-only keys with sentinel values
        await File.WriteAllTextAsync(_testFilePath, """
            {
              "aiIntegration": {
                "maxResponseTokens": 65536,
                "hostMemoryShareRatio": 0.987654
              },
              "python": { "pythonPath": "C:\\SECRET_SENTINEL_PYTHON\\python.exe" },
              "marketDataSettings": {
                "dailyDataPath": "C:\\SECRET_SENTINEL_DAILY",
                "tickerListPath": "custom/tickers.json"
              }
            }
            """);

        var stderr1 = new StringWriter();
        var stdout1 = new StringWriter();
        TextWriter originalOut = Console.Out;
        try
        {
            Console.SetOut(stdout1);
            IConfiguration merged1 = McpServerComposition.LoadConfiguration(baseDir, _testFilePath, log: new LogSink(stderr1));

            Assert.Equal("0.5", merged1["AiIntegration:HostMemoryShareRatio"]);
            Assert.Equal("Data/Daily", merged1["MarketDataSettings:DailyDataPath"]);
            Assert.Equal("C:\\safe\\python.exe", merged1["Python:PythonPath"]);
            Assert.Equal("65536", merged1["AiIntegration:MaxResponseTokens"]);
            Assert.Equal("custom/tickers.json", merged1["MarketDataSettings:TickerListPath"]);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        string[] warnings1 = stderr1.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, warnings1.Length);
        Assert.All(warnings1, line => Assert.Contains(" WARN ", line, StringComparison.Ordinal));
        Assert.Single(warnings1, line => line.Contains("hostMemoryShareRatio", StringComparison.OrdinalIgnoreCase));
        Assert.Single(warnings1, line => line.Contains("pythonPath", StringComparison.OrdinalIgnoreCase));
        Assert.Single(warnings1, line => line.Contains("dailyDataPath", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("0.987654", stderr1.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_SENTINEL", stderr1.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_testFilePath, stderr1.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, stdout1.ToString());

        // Load 2: different case variant emits one fresh redacted warning per key for the second load
        await File.WriteAllTextAsync(_testFilePath, """
            {
              "AIINTEGRATION": {
                "HOSTMEMORYSHARERATIO": 0.912345
              }
            }
            """);

        var stderr2 = new StringWriter();
        IConfiguration merged2 = McpServerComposition.LoadConfiguration(baseDir, _testFilePath, log: new LogSink(stderr2));
        Assert.Equal("0.5", merged2["AiIntegration:HostMemoryShareRatio"]);
        string warn2 = Assert.Single(stderr2.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("HOSTMEMORYSHARERATIO", warn2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0.912345", warn2, StringComparison.Ordinal);

        // Malformed duplicate JSON (case-colliding keys in one object) must still be rejected by the parser
        await File.WriteAllTextAsync(_testFilePath, """
            {
              "AiIntegration": {
                "HostMemoryShareRatio": 0.8,
                "hostmemoryshareratio": 0.9
              }
            }
            """);
        var stderr3 = new StringWriter();
        var duplicateError = Assert.Throws<InvalidDataException>(() => McpServerComposition.LoadConfiguration(baseDir, _testFilePath, log: new LogSink(stderr3)));
        Assert.IsType<FormatException>(duplicateError.InnerException);
        Assert.Equal(string.Empty, stderr3.ToString());
    }
}

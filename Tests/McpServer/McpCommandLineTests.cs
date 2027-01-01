using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backup;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// MP-1: the help and version commands. Parse is a pure function (table-driven); the texts are generated from the tool registry;
/// the optional schema hints (default, minimum, maximum) follow the limits that the argument checks use; a real child process
/// proves the streams and exit codes.
/// </summary>
public sealed class McpCommandLineTests : IDisposable
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(90);
    private readonly string _emptyRoot = Path.Combine(Path.GetTempPath(), "SaMcpCommandLine-" + Guid.NewGuid().ToString("N"));
    private readonly List<McpServerRuntime> _runtimes = new();

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        if (Directory.Exists(_emptyRoot))
        {
            Directory.Delete(_emptyRoot, recursive: true);
        }
    }

    // ---- AT-1.1 Parse ------------------------------------------------------------------------------------------------

    public static TheoryData<string[], string, bool> ParseCases() => new()
    {
        { Array.Empty<string>(), "run", false },
        { new[] { "--enable-execution" }, "run", true },
        { new[] { "--enable-execution", "--enable-execution" }, "run", true },
        { new[] { "--help" }, "help:<none>", false },
        { new[] { "-h" }, "help:<none>", false },
        { new[] { "-?" }, "help:<none>", false },
        { new[] { "/?" }, "help:<none>", false },
        { new[] { "--help", "sa_get_candles" }, Help("sa_get_candles"), false },
        { new[] { "/?", "sa_get_candles" }, Help("sa_get_candles"), false },
        { new[] { "--help", " padded " }, Help(" padded "), false },
        { new[] { "--help", "--enable-execution" }, "help:<none>", true },
        { new[] { "--enable-execution", "--help" }, "help:<none>", true },
        { new[] { "--enable-execution", "--help", "sa_get_candles" }, Help("sa_get_candles"), true },
        { new[] { "--help", "sa_get_candles", "--enable-execution" }, Help("sa_get_candles"), true },
        { new[] { "--version" }, "version", false },
        { new[] { "--bogus" }, Unknown("--bogus"), false },
        { new[] { "--HELP" }, Unknown("--HELP"), false },
        { new[] { "-H" }, Unknown("-H"), false },
        { new[] { "sa_get_candles" }, Unknown("sa_get_candles"), false },
        { new[] { "--help", "--help" }, Unknown("--help"), false },
        { new[] { "-h", "/?" }, Unknown("/?"), false },
        { new[] { "--help", "sa_get_candles", "-h" }, Unknown("-h"), false },
        { new[] { "--help", "sa_get_candles", "extra" }, Unknown("extra"), false },
        { new[] { "--help", "--bogus" }, Unknown("--bogus"), false },
        { new[] { "--version", "--enable-execution" }, Unknown("--enable-execution"), false },
        { new[] { "--enable-execution", "--version" }, Unknown("--version"), false },
        { new[] { "--version", "--help" }, Unknown("--help"), false },
        { new[] { "--help", "--version" }, Unknown("--version"), false },
        { new[] { "--help", "sa_get_candles", "--version" }, Unknown("--version"), false },
        { new[] { "--version", "--version" }, Unknown("--version"), false },
        { new[] { "--init-portfolio" }, "init-portfolio", false },
        { new[] { "--init-portfolio", "--enable-execution" }, Unknown("--enable-execution"), false },
        { new[] { "--enable-execution", "--init-portfolio" }, Unknown("--init-portfolio"), false },
        { new[] { "--init-portfolio", "--help" }, Unknown("--help"), false },
        { new[] { "--help", "--init-portfolio" }, Unknown("--init-portfolio"), false },
        { new[] { "--help", "sa_get_candles", "--init-portfolio" }, Unknown("--init-portfolio"), false },
        { new[] { "--init-portfolio", "--init-portfolio" }, Unknown("--init-portfolio"), false },
        { new[] { "--version", "--init-portfolio" }, Unknown("--init-portfolio"), false },
        { new[] { "--init-portfolio", "--version" }, Unknown("--version"), false },
        { new[] { "--init-portfolio", "--toolset", "core" }, Unknown("--toolset"), false },
        { new[] { "--toolset", "core", "--init-portfolio" }, Unknown("--init-portfolio"), false },
        { new[] { new string('x', 150) }, $"invalid:Unknown argument '{new string('x', 100)}...'. Run with --help.", false },
        { new[] { new string('x', 100) }, Unknown(new string('x', 100)), false },
    };

    [Theory]
    [MemberData(nameof(ParseCases))]
    public void Parse_ReadsTheArgumentsLeftToRightAndTheTokensAreCaseSensitive(string[] args, string expected, bool enableExecution)
    {
        McpCommandLineResult result = McpCommandLine.Parse(args);

        Assert.Equal(expected, Describe(result.Command));
        Assert.Equal(enableExecution, result.EnableExecution);
    }

    [Fact]
    public void Parse_ATokenAfterAHelpTokenThatStartsWithADashOrASlashIsNeverAToolName()
    {
        Assert.Equal("help:<none>", Describe(McpCommandLine.Parse(new[] { "--help", "--enable-execution" }).Command));
        Assert.Equal(Unknown("/tmp/x"), Describe(McpCommandLine.Parse(new[] { "--help", "/tmp/x" }).Command));
    }

    // ---- AT-1.2 / AT-1.3 texts ---------------------------------------------------------------------------------------

    [Fact]
    public void Overview_ListsEveryToolOfTheRegistryAndHidesExecutionToolsUntilTheyAreEnabled()
    {
        var registry = new McpToolRegistry(new IMcpTool[]
        {
            new FakeTool("sa_zeta", Noop, ToolSchema.Object().Build()),
            new FakeTool("sa_alpha", Noop, ToolSchema.Object().Build()),
            new FakeTool("sa_execute", Noop, ToolSchema.Object().Build(), isExecution: true),
        });

        string without = McpHelpText.Overview(registry, includeExecutionTools: false);
        string with = McpHelpText.Overview(registry, includeExecutionTools: true);

        Assert.Contains("  sa_alpha  Test tool", without);
        Assert.Contains("  sa_zeta   Test tool", without);
        Assert.DoesNotContain("sa_execute", without);
        Assert.Contains("  sa_execute  Test tool", with);
        Assert.True(without.IndexOf("sa_alpha", StringComparison.Ordinal) < without.IndexOf("sa_zeta", StringComparison.Ordinal), "names are sorted");
    }

    [Fact]
    public void Overview_HasTheDocumentedSectionsInOrder()
    {
        string text = McpHelpText.Overview(new McpToolRegistry(Array.Empty<IMcpTool>()), includeExecutionTools: false);

        int[] positions =
        {
            text.IndexOf("Usage: StockAnalyzer.McpServer [options]", StringComparison.Ordinal),
            text.IndexOf("Options:", StringComparison.Ordinal),
            text.IndexOf("Configuration:", StringComparison.Ordinal),
            text.IndexOf("Exit codes:", StringComparison.Ordinal),
            text.IndexOf("Tools (", StringComparison.Ordinal),
        };
        Assert.Equal(positions.OrderBy(p => p), positions);
        Assert.All(positions, position => Assert.True(position >= 0));
        Assert.Equal(0, positions[0]);
        Assert.Contains("appsettings.json", text);
        Assert.Contains("AiIntegration", text);
        foreach (string token in new[] { "--help", "-h", "-?", "/?", "--version", "--init-portfolio", "--enable-execution" })
        {
            Assert.Contains(text.Split('\n'), line => line.TrimStart().StartsWith(token + " ", StringComparison.Ordinal));
        }

        Assert.Contains(text.Split('\n'), line => line.StartsWith("  0 ", StringComparison.Ordinal));
        Assert.Contains(text.Split('\n'), line => line.StartsWith("  1 ", StringComparison.Ordinal));
        Assert.Contains(text.Split('\n'), line => line.StartsWith("  2 ", StringComparison.Ordinal));
        Assert.Contains(text.Split('\n'), line => line.StartsWith("  64 ", StringComparison.Ordinal));
        Assert.Contains(text.Split('\n'), line => line.StartsWith("  75 ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("One sentence", "One sentence")]
    [InlineData("First. Second sentence.", "First")]
    [InlineData("Ends with a dot.", "Ends with a dot.")]
    [InlineData("Version 1.5 is fine. Next", "Version 1.5 is fine")]
    public void Summary_IsTheTextUpToTheFirstPeriodAndSpace(string description, string expected)
        => Assert.Equal(expected, McpHelpText.Summary(description));

    [Fact]
    public void Summary_CutsALongSentenceTo160CharactersPlusAnEllipsis()
    {
        string summary = McpHelpText.Summary(new string('a', 161) + ". tail");
        Assert.Equal(new string('a', 160) + "...", summary);
        Assert.Equal(new string('a', 160), McpHelpText.Summary(new string('a', 160) + ". tail"));
    }

    [Fact]
    public void Tool_ShowsEveryPropertyWithTypeRequirementAndTheHintsTheSchemaStates()
    {
        string schema = ToolSchema.Object()
            .String("symbol", "The symbol.", required: true)
            .String("frame", "The frame.", allowedValues: new[] { "D1", "W1" })
            .Integer("count", "How many.", defaultValue: 200, minimum: 1, maximum: 10000)
            .Boolean("flag", "A flag.")
            .NullableObject("policy", ToolSchema.Object().Integer("bufferRanks","Ranks."))
            .Build();
        var registry = new McpToolRegistry(new IMcpTool[] { new FakeTool("sa_demo", Noop, schema) });

        Assert.True(McpHelpText.TryTool(registry, includeExecutionTools: false, "sa_demo", out string text, out string error));

        Assert.Equal(string.Empty, error);
        string[] lines = text.Split('\n');
        Assert.Equal("sa_demo", lines[0]);
        Assert.Contains("Test tool.", text);
        Assert.Contains("  symbol (string, required) The symbol.", lines);
        Assert.Contains("  frame (string, optional, allowed D1|W1) The frame.", lines);
        Assert.Contains("  count (integer, optional, default 200, minimum 1, maximum 10000) How many.", lines);
        Assert.Contains("  flag (boolean, optional) A flag.", lines);
        Assert.Contains(lines,line=>line.TrimEnd()=="  policy (object|null, optional)");
    }

    [Fact]
    public void Tool_NamesAreMatchedExactlyAndAnExecutionToolIsUnknownUntilEnabled()
    {
        var registry = new McpToolRegistry(new IMcpTool[]
        {
            new FakeTool("sa_demo", Noop),
            new FakeTool("sa_execute", Noop, isExecution: true),
        });

        Assert.False(McpHelpText.TryTool(registry, false, "SA_DEMO", out _, out string caseError));
        Assert.Equal("Unknown tool 'SA_DEMO'. Run with --help.", caseError);
        Assert.False(McpHelpText.TryTool(registry, false, "sa_dem", out _, out _));
        Assert.False(McpHelpText.TryTool(registry, false, "sa_execute", out _, out string hiddenError));
        Assert.Equal("Unknown tool 'sa_execute'. Run with --help.", hiddenError);
        Assert.True(McpHelpText.TryTool(registry, true, "sa_execute", out _, out _));
    }

    [Fact]
    public void RealRegistry_EveryToolHasAHelpDetailWithAllItsSchemaPropertiesAndTheRequiredMarks()
    {
        McpServerRuntime runtime = CreateRuntime();
        string overview = McpHelpText.Overview(runtime.Tools, includeExecutionTools: false);

        Assert.NotEmpty(runtime.Tools.Tools);
        foreach (RegisteredTool registered in runtime.Tools.Tools)
        {
            Assert.Contains($"  {registered.Tool.Name}", overview);
            Assert.True(McpHelpText.TryTool(runtime.Tools, false, registered.Tool.Name, out string text, out _));
            string[] lines = text.Split('\n');
            var required = registered.Schema.TryGetProperty("required", out JsonElement names)
                ? names.EnumerateArray().Select(n => n.GetString()!).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in registered.Schema.GetProperty("properties").EnumerateObject())
            {
                string mark = required.Contains(property.Name) ? "required" : "optional";
                Assert.Contains(lines, line => line.StartsWith($"  {property.Name} (", StringComparison.Ordinal) && line.Contains(mark, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void RealRegistry_EveryToolHasValidExampleArgumentsJsonAndOutputIncludesIt()
    {
        McpServerRuntime runtime = CreateRuntimeWithExecution(enableExecution: true);

        Assert.NotEmpty(runtime.Tools.Tools);
        foreach (RegisteredTool registered in runtime.Tools.Tools)
        {
            IMcpTool tool = registered.Tool;
            Assert.NotNull(tool.ExampleArgumentsJson);
            Assert.False(string.IsNullOrWhiteSpace(tool.ExampleArgumentsJson));

            // Must be valid single-line minified JSON object without newlines
            Assert.DoesNotContain('\r', tool.ExampleArgumentsJson);
            Assert.DoesNotContain('\n', tool.ExampleArgumentsJson);

            using JsonDocument doc = JsonDocument.Parse(tool.ExampleArgumentsJson!);
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);

            // Must satisfy all required properties of the tool's schema
            if (registered.Schema.TryGetProperty("required", out JsonElement requiredNames))
            {
                foreach (JsonElement req in requiredNames.EnumerateArray())
                {
                    string propName = req.GetString()!;
                    Assert.True(
                        doc.RootElement.TryGetProperty(propName, out _),
                        $"Tool '{tool.Name}' ExampleArgumentsJson is missing required property '{propName}'.");
                }
            }

            // Check that TryTool output includes the Example arguments block
            Assert.True(McpHelpText.TryTool(runtime.Tools, includeExecutionTools: true, tool.Name, out string text, out _));
            Assert.Contains("\nExample arguments:\n  " + tool.ExampleArgumentsJson + "\n", text);
        }
    }

    [Fact]
    public void Tool_WithoutExample_OutputDoesNotIncludeExampleArgumentsHeader()
    {
        var registry = new McpToolRegistry(new IMcpTool[] { new FakeTool("sa_demo", Noop) });
        Assert.True(McpHelpText.TryTool(registry, includeExecutionTools: false, "sa_demo", out string text, out _));
        Assert.DoesNotContain("Example arguments:", text);
    }

    [Fact]
    public void Texts_UseLineFeedOnlyAndEndWithOneAndHaveNoByteOrderMark()
    {
        McpServerRuntime runtime = CreateRuntime();
        string[] texts =
        {
            McpHelpText.Overview(runtime.Tools, false),
            McpHelpText.Version(),
        };
        string detail;
        Assert.True(McpHelpText.TryTool(runtime.Tools, false, "sa_get_candles", out detail, out _));

        foreach (string text in texts.Append(detail))
        {
            Assert.DoesNotContain('\r', text);
            Assert.EndsWith("\n", text);
            Assert.DoesNotContain('﻿', text);
            Assert.All(text.Split('\n'), line => Assert.Equal(line.TrimEnd(), line));
        }
    }

    // ---- AT-1.6 schema hints -----------------------------------------------------------------------------------------

    [Fact]
    public void ToolSchema_WithoutTheOptionalHintsTheOutputIsExactlyTheOldOutput()
    {
        string schema = ToolSchema.Object()
            .Integer("count", "How many.")
            .Integer("other", "Required one.", required: true)
            .Build();

        Assert.Equal(
            """{"type":"object","properties":{"count":{"type":"integer","description":"How many."},"other":{"type":"integer","description":"Required one."}},"required":["other"],"additionalProperties":false}""",
            schema);
    }

    [Fact]
    public void ToolSchema_StatedHintsUseTheStandardKeywordsAfterTheDescription()
    {
        Assert.Equal(
            """{"type":"object","properties":{"a":{"type":"integer","description":"d","default":5,"minimum":1,"maximum":9},"b":{"type":"integer","description":"d","minimum":0},"c":{"type":"integer","description":"d","default":0}},"additionalProperties":false}""",
            ToolSchema.Object().Integer("a", "d", defaultValue: 5, minimum: 1, maximum: 9).Integer("b", "d", minimum: 0).Integer("c", "d", defaultValue: 0).Build());
    }

    [Fact]
    public void ToolSchemas_EveryIntegerArgumentOfEveryToolStatesItsDefaultAndFollowsTheLimitsInForce()
    {
        const int Max = 4321;
        const int DefaultCount = 123;
        const int Trades = 77;
        const int Pages = 555;
        const int PageSize = 33;
        const int TailMax = 321;
        const int TailDefault = 21;
        const int Matches = 66;
        McpServerRuntime runtime = CreateRuntime(
            ("MaxCandlesPerRequest", Max),
            ("DefaultCandleCount", DefaultCount),
            ("MaxReturnedTrades", Trades),
            ("MaxTickersPerPage", Pages),
            ("DefaultTickerPageSize", PageSize),
            ("MaxOutputTailBars", TailMax),
            ("DefaultOutputTailBars", TailDefault),
            ("MaxReturnedMatches", Matches));

        (string Tool, string Argument, long? Default, long? Minimum, long? Maximum)[] expected =
        {
            ("sa_get_candles", "count", DefaultCount, 1, Max),
            ("sa_list_tickers", "offset", 0, 0, null),
            ("sa_list_tickers", "limit", PageSize, 1, Pages),
            ("sa_calculate_indicators", "lookbackBars", Max, 1, Max),
            ("sa_calculate_indicators", "outputTailCount", TailDefault, 1, TailMax),
            ("sa_calculate_reverse_watch", "period", null, 1, Max),
            ("sa_calculate_reverse_watch", "dataCount", null, 2, Max),
            ("sa_calculate_reverse_watch", "lookbackBars", Max, 1, Max),
            ("sa_calculate_reverse_watch", "outputTailCount", TailDefault, 1, TailMax),
            ("sa_run_backtest", "maxReturnedTrades", Trades, 0, Trades),
            ("sa_run_screener", "maxReturnedMatches", Matches, 1, Matches),
        };

        foreach ((string tool, string argument, long? defaultValue, long? minimum, long? maximum) in expected)
        {
            Assert.True(runtime.Tools.TryGet(tool, out RegisteredTool? registered), tool);
            JsonElement property = registered.Schema.GetProperty("properties").GetProperty(argument);
            Assert.Equal(minimum, Hint(property, "minimum"));
            Assert.Equal(maximum, Hint(property, "maximum"));
            if (defaultValue is not null)
            {
                Assert.Equal(defaultValue, Hint(property, "default"));
            }
            else
            {
                Assert.NotNull(Hint(property, "default"));
            }
        }

        // A new integer argument without hints is caught here: every integer argument of every tool states a default.
        // The exceptions are arguments whose absence switches a feature off or means "the whole window" / "all remaining symbols", so there is no number to state as their default.
        // decimalPlaces (absent = no rounding) and resultLimit (absent = all remaining handle symbols after resultOffset) are exempt by name, because every tool that offers them means the same; the others are exempt only as a tool.argument pair below.
        var withoutNumericDefault = new HashSet<string>(StringComparer.Ordinal)
        {
            SeriesOutputOptions.DecimalPlacesArgument,
            McpResultHandleStore.ResultLimitArgument,
        };

        // sa_get_portfolio_summary.limit caps each requested history list; absent, every list is cut at its own configured maximum (two different numbers), so none is stated.
        // summaryBars (sa_calculate_indicators and its batch): absent = the summary covers the whole calculated window.
        // sa_calculate_volume_profile.rankingLimit: absent = the whole ranking (every ranked bin); a number would not state that (it needs includeRanking true, and the most it can cut is MaxVolumeProfileBins).
        var withoutNumericDefaultPairs = new HashSet<string>(StringComparer.Ordinal)
        {
            // Legacy and explicitly bounded SSA use different lookback limits; omission has no single numeric default.
            "sa_project_price_path.lookbackBars",
            "sa_get_portfolio_summary.limit",
            "sa_calculate_volume_profile.rankingLimit",
            $"sa_calculate_indicators.{SeriesOutputOptions.SummaryBarsArgument}",
            $"sa_calculate_indicators_batch.{SeriesOutputOptions.SummaryBarsArgument}",
            "sa_analyze_pair_spread.lotSizeYOverride",
            "sa_analyze_pair_spread.lotSizeXOverride",
            "sa_backtest_pair_strategy.lotSizeYOverride",
            "sa_backtest_pair_strategy.lotSizeXOverride",
            "sa_evaluate_pair_risks.lotSizeYOverride",
            "sa_evaluate_pair_risks.lotSizeXOverride",
            "sa_query_company_master.fiscalMonth",
            // executionContractsSchemaVersion has a conditional default: explicit 1 or 2 requires includeExecutionContracts=true, and only an opted-in omission means v1.
            $"sa_get_capabilities.{McpExecutionContractSnapshot.VersionArgument}",
        };
        foreach (RegisteredTool registered in runtime.Tools.Tools)
        {
            var requiredProps = new HashSet<string>(StringComparer.Ordinal);
            if (registered.Schema.TryGetProperty("required", out JsonElement requiredArray) && requiredArray.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement req in requiredArray.EnumerateArray())
                {
                    if (req.GetString() is { } reqName)
                    {
                        requiredProps.Add(reqName);
                    }
                }
            }

            foreach (JsonProperty property in registered.Schema.GetProperty("properties").EnumerateObject())
            {
                if (property.Value.GetProperty("type") is { ValueKind: JsonValueKind.String } kind && kind.ValueEquals("integer"))
                {
                    Assert.True(
                        requiredProps.Contains(property.Name)
                        || withoutNumericDefault.Contains(property.Name)
                        || withoutNumericDefaultPairs.Contains($"{registered.Tool.Name}.{property.Name}")
                        || property.Value.TryGetProperty("default", out _),
                        $"{registered.Tool.Name}.{property.Name} states no default");
                    Assert.True(property.Value.TryGetProperty("minimum", out _), $"{registered.Tool.Name}.{property.Name} states no minimum");
                }
            }
        }
    }

    [Fact]
    public void ToolsList_TheStatedHintsAreTheOnlyDifferenceFromTheDescriptionText()
    {
        McpServerRuntime runtime = CreateRuntime();

        JsonElement count = runtime.Tools.Tools.Single(t => t.Tool.Name == "sa_get_candles").Schema.GetProperty("properties").GetProperty("count");

        Assert.Equal(
            new[] { "type", "description", "default", "minimum", "maximum" },
            count.EnumerateObject().Select(p => p.Name).ToArray());
    }

    // ---- AT-1.4 / AT-1.7 child process -------------------------------------------------------------------------------

    [Fact]
    public async Task ChildProcess_HelpPrintsTheOverviewToStdoutOnlyAndExitsWithZero()
    {
        (string stdout, string stderr, int exitCode) = await RunAsync("--help");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.StartsWith("Usage: StockAnalyzer.McpServer [options]\n", stdout);
        Assert.DoesNotContain('\r', stdout);
        Assert.False(stdout.StartsWith('﻿'));
        Assert.Contains($"  {InvokeToolProxyTool.ToolName}", stdout);
        Assert.Contains($"  {SearchToolsTool.ToolName}", stdout);
        Assert.Contains("Progressive discovery is active (64 additional active tools are discoverable", stdout);
        Assert.Contains("Exit codes:", stdout);

        (string fullStdout, string fullStderr, int fullExitCode) = await RunAsync(
            "--help",
            McpCommandLine.NoProgressiveDiscoveryToken,
            McpCommandLine.ToolsetToken,
            StockAnalyzer.Core.Models.Settings.McpToolsetProfiles.All);
        Assert.Equal(0, fullExitCode);
        Assert.Equal(string.Empty, fullStderr);
        foreach (string tool in new[] { "sa_list_tickers", "sa_get_candles", "sa_run_backtest", "sa_calculate_reverse_watch" })
        {
            Assert.Contains($"  {tool}", fullStdout);
        }
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("-?")]
    [InlineData("/?")]
    public async Task ChildProcess_EveryHelpTokenGivesTheSameOverview(string token)
    {
        (string reference, _, _) = await RunAsync("--help");

        (string stdout, string stderr, int exitCode) = await RunAsync(token);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(reference, stdout);
    }

    [Fact]
    public async Task ChildProcess_HelpForOneToolShowsTheArgumentsWithTheirDefaultsAndRanges()
    {
        (string stdout, string stderr, int exitCode) = await RunAsync("--help", "sa_get_candles");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.StartsWith("sa_get_candles\n", stdout);
        Assert.Contains("  count (integer, optional, default 200, minimum 1, maximum 10000) ", stdout);
        Assert.Contains("  symbol (string, required) ", stdout);
    }

    [Theory]
    [InlineData("--bogus", "Unknown argument '--bogus'. Run with --help.")]
    [InlineData("--version --help", "Unknown argument '--help'. Run with --help.")]
    [InlineData("--help sa_nosuch", "Unknown tool 'sa_nosuch'. Run with --help.")]
    [InlineData("--help SA_GET_CANDLES", "Unknown tool 'SA_GET_CANDLES'. Run with --help.")]
    public async Task ChildProcess_ABadCommandLineWritesOneLineToStderrAndExitsWith64(string arguments, string message)
    {
        (string stdout, string stderr, int exitCode) = await RunAsync(arguments.Split(' '));

        Assert.Equal(64, exitCode);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal(message + Environment.NewLine, stderr);
    }

    [Fact]
    public async Task ChildProcess_VersionPrintsTwoLinesAndTheSecondNamesTheSupportedProtocolRevisions()
    {
        (string stdout, string stderr, int exitCode) = await RunAsync("--version");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        string[] lines = stdout.Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.Equal(string.Empty, lines[2]);
        Assert.StartsWith("StockAnalyzer.McpServer ", lines[0]);
        Assert.True(lines[0].Length > "StockAnalyzer.McpServer ".Length);
        Assert.Equal("MCP protocol " + string.Join(", ", McpProtocolVersions.Supported), lines[1]);
    }

    [Fact]
    public async Task ChildProcess_TheExecutionFlagAloneStillStartsTheNormalSession()
    {
        using Process process = McpServerHostTests.StartServer("--enable-execution");
        try
        {
            using var cancellation = new CancellationTokenSource(ProcessTimeout);
            await process.StandardInput.WriteLineAsync(McpTestSupport.InitializeMessage);
            using JsonDocument initialize = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(cancellation.Token))!);
            Assert.Equal(0, initialize.RootElement.GetProperty("id").GetInt32());

            process.StandardInput.Close();
            Assert.True(process.WaitForExit((int)ProcessTimeout.TotalMilliseconds));
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    // ---- WP-3: the execution tools in the real executable --------------------------------------------------------------------

    private static readonly string[] ExecutionToolNames = { "sa_start_training", "sa_get_training_status", "sa_cancel_training", "sa_run_onnx_prediction", "sa_start_rl_training", "sa_start_portfolio_rl_training", "sa_get_rl_playback", "sa_get_model_attention", "sa_list_training_jobs" };

    [Fact]
    public async Task ChildProcess_HelpListsTheExecutionToolsOnlyWhenTheyAreEnabled()
    {
        (string without, string withoutError, int withoutCode) = await RunAsync("--help", McpCommandLine.NoProgressiveDiscoveryToken);
        (string with, string withError, int withCode) = await RunAsync("--help", "--enable-execution", McpCommandLine.NoProgressiveDiscoveryToken);
        (string progressiveWith, string progressiveError, int progressiveCode) = await RunAsync("--help", "--enable-execution");

        Assert.Equal(0, withoutCode);
        Assert.Equal(0, withCode);
        Assert.Equal(0, progressiveCode);
        Assert.Equal(string.Empty, withoutError);
        Assert.Equal(string.Empty, withError);
        Assert.Equal(string.Empty, progressiveError);
        Assert.All(ExecutionToolNames, name => Assert.DoesNotContain(name, without));
        Assert.All(ExecutionToolNames, name => Assert.Contains(name, with));
        Assert.DoesNotContain("none are available", with);
        Assert.Contains("Progressive discovery is active (73 additional active tools are discoverable", progressiveWith, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChildProcess_HelpForAnExecutionToolNeedsTheFlag()
    {
        (string _, string error, int code) = await RunAsync("--help", "sa_start_training");
        (string text, string _, int enabledCode) = await RunAsync("--help", "sa_start_training", "--enable-execution");

        Assert.Equal(64, code);
        Assert.Equal(McpCommandLine.UnknownToolMessage("sa_start_training") + Environment.NewLine, error);
        Assert.Equal(0, enabledCode);
        Assert.Contains("  symbols (array, required)", text);
        Assert.Contains("  framework (string, required, allowed PyTorch|LightGBM|TensorFlow)", text);
        Assert.Contains("  nSplits (integer, optional, default 5)", text);
    }

    [Fact]
    public async Task ChildProcess_AnEnabledServerOffersTheExecutionToolsAndTheRealGatewayAnswersAnUnknownJob()
    {
        using Process process = McpServerHostTests.StartServer("--enable-execution", McpCommandLine.NoProgressiveDiscoveryToken);
        try
        {
            using var cancellation = new CancellationTokenSource(ProcessTimeout);
            async Task<JsonDocument> Ask(string line)
            {
                await process.StandardInput.WriteLineAsync(line);
                return JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(cancellation.Token))!);
            }

            using (await Ask(McpTestSupport.InitializeMessage))
            {
            }

            using JsonDocument list = await Ask("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
            string[] names = list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
            Assert.Empty(ExecutionToolNames.Except(names));

            foreach (string tool in new[] { "sa_get_training_status", "sa_cancel_training" })
            {
                using JsonDocument call = await Ask(McpTestSupport.CallMessage(2, tool, """{"jobId":"20260101-120000000-abcdef12"}"""));
                Assert.True(McpTestSupport.IsError(call));
                Assert.Equal("JOB_NOT_FOUND", McpTestSupport.ErrorCodeOf(call));
            }

            using JsonDocument capabilities = await Ask(McpTestSupport.CallMessage(3, "sa_get_capabilities"));
            Assert.True(McpTestSupport.Structured(capabilities).GetProperty("execution").GetProperty("enabled").GetBoolean());

            process.StandardInput.Close();
            Assert.True(process.WaitForExit((int)ProcessTimeout.TotalMilliseconds));
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public void Parse_RecognizesProgressiveDiscoveryFlagAndRejectsDuplicates()
    {
        McpCommandLineResult defaults = McpCommandLine.Parse(Array.Empty<string>());
        Assert.IsType<McpCommand.Run>(defaults.Command);
        Assert.True(defaults.ProgressiveDiscovery);
        Assert.Null(defaults.Toolsets);

        McpCommandLineResult parsed = McpCommandLine.Parse(new[] { "--progressive-discovery", "--toolset", "core" });
        Assert.IsType<McpCommand.Run>(parsed.Command);
        Assert.True(parsed.ProgressiveDiscovery);
        Assert.Equal(new[] { "core" }, parsed.Toolsets);

        McpCommandLineResult noProgressive = McpCommandLine.Parse(new[] { "--no-progressive-discovery" });
        Assert.IsType<McpCommand.Run>(noProgressive.Command);
        Assert.False(noProgressive.ProgressiveDiscovery);
        Assert.Equal(StockAnalyzer.Core.Models.Settings.McpToolsetProfiles.RecommendedPresetProfiles, noProgressive.Toolsets);

        McpCommandLineResult noProgressiveAll = McpCommandLine.Parse(new[] { "--no-progressive-discovery", "--toolset", "all" });
        Assert.IsType<McpCommand.Run>(noProgressiveAll.Command);
        Assert.False(noProgressiveAll.ProgressiveDiscovery);
        Assert.Equal(new[] { "all" }, noProgressiveAll.Toolsets);

        McpCommandLineResult duplicate = McpCommandLine.Parse(new[] { "--progressive-discovery", "--progressive-discovery" });
        var invalid = Assert.IsType<McpCommand.Invalid>(duplicate.Command);
        Assert.Equal(McpCommandLine.DuplicateArgumentMessage(McpCommandLine.ProgressiveDiscoveryToken), invalid.Message);

        McpCommandLineResult duplicateOptOut = McpCommandLine.Parse(new[] { "--no-progressive-discovery", "--no-progressive-discovery" });
        var invalidOptOut = Assert.IsType<McpCommand.Invalid>(duplicateOptOut.Command);
        Assert.Equal(McpCommandLine.DuplicateArgumentMessage(McpCommandLine.NoProgressiveDiscoveryToken), invalidOptOut.Message);

        var conflict1 = Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--progressive-discovery", "--no-progressive-discovery" }).Command);
        Assert.Equal(McpCommandLine.ConflictingProgressiveFlagsMessage(), conflict1.Message);
        var conflict2 = Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--no-progressive-discovery", "--progressive-discovery" }).Command);
        Assert.Equal(McpCommandLine.ConflictingProgressiveFlagsMessage(), conflict2.Message);

        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--version", "--progressive-discovery" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--version", "--no-progressive-discovery" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--no-progressive-discovery", "--version" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--init-portfolio", "--no-progressive-discovery" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--no-progressive-discovery", "--init-portfolio" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--export-charts", "--symbols", "7203-T", "--no-progressive-discovery" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--no-progressive-discovery", "--export-charts", "--symbols", "7203-T" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--rebuild-search-index", "--no-progressive-discovery" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--no-progressive-discovery", "--rebuild-search-index" }).Command);
    }

    // ---- --init-portfolio (headless ledger initialization) --------------------------------------------------------------------

    [Theory]
    [InlineData(PortfolioInitializeStatus.Initialized, 0, "Initialized the portfolio protocol marker in D:\\data.\n")]
    [InlineData(PortfolioInitializeStatus.AlreadyInitialized, 0, "The portfolio protocol marker already exists in D:\\data.\n")]
    [InlineData(PortfolioInitializeStatus.DataRootMissing, 1, "The data folder does not exist: D:\\data\nThe data folder is located relative to the executable. Run --init-portfolio with the same executable your MCP client launches, or start the StockAnalyzer application once to create the Data folder.\n")]
    [InlineData(PortfolioInitializeStatus.LedgerExists, 1, "Portfolio files already exist. Start the StockAnalyzer application once instead.\n")]
    [InlineData(PortfolioInitializeStatus.MarkerUnsupported, 1, "The existing portfolio protocol marker is not supported and was not changed.\n")]
    [InlineData(PortfolioInitializeStatus.Busy, 1, "The portfolio ledger is locked by another process. Retry later.\n")]
    [InlineData(PortfolioInitializeStatus.Unavailable, 1, "The portfolio ledger cannot be read or written.\n")]
    public void InitPortfolio_EveryStatusHasTheSpecifiedTextAndExitCode(PortfolioInitializeStatus status, int exitCode, string text)
    {
        Assert.Equal(exitCode, McpCommandLine.InitPortfolioExitCode(status));
        Assert.Equal(text, McpCommandLine.InitPortfolioMessage(status, "D:\\data"));
    }

    [Fact]
    public void InitPortfolio_ThePortfolioLocationOfTheWriterIsTheDefaultLocationOfTheInitializer()
    {
        // F17: the reader, the writer and the initializer resolve the ledger the same way, so --init-portfolio and the server of the same executable agree.
        McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot), new LogSink(new StringWriter(), quiet: true), enablePortfolioWrite: true);
        _runtimes.Add(runtime);

        Assert.Equal(PortfoliosLocation.Default(), runtime.Services.GetRequiredService<PortfoliosLocation>());
    }

    [Fact]
    public async Task ChildProcess_InitPortfolio_WritesTheMarkerInTheIsolatedRoot_AndAnotherWorkingDirectoryCanThenAddADeposit()
    {
        string dataRoot = TestDataIsolationBootstrap.NewTempDirectory("McpInitPortfolio");
        string workingA = Path.Combine(dataRoot, "..", "McpInitPortfolioA-" + Guid.NewGuid().ToString("N"));
        string workingB = Path.Combine(dataRoot, "..", "McpInitPortfolioB-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(workingA);
        Directory.CreateDirectory(workingB);
        try
        {
            // 1) the command, working directory A
            using (Process init = StartIn(dataRoot, workingA, McpCommandLine.InitPortfolioToken))
            {
                init.StandardInput.Close();
                using var cancellation = new CancellationTokenSource(ProcessTimeout);
                Task<string> stdout = init.StandardOutput.ReadToEndAsync(cancellation.Token);
                Task<string> stderr = init.StandardError.ReadToEndAsync(cancellation.Token);
                await init.WaitForExitAsync(cancellation.Token);

                Assert.Equal(0, init.ExitCode);
                Assert.Equal(string.Empty, await stderr);
                Assert.Equal($"Initialized the portfolio protocol marker in {dataRoot}.\n", await stdout);
            }

            string[] afterInit = Directory.EnumerateFiles(dataRoot, "*", SearchOption.AllDirectories).Select(p => Path.GetFileName(p)).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "portfolio.lock", "portfolio.protocol.json" }, afterInit);

            // 2) the second run changes nothing and says so
            using (Process again = StartIn(dataRoot, workingA, McpCommandLine.InitPortfolioToken))
            {
                again.StandardInput.Close();
                using var cancellation = new CancellationTokenSource(ProcessTimeout);
                Task<string> stdout = again.StandardOutput.ReadToEndAsync(cancellation.Token);
                await again.WaitForExitAsync(cancellation.Token);

                Assert.Equal(0, again.ExitCode);
                Assert.Equal($"The portfolio protocol marker already exists in {dataRoot}.\n", await stdout);
            }

            // 3) the server with portfolio write, a DIFFERENT working directory B, adds a deposit
            using Process server = StartIn(dataRoot, workingB, McpCommandLine.EnablePortfolioWriteToken);
            _ = server.StandardError.ReadToEndAsync();
            try
            {
                using var cancellation = new CancellationTokenSource(ProcessTimeout);
                async Task<JsonDocument> Ask(string line)
                {
                    await server.StandardInput.WriteLineAsync(line);
                    return JsonDocument.Parse((await server.StandardOutput.ReadLineAsync(cancellation.Token))!);
                }

                using (await Ask(McpTestSupport.InitializeMessage))
                {
                }

                await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
                using JsonDocument added = await Ask(McpTestSupport.CallMessage(1, "sa_add_portfolio_transaction", """{"type":"Deposit","executedAt":"2026-12-01T10:00:00Z","currency":"USD","cashAmount":1000}"""));

                Assert.False(McpTestSupport.IsError(added), McpTestSupport.Structured(added).GetRawText());
                Assert.Equal("added", McpTestSupport.Structured(added).GetProperty("status").GetString());
                server.StandardInput.Close();
                Assert.True(server.WaitForExit((int)ProcessTimeout.TotalMilliseconds));
            }
            finally
            {
                if (!server.HasExited)
                {
                    server.Kill(entireProcessTree: true);
                }
            }

            // every file the three runs created lies under the isolated data root; the working directories stay empty
            Assert.Contains("transactions.parquet", Directory.EnumerateFiles(Path.Combine(dataRoot, "Portfolios")).Select(p => Path.GetFileName(p)));
            Assert.Empty(Directory.EnumerateFileSystemEntries(workingA));
            Assert.Empty(Directory.EnumerateFileSystemEntries(workingB));
        }
        finally
        {
            foreach (string directory in new[] { dataRoot, workingA, workingB })
            {
                try { Directory.Delete(directory, recursive: true); } catch (IOException) { /* best-effort cleanup */ }
            }
        }
    }

    [Fact]
    public async Task ChildProcess_InitPortfolio_WithAMissingDataFolderExitsWith1AndCreatesNothing()
    {
        string missing = Path.Combine(Path.GetTempPath(), "McpInit Missing-" + Guid.NewGuid().ToString("N"));
        using Process process = McpServerHostTests.StartIsolatedServer(missing, McpCommandLine.InitPortfolioToken);
        process.StandardInput.Close();
        using var cancellation = new CancellationTokenSource(ProcessTimeout);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellation.Token);
        Task<string> stderr = McpServerHostTests.ErrorOutputAsync(process).WaitAsync(cancellation.Token);
        await process.WaitForExitAsync(cancellation.Token);

        Assert.Equal(1, process.ExitCode);
        Assert.Equal(string.Empty, await stdout);
        Assert.Equal($"The data folder does not exist: {missing}\nThe data folder is located relative to the executable. Run --init-portfolio with the same executable your MCP client launches, or start the StockAnalyzer application once to create the Data folder.\n", await stderr);
        Assert.False(Directory.Exists(missing));
    }

    private static Process StartIn(string isolatedDataRoot, string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        startInfo.ArgumentList.Add(McpServerHostTests.LocateServerAssembly());
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment[PathDiscovery.UiTestEnabledEnvironmentVariable] = "1";
        startInfo.Environment[PathDiscovery.UiTestDataRootEnvironmentVariable] = isolatedDataRoot;
        Process process = Process.Start(startInfo)!;
        process.StandardInput.NewLine = "\n";
        return process;
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Parse_EnableChartExportFlagAndExportChartsModeRules()
    {
        McpCommandLineResult mcpResult = McpCommandLine.Parse(new[] { McpCommandLine.EnableChartExportToken });
        Assert.IsType<McpCommand.Run>(mcpResult.Command);
        Assert.True(mcpResult.EnableChartExport);

        McpCommandLineResult cliResult = McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T,MSFT", "--timeframes", "D1,W1", "--overwrite" });
        var exportCmd = Assert.IsType<McpCommand.ExportCharts>(cliResult.Command);
        Assert.Equal(new[] { "7203-T", "MSFT" }, exportCmd.Options.Symbols);
        Assert.Equal(new[] { "D1", "W1" }, exportCmd.Options.TimeFrames);
        Assert.True(exportCmd.Options.Overwrite);

        // Mutually exclusive with MCP flags
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", McpCommandLine.EnableChartExportToken }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.EnableExecutionToken, McpCommandLine.ExportChartsToken, "--symbols", "7203-T" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--toolset", "core" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--help" }).Command);

        // Target and overlay mutual exclusions
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--group-id", Guid.NewGuid().ToString() }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--offset", "1" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--overlays-json", "[]", "--overlays-file", "x.json" }).Command);

        string overview = McpHelpText.Overview(new McpToolRegistry(Array.Empty<IMcpTool>()), includeExecutionTools: false);
        Assert.Contains(McpCommandLine.EnableChartExportToken, overview, StringComparison.Ordinal);
        Assert.Contains(McpCommandLine.ExportChartsToken, overview, StringComparison.Ordinal);

        // --aspect-ratio valid forms
        McpCommandLineResult wRatio = McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--width", "1000", "--aspect-ratio", "50" });
        var wCmd = Assert.IsType<McpCommand.ExportCharts>(wRatio.Command);
        Assert.Equal(1000, wCmd.Options.Width);
        Assert.Null(wCmd.Options.Height);
        Assert.Equal(50m, wCmd.Options.AspectRatioPer100);

        McpCommandLineResult hRatio = McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--height", "540", "--aspect-ratio", "56.25" });
        var hCmd = Assert.IsType<McpCommand.ExportCharts>(hRatio.Command);
        Assert.Null(hCmd.Options.Width);
        Assert.Equal(540, hCmd.Options.Height);
        Assert.Equal(56.25m, hCmd.Options.AspectRatioPer100);

        // --aspect-ratio invalid / XOR exclusions
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--width", "1000", "--height", "500", "--aspect-ratio", "50" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--aspect-ratio", "50" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--width", "1000", "--aspect-ratio", "9.99" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--width", "1000", "--aspect-ratio", "1000.01" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--width", "1000", "--aspect-ratio", "50", "--aspect-ratio", "50" }).Command);
    }

    private static string Unknown(string token) => "invalid:" + McpCommandLine.UnknownArgumentMessage(token);

    private static string Help(string tool) => "help:" + tool;

    private static string Describe(McpCommand command) => command switch
    {
        McpCommand.Run => "run",
        McpCommand.Version => "version",
        McpCommand.InitPortfolio => "init-portfolio",
        McpCommand.ExportCharts => "export-charts",
        McpCommand.ImportSearchKnowledge => "import-search-knowledge",
        McpCommand.RebuildSearchIndex => "rebuild-search-index",
        McpCommand.Help help => "help:" + (help.ToolName ?? "<none>"),
        McpCommand.Invalid invalid => "invalid:" + invalid.Message,
        _ => throw new InvalidOperationException(),
    };

    private static Task<string> Noop(JsonElement arguments, CancellationToken cancellationToken) => Task.FromResult("{}");

    private static long? Hint(JsonElement property, string key) => property.TryGetProperty(key, out JsonElement value) ? value.GetInt64() : null;

    private static async Task<(string Stdout, string Stderr, int ExitCode)> RunAsync(params string[] arguments)
    {
        using Process process = McpServerHostTests.StartServer(arguments);
        try
        {
            using var cancellation = new CancellationTokenSource(ProcessTimeout);
            process.StandardInput.Close();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellation.Token);
            Task<string> stderr = McpServerHostTests.ErrorOutputAsync(process).WaitAsync(cancellation.Token);
            await process.WaitForExitAsync(cancellation.Token);
            return (await stdout, await stderr, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public void Parse_ComparisonSeriesShortAndJsonFlags_EnforceMutualExclusionAndValidation()
    {
        McpCommandLineResult shortOk = McpCommandLine.Parse(new[]
        {
            McpCommandLine.ExportChartsToken,
            "--comparison-series", "7203-T:Line,MSFT:Area,AAPL",
            "--timeframes", "D1",
        });
        var shortCmd = Assert.IsType<McpCommand.ExportCharts>(shortOk.Command);
        Assert.NotNull(shortCmd.Options.ComparisonSeries);
        Assert.Equal(3, shortCmd.Options.ComparisonSeries!.Count);
        Assert.Equal(("7203-T", ChartType.Line), (shortCmd.Options.ComparisonSeries[0].RawSymbol, shortCmd.Options.ComparisonSeries[0].ChartType));
        Assert.Equal(("MSFT", ChartType.Area), (shortCmd.Options.ComparisonSeries[1].RawSymbol, shortCmd.Options.ComparisonSeries[1].ChartType));
        Assert.Equal(("AAPL", ChartType.Candlestick), (shortCmd.Options.ComparisonSeries[2].RawSymbol, shortCmd.Options.ComparisonSeries[2].ChartType));

        McpCommandLineResult jsonOk = McpCommandLine.Parse(new[]
        {
            McpCommandLine.ExportChartsToken,
            "--comparison-series-json", "[{\"symbol\":\"7203-T\",\"chartType\":\"OHLCBar\"},{\"symbol\":\"MSFT\"}]",
        });
        var jsonCmd = Assert.IsType<McpCommand.ExportCharts>(jsonOk.Command);
        Assert.NotNull(jsonCmd.Options.ComparisonSeries);
        Assert.Equal(ChartType.OHLCBar, jsonCmd.Options.ComparisonSeries![0].ChartType);
        Assert.Equal(ChartType.Candlestick, jsonCmd.Options.ComparisonSeries[1].ChartType);

        // 4-way mutual exclusion (--symbols, --group-id, --comparison-series, --comparison-series-json)
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--comparison-series", "7203-T" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--group-id", Guid.NewGuid().ToString(), "--comparison-series", "7203-T" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--symbols", "7203-T", "--comparison-series-json", "[{\"symbol\":\"7203-T\"}]" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T", "--comparison-series-json", "[{\"symbol\":\"7203-T\"}]" }).Command);

        // --offset / --limit restricted strictly to --group-id
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T,MSFT", "--offset", "1" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T,MSFT", "--limit", "5" }).Command);

        // Unsupported comparison flags
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T", "--skip-unchanged" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T", "--export-indicators-separately" }).Command);

        // Malformed short syntax: multiple colons, trailing colon, empty comma elements, invalid ChartType
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T:Line:Extra" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T:" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", ":Line" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T,,MSFT" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T,MSFT," }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ExportChartsToken, "--comparison-series", "7203-T:NotAChartType" }).Command);
    }

    [Fact]
    public void DataDirFlag_ParsesValidDirectory_RejectsInvalidUsage_AndOverridesMarketDataConfiguration()
    {
        McpCommandLineResult ok = McpCommandLine.Parse(new[] { McpCommandLine.DataDirToken, "custom-data-dir", McpCommandLine.EnableChartExportToken });
        Assert.IsType<McpCommand.Run>(ok.Command);
        Assert.Equal("custom-data-dir", ok.DataDir);
        Assert.True(ok.EnableChartExport);

        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.DataDirToken }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.DataDirToken, "  " }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.DataDirToken, McpCommandLine.EnableExecutionToken }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.DataDirToken, "dir1", McpCommandLine.DataDirToken, "dir2" }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.VersionToken, McpCommandLine.DataDirToken, "dir1" }).Command);

        using McpServerRuntime helpRuntime = CreateRuntime();
        Assert.Contains(McpCommandLine.DataDirToken, McpHelpText.Overview(helpRuntime.Tools, includeExecutionTools: false), StringComparison.Ordinal);

        string overrideDir = Path.Combine(Path.GetTempPath(), "sa_datadir_cfg_" + Guid.NewGuid().ToString("N"));
        string nonExistentUserSettings = Path.Combine(overrideDir, "missing_user_settings.json");
        var cfg = McpServerComposition.LoadConfiguration(AppContext.BaseDirectory, nonExistentUserSettings, dataDirOverride: overrideDir);
        string expectedFull = Path.GetFullPath(overrideDir);
        Assert.Equal(Path.Combine(expectedFull, "Daily"), cfg["MarketDataSettings:DailyDataPath"]);
        Assert.Equal(Path.Combine(expectedFull, "Weekly"), cfg["MarketDataSettings:WeeklyDataPath"]);
        Assert.Equal(Path.Combine(expectedFull, "Monthly"), cfg["MarketDataSettings:MonthlyDataPath"]);
        Assert.Equal(Path.Combine(expectedFull, "Metadata"), cfg["MarketDataSettings:MetadataPath"]);
        Assert.Equal(Path.Combine(expectedFull, "Tickers.csv"), cfg["MarketDataSettings:TickerListPath"]);
    }

    private McpServerRuntime CreateRuntime(params (string Key, int Value)[] limits)
        => CreateRuntimeWithExecution(false, limits);

    private McpServerRuntime CreateRuntimeWithExecution(bool enableExecution, params (string Key, int Value)[] limits)
        => CreateRuntimeWithExecution(enableExecution, enableChartExport: false, limits);

    private McpServerRuntime CreateRuntimeWithExecution(bool enableExecution, bool enableChartExport, params (string Key, int Value)[] limits)
    {
        McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot, limits),
            new LogSink(new StringWriter(), quiet: true),
            enableExecution: enableExecution,
            enableChartExport: enableChartExport);
        _runtimes.Add(runtime);
        return runtime;
    }

    // ---- M08 (T-BK-01 .. T-BK-04) ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("offline_strong")]
    [InlineData("online_per_store")]
    public async Task Bk01_VerifyBackupPackage_ValidModes_ReportStructuralOnly_AndRedactedOutput(string consistencyMode)
    {
        string pkgRoot = Path.Combine(_emptyRoot, "pkg_" + consistencyMode);
        SeedValidBackupPackage(pkgRoot, consistencyMode);

        McpCommandLineResult parsed = McpCommandLine.Parse(new[]
        {
            McpCommandLine.VerifyBackupPackageToken, "--package-dir", pkgRoot, "--json",
        });
        var cmd = Assert.IsType<McpCommand.VerifyBackupPackage>(parsed.Command);
        Assert.False(parsed.EnableExecution);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exitCode = await BackupVerificationCliRunner.RunAsync(cmd.Options, stdout, stderr, CancellationToken.None);

        Assert.Equal(McpCommandLine.ExitOk, exitCode);
        Assert.Empty(stderr.ToString());

        string outText = stdout.ToString();
        Assert.DoesNotContain(pkgRoot, outText, StringComparison.OrdinalIgnoreCase);

        using JsonDocument doc = JsonDocument.Parse(outText);
        Assert.Equal("structural_only", doc.RootElement.GetProperty("status").GetString());
        Assert.True(doc.RootElement.GetProperty("structuralVerified").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("completenessCertified").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("restoreEligible").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("writerQuiescenceCertified").GetBoolean());
        Assert.Equal(consistencyMode, doc.RootElement.GetProperty("consistencyMode").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("storeCount").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("fileCount").GetInt32());
    }

    [Fact]
    public async Task Bk02_VerifyBackupPackage_RejectsTampering_Schema_Links_AndPathCollisions()
    {
        // 1) Payload digest / byte tampering
        string pkgTamper = Path.Combine(_emptyRoot, "pkg_tamper");
        SeedValidBackupPackage(pkgTamper, "offline_strong");
        string notesPayload = Path.Combine(pkgTamper, "notes", "notes.db");
        await File.WriteAllBytesAsync(notesPayload, Encoding.UTF8.GetBytes("tampered-bytes"));
        var resTamper = await BackupPackageVerifier.VerifyPackageAsync(new(pkgTamper));
        Assert.False(resTamper.IsStructurallyValid);
        Assert.Equal("DIGEST_OR_SIZE_MISMATCH", resTamper.FailureCode);

        // 2) Symlink / junction rejection
        if (OperatingSystem.IsWindows())
        {
            string pkgLink = Path.Combine(_emptyRoot, "pkg_link");
            SeedValidBackupPackage(pkgLink, "offline_strong");
            string realExtra = Path.Combine(_emptyRoot, "real_extra");
            Directory.CreateDirectory(realExtra);
            string junctionPath = Path.Combine(pkgLink, "notes", "link_dir");
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{realExtra}\"")
            { CreateNoWindow = true, UseShellExecute = false })!)
            {
                p.WaitForExit();
                Assert.Equal(0, p.ExitCode);
            }
            try
            {
                var resLink = await BackupPackageVerifier.VerifyPackageAsync(new(pkgLink));
                Assert.False(resLink.IsStructurallyValid);
                Assert.Equal("SYMLINK_REJECTED", resLink.FailureCode);
            }
            finally
            {
                if (Directory.Exists(junctionPath))
                {
                    Directory.Delete(junctionPath, recursive: false);
                }
            }
        }

        // 3) Bad manifest version / mode / store schema / overlapping prefixes / traversal / duplicate JSON key / unowned extra file
        string pkgSchema = Path.Combine(_emptyRoot, "pkg_bad_manifest");
        SeedValidBackupPackage(pkgSchema, "offline_strong");
        string manifestPath = Path.Combine(pkgSchema, BackupPackageVerifier.ManifestFileName);

        await File.WriteAllTextAsync(manifestPath, "{\"manifest_version\":2,\"created_utc\":\"2026-12-30T00:00:00Z\",\"consistency_mode\":\"offline_strong\",\"stores\":[],\"files\":[]}");
        Assert.Equal("UNSUPPORTED_MANIFEST_VERSION", (await BackupPackageVerifier.VerifyPackageAsync(new(pkgSchema))).FailureCode);

        await File.WriteAllTextAsync(manifestPath, "{\"manifest_version\":1,\"created_utc\":\"2026-12-30T00:00:00Z\",\"consistency_mode\":\"best_effort\",\"stores\":[],\"files\":[]}");
        Assert.Equal("UNSUPPORTED_CONSISTENCY_MODE", (await BackupPackageVerifier.VerifyPackageAsync(new(pkgSchema))).FailureCode);

        // Traverse / drive / backslash path rejected
        byte[] payloadA = await File.ReadAllBytesAsync(Path.Combine(pkgSchema, "notes", "notes.db"));
        string shaA = Convert.ToHexString(SHA256.HashData(payloadA)).ToLowerInvariant();
        string badPathJson = JsonSerializer.Serialize(new
        {
            manifest_version = 1,
            created_utc = "2026-12-30T00:00:00Z",
            consistency_mode = "offline_strong",
            stores = new[] { new { store_id = "notes", captured_utc = "2026-12-30T00:00:00Z", schema_version = 1, prefix = "notes" } },
            files = new[] { new { store_id = "notes", relative_path = "notes/../notes/notes.db", size_bytes = payloadA.Length, sha256 = shaA } },
        });
        await File.WriteAllTextAsync(manifestPath, badPathJson);
        Assert.Equal("PATH_SECURITY_VIOLATION", (await BackupPackageVerifier.VerifyPackageAsync(new(pkgSchema))).FailureCode);

        // Overlapping store prefixes rejected
        string overlapJson = JsonSerializer.Serialize(new
        {
            manifest_version = 1,
            created_utc = "2026-12-30T00:00:00Z",
            consistency_mode = "offline_strong",
            stores = new[]
            {
                new { store_id = "a", captured_utc = "2026-12-30T00:00:00Z", schema_version = 1, prefix = "notes" },
                new { store_id = "b", captured_utc = "2026-12-30T00:00:00Z", schema_version = 1, prefix = "notes/sub" },
            },
            files = new[] { new { store_id = "a", relative_path = "notes/notes.db", size_bytes = payloadA.Length, sha256 = shaA } },
        });
        await File.WriteAllTextAsync(manifestPath, overlapJson);
        Assert.Equal("OWNERSHIP_VIOLATION", (await BackupPackageVerifier.VerifyPackageAsync(new(pkgSchema))).FailureCode);

        // Unsupported store schema rejected
        string unsupportedSchemaJson = JsonSerializer.Serialize(new
        {
            manifest_version = 1,
            created_utc = "2026-12-30T00:00:00Z",
            consistency_mode = "offline_strong",
            stores = new[] { new { store_id = "notes", captured_utc = "2026-12-30T00:00:00Z", schema_version = 999, prefix = "notes" } },
            files = new[] { new { store_id = "notes", relative_path = "notes/notes.db", size_bytes = payloadA.Length, sha256 = shaA } },
        });
        await File.WriteAllTextAsync(manifestPath, unsupportedSchemaJson);
        Assert.Equal("UNSUPPORTED_STORE_SCHEMA", (await BackupPackageVerifier.VerifyPackageAsync(new(pkgSchema))).FailureCode);

        // Extra unowned file on disk fails exact ordinal payload set check
        string pkgExtra = Path.Combine(_emptyRoot, "pkg_extra");
        SeedValidBackupPackage(pkgExtra, "offline_strong");
        await File.WriteAllTextAsync(Path.Combine(pkgExtra, "notes", "extra.db"), "extra");
        Assert.Equal("PAYLOAD_SET_MISMATCH", (await BackupPackageVerifier.VerifyPackageAsync(new(pkgExtra))).FailureCode);
    }

    [Theory]
    [InlineData("--apply")]
    [InlineData("--restore")]
    [InlineData("--repair")]
    [InlineData("--pre-restore-dir")]
    [InlineData("--create")]
    [InlineData("--write")]
    public void Bk03_VerifyBackupPackage_RejectsWriteAndRestoreModesBeforeOpeningAnyTarget(string blockedFlag)
    {
        string nonExistentDir = Path.Combine(_emptyRoot, "does_not_exist");
        McpCommandLineResult parsed = McpCommandLine.Parse(new[]
        {
            McpCommandLine.VerifyBackupPackageToken, "--package-dir", nonExistentDir, blockedFlag,
        });
        var invalid = Assert.IsType<McpCommand.Invalid>(parsed.Command);
        Assert.Contains("prohibited", invalid.Message, StringComparison.OrdinalIgnoreCase);

        // Also cannot combine with MCP server execution/toolset switches
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[]
        {
            McpCommandLine.VerifyBackupPackageToken, "--package-dir", nonExistentDir, "--enable-execution",
        }).Command);
    }

    [Fact]
    public async Task Bk03_VerifyBackupPackage_PreservesAllFilesZeroMutations_AndExcludedFromReadOnlyServices()
    {
        string pkgRoot = Path.Combine(_emptyRoot, "pkg_ro");
        string destRoot = Path.Combine(_emptyRoot, "dest_ro");
        SeedValidBackupPackage(pkgRoot, "offline_strong");
        Directory.CreateDirectory(destRoot);

        var pkgBefore = Directory.GetFiles(pkgRoot, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToDictionary(p => p, p => (Bytes: File.ReadAllBytes(p), LastWrite: File.GetLastWriteTimeUtc(p)));

        var cmd = Assert.IsType<McpCommand.VerifyBackupPackage>(
            McpCommandLine.Parse(new[]
            {
                McpCommandLine.VerifyBackupPackageToken, "--package-dir", pkgRoot, "--destination-dir", destRoot, "--json",
            }).Command);
        int exit = await BackupVerificationCliRunner.RunAsync(cmd.Options, new StringWriter(), new StringWriter(), CancellationToken.None);
        Assert.Equal(McpCommandLine.ExitOk, exit);

        Assert.Equal(pkgBefore.Keys.ToArray(), Directory.GetFiles(pkgRoot, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).ToArray());
        foreach (var (path, snap) in pkgBefore)
        {
            Assert.Equal(snap.Bytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(snap.LastWrite, File.GetLastWriteTimeUtc(path));
        }
        Assert.Empty(Directory.GetFileSystemEntries(destRoot));

        // ESC-08: zero registration in ReadOnlyCoreServiceCollectionExtensions
        var roServices = new ServiceCollection();
        StockAnalyzer.Core.ReadOnly.ReadOnlyCoreServiceCollectionExtensions.AddStockAnalyzerReadOnlyCore(
            roServices, McpTestSupport.EmptyDataConfiguration(_emptyRoot));
        Assert.DoesNotContain(roServices, d =>
            (d.ServiceType.FullName?.Contains("Backup", StringComparison.OrdinalIgnoreCase) ?? false)
            || (d.ImplementationType?.FullName?.Contains("Backup", StringComparison.OrdinalIgnoreCase) ?? false));
    }

    [Fact]
    public async Task Bk04_RejectsStraySidecarsWithoutDeletion_AndExcludesFromMcpDiscoveryAndCalls()
    {
        string pkgRoot = Path.Combine(_emptyRoot, "pkg_sidecar");
        SeedValidBackupPackage(pkgRoot, "offline_strong");
        string strayWal = Path.Combine(pkgRoot, "notes", "notes.db-wal");
        await File.WriteAllBytesAsync(strayWal, new byte[] { 1, 2, 3, 4 });

        var res = await BackupPackageVerifier.VerifyPackageAsync(new(pkgRoot));
        Assert.False(res.IsStructurallyValid);
        Assert.Equal("STRAY_SIDECAR_FOUND", res.FailureCode);
        Assert.True(File.Exists(strayWal));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(strayWal));

        using McpServerRuntime runtime = CreateRuntimeWithExecution(enableExecution: true, enableChartExport: true);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        foreach (RegisteredTool t in runtime.Tools.CallableTools)
        {
            Assert.DoesNotContain("backup", t.Tool.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("restore", t.Tool.Name, StringComparison.OrdinalIgnoreCase);
        }

        string? callJson = await runtime.Dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":77,"method":"tools/call","params":{"name":"sa_verify_backup_package","arguments":{}}}""",
            CancellationToken.None);
        Assert.NotNull(callJson);
        Assert.Contains("\"error\"", callJson, StringComparison.Ordinal);
    }

    private static void SeedValidBackupPackage(string packageDir, string consistencyMode)
    {
        Directory.CreateDirectory(Path.Combine(packageDir, "notes"));
        Directory.CreateDirectory(Path.Combine(packageDir, "portfolio"));
        byte[] notesBytes = Encoding.UTF8.GetBytes("sqlite-notes-payload-fixture");
        byte[] portBytes = Encoding.UTF8.GetBytes("parquet-portfolio-payload-fixture");
        File.WriteAllBytes(Path.Combine(packageDir, "notes", "notes.db"), notesBytes);
        File.WriteAllBytes(Path.Combine(packageDir, "portfolio", "positions.parquet"), portBytes);

        var manifest = new
        {
            manifest_version = 1,
            created_utc = "2026-12-30T00:00:00Z",
            consistency_mode = consistencyMode,
            stores = new object[]
            {
                new { store_id = "notes", captured_utc = "2026-12-30T00:00:00Z", schema_version = 1, prefix = "notes" },
                new { store_id = "portfolio", captured_utc = "2026-12-30T00:00:00Z", user_version = 1, prefix = "portfolio" },
            },
            files = new[]
            {
                new
                {
                    store_id = "notes",
                    relative_path = "notes/notes.db",
                    size_bytes = notesBytes.LongLength,
                    sha256 = Convert.ToHexString(SHA256.HashData(notesBytes)).ToLowerInvariant(),
                },
                new
                {
                    store_id = "portfolio",
                    relative_path = "portfolio/positions.parquet",
                    size_bytes = portBytes.LongLength,
                    sha256 = Convert.ToHexString(SHA256.HashData(portBytes)).ToLowerInvariant(),
                },
            },
        };
        File.WriteAllText(Path.Combine(packageDir, BackupPackageVerifier.ManifestFileName), JsonSerializer.Serialize(manifest));
    }

    [Fact]
    public async Task VerifyBackupPackage_RejectsNonUtcTimestampAndAcceptsCustomManifestPathInPackage()
    {
        string pkgRoot = Path.Combine(_emptyRoot, "pkg_custom_manifest");
        SeedValidBackupPackage(pkgRoot, "offline_strong");

        // 1. Custom manifest inside package root is excluded from payload scan instead of failing PAYLOAD_SET_MISMATCH
        string defaultManifest = Path.Combine(pkgRoot, BackupPackageVerifier.ManifestFileName);
        string customManifest = Path.Combine(pkgRoot, "custom_backup_manifest.json");
        File.Move(defaultManifest, customManifest);

        var ok = await BackupPackageVerifier.VerifyPackageAsync(new(pkgRoot, ManifestPath: customManifest));
        Assert.True(ok.IsStructurallyValid, $"{ok.FailureCode}: {ok.Message}");

        // 2. Non-UTC offset or missing time component in created_utc is rejected fail-closed
        string json = await File.ReadAllTextAsync(customManifest);
        await File.WriteAllTextAsync(customManifest, json.Replace("\"created_utc\":\"2026-12-30T00:00:00Z\"", "\"created_utc\":\"2026-12-30T00:00:00+09:00\""));
        var nonUtc = await BackupPackageVerifier.VerifyPackageAsync(new(pkgRoot, ManifestPath: customManifest));
        Assert.False(nonUtc.IsStructurallyValid);
        Assert.Equal("MANIFEST_INVALID", nonUtc.FailureCode);
    }
}

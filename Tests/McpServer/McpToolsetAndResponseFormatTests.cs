using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Task 1: CLI <c>--toolset</c> profile partition, CLI <c>--response-format</c> (<c>dual</c> | <c>text-only</c>),
/// and runtime filtering/serialization behavior.
/// </summary>
public sealed class McpToolsetAndResponseFormatTests : IDisposable
{
    private readonly string _emptyRoot = Path.Combine(Path.GetTempPath(), "SaMcpToolset-" + Guid.NewGuid().ToString("N"));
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

    private McpServerRuntime CreateRuntime(
        bool enableExecution = false,
        bool enableDiscussion = false,
        IReadOnlyList<string>? toolsets = null,
        McpResponseFormat responseFormat = McpResponseFormat.Dual,
        bool enableChartExport = false,
        bool enableNotesWrite = false,
        bool enablePortfolioWrite = false,
        bool enableDrawingsWrite = false, bool enableWatchlistWrite = false, bool enableLiveChartControl = false)
    {
        McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(new StringWriter(), quiet: true),
            enableExecution: enableExecution,
            enableDiscussion: enableDiscussion,
            toolsets: toolsets,
            responseFormat: responseFormat,
            enableNotesWrite: enableNotesWrite,
            enablePortfolioWrite: enablePortfolioWrite,
            notesDirectory: Path.Combine(_emptyRoot, "Notes"),
            portfoliosDirectory: Path.Combine(_emptyRoot, "Portfolios"),
            enableChartExport: enableChartExport,
            enableDrawingsWrite: enableDrawingsWrite, enableWatchlistWrite: enableWatchlistWrite,
            enableLiveChartControl: enableLiveChartControl,
            aiDrawingsDirectory: Path.Combine(_emptyRoot, "AiDrawings"));
        _runtimes.Add(runtime);
        return runtime;
    }

    private const int DefaultReadOnlyToolCount = 64;
    private const int CoreProfileToolCount = 19;

    // ---- Partition completeness invariant -----------------------------------------------------------------------------

    [Fact]
    public void ToolsetCatalog_EightProfilesFormExactPartitionOfReadOnlyTools()
    {
        McpServerRuntime full = CreateRuntime();
        string[] allReadOnlyNames = full.Tools.Tools.Select(t => t.Tool.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(DefaultReadOnlyToolCount, allReadOnlyNames.Length);
        Assert.Equal(8, McpToolsetCatalog.Profiles.Count);
        Assert.Equal(CoreProfileToolCount, McpToolsetCatalog.Profiles["core"].Count);
        Assert.Contains("sa_query_knowledge", McpToolsetCatalog.Profiles["core"]);
        Assert.Equal(6, McpToolsetCatalog.Profiles["backtest"].Count);
        Assert.Equal(6, McpToolsetCatalog.Profiles["technical"].Count);
        Assert.Equal(11, McpToolsetCatalog.Profiles["technical-extended"].Count);
        Assert.Equal(6, McpToolsetCatalog.Profiles["pair-trading"].Count);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string profile, IReadOnlySet<string> members) in McpToolsetCatalog.Profiles)
        {
            Assert.NotEmpty(members);
            foreach (string name in members)
            {
                Assert.True(seen.Add(name), $"Tool '{name}' appears in multiple profiles (duplicate in '{profile}').");
            }
        }

        Assert.Equal(allReadOnlyNames, seen.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void ToolsetCatalog_OptInFamiliesFormExactPartitionOfOptInToolsAndActivationHints()
    {
        McpServerRuntime readOnly = CreateRuntime();
        var readOnlySet = readOnly.Tools.Tools.Select(t => t.Tool.Name).ToHashSet(StringComparer.Ordinal);
        McpServerRuntime allOptIns = CreateRuntime(
            enableExecution: true,
            enableDiscussion: true,
            enableChartExport: true,
            enableNotesWrite: true,
            enablePortfolioWrite: true,
            enableDrawingsWrite: true, enableWatchlistWrite: true, enableLiveChartControl: true);
        string[] optInNames = allOptIns.Tools.Tools
            .Select(t => t.Tool.Name)
            .Where(n => !readOnlySet.Contains(n))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(38, optInNames.Length);
        Assert.Equal(8, McpToolsetCatalog.OptInFamilies.Count);

        var seenOptIn = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string mode, (string cliFlag, IReadOnlySet<string> members)) in McpToolsetCatalog.OptInFamilies)
        {
            Assert.NotEmpty(members);
            foreach (string name in members)
            {
                Assert.False(readOnlySet.Contains(name), $"Opt-in tool '{name}' overlaps read-only catalog.");
                Assert.True(seenOptIn.Add(name), $"Opt-in tool '{name}' appears in multiple families (duplicate in '{mode}').");
                Assert.True(McpToolsetCatalog.TryGetActivationRequirement(name, out string resolvedMode, out string resolvedFlag, out bool isToolsetProfile));
                Assert.Equal(mode, resolvedMode);
                Assert.Equal(cliFlag, resolvedFlag);
                Assert.False(isToolsetProfile);
                Assert.Contains($"opt-in mode '{mode}'", McpToolsetCatalog.FormatInactiveToolHint(name), StringComparison.Ordinal);
            }
        }

        Assert.Equal(optInNames, seenOptIn.OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.True(McpToolsetCatalog.TryGetActivationRequirement("sa_run_backtest", out string btProfile, out string btFlag, out bool btIsProfile));
        Assert.Equal(McpToolsetCatalog.BacktestProfile, btProfile);
        Assert.Equal("--toolset backtest", btFlag);
        Assert.True(btIsProfile);
        Assert.Contains("profile 'backtest'", McpToolsetCatalog.FormatInactiveToolHint("sa_run_backtest"), StringComparison.Ordinal);
    }

    // ---- McpToolsetCatalog.TryParse -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("all", new[] { "all" })]
    [InlineData("core", new[] { "core" })]
    [InlineData("core,technical", new[] { "core", "technical" })]
    [InlineData("core,technical-extended", new[] { "core", "technical-extended" })]
    [InlineData("core,core,ml", new[] { "core", "ml" })]
    [InlineData("pair-trading", new[] { "pair-trading" })]
    [InlineData("core,technical,technical-extended,screener,backtest,portfolio,ml,pair-trading", new[] { "core", "technical", "technical-extended", "screener", "backtest", "portfolio", "ml", "pair-trading" })]
    public void TryParse_AcceptsValidProfilesAndFoldsDuplicates(string raw, string[] expected)
    {
        Assert.True(McpToolsetCatalog.TryParse(raw, out IReadOnlyList<string> parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",")]
    [InlineData("core,")]
    [InlineData(",core")]
    [InlineData("core,,ml")]
    [InlineData("CORE")]
    [InlineData(" core")]
    [InlineData("core ")]
    [InlineData("unknown")]
    [InlineData("--help")]
    public void TryParse_RejectsEmptyMalformedOrUnknownProfiles(string raw)
    {
        Assert.False(McpToolsetCatalog.TryParse(raw, out IReadOnlyList<string> parsed));
        Assert.Empty(parsed);
    }

    // ---- McpCommandLine.Parse -----------------------------------------------------------------------------------------

    [Fact]
    public void Parse_ReadsToolsetAndResponseFormatOptions()
    {
        McpCommandLineResult parsed = McpCommandLine.Parse(new[] { "--toolset", "core,technical", "--response-format", "text-only", "--enable-execution", "--compact-defaults" });

        Assert.IsType<McpCommand.Run>(parsed.Command);
        Assert.True(parsed.EnableExecution);
        Assert.True(parsed.CompactDefaults);
        Assert.Equal(new[] { "core", "technical" }, parsed.Toolsets);
        Assert.Equal(McpResponseFormat.TextOnly, parsed.ResponseFormat);
    }

    [Fact]
    public void Parse_DefaultsAreNullToolsetsAndDualFormat()
    {
        McpCommandLineResult parsed = McpCommandLine.Parse(Array.Empty<string>());

        Assert.IsType<McpCommand.Run>(parsed.Command);
        Assert.Null(parsed.Toolsets);
        Assert.True(parsed.ProgressiveDiscovery);
        Assert.False(parsed.CompactDefaults);
        Assert.Equal(McpResponseFormat.Dual, parsed.ResponseFormat);

        McpCommandLineResult directDefault = McpCommandLine.Parse(new[] { McpCommandLine.NoProgressiveDiscoveryToken });
        Assert.IsType<McpCommand.Run>(directDefault.Command);
        Assert.False(directDefault.ProgressiveDiscovery);
        Assert.Equal(StockAnalyzer.Core.Models.Settings.McpToolsetProfiles.RecommendedPresetProfiles, directDefault.Toolsets);
    }

    [Fact]
    public void Parse_AllowsHelpCombinedWithToolset()
    {
        McpCommandLineResult parsed = McpCommandLine.Parse(new[] { "--help", "--toolset", "core" });
        var help = Assert.IsType<McpCommand.Help>(parsed.Command);
        Assert.Null(help.ToolName);
        Assert.Equal(new[] { "core" }, parsed.Toolsets);

        McpCommandLineResult withTool = McpCommandLine.Parse(new[] { "--help", "sa_get_candles", "--toolset", "core" });
        var helpTool = Assert.IsType<McpCommand.Help>(withTool.Command);
        Assert.Equal("sa_get_candles", helpTool.ToolName);
        Assert.Equal(new[] { "core" }, withTool.Toolsets);
    }

    [Theory]
    [InlineData(new[] { "--toolset" }, "Invalid --toolset value ''.")]
    [InlineData(new[] { "--toolset", "" }, "Invalid --toolset value ''.")]
    [InlineData(new[] { "--toolset", "core," }, "Invalid --toolset value 'core,'.")]
    [InlineData(new[] { "--toolset", "bogus" }, "Invalid --toolset value 'bogus'.")]
    [InlineData(new[] { "--toolset", "--help" }, "Invalid --toolset value '--help'.")]
    [InlineData(new[] { "--toolset", "core", "--toolset", "ml" }, "Duplicate argument '--toolset'.")]
    [InlineData(new[] { "--toolset", "core", "--version" }, "Unknown argument '--version'.")]
    [InlineData(new[] { "--version", "--toolset", "core" }, "Unknown argument '--toolset'.")]
    [InlineData(new[] { "--response-format" }, "Invalid --response-format value ''.")]
    [InlineData(new[] { "--response-format", "json" }, "Invalid --response-format value 'json'.")]
    [InlineData(new[] { "--response-format", "TEXT-ONLY" }, "Invalid --response-format value 'TEXT-ONLY'.")]
    [InlineData(new[] { "--response-format", "dual", "--response-format", "text-only" }, "Duplicate argument '--response-format'.")]
    [InlineData(new[] { "--help", "--help" }, "Unknown argument '--help'.")]
    [InlineData(new[] { "--compact-defaults", "--compact-defaults" }, "Duplicate argument '--compact-defaults'.")]
    [InlineData(new[] { "--response-format", "text-only", "--version" }, "Unknown argument '--version'.")]
    public void Parse_RejectsBadToolsetOrResponseFormatArguments(string[] args, string expectedPrefix)
    {
        McpCommandLineResult parsed = McpCommandLine.Parse(args);
        var invalid = Assert.IsType<McpCommand.Invalid>(parsed.Command);
        Assert.StartsWith(expectedPrefix, invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_TruncatesLongInvalidValuesInErrorMessage()
    {
        string overLong = new('x', 150);
        var invalidToolset = Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--toolset", overLong }).Command);
        Assert.Contains($"'{new string('x', 100)}...'", invalidToolset.Message, StringComparison.Ordinal);

        var invalidFormat = Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { "--response-format", overLong }).Command);
        Assert.Contains($"'{new string('x', 100)}...'", invalidFormat.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HelpOverview_DocumentsToolsetAndResponseFormatOptions()
    {
        McpServerRuntime runtime = CreateRuntime();
        string overview = McpHelpText.Overview(runtime.Tools, includeExecutionTools: false);

        Assert.Contains("--toolset <names>", overview);
        Assert.Contains("--response-format <mode>", overview);
        Assert.Contains("--compact-defaults", overview);
        Assert.Contains("--no-progressive-discovery", overview);
    }

    // ---- Runtime tools/list filtering ---------------------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_FiltersReadOnlyToolsByToolsetWhilePreservingExecutionAndDiscussionFlags()
    {
        McpServerRuntime coreOnly = CreateRuntime(toolsets: new[] { "core" });
        await coreOnly.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument coreList = JsonDocument.Parse((await coreOnly.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", CancellationToken.None))!);
        string[] coreNames = coreList.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(McpToolsetCatalog.Profiles["core"].OrderBy(n => n, StringComparer.Ordinal).ToArray(), coreNames);

        McpServerRuntime coreAndMl = CreateRuntime(toolsets: new[] { "core", "ml" });
        Assert.Equal(CoreProfileToolCount + 4, coreAndMl.Tools.Tools.Count);

        McpServerRuntime coreWithExecAndDisc = CreateRuntime(enableExecution: true, enableDiscussion: true, toolsets: new[] { "core" });
        Assert.Equal(CoreProfileToolCount + 9 + 9, coreWithExecAndDisc.Tools.Tools.Count);

        McpServerRuntime pairTradingOnly = CreateRuntime(toolsets: new[] { "pair-trading" });
        Assert.Equal(McpToolsetCatalog.Profiles["pair-trading"].OrderBy(n => n, StringComparer.Ordinal),
            pairTradingOnly.Tools.Tools.Select(t => t.Tool.Name));

        McpServerRuntime allExplicit = CreateRuntime(toolsets: new[] { "all" });
        Assert.Equal(DefaultReadOnlyToolCount, allExplicit.Tools.Tools.Count);

        McpServerRuntime coreWithChartExport = CreateRuntime(toolsets: new[] { "core" }, enableChartExport: true);
        Assert.Equal(CoreProfileToolCount + 1, coreWithChartExport.Tools.Tools.Count);
        RegisteredTool exportRegistered = Assert.Single(coreWithChartExport.Tools.Tools, t => t.Tool.Name == "sa_export_chart_images");
        Assert.Equal(McpToolsetCatalog.TechnicalProfile, McpToolsetCatalog.ProfileOf(exportRegistered.Tool));
    }

    // ---- Response format (Dual vs TextOnly) ---------------------------------------------------------------------------

    [Fact]
    public async Task ResponseFormatTextOnly_OmitsStructuredContentForSuccessAndError()
    {
        var okTool = new FakeTool("sa_ok", (_, _) => Task.FromResult("""{"value":42}"""));
        var failTool = new FakeTool("sa_fail", (_, _) => throw new ToolException(ToolErrorCodes.InvalidArgument, "Bad input.", "arg"));
        var limits = new McpLimits();
        var log = new LogSink(new StringWriter());
        var executor = new ToolExecutor(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), log, responseFormat: McpResponseFormat.TextOnly);
        var dispatcher = new McpMessageDispatcher(log, new McpToolRegistry(new IMcpTool[] { okTool, failTool }), executor);
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument okResponse = (await McpTestSupport.CallAsync(dispatcher, "sa_ok"))!;
        JsonElement okResult = McpTestSupport.Result(okResponse);
        Assert.False(okResult.GetProperty("isError").GetBoolean());
        Assert.Equal("""{"value":42}""", okResult.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.False(okResult.TryGetProperty("structuredContent", out _));

        using JsonDocument failResponse = (await McpTestSupport.CallAsync(dispatcher, "sa_fail", id: 2))!;
        JsonElement failResult = McpTestSupport.Result(failResponse);
        Assert.True(failResult.GetProperty("isError").GetBoolean());
        Assert.Contains("INVALID_ARGUMENT", failResult.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.False(failResult.TryGetProperty("structuredContent", out _));
    }

    [Fact]
    public async Task ResponseFormatTextOnly_AccountsForSingleJsonCopyInImageSizeCheck()
    {
        // StructuredJson is 35 KB; PNG is 15 KB (Base64 ~20 KB).
        // Under Dual (2 * 35 KB + 20 KB = 90 KB > 64 KB limit) it fails LIMIT_EXCEEDED.
        // Under TextOnly (1 * 35 KB + 20 KB = 55 KB < 64 KB limit) it succeeds.
        string bigJson = "{\"pad\":\"" + new string('a', 35_000) + "\"}";
        byte[] png = new byte[15_000];
        var imageTool = new FakeImageTool("sa_img", (_, _) => Task.FromResult(new ToolImageResult(bigJson, png)));
        var limits = new McpLimits { MaxResponseBytes = 64 * 1024 };

        var dualLog = new LogSink(new StringWriter());
        var dualDispatcher = new McpMessageDispatcher(
            dualLog,
            new McpToolRegistry(new IMcpTool[] { imageTool }),
            new ToolExecutor(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), dualLog, responseFormat: McpResponseFormat.Dual));
        await dualDispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument dualResp = (await McpTestSupport.CallAsync(dualDispatcher, "sa_img"))!;
        Assert.True(McpTestSupport.IsError(dualResp));
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(dualResp));

        var textOnlyLog = new LogSink(new StringWriter());
        var textOnlyDispatcher = new McpMessageDispatcher(
            textOnlyLog,
            new McpToolRegistry(new IMcpTool[] { imageTool }),
            new ToolExecutor(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), textOnlyLog, responseFormat: McpResponseFormat.TextOnly));
        await textOnlyDispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument textResp = (await McpTestSupport.CallAsync(textOnlyDispatcher, "sa_img"))!;
        JsonElement result = McpTestSupport.Result(textResp);
        Assert.False(result.GetProperty("isError").GetBoolean());
        Assert.False(result.TryGetProperty("structuredContent", out _));
        Assert.Equal(2, result.GetProperty("content").GetArrayLength());
        Assert.Equal("image", result.GetProperty("content")[1].GetProperty("type").GetString());
    }

    // ---- Real child process integration -------------------------------------------------------------------------------

    [Fact]
    public async Task ChildProcess_RunsWithToolsetAndTextOnlyResponseFormat()
    {
        using Process process = McpServerHostTests.StartServer("--toolset", "core", "--response-format", "text-only", McpCommandLine.NoProgressiveDiscoveryToken);
        try
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
            Assert.Equal(CoreProfileToolCount, names.Length);
        Assert.Contains("sa_query_knowledge", names);
            Assert.Contains("sa_get_settings", names);
            Assert.DoesNotContain("sa_run_backtest", names);

            using JsonDocument call = await Ask(McpTestSupport.CallMessage(2, "sa_get_settings"));
            JsonElement callResult = McpTestSupport.Result(call);
            Assert.False(callResult.GetProperty("isError").GetBoolean());
            Assert.False(callResult.TryGetProperty("structuredContent", out _));
            Assert.True(Encoding.UTF8.GetByteCount(callResult.GetProperty("content")[0].GetProperty("text").GetString()!) > 0);

            process.StandardInput.Close();
            Assert.True(process.WaitForExit(60_000));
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
    public async Task ChildProcess_DefaultLeanAndPartialFallbackToolsetsStayWithinBudgets()
    {
        int expectedRecommendedCount = StockAnalyzer.Core.Models.Settings.McpToolsetProfiles.RecommendedPresetProfiles
            .Sum(profile => McpToolsetCatalog.Profiles[profile].Count);
        Assert.Equal(25, expectedRecommendedCount);

        using (Process defaultLean = McpServerHostTests.StartServer())
        {
            try
            {
                using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await defaultLean.StandardInput.WriteLineAsync(McpTestSupport.InitializeMessage);
                await defaultLean.StandardOutput.ReadLineAsync(cancellation.Token);
                await defaultLean.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
                string listJson = (await defaultLean.StandardOutput.ReadLineAsync(cancellation.Token))!;
                int leanBytes = Encoding.UTF8.GetByteCount(listJson);
                Assert.True(leanBytes < McpTestSupport.ProgressiveToolsListByteBudget, $"Default lean tools/list {leanBytes} >= {McpTestSupport.ProgressiveToolsListByteBudget}");

                using JsonDocument list = JsonDocument.Parse(listJson);
                string[] names = list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
                Assert.Equal(new[] { InvokeToolProxyTool.ToolName, SearchToolsTool.ToolName }, names);

                defaultLean.StandardInput.Close();
                Assert.True(defaultLean.WaitForExit(60_000));
                Assert.Equal(0, defaultLean.ExitCode);
            }
            finally
            {
                if (!defaultLean.HasExited) defaultLean.Kill(entireProcessTree: true);
            }
        }

        using (Process partialDirect = McpServerHostTests.StartServer(McpCommandLine.NoProgressiveDiscoveryToken))
        {
            try
            {
                using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await partialDirect.StandardInput.WriteLineAsync(McpTestSupport.InitializeMessage);
                await partialDirect.StandardOutput.ReadLineAsync(cancellation.Token);
                await partialDirect.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
                string listJson = (await partialDirect.StandardOutput.ReadLineAsync(cancellation.Token))!;
                int partialBytes = Encoding.UTF8.GetByteCount(listJson);
                Assert.True(partialBytes < McpTestSupport.PartialPresetToolsListByteBudget, $"Partial preset tools/list {partialBytes} >= {McpTestSupport.PartialPresetToolsListByteBudget}");

                using JsonDocument list = JsonDocument.Parse(listJson);
                int count = list.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength();
                Assert.Equal(expectedRecommendedCount, count);

                partialDirect.StandardInput.Close();
                Assert.True(partialDirect.WaitForExit(60_000));
                Assert.Equal(0, partialDirect.ExitCode);
            }
            finally
            {
                if (!partialDirect.HasExited) partialDirect.Kill(entireProcessTree: true);
            }
        }
    }

    private sealed class FakeImageTool : IMcpImageTool
    {
        private readonly Func<JsonElement, CancellationToken, Task<ToolImageResult>> _invoke;

        public FakeImageTool(string name, Func<JsonElement, CancellationToken, Task<ToolImageResult>> invoke)
        {
            Name = name;
            _invoke = invoke;
        }

        public string Name { get; }

        public string Description => "Test image tool.";

        public string InputSchemaJson => ToolSchema.Object().Build();

        public bool IsHeavy => false;

        public Task<ToolImageResult> InvokeImageAsync(JsonElement arguments, CancellationToken cancellationToken)
            => _invoke(arguments, cancellationToken);
    }
}

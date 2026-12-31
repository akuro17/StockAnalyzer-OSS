using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class McpSecurityHardeningMp5Tests : IDisposable
{
    private readonly string _emptyRoot = Path.Combine(Path.GetTempPath(), "sa_mp5_mcp_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_emptyRoot))
            {
                Directory.Delete(_emptyRoot, recursive: true);
            }
        }
        catch { /* best effort */ }
    }

    [Fact]
    public void McpHelpText_Overview_DisclosesNonOsSandboxedExecution()
    {
        using McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(TextWriter.Null),
            enableExecution: true);

        string help = McpHelpText.Overview(runtime.Tools, includeExecutionTools: true);
        Assert.Contains("without OS/network sandboxing", help, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Capabilities_ExecutionEnabled_ExposesNonSandboxIsolationMetadata()
    {
        using McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(TextWriter.Null),
            enableExecution: true);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument resp = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_get_capabilities"))!;
        Assert.False(McpTestSupport.IsError(resp));
        JsonElement isolation = McpTestSupport.Structured(resp).GetProperty("execution").GetProperty("isolation");
        Assert.Equal("os-temp-folder", isolation.GetProperty("kind").GetString());
        Assert.False(isolation.GetProperty("osSandboxed").GetBoolean());
        Assert.False(isolation.GetProperty("networkIsolated").GetBoolean());
        Assert.False(isolation.GetProperty("mutatesDataTree").GetBoolean());
        Assert.Contains("without OS or network sandboxing", isolation.GetProperty("disclosure").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"symbols":["AAA"],"framework":"LightGBM","architecture":"gbdt","windowSize":10,"horizon":1,"hyperparameters":{"opset":17}}""", "hyperparameters.opset", "n-estimators", "Unknown hyperparameter")]
    [InlineData("""{"symbols":["AAA"],"framework":"LightGBM","architecture":"gbdt","windowSize":10,"horizon":1,"hyperparameters":{"epochs":5}}""", "hyperparameters.epochs", "n-estimators", "not supported")]
    [InlineData("""{"symbols":["AAA"],"framework":"PyTorch","architecture":"lstm","windowSize":10,"horizon":1,"hyperparameters":{"heads":4}}""", "hyperparameters.heads", "hidden", "not supported")]
    [InlineData("""{"symbols":["AAA"],"framework":"LightGBM","architecture":"gbdt","windowSize":10,"horizon":1,"hyperparameters":{"n-estimators":0}}""", "hyperparameters.n-estimators", "n-estimators", ">=")]
    [InlineData("""{"symbols":["AAA"],"framework":"PyTorch","architecture":"attn_lstm","windowSize":10,"horizon":1,"hyperparameters":{"hidden":10,"heads":4}}""", "hyperparameters.heads", "heads", "divisible by heads")]
    [InlineData("""{"symbols":["AAA"],"framework":"PyTorch","architecture":"lstm","windowSize":10,"horizon":1,"hyperparameters":{"epochs":"5","--epochs":"6"}}""", "hyperparameters.epochs", "epochs", "Duplicate hyperparameter")]
    public async Task StartTraining_InvalidOrDisallowedHyperparameter_ReturnsInvalidArgumentWithAllowedHint(
        string argumentsJson,
        string expectedParam,
        string expectedAllowedKeyInHint,
        string expectedMessageFragment)
    {
        var gateway = new SpyExecutionGateway();
        using McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(TextWriter.Null),
            enableExecution: true,
            executionGateway: gateway,
            gatewayWrapper: _ => new SingleSymbolGateway("AAA"));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument resp = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_start_training", argumentsJson))!;
        Assert.True(McpTestSupport.IsError(resp));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(resp));
        JsonElement err = McpTestSupport.Structured(resp);
        Assert.Equal(expectedParam, err.GetProperty("param").GetString());
        Assert.Contains(expectedMessageFragment, err.GetProperty("message").GetString(), StringComparison.Ordinal);
        string hint = err.GetProperty("hint").GetString()!;
        Assert.Contains("Allowed hyperparameters", hint, StringComparison.Ordinal);
        Assert.Contains(expectedAllowedKeyInHint, hint, StringComparison.Ordinal);
        Assert.False(gateway.Started);
    }

    [Fact]
    public async Task StartTraining_UnknownArchitectureWithBadHyperparameter_RejectsArchitectureFirst()
    {
        var gateway = new SpyExecutionGateway();
        using McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(TextWriter.Null),
            enableExecution: true,
            executionGateway: gateway,
            gatewayWrapper: _ => new SingleSymbolGateway("AAA"));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument resp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_start_training",
            """{"symbols":["AAA"],"framework":"PyTorch","architecture":"Lstm","windowSize":10,"horizon":1,"hyperparameters":{"heads":4}}"""))!;
        Assert.True(McpTestSupport.IsError(resp));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(resp));
        JsonElement err = McpTestSupport.Structured(resp);
        Assert.Equal("architecture", err.GetProperty("param").GetString());
        Assert.Contains("Allowed architectures for PyTorch", err.GetProperty("hint").GetString(), StringComparison.Ordinal);
        Assert.False(gateway.Started);
    }

    [Theory]
    [InlineData(@"Data/Daily/AAPL.parquet", "<path>")]
    [InlineData(@"Missing file at Data\Weekly\MSFT.parquet here", "Missing file at <path> here")]
    [InlineData(@"Code DATA_UNAVAILABLE for P/E and 7203.T/9984.T", @"Code DATA_UNAVAILABLE for P/E and 7203.T/9984.T")]
    public void ErrorMessageSanitizer_RedactsRelativeDataPathsWithoutBreakingMetricsOrTickers(string input, string expected)
    {
        var sanitizer = new ErrorMessageSanitizer(Array.Empty<string?>());
        Assert.Equal(expected, sanitizer.Sanitize(input));
    }

    public static TheoryData<string, string> DiagnosticExamples => new()
    {
        { "", "" }, { "D", "D" }, { "Data data DATA_UNAVAILABLE MetadataPath", "Data data DATA_UNAVAILABLE MetadataPath" },
        { "WeeklyDataPath, MonthlyDataPath, historical data", "WeeklyDataPath, MonthlyDataPath, historical data" },
        { "P/E 7203.T/9984.T 2024/01/05", "P/E 7203.T/9984.T 2024/01/05" },
        { "Metadata/symbols.meta.parquet | MarketData/Daily | SharedData/04_jpx", "Metadata/symbols.meta.parquet | MarketData/Daily | SharedData/04_jpx" },
        // A CJK letter is not a relative-path boundary.
        { "_Data/X 2Data/X \u682AData/X e\u0301Data/X", "_Data/X 2Data/X \u682AData/X e\u0301Data/X" },
        { "x./Data/X x.\\Data/X a/Data/X >Data/X", "x./Data/X x.\\Data/X a/Data/X >Data/X" },
        { "./Data/Daily", "<path>" }, { @".\dAtA\Daily", "<path>" }, { "key=DATA/", "key=<path>" },
        { "(Data/Weekly/private.parquet", "(<path>" }, { "[Data/X", "[<path>" }, { ":Data/X", ":<path>" },
        { "📈Data/X", "📈<path>" }, { "\u2003Data/X", "\u2003<path>" },
        { "'Data/My Workspace/secret_portfolio.parquet' here", "'<path>' here" },
        { "\"Data/My Folder/file.parquet\" here", "\"<path>\" here" },
        { "Data/My Folder/file.parquet then prose", "<path>" }, { "'./Data/My Folder/file.parquet", "'<path>" },
        { "Data/Daily/Our Team's List.parquet", "<path>" }, { "\"Data/One's List\"'Data/Y'", "\"<path>\"'<path>'" },
        { "<path>Data/X '<path>'", "<path>Data/X '<path>'" },
        { @"C:\private\file", "<path>" }, { @"\\server\share\name", "<path>" }, { "file:///tmp/probe", "<path>" },
        { "'/tmp/probe' here", "'<path>' here" }, { @"'C:\My (Data\X) Folder' here", "'<path>' here" },
        { @"C:\Known Folder\Root\report.txt here", @"<path>\report.txt here" },
        { @"C:/Known Folder/Root/report.txt here", @"<path>/report.txt here" },
        { "'Data/Daily/My File.parquet' and historical data", "'<path>' and historical data" },
        { @"C:\Known\Root\report.txt here", @"<path>\report.txt here" },
        { @"C:/Known/Root/report.txt here", @"<path>/report.txt here" },
        { "/opt/account<path>/private.parquet", "<path>" },
        { @"C:\account<path>\private.parquet", "<path>" },
        { @"\\server\share<path>\private.parquet", "<path>" },
        { "file:///opt/account<path>/private.parquet", "<path>" },
        { "independent MarketFolder/Daily", "independent <path>" }
    };

    [Theory]
    [MemberData(nameof(DiagnosticExamples))]
    public async Task DiagnosticFactoryAndErrorEnvelope_PreserveExactTextAndRedactPaths(string input, string expected)
    {
        var defaults = new MarketDataSettings();
        string?[] unrelated = [null, " ", @"C:\Known\Root", @"C:\Known Folder\Root", @"C:\My (Data\X) Folder", @"C:\My (Data\X)", "MarketFolder/Daily"];
        string?[] market = [Path.GetDirectoryName(defaults.DailyDataPath), defaults.DailyDataPath, defaults.WeeklyDataPath,
            defaults.MonthlyDataPath, defaults.MetadataPath, defaults.TickerListPath, "DATA/", "Data/Daily"];
        foreach (var roots in new[] { unrelated, unrelated.Concat(market).ToArray() })
        {
            var sanitizer = ErrorMessageSanitizer.ForMcpDiagnostics(roots);
            Assert.Equal(expected, sanitizer.Sanitize(input));
            Assert.Equal(expected, sanitizer.Sanitize(expected));
            var tool = new FakeTool("sa_diagnostic_text", (_, _) => throw new ToolException(ToolErrorCodes.InvalidArgument, input, hint: input));
            var sink = new LogSink(TextWriter.Null);
            using var executor = new ToolExecutor(new McpLimits(), sanitizer, sink);
            var dispatcher = new McpMessageDispatcher(sink, new McpToolRegistry([tool]), executor);
            await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
            using var response = (await McpTestSupport.CallAsync(dispatcher, tool.Name, "{}"))!;
            Assert.True(McpTestSupport.IsError(response));
            using var decoded = JsonDocument.Parse(response.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
            Assert.Equal(expected, decoded.RootElement.GetProperty("message").GetString());
            Assert.Equal(expected, decoded.RootElement.GetProperty("hint").GetString());
            Assert.False(decoded.RootElement.TryGetProperty("param", out _));
        }
    }

    [Fact]
    public async Task IndependentlyProtectedCompoundRootWinsButPlaceholdersAndAbsentFieldsArePreserved()
    {
        var sanitizer = ErrorMessageSanitizer.ForMcpDiagnostics(["Data", "MarketData/Daily", "path"]);
        string input = "<path> and MarketData/Daily";
        const string expected = "<path> and <path>";
        Assert.Equal(expected, sanitizer.Sanitize(input));
        Assert.Equal(expected, sanitizer.Sanitize(expected));
        var sink = new LogSink(TextWriter.Null);
        var tool = new FakeTool("sa_compound_root", (_, _) => throw new ToolException(ToolErrorCodes.InvalidArgument, input));
        using var executor = new ToolExecutor(new McpLimits(), sanitizer, sink);
        var dispatcher = new McpMessageDispatcher(sink, new McpToolRegistry([tool]), executor);
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using var response = (await McpTestSupport.CallAsync(dispatcher, tool.Name, "{}"))!;
        var error = McpTestSupport.Structured(response);
        Assert.Equal(expected, error.GetProperty("message").GetString());
        Assert.False(error.TryGetProperty("hint", out _));
        Assert.False(error.TryGetProperty("param", out _));
    }

    [Theory]
    [InlineData("prefix=Data", "prefix=Data/Weekly/private.parquet", "<path>")]
    [InlineData(".", "./Data/Weekly/private.parquet", "<path>")]
    [InlineData("./Data", "./Data", "<path>")]
    [InlineData("Mine' after", "'Data/Mine' after", "'<path>")]
    [InlineData("Mine' then Data", "'Data/Mine' then Data/X", "'<path>")]
    [InlineData("Mine' /opt", "'Data/Mine' /opt/private.parquet", "'<path>")]
    [InlineData("/opt/project's Data/Weekly", "'Data/opt/project's Data/Weekly continuation", "'<path> continuation")]
    [InlineData("C:\\account<path> Folder", "C:\\account<path> Folder\\report.txt", "<path>\\report.txt")]
    public async Task DiagnosticOverlaps_RedactWholeProtectedSpan(string root, string input, string expected)
    {
        var sanitizer = ErrorMessageSanitizer.ForMcpDiagnostics(["Data", root]);
        Assert.Equal(expected, sanitizer.Sanitize(input));
        Assert.Equal(expected, sanitizer.Sanitize(expected));
        var sink = new LogSink(TextWriter.Null);
        var tool = new FakeTool("sa_overlap_diagnostic", (_, _) => throw new ToolException(ToolErrorCodes.InvalidArgument, input, hint: input));
        using var executor = new ToolExecutor(new McpLimits(), sanitizer, sink);
        var dispatcher = new McpMessageDispatcher(sink, new McpToolRegistry([tool]), executor);
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using var response = (await McpTestSupport.CallAsync(dispatcher, tool.Name, "{}"))!;
        var error = McpTestSupport.Structured(response);
        Assert.Equal(expected, error.GetProperty("message").GetString());
        Assert.Equal(expected, error.GetProperty("hint").GetString());
    }

    [Fact]
    public void Tools_RequireNonNullErrorMessageSanitizer()
    {
        var symbols = new SymbolResolver(new EmptyReadOnlyStockAnalyzerGateway());
        Assert.Throws<ArgumentNullException>(() => new CheckPortfolioRlPreflightTool(symbols, sanitizer: null!));
        Assert.Throws<ArgumentNullException>(() => new CheckRlPlaybackPreflightTool(symbols, sanitizer: null!));
        Assert.Throws<ArgumentNullException>(() => new GetModelAttentionTool(new EmptyReadOnlyStockAnalyzerGateway(), symbols, sanitizer: null!));
    }

    [Fact]
    public void McpServerSettings_BuildLaunchArgumentList_MatchesBuildLaunchArguments()
    {
        var settings = new McpServerSettings
        {
            EnableDiscussion = true,
            Toolset = "core,screener",
            UseTextOnlyResponse = true,
            CompactDefaults = true,
            ProgressiveDiscovery = true,
        };

        var tokens = settings.BuildLaunchArgumentList();
        Assert.Equal(
            new[] { "--enable-discussion", "--toolset", "core,screener", "--response-format", "text-only", "--compact-defaults" },
            tokens);
        Assert.Equal(string.Join(" ", tokens), settings.BuildLaunchArguments());

        settings.ProgressiveDiscovery = false;
        var optOutTokens = settings.BuildLaunchArgumentList();
        Assert.Equal(
            new[] { "--enable-discussion", "--toolset", "core,screener", "--response-format", "text-only", "--compact-defaults", "--no-progressive-discovery" },
            optOutTokens);
        Assert.Equal(string.Join(" ", optOutTokens), settings.BuildLaunchArguments());
    }

    private sealed class SpyExecutionGateway : ISandboxedExecutionGateway
    {
        public bool Started { get; private set; }
        public Task<TrainingJobTicket> StartTrainingAsync(EphemeralTrainingRequest request, CancellationToken cancellationToken)
        {
            Started = true;
            return Task.FromResult(new TrainingJobTicket("job", TrainingJobState.Running));
        }
        public TrainingJobStatus GetStatus(string jobId) => throw new JobNotFoundException(jobId);
        public IReadOnlyList<TrainingJobSummary> ListJobs() => Array.Empty<TrainingJobSummary>();
        public TrainingJobState Cancel(string jobId) => throw new JobNotFoundException(jobId);
        public EphemeralArtifact? FindArtifact(string artifactIdOrLatest) => null;
        public ArtifactLease LeaseArtifact(string artifactId) => throw new ArtifactNotFoundException(artifactId);
        public ArtifactLease LeaseRegisteredModel(string modelId) => throw new ArtifactNotFoundException(modelId);
        public Task<TrainingJobTicket> StartRlTrainingAsync(EphemeralRlRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TrainingJobTicket> StartPortfolioRlTrainingAsync(EphemeralPortfolioRlRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class SingleSymbolGateway(string symbol) : EmptyReadOnlyStockAnalyzerGateway
    {
        public override Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { symbol });
    }
}

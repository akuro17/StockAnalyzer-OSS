using System.Diagnostics;
using System.IO;
using System.Text.Json;
using StockAnalyzer.Core.LiveChartIpc;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class LiveChartToolsTests : IDisposable
{
    private readonly string _root;

    public LiveChartToolsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"sa_live_mcp_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class DelegateHandler : ILiveChartCommandHandler
    {
        private readonly Func<LiveChartCommandRequest, CancellationToken, Task<LiveChartCommandResponse>> _fn;

        public DelegateHandler(Func<LiveChartCommandRequest, CancellationToken, Task<LiveChartCommandResponse>> fn)
            => _fn = fn;

        public Task<LiveChartCommandResponse> HandleAsync(LiveChartCommandRequest request, CancellationToken cancellationToken)
            => _fn(request, cancellationToken);
    }

    private static string UniquePipeName()
        => LiveChartIpcPipeKey.BuildPipeName(
            "test-user",
            Path.GetTempPath(),
            $"mcp_{Guid.NewGuid():N}"[..24]);

    private static LiveChartSnapshot MakeSnapshot(Guid instanceId, string symbol = "AAPL")
    {
        var spec = new ChartSpecV1(
            ChartSpecLimits.CurrentSchemaVersion,
            symbol,
            TimeFrame.D1,
            ChartType.Candlestick,
            PriceScaleType.Linear,
            ChartRangeSpec.Causal(120),
            new ChartAppearanceSpec(),
            Array.Empty<ChartSpecIndicatorEntry>(),
            Array.Empty<ChartSpecDrawingRef>());

        var target = new LiveChartTargetInfo(
            instanceId,
            LiveChartTargetKind.MainChart,
            "Main",
            null,
            IsDetached: false,
            IsSyncEnabled: false,
            symbol,
            TimeFrame.D1,
            ChartType.Candlestick,
            HasDrawingToolbar: true,
            IsBlocked: false,
            BlockedReasonCode: null);

        return new LiveChartSnapshot(
            DateTime.UtcNow,
            target,
            spec,
            IsAdoptionInProgress: false,
            IsDrawingsStale: false,
            IsDrawingEditInProgress: false,
            DrawingObjectRevision: 1,
            DrawingBaseRevision: 1,
            AiOverlayObjectCount: 0,
            AiOverlayRevision: 0,
            IsAiOverlaySupported: true,
            AutoSaveEnabled: true,
            Array.Empty<string>());
    }

    [Fact]
    public void CommandLine_ParsesEnableLiveChartControlFlag_AndValidateLaunchArgsEmitsJsonField()
    {
        McpCommandLineResult enabled = McpCommandLine.Parse(new[] { McpCommandLine.EnableLiveChartControlToken });
        Assert.True(enabled.EnableLiveChartControl);

        McpCommandLineResult defaultParsed = McpCommandLine.Parse(Array.Empty<string>());
        Assert.False(defaultParsed.EnableLiveChartControl);

        McpCommandLineResult validateOn = McpCommandLine.Parse(new[]
        {
            McpCommandLine.ValidateLaunchArgsToken,
            McpCommandLine.EnableLiveChartControlToken,
        });
        Assert.IsType<McpCommand.ValidateLaunchArgs>(validateOn.Command);
        Assert.True(((McpCommand.ValidateLaunchArgs)validateOn.Command).Resolved.EnableLiveChartControl);

        string exePath = typeof(McpServerComposition).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet", $"\"{exePath}\" --validate-launch-args --enable-live-chart-control")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using Process proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(10_000);
        Assert.Equal(0, proc.ExitCode);
        using JsonDocument doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.GetProperty("enableLiveChartControl").GetBoolean());
    }

    [Fact]
    public async Task FlagOff_OmitsToolsFromList_AndCallReturnsInvalidParams()
    {
        string pipeName = UniquePipeName();
        using var runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_root),
            new LogSink(TextWriter.Null),
            enableLiveChartControl: false,
            liveChartPipeNameOverride: pipeName,
            progressiveDiscovery: false);

        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string listJson = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        Assert.DoesNotContain(GetLiveChartStateTool.ToolName, listJson, StringComparison.Ordinal);
        Assert.DoesNotContain(ControlLiveChartTool.ToolName, listJson, StringComparison.Ordinal);

        string callJson = (await runtime.Dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"sa_get_live_chart_state","arguments":{}}}""",
            CancellationToken.None))!;
        using JsonDocument doc = JsonDocument.Parse(callJson);
        Assert.Equal(-32602, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task FlagOn_ProgressiveDiscovery_ExposesInvokeAction()
    {
        using var runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_root),
            new LogSink(TextWriter.Null),
            enableLiveChartControl: true,
            liveChartPipeNameOverride: UniquePipeName(),
            progressiveDiscovery: true);

        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string listJson = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        Assert.Contains(InvokeToolProxyTool.ActionToolName, listJson, StringComparison.Ordinal);
        Assert.Contains(InvokeToolProxyTool.ToolName, listJson, StringComparison.Ordinal);
        Assert.Contains(SearchToolsTool.ToolName, listJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FlagOn_AbsentPipe_ReturnsAppNotRunningWithDualHint()
    {
        string pipeName = UniquePipeName();
        using var runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_root),
            new LogSink(TextWriter.Null),
            enableLiveChartControl: true,
            liveChartPipeNameOverride: pipeName,
            progressiveDiscovery: false);

        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string callJson = (await runtime.Dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"sa_get_live_chart_state","arguments":{"operation":"listChartTargets"}}}""",
            CancellationToken.None))!;

        Assert.Contains(LiveChartIpcErrorCodes.AppNotRunning, callJson, StringComparison.Ordinal);
        Assert.Contains("StockAnalyzer.Avalonia", callJson, StringComparison.Ordinal);
        Assert.Contains("McpServer.EnableLiveChartControl", callJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FlagOn_TransientLiveControlDisabled_PassesThroughVerbatim()
    {
        string pipeName = UniquePipeName();
        using var host = LiveChartIpcPipeHost.TryClaim(pipeName);
        Assert.NotNull(host);
        host.Start(new DelegateHandler((req, _) => Task.FromResult(
            LiveChartCommandResponse.Failure(
                req.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.LiveControlDisabled, "Shutting down.")))));

        using var runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_root),
            new LogSink(TextWriter.Null),
            enableLiveChartControl: true,
            liveChartPipeNameOverride: pipeName,
            progressiveDiscovery: false);

        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string callJson = (await runtime.Dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"sa_get_live_chart_state","arguments":{}}}""",
            CancellationToken.None))!;

        Assert.Contains(LiveChartIpcErrorCodes.LiveControlDisabled, callJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ControlTool_PreFlightValidation_RejectsInvalidSpecBeforeConnectingPipe()
    {
        string pipeName = UniquePipeName();
        var tool = new ControlLiveChartTool(pipeName);

        using JsonDocument badGuid = JsonDocument.Parse(
            """{"operation":"setChartContext","targetInstanceId":"00000000-0000-0000-0000-000000000000","symbol":"AAPL"}""");
        var guidEx = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(badGuid.RootElement, CancellationToken.None));
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, guidEx.Code);

        using JsonDocument badSpec = JsonDocument.Parse(
            """{"operation":"applyChartSpec","spec":{"schemaVersion":99,"symbol":"AAPL","timeFrame":"d1","chartType":"candlestick","priceScale":"linear","range":{"kind":"causalWindow","causalWindow":{"barCount":100}},"appearance":{},"indicators":[],"drawings":[]}}""");
        var specEx = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(badSpec.RootElement, CancellationToken.None));
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, specEx.Code);

        using JsonDocument emptyUpsert = JsonDocument.Parse(
            """{"operation":"applyIndicators","mode":"upsert","indicators":[]}""");
        var indEx = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(emptyUpsert.RootElement, CancellationToken.None));
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, indEx.Code);
    }

    [Fact]
    public async Task LiveRoundtrip_GetAndControlTools_Succeed()
    {
        string pipeName = UniquePipeName();
        Guid instanceId = Guid.NewGuid();
        using var host = LiveChartIpcPipeHost.TryClaim(pipeName);
        Assert.NotNull(host);
        host.Start(new DelegateHandler((req, _) =>
        {
            if (req.Operation == LiveChartOperation.ListChartTargets)
            {
                return Task.FromResult(LiveChartCommandResponse.Success(
                    req.RequestId,
                    targets: new[] { MakeSnapshot(instanceId).Target }));
            }

            return Task.FromResult(LiveChartCommandResponse.Success(req.RequestId, snapshot: MakeSnapshot(instanceId, "MSFT")));
        }));

        using var runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_root),
            new LogSink(TextWriter.Null),
            enableLiveChartControl: true,
            liveChartPipeNameOverride: pipeName,
            progressiveDiscovery: false);

        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string listJson = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        using (JsonDocument doc = JsonDocument.Parse(listJson))
        {
            McpTestSupport.AssertDirectCatalogWithinBudget(listJson, doc.RootElement.GetProperty("result").GetProperty("tools"), "enable-live-chart-control");
        }

        string targetsJson = (await runtime.Dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"sa_get_live_chart_state","arguments":{"operation":"listChartTargets"}}}""",
            CancellationToken.None))!;
        Assert.Contains(instanceId.ToString("D"), targetsJson, StringComparison.Ordinal);

        string controlJson = (await runtime.Dispatcher.DispatchAsync(
            """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"sa_control_live_chart","arguments":{"operation":"setChartContext","symbol":"MSFT","timeFrame":"D1"}}}""",
            CancellationToken.None))!;
        Assert.Contains("MSFT", controlJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"isError\":true", controlJson, StringComparison.Ordinal);
    }
}

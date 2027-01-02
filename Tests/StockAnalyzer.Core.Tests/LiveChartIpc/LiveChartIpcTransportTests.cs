using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.LiveChartIpc;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using Xunit;

namespace StockAnalyzer.Core.Tests.LiveChartIpc;

public sealed class LiveChartIpcTransportTests
{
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
            $"t_{Guid.NewGuid():N}"[..24]);

    private static LiveChartSnapshot CreateSampleSnapshot(Guid instanceId)
    {
        var spec = new ChartSpecV1(
            ChartSpecLimits.CurrentSchemaVersion,
            "AAPL",
            TimeFrame.D1,
            ChartType.Candlestick,
            PriceScaleType.Linear,
            ChartRangeSpec.Causal(120),
            new ChartAppearanceSpec(CompactVerticalPaddingPercent: 1.25m),
            Array.Empty<ChartSpecIndicatorEntry>(),
            Array.Empty<ChartSpecDrawingRef>());

        var target = new LiveChartTargetInfo(
            instanceId,
            LiveChartTargetKind.MainChart,
            "Main Chart",
            null,
            IsDetached: false,
            IsSyncEnabled: false,
            "AAPL",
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
            DrawingObjectRevision: 3,
            DrawingBaseRevision: 3,
            AiOverlayObjectCount: 0,
            AiOverlayRevision: 0,
            IsAiOverlaySupported: true,
            AutoSaveEnabled: true,
            Array.Empty<string>());
    }

    [Fact]
    public void PipeKey_NormalizesPathAndRejectsInvalidTestSuffix()
    {
        string pathA = OperatingSystem.IsWindows() ? @"C:\Sample\Data\" : "/tmp/data/";
        string pathB = OperatingSystem.IsWindows() ? @"c:/sample/data" : "/tmp/data";

        Assert.Equal(
            LiveChartIpcPipeKey.BuildPipeName("alice", pathA, "unit_01-a"),
            LiveChartIpcPipeKey.BuildPipeName("alice", pathB, "unit_01-a"));

        Assert.NotEqual(
            LiveChartIpcPipeKey.BuildPipeName("alice", pathA),
            LiveChartIpcPipeKey.BuildPipeName("bob", pathA));

        Assert.Throws<ArgumentException>(() => LiveChartIpcPipeKey.BuildPipeName("alice", pathA, "bad.suffix"));
        Assert.Throws<ArgumentException>(() => LiveChartIpcPipeKey.BuildPipeName("alice", pathA, "has space"));
        Assert.Throws<ArgumentException>(() => LiveChartIpcPipeKey.BuildPipeName("alice", pathA, new string('x', LiveChartIpcLimits.MaxTestSuffixLength + 1)));
    }

    [Fact]
    public async Task Roundtrip_ProbeAndDecimalPreservation_Succeed()
    {
        string pipeName = UniquePipeName();
        Guid instanceId = Guid.NewGuid();
        using var host = LiveChartIpcPipeHost.TryClaim(pipeName);
        Assert.NotNull(host);
        Assert.Equal(LiveChartIpcHostState.Stopped, host.State);

        host.Start(new DelegateHandler((req, _) =>
        {
            Assert.Equal(LiveChartOperation.GetLiveState, req.Operation);
            return Task.FromResult(LiveChartCommandResponse.Success(req.RequestId, CreateSampleSnapshot(instanceId)));
        }));
        Assert.Equal(LiveChartIpcHostState.Listening, host.State);

        Assert.True(await LiveChartIpcPipeClient.ProbeAsync(pipeName, CancellationToken.None));

        var request = new LiveChartCommandRequest(
            LiveChartIpcLimits.WireVersion,
            "req-001",
            "unit-test",
            LiveChartOperation.GetLiveState);

        LiveChartCommandResponse response = await LiveChartIpcPipeClient.SendAsync(pipeName, request, CancellationToken.None);
        Assert.True(response.Ok);
        Assert.Equal("req-001", response.RequestId);
        Assert.NotNull(response.Snapshot);
        Assert.Equal(instanceId, response.Snapshot.Target.InstanceId);
        Assert.Equal(1.25m, response.Snapshot.Spec.Appearance.CompactVerticalPaddingPercent);
    }

    [Fact]
    public async Task TryClaim_SecondInstance_ReturnsNull()
    {
        string pipeName = UniquePipeName();
        using var first = LiveChartIpcPipeHost.TryClaim(pipeName);
        Assert.NotNull(first);

        using var second = LiveChartIpcPipeHost.TryClaim(pipeName);
        Assert.Null(second);

        first.Start(new DelegateHandler((req, _) => Task.FromResult(LiveChartCommandResponse.Success(req.RequestId))));
        Assert.True(await LiveChartIpcPipeClient.ProbeAsync(pipeName, CancellationToken.None));
    }

    [Fact]
    public async Task SendAsync_WhenHostNotRunning_ReturnsAppNotRunningWithHint()
    {
        string pipeName = UniquePipeName();
        var request = new LiveChartCommandRequest(
            LiveChartIpcLimits.WireVersion,
            "req-absent",
            "unit-test",
            LiveChartOperation.ListChartTargets);

        LiveChartCommandResponse response = await LiveChartIpcPipeClient.SendAsync(
            pipeName,
            request,
            CancellationToken.None,
            connectTimeoutMs: 250);

        Assert.False(response.Ok);
        Assert.NotNull(response.Error);
        Assert.Equal(LiveChartIpcErrorCodes.AppNotRunning, response.Error.Code);
        Assert.Contains("StockAnalyzer.Avalonia", response.Error.Hint, StringComparison.Ordinal);
        Assert.Contains("McpServer.EnableLiveChartControl", response.Error.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Client_RejectsOversizedRequest_BeforeSending()
    {
        string pipeName = UniquePipeName();
        string bigPayload = "{\"symbol\":\"" + new string('A', LiveChartIpcLimits.MaxLineBytes + 10) + "\"}";
        var request = new LiveChartCommandRequest(
            LiveChartIpcLimits.WireVersion,
            "req-big",
            "unit-test",
            LiveChartOperation.SetChartContext,
            PayloadJson: bigPayload);

        LiveChartCommandResponse response = await LiveChartIpcPipeClient.SendAsync(pipeName, request, CancellationToken.None);
        Assert.False(response.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.LimitExceeded, response.Error!.Code);
    }

    [Fact]
    public async Task Server_RejectsOversizedFrame_WithLimitExceeded()
    {
        string pipeName = UniquePipeName();
        using var host = LiveChartIpcPipeHost.TryClaim(pipeName);
        Assert.NotNull(host);
        host.Start(new DelegateHandler((req, _) => Task.FromResult(LiveChartCommandResponse.Success(req.RequestId))));

        using var rawClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await rawClient.ConnectAsync(LiveChartIpcLimits.ConnectTimeoutMs);

        byte[] oversized = new byte[LiveChartIpcLimits.MaxLineBytes + 2];
        Array.Fill(oversized, (byte)'a');
        oversized[^1] = LiveChartIpcWire.LineFeed;

        try
        {
            await rawClient.WriteAsync(oversized);
            await rawClient.FlushAsync();
        }
        catch (IOException)
        {
            // Server may already have replied and begun closing on oversize detection.
        }

        byte[]? replyLine = await LiveChartIpcWire.ReadLineAsync(rawClient, LiveChartIpcLimits.MaxLineBytes, CancellationToken.None);
        Assert.NotNull(replyLine);
        LiveChartCommandResponse reply = LiveChartIpcWire.ParseResponse(replyLine);
        Assert.False(reply.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.LimitExceeded, reply.Error!.Code);
    }

    [Fact]
    public void Wire_RejectsBom_Cr_DuplicateKey_UnmappedMember_IntegerEnum_AndVersionMismatch()
    {
        byte[] valid = Encoding.UTF8.GetBytes("{\"wire\":1,\"requestId\":\"r1\",\"caller\":\"c\",\"operation\":\"getLiveState\"}\n");
        Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.ParseRequest(valid)); // trailing LF inside frame

        byte[] bom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"wire\":1,\"requestId\":\"r1\",\"caller\":\"c\",\"operation\":\"getLiveState\"}")];
        Assert.Equal(LiveChartWireProblem.Malformed, Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.ParseRequest(bom)).Problem);

        byte[] cr = Encoding.UTF8.GetBytes("{\"wire\":1,\"requestId\":\"r1\",\"caller\":\"c\",\"operation\":\"getLiveState\"}\r");
        Assert.Equal(LiveChartWireProblem.Malformed, Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.ParseRequest(cr)).Problem);

        byte[] dup = Encoding.UTF8.GetBytes("{\"wire\":1,\"wire\":1,\"requestId\":\"r1\",\"caller\":\"c\",\"operation\":\"getLiveState\"}");
        Assert.Equal(LiveChartWireProblem.DuplicateKey, Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.ParseRequest(dup)).Problem);

        byte[] unmapped = Encoding.UTF8.GetBytes("{\"wire\":1,\"requestId\":\"r1\",\"caller\":\"c\",\"operation\":\"getLiveState\",\"extra\":123}");
        Assert.Equal(LiveChartWireProblem.Malformed, Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.ParseRequest(unmapped)).Problem);

        byte[] intEnum = Encoding.UTF8.GetBytes("{\"wire\":1,\"requestId\":\"r1\",\"caller\":\"c\",\"operation\":0}");
        Assert.Equal(LiveChartWireProblem.Malformed, Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.ParseRequest(intEnum)).Problem);

        byte[] wrongWire = Encoding.UTF8.GetBytes("{\"wire\":2,\"requestId\":\"r1\",\"caller\":\"c\",\"operation\":\"getLiveState\"}");
        Assert.Equal(LiveChartWireProblem.VersionMismatch, Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.ParseRequest(wrongWire)).Problem);

        byte[] rootArray = Encoding.UTF8.GetBytes("[{\"wire\":1}]");
        LiveChartWireException rootArrayEx = Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.ParseRequest(rootArray));
        Assert.Equal(LiveChartWireProblem.Malformed, rootArrayEx.Problem);
        Assert.Contains("JSON object", rootArrayEx.Message, StringComparison.Ordinal);

        Assert.Equal(
            LiveChartWireProblem.DuplicateKey,
            Assert.Throws<LiveChartWireException>(() => LiveChartIpcWire.DeserializePayload<SetChartContextPayload>("{\"symbol\":\"A\",\"symbol\":\"B\"}")).Problem);
    }

    [Fact]
    public async Task Wire_ReadLineAsync_RejectsCrAndTruncated()
    {
        using var crStream = new MemoryStream(Encoding.UTF8.GetBytes("{\"wire\":1}\r\n"));
        Assert.Equal(
            LiveChartWireProblem.Malformed,
            (await Assert.ThrowsAsync<LiveChartWireException>(() => LiveChartIpcWire.ReadLineAsync(crStream, 1024, CancellationToken.None))).Problem);

        using var truncStream = new MemoryStream(Encoding.UTF8.GetBytes("{\"wire\":1}"));
        Assert.Equal(
            LiveChartWireProblem.Truncated,
            (await Assert.ThrowsAsync<LiveChartWireException>(() => LiveChartIpcWire.ReadLineAsync(truncStream, 1024, CancellationToken.None))).Problem);

        using var emptyStream = new MemoryStream(Array.Empty<byte>());
        Assert.Null(await LiveChartIpcWire.ReadLineAsync(emptyStream, 1024, CancellationToken.None));
    }

    [Fact]
    public void RequestValidator_RejectsEmptyGuid_InvalidRequestId_AndControlCharsInCaller()
    {
        var emptyGuidReq = new LiveChartCommandRequest(1, "r1", "caller", LiveChartOperation.GetLiveState, Guid.Empty);
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, LiveChartIpcRequestValidator.ValidateEnvelope(emptyGuidReq)?.Code);

        var badIdReq = new LiveChartCommandRequest(1, "bad id!", "caller", LiveChartOperation.GetLiveState);
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, LiveChartIpcRequestValidator.ValidateEnvelope(badIdReq)?.Code);

        var badCallerReq = new LiveChartCommandRequest(1, "r1", "bad\tcaller", LiveChartOperation.GetLiveState);
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, LiveChartIpcRequestValidator.ValidateEnvelope(badCallerReq)?.Code);
    }

    [Fact]
    public async Task Client_TimesOut_WhenHandlerBlocks()
    {
        string pipeName = UniquePipeName();
        using var host = LiveChartIpcPipeHost.TryClaim(pipeName);
        Assert.NotNull(host);
        host.Start(new DelegateHandler(async (req, ct) =>
        {
            await Task.Delay(5_000, ct);
            return LiveChartCommandResponse.Success(req.RequestId);
        }));

        var request = new LiveChartCommandRequest(1, "req-timeout", "unit-test", LiveChartOperation.GetLiveState);
        LiveChartCommandResponse response = await LiveChartIpcPipeClient.SendAsync(
            pipeName,
            request,
            CancellationToken.None,
            connectTimeoutMs: 1_000,
            requestTimeoutMs: 200);

        Assert.False(response.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.Timeout, response.Error!.Code);
    }

    [Fact]
    public async Task Dispose_ConcurrentAndUiThreadSkip_CompletesWithoutDeadlock()
    {
        string pipeName = UniquePipeName();
        var host = LiveChartIpcPipeHost.TryClaim(pipeName, isUiThread: () => true);
        Assert.NotNull(host);
        host.Start(new DelegateHandler((req, _) => Task.FromResult(LiveChartCommandResponse.Success(req.RequestId))));

        Task[] calls = new Task[4];
        for (int i = 0; i < calls.Length; i++)
        {
            int idx = i;
            calls[i] = LiveChartIpcPipeClient.SendAsync(
                pipeName,
                new LiveChartCommandRequest(1, $"r-{idx}", "race", LiveChartOperation.GetLiveState),
                CancellationToken.None,
                connectTimeoutMs: 500,
                requestTimeoutMs: 500);
        }

        await Task.WhenAll(
            Task.Run(() => host.Dispose()),
            Task.Run(() => host.Dispose()));

        Assert.Equal(LiveChartIpcHostState.Disposed, host.State);
        await Task.WhenAll(calls);
    }
}

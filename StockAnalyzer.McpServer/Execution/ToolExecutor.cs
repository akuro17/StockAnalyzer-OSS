using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Rebalance;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.Execution;

/// <summary>
/// Runs tool calls under a reader/writer turn. A light call (neither heavy nor execution: a read, or a note write) takes one of
/// <see cref="McpLimits.MaxConcurrentReadOnlyCalls"/> shared slots; a heavy or execution call takes the exclusive turn first and then every shared slot,
/// so it runs alone (with one slot the executor is strictly one call at a time). A later call waits up to <see cref="McpLimits.QueueWaitSeconds"/> for its
/// turn, then fails with SERVER_BUSY. Every call has a time limit and can be cancelled by the client. The turn is released when the tool's own
/// task ends, not when the caller stops waiting: a tool that cannot be cancelled (it keeps running after a timeout) keeps the
/// turn, so abandoned work never accumulates. Returns the MCP call result as JSON text, or null when the client cancelled.
/// </summary>
internal sealed class ToolExecutor : IDisposable
{
    private const string TruncatedSuffix = "...";
    private const int MinTruncatedFieldChars = 16;
    private const long BytesPerEstimatedToken = 4L;
    private const string DegradedRestartMessage = "Server is draining due to uncooperative timed-out tasks. This call was not accepted.";
    internal const string DegradedRestartHint = "action=reconnect; outcome=not_started; retry_after_seconds=none. Reconnect after restart and retry reads, but re-read state before retrying writes because earlier calls may have unknown outcomes.";
    private const string AdmissionContentionHint = "action=retry_later; outcome=not_started; retry_after_seconds=none. Retry this rejected call later.";
    private const string TurnStateHealthy = "healthy";
    private const string TurnStateDegradedDraining = "degraded_draining";
    private const long MinWatchdogDelayMs = 10L;
    private const double MillisecondsPerSecond = 1000.0;
    private static readonly JsonElement EmptyArguments = JsonDocument.Parse("{}").RootElement;

    private readonly McpLimits _limits;
    private readonly ErrorMessageSanitizer _sanitizer;
    private readonly LogSink _log;
    private readonly int _readOnlySlots;
    private readonly SemaphoreSlim _arrivalGate = new(1, 1);
    private readonly SemaphoreSlim _readOnlyTurn;
    private readonly SemaphoreSlim _heavyTurn = new(McpLimitsContract.MaxConcurrentToolCalls, McpLimitsContract.MaxConcurrentToolCalls);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inFlight = new(StringComparer.Ordinal);
    private readonly IToolCallObserver? _observer;
    private readonly McpResponseFormat _responseFormat;
    private readonly McpToolRegistry? _registry;
    private readonly bool _progressiveDiscovery;
    private readonly McpCatalogRuntimeStatus _catalogStatus;
    private readonly TimeProvider _timeProvider;
    private readonly Action? _onDegradedDraining;
    private readonly object _abandonLock = new();
    private readonly Dictionary<long, (long AbandonedAtTicks, bool IsExclusive)> _abandoned = new();
    private ITimer? _watchdogTimer;
    private long _nextCallId;
    private long _allSlotsExhaustedSinceTicks;
    private bool _allSlotsExhausted;
    private int _observerFailureLogged;
    private int _abandonedCalls;
    private int _degradedState;
    private bool _disposed;

    internal McpResponseFormat ResponseFormat => _responseFormat;

    internal int AbandonedCallCount => Volatile.Read(ref _abandonedCalls);

    internal bool IsDegradedDraining => Volatile.Read(ref _degradedState) != 0;

    /// <param name="observer">Told once about every call that reaches the executor (see <see cref="IToolCallObserver"/>); null tells nobody and costs nothing.</param>
    /// <param name="responseFormat">Selects whether <c>structuredContent</c> is emitted next to <c>content[0].text</c> (<see cref="McpResponseFormat.Dual"/>) or omitted (<see cref="McpResponseFormat.TextOnly"/>).</param>
    /// <param name="registry">Optional tool registry used to unwrap <see cref="InvokeToolProxyTool"/> calls in progressive discovery mode.</param>
    /// <param name="progressiveDiscovery">When true, hidden non-listed callable tools emit progressive discovery argument hints instead of referencing <c>tools/list</c>.</param>
    /// <param name="onDegradedDraining">Optional callback invoked once when the executor transitions from healthy to <c>DegradedDraining</c>.</param>
    /// <param name="timeProvider">Optional clock/timer abstraction (defaults to <see cref="TimeProvider.System"/>).</param>
    /// <param name="catalogStatus">Optional path-free catalog and opt-in activation snapshot for runtime diagnostics.</param>
    public ToolExecutor(
        McpLimits limits,
        ErrorMessageSanitizer sanitizer,
        LogSink log,
        IToolCallObserver? observer = null,
        McpResponseFormat responseFormat = McpResponseFormat.Dual,
        McpToolRegistry? registry = null,
        bool progressiveDiscovery = false,
        Action? onDegradedDraining = null,
        TimeProvider? timeProvider = null,
        McpCatalogRuntimeStatus? catalogStatus = null)
    {
        _limits = limits;
        _sanitizer = sanitizer;
        _log = log;
        _observer = observer;
        _responseFormat = responseFormat;
        _registry = registry;
        _progressiveDiscovery = progressiveDiscovery;
        _catalogStatus = catalogStatus ?? McpCatalogRuntimeStatus.FromConfiguration(
            toolsets: null,
            progressiveDiscovery: progressiveDiscovery,
            executionEnabled: false,
            discussionEnabled: false,
            notesWriteEnabled: false,
            portfolioWriteEnabled: false,
            chartExportEnabled: false);
        _onDegradedDraining = onDegradedDraining;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _readOnlySlots = Math.Max(1, limits.MaxConcurrentReadOnlyCalls); // the start-up check keeps it inside 1..16; a semaphore cannot have no slot
        _readOnlyTurn = new SemaphoreSlim(_readOnlySlots, _readOnlySlots);
    }

    public void Dispose()
    {
        ITimer? timerToDispose;
        lock (_abandonLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            timerToDispose = _watchdogTimer;
            _watchdogTimer = null;
        }

        timerToDispose?.Dispose();
    }

    /// <summary>Returns a path-free, deterministic JSON snapshot of executor health for <c>stockanalyzer://diagnostics/runtime</c>.</summary>
    internal string GetRuntimeDiagnosticsJson()
    {
        int abandonedCount;
        int abandonedExclusiveCount;
        double? oldestAbandonedAgeSeconds;
        bool degraded;
        lock (_abandonLock)
        {
            long now = _timeProvider.GetTimestamp();
            ComputeAbandonedMetricsLocked(now, out abandonedCount, out abandonedExclusiveCount, out double oldestAge, out _);
            oldestAbandonedAgeSeconds = abandonedCount > 0 ? oldestAge : null;
            degraded = Volatile.Read(ref _degradedState) != 0;
        }

        double effectiveExclusiveGrace = Math.Min(McpLimitsContract.ExclusiveAbandonedGraceSeconds, _limits.MaxAbandonedAgeSeconds);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("abandonedCallCount", abandonedCount);
            writer.WriteNumber("abandonedExclusiveCallCount", abandonedExclusiveCount);
            if (oldestAbandonedAgeSeconds.HasValue)
            {
                writer.WriteNumber("oldestAbandonedAgeSeconds", oldestAbandonedAgeSeconds.Value);
            }
            else
            {
                writer.WriteNull("oldestAbandonedAgeSeconds");
            }

            writer.WriteNumber("maxAbandonedCalls", _limits.MaxAbandonedCalls);
            writer.WriteNumber("maxAbandonedAgeSeconds", _limits.MaxAbandonedAgeSeconds);
            writer.WriteNumber("exclusiveAbandonedGraceSeconds", effectiveExclusiveGrace);
            writer.WriteNumber("inFlightCount", _inFlight.Count);
            writer.WriteString("turnState", degraded ? TurnStateDegradedDraining : TurnStateHealthy);
            writer.WriteBoolean("degraded", degraded);
            writer.WriteStartObject("catalog");
            writer.WriteBoolean("progressiveDiscovery", _catalogStatus.ProgressiveDiscovery);
            writer.WriteStartArray("activeToolsets");
            foreach (string toolset in _catalogStatus.ActiveToolsets)
            {
                writer.WriteStringValue(toolset);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("omittedReadOnlyProfiles");
            foreach (string omitted in _catalogStatus.OmittedReadOnlyProfiles)
            {
                writer.WriteStringValue(omitted);
            }

            writer.WriteEndArray();
            writer.WriteStartObject("activeOptIns");
            writer.WriteBoolean("execution", _catalogStatus.ExecutionEnabled);
            writer.WriteBoolean("discussion", _catalogStatus.DiscussionEnabled);
            writer.WriteBoolean("notesWrite", _catalogStatus.NotesWriteEnabled);
            writer.WriteBoolean("portfolioWrite", _catalogStatus.PortfolioWriteEnabled);
            writer.WriteBoolean("chartExport", _catalogStatus.ChartExportEnabled);
            writer.WriteBoolean("watchlistWrite", _catalogStatus.WatchlistWriteEnabled);
            writer.WriteBoolean("drawingsWrite", _catalogStatus.DrawingsWriteEnabled);
            writer.WriteBoolean("liveChartControl", _catalogStatus.LiveChartControlEnabled);
            writer.WriteEndObject();
            writer.WriteBoolean("reconnectRequiredForDisabledFeatures", true);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>What a call holds of the turn, so that exactly that is given back when the tool's own task ends.</summary>
    private readonly record struct TurnHold(bool IsHeld, bool IsExclusive, int ReadOnlySlots)
    {
        public static TurnHold None { get; } = new(false, false, 0);
    }

    private enum TurnResult
    {
        Acquired,
        Busy,
        Cancelled,
    }

    /// <summary>How a call ended; starts as cancelled because a cancelled call is the one path that returns no result to name it.</summary>
    private sealed class CallOutcome
    {
        public string Value { get; set; } = ToolCallOutcomes.Cancelled;
    }

    /// <summary>Cancels the call with this request id (raw JSON text of the id), whether queued or running. Returns false when none is in flight.</summary>
    public bool Cancel(string requestKey)
    {
        if (!_inFlight.TryGetValue(requestKey, out CancellationTokenSource? source))
        {
            return false;
        }

        try
        {
            source.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public async Task<string?> ExecuteAsync(string requestKey, RegisteredTool registered, JsonElement arguments, CancellationToken shutdown)
    {
        long started = Stopwatch.GetTimestamp();
        var outcome = new CallOutcome();
        var callCancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        CancellationToken callToken = callCancellation.Token;
        bool ctsOwnedByContinuation = false;
        bool registeredForCancel = _inFlight.TryAdd(requestKey, callCancellation);
        RegisteredTool effectiveTool = registered;
        JsonElement effectiveArgs = arguments;
        McpResponseFormat effectiveFormat = _responseFormat;
        int effectiveMaxTokens = _limits.MaxResponseTokens;
        try
        {
            string? outerHint = ShouldUseProgressiveHint(registered.Tool) ? ToolArgumentValidator.ProgressiveUnknownArgumentHint : null;
            try
            {
                ToolArgumentValidator.Validate(registered.Schema, arguments, registered.Tool.MisnamedArgumentHints, outerHint);
            }
            catch (ToolException error)
            {
                return Fail(outcome, error);
            }

            if (registered.Tool is InvokeToolProxyTool or SearchToolsTool)
            {
                try
                {
                    effectiveFormat = McpEnvelopeOptions.ResolveResponseFormat(arguments, _responseFormat);
                    effectiveMaxTokens = McpEnvelopeOptions.ResolveMaxResponseTokens(arguments, _limits.MaxResponseTokens);
                }
                catch (ToolException error)
                {
                    return Fail(outcome, error, effectiveFormat, effectiveMaxTokens);
                }
            }

            if (IsDegradedDraining)
            {
                return RefuseAdmission(outcome, DegradedRestartMessage, DegradedRestartHint, effectiveFormat, effectiveMaxTokens);
            }

            bool isProxiedCall = registered.Tool is InvokeToolProxyTool;
            if (registered.Tool is InvokeToolProxyTool proxy)
            {
                if (!TryResolveProxyTarget(proxy, arguments, out RegisteredTool? target, out JsonElement innerArgs, out ToolException? unwrapError))
                {
                    return Fail(outcome, unwrapError!, effectiveFormat, effectiveMaxTokens);
                }

                // Target identity is committed before inner validation so observer attribution reflects the resolved target tool.
                effectiveTool = target!;
                effectiveArgs = innerArgs;
                try
                {
                    string? innerHint = _progressiveDiscovery ? ToolArgumentValidator.ProgressiveUnknownArgumentHint : null;
                    ToolArgumentValidator.Validate(effectiveTool.Schema, effectiveArgs, effectiveTool.Tool.MisnamedArgumentHints, innerHint);
                }
                catch (ToolException error)
                {
                    return Fail(outcome, PrefixProxyParameter(error, fallbackToArgumentsRoot: true), effectiveFormat, effectiveMaxTokens);
                }
            }

            // A tool that does not use the turn (a bounded wait for other participants) runs beside the other calls and never holds the turn they wait for.
            TurnHold hold = TurnHold.None;
            bool effectiveIsHeavy = effectiveTool.Tool is IDynamicExecutionProfileTool dynamicTool
                ? dynamicTool.ResolveEffectiveIsHeavy(effectiveArgs)
                : effectiveTool.Tool.IsHeavy;
            if (effectiveTool.Tool.UsesExecutionTurn)
            {
                bool exclusive = effectiveIsHeavy || effectiveTool.Tool.IsExecution;
                (TurnResult result, TurnHold acquired) = await AcquireTurnAsync(exclusive, callCancellation.Token).ConfigureAwait(false);
                if (result == TurnResult.Cancelled)
                {
                    return null;
                }

                if (result == TurnResult.Busy)
                {
                    return RefuseAdmission(outcome, "Another tool call is still running.", AdmissionContentionHint, effectiveFormat, effectiveMaxTokens);
                }

                hold = acquired;
                if (IsDegradedDraining)
                {
                    ReleaseTurn(hold);
                    hold = TurnHold.None;
                    return RefuseAdmission(outcome, DegradedRestartMessage, DegradedRestartHint, effectiveFormat, effectiveMaxTokens);
                }
            }

            ctsOwnedByContinuation = true;
            return await RunAsync(effectiveTool, effectiveArgs, callCancellation, hold, outcome, isProxiedCall, effectiveIsHeavy, effectiveFormat, effectiveMaxTokens).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (callToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error)
        {
            _log.Error($"Tool '{effectiveTool.Tool.Name}' failed before execution: {error}");
            return Fail(outcome, new ToolException(ToolErrorCodes.InternalError, ToolErrorCodes.UnexpectedErrorMessage), effectiveFormat, effectiveMaxTokens);
        }
        finally
        {
            if (registeredForCancel)
            {
                _inFlight.TryRemove(requestKey, out _);
            }

            if (!ctsOwnedByContinuation)
            {
                callCancellation.Dispose();
            }

            Notify(requestKey, effectiveTool, effectiveArgs, outcome, started);
        }
    }

    private bool ShouldUseProgressiveHint(IMcpTool tool)
        => _progressiveDiscovery
            && tool is not InvokeToolProxyTool and not SearchToolsTool
            && (_registry is null || !_registry.TryGet(tool.Name, out _));

    private bool TryResolveProxyTarget(
        InvokeToolProxyTool proxy,
        JsonElement arguments,
        out RegisteredTool? target,
        out JsonElement innerArguments,
        out ToolException? error)
    {
        target = null;
        innerArguments = EmptyArguments;

        string targetName = ToolArgs.String(arguments, "toolName") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(targetName))
        {
            error = new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'toolName' must not be empty.", "toolName");
            return false;
        }

        if (string.Equals(targetName, InvokeToolProxyTool.ToolName, StringComparison.Ordinal)
            || string.Equals(targetName, InvokeToolProxyTool.ActionToolName, StringComparison.Ordinal)
            || string.Equals(targetName, SearchToolsTool.ToolName, StringComparison.Ordinal))
        {
            error = new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Tool '{targetName}' cannot be invoked through {proxy.Name}.",
                "toolName");
            return false;
        }

        if (_registry is null || !_registry.TryGetCallable(targetName, out RegisteredTool? resolved))
        {
            string hint = McpToolsetCatalog.FormatInactiveToolHint(targetName)
                ?? "Call sa_search_tools to list available tools.";
            error = new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Tool '{targetName}' is not available in this server configuration.",
                "toolName",
                hint);
            return false;
        }

        if (proxy.IsReadOnly && !resolved.Tool.IsReadOnly)
        {
            error = new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Tool '{targetName}' is not read-only and cannot be invoked through {proxy.Name}.",
                "toolName",
                $"Use {InvokeToolProxyTool.ActionToolName} to invoke state-changing or execution tools.");
            return false;
        }

        if (!proxy.IsReadOnly && resolved.Tool.IsReadOnly)
        {
            error = new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Tool '{targetName}' is read-only and must be invoked through {InvokeToolProxyTool.ToolName}.",
                "toolName",
                $"Use {InvokeToolProxyTool.ToolName} for read-only tools.");
            return false;
        }

        target = resolved;
        innerArguments = arguments.TryGetProperty("arguments", out JsonElement innerObj) ? innerObj : EmptyArguments;
        error = null;
        return true;
    }

    private static ToolException PrefixProxyParameter(ToolException error, bool fallbackToArgumentsRoot)
    {
        string? path = !string.IsNullOrEmpty(error.Parameter)
            ? "arguments." + error.Parameter
            : (fallbackToArgumentsRoot ? "arguments" : null);
        return path == error.Parameter
            ? error
            : new ToolException(error.Code, error.Message, path, error.Hint, portfolioFailure: error.PortfolioFailure)
                { ChartBatchEvidence = error.ChartBatchEvidence, DelistingFailure = error.DelistingFailure };
    }

    /// <summary>
    /// Takes the turn within <see cref="McpLimits.QueueWaitSeconds"/> in total. An exclusive call takes the exclusive turn and then every shared slot (so no light call runs
    /// beside it); a light call takes one shared slot. A call that cannot get all it needs gives back what it already took before it reports Busy or Cancelled.
    /// </summary>
    private async Task<(TurnResult Result, TurnHold Hold)> AcquireTurnAsync(bool exclusive, CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        TimeSpan total = TimeSpan.FromSeconds(_limits.QueueWaitSeconds);
        TimeSpan Remaining()
        {
            TimeSpan left = total - Stopwatch.GetElapsedTime(started);
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }

        int wanted = exclusive ? _readOnlySlots : 1;
        bool gateHeld = false;
        bool exclusiveHeld = false;
        int slotsHeld = 0;
        bool succeeded = false;
        try
        {
            if (!await _arrivalGate.WaitAsync(Remaining(), cancellationToken).ConfigureAwait(false))
            {
                return (TurnResult.Busy, TurnHold.None);
            }

            gateHeld = true;

            if (exclusive)
            {
                if (!await _heavyTurn.WaitAsync(Remaining(), cancellationToken).ConfigureAwait(false))
                {
                    return (TurnResult.Busy, TurnHold.None);
                }

                exclusiveHeld = true;
            }

            while (slotsHeld < wanted)
            {
                if (!await _readOnlyTurn.WaitAsync(Remaining(), cancellationToken).ConfigureAwait(false))
                {
                    return (TurnResult.Busy, TurnHold.None);
                }

                slotsHeld++;
            }

            succeeded = true;
            return (TurnResult.Acquired, new TurnHold(true, exclusive, wanted));
        }
        catch (OperationCanceledException)
        {
            return (TurnResult.Cancelled, TurnHold.None);
        }
        finally
        {
            if (!succeeded)
            {
                if (slotsHeld > 0)
                {
                    _readOnlyTurn.Release(slotsHeld);
                }

                if (exclusiveHeld)
                {
                    _heavyTurn.Release();
                }
            }

            if (gateHeld)
            {
                _arrivalGate.Release();
            }
        }
    }

    /// <summary>Gives back exactly what <see cref="AcquireTurnAsync"/> took; a call that took nothing (a tool without a turn) gives back nothing.</summary>
    private void ReleaseTurn(TurnHold hold)
    {
        if (!hold.IsHeld)
        {
            return;
        }

        _readOnlyTurn.Release(hold.ReadOnlySlots);
        if (hold.IsExclusive)
        {
            _heavyTurn.Release();
        }
    }

    private async Task<string?> RunAsync(
        RegisteredTool registered,
        JsonElement arguments,
        CancellationTokenSource callCancellation,
        TurnHold hold,
        CallOutcome outcome,
        bool isProxiedCall,
        bool effectiveIsHeavy,
        McpResponseFormat effectiveFormat,
        int effectiveMaxTokens)
    {
        int timeoutSeconds = effectiveIsHeavy ? _limits.HeavyToolTimeoutSeconds : _limits.ToolTimeoutSeconds;
        int turnReleased = 0;
        void ReleaseTurnOnce()
        {
            if (Interlocked.Exchange(ref turnReleased, 1) == 0)
            {
                ReleaseTurn(hold);
            }
        }

        long callId = Interlocked.Increment(ref _nextCallId);
        int detachState = 0; // 0 = Active, 1 = DetachedZombie, 2 = WorkCompleted
        bool cleanupTransferred = false;
        CancellationTokenSource? timeout = null;
        CancellationTokenSource? execution = null;
        CancellationToken callToken = callCancellation.Token;
        CancellationToken timeoutToken = default;
        CancellationToken executionToken = default;
        var stagedResponseFinished = registered.Tool is IMcpStagedResultTool
            ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        long executionStarted = 0;
        TimeSpan executionBudget = TimeSpan.FromSeconds(timeoutSeconds);
        Task<ToolOutput> work;
        try
        {
            if (stagedResponseFinished is not null)
            {
                executionStarted = _timeProvider.GetTimestamp();
            }

            timeout = new CancellationTokenSource(executionBudget, _timeProvider);
            execution = CancellationTokenSource.CreateLinkedTokenSource(callToken, timeout.Token);

            // Read once, before the work starts: the continuation below disposes `execution`, `timeout`, and `callCancellation`
            // as soon as `work` finishes, which for a tool that finishes at once can be before the wait below begins,
            // and CancellationTokenSource.Token / IsCancellationRequested throws once the source is disposed.
            timeoutToken = timeout.Token;
            executionToken = execution.Token;

            work = Task.Run(() => InvokeToolAsync(registered.Tool, arguments, executionToken));
            _ = work.ContinueWith(
                async finished =>
                {
                    _ = finished.Exception; // observed: an abandoned call must not raise an unobserved-task event
                    if (stagedResponseFinished is not null)
                    {
                        // Keep the turn, cancellation registration and timer alive until the accepted result is finalized.
                        await stagedResponseFinished.Task.ConfigureAwait(false);
                    }

                    try
                    {
                        execution.Dispose();
                    }
                    finally
                    {
                        try
                        {
                            timeout.Dispose();
                        }
                        finally
                        {
                            try
                            {
                                callCancellation.Dispose();
                            }
                            finally
                            {
                                lock (_abandonLock)
                                {
                                    if (Interlocked.Exchange(ref detachState, 2) == 1)
                                    {
                                        _abandoned.Remove(callId);
                                        Volatile.Write(ref _abandonedCalls, _abandoned.Count);
                                        long nowTicks = _timeProvider.GetTimestamp();
                                        UpdateAllSlotsExhaustedLocked(nowTicks);
                                        UpdateWatchdogTimerLocked(nowTicks);
                                    }
                                }

                                ReleaseTurnOnce();
                            }
                        }
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default).Unwrap();
            cleanupTransferred = true;
        }
        finally
        {
            if (!cleanupTransferred)
            {
                try
                {
                    execution?.Dispose();
                }
                finally
                {
                    try
                    {
                        timeout?.Dispose();
                    }
                    finally
                    {
                        try
                        {
                            callCancellation.Dispose();
                        }
                        finally
                        {
                            ReleaseTurnOnce();
                        }
                    }
                }
            }
        }

        try
        {
            ToolOutput output = await work.WaitAsync(executionToken).ConfigureAwait(false);
            if (output.Complete is null)
            {
                return SuccessResult(registered.Tool, output, outcome, effectiveFormat, effectiveMaxTokens);
            }

            // A timed-out worker can finish preparation, but only this successful waiter may publish.
            var stagedOutcome = new CallOutcome();
            string response = output.Complete(structuredJson =>
            {
                executionToken.ThrowIfCancellationRequested();
                if (_timeProvider.GetElapsedTime(executionStarted) >= executionBudget)
                {
                    return (Fail(stagedOutcome, ExecutionTimeout(registered.Tool, timeoutSeconds),
                        effectiveFormat, effectiveMaxTokens), false);
                }

                string formatted = SuccessResult(registered.Tool, new ToolOutput(structuredJson, null), stagedOutcome,
                    effectiveFormat, effectiveMaxTokens);
                executionToken.ThrowIfCancellationRequested();
                if (_timeProvider.GetElapsedTime(executionStarted) >= executionBudget)
                {
                    return (Fail(stagedOutcome, ExecutionTimeout(registered.Tool, timeoutSeconds),
                        effectiveFormat, effectiveMaxTokens), false);
                }

                return (formatted, stagedOutcome.Value == ToolCallOutcomes.Ok);
            }, executionToken);
            outcome.Value = stagedOutcome.Value;
            return response;
        }
        catch (OperationCanceledException)
        {
            if (!callToken.IsCancellationRequested && !timeoutToken.IsCancellationRequested)
            {
                _log.Error($"Tool '{registered.Tool.Name}' threw OperationCanceledException without cancellation or timeout.");
                return Fail(outcome, new ToolException(ToolErrorCodes.InternalError, ToolErrorCodes.UnexpectedErrorMessage), effectiveFormat, effectiveMaxTokens);
            }

            if (!work.IsCompleted)
            {
                bool newlyAbandoned = false;
                int abandonedCount = 0;
                bool triggeredDegraded = false;
                lock (_abandonLock)
                {
                    if (Interlocked.CompareExchange(ref detachState, 1, 0) == 0)
                    {
                        long abandonedAt = _timeProvider.GetTimestamp();
                        _abandoned[callId] = (abandonedAt, hold.IsExclusive);
                        abandonedCount = _abandoned.Count;
                        Volatile.Write(ref _abandonedCalls, abandonedCount);
                        newlyAbandoned = true;
                        UpdateAllSlotsExhaustedLocked(abandonedAt);
                        triggeredDegraded = EvaluateDegradedTransitionLocked(abandonedAt);
                        UpdateWatchdogTimerLocked(abandonedAt);
                    }
                }

                if (newlyAbandoned)
                {
                    _log.Error($"Tool '{registered.Tool.Name}' did not stop after cancellation/timeout and still holds its execution turn (abandoned calls: {abandonedCount}).");
                }

                if (triggeredDegraded)
                {
                    _onDegradedDraining?.Invoke();
                }
            }

            if (callToken.IsCancellationRequested)
            {
                return null;
            }

            return Fail(outcome, ExecutionTimeout(registered.Tool, timeoutSeconds), effectiveFormat, effectiveMaxTokens);
        }
        catch (ToolException error)
        {
            return Fail(outcome, isProxiedCall ? PrefixProxyParameter(error, fallbackToArgumentsRoot: false) : error, effectiveFormat, effectiveMaxTokens);
        }
        catch (DataUnavailableException error)
        {
            string message = string.IsNullOrWhiteSpace(error.Message)
                ? "Stored data is temporarily unreadable."
                : error.Message;
            return Fail(outcome, new ToolException(
                ToolErrorCodes.DataUnavailable,
                message,
                hint: "Retry in a moment."), effectiveFormat, effectiveMaxTokens);
        }
        catch (StockAnalyzer.Core.Services.OhlcQuarantinedSymbolException error)
        {
            return Fail(outcome, new ToolException(
                ToolErrorCodes.DataUnavailable,
                error.Message,
                hint: "Call sa_get_symbol_coverage to inspect invalidBarCount and firstInvalidBarDate, then re-fetch the symbol's historical data."), effectiveFormat, effectiveMaxTokens);
        }
        catch (StockAnalyzer.Core.Services.QuarantineManifestCorruptException error)
        {
            return Fail(outcome, new ToolException(
                ToolErrorCodes.DataUnavailable,
                error.Message,
                hint: "Inspect or repair Data/Quarantine/ohlc_quarantine.json (fail-closed protection)."), effectiveFormat, effectiveMaxTokens);
        }
        catch (ResourceBudgetExceededException error)
        {
            string message = string.IsNullOrWhiteSpace(error.Message)
                ? "Operation exceeds the active working-memory budget."
                : error.Message;
            return Fail(outcome, new ToolException(
                ToolErrorCodes.LimitExceeded,
                message,
                hint: "Reduce the bar count, indicators, or request scope, or raise the active performance profile budget."), effectiveFormat, effectiveMaxTokens);
        }
        catch (Exception error)
        {
            _log.Error($"Tool '{registered.Tool.Name}' failed: {error}");
            return Fail(outcome, new ToolException(ToolErrorCodes.InternalError, ToolErrorCodes.UnexpectedErrorMessage), effectiveFormat, effectiveMaxTokens);
        }
        finally
        {
            stagedResponseFinished?.TrySetResult();
        }
    }

    private static ToolException ExecutionTimeout(IMcpTool tool, int timeoutSeconds) => new(
        ToolErrorCodes.ExecutionTimeout,
        $"The tool did not finish within {timeoutSeconds} seconds.",
        hint: tool.TimeoutHint ?? "Request less data or a narrower window.");

    private string RefuseAdmission(CallOutcome outcome, string message, string hint, McpResponseFormat format, int maxTokens)
        => ErrorResult(new ToolException(ToolErrorCodes.ServerBusy, message, hint: hint), format, maxTokens, outcome, atomicAdmissionHint: true);

    /// <summary>Records the error code as the outcome of the call and builds the error result.</summary>
    private string Fail(CallOutcome outcome, ToolException error, McpResponseFormat? responseFormatOverride = null, int? maxResponseTokensOverride = null)
    {
        return ErrorResult(error, responseFormatOverride ?? _responseFormat, maxResponseTokensOverride ?? _limits.MaxResponseTokens, outcome);
    }

    private void ComputeAbandonedMetricsLocked(
        long nowTicks,
        out int abandonedCount,
        out int abandonedExclusiveCount,
        out double oldestAgeSeconds,
        out double oldestExclusiveAgeSeconds)
    {
        abandonedCount = _abandoned.Count;
        abandonedExclusiveCount = 0;
        oldestAgeSeconds = 0.0;
        oldestExclusiveAgeSeconds = 0.0;
        foreach ((long abandonedAtTicks, bool isExclusive) in _abandoned.Values)
        {
            double ageSeconds = Math.Max(0.0, _timeProvider.GetElapsedTime(abandonedAtTicks, nowTicks).TotalSeconds);
            if (ageSeconds > oldestAgeSeconds)
            {
                oldestAgeSeconds = ageSeconds;
            }

            if (isExclusive)
            {
                abandonedExclusiveCount++;
                if (ageSeconds > oldestExclusiveAgeSeconds)
                {
                    oldestExclusiveAgeSeconds = ageSeconds;
                }
            }
        }
    }

    private void UpdateAllSlotsExhaustedLocked(long nowTicks)
    {
        ComputeAbandonedMetricsLocked(nowTicks, out int abandonedCount, out int abandonedExclusiveCount, out _, out _);
        bool exhausted = abandonedExclusiveCount >= 1 || abandonedCount >= _readOnlySlots;
        if (exhausted && !_allSlotsExhausted)
        {
            _allSlotsExhausted = true;
            _allSlotsExhaustedSinceTicks = nowTicks;
        }
        else if (!exhausted)
        {
            _allSlotsExhausted = false;
            _allSlotsExhaustedSinceTicks = 0;
        }
    }

    private bool EvaluateDegradedTransitionLocked(long nowTicks)
    {
        if (Volatile.Read(ref _degradedState) != 0 || _abandoned.Count == 0)
        {
            return false;
        }

        ComputeAbandonedMetricsLocked(
            nowTicks,
            out int abandonedCount,
            out int abandonedExclusiveCount,
            out double oldestAgeSeconds,
            out _);

        double effectiveExclusiveGrace = Math.Min(McpLimitsContract.ExclusiveAbandonedGraceSeconds, _limits.MaxAbandonedAgeSeconds);
        double exhaustedAgeSeconds = _allSlotsExhausted
            ? Math.Max(0.0, _timeProvider.GetElapsedTime(_allSlotsExhaustedSinceTicks, nowTicks).TotalSeconds)
            : 0.0;

        bool shouldDegrade = abandonedCount >= _limits.MaxAbandonedCalls
            || oldestAgeSeconds >= _limits.MaxAbandonedAgeSeconds
            || (_allSlotsExhausted && exhaustedAgeSeconds >= effectiveExclusiveGrace);

        if (!shouldDegrade)
        {
            return false;
        }

        Volatile.Write(ref _degradedState, 1);
        _log.Error($"Entering degraded draining state (abandoned: {abandonedCount}, exclusive: {abandonedExclusiveCount}, oldestAgeSeconds: {oldestAgeSeconds:F1}, allSlotsExhausted: {_allSlotsExhausted}); exiting for restart.");
        return true;
    }

    private void UpdateWatchdogTimerLocked(long? nowTicksOverride = null)
    {
        if (_disposed || Volatile.Read(ref _degradedState) != 0 || _abandoned.Count == 0)
        {
            _watchdogTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        long nowTicks = nowTicksOverride ?? _timeProvider.GetTimestamp();
        ComputeAbandonedMetricsLocked(
            nowTicks,
            out _,
            out _,
            out double oldestAgeSeconds,
            out _);

        double remainingSeconds = Math.Max(0.0, _limits.MaxAbandonedAgeSeconds - oldestAgeSeconds);
        if (_allSlotsExhausted)
        {
            double effectiveExclusiveGrace = Math.Min(McpLimitsContract.ExclusiveAbandonedGraceSeconds, _limits.MaxAbandonedAgeSeconds);
            double exhaustedAgeSeconds = Math.Max(0.0, _timeProvider.GetElapsedTime(_allSlotsExhaustedSinceTicks, nowTicks).TotalSeconds);
            double exhaustedRemaining = Math.Max(0.0, effectiveExclusiveGrace - exhaustedAgeSeconds);
            remainingSeconds = Math.Min(remainingSeconds, exhaustedRemaining);
        }

        long delayMs = Math.Clamp((long)Math.Ceiling(remainingSeconds * MillisecondsPerSecond), MinWatchdogDelayMs, int.MaxValue - 1);
        _watchdogTimer ??= _timeProvider.CreateTimer(
            static state => ((ToolExecutor)state!).OnWatchdogTick(),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        _watchdogTimer.Change(TimeSpan.FromMilliseconds(delayMs), Timeout.InfiniteTimeSpan);
    }

    private void OnWatchdogTick()
    {
        bool triggeredDegraded = false;
        lock (_abandonLock)
        {
            if (_disposed)
            {
                return;
            }

            long nowTicks = _timeProvider.GetTimestamp();
            triggeredDegraded = EvaluateDegradedTransitionLocked(nowTicks);
            UpdateWatchdogTimerLocked(nowTicks);
        }

        if (triggeredDegraded)
        {
            _onDegradedDraining?.Invoke();
        }
    }

    /// <summary>Tells the observer about the finished call. Runs in a finally, so it never throws: an observer failure is logged once (the type only, never a message) and ignored.</summary>
    private void Notify(string requestKey, RegisteredTool registered, JsonElement arguments, CallOutcome outcome, long started)
    {
        if (_observer is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<string> keys = Array.Empty<string>();
            int bytes = 0;
            if (arguments.ValueKind == JsonValueKind.Object)
            {
                keys = arguments.EnumerateObject().Select(property => property.Name).ToArray();
                bytes = Encoding.UTF8.GetByteCount(arguments.GetRawText());
            }

            _observer.OnToolCall(new ToolCallRecord(registered.Tool.Name, requestKey, keys, bytes, outcome.Value, Stopwatch.GetElapsedTime(started)));
        }
        catch (Exception error)
        {
            if (Interlocked.Exchange(ref _observerFailureLogged, 1) == 0)
            {
                _log.Error($"A tool call observer failed ({error.GetType().Name}); later failures are not logged.");
            }
        }
    }

    /// <summary>What a tool returned: the structured JSON and, for an <see cref="IMcpImageTool"/>, the PNG bytes of its image block.</summary>
    private sealed record ToolOutput(string StructuredJson, byte[]? Png, CompleteStagedToolResult? Complete = null);

    private static async Task<ToolOutput> InvokeToolAsync(IMcpTool tool, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (tool is IMcpImageTool imageTool)
        {
            ToolImageResult image = await imageTool.InvokeImageAsync(arguments, cancellationToken).ConfigureAwait(false);
            return new ToolOutput(image.StructuredJson, image.Png);
        }

        if (tool is IMcpStagedResultTool stagedTool)
        {
            StagedToolResult staged = await stagedTool.PrepareResultAsync(arguments, cancellationToken).ConfigureAwait(false);
            return new ToolOutput(staged.StructuredJson, null, staged.Complete);
        }

        return new ToolOutput(await tool.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false), null);
    }

    private string SuccessResult(IMcpTool tool, ToolOutput output, CallOutcome outcome, McpResponseFormat responseFormat, int maxResponseTokens)
    {
        string hint = output.Png is null ? "Request fewer items or a narrower window." : "Request a smaller image (width, height) or fewer bars (barCount).";
        if (output.Png is not null && EstimatedImageResultBytes(output.StructuredJson, output.Png.Length, responseFormat) > _limits.MaxResponseBytes)
        {
            // Refused before the large text is built: the Base64 form alone is about 4/3 of the PNG.
            return Fail(outcome, new ToolException(ToolErrorCodes.LimitExceeded, $"The result is larger than {_limits.MaxResponseBytes} bytes.", hint: hint), responseFormat, maxResponseTokens);
        }

        if (output.Png is not null)
        {
            long imageTextTokens = EstimateTokens(EnvelopeJsonCopies(responseFormat) * Encoding.UTF8.GetByteCount(output.StructuredJson));
            long totalImageTokens = imageTextTokens + EstimateImageVisionTokens(output.Png);
            if (totalImageTokens > maxResponseTokens)
            {
                return Fail(outcome, TokenLimitExceeded(totalImageTokens, tool, maxResponseTokens), responseFormat, maxResponseTokens);
            }
        }

        string result = CallResult(output.StructuredJson, isError: false, output.Png, responseFormat);
        int resultBytes = Encoding.UTF8.GetByteCount(result);
        if (tool is ExportChartImagesTool && !FitsResponseLimits(resultBytes, maxResponseTokens))
        {
            string json = output.StructuredJson;
            while (!FitsResponseLimits(resultBytes, maxResponseTokens)
                   && ExportChartImagesTool.TryOmitOutstanding(json, out string compact))
            {
                json = compact;
                result = CallResult(json, isError: false, output.Png, responseFormat);
                resultBytes = Encoding.UTF8.GetByteCount(result);
            }
        }
        if (resultBytes > _limits.MaxResponseBytes)
        {
            return Fail(outcome, new ToolException(ToolErrorCodes.LimitExceeded, $"The result is larger than {_limits.MaxResponseBytes} bytes.", hint: hint), responseFormat, maxResponseTokens);
        }

        if (output.Png is null)
        {
            long estimatedTokens = EstimateTokens(resultBytes);
            if (estimatedTokens > maxResponseTokens)
            {
                return Fail(outcome, TokenLimitExceeded(estimatedTokens, tool, maxResponseTokens), responseFormat, maxResponseTokens);
            }
        }

        outcome.Value = ToolCallOutcomes.Ok;
        return result;
    }

    private static ToolException TokenLimitExceeded(long estimatedTokens, IMcpTool tool, int maxResponseTokens) => new(
        ToolErrorCodes.LimitExceeded,
        $"The result is estimated at {estimatedTokens} tokens, exceeding the limit of {maxResponseTokens} tokens.",
        hint: tool.CompactUsageHint ?? "Request fewer items, fewer fields, or a narrower window.");

    /// <summary>
    /// Estimates vision-model tokens for an image block. Reads PNG IHDR dimensions when the 8-byte PNG signature,
    /// <c>IHDR</c> chunk type, and positive width/height are present; falls back to a byte-size ratio otherwise.
    /// </summary>
    internal static long EstimateImageVisionTokens(ReadOnlySpan<byte> png)
    {
        if (png.Length == 0)
        {
            return 0L;
        }

        if (png.Length >= 24
            && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47
            && png[4] == 0x0D && png[5] == 0x0A && png[6] == 0x1A && png[7] == 0x0A
            && png[12] == 0x49 && png[13] == 0x48 && png[14] == 0x44 && png[15] == 0x52)
        {
            uint width = BinaryPrimitives.ReadUInt32BigEndian(png.Slice(16, 4));
            uint height = BinaryPrimitives.ReadUInt32BigEndian(png.Slice(20, 4));
            if (width > 0 && height > 0)
            {
                ulong pixels = (ulong)width * height;
                return (long)Math.Max(1UL, (pixels + 749UL) / 750UL);
            }
        }

        return Math.Max(1L, ((long)png.Length + 29L) / 30L);
    }

    private static long EnvelopeJsonCopies(McpResponseFormat responseFormat)
        => responseFormat == McpResponseFormat.TextOnly ? 1L : 2L;

    /// <summary>
    /// A lower bound of the result's size in bytes: the JSON once (text-only) or twice (text block and structuredContent) plus the Base64 form of the PNG (4 characters per 3 bytes).
    /// A result over the limit by this measure is over it by the real measure too, so the real text need not be built.
    /// </summary>
    private static long EstimatedImageResultBytes(string structuredJson, int pngLength, McpResponseFormat responseFormat)
        => (EnvelopeJsonCopies(responseFormat) * Encoding.UTF8.GetByteCount(structuredJson)) + ((pngLength + 2L) / 3L * 4L);

    private static long EstimateTokens(long utf8Bytes)
        => (utf8Bytes + (BytesPerEstimatedToken - 1L)) / BytesPerEstimatedToken;

    internal static long GetResponseByteBudget(int maxResponseBytes, int maxResponseTokens)
        => Math.Min(maxResponseBytes, BytesPerEstimatedToken * maxResponseTokens);

    private bool FitsResponseLimits(long utf8Bytes, int maxResponseTokens)
        => utf8Bytes <= _limits.MaxResponseBytes && EstimateTokens(utf8Bytes) <= maxResponseTokens;

    private string ErrorResult(ToolException error, McpResponseFormat responseFormat, int maxResponseTokens, CallOutcome outcome, bool atomicAdmissionHint = false)
    {
        if (error.ChartBatchEvidence is { } chartEvidence)
        {
            string Build(bool truncate, string text) => BuildErrorEnvelope(error.Code, text,
                error.Parameter is null ? null : _sanitizer.Sanitize(error.Parameter),
                error.Hint is null ? null : _sanitizer.Sanitize(error.Hint), responseFormat,
                chartEvidence: chartEvidence, truncateChartEvidence: truncate);
            string safeText = _sanitizer.Sanitize(error.Message);
            long limit = GetResponseByteBudget(_limits.MaxResponseBytes, maxResponseTokens);
            if (ExportChartImagesTool.CanFitRows(chartEvidence, limit, errors: true))
            {
                string full = Build(false, safeText);
                if (FitsResponseLimits(Encoding.UTF8.GetByteCount(full), maxResponseTokens))
                {
                    outcome.Value = error.Code;
                    return full;
                }
            }
            string counts = Build(true, safeText);
            if (FitsResponseLimits(Encoding.UTF8.GetByteCount(counts), maxResponseTokens))
            {
                outcome.Value = error.Code;
                return counts;
            }
            // An extremely small budget cannot promise delivery of replay data; keep the existing bounded error.
        }
        if (error.DelistingFailure is { } delisting)
        {
            string envelope = BuildErrorEnvelope(error.Code, _sanitizer.Sanitize(error.Message), error.Parameter, null,
                responseFormat, delisting: delisting);
            if (FitsResponseLimits(Encoding.UTF8.GetByteCount(envelope), maxResponseTokens))
            {
                outcome.Value = error.Code;
                return envelope;
            }
            error = new ToolException(ToolErrorCodes.LimitExceeded, "Delisting failure details exceed the response budget.");
        }
        if (error.PortfolioFailure is { } failure)
        {
            string candidate = BuildErrorEnvelope(error.Code, _sanitizer.Sanitize(error.Message),
                error.Parameter is null ? null : _sanitizer.Sanitize(error.Parameter),
                error.Hint is null ? null : _sanitizer.Sanitize(error.Hint), responseFormat, failure);
            if (FitsResponseLimits(Encoding.UTF8.GetByteCount(candidate), maxResponseTokens))
            {
                outcome.Value = error.Code;
                return candidate;
            }

            // The opt-in envelope is atomic: use the existing bounded error path without either diagnostic.
            error = new ToolException(ToolErrorCodes.LimitExceeded, "Portfolio failure details exceed the response budget.");
        }

        string code = outcome.Value = error.Code;
        string message = _sanitizer.Sanitize(error.Message);
        string? param = error.Parameter is null ? null : _sanitizer.Sanitize(error.Parameter);
        string? hint = error.Hint is null ? null : _sanitizer.Sanitize(error.Hint);

        if (FitsEnvelope(code, message, param, hint, responseFormat, maxResponseTokens, out string fastEnvelope))
        {
            return fastEnvelope;
        }

        if (hint is not null)
        {
            if (!atomicAdmissionHint && hint.Length >= MinTruncatedFieldChars
                && TryFitByShrinkingField(hint, MinTruncatedFieldChars, maxResponseTokens, h => BuildErrorEnvelope(code, message, param, h, responseFormat), out string fitted))
            {
                return fitted;
            }

            hint = null;
            if (FitsEnvelope(code, message, param, null, responseFormat, maxResponseTokens, out string withoutHint))
            {
                return withoutHint;
            }
        }

        if (param is not null)
        {
            if (param.Length >= MinTruncatedFieldChars
                && TryFitByShrinkingField(param, MinTruncatedFieldChars, maxResponseTokens, p => BuildErrorEnvelope(code, message, p, null, responseFormat), out string fitted))
            {
                return fitted;
            }

            param = null;
            if (FitsEnvelope(code, message, null, null, responseFormat, maxResponseTokens, out string withoutParam))
            {
                return withoutParam;
            }
        }

        if (TryFitByShrinkingField(message, 0, maxResponseTokens, m => BuildErrorEnvelope(code, m, null, null, responseFormat), out string finalEnvelope))
        {
            return finalEnvelope;
        }

        return BuildErrorEnvelope(code, string.Empty, null, null, responseFormat);
    }

    private bool FitsEnvelope(string code, string message, string? param, string? hint, McpResponseFormat responseFormat, int maxResponseTokens, out string envelope)
    {
        envelope = BuildErrorEnvelope(code, message, param, hint, responseFormat);
        return FitsResponseLimits(Encoding.UTF8.GetByteCount(envelope), maxResponseTokens);
    }

    private bool TryFitByShrinkingField(
        string text,
        int minChars,
        int maxResponseTokens,
        Func<string, string> buildEnvelope,
        out string fittedEnvelope)
    {
        int effectiveMin = minChars;
        if (minChars > 0)
        {
            // Stepping back to avoid splitting a UTF-16 surrogate pair can shorten the output by 1 char;
            // advance until the truncated candidate still honors the minimum kept length.
            while (effectiveMin <= text.Length && TruncateSurrogateSafe(text, effectiveMin).Length < minChars)
            {
                effectiveMin++;
            }

            if (effectiveMin > text.Length)
            {
                fittedEnvelope = string.Empty;
                return false;
            }
        }

        string minCandidate = TruncateSurrogateSafe(text, effectiveMin);
        fittedEnvelope = buildEnvelope(minCandidate);
        if (!FitsResponseLimits(Encoding.UTF8.GetByteCount(fittedEnvelope), maxResponseTokens))
        {
            return false;
        }

        int lo = effectiveMin;
        int hi = text.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo + 1) / 2);
            string textCandidate = TruncateSurrogateSafe(text, mid);
            string envelopeCandidate = buildEnvelope(textCandidate);
            if (FitsResponseLimits(Encoding.UTF8.GetByteCount(envelopeCandidate), maxResponseTokens))
            {
                lo = mid;
                fittedEnvelope = envelopeCandidate;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return true;
    }

    private static string TruncateSurrogateSafe(string text, int maxChars)
    {
        if (maxChars <= 0)
        {
            return string.Empty;
        }

        if (text.Length <= maxChars)
        {
            return text;
        }

        if (maxChars <= TruncatedSuffix.Length)
        {
            int rawLen = maxChars;
            if (rawLen > 0 && char.IsHighSurrogate(text[rawLen - 1]))
            {
                rawLen--;
            }

            return text[..rawLen];
        }

        int keep = maxChars - TruncatedSuffix.Length;
        if (keep > 0 && char.IsHighSurrogate(text[keep - 1]))
        {
            keep--;
        }

        return text[..keep] + TruncatedSuffix;
    }

    private string BuildErrorEnvelope(string code, string message, string? param, string? hint, McpResponseFormat responseFormat,
        PortfolioFailureDetail? failure = null, ChartExportBatchResult? chartEvidence = null, bool truncateChartEvidence = false,
        RebalanceDelistingDataException? delisting = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("code", code);
            writer.WriteString("message", message);
            if (param is not null)
            {
                writer.WriteString("param", param);
            }

            if (hint is not null)
            {
                writer.WriteString("hint", hint);
            }

            if (delisting is not null)
            {
                writer.WriteString("reason", delisting.Reason);
                // The typed symbol is a validated, canonical holding key, not diagnostic text.
                writer.WriteString("symbol", delisting.Symbol);
                writer.WriteString("evaluationDate", ToolJson.FormatDate(delisting.EvaluationDate));
                writer.WriteString("lastStoredDate", delisting.LastStoredDate is { } last ? ToolJson.FormatDate(last) : null);
            }
            if (chartEvidence is not null) ExportChartImagesTool.WriteErrorEvidence(writer, chartEvidence, truncateChartEvidence);

            if (failure is { } detail)
            {
                var (reason, policy) = detail switch
                {
                    PortfolioFailureDetail.LedgerInvalid => ("ledgerInvalid", "correctInput"),
                    PortfolioFailureDetail.NotReady => ("notReady", "initializeOrRepair"),
                    PortfolioFailureDetail.Busy => ("busy", "retryLater"),
                    PortfolioFailureDetail.Unavailable => ("unavailable", "inspectBeforeRetry"),
                    _ => throw new ArgumentOutOfRangeException(nameof(failure)),
                };
                writer.WriteString("reason", reason);
                writer.WriteString("retryPolicy", policy);
            }

            writer.WriteEndObject();
        }

        return CallResult(Encoding.UTF8.GetString(stream.ToArray()), isError: true, png: null, responseFormat: responseFormat);
    }

    /// <summary>
    /// The MCP call result: the structured JSON as a text block and, in <see cref="McpResponseFormat.Dual"/> mode, as <c>structuredContent</c>.
    /// A tool with an image adds one image block AFTER the text block, so <c>content[0]</c> stays the JSON text for every tool.
    /// </summary>
    private string CallResult(string structuredJson, bool isError, byte[]? png = null, McpResponseFormat? responseFormat = null)
    {
        McpResponseFormat effectiveFormat = responseFormat ?? _responseFormat;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("content");
            writer.WriteStartObject();
            writer.WriteString("type", "text");
            writer.WriteString("text", structuredJson);
            writer.WriteEndObject();
            if (png is not null)
            {
                writer.WriteStartObject();
                writer.WriteString("type", "image");
                writer.WriteBase64String("data", png);
                writer.WriteString("mimeType", IMcpImageTool.PngMimeType);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            if (effectiveFormat != McpResponseFormat.TextOnly)
            {
                writer.WritePropertyName("structuredContent");
                writer.WriteRawValue(structuredJson);
            }
            writer.WriteBoolean("isError", isError);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services
{
    public class PythonIpcSafetyTests
    {
        private sealed class Settings(int timeout = 3000) : PythonIpcTestSettingsBase
        {
            public override int PythonHealthCheckIntervalMs => 600000;
            public override int PythonRequestTimeoutMs => timeout;
        }

        // Entirely in memory: the stream is the peer, not an alternate implementation of the manager.
        internal sealed class ProtocolStream(string fault = "", int rows = 0, string? ack = null, bool onReady = false) : MemoryStream
        {
            internal readonly System.Collections.Generic.List<string> Events = new();
            internal readonly TaskCompletionSource AtCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal int CommandBytes;
            internal bool Closed;
            internal bool Dead;
            private string _reply = "";
            private string _stage = "";
            private bool _uploaded;
            public override bool CanRead => !Dead && base.CanRead;
            protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                var span = bytes.Span;
                if (span.Length == 1 && span[0] == (byte)'\n') return ValueTask.CompletedTask;
                if (span[0] == (byte)'{')
                {
                    CommandBytes = span.Length;
                    using var json = System.Text.Json.JsonDocument.Parse(bytes);
                    string? method = json.RootElement.GetProperty("method").GetString();
                    if (method == "calculate_fft_trend_filter")
                    {
                        Events.Add("Calculate");
                        _stage = "Calculated";
                        _reply = _uploaded ? "{\"status\":\"ok\"}" : "{\"status\":\"error\",\"error\":\"No data available.\"}";
                        return ValueTask.CompletedTask;
                    }
                    _stage = method == "ping" ? "Pong" : "Ready";
                    Events.Add(method == "ping" ? "Ping" : "Prepare");
                    if (fault == "Prepare") throw new IOException("Test: prepare write interrupted.");
                    _reply = method == "ping" ? "{\"result\":\"pong\"}" : onReady && ack != null ? ack : "{\"status\":\"ready\"}";
                }
                else
                {
                    Events.Add("Binary");
                    if (fault == "Binary") throw new IOException("Test: binary write interrupted.");
                    _stage = "Complete";
                    _reply = !onReady && ack != null ? ack : System.Text.Json.JsonSerializer.Serialize(new { status = "transfer_complete", rows });
                }
                return ValueTask.CompletedTask;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                Events.Add(_stage);
                if (fault == _stage) throw new IOException("Test: read interrupted.");
                if (fault == "EOF" + _stage) return 0;
                if (fault == "Hold" && _stage == "Complete")
                {
                    AtCompletion.TrySetResult();
                    await Release.Task.WaitAsync(ct);
                }
                byte[] frame = Encoding.UTF8.GetBytes(_reply + "\n");
                frame.AsMemory().CopyTo(buffer);
                if (_stage == "Complete") _uploaded = true;
                return frame.Length;
            }
        }

        [Theory]
        [InlineData("Prepare", "Prepare")]
        [InlineData("Ready", "Prepare,Ready")]
        [InlineData("EOFReady", "Prepare,Ready")]
        [InlineData("Binary", "Prepare,Ready,Binary")]
        [InlineData("Complete", "Prepare,Ready,Binary,Complete")]
        [InlineData("EOFComplete", "Prepare,Ready,Binary,Complete")]
        public async Task Disconnect_InvalidatesWithoutStageReplay(string where, string expected)
        {
            var first = new ProtocolStream(where);
            var next = new ProtocolStream();
            int opens = 0;
            await using var manager = new PythonProcessManager(() => ++opens == 1 ? first : next, new Settings());
            await Assert.ThrowsAsync<IOException>(() => manager.TransferCandlesAsync(new()));
            Assert.True(first.Closed);
            Assert.Equal(expected, string.Join(",", first.Events));
            Assert.Equal(0, manager.InFlightCommands);
            Assert.Equal(1, opens);
            Assert.Contains("pong", await manager.SendCommandAsync("ping"));
            Assert.Equal(2, opens);
            Assert.Equal(new[] { "Ping", "Pong" }, next.Events);
        }

        [Theory]
        [InlineData(true, "not JSON")]
        [InlineData(true, "{\"status\":\"error\"}")]
        [InlineData(true, "{\"status\":17}")]
        [InlineData(false, "null")]
        [InlineData(false, "{\"status\":\"ready\"}")]
        [InlineData(false, "{\"status\":\"transfer_complete\",\"rows\":1}")]
        [InlineData(false, "{\"status\":\"transfer_complete\",\"rows\":-1}")]
        public async Task AcknowledgementMustMatchStageAndRowCount(bool onReady, string ack)
        {
            var peer = new ProtocolStream(ack: ack, onReady: onReady);
            await using var manager = new PythonProcessManager(() => peer, new Settings());
            await Assert.ThrowsAsync<IOException>(() => manager.TransferCandlesAsync(new()));
            Assert.Equal(!onReady, peer.Events.Contains("Binary"));
            Assert.True(peer.Closed);
            Assert.Equal(0, manager.InFlightCommands);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(100000)]
        public async Task Transfer_UsesSerializedArrowAndAcceptsRowBoundary(int rows)
        {
            var list = new System.Collections.Generic.List<StockAnalyzer.Core.Models.CandleData>(rows);
            for (int i = 0; i < rows; i++)
                list.Add(new(new DateTime(2025, 1, 1).AddMinutes(i), 1m, 2m, 1m, 2m, 1));
            var wire = new ProtocolStream(rows: rows);
            await using var manager = new PythonProcessManager(() => wire, new Settings());
            using var json = System.Text.Json.JsonDocument.Parse(await manager.TransferCandlesAsync(list));
            Assert.Equal(rows, json.RootElement.GetProperty("rows").GetInt32());
            Assert.Equal("Prepare,Ready,Binary,Complete", string.Join(",", wire.Events));
        }

        [Theory]
        [InlineData("Cancel")]
        [InlineData("Timeout")]
        [InlineData("Dispose")]
        public async Task InterruptedActiveExchange_DrainsOwnerAndDoesNotConsumeStaleReply(string cause)
        {
            var first = new ProtocolStream("Hold");
            var second = new ProtocolStream();
            int opens = 0;
            using var cancel = new CancellationTokenSource();
            await using var manager = new PythonProcessManager(() => ++opens == 1 ? first : second, new Settings(cause == "Timeout" ? 100 : 5000));
            var transfer = manager.TransferCandlesAsync(new(), cancel.Token);
            await first.AtCompletion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, manager.InFlightCommands);
            var ping = manager.SendCommandAsync("ping");
            Assert.False(ping.IsCompleted);
            if (cause == "Dispose")
            {
                await Task.WhenAll(manager.DisposeAsync().AsTask(), manager.DisposeAsync().AsTask()).WaitAsync(TimeSpan.FromSeconds(5));
                await Assert.ThrowsAsync<ObjectDisposedException>(() => transfer);
                await Assert.ThrowsAsync<ObjectDisposedException>(() => ping);
                await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.StartAsync());
                Assert.Equal(1, opens);
            }
            else
            {
                if (cause == "Cancel")
                {
                    cancel.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transfer);
                }
                else await Assert.ThrowsAsync<TimeoutException>(() => transfer);
                Assert.Contains("pong", await ping);
                Assert.Equal(2, opens);
            }
            Assert.True(first.Closed);
            Assert.Equal(0, manager.InFlightCommands);
            Assert.Equal("Prepare,Ready,Binary,Complete", string.Join(",", first.Events));
        }

        [Fact]
        public async Task QueuedCancellation_DoesNotInvalidateActiveTransfer()
        {
            var first = new ProtocolStream("Hold");
            await using var manager = new PythonProcessManager(() => first, new Settings());
            var transfer = manager.TransferCandlesAsync(new());
            await first.AtCompletion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var cancel = new CancellationTokenSource();
            var queued = manager.SendCommandAsync("ping", cancellationToken: cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
            Assert.False(first.Closed);
            first.Release.SetResult();
            Assert.Contains("transfer_complete", await transfer);
            Assert.Contains("pong", await manager.SendCommandAsync("ping"));
            Assert.Equal("Prepare,Ready,Binary,Complete,Ping,Pong", string.Join(",", first.Events));
        }
        [Fact]
        public async Task HealthAndProfileChange_DeferReplacementWhileExchangeOwned()
        {
            var caps = new StockAnalyzer.Core.Models.Settings.HardwareCapabilitySnapshot(16, 16L << 30, true);
            var profiles = new PerformanceProfileService(configFilePath: Path.Combine(Path.GetTempPath(),
                Guid.NewGuid().ToString("N"), "profiles.json"), snapshot: caps, startupGpuOverrideBytes: null,
                legacyRenderingOptions: null, legacyInfrastructureOptions: null);
            var first = new ProtocolStream("Hold");
            var second = new ProtocolStream();
            int opens = 0;
            await using var manager = new PythonProcessManager(() => ++opens == 1 ? first : second, new Settings(), profiles);
            var transfer = manager.TransferCandlesAsync(new());
            await first.AtCompletion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await profiles.CreateCustomProfileAsync("Two", StockAnalyzer.Core.Models.Settings.PerformanceProfile.BuiltInEcoId,
                profiles.ActiveProfile.Parameters with { AutoScaleParallelism = false, MaxParallelism = 2 }, setActive: true);
            Assert.True(manager.IsRecyclePending);
            first.Dead = true;
            await manager.CheckHealthAsync(CancellationToken.None);
            Assert.Equal(1, opens);
            Assert.False(first.Closed);
            var ping = manager.SendCommandAsync("ping");
            Assert.False(ping.IsCompleted);
            first.Release.SetResult();
            Assert.Contains("transfer_complete", await transfer);
            Assert.Contains("pong", await ping);
            Assert.Equal(2, opens);
            Assert.True(first.Closed);
            Assert.False(manager.IsRecyclePending);
            Assert.Equal(0, manager.InFlightCommands);
        }

        [Theory]
        [InlineData("Dead")]
        [InlineData("HealthReplaced")]
        [InlineData("Profile")]
        [InlineData("ExplicitStart")]
        public async Task ConnectionLossBetweenExchanges_NeverSendsCalculationToAnotherPeer(string cause)
        {
            var caps = new StockAnalyzer.Core.Models.Settings.HardwareCapabilitySnapshot(16, 16L << 30, true);
            var profiles = new PerformanceProfileService(configFilePath: Path.Combine(Path.GetTempPath(),
                Guid.NewGuid().ToString("N"), "profiles.json"), snapshot: caps, startupGpuOverrideBytes: null,
                legacyRenderingOptions: null, legacyInfrastructureOptions: null);
            var oldPeer = new ProtocolStream(rows: 1);
            var newPeer = new ProtocolStream(rows: 1);
            int opens = 0;
            await using var manager = new PythonProcessManager(() => ++opens == 1 ? oldPeer : newPeer, new Settings(), profiles);
            var rows = new System.Collections.Generic.List<StockAnalyzer.Core.Models.CandleData>
            {
                new(new DateTime(2025, 1, 1), 1m, 2m, 1m, 2m, 1)
            };

            // This exercises the same attempt wrapper used by PythonService's existing whole-transaction Polly callback.
            await Assert.ThrowsAsync<IOException>(() => manager.RunTransactionAttemptAsync(async () =>
            {
                Assert.Contains("transfer_complete", await manager.TransferCandlesAsync(rows));
                if (cause == "Profile")
                    await profiles.CreateCustomProfileAsync("Two", StockAnalyzer.Core.Models.Settings.PerformanceProfile.BuiltInEcoId,
                        profiles.ActiveProfile.Parameters with { AutoScaleParallelism = false, MaxParallelism = 2 }, setActive: true);
                else
                    oldPeer.Dead = true;
                if (cause == "HealthReplaced")
                {
                    await manager.CheckHealthAsync(CancellationToken.None);
                    Assert.Equal(2, opens);
                }
                if (cause == "ExplicitStart") await manager.StartAsync();
                return await manager.SendCommandAsync("calculate_fft_trend_filter");
            }));
            Assert.Equal(new[] { "Prepare", "Ready", "Binary", "Complete" }, oldPeer.Events);
            Assert.Empty(newPeer.Events);

            string reply = await manager.RunTransactionAttemptAsync(async () =>
            {
                // Reconnecting before the first exchange of the next attempt is allowed.
                await manager.StartAsync();
                await manager.TransferCandlesAsync(rows);
                return await manager.SendCommandAsync("calculate_fft_trend_filter");
            });
            using var json = System.Text.Json.JsonDocument.Parse(reply);
            Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(new[] { "Prepare", "Ready", "Binary", "Complete", "Calculate", "Calculated" }, newPeer.Events);
            Assert.Equal(2, opens);
            Assert.True(oldPeer.Closed);
            Assert.Equal(0, manager.InFlightCommands);
        }

        [Fact]
        public async Task ReplacementBeforeFirstExchange_IsAllowedAndDoesNotConsumeAttempt()
        {
            var oldPeer = new ProtocolStream();
            var newPeer = new ProtocolStream();
            int opens = 0;
            await using var manager = new PythonProcessManager(() => ++opens == 1 ? oldPeer : newPeer, new Settings());
            string reply = await manager.RunTransactionAttemptAsync(async () =>
            {
                await manager.StartAsync();
                oldPeer.Dead = true;
                await manager.CheckHealthAsync(CancellationToken.None);
                return await manager.SendCommandAsync("ping");
            });
            Assert.Contains("pong", reply);
            Assert.Empty(oldPeer.Events);
            Assert.Equal(new[] { "Ping", "Pong" }, newPeer.Events);
            Assert.Equal(2, opens);
        }

        [Fact]
        public async Task TerminalDisposal_IsNotRetriedByTransaction()
        {
            await using var service = new PythonService(new Settings());
            int calls = 0;
            await Assert.ThrowsAsync<ObjectDisposedException>(() => service.ExecuteTransactionAsync<string>(() =>
            {
                calls++;
                throw new ObjectDisposedException("terminal");
            }));
            Assert.Equal(1, calls);
        }
    }

    public class BoundedLineReaderTests
    {
        /// <summary>A character that takes 3 bytes in UTF-8 (HIRAGANA LETTER A).</summary>
        private const char MultibyteChar = 'あ';

        private static BoundedLineReader CreateReader(string content, int maxLineBytes)
            => new(new MemoryStream(Encoding.UTF8.GetBytes(content)), maxLineBytes);

        [Fact]
        public async Task ReadLineAsync_SplitsOnLfAndKeepsSurplusForNextCall()
        {
            var reader = CreateReader("first\r\nsecond\nthird", 100);

            Assert.Equal("first", await reader.ReadLineAsync(CancellationToken.None));
            Assert.Equal("second", await reader.ReadLineAsync(CancellationToken.None));
            Assert.Equal("third", await reader.ReadLineAsync(CancellationToken.None));
            Assert.Null(await reader.ReadLineAsync(CancellationToken.None));
        }

        [Fact]
        public async Task ReadLineAsync_LineLongerThanChunk_IsAssembled()
        {
            string longLine = new string('x', 20000);
            var reader = CreateReader(longLine + "\nnext\n", 20000);

            Assert.Equal(longLine, await reader.ReadLineAsync(CancellationToken.None));
            Assert.Equal("next", await reader.ReadLineAsync(CancellationToken.None));
        }

        [Fact]
        public async Task ReadLineAsync_LineOverLimit_ThrowsResponseTooLarge()
        {
            var reader = CreateReader(new string('x', 101) + "\n", 100);

            await Assert.ThrowsAsync<PythonResponseTooLargeException>(async () => await reader.ReadLineAsync(CancellationToken.None));
        }

        [Fact]
        public async Task ReadLineAsync_LimitCountsBytesNotCharacters()
        {
            // 40 x 3-byte characters (U+3042) = 120 bytes.
            var reader = CreateReader(new string(MultibyteChar, 40) + "\n", 100);

            await Assert.ThrowsAsync<PythonResponseTooLargeException>(async () => await reader.ReadLineAsync(CancellationToken.None));
        }

        [Fact]
        public async Task ReadLineAsync_MultibyteLineWithinLimit_IsDecoded()
        {
            var reader = CreateReader(new string(MultibyteChar, 10) + "\n", 100);

            Assert.Equal(new string(MultibyteChar, 10), await reader.ReadLineAsync(CancellationToken.None));
        }
    }

    public class PythonProcessManagerRequestTimeoutTests
    {
        private sealed class TimeoutSettings : PythonIpcTestSettingsBase
        {
            public override int PythonRequestTimeoutMs => 200;
        }

        [Fact]
        public async Task WithRequestTimeoutAsync_HungOperation_ThrowsTimeoutException()
        {
            await using var manager = new PythonProcessManager(new TimeoutSettings());

            await Assert.ThrowsAsync<TimeoutException>(async () =>
                await manager.WithRequestTimeoutAsync<int>(CancellationToken.None, async token =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return 0;
                }));
        }

        [Fact]
        public async Task WithRequestTimeoutAsync_CallerCancellation_StaysCancellation()
        {
            await using var manager = new PythonProcessManager(new TimeoutSettings());
            using var cts = new CancellationTokenSource();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await manager.WithRequestTimeoutAsync<int>(cts.Token, async token =>
                {
                    // The caller cancels from inside the running operation, not through a timer: a caller timer racing the 200 ms request
                    // timer can fire after it under load (the failure was a TimeoutException after 489 ms), which is a different outcome.
                    cts.Cancel();
                    await Task.Delay(Timeout.Infinite, token);
                    return 0;
                }));
        }

        [Fact]
        public async Task WithRequestTimeoutAsync_CompletedOperation_ReturnsResult()
        {
            await using var manager = new PythonProcessManager(new TimeoutSettings());

            Assert.Equal(7, await manager.WithRequestTimeoutAsync(CancellationToken.None, _ => Task.FromResult(7)));
        }
    }

    [Collection("PythonIpc")]
    [Trait(StockAnalyzer.TestSupport.TestTraits.CategoryKey, StockAnalyzer.TestSupport.TestTraits.Slow)]
    public class PythonTransactionRetryTests
    {
        private sealed class RetrySettings : PythonIpcTestSettingsBase
        {
            public override string PipeName => "testtransactionretrypipe";
        }

        private sealed class TimeoutBudgetSettings : PythonIpcTestSettingsBase
        {
            private readonly int _timeoutRetries;

            public TimeoutBudgetSettings(int timeoutRetries) => _timeoutRetries = timeoutRetries;

            public override string PipeName => "testtimeoutbudgetpipe";
            public override int PythonMaxTimeoutRetries => _timeoutRetries;
        }

        [Fact]
        public async Task ExecuteTransactionAsync_TimeoutWithZeroBudget_IsNotRetried()
        {
            var pythonService = new PythonService(new TimeoutBudgetSettings(0));
            int attempts = 0;

            await Assert.ThrowsAsync<TimeoutException>(async () =>
                await pythonService.ExecuteTransactionAsync<string>(() =>
                {
                    attempts++;
                    throw new TimeoutException("slow");
                }));

            Assert.Equal(1, attempts);
        }

        [Fact]
        public async Task ExecuteTransactionAsync_TimeoutBudgetOfOne_RerunsOnceThenSurfacesTheTimeout()
        {
            // PythonMaxRetries is 3, so without the budget this would run 4 times.
            var pythonService = new PythonService(new TimeoutBudgetSettings(1));
            await pythonService.InitializeAsync();
            await pythonService.InitializeExternalProcessAsync();
            int attempts = 0;

            await Assert.ThrowsAsync<TimeoutException>(async () =>
                await pythonService.ExecuteTransactionAsync<string>(() =>
                {
                    attempts++;
                    throw new TimeoutException("slow");
                }));

            Assert.Equal(2, attempts);
        }

        [Fact]
        public async Task ExecuteTransactionAsync_TimeoutBudgetIsPerTransaction()
        {
            var pythonService = new PythonService(new TimeoutBudgetSettings(1));
            await pythonService.InitializeAsync();
            await pythonService.InitializeExternalProcessAsync();

            for (int transaction = 0; transaction < 2; transaction++)
            {
                int attempts = 0;
                string response = await pythonService.ExecuteTransactionAsync(async () =>
                {
                    attempts++;
                    if (attempts == 1)
                    {
                        throw new TimeoutException("slow once");
                    }

                    return await pythonService.PingExternalProcessAsync();
                });

                Assert.Equal(2, attempts);
                Assert.Contains("pong", response);
            }
        }

        [Fact]
        public async Task ExecuteTransactionAsync_ConnectionLostMidTransaction_ReconnectsAndRerunsWholeTransaction()
        {
            var pythonService = new PythonService(new RetrySettings());
            await pythonService.InitializeAsync();
            await pythonService.InitializeExternalProcessAsync();

            var processManager = typeof(PythonService)
                .GetField("_processManager", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(pythonService)!;
            var cleanup = processManager.GetType().GetMethod("CleanupConnection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

            int attempts = 0;
            string response = await pythonService.ExecuteTransactionAsync(async () =>
            {
                attempts++;
                if (attempts == 1)
                {
                    // What a dropped connection does in production: the pipe is torn down, then the exchange fails.
                    cleanup.Invoke(processManager, null);
                    throw new IOException("Simulated connection loss");
                }

                return await pythonService.PingExternalProcessAsync();
            });

            Assert.Equal(2, attempts);
            Assert.Contains("pong", response);
        }

        [Fact]
        public async Task ExecuteTransactionAsync_ResponseTooLarge_IsNotRetried()
        {
            var pythonService = new PythonService(new RetrySettings());
            int attempts = 0;

            await Assert.ThrowsAsync<PythonResponseTooLargeException>(async () =>
                await pythonService.ExecuteTransactionAsync<string>(() =>
                {
                    attempts++;
                    throw new PythonResponseTooLargeException(100);
                }));

            Assert.Equal(1, attempts);
        }

        [Fact]
        public async Task ExecuteTransactionAsync_NonTransientException_IsNotRetried()
        {
            var pythonService = new PythonService(new RetrySettings());
            int attempts = 0;

            await Assert.ThrowsAsync<ArgumentException>(async () =>
                await pythonService.ExecuteTransactionAsync<string>(() =>
                {
                    attempts++;
                    throw new ArgumentException("bad input");
                }));

            Assert.Equal(1, attempts);
        }
    }
}


using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services
{
    [Collection("PythonIntegration")]
    public class PythonProcessManagerTests
    {
        [Fact]
        public async Task TestPingAsync()
        {
            // Arrange
            var settings = new PythonIpcTestSettingsBase();
            await using var service = new PythonService(settings);

            // Act
            await service.InitializeExternalProcessAsync();
            var response = await service.PingExternalProcessAsync();

            // Assert
            Assert.NotNull(response);
            Assert.Contains("pong", response);
        }

        [Fact]
        public async Task TestSendCandlesAsync()
        {
            // Arrange
            var settings = new PythonIpcTestSettingsBase();
            await using var service = new PythonService(settings);
            await service.InitializeExternalProcessAsync();

            var candles = new List<StockAnalyzer.Core.Models.CandleData>();
            for (int i = 0; i < 100; i++)
            {
                candles.Add(new StockAnalyzer.Core.Models.CandleData(
                    DateTime.Now.AddMinutes(i),
                    100 + i, 105 + i, 95 + i, 102 + i, 1000 + i
                ));
            }

            // Act
            var response = await service.SendCandlesAsync(candles);

            // Assert
            Assert.NotNull(response);
            Assert.Contains("transfer_complete", response);
            Assert.Contains("\"rows\": 100", response);
        }

        // ---- T-IPC-01: Private Unix ESC-04 B endpoint, length/UID/mode 0700/no-symlink, no foreign deletion, version check ----

        [Fact]
        public void Ipc01_UnixEndpointResolver_EnforcesEsc04B_LengthLimit_AndNoForeignDeletion()
        {
            const UnixFileMode mode0700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            const UnixFileMode mode0755 = mode0700 | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

            var created = new HashSet<string>(StringComparer.Ordinal);
            var deleted = new List<string>();
            var entries = new Dictionary<string, UnixDirEntry>(StringComparer.Ordinal)
            {
                ["/run/user/1000"] = new(true, true, false, 1000, mode0700),
                ["/run/user/bad_mode"] = new(true, true, false, 1000, mode0755),
                ["/run/user/bad_uid"] = new(true, true, false, 999, mode0700),
                ["/run/user/symlink"] = new(true, true, true, 1000, mode0700),
                ["/tmp"] = new(true, true, false, 0, mode0755),
                ["/tmp/sa-ipc-1000/py-existing.sock"] = new(true, false, false, 999, mode0700),
                ["/run/user/1000/sa-ipc-1000/py-foreign.sock"] = new(true, false, false, 999, mode0700),
                ["/run/user/1000/sa-ipc-1000/py-owned.sock"] = new(true, false, false, 1000, mode0700),
                ["/run/user/1000/sa-ipc-1000/py-link.sock"] = new(true, false, true, 1000, mode0700),
            };

            UnixDirEntry Inspect(string p) => entries.TryGetValue(p, out var e) ? e : default;
            void CreatePrivate(string p)
            {
                created.Add(p);
                entries[p] = new(true, true, false, 1000, mode0700);
            }

            // Verified XDG_RUNTIME_DIR
            string xdgSock = UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok1", "/run/user/1000", "/tmp", 1000, Inspect, CreatePrivate);
            Assert.Equal("/run/user/1000/sa-ipc-1000/py-tok1.sock", xdgSock);
            Assert.Contains("/run/user/1000/sa-ipc-1000", created);

            // Present-but-invalid XDG_RUNTIME_DIR MUST fail closed without falling back to /tmp
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok2", "", "/tmp", 1000, Inspect, CreatePrivate));
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok2", "   ", "/tmp", 1000, Inspect, CreatePrivate));
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok2", "relative/xdg", "/tmp", 1000, Inspect, CreatePrivate));
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok2", "/run/user/bad_mode", "/tmp", 1000, Inspect, CreatePrivate));
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok2", "/run/user/bad_uid", "/tmp", 1000, Inspect, CreatePrivate));
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok2", "/run/user/symlink", "/tmp", 1000, Inspect, CreatePrivate));
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok2", "/run/user/missing", "/tmp", 1000, Inspect, CreatePrivate));

            // Absent XDG_RUNTIME_DIR permits fallback under OS temp with mode 0700 private subdirectory
            string fallbackSock = UnixIpcEndpointResolver.PreparePrivateSocketPathCore("tok3", null, "/tmp", 1000, Inspect, CreatePrivate);
            Assert.Equal("/tmp/sa-ipc-1000/py-tok3.sock", fallbackSock);
            Assert.Contains("/tmp/sa-ipc-1000", created);

            // Pre-existing socket/entry MUST fail closed and MUST NEVER be deleted before binding
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("existing", null, "/tmp", 1000, Inspect, CreatePrivate));
            Assert.True(entries.ContainsKey("/tmp/sa-ipc-1000/py-existing.sock"));

            // sun_path byte-length ceiling (103 UTF-8 bytes)
            string longXdg = "/" + new string('a', 75);
            entries[longXdg] = new(true, true, false, 1000, mode0700);
            Assert.Throws<IOException>(() => UnixIpcEndpointResolver.PreparePrivateSocketPathCore("1234567890abcdef", longXdg, "/tmp", 1000, Inspect, CreatePrivate));

            // Connect-side owner/symlink guard
            UnixIpcEndpointResolver.ValidateSocketForConnectCore("/run/user/1000/sa-ipc-1000/py-owned.sock", 1000, Inspect);
            Assert.Throws<UnauthorizedAccessException>(() =>
                UnixIpcEndpointResolver.ValidateSocketForConnectCore("/run/user/1000/sa-ipc-1000/py-foreign.sock", 1000, Inspect));
            Assert.Throws<IOException>(() =>
                UnixIpcEndpointResolver.ValidateSocketForConnectCore("/run/user/1000/sa-ipc-1000/py-link.sock", 1000, Inspect));

            // Cleanup never deletes foreign sockets or symlinks, only verified owned endpoints
            UnixIpcEndpointResolver.TryCleanupOwnedSocket("/run/user/1000/sa-ipc-1000/py-foreign.sock", 1000, Inspect, p => deleted.Add(p));
            UnixIpcEndpointResolver.TryCleanupOwnedSocket("/run/user/1000/sa-ipc-1000/py-link.sock", 1000, Inspect, p => deleted.Add(p));
            UnixIpcEndpointResolver.TryCleanupOwnedSocket("/run/user/1000/sa-ipc-1000/py-owned.sock", 1000, Inspect, p => deleted.Add(p));
            Assert.Equal(new[] { "/run/user/1000/sa-ipc-1000/py-owned.sock" }, deleted);
        }

        [Fact]
        public async Task Ipc01_VersionMismatch_RejectedBeforeStartingWork()
        {
            var settings = new PythonIpcTestSettingsBase();
            await using var manager = new PythonProcessManager(settings, ipcProtocolVersion: PythonIpcLimits.ProtocolVersion + 99);

            await Assert.ThrowsAnyAsync<Exception>(() => manager.StartAsync());
        }

        [Fact]
        public async Task Ipc02_RealServer_NegotiatedShutdownExitsZero_AndUnexpectedEofExits71()
        {
            string pythonExe = await ResolvePythonAsync();
            string scriptPath = ResolveServerScriptPath();

            // 1) Normal negotiated close -> exit 0; unexpected EOF -> exit 71
            if (OperatingSystem.IsWindows())
            {
                // Negotiated shutdown case
                string pipeNormal = "sa_m04_norm_" + Guid.NewGuid().ToString("N")[..12];
                await using (var serverNormal = new NamedPipeServerStream(
                    pipeNormal,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                {
                    using Process procNormal = StartServerSubprocess(pythonExe, scriptPath, $"--pipe {pipeNormal} --parent-pid {Environment.ProcessId} --ipc-protocol-version {PythonIpcLimits.ProtocolVersion} --require-handshake");
                    await serverNormal.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(10));

                    byte[] hsReq = Encoding.UTF8.GetBytes($"{{\"method\":\"handshake\",\"args\":{{\"version\":{PythonIpcLimits.ProtocolVersion}}}}}\n");
                    await serverNormal.WriteAsync(hsReq);
                    await serverNormal.FlushAsync();

                    using var reader = new StreamReader(serverNormal, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    string? hsReply = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Contains("\"ok\"", hsReply);

                    byte[] shutdownReq = Encoding.UTF8.GetBytes("{\"method\":\"shutdown\",\"args\":{}}\n");
                    await serverNormal.WriteAsync(shutdownReq);
                    await serverNormal.FlushAsync();
                    string? shutReply = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Contains("shutting_down", shutReply);

                    Assert.True(procNormal.WaitForExit(10000));
                    Assert.Equal(0, procNormal.ExitCode);
                }

                // Unexpected EOF case -> exit 71
                string pipeEof = "sa_m04_eof_" + Guid.NewGuid().ToString("N")[..12];
                using var procEof = StartServerSubprocess(pythonExe, scriptPath, $"--pipe {pipeEof} --parent-pid {Environment.ProcessId} --ipc-protocol-version {PythonIpcLimits.ProtocolVersion} --require-handshake");
                await using (var serverEof = new NamedPipeServerStream(
                    pipeEof,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                {
                    await serverEof.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    byte[] hsReq = Encoding.UTF8.GetBytes($"{{\"method\":\"handshake\",\"args\":{{\"version\":{PythonIpcLimits.ProtocolVersion}}}}}\n");
                    await serverEof.WriteAsync(hsReq);
                    await serverEof.FlushAsync();
                    using var reader = new StreamReader(serverEof, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    string? hsReply = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Contains("\"ok\"", hsReply);
                } // Disposing pipe without sending "shutdown" causes unexpected EOF in server.py

                Assert.True(procEof.WaitForExit(10000));
                Assert.Equal(PythonIpcLimits.OrphanExitCode, procEof.ExitCode);

                // Startup parent mismatch -> immediate exit 71
                string pipeBadParent = "sa_m04_badp_" + Guid.NewGuid().ToString("N")[..12];
                using var procBadParent = StartServerSubprocess(pythonExe, scriptPath, $"--pipe {pipeBadParent} --parent-pid 99999999 --ipc-protocol-version {PythonIpcLimits.ProtocolVersion}");
                Assert.True(procBadParent.WaitForExit(10000));
                Assert.Equal(PythonIpcLimits.OrphanExitCode, procBadParent.ExitCode);
            }
            else
            {
                // Unix: verified explicit socket path under ESC-04 B + EOF exit 71 + negotiated shutdown exit 0
                string sockNorm = UnixIpcEndpointResolver.PreparePrivateSocketPath("norm" + Guid.NewGuid().ToString("N")[..8]);
                try
                {
                    using Process procNorm = StartServerSubprocess(pythonExe, scriptPath, $"--socket {sockNorm} --parent-pid {Environment.ProcessId} --ipc-protocol-version {PythonIpcLimits.ProtocolVersion} --require-handshake");
                    using var client = await ConnectUnixClientAsync(sockNorm, procNorm);
                    await using var stream = new NetworkStream(client, ownsSocket: true);
                    byte[] hsReq = Encoding.UTF8.GetBytes($"{{\"method\":\"handshake\",\"args\":{{\"version\":{PythonIpcLimits.ProtocolVersion}}}}}\n");
                    await stream.WriteAsync(hsReq);
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    Assert.Contains("\"ok\"", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));

                    await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"method\":\"shutdown\",\"args\":{}}\n"));
                    Assert.Contains("shutting_down", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));

                    Assert.True(procNorm.WaitForExit(10000));
                    Assert.Equal(0, procNorm.ExitCode);
                }
                finally
                {
                    UnixIpcEndpointResolver.TryCleanupOwnedSocket(sockNorm, UnixPrivateDirectoryValidator.GetEffectiveUserId());
                }

                string sockEof = UnixIpcEndpointResolver.PreparePrivateSocketPath("eof" + Guid.NewGuid().ToString("N")[..8]);
                try
                {
                    using Process procEof = StartServerSubprocess(pythonExe, scriptPath, $"--socket {sockEof} --parent-pid {Environment.ProcessId} --ipc-protocol-version {PythonIpcLimits.ProtocolVersion} --require-handshake");
                    using (var client = await ConnectUnixClientAsync(sockEof, procEof))
                    await using (var stream = new NetworkStream(client, ownsSocket: true))
                    {
                        await stream.WriteAsync(Encoding.UTF8.GetBytes($"{{\"method\":\"handshake\",\"args\":{{\"version\":{PythonIpcLimits.ProtocolVersion}}}}}\n"));
                        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                        Assert.Contains("\"ok\"", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
                    }

                    Assert.True(procEof.WaitForExit(10000));
                    Assert.Equal(PythonIpcLimits.OrphanExitCode, procEof.ExitCode);
                }
                finally
                {
                    UnixIpcEndpointResolver.TryCleanupOwnedSocket(sockEof, UnixPrivateDirectoryValidator.GetEffectiveUserId());
                }
            }
        }

        [Fact]
        public async Task Ipc02_OrphanSupervisor_EnforcesNon1Reparenting_DuplicateSignals_Ownership_And2999Vs3000Ms()
        {
            string pythonExe = await ResolvePythonAsync();
            string scriptDir = Path.GetDirectoryName(ResolveServerScriptPath())!;

            // Execute Python fixture directly importing StockAnalyzer.Core/Scripts/server.py
            // Covers: 500ms/3000ms SSoT, non-1 reparenting, duplicate signals (no-op), 2999ms < 3000ms boundary,
            // proven owned child termination on real subprocess, and implicit UDS inference disabled.
            string driverScript = """
                import importlib.util, os, subprocess, sys, time
                spec = importlib.util.spec_from_file_location("sa_ipc_server", sys.argv[1])
                srv = importlib.util.module_from_spec(spec)
                spec.loader.exec_module(srv)

                assert srv.PARENT_POLL_INTERVAL_SECONDS == 0.5
                assert srv.ORPHAN_SHUTDOWN_GRACE_SECONDS == 3.0
                assert srv.ORPHAN_EXIT_CODE == 71
                assert srv.IPC_PROTOCOL_VERSION == 1

                # 1) Implicit named-pipe-to-XDG inference must raise PermissionError
                raised = False
                try:
                    srv.get_uds_socket_path("legacy_pipe_name")
                except PermissionError:
                    raised = True
                assert raised, "get_uds_socket_path must fail closed"

                # 2) Non-1 reparenting, duplicate signals, and 2999ms vs 3000ms monotonic wait boundary
                events = []
                now_box = [0.0]
                ppid_box = [1000]
                exits = []
                closed = []

                class StubChild:
                    def __init__(self):
                        self.terminated = 0
                        self.killed = 0
                        self.alive = True
                    def poll(self):
                        return None if self.alive else 0
                    def terminate(self):
                        self.terminated += 1
                        events.append(("signal", now_box[0]))
                    def kill(self):
                        self.killed += 1
                        self.alive = False
                        events.append(("kill", now_box[0]))
                    def wait(self, timeout=None):
                        return 0

                def fake_sleep(dt):
                    nxt = round(now_box[0] + dt, 6)
                    # Assert boundary right before 3000ms (at 2.999s): child MUST NOT be killed yet!
                    if now_box[0] < 2.999 <= nxt:
                        now_box[0] = 2.999
                        assert child.killed == 0, f"killed too early at 2.999s: {events}"
                        events.append(("still_waiting", 2.999))
                        return
                    now_box[0] = 3.0 if nxt >= 3.0 else nxt

                sup = srv.OrphanShutdownSupervisor(
                    1000,
                    getppid_fn=lambda: ppid_box[0],
                    monotonic_fn=lambda: now_box[0],
                    sleep_fn=fake_sleep,
                    exit_fn=lambda code: exits.append(code),
                    is_windows=False,
                )
                assert sup.verify_initial_parent() is True
                assert sup.monitor_once() is False  # ppid still 1000

                child = StubChild()
                sup.register_owned_child(child)
                sup.register_endpoint_closer(lambda: closed.append("endpoint_closed"))

                # Unowned child with mismatched token cannot be targeted
                foreign = StubChild()
                sup._owned_children.append(srv.OwnedChildHandle(foreign, object()))

                # Reparent to non-1 PID (e.g. systemd subreaper PID 4242)
                ppid_box[0] = 4242
                assert sup.monitor_once() is True
                # Repeated signals / duplicate triggers must be complete no-ops
                sup.request_signal_shutdown()
                assert sup.trigger_orphan_shutdown("duplicate_1") is False
                assert sup.trigger_orphan_shutdown("duplicate_2") is False
                assert sup.monitor_once() is False
                assert sup.mark_normal_close() is False

                assert sup.accepting_jobs is False
                assert child.terminated == 1
                assert child.killed == 1
                assert foreign.terminated == 0 and foreign.killed == 0
                assert closed == ["endpoint_closed"]
                assert exits == [71]
                assert ("still_waiting", 2.999) in events
                kill_ts = [ts for kind, ts in events if kind == "kill"]
                assert kill_ts == [3.0]

                # 3) Real owned child process termination + exit 71 via parent identity loss
                real_exits = []
                real_sup = srv.OrphanShutdownSupervisor(
                    888888,
                    poll_interval_seconds=0.5,
                    grace_seconds=0.2,
                    getppid_fn=lambda: 888889, # non-1 initial mismatch
                    exit_fn=lambda code: real_exits.append(code),
                    is_windows=False,
                )
                worker = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
                try:
                    real_sup.register_owned_child(worker)
                    assert real_sup.verify_initial_parent() is False
                    assert real_exits == [71]
                    assert worker.poll() is not None
                finally:
                    if worker.poll() is None:
                        worker.kill()
                        worker.wait(timeout=2)
                print("IPC02_OK")
                """;

            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = scriptDir,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(driverScript);
            psi.ArgumentList.Add(ResolveServerScriptPath());

            using var proc = Process.Start(psi)!;
            string stdout = await proc.StandardOutput.ReadToEndAsync();
            string stderr = await proc.StandardError.ReadToEndAsync();
            Assert.True(proc.WaitForExit(15000), stderr);
            Assert.True(proc.ExitCode == 0, $"Exit={proc.ExitCode}\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
            Assert.Contains("IPC02_OK", stdout);
        }

        private static Process StartServerSubprocess(string pythonExe, string scriptPath, string rawArgs)
        {
            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(scriptPath),
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(scriptPath);
            foreach (string part in rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                psi.ArgumentList.Add(part);
            }
            return Process.Start(psi)!;
        }

        private static async Task<Socket> ConnectUnixClientAsync(string socketPath, Process proc)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(10))
            {
                if (proc.HasExited)
                {
                    throw new IOException($"Python test worker exited prematurely with code {proc.ExitCode}.");
                }
                if (Path.Exists(socketPath))
                {
                    UnixIpcEndpointResolver.ValidateSocketForConnect(socketPath);
                    var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await s.ConnectAsync(new UnixDomainSocketEndPoint(socketPath));
                        return s;
                    }
                    catch (SocketException)
                    {
                        s.Dispose();
                    }
                }
                await Task.Delay(50);
            }
            throw new TimeoutException($"Timed out waiting for Unix IPC socket {socketPath}.");
        }

        private static async Task<string> ResolvePythonAsync()
        {
            if (OperatingSystem.IsWindows())
            {
                await PythonEmbeddedInstaller.SetupAsync();
                return PythonEmbeddedInstaller.ExecutablePath(PythonInterpreterLocator.ExecutableName);
            }

            if (PythonInterpreterLocator.TryResolveExecutable(out string located) && File.Exists(located))
            {
                return located;
            }

            return PythonEmbeddedInstaller.ExecutablePath(PythonInterpreterLocator.ExecutableName);
        }

        private static string ResolveServerScriptPath()
            => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "StockAnalyzer.Core", "Scripts", "server.py"));
    }
}

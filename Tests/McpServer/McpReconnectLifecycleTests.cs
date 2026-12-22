using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Wave 1 Task 2: validates Path 2 external stdio client launch-arg pre-validation (<c>--validate-launch-args</c>),
/// read-only <c>stockanalyzer://diagnostics/runtime</c> profile visibility, non-path reconnect guidance,
/// stdin EOF graceful drain, and cold-session reconnect expansion without violating <see cref="McpServerSurfaceGuardTests"/>.
/// </summary>
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class McpReconnectLifecycleTests
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task ValidateLaunchArgs_ValidatesWithoutDiskWrites_AndRejectsInvalidWithExit64()
    {
        string tempRoot = TestDataIsolationBootstrap.NewTempDirectory("McpValidateLaunchArgs");
        Directory.CreateDirectory(tempRoot);
        try
        {
            (string defOut, string defErr, int defCode) = await RunIsolatedAsync(tempRoot, McpCommandLine.ValidateLaunchArgsToken);
            Assert.Equal(0, defCode);
            Assert.Equal(string.Empty, defErr);
            using (JsonDocument defDoc = JsonDocument.Parse(defOut))
            {
                Assert.True(defDoc.RootElement.GetProperty("valid").GetBoolean());
                Assert.True(defDoc.RootElement.GetProperty("progressiveDiscovery").GetBoolean());
                Assert.Equal(new[] { McpToolsetProfiles.All }, defDoc.RootElement.GetProperty("toolsets").EnumerateArray().Select(e => e.GetString()!).ToArray());
            }

            (string directOut, string directErr, int directCode) = await RunIsolatedAsync(
                tempRoot,
                McpCommandLine.ValidateLaunchArgsToken,
                McpCommandLine.NoProgressiveDiscoveryToken);
            Assert.Equal(0, directCode);
            Assert.Equal(string.Empty, directErr);
            using (JsonDocument directDoc = JsonDocument.Parse(directOut))
            {
                Assert.False(directDoc.RootElement.GetProperty("progressiveDiscovery").GetBoolean());
                Assert.Equal(McpToolsetProfiles.RecommendedPresetProfiles, directDoc.RootElement.GetProperty("toolsets").EnumerateArray().Select(e => e.GetString()!).ToArray());
            }

            foreach (string[] badArgs in new[]
            {
                new[] { McpCommandLine.ValidateLaunchArgsToken, "--toolset", "unknown_profile" },
                new[] { McpCommandLine.ValidateLaunchArgsToken, McpCommandLine.ProgressiveDiscoveryToken, McpCommandLine.NoProgressiveDiscoveryToken },
                new[] { McpCommandLine.ValidateLaunchArgsToken, McpCommandLine.VersionToken },
                new[] { McpCommandLine.ValidateLaunchArgsToken, "--help" },
            })
            {
                (string badOut, string badErr, int badCode) = await RunIsolatedAsync(tempRoot, badArgs);
                Assert.Equal(McpCommandLine.ExitInvalidUsage, badCode);
                Assert.Equal(string.Empty, badOut);
                Assert.False(string.IsNullOrWhiteSpace(badErr));
            }

            Assert.Empty(Directory.EnumerateFileSystemEntries(tempRoot));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task ExternalStdioClient_ReconnectLifecycle_DiscoversDiagnostics_ValidatesConfig_DrainsEof_AndActivatesExpandedSession()
    {
        string tempRoot = TestDataIsolationBootstrap.NewTempDirectory("McpStdioReconnect");
        string dataRoot = Path.Combine(tempRoot, "Data");
        string clientConfigPath = Path.Combine(tempRoot, "mcp_client_config.json");
        Directory.CreateDirectory(dataRoot);
        try
        {
            string[] initialArgs = Array.Empty<string>();
            await File.WriteAllTextAsync(clientConfigPath, JsonSerializer.Serialize(new { args = initialArgs }));
            string initialConfigSnapshot = await File.ReadAllTextAsync(clientConfigPath);

            // 1) Active session (default lean progressive mode)
            using (Process firstSession = McpServerHostTests.StartIsolatedServer(dataRoot, initialArgs))
            {
                try
                {
                    using var cts = new CancellationTokenSource(ProcessTimeout);
                    async Task<JsonDocument> AskAsync(string line)
                    {
                        await firstSession.StandardInput.WriteLineAsync(line);
                        return JsonDocument.Parse((await firstSession.StandardOutput.ReadLineAsync(cts.Token))!);
                    }

                    using (await AskAsync(McpTestSupport.InitializeMessage)) { }

                    using JsonDocument listDoc = await AskAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
                    Assert.True(Encoding.UTF8.GetByteCount(listDoc.RootElement.GetRawText()) < McpTestSupport.ProgressiveToolsListByteBudget);

                    using JsonDocument diagDoc = await AskAsync("""{"jsonrpc":"2.0","id":2,"method":"resources/read","params":{"uri":"stockanalyzer://diagnostics/runtime"}}""");
                    string diagText = diagDoc.RootElement.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString()!;
                    Assert.DoesNotContain(tempRoot, diagText, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotMatch(@"[A-Za-z]:\\", diagText);
                    using (JsonDocument diag = JsonDocument.Parse(diagText))
                    {
                        JsonElement catalog = diag.RootElement.GetProperty("catalog");
                        Assert.True(catalog.GetProperty("progressiveDiscovery").GetBoolean());
                        Assert.Equal(new[] { "all" }, catalog.GetProperty("activeToolsets").EnumerateArray().Select(e => e.GetString()!).ToArray());
                        Assert.False(catalog.GetProperty("activeOptIns").GetProperty("discussion").GetBoolean());
                        Assert.True(catalog.GetProperty("reconnectRequiredForDisabledFeatures").GetBoolean());
                    }

                    using JsonDocument disabledCall = await AskAsync(McpTestSupport.CallMessage(
                        3,
                        InvokeToolProxyTool.ToolName,
                        """{"toolName":"sa_discussion_create","arguments":{"title":"Blocked"}}"""));
                    Assert.True(McpTestSupport.IsError(disabledCall));
                    string hint = McpTestSupport.Structured(disabledCall).GetProperty("hint").GetString()!;
                    Assert.Contains(McpCommandLine.EnableDiscussionToken, hint, StringComparison.Ordinal);
                    Assert.Contains("stockanalyzer://diagnostics/runtime", hint, StringComparison.Ordinal);
                    Assert.DoesNotContain(tempRoot, hint, StringComparison.OrdinalIgnoreCase);

                    // 2) Pre-write validation rejects invalid launch args without modifying client config
                    string[] invalidCandidate = { "--toolset", "not_a_valid_profile" };
                    (_, _, int invalidValidateCode) = await RunIsolatedAsync(
                        dataRoot,
                        new[] { McpCommandLine.ValidateLaunchArgsToken }.Concat(invalidCandidate).ToArray());
                    Assert.Equal(McpCommandLine.ExitInvalidUsage, invalidValidateCode);
                    Assert.Equal(initialConfigSnapshot, await File.ReadAllTextAsync(clientConfigPath));

                    // 3) Validated target update -> atomic client config rewrite
                    string[] validTargetArgs =
                    {
                        McpCommandLine.NoProgressiveDiscoveryToken,
                        McpCommandLine.ToolsetToken,
                        "core,technical,backtest",
                        McpCommandLine.EnableDiscussionToken,
                    };
                    (string validOut, _, int validCode) = await RunIsolatedAsync(
                        dataRoot,
                        new[] { McpCommandLine.ValidateLaunchArgsToken }.Concat(validTargetArgs).ToArray());
                    Assert.Equal(0, validCode);
                    using (JsonDocument validated = JsonDocument.Parse(validOut))
                    {
                        Assert.True(validated.RootElement.GetProperty("enableDiscussion").GetBoolean());
                        Assert.False(validated.RootElement.GetProperty("progressiveDiscovery").GetBoolean());
                    }

                    await File.WriteAllTextAsync(clientConfigPath, JsonSerializer.Serialize(new { args = validTargetArgs }));

                    // 4) Graceful stdin EOF drain before relaunch
                    firstSession.StandardInput.Close();
                    Assert.True(firstSession.WaitForExit((int)ProcessTimeout.TotalMilliseconds));
                    Assert.Equal(0, firstSession.ExitCode);
                }
                finally
                {
                    if (!firstSession.HasExited) firstSession.Kill(entireProcessTree: true);
                }
            }

            // 5) Reconnect from updated client config as cold session
            using JsonDocument updatedConfig = JsonDocument.Parse(await File.ReadAllTextAsync(clientConfigPath));
            string[] relaunchArgs = updatedConfig.RootElement.GetProperty("args").EnumerateArray().Select(e => e.GetString()!).ToArray();

            using Process reconnected = McpServerHostTests.StartIsolatedServer(dataRoot, relaunchArgs);
            try
            {
                using var cts = new CancellationTokenSource(ProcessTimeout);
                async Task<JsonDocument> AskAsync(string line)
                {
                    await reconnected.StandardInput.WriteLineAsync(line);
                    return JsonDocument.Parse((await reconnected.StandardOutput.ReadLineAsync(cts.Token))!);
                }

                using (await AskAsync(McpTestSupport.InitializeMessage)) { }

                using JsonDocument diagDoc = await AskAsync("""{"jsonrpc":"2.0","id":10,"method":"resources/read","params":{"uri":"stockanalyzer://diagnostics/runtime"}}""");
                string diagText = diagDoc.RootElement.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString()!;
                using (JsonDocument diag = JsonDocument.Parse(diagText))
                {
                    JsonElement catalog = diag.RootElement.GetProperty("catalog");
                    Assert.False(catalog.GetProperty("progressiveDiscovery").GetBoolean());
                    Assert.Equal(new[] { "core", "technical", "backtest" }, catalog.GetProperty("activeToolsets").EnumerateArray().Select(e => e.GetString()!).ToArray());
                    Assert.Contains("screener", catalog.GetProperty("omittedReadOnlyProfiles").EnumerateArray().Select(e => e.GetString()!));
                    Assert.True(catalog.GetProperty("activeOptIns").GetProperty("discussion").GetBoolean());
                }

                using JsonDocument listDoc = await AskAsync("""{"jsonrpc":"2.0","id":11,"method":"tools/list"}""");
                JsonElement toolsArray = listDoc.RootElement.GetProperty("result").GetProperty("tools");
                McpTestSupport.AssertDirectCatalogWithinBudget(listDoc.RootElement.GetRawText(), toolsArray, "reconnected subset");
                string[] exposedTools = toolsArray.EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
                Assert.Contains("sa_run_backtest", exposedTools);
                Assert.Contains("sa_discussion_create", exposedTools);

                // Cold-session volatile state rule: pre-reconnect handle ID does not exist
                using JsonDocument handlesDoc = await AskAsync(McpTestSupport.CallMessage(12, "sa_list_result_handles"));
                Assert.False(McpTestSupport.IsError(handlesDoc));
                Assert.Empty(McpTestSupport.Structured(handlesDoc).GetProperty("handles").EnumerateArray());

                // Newly activated opt-in tool succeeds
                using JsonDocument createdDiscussion = await AskAsync(McpTestSupport.CallMessage(
                    13,
                    "sa_discussion_create",
                    """{"title":"Post-reconnect check","topic":"Reconnect verification"}"""));
                Assert.False(McpTestSupport.IsError(createdDiscussion), createdDiscussion.RootElement.GetRawText());

                reconnected.StandardInput.Close();
                Assert.True(reconnected.WaitForExit((int)ProcessTimeout.TotalMilliseconds));
                Assert.Equal(0, reconnected.ExitCode);
            }
            finally
            {
                if (!reconnected.HasExited) reconnected.Kill(entireProcessTree: true);
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    private static async Task<(string Stdout, string Stderr, int ExitCode)> RunIsolatedAsync(string dataRoot, params string[] arguments)
    {
        using Process process = McpServerHostTests.StartIsolatedServer(dataRoot, arguments);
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
}

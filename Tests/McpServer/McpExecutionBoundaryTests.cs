#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// M03b (T-IPC-03, T-LOG-01): CLI --allow-unisolated-execution parsing, non-inference from settings,
/// McpServerComposition wiring (including admin AuditLogPath &amp; non-blocking cancel/status), and redacted diagnostics.
/// </summary>
public sealed class McpExecutionBoundaryTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "sa_m03b_mcp_" + Guid.NewGuid().ToString("N")[..12]);

    public McpExecutionBoundaryTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void CommandLine_ParsesAllowUnisolatedExecution_WithoutEnablingExecutionAlone()
    {
        McpCommandLineResult xAlone = McpCommandLine.Parse(new[] { McpCommandLine.AllowUnisolatedExecutionToken });
        Assert.IsType<McpCommand.Run>(xAlone.Command);
        Assert.False(xAlone.EnableExecution);
        Assert.True(xAlone.AllowUnisolatedExecution);

        McpCommandLineResult both = McpCommandLine.Parse(new[]
        {
            McpCommandLine.EnableExecutionToken,
            McpCommandLine.AllowUnisolatedExecutionToken,
        });
        Assert.True(both.EnableExecution);
        Assert.True(both.AllowUnisolatedExecution);

        McpCommandLineResult validated = McpCommandLine.Parse(new[]
        {
            McpCommandLine.ValidateLaunchArgsToken,
            McpCommandLine.EnableExecutionToken,
            McpCommandLine.AllowUnisolatedExecutionToken,
        });
        var cmd = Assert.IsType<McpCommand.ValidateLaunchArgs>(validated.Command);
        Assert.True(cmd.Resolved.EnableExecution);
        Assert.True(cmd.Resolved.AllowUnisolatedExecution);
    }

    [Fact]
    public async Task ExecutionEnabledWithoutAllowUnisolated_DeniesNewWork_WhileAllowingStatusAndCancel()
    {
        string baseDir = Path.Combine(_tempRoot, "app_base");
        string dataDir = Path.Combine(_tempRoot, "Data");
        Directory.CreateDirectory(baseDir);
        string dailyDir = Path.Combine(dataDir, "Daily");
        Directory.CreateDirectory(dailyDir);
        Directory.CreateDirectory(Path.Combine(dataDir, "Weekly"));
        Directory.CreateDirectory(Path.Combine(dataDir, "Monthly"));
        Directory.CreateDirectory(Path.Combine(dataDir, "Metadata"));
        StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcv(dailyDir, "7203-T", 60);
        await File.WriteAllTextAsync(Path.Combine(dataDir, "Tickers.csv"), "[\"7203-T\"]");
        await File.WriteAllTextAsync(Path.Combine(baseDir, McpServerComposition.ConfigurationFileName), """
            {
              "AiIntegration": {
                "Execution": {
                  "MaxConcurrentJobs": 1
                }
              }
            }
            """);

        // Even if user settings attempt to inject AuditLogPath or execution flags, user overlay ignores AiIntegration:Execution:*
        string userSettings = Path.Combine(_tempRoot, "user_mcpserver_settings.json");
        await File.WriteAllTextAsync(userSettings, """
            {
              "AiIntegration": {
                "Execution": {
                  "AuditLogPath": "C:\\SECRET_USER_OVERRIDE\\audit.jsonl"
                }
              }
            }
            """);

        var stderr = new StringWriter();
        var log = new LogSink(stderr);
        IConfiguration config = McpServerComposition.LoadConfiguration(baseDir, userSettings, dataDir, log);
        Assert.Null(config["AiIntegration:Execution:AuditLogPath"]);
        Assert.DoesNotContain("SECRET_USER_OVERRIDE", stderr.ToString(), StringComparison.Ordinal);

        string auditPath = Path.Combine(_tempRoot, "isolated_audit", "mcp_execution.jsonl");
        string startResponse;
        using (var audit = new ExecutionAdmissionAuditLog(auditPath, allowTempForTests: true))
        using (McpServerRuntime runtime = McpServerComposition.Create(
            config,
            log,
            enableExecution: true,
            allowUnisolatedExecution: false,
            executionAuditLog: audit))
        {
            // Tools are registered (including cancel/list), while starting new work is denied (FORBIDDEN_OPERATION)
            Assert.True(runtime.Tools.TryGetCallable("sa_start_training", out _));
            Assert.True(runtime.Tools.TryGetCallable("sa_cancel_training", out _));

            await runtime.Dispatcher.DispatchAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{},\"clientInfo\":{\"name\":\"test\",\"version\":\"1.0\"}}}",
                CancellationToken.None);

            string listResponse = await DispatchToolAsync(runtime, "sa_list_training_jobs", "{}");
            using (JsonDocument listDoc = JsonDocument.Parse(listResponse))
            {
                Assert.False(listDoc.RootElement.GetProperty("result").TryGetProperty("isError", out JsonElement isErr) && isErr.GetBoolean());
            }

            string arch = StockAnalyzer.Core.Models.Training.TrainingArchitectureCatalog.For(StockAnalyzer.Core.Models.Training.TrainingFramework.LightGBM)[0];
            startResponse = await DispatchToolAsync(
                runtime,
                "sa_start_training",
                $"{{\"symbols\":[\"7203-T\"],\"framework\":\"LightGBM\",\"architecture\":\"{arch}\",\"windowSize\":30,\"horizon\":5}}");
            using (JsonDocument startDoc = JsonDocument.Parse(startResponse))
            {
                JsonElement result = startDoc.RootElement.GetProperty("result");
                Assert.True(result.GetProperty("isError").GetBoolean(), startResponse);
                Assert.True(startResponse.Contains(ToolErrorCodes.ForbiddenOperation, StringComparison.Ordinal), startResponse);
            }

            // Cancel and status remain non-blocked by failed new-work admission (return JOB_NOT_FOUND, not FORBIDDEN_OPERATION)
            string statusResponse = await DispatchToolAsync(runtime, "sa_get_training_status", "{\"jobId\":\"20261230-000000000-00000000\"}");
            Assert.Contains(ToolErrorCodes.JobNotFound, statusResponse, StringComparison.Ordinal);

            string cancelResponse = await DispatchToolAsync(runtime, "sa_cancel_training", "{\"jobId\":\"20261230-000000000-00000000\"}");
            Assert.Contains(ToolErrorCodes.JobNotFound, cancelResponse, StringComparison.Ordinal);
        }

        // Durable audit sink recorded the denial synchronously and stayed free of temp paths
        string[] auditLines = await File.ReadAllLinesAsync(auditPath);
        Assert.NotEmpty(auditLines);
        Assert.Contains("NetworkIsolationRequired", auditLines[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(_tempRoot, startResponse, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> DispatchToolAsync(McpServerRuntime runtime, string toolName, string argumentsJson)
    {
        string request = $"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{{\"name\":\"{toolName}\",\"arguments\":{argumentsJson}}}}}";
        return (await runtime.Dispatcher.DispatchAsync(request, CancellationToken.None))!;
    }
}

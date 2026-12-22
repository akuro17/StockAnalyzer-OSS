using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class EvaluateExpressionsV13Tests
{
    private static Task<McpMessageDispatcher> StartAsync(McpLimits? limits = null)
        => McpTestSupport.InitializedAsync(new IMcpTool[] { new EvaluateExpressionsTool(limits ?? new McpLimits()) }, limits);

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string argumentsJson, int id = 1)
        => (await McpTestSupport.CallAsync(dispatcher, "sa_evaluate_expressions", argumentsJson, id))!;

    [Fact]
    public async Task V13ExpressionChain_ReturnsCalculatorVersion13AndExpectedValues()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument resp = await CallAsync(dispatcher, """
        {
          "decimalPlaces": 6,
          "arrayVariables": {
            "strikes": [90, 100, 110],
            "calls": [12, 5.5, 1.5],
            "puts": [1.5, 5.0, 11.0],
            "otm": [1.5, 5.25, 1.5],
            "w": [60, 30, 10],
            "px": [100, 105, 102],
            "divs": [1, 2, 0]
          },
          "expressions": [
            { "name": "fwd", "expression": "idx_vix_forward(strikes, calls, puts, 0.05, 0.25)" },
            { "name": "var1", "expression": "idx_mf_variance(strikes, otm, fwd, 0.05, 0.25)" },
            { "name": "var30", "expression": "idx_vix_interp(var1, 0.05, 0.09, 0.15, 0.08)" },
            { "name": "vix_pts", "expression": "100 * sqrt(var30)" },
            { "name": "capped", "expression": "idx_cap_weights(w, 0.50)" },
            { "name": "tr", "expression": "idx_total_return_points(px, divs, 1000)" }
          ]
        }
        """);

        Assert.False(McpTestSupport.IsError(resp));
        JsonElement root = McpTestSupport.Structured(resp);
        Assert.Equal(13, root.GetProperty("calculatorVersion").GetInt32());
        Assert.Equal(6, root.GetProperty("okCount").GetInt32());
        Assert.Equal(0, root.GetProperty("errorCount").GetInt32());

        JsonElement results = root.GetProperty("results");
        Assert.Equal(100.506289m, results[0].GetProperty("value").GetDecimal());
        Assert.True(results[1].GetProperty("value").GetDecimal() > 0m);
        Assert.True(results[2].GetProperty("value").GetDecimal() > 0m);
        Assert.True(results[3].GetProperty("value").GetDecimal() > 0m);
        Assert.Equal(new decimal[] { 0.5m, 0.375m, 0.125m }, results[4].GetProperty("values").EnumerateArray().Select(v => v.GetDecimal()).ToArray());
        Assert.Equal(new decimal[] { 1000m, 1070m, 1039.428571m }, results[5].GetProperty("values").EnumerateArray().Select(v => v.GetDecimal()).ToArray());
    }

    [Theory]
    [InlineData("idx_divisor_adjust")]
    [InlineData("idx_cap_weights")]
    [InlineData("idx_vix_interp")]
    public async Task CsvImport_RejectsV13IdxFunctionNamesAsHeaderCollisions(string reservedFunctionName)
    {
        var service = new DslWorkbenchFileService();
        string tempDir = Path.Combine(Path.GetTempPath(), $"sa_v13_csv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string collidingCsv = Path.Combine(tempDir, "colliding_v13.csv");
            await File.WriteAllTextAsync(collidingCsv, $"{reservedFunctionName},price\n100,200\n101,202\n", new UTF8Encoding(false));

            DslWorkbenchImportResult rejected = await service.ImportArraysAsync(
                collidingCsv,
                maxImportBytes: 1_048_576,
                limits: CalculatorLimits.Default,
                existingElementCounts: new Dictionary<string, int>(StringComparer.Ordinal),
                cancellationToken: CancellationToken.None);

            Assert.False(rejected.Succeeded);
            Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo, rejected.FailureKind);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ToolDocumentation_SaEvaluateExpressions_Within128KiB_Strict7BitAscii_NoBomOrCr_AndCoversAllV13Signatures()
    {
        string docPath = Path.Combine(
            TestRepositoryRoot.Find(),
            "docs",
            "MCP",
            "tools",
            "sa_evaluate_expressions.md");

        byte[] rawBytes = File.ReadAllBytes(docPath);
        Assert.True(rawBytes.Length <= 131_072, $"sa_evaluate_expressions.md is {rawBytes.Length} bytes, exceeding 131,072-byte ceiling.");
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        for (int i = 0; i < rawBytes.Length; i++)
        {
            Assert.NotEqual((byte)'\r', rawBytes[i]);
            Assert.True(rawBytes[i] <= 0x7F, $"Non-ASCII byte 0x{rawBytes[i]:X2} at offset {i} in sa_evaluate_expressions.md.");
        }

        string text = Encoding.ASCII.GetString(rawBytes);
        Assert.Contains("calculatorVersion: 13", text, StringComparison.Ordinal);
        Assert.Contains("100 * sqrt(idx_vix_interp(...))", text, StringComparison.Ordinal);

        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        Assert.Equal(1092, functions.Count);
        for (int i = 1080; i < 1092; i++)
        {
            Assert.Contains(functions[i].Signature, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false, "[default]")]
    [InlineData(true, "[execution]")]
    public async Task ToolsList_SaEvaluateExpressionsEntryHashRemainsUnchangedFromBaseline(bool enableExecution, string sectionHeader)
    {
        string baselinePath = Path.Combine(TestRepositoryRoot.Find(), "Tests", "McpServer", "Golden", "tools_list_before_discussion.txt");
        string? expectedHash = null;
        bool inSection = false;
        foreach (string line in File.ReadAllLines(baselinePath))
        {
            if (line.StartsWith('['))
            {
                inSection = string.Equals(line, sectionHeader, StringComparison.Ordinal);
                continue;
            }

            if (inSection && line.StartsWith("sa_evaluate_expressions\t", StringComparison.Ordinal))
            {
                expectedHash = line.Split('\t')[1];
                break;
            }
        }

        Assert.False(string.IsNullOrEmpty(expectedHash));

        string emptyRoot = Path.Combine(Path.GetTempPath(), $"sa_v13_hash_{Guid.NewGuid():N}");
        using McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(emptyRoot),
            new LogSink(new StringWriter()),
            enableExecution: enableExecution);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string response = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;

        using JsonDocument doc = JsonDocument.Parse(response);
        JsonElement tool = doc.RootElement.GetProperty("result").GetProperty("tools")
            .EnumerateArray()
            .Single(t => t.GetProperty("name").GetString() == "sa_evaluate_expressions");
        string actualHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tool.GetRawText()))).ToLowerInvariant();

        Assert.Equal(expectedHash, actualHash);
    }
}

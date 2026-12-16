using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class EvaluateExpressionsV12Tests
{
    private static Task<McpMessageDispatcher> StartAsync(McpLimits? limits = null)
        => McpTestSupport.InitializedAsync(new IMcpTool[] { new EvaluateExpressionsTool(limits ?? new McpLimits()) }, limits);

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string argumentsJson, int id = 1)
        => (await McpTestSupport.CallAsync(dispatcher, "sa_evaluate_expressions", argumentsJson, id))!;

    [Fact]
    public async Task ThreeExpressionV12Chain_ReturnsCalculatorVersion12AndExpectedValues()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument resp = await CallAsync(dispatcher, """
        {
          "decimalPlaces": 6,
          "arrayVariables": {
            "obs": [0.012, 0.008, -0.015, -0.010, 0.022, 0.019, -0.005, -0.002, 0.018, 0.015, -0.009, -0.011],
            "px": [100, 102, 101, 104, 106, 105, 109]
          },
          "expressions": [
            { "name": "lw_cov", "expression": "mat_cov_shrink_lw(obs, 6, 2)" },
            { "name": "rp_w", "expression": "port_risk_parity(lw_cov, 2)" },
            { "name": "rp_sum", "expression": "sum(rp_w)" }
          ]
        }
        """);

        Assert.False(McpTestSupport.IsError(resp));
        JsonElement root = McpTestSupport.Structured(resp);
        Assert.Equal(12, root.GetProperty("calculatorVersion").GetInt32());
        Assert.Equal(3, root.GetProperty("okCount").GetInt32());
        Assert.Equal(0, root.GetProperty("errorCount").GetInt32());

        JsonElement results = root.GetProperty("results");
        decimal[] cov = results[0].GetProperty("values").EnumerateArray().Select(v => v.GetDecimal()).ToArray();
        decimal[] weights = results[1].GetProperty("values").EnumerateArray().Select(v => v.GetDecimal()).ToArray();
        decimal weightSum = results[2].GetProperty("value").GetDecimal();

        Assert.Equal(4, cov.Length);
        Assert.Equal(2, weights.Length);
        Assert.All(weights, w => Assert.True(w > 0m));
        Assert.InRange(Math.Abs((double)weightSum - 1.0), 0.0, 1e-5);

        // Second 3-expression chain: causal Savitzky-Golay -> cumulative trapezoidal integral -> terminal value.
        using JsonDocument resp2 = await CallAsync(dispatcher, """
        {
          "arrayVariables": {
            "px": [100, 102, 101, 104, 106, 105, 109]
          },
          "expressions": [
            { "name": "smooth", "expression": "calc_savgol(px, 5, 2)" },
            { "name": "cum_area", "expression": "calc_arr_cumtrapz(smooth)" },
            { "name": "final_area", "expression": "arr_get(cum_area, 6)" }
          ]
        }
        """, id: 2);

        Assert.False(McpTestSupport.IsError(resp2));
        JsonElement root2 = McpTestSupport.Structured(resp2);
        Assert.Equal(12, root2.GetProperty("calculatorVersion").GetInt32());
        Assert.Equal(3, root2.GetProperty("okCount").GetInt32());
        Assert.Equal(0, root2.GetProperty("errorCount").GetInt32());
        Assert.True(root2.GetProperty("results")[2].GetProperty("value").GetDecimal() > 0m);
    }

    [Fact]
    public async Task CsvImport_LooksLikeHeaderRow_AcceptsNormalHeadersAndRejectsV12FunctionNames()
    {
        var service = new DslWorkbenchFileService();
        string tempDir = Path.Combine(Path.GetTempPath(), $"sa_v12_csv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string validCsv = Path.Combine(tempDir, "valid.csv");
            await File.WriteAllTextAsync(validCsv, "price,bench\n100,200\n101,202\n", new UTF8Encoding(false));

            DslWorkbenchImportResult ok = await service.ImportArraysAsync(
                validCsv,
                maxImportBytes: 1_048_576,
                limits: CalculatorLimits.Default,
                existingElementCounts: new Dictionary<string, int>(StringComparer.Ordinal),
                cancellationToken: CancellationToken.None);

            Assert.True(ok.Succeeded, ok.ErrorDetail);
            Assert.NotNull(ok.Arrays);
            Assert.Equal(new decimal[] { 100m, 101m }, ok.Arrays!["price"]);
            Assert.Equal(new decimal[] { 200m, 202m }, ok.Arrays!["bench"]);

            // A CSV header colliding with a DSL v12 built-in function name must NOT be recognized as a valid header row.
            string collidingCsv = Path.Combine(tempDir, "colliding_v12.csv");
            await File.WriteAllTextAsync(collidingCsv, "stat_psr,price\n100,200\n101,202\n", new UTF8Encoding(false));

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
    public void ToolDocumentation_SaEvaluateExpressions_Within128KiB_Pure7BitAscii_AndCoversAllV12Signatures()
    {
        string docPath = Path.Combine(
            StockAnalyzer.TestSupport.TestRepositoryRoot.Find(),
            "docs",
            "MCP",
            "tools",
            "sa_evaluate_expressions.md");

        byte[] rawBytes = File.ReadAllBytes(docPath);
        Assert.True(rawBytes.Length <= 131_072, $"sa_evaluate_expressions.md is {rawBytes.Length} bytes, exceeding 131,072-byte ceiling.");
        for (int i = 0; i < rawBytes.Length; i++)
        {
            Assert.True(rawBytes[i] <= 0x7F, $"Non-ASCII byte 0x{rawBytes[i]:X2} at offset {i} in sa_evaluate_expressions.md.");
        }

        string text = Encoding.ASCII.GetString(rawBytes);
        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        Assert.Equal(1080, functions.Count);
        for (int i = 1051; i < 1080; i++)
        {
            Assert.Contains(functions[i].Signature, text, StringComparison.Ordinal);
        }
    }
}

#nullable enable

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
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class EvaluateExpressionsV14Tests
{
    private static Task<McpMessageDispatcher> StartAsync(McpLimits? limits = null)
        => McpTestSupport.InitializedAsync(new IMcpTool[] { new EvaluateExpressionsTool(limits ?? new McpLimits()) }, limits);

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string argumentsJson, int id = 1)
        => (await McpTestSupport.CallAsync(dispatcher, "sa_evaluate_expressions", argumentsJson, id))!;

    [Fact]
    public async Task V14ExpressionChain_ReturnsCalculatorVersion14AndExpectedValues()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument resp = await CallAsync(dispatcher, """
        {
          "decimalPlaces": 6,
          "arrayVariables": {
            "x": [1, 2, 3, 4, 5],
            "y": [2, 3, 5, 4, 6],
            "cf": [-120000, 39000, 30000, 21000, 37000, 46000],
            "scores": [10, 20, 20, 30]
          },
          "expressions": [
            { "name": "slope", "expression": "ols_slope(y, x)" },
            { "name": "fc6", "expression": "ols_forecast(6, y, x)" },
            { "name": "mirr_v", "expression": "mirr(cf, 0.10, 0.12)" },
            { "name": "ranks", "expression": "arr_rank_eq(scores, 0)" },
            { "name": "p25", "expression": "stat_percentile_exc(0.25, scores)" },
            { "name": "ru", "expression": "round_up(123.451, 2)" },
            { "name": "unix_d", "expression": "date_from_excel(46037)" },
            { "name": "yr", "expression": "date_year(unix_d)" }
          ]
        }
        """);

        Assert.False(McpTestSupport.IsError(resp));
        JsonElement root = McpTestSupport.Structured(resp);
        Assert.Equal(15, root.GetProperty("calculatorVersion").GetInt32());
        Assert.Equal(8, root.GetProperty("okCount").GetInt32());
        Assert.Equal(0, root.GetProperty("errorCount").GetInt32());

        JsonElement results = root.GetProperty("results");
        Assert.Equal(0.9m, results[0].GetProperty("value").GetDecimal());
        Assert.Equal(6.7m, results[1].GetProperty("value").GetDecimal());
        Assert.Equal(0.126094m, results[2].GetProperty("value").GetDecimal());
        Assert.Equal(new decimal[] { 1m, 2m, 2m, 4m }, results[3].GetProperty("values").EnumerateArray().Select(v => v.GetDecimal()).ToArray());
        Assert.Equal(12.5m, results[4].GetProperty("value").GetDecimal());
        Assert.Equal(123.46m, results[5].GetProperty("value").GetDecimal());
        Assert.Equal(20468m, results[6].GetProperty("value").GetDecimal());
        Assert.Equal(2026m, results[7].GetProperty("value").GetDecimal());
    }

    [Theory]
    [InlineData("ols_slope")]
    [InlineData("arr_rank_eq")]
    [InlineData("xl_trimmean")]
    [InlineData("round_up")]
    [InlineData("date_from_excel")]
    public async Task CsvImport_RejectsV14FunctionNamesAsHeaderCollisions(string reservedFunctionName)
    {
        var service = new DslWorkbenchFileService();
        string tempDir = Path.Combine(Path.GetTempPath(), $"sa_v14_csv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string collidingCsv = Path.Combine(tempDir, "colliding_v14.csv");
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

    [Theory]
    [InlineData(false, "[default]")]
    [InlineData(true, "[execution]")]
    public async Task ToolsList_SaEvaluateExpressionsEntryHashRemainsUnchangedAtV14(bool enableExecution, string sectionHeader)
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

        string emptyRoot = Path.Combine(Path.GetTempPath(), $"sa_v14_hash_{Guid.NewGuid():N}");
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

    [Fact]
    public void ToolDocumentation_SaEvaluateExpressionsAndExcelMapping_MeetV14SizeAsciiAndSignatureContracts()
    {
        string repoRoot = TestRepositoryRoot.Find();
        string mainDocPath = Path.Combine(repoRoot, "docs", "MCP", "tools", "sa_evaluate_expressions.md");
        string mappingDocPath = Path.Combine(repoRoot, "docs", "MCP", "tools", "sa_evaluate_expressions_excel_mapping.md");

        byte[] mainBytes = File.ReadAllBytes(mainDocPath);
        Assert.True(mainBytes.Length <= 131_072, $"sa_evaluate_expressions.md is {mainBytes.Length} bytes, exceeding 131,072-byte ceiling.");
        Assert.False(mainBytes.Length >= 3 && mainBytes[0] == 0xEF && mainBytes[1] == 0xBB && mainBytes[2] == 0xBF);
        for (int i = 0; i < mainBytes.Length; i++)
        {
            Assert.NotEqual((byte)'\r', mainBytes[i]);
            Assert.True(mainBytes[i] <= 0x7F, $"Non-ASCII byte 0x{mainBytes[i]:X2} at offset {i} in sa_evaluate_expressions.md.");
        }

        string mainText = Encoding.ASCII.GetString(mainBytes);
        Assert.Contains("calculatorVersion: 15", mainText, StringComparison.Ordinal);
        Assert.Contains("calculatorVersion 12 added 29", mainText, StringComparison.Ordinal);
        Assert.Contains("sa_evaluate_expressions_excel_mapping.md", mainText, StringComparison.Ordinal);

        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        Assert.Equal(1136, functions.Count);
        int bridge = functions.Count(f => f.Name.StartsWith("ind_", StringComparison.Ordinal));
        int native = functions.Count(f => !f.Name.StartsWith("ind_", StringComparison.Ordinal));
        string summary = FormattableString.Invariant($"{functions.Count} total = {native} native + {bridge} ind_* bridge");
        string callable = FormattableString.Invariant($"{functions.Count} total callable = {native} native + {bridge} `ind_*`");

        static bool ContainsOnce(string text, string phrase)
        {
            int first = text.IndexOf(phrase, StringComparison.Ordinal);
            return first >= 0 && (first == 0 || !char.IsAsciiDigit(text[first - 1]))
                && first == text.LastIndexOf(phrase, StringComparison.Ordinal);
        }

        bool HasCatalogSummaries(string text) => ContainsOnce(text, summary) && ContainsOnce(text, callable);
        Assert.True(HasCatalogSummaries(mainText), $"Expected exactly one '{summary}' and one '{callable}'.");
        foreach (string phrase in new[] { summary, callable })
        {
            int digit = mainText.IndexOf(phrase, StringComparison.Ordinal);
            string changed = mainText[..digit] + (mainText[digit] == '9' ? '8' : '9') + mainText[(digit + 1)..];
            Assert.False(HasCatalogSummaries(changed));
            Assert.False(HasCatalogSummaries(mainText + "\n" + phrase));
        }

        for (int i = 1092; i < 1120; i++)
        {
            Assert.Contains(functions[i].Signature, mainText, StringComparison.Ordinal);
        }

        Assert.True(File.Exists(mappingDocPath), "Missing sa_evaluate_expressions_excel_mapping.md.");
        byte[] mapBytes = File.ReadAllBytes(mappingDocPath);
        Assert.False(mapBytes.Length >= 3 && mapBytes[0] == 0xEF && mapBytes[1] == 0xBB && mapBytes[2] == 0xBF);
        for (int i = 0; i < mapBytes.Length; i++)
        {
            Assert.NotEqual((byte)'\r', mapBytes[i]);
            Assert.True(mapBytes[i] <= 0x7F, $"Non-ASCII byte 0x{mapBytes[i]:X2} at offset {i} in sa_evaluate_expressions_excel_mapping.md.");
        }

        string mapText = Encoding.ASCII.GetString(mapBytes);
        Assert.Contains("[0, 0.98]", mapText, StringComparison.Ordinal);
        Assert.Contains("arr_rank_eq", mapText, StringComparison.Ordinal);
        Assert.Contains("MaxArrayLength = 512", mapText, StringComparison.Ordinal);
    }
}

#nullable enable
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
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class EvaluateExpressionsV15Tests
{
    [Fact]
    public async Task SerializedToolReturnsWholeV15PartitionAndStructuredErrors()
    {
        var dispatcher = await McpTestSupport.InitializedAsync(new IMcpTool[] { new EvaluateExpressionsTool(new McpLimits()) });
        var published = ExpressionCalculator.Functions.Skip(1120).Select(f => DslFunctionMetadataCatalog.Entries[f.Name]).ToArray();
        var cases = published.Select((f,i) => new { name = $"v{i}", expression = f.Example }).ToList();
        cases.Add(new { name="bad", expression="stat_shapiro_wilk([1,2,3])" });
        cases.Add(new { name="nested", expression="sum(rob_quantile_reg([1,3,5],[0,1,2],3,1,0.5))" });
        string args = JsonSerializer.Serialize(new { expressions=cases });
        using var result = await McpTestSupport.CallAsync(dispatcher, "sa_evaluate_expressions", args, 17);
        var payload = result!.RootElement.GetProperty("result").GetProperty("structuredContent");
        Assert.Equal(15, payload.GetProperty("calculatorVersion").GetInt32());
        Assert.Equal(17, payload.GetProperty("okCount").GetInt32());
        Assert.Equal(1, payload.GetProperty("errorCount").GetInt32());
        var rows = payload.GetProperty("results");
        for (int i=0; i<16; i++)
            Assert.Equal(published[i].ReturnKind == DslFunctionReturnKind.Array, rows[i].TryGetProperty("values", out _));
        Assert.Equal("DOMAIN_ERROR",rows[16].GetProperty("errorCode").GetString());
        Assert.Equal(3m,rows[17].GetProperty("value").GetDecimal());
    }

    [Fact]
    public async Task AllV15NamesAreReservedCsvHeaders()
    {
        var service = new DslWorkbenchFileService();
        var path = Path.Combine(Path.GetTempPath(), $"sa_v15_csv_{Guid.NewGuid():N}.csv");
        try
        {
            foreach (var fn in ExpressionCalculator.Functions.Skip(1120))
            {
                await File.WriteAllTextAsync(path, $"{fn.Name},price\n100,200\n101,202\n", new UTF8Encoding(false));
                var result = await service.ImportArraysAsync(path, 1048576, CalculatorLimits.Default,
                    new Dictionary<string,int>(StringComparer.Ordinal), CancellationToken.None);
                Assert.False(result.Succeeded, fn.Name);
                Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo,result.FailureKind);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PublicDocsStateContractsAndStayInsideTheirByteLimits()
    {
        string root = Path.Combine(TestRepositoryRoot.Find(),"docs","MCP","tools");
        static string Read(string path, int max)
        {
            byte[] bytes = File.ReadAllBytes(path);
            Assert.InRange(bytes.Length,1,max);
            Assert.All(bytes, b => Assert.True(b < 128 && b != 13));
            return Encoding.ASCII.GetString(bytes);
        }
        var main = Read(Path.Combine(root,"sa_evaluate_expressions.md"),128098);
        var detail = Read(Path.Combine(root,"dsl_v15_advanced_stats.md"),97279);
        Assert.Contains("](dsl_v15_advanced_stats.md)",main);
        foreach (var f in ExpressionCalculator.Functions.Skip(1120)) { Assert.Contains(f.Signature,main); Assert.Contains(f.Signature,detail); }
        foreach (var term in new[]{"[non-causal]","SaQnHybridCorrectionV1","[1,2,3]","Barrodale-Roberts","without refit"})
            Assert.Contains(term,detail);
    }
}

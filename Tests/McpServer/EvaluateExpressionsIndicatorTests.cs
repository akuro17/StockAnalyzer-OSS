using System.Text.Json;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>The <c>ind_*</c> indicator-bridge functions (calculatorVersion 11) through the sa_evaluate_expressions tool, JSON in and out.</summary>
public sealed class EvaluateExpressionsIndicatorTests
{
    private static Task<McpMessageDispatcher> StartAsync()
        => McpTestSupport.InitializedAsync(new IMcpTool[] { new EvaluateExpressionsTool(new McpLimits()) }, new McpLimits());

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string argumentsJson)
        => (await McpTestSupport.CallAsync(dispatcher, "sa_evaluate_expressions", argumentsJson))!;

    private static decimal[] Values(JsonElement result)
        => result.GetProperty("values").EnumerateArray().Select(v => v.GetDecimal()).ToArray();

    [Fact]
    public async Task SmaEmaAndRsiEvaluateEndToEndAndReportTheNewCalculatorVersion()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument response = await CallAsync(dispatcher, """
        {
          "arrayVariables": { "px": [10, 11, 12, 13, 14, 15, 16, 17, 18, 19] },
          "expressions": [
            { "name": "sma3", "expression": "ind_sma(px, -1, 3)" },
            { "name": "ema3", "expression": "ind_ema(px, -1, 3)" },
            { "name": "rsi", "expression": "ind_rsi(px, -1, 3)" },
            { "name": "mask", "expression": "arr_zip_sub(ind_sma(px, 0, 3), ind_sma(px, 1, 3))" },
            { "name": "badPeriod", "expression": "ind_sma(px, 0, 2.5)" }
          ]
        }
        """);

        Assert.False(McpTestSupport.IsError(response));
        JsonElement root = McpTestSupport.Structured(response);
        Assert.Equal(11, root.GetProperty("calculatorVersion").GetInt32());
        Assert.Equal(4, root.GetProperty("okCount").GetInt32());
        Assert.Equal(1, root.GetProperty("errorCount").GetInt32());

        JsonElement results = root.GetProperty("results");
        Assert.Equal(new[] { -1m, -1m, 11m, 12m, 13m, 14m, 15m, 16m, 17m, 18m }, Values(results[0]));
        Assert.Equal(10, Values(results[1]).Length);
        Assert.Equal(-1m, Values(results[1])[0]);
        Assert.Equal(10, Values(results[2]).Length);
        Assert.Equal(new[] { -1m, -1m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m }, Values(results[3]));
        Assert.Equal("DOMAIN_ERROR", results[4].GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task MultiOutputHighLowCloseAndVolumeRowsEvaluateEndToEnd()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument response = await CallAsync(dispatcher, """
        {
          "arrayVariables": {
            "hi": [11, 12, 13, 14, 15, 16, 17, 18, 19, 20],
            "lo": [9, 10, 11, 12, 13, 14, 15, 16, 17, 18],
            "cl": [10, 11, 12, 13, 14, 15, 16, 17, 18, 19],
            "vol": [100, 200, 100, 200, 100, 200, 100, 200, 100, 200],
            "badVol": [100, 200, 100.5, 200, 100, 200, 100, 200, 100, 200]
          },
          "expressions": [
            { "name": "macdMain", "expression": "ind_macd(cl, 0, 3, 5, 2)" },
            { "name": "macdSignal", "expression": "ind_macd(cl, 0, 3, 5, 2, 1)" },
            { "name": "bbUpper", "expression": "ind_bb(cl, 0, 3, 2, 1)" },
            { "name": "atr", "expression": "ind_atr(hi, lo, cl, 0, 3)" },
            { "name": "stochD", "expression": "ind_stoch(hi, lo, cl, 0, 3, 2, 2, 1)" },
            { "name": "adxDi", "expression": "ind_adx(hi, lo, cl, 0, 3, 1)" },
            { "name": "obv", "expression": "ind_obv(cl, vol, 0)" },
            { "name": "badVolume", "expression": "ind_obv(cl, badVol, 0)" },
            { "name": "badOut", "expression": "ind_stoch(hi, lo, cl, 0, 3, 2, 2, 2)" },
            { "name": "tooMany", "expression": "ind_obv(cl, vol, 0, 1)" }
          ]
        }
        """);

        Assert.False(McpTestSupport.IsError(response));
        JsonElement root = McpTestSupport.Structured(response);
        Assert.Equal(7, root.GetProperty("okCount").GetInt32());
        Assert.Equal(3, root.GetProperty("errorCount").GetInt32());

        JsonElement results = root.GetProperty("results");
        for (int i = 0; i < 7; i++)
        {
            Assert.Equal(10, Values(results[i]).Length);
        }

        // OBV: the first bar is 0, then +volume on every rising close.
        Assert.Equal(new[] { 0m, 200m, 300m, 500m, 600m, 800m, 900m, 1100m, 1200m, 1400m }, Values(results[6]));
        Assert.Equal("DOMAIN_ERROR", results[7].GetProperty("errorCode").GetString());
        Assert.Equal("DOMAIN_ERROR", results[8].GetProperty("errorCode").GetString());
        Assert.Equal("WRONG_ARGUMENT_COUNT", results[9].GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task AFunctionNameCannotBeUsedAsAVariableNameWithoutTheOptIn()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument response = await CallAsync(dispatcher, """
        { "variables": { "ind_sma": 1 }, "expressions": [ { "name": "x", "expression": "1" } ] }
        """);

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
    }
}

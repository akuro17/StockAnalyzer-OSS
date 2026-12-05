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

    [Fact]
    public async Task Wave2APureSeriesIndicatorsEvaluateEndToEnd()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument response = await CallAsync(dispatcher, """
        {
          "arrayVariables": {
            "px": [10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34]
          },
          "expressions": [
            { "name": "wmaDefault", "expression": "ind_wma(px, -1)" },
            { "name": "wma3", "expression": "ind_wma(px, -1, 3)" },
            { "name": "dema3", "expression": "ind_dema(px, -1, 3)" },
            { "name": "tema3", "expression": "ind_tema(px, -1, 3)" },
            { "name": "rocDefault", "expression": "ind_roc(px, -1)" },
            { "name": "roc3", "expression": "ind_roc(px, -1, 3)" },
            { "name": "rocBad", "expression": "ind_roc(px, -1, 1001)" }
          ]
        }
        """);

        Assert.False(McpTestSupport.IsError(response));
        JsonElement root = McpTestSupport.Structured(response);
        Assert.Equal(11, root.GetProperty("calculatorVersion").GetInt32());
        Assert.Equal(6, root.GetProperty("okCount").GetInt32());
        Assert.Equal(1, root.GetProperty("errorCount").GetInt32());

        JsonElement results = root.GetProperty("results");
        decimal[] wmaDefault = Values(results[0]);
        Assert.Equal(25, wmaDefault.Length);
        Assert.Equal(-1m, wmaDefault[18]);
        Assert.NotEqual(-1m, wmaDefault[19]);

        decimal[] wma3 = Values(results[1]);
        Assert.Equal(-1m, wma3[0]);
        Assert.Equal(-1m, wma3[1]);
        // (1*10 + 2*11 + 3*12) / 6 = 68 / 6
        Assert.Equal(68m / 6m, wma3[2]);

        decimal[] dema3 = Values(results[2]);
        Assert.Equal(-1m, dema3[3]);
        Assert.NotEqual(-1m, dema3[4]);

        decimal[] tema3 = Values(results[3]);
        Assert.Equal(-1m, tema3[5]);
        Assert.NotEqual(-1m, tema3[6]);

        decimal[] rocDefault = Values(results[4]);
        Assert.Equal(-1m, rocDefault[11]);
        Assert.Equal(((22m - 10m) / 10m) * 100m, rocDefault[12]);

        decimal[] roc3 = Values(results[5]);
        Assert.Equal(-1m, roc3[2]);
        Assert.Equal(((13m - 10m) / 10m) * 100m, roc3[3]);

        Assert.Equal("DOMAIN_ERROR", results[6].GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Wave2BMomentumOscillatorsAndNatrEvaluateEndToEnd()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument response = await CallAsync(dispatcher, """
        {
          "arrayVariables": {
            "hi": [11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30],
            "lo": [9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28],
            "cl": [10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29],
            "badHi": [9, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30],
            "badLo": [11, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28]
          },
          "expressions": [
            { "name": "momDefault", "expression": "ind_mom(cl, -1)" },
            { "name": "mom3", "expression": "ind_mom(cl, -1, 3)" },
            { "name": "cciDefault", "expression": "ind_cci(hi, lo, cl, -1)" },
            { "name": "willrDefault", "expression": "ind_willr(hi, lo, cl, -1)" },
            { "name": "natrDefault", "expression": "ind_natr(hi, lo, cl, -1)" },
            { "name": "natr3", "expression": "ind_natr(hi, lo, cl, -1, 3)" },
            { "name": "badHlc", "expression": "ind_cci(badHi, badLo, cl, -1, 3)" }
          ]
        }
        """);

        Assert.False(McpTestSupport.IsError(response));
        JsonElement root = McpTestSupport.Structured(response);
        Assert.Equal(11, root.GetProperty("calculatorVersion").GetInt32());
        Assert.Equal(6, root.GetProperty("okCount").GetInt32());
        Assert.Equal(1, root.GetProperty("errorCount").GetInt32());

        JsonElement results = root.GetProperty("results");
        decimal[] momDefault = Values(results[0]);
        Assert.Equal(-1m, momDefault[9]);
        Assert.Equal(10m, momDefault[10]);

        decimal[] mom3 = Values(results[1]);
        Assert.Equal(-1m, mom3[2]);
        Assert.Equal(3m, mom3[3]);

        // Screener/engine default period = 20 for CCI (first valid at index 19) and 14 for Williams %R (first valid at index 13).
        decimal[] cciDefault = Values(results[2]);
        Assert.Equal(-1m, cciDefault[18]);
        Assert.NotEqual(-1m, cciDefault[19]);

        decimal[] willrDefault = Values(results[3]);
        Assert.Equal(-1m, willrDefault[12]);
        Assert.NotEqual(-1m, willrDefault[13]);

        // NATR Screener default period = 14 (first valid at index 14).
        decimal[] natrDefault = Values(results[4]);
        Assert.Equal(-1m, natrDefault[13]);
        Assert.True(natrDefault[14] > 0m);

        decimal[] natr3 = Values(results[5]);
        Assert.Equal(-1m, natr3[2]);
        Assert.True(natr3[3] > 0m);

        Assert.Equal("DOMAIN_ERROR", results[6].GetProperty("errorCode").GetString());
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Settings;
using System.Text;
using System.Text.Json.Nodes;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class ProjectPricePathToolTests : IDisposable
{
    private const int Days = 80;
    private const string Symbol = "PROJTEST";

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(Days, "msft", "projtest");
    private readonly List<McpServerRuntime> _runtimes = new();

    private readonly List<decimal> _closes = Enumerable.Range(0, Days)
        .Select(i => 100m + (i * 0.5m) + (decimal)(Math.Sin(2.0 * Math.PI * i / 12.0) * 5.0))
        .ToList();

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public ProjectPricePathToolTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, Symbol, _closes);
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
    }

    private async Task<McpMessageDispatcher> StartAsync()
    {
        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };

        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string extra = "", string symbol = Symbol, string timeFrame = "D1")
        => (await McpTestSupport.CallAsync(dispatcher, "sa_project_price_path", $"{{\"symbol\":\"{symbol}\",\"timeFrame\":\"{timeFrame}\"{extra}}}"))!;

    private static JsonElement Result(JsonDocument response)
    {
        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        return McpTestSupport.Structured(response);
    }

    private static string ErrorCode(JsonDocument response)
    {
        Assert.True(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        return McpTestSupport.ErrorCodeOf(response);
    }

    [Fact]
    public async Task ProjectPricePath_Arima_MatchesDirectAnalysis()
    {
        var dispatcher = await StartAsync();
        JsonElement result = Result(await CallAsync(dispatcher, ",\"method\":\"Arima\",\"horizonBars\":10"));

        Assert.Equal(Symbol, result.GetProperty("symbol").GetString());
        Assert.Equal("D1", result.GetProperty("timeFrame").GetString());
        Assert.Equal("Arima", result.GetProperty("method").GetString());
        Assert.Equal(10, result.GetProperty("horizonBars").GetInt32());
        Assert.Equal(McpDisclaimerConstants.ResearchNotAdvice, result.GetProperty("disclaimer").GetString());
        Assert.False(result.GetProperty("isEmpty").GetBoolean());

        var path = result.GetProperty("projectedPath");
        Assert.Equal(10, path.GetArrayLength());

        // Direct call
        var startDate = new DateTime(2024, 1, 1);
        var coreCandles = _closes.Select((c, i) => new CoreCandleData(startDate.AddDays(i), c - 0.2m, c + 0.5m, c - 0.5m, c, 1000)).ToList();
        var expected = ArimaProjectionAnalysis.CalculateProjection(
            coreCandles, 0, coreCandles.Count - 1,
            p: 1, d: 1, q: 1, futureSteps: 10, priceSource: PriceType.Close,
            timeframeSpan: TimeSpan.FromDays(1), showConfidenceBand: true, confidenceMultiplier: 2.0m);

        for (int k = 0; k < 10; k++)
        {
            var pt = path[k];
            Assert.Equal(k + 1, pt.GetProperty("barOffset").GetInt32());
            Assert.Equal(expected.ProjectedPoints[k + 1].Y, pt.GetProperty("value").GetDouble(), precision: 6);
            Assert.Equal(expected.LowerBandPoints[k + 1].Y, pt.GetProperty("lower").GetDouble(), precision: 6);
            Assert.Equal(expected.UpperBandPoints[k + 1].Y, pt.GetProperty("upper").GetDouble(), precision: 6);
        }
    }

    [Theory]
    [InlineData("Fft")]
    [InlineData("Ssa")]
    [InlineData("Hmm")]
    public async Task ProjectPricePath_AllMethods_SucceedAndContainDisclaimer(string method)
    {
        var dispatcher = await StartAsync();
        JsonElement result = Result(await CallAsync(dispatcher, $",\"method\":\"{method}\",\"horizonBars\":5"));

        Assert.Equal(method, result.GetProperty("method").GetString());
        Assert.Equal(McpDisclaimerConstants.ResearchNotAdvice, result.GetProperty("disclaimer").GetString());
        Assert.False(result.GetProperty("isEmpty").GetBoolean());

        var path = result.GetProperty("projectedPath");
        Assert.Equal(5, path.GetArrayLength());
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(i + 1, path[i].GetProperty("barOffset").GetInt32());
            Assert.True(path[i].TryGetProperty("value", out _));
            Assert.True(path[i].TryGetProperty("lower", out _));
            Assert.True(path[i].TryGetProperty("upper", out _));
        }
    }

    [Fact]
    public async Task ProjectPricePath_AsOfInvariance_MutationAfterEndDate_DoesNotAlterOutput()
    {
        var dispatcher1 = await StartAsync();
        // Day 50 cutoff: 2024-01-01 + 49 days = 2024-02-19
        string endDateStr = "2024-02-19";

        JsonElement res1 = Result(await CallAsync(dispatcher1, $",\"method\":\"Arima\",\"horizonBars\":10,\"endDate\":\"{endDateStr}\""));

        // Mutate closes after day 50 dramatically
        var mutatedCloses = new List<decimal>(_closes);
        for (int i = 50; i < Days; i++)
        {
            mutatedCloses[i] = 99999m;
        }
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, Symbol, mutatedCloses);

        var dispatcher2 = await StartAsync();
        JsonElement res2 = Result(await CallAsync(dispatcher2, $",\"method\":\"Arima\",\"horizonBars\":10,\"endDate\":\"{endDateStr}\""));

        Assert.Equal(res1.ToString(), res2.ToString());
    }

    [Fact]
    public async Task ProjectPricePath_Validation()
    {
        var dispatcher = await StartAsync();

        // Unknown method
        string errMethod = ErrorCode(await CallAsync(dispatcher, ",\"method\":\"Unknown\""));
        Assert.Equal("INVALID_ARGUMENT", errMethod);

        // Missing method
        string errNoMethod = ErrorCode(await CallAsync(dispatcher, ""));
        Assert.Equal("INVALID_ARGUMENT", errNoMethod);

        // Horizon over limit (MaxProjectionBars is 100)
        string errHorizon = ErrorCode(await CallAsync(dispatcher, ",\"method\":\"Arima\",\"horizonBars\":101"));
        Assert.Equal("LIMIT_EXCEEDED", errHorizon);

        // arimaP out of range
        string errP = ErrorCode(await CallAsync(dispatcher, ",\"method\":\"Arima\",\"arimaP\":10"));
        Assert.Equal("INVALID_ARGUMENT", errP);

        // hmmStates out of range (states must be 2..3)
        string errHmm4 = ErrorCode(await CallAsync(dispatcher, ",\"method\":\"Hmm\",\"hmmStates\":4"));
        Assert.Equal("INVALID_ARGUMENT", errHmm4);

        // 64-bit integer overflow on arimaP
        string errOverflow = ErrorCode(await CallAsync(dispatcher, ",\"method\":\"Arima\",\"arimaP\":4294967320"));
        Assert.Equal("INVALID_ARGUMENT", errOverflow);
    }

    [Fact]
    public async Task ProjectPricePath_ArimaPZero_Succeeds()
    {
        var dispatcher = await StartAsync();
        JsonElement result = Result(await CallAsync(dispatcher, ",\"method\":\"Arima\",\"horizonBars\":5,\"arimaP\":0"));

        Assert.Equal("Arima", result.GetProperty("method").GetString());
        Assert.False(result.GetProperty("isEmpty").GetBoolean());
        Assert.Equal(5, result.GetProperty("projectedPath").GetArrayLength());
    }

    private sealed class ProjectionGateway : EmptyReadOnlyStockAnalyzerGateway
    {
        internal readonly decimal[] Closes;
        internal int TickerCalls;
        internal readonly List<(TimeFrame Frame, DateOnly? End, int Count)> Loads = new();
        internal TaskCompletionSource? LoadStarted;
        internal ProjectionGateway(decimal[] closes) => Closes = closes;
        public override Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
        {
            TickerCalls++;
            return Task.FromResult<IReadOnlyList<string>>(new[] { "PROJTEST" });
        }
        public override Task<IReadOnlyList<CandleData>> GetCandlesAsync(string symbol, TimeFrame frame, int count, CancellationToken cancellationToken = default)
            => Load(frame, null, count, cancellationToken);
        public override Task<IReadOnlyList<CandleData>> GetCandlesUpToAsync(string symbol, TimeFrame frame, DateOnly endDate, int count, CancellationToken cancellationToken = default)
            => Load(frame, endDate, count, cancellationToken);
        private async Task<IReadOnlyList<CandleData>> Load(TimeFrame frame, DateOnly? end, int count, CancellationToken ct)
        {
            Loads.Add((frame, end, count));
            if (LoadStarted is { } started)
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            var start = new DateTime(2000,1,3);
            return Closes.TakeLast(count).Select((x,i) => new CandleData(
                frame == TimeFrame.MN1 ? new DateTime(2000,1,1).AddMonths(i) : start.AddDays(frame == TimeFrame.W1 ? i*7 : i),
                x, x, x, x, 1000)).ToArray();
        }
    }

    private static decimal[] Samples(int n) => Enumerable.Range(0,n).Select(i => 100m + i*.01m + (decimal)Math.Sin(i*.4)).ToArray();

    [Theory]
    [InlineData("Arima")]
    [InlineData("Fft")]
    [InlineData("Ssa")]
    [InlineData("Hmm")]
    [InlineData("Kalman")]
    public async Task ProofD_ProjectPricePath_EmptyAndNonemptySchemaAndTruth(string method)
    {
        foreach (int n in new[] { 1, 80 })
        {
            var g = new ProjectionGateway(Samples(n));
            var tool = new ProjectPricePathTool(g,new SymbolResolver(g),new McpLimits());
            using var req = JsonDocument.Parse(JsonSerializer.Serialize(new { symbol = Symbol, timeFrame = "D1", method, horizonBars = 3 }));
            using var output = JsonDocument.Parse(await tool.InvokeAsync(req.RootElement,CancellationToken.None));
            using var schema = JsonDocument.Parse(tool.OutputSchemaJson);
            var result = output.RootElement;
            McpOutputSchemaTests.AssertConformsToSchema(schema.RootElement,result,"$");
            var d = result.GetProperty("diagnostics");
            Assert.True(d.GetProperty("isCausal").GetBoolean());
            Assert.Equal(!d.GetProperty("isWarmup").GetBoolean() && !d.GetProperty("isDegenerate").GetBoolean(), d.GetProperty("isValid").GetBoolean());
            Assert.False(d.GetProperty("isConverged").GetBoolean() && !d.GetProperty("isValid").GetBoolean());
            Assert.Equal(n == 1,result.GetProperty("isEmpty").GetBoolean());
            Assert.Equal(n == 1 ? 0 : 3,result.GetProperty("projectedPath").GetArrayLength());
            Assert.Equal(method == "Kalman",d.TryGetProperty("sampleCount",out _));
            Assert.Equal(method == "Ssa",d.TryGetProperty("effectiveRank",out _));
            if (method == "Kalman")
            {
                Assert.Equal(n,d.GetProperty("sampleCount").GetInt32());
                if (n == 1) Assert.Equal(JsonValueKind.Null,d.GetProperty("terminalPosition").ValueKind);
                else
                {
                    var direct = KalmanProjectionAnalysis.CalculateProjection(g.Closes,3,KalmanProjectionAnalysis.DefaultProcessNoise,KalmanProjectionAnalysis.DefaultMeasurementNoise,2m);
                    for (int i=0;i<3;i++)
                    {
                        var actual=result.GetProperty("projectedPath")[i];
                        Assert.Equal(direct.Steps[i].StepOffset,actual.GetProperty("barOffset").GetInt32());
                        Assert.Equal(direct.Steps[i].ProjectedPrice,actual.GetProperty("value").GetDecimal());
                        Assert.Equal(direct.Steps[i].UpperBand,actual.GetProperty("upper").GetDecimal());
                        Assert.Equal(direct.Steps[i].LowerBand,actual.GetProperty("lower").GetDecimal());
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("Kalman")]
    [InlineData("Ssa")]
    [InlineData("Fft")]
    [InlineData("Hmm")]
    public async Task T10_AsOfFutureMutationDoesNotChangeProjection(string method)
    {
        string extra = $",\"method\":\"{method}\",\"horizonBars\":5,\"endDate\":\"2024-02-19\"";
        if (method == "Ssa") extra += ",\"ssaForecastMode\":\"Recurrent\"";
        var dispatcher1 = await StartAsync();
        var before = Result(await CallAsync(dispatcher1, extra));
        var mutated = _closes.Select((v,i)=>i<50?v:99999m).ToArray();
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, Symbol, mutated);
        var dispatcher2 = await StartAsync();
        var after = Result(await CallAsync(dispatcher2, extra));
        Assert.Equal(before.GetRawText(),after.GetRawText());
    }

    [Fact]
    public async Task T10_KalmanNoiseDecimalBoundaryAndOverflow()
    {
        var g=new ProjectionGateway(Samples(80));
        var tool=new ProjectPricePathTool(g,new SymbolResolver(g),new McpLimits());
        var dispatcher=await McpTestSupport.InitializedAsync(new[]{tool});
        const string prefix="{\"symbol\":\"PROJTEST\",\"timeFrame\":\"D1\",\"method\":\"Kalman\",\"horizonBars\":5";
        foreach(string value in new[]{"0.000001","1e100"})
        {
            using var error=(await McpTestSupport.CallAsync(dispatcher,tool.Name,prefix+$",\"kalmanProcessNoise\":{value}"+"}"))!;
            Assert.Equal("INVALID_ARGUMENT",McpTestSupport.ErrorCodeOf(error));
        }
        using var ok=(await McpTestSupport.CallAsync(dispatcher,tool.Name,prefix+",\"kalmanProcessNoise\":0.00001,\"kalmanMeasurementNoise\":0.00001}"))!;
        var result=Result(ok);
        var direct=KalmanProjectionAnalysis.CalculateProjection(g.Closes,5,0.00001m,0.00001m,2m);
        Assert.Equal(direct.Steps[0].ProjectedPrice,result.GetProperty("projectedPath")[0].GetProperty("value").GetDecimal());
        using var overflow=(await McpTestSupport.CallAsync(dispatcher,tool.Name,prefix+",\"kalmanProcessNoise\":1e28}"))!;
        var refused=Result(overflow);
        Assert.True(refused.GetProperty("isEmpty").GetBoolean());
        Assert.Equal("PROJECTION_UNAVAILABLE",refused.GetProperty("reasonCode").GetString());
        Assert.Empty(refused.GetProperty("projectedPath").EnumerateArray());
        Assert.Equal(JsonValueKind.Null,refused.GetProperty("diagnostics").GetProperty("terminalPosition").ValueKind);
    }

    [Fact]
    public async Task KalmanContractDecimalsStayInvariantInFrenchCulture()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var gateway = new ProjectionGateway(Samples(Days));
            var tool = new ProjectPricePathTool(gateway, new SymbolResolver(gateway), new McpLimits());
            using var schema = JsonDocument.Parse(tool.InputSchemaJson);
            var props = schema.RootElement.GetProperty("properties");
            var dispatcher = await McpTestSupport.InitializedAsync(new[] { tool });
            foreach (var (name, description) in new[] {
                ("kalmanProcessNoise", "Kalman Q; default 0.01."), ("kalmanMeasurementNoise", "Kalman R; default 0.1.") })
            {
                Assert.Equal(description, props.GetProperty(name).GetProperty("description").GetString());
                Assert.Equal(KalmanProjectionAnalysis.MinNoise, props.GetProperty(name).GetProperty("minimum").GetDecimal());
                using var response = await CallAsync(dispatcher, $",\"method\":\"Kalman\",\"{name}\":0.000001");
                Assert.Equal("INVALID_ARGUMENT", ErrorCode(response));
                var error = McpTestSupport.Structured(response);
                Assert.Equal(name, error.GetProperty("param").GetString());
                Assert.Equal($"{name} must be at least 0.00001.", error.GetProperty("message").GetString());
            }
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SsaSchemaAndSemanticErrorsHaveTheSamePrecedenceThroughBothRoutes(bool proxy)
    {
        var gateway = new ProjectionGateway(Samples(Days));
        var limits = new McpLimits();
        var tool = new ProjectPricePathTool(gateway, new SymbolResolver(gateway), limits);
        var relay = new InvokeToolProxyTool();
        var registry = new McpToolRegistry(proxy ? new IMcpTool[] { relay } : new IMcpTool[] { tool },
            new IMcpTool[] { tool, relay });
        var log = new LogSink(TextWriter.Null);
        using var executor = new ToolExecutor(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), log,
            registry: registry, progressiveDiscovery: proxy);
        var dispatcher = new McpMessageDispatcher(log, registry, executor);
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        async Task<JsonDocument> Invoke(string symbol, string frame, string fields)
        {
            string args = $$"""{"symbol":"{{symbol}}","timeFrame":"{{frame}}","method":"Ssa",{{fields}}}""";
            if (proxy) args = $$"""{"toolName":"{{tool.Name}}","arguments":{{args}}}""";
            return (await McpTestSupport.CallAsync(dispatcher, proxy ? relay.Name : tool.Name, args))!;
        }
        async Task Reject(string symbol, string frame, string fields, string code, string param)
        {
            using var response = await Invoke(symbol, frame, fields);
            Assert.Equal(code, ErrorCode(response));
            Assert.Equal((proxy ? "arguments." : "") + param, McpTestSupport.Structured(response).GetProperty("param").GetString());
        }

        const string invalid = "INVALID_ARGUMENT", limit = "LIMIT_EXCEEDED";
        const string mode = "\"ssaForecastMode\":\"Recurrent\",";
        const string cap = "\"lookbackBars\":2501";
        await Reject(" ", "D1", mode + cap + ",\"ssaEmbeddingDimension\":3.5", invalid, "ssaEmbeddingDimension");
        await Reject("UNLISTED", "D1", mode + cap + ",\"horizonBars\":\"20\"", invalid, "horizonBars");
        await Reject(Symbol, "D1", cap + ",\"ssaForecastMode\":\"BAD\"", invalid, "ssaForecastMode");
        await Reject(" ", "D1", mode + cap + ",\"ssaEmbeddingDimension\":257", invalid, "symbol");
        await Reject(Symbol, "H1", mode + cap, "UNSUPPORTED_TIMEFRAME", "timeFrame");
        await Reject(Symbol, "D1", mode + cap + ",\"endDate\":\"not-a-date\"", invalid, "endDate");
        await Reject("UNLISTED", "D1", mode + cap + ",\"horizonBars\":101,\"ssaEmbeddingDimension\":257", limit, "lookbackBars");
        await Reject(Symbol, "D1", mode + "\"horizonBars\":101,\"ssaEmbeddingDimension\":257", limit, "horizonBars");
        await Reject(Symbol, "D1", mode + "\"ssaEmbeddingDimension\":257", limit, "ssaEmbeddingDimension");
        await Reject(Symbol, "D1", cap + ",\"ssaForecastMode\":null", limit, "lookbackBars");
        await Reject(Symbol, "D1", "\"ssaForecastMode\":null", invalid, "ssaForecastMode");
        await Reject(Symbol, "D1", "\"ssaDetrendMode\":null", invalid, "ssaDetrendMode");
        Assert.Equal(0, gateway.TickerCalls);
        Assert.Empty(gateway.Loads);

        await Reject("UNLISTED", "D1", "\"lookbackBars\":10001,\"horizonBars\":0", "SYMBOL_NOT_FOUND", "symbol");
        Assert.True(gateway.TickerCalls > 0);
        Assert.Empty(gateway.Loads);
        using var omitted = await Invoke(Symbol, "D1", mode + "\"lookbackBars\":80");
        using var nullable = await Invoke(Symbol, "D1", mode + "\"lookbackBars\":80,\"horizonBars\":null,\"ssaEmbeddingDimension\":null");
        Assert.Equal(Result(omitted).GetRawText(), Result(nullable).GetRawText());
    }

    [Fact]
    public void T10_FlatPopulationVarianceExactBoundary()
    {
        Assert.True(ArimaMath.IsFlatProjectionWindow(new[] {1m,1.000002m}));
        Assert.False(ArimaMath.IsFlatProjectionWindow(new[] {1m,1.000003m}));
        Assert.True(ArimaMath.IsFlatProjectionWindow(new[] {decimal.MaxValue,decimal.MaxValue}));
        Assert.False(ArimaMath.IsFlatProjectionWindow(new[] {decimal.MinValue,decimal.MaxValue}));
        Assert.False(ArimaMath.IsFlatProjectionWindow(Array.Empty<decimal>()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OmittedLookbackUsesTheModeSpecificLimit(bool bounded)
    {
        const int configured = 3200;
        const int boundedLimit = 2500;
        var gateway = new ProjectionGateway(Samples(80));
        var tool = new ProjectPricePathTool(gateway, new SymbolResolver(gateway), new McpLimits { MaxCandlesPerRequest = configured });
        using var schema = JsonDocument.Parse(tool.InputSchemaJson);
        var lookback = schema.RootElement.GetProperty("properties").GetProperty("lookbackBars");
        Assert.False(lookback.TryGetProperty("default", out _));
        Assert.Contains($"Default/max {configured}; bounded SSA default/max {boundedLimit}", lookback.GetProperty("description").GetString());
        var request = new JsonObject { ["symbol"] = Symbol, ["timeFrame"] = "D1", ["method"] = "Ssa", ["horizonBars"] = 1 };
        if (bounded) request["ssaForecastMode"] = "Recurrent";
        async Task<string> Invoke()
        {
            using var args = JsonDocument.Parse(request.ToJsonString());
            return await tool.InvokeAsync(args.RootElement, CancellationToken.None);
        }
        string omitted = await Invoke();
        Assert.Equal(bounded ? boundedLimit + 1 : configured, Assert.Single(gateway.Loads).Count);
        request["lookbackBars"] = bounded ? boundedLimit : configured;
        Assert.Equal(omitted, await Invoke());
        Assert.Equal(bounded ? boundedLimit : configured, gateway.Loads.Last().Count);
    }

    [Theory]
    [InlineData(2000, 2000, false)]
    [InlineData(2500, 2500, false)]
    [InlineData(2501, 2501, true)]
    [InlineData(10000, 2501, true)]
    public async Task T10_BoundedProbeAndProfiles(int m, int load, bool trunc)
    {
        var g = new ProjectionGateway(Samples(3000));
        var tool = new ProjectPricePathTool(g,new SymbolResolver(g),new McpLimits {MaxCandlesPerRequest=m});
        foreach (string frame in new[] {"D1","W1","MN1"})
        foreach (bool hasEnd in new[]{false,true})
        {
            var args=JsonNode.Parse($$"""{"symbol":"PROJTEST","timeFrame":"{{frame}}","method":"Ssa","ssaDetrendMode":"None","horizonBars":1}""")!.AsObject();
            if(hasEnd)args["endDate"]="2025-01-01";
            using var doc=JsonDocument.Parse(args.ToJsonString());
            Assert.True(tool.ResolveEffectiveIsHeavy(doc.RootElement));
            using var result=JsonDocument.Parse(await tool.InvokeAsync(doc.RootElement,CancellationToken.None));
            Assert.Equal((Enum.Parse<TimeFrame>(frame),hasEnd ? new DateOnly(2025,1,1) : (DateOnly?)null,load),g.Loads.Last());
            Assert.Equal(trunc,result.RootElement.GetProperty("diagnostics").GetProperty("truncated").GetBoolean());
        }
        foreach(var pair in new[]{(L:128,B:1000,Heavy:false),(L:129,B:1000,Heavy:true),(L:128,B:1001,Heavy:true)})
        {
            using var parsed = JsonDocument.Parse($$"""{"symbol":"PROJTEST","timeFrame":"D1","method":"Ssa","ssaEmbeddingDimension":{{pair.L}},"lookbackBars":{{pair.B}}}""");
            Assert.Equal(pair.Heavy,tool.ResolveEffectiveIsHeavy(parsed.RootElement));
        }
    }

    [Theory]
    [InlineData(2499,false)]
    [InlineData(2500,false)]
    [InlineData(2501,true)]
    public async Task T10_ProbeReturnedCountAndExplicitLookback(int n, bool expected)
    {
        var g = new ProjectionGateway(Samples(n));
        var tool = new ProjectPricePathTool(g,new SymbolResolver(g),new McpLimits());
        foreach(bool explicitly in new[]{false,true})
        {
            using var args=JsonDocument.Parse("{\"symbol\":\"PROJTEST\",\"timeFrame\":\"D1\",\"method\":\"Ssa\",\"ssaForecastMode\":\"Recurrent\",\"horizonBars\":1"+(explicitly?",\"lookbackBars\":2500":"")+"}");
            using var result=JsonDocument.Parse(await tool.InvokeAsync(args.RootElement,CancellationToken.None));
            Assert.Equal(explicitly?2500:2501,g.Loads.Last().Count);
            Assert.Equal(!explicitly&&expected,result.RootElement.GetProperty("diagnostics").GetProperty("truncated").GetBoolean());
        }
    }

    [Theory]
    [InlineData("\"ssaEmbeddingDimension\":257","LIMIT_EXCEEDED","ssaEmbeddingDimension")]
    [InlineData("\"ssaEmbeddingDimension\":300","LIMIT_EXCEEDED","ssaEmbeddingDimension")]
    [InlineData("\"ssaDetrendMode\":null","INVALID_ARGUMENT","ssaDetrendMode")]
    [InlineData("\"ssaForecastMode\":\"Vector\",\"lookbackBars\":2501,\"horizonBars\":101","LIMIT_EXCEEDED","lookbackBars")]
    [InlineData("\"ssaEmbeddingDimension\":2.5","INVALID_ARGUMENT","ssaEmbeddingDimension")]
    public async Task T10_InvalidBoundedCallsAreLightAndFailBeforeDataIo(string additional,string code,string param)
    {
        var g=new ProjectionGateway(Samples(3000));
        var tool=new ProjectPricePathTool(g,new SymbolResolver(g),new McpLimits());
        string args="{\"symbol\":\"MISSING\",\"timeFrame\":\"D1\",\"method\":\"Ssa\","+additional+"}";
        using var d=JsonDocument.Parse(args);
        Assert.False(tool.ResolveEffectiveIsHeavy(d.RootElement));
        var dispatcher=await McpTestSupport.InitializedAsync(new[]{tool});
        using var response=(await McpTestSupport.CallAsync(dispatcher,tool.Name,args))!;
        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(code,McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(param,McpTestSupport.Structured(response).GetProperty("param").GetString());
        Assert.Equal(0,g.TickerCalls);
        Assert.Empty(g.Loads);
    }

    [Fact]
    public async Task T10_DefaultModesMatchLegacyAndAllSixModePairs()
    {
        var g=new ProjectionGateway(Samples(240));
        var tool=new ProjectPricePathTool(g,new SymbolResolver(g),new McpLimits());
        string baseArgs="{\"symbol\":\"PROJTEST\",\"timeFrame\":\"D1\",\"method\":\"Ssa\",\"ssaEmbeddingDimension\":100,\"lookbackBars\":240,\"horizonBars\":2";
        using var oldArgs=JsonDocument.Parse(baseArgs+"}");
        using var oldResult=JsonDocument.Parse(await tool.InvokeAsync(oldArgs.RootElement,CancellationToken.None));
        foreach(var d in Enum.GetNames<SsaDetrendMode>())
        foreach(var f in Enum.GetNames<SsaForecastMode>())
        {
            using var args=JsonDocument.Parse(baseArgs+$",\"ssaDetrendMode\":\"{d}\",\"ssaForecastMode\":\"{f}\""+"}");
            using var result=JsonDocument.Parse(await tool.InvokeAsync(args.RootElement,CancellationToken.None));
            if(d=="LeastSquaresLinear"&&f=="Recurrent")
                Assert.Equal(oldResult.RootElement.GetProperty("projectedPath").GetRawText(),result.RootElement.GetProperty("projectedPath").GetRawText());
            Assert.False(result.RootElement.GetProperty("diagnostics").GetProperty("fallbackUsed").GetBoolean());
        }
    }

    private sealed class ObservedProjection(ProjectPricePathTool inner) : IMcpTool, IDynamicExecutionProfileTool
    {
        internal readonly TaskCompletionSource Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => inner.Name;
        public string Description => inner.Description;
        public string InputSchemaJson => inner.InputSchemaJson;
        public string OutputSchemaJson => inner.OutputSchemaJson;
        public bool IsHeavy => inner.IsHeavy;
        public bool ResolveEffectiveIsHeavy(JsonElement arguments) => inner.ResolveEffectiveIsHeavy(arguments);
        public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            try { return await inner.InvokeAsync(arguments, cancellationToken); }
            finally { Completed.TrySetResult(); }
        }
    }

    [Fact]
    public async Task T10_ProtocolCancellationCooperativeThenRetry()
    {
        var g=new ProjectionGateway(Samples(2500)) { LoadStarted=new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var limits=new McpLimits();
        var tool=new ObservedProjection(new ProjectPricePathTool(g,new SymbolResolver(g),limits));
        var log=new LogSink(TextWriter.Null);
        using var executor=new ToolExecutor(limits,new ErrorMessageSanitizer(Array.Empty<string?>()),log);
        var dispatcher=new McpMessageDispatcher(log,new McpToolRegistry(new[]{tool}),executor);
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage,CancellationToken.None);
        const string args="""{"symbol":"PROJTEST","timeFrame":"D1","method":"Ssa","ssaEmbeddingDimension":129,"lookbackBars":1250,"horizonBars":1}""";
        var running=dispatcher.DispatchAsync(McpTestSupport.CallMessage(501,tool.Name,args),CancellationToken.None);
        await g.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":501}}""",CancellationToken.None));
        Assert.Null(await running.WaitAsync(TimeSpan.FromSeconds(10)));
        int instantaneous = executor.AbandonedCallCount;
        _output.WriteLine($"Abandoned at cancellation response: {instantaneous}");
        Assert.InRange(instantaneous, 0, 1);
        await tool.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        g.LoadStarted=null;
        // Acquiring the same exclusive turn proves the cancelled worker's cleanup has released it.
        using var retry=(await McpTestSupport.CallAsync(dispatcher,tool.Name,args,502))!;
        Assert.False(McpTestSupport.IsError(retry));
        _output.WriteLine($"Abandoned after observed worker completion and exclusive retry: {executor.AbandonedCallCount}");
        Assert.Equal(0,executor.AbandonedCallCount);
    }

    [Theory]
    [InlineData(McpResponseFormat.Dual)]
    [InlineData(McpResponseFormat.TextOnly)]
    public async Task T10_StrictUtf8BudgetExactAndOneByteOver(McpResponseFormat format)
    {
        var g=new ProjectionGateway(Samples(80));
        var tool=new ProjectPricePathTool(g,new SymbolResolver(g),new McpLimits());
        const string args="""{"symbol":"PROJTEST","timeFrame":"D1","method":"Kalman","horizonBars":3}""";
        using var doc=JsonDocument.Parse(args);
        string result=await tool.InvokeAsync(doc.RootElement,CancellationToken.None);
        string payload=result;
        var fake=new FakeTool("sa_budget_projection",(_,_)=>Task.FromResult(payload));
        async Task<(bool Error,int Bytes)> Call(int tokens)
        {
            var limits=new McpLimits {MaxResponseTokens=tokens};
            var log=new LogSink(TextWriter.Null);
            using var executor=new ToolExecutor(limits,new ErrorMessageSanitizer(Array.Empty<string?>()),log,responseFormat:format);
            var dispatcher=new McpMessageDispatcher(log,new McpToolRegistry(new[]{fake}),executor);
            await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage,CancellationToken.None);
            using var r=(await McpTestSupport.CallAsync(dispatcher,fake.Name))!;
            var response=McpTestSupport.Result(r);
            return (response.GetProperty("isError").GetBoolean(),Encoding.UTF8.GetByteCount(response.GetRawText()));
        }
        int budget=McpResponseTokenLimits.RecommendedStrict*4;
        foreach(int target in new[]{budget,budget+1})
        {
            int costPerAscii=format==McpResponseFormat.Dual?2:1;
            bool found=false;
            foreach(string unicode in new[]{"","\u6F22"})
            {
                string Make(int count)=>result[..^1]+",\"notes\":[\""+unicode+new string('a',count)+"\"]}";
                payload=Make(0);
                int baseline=(await Call(McpResponseTokenLimits.Default)).Bytes;
                int ascii=(target-baseline)/costPerAscii;
                if(ascii<0)continue;
                payload=Make(ascii);
                var actual=await Call(McpResponseTokenLimits.Default);
                if(actual.Bytes!=target)continue;
                found=true;
                var strict=await Call(McpResponseTokenLimits.RecommendedStrict);
                Assert.Equal(target>budget,strict.Error);
                Assert.True((await Call(McpResponseTokenLimits.Minimum)).Error);
                break;
            }
            Assert.True(found,$"Could not construct exact {target} UTF-8 bytes");
        }
    }
}

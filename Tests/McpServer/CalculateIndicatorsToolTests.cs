using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>sa_calculate_indicators through the real composition on a throw-away data tree; values are compared with a direct pipeline call.</summary>
public sealed class CalculateIndicatorsToolTests : IDisposable
{
    private const int StoredDays = 400;

    private static readonly IndicatorFactory Factory = new();
    private static readonly ScreenerCatalogProvider CatalogProvider = new();
    private static readonly IndicatorCatalog Catalog = new(Factory, CatalogProvider);

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(StoredDays, "msft", "7203.T", "aapl");
    private readonly List<McpServerRuntime> _runtimes = new();
    private readonly List<ServiceProvider> _providers = new();

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        foreach (ServiceProvider provider in _providers)
        {
            provider.Dispose();
        }

        _fixture.Dispose();
    }

    private IConfiguration Configuration(params (string Key, string Value)[] limitOverrides)
    {
        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };
        foreach ((string key, string value) in limitOverrides)
        {
            values[$"AiIntegration:{key}"] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private async Task<McpMessageDispatcher> StartAsync(params (string Key, string Value)[] limitOverrides)
    {
        McpServerRuntime runtime = McpServerComposition.Create(Configuration(limitOverrides), new LogSink(new StringWriter()));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string argumentsJson)
        => (await McpTestSupport.CallAsync(dispatcher, "sa_calculate_indicators", argumentsJson))!;

    private static string Args(string indicatorsJson, string symbol = "MSFT", string timeFrame = "D1", string extra = "")
        => $$$"""{"symbol":"{{{symbol}}}","timeFrame":"{{{timeFrame}}}","indicators":{{{indicatorsJson}}}{{{extra}}}}""";

    private static JsonElement Result(JsonDocument response, string id) => McpTestSupport.Structured(response).GetProperty("results").GetProperty(id);

    private static decimal?[] Values(JsonElement array)
        => array.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? (decimal?)null : e.GetDecimal()).ToArray();

    private static string Param(JsonDocument response) => McpTestSupport.Structured(response).GetProperty("param").GetString()!;

    /// <summary>What the application's own pipeline gives for the same stored bars and settings (the parity reference).</summary>
    private async Task<(IReadOnlyList<CoreCandleData> Candles, Dictionary<string, IIndicatorResult> Results)> DirectAsync(
        string symbol, TimeFrame timeFrame, params CoreIndicatorSettings[] settings)
    {
        ServiceProvider provider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(Configuration()).BuildServiceProvider();
        _providers.Add(provider);
        var gateway = provider.GetRequiredService<IReadOnlyStockAnalyzerGateway>();
        List<CoreCandleData> candles = (await gateway.GetCandlesAsync(symbol, timeFrame, 10000))
            .Select(b => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume))
            .ToList();
        var pipeline = new AnalysisPipelineService(pythonService: null, indicatorFactory: Factory);
        return (candles, await pipeline.CalculateIndicatorsAsync(candles, settings));
    }

    private static CoreIndicatorSettings Default(IndicatorType type) => CatalogProvider.GetDefaultSettings(type, Factory)!;

    internal static void SeedResidualChannel(ReadOnlyDataTreeFixture fixture, IReadOnlyList<decimal> closes)
    {
        // The G05 repro uses exact O=H=L=C, not the usual synthetic spread.
        var start = new DateTime(2024, 1, 1);
        var bars = closes.Select((c, i) => new CandleData(start.AddDays(i), c, c, c, c, 1000)).ToArray();
        SeedDailyCandles(fixture, bars);
    }

    private static void SeedDailyCandles(ReadOnlyDataTreeFixture fixture, IReadOnlyList<CandleData> bars)
    {
        string path = Path.Combine(fixture.DailyDirectory, "MSFT.parquet").Replace("\\", "/");
        string values = string.Join(",", bars.Select(b => FormattableString.Invariant(
            $"(DATE '{b.Timestamp:yyyy-MM-dd}', {b.Open}, {b.High}, {b.Low}, {b.Close}, {b.Volume})")));
        using var connection = new DuckDB.NET.Data.DuckDBConnection("DataSource=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"COPY (SELECT * FROM (VALUES {values}) AS t(date,open,high,low,close,volume)) TO '{path}' (FORMAT PARQUET)";
        command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData(IndicatorType.ThrustContinuity, 180, 40, "UpRun", 179)]
    [InlineData(IndicatorType.RsiFailureSwing, 145, 40, "Direction", -1)]
    [InlineData(IndicatorType.ConfirmedLegs, 41, 20, "RecoveryBars", 17)]
    [InlineData(IndicatorType.OscillatorConfirmation, 77, 40, "Reentry", 0)]
    [InlineData(IndicatorType.ReturnHistogram, 104, 101, "Count", -1)]
    public async Task G05FollowupSameCutoffKeepsEverySeries(IndicatorType type, int full, int window, string witness, int expected)
    {
        int[] legs = [10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 19, 19, 19, 18, 18, 18, 17, 17, 17, 16, 16, 16, 15, 15, 15, 16, 16, 17, 17, 17, 18, 18, 18, 19, 19, 19, 19, 19, 19, 20];
        (int Count, int Step)[] phases = [(14, 3), (9, -2), (7, 1), (8, -3), (12, 4), (8, -5), (17, 3), (8, -2), (10, 3), (12, -4), (12, 5), (13, -3), (8, 2), (12, -3), (15, 3), (15, -2)];
        var levels = new List<decimal> { 100m };
        foreach (var phase in phases)
            for (int j = 0; j < phase.Count; j++) levels.Add(levels[^1] + phase.Step);

        var bars = Enumerable.Range(0, full).Select(i =>
        {
            decimal c = type switch
            {
                IndicatorType.ThrustContinuity => 100 + i,
                IndicatorType.ConfirmedLegs => legs[i],
                IndicatorType.ReturnHistogram => i is 0 or 2 ? 2m : i == 1 ? 24000000000000000000000000000m : 26000000000000000000000000000m,
                _ => levels[i]
            };
            bool shaped = type is IndicatorType.RsiFailureSwing or IndicatorType.OscillatorConfirmation;
            decimal o = shaped ? c + i % 7 - 3 : c;
            return new CandleData(new DateTime(2024, 1, 1).AddDays(i), o, shaped ? Math.Max(c, o) + i % 4 : c,
                shaped ? Math.Min(c, o) - i % 5 : c, c, 1000 + (shaped || type == IndicatorType.ThrustContinuity ? (i * 13) % 197 : 0));
        }).ToArray();
        string path = Path.Combine(_fixture.DailyDirectory, "MSFT.parquet").Replace("\\", "/");
        string rows = string.Join(",", bars.Select(b => FormattableString.Invariant($"(DATE '{b.Timestamp:yyyy-MM-dd}',{b.Open},{b.High},{b.Low},{b.Close},{b.Volume})")));
        using (var conn = new DuckDB.NET.Data.DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"COPY (SELECT date,open::DECIMAL(29,0) AS open,high::DECIMAL(29,0) AS high,low::DECIMAL(29,0) AS low,close::DECIMAL(29,0) AS close,volume FROM (VALUES {rows}) t(date,open,high,low,close,volume)) TO '{path}' (FORMAT PARQUET)";
            cmd.ExecuteNonQuery();
        }

        var reference = Factory.Create(type)!.Calculate(bars.Select(b => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray());
        Assert.True(reference.IsSuccessful, reference.ErrorMessage);
        var dispatcher = await StartAsync();
        foreach (int count in new[] { full, window })
        {
            using var response = await CallAsync(dispatcher, Args($$"""[{"id":"x","type":"{{type}}"}]""",
                extra: $",\"endDate\":\"{bars[^1].Timestamp:yyyy-MM-dd}\",\"lookbackBars\":{count},\"outputTailCount\":1,\"includeSeries\":true"));
            Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
            var r = Result(response, "x");
            if (type == IndicatorType.ReturnHistogram)
            {
                Assert.All(reference.SeriesNamesList, n => Assert.Null(reference.GetSeries(n)[^1]));
                Assert.False(r.GetProperty("isSuccessful").GetBoolean(), r.ToString());
                Assert.Contains("every value is null", r.GetProperty("errorMessage").GetString());
                continue;
            }
            Assert.True(r.GetProperty("isSuccessful").GetBoolean(), r.ToString());
            var series = r.GetProperty("series");
            Assert.Equal((decimal?)expected, Values(series.GetProperty(witness)).Single());
            var names = IndicatorOutputSeriesResolver.GetDisplayNames(type, Factory);
            Assert.Equal(names, series.EnumerateObject().Select(p => p.Name));
            foreach (var name in names)
            {
                Assert.True(IndicatorOutputSeriesResolver.TryResolveSeries(reference, type, name, Default(type).PriceSource, out var values));
                Assert.Equal(values[^1], Values(series.GetProperty(name)).Single());
            }
        }
    }

    [Fact]
    public async Task MarketPhaseTransitionsUsesHiddenPredecessorOnFirstVisibleBar()
    {
        SeedResidualChannel(_fixture, Enumerable.Repeat(100m, 22).Append(106m).ToArray());
        var dispatcher = await StartAsync();
        const string indicators = """[{"id":"transition","type":"MarketPhaseTransitions"}]""";
        using var response = await CallAsync(dispatcher, Args(indicators,
            extra: ""","lookbackBars":1,"outputTailCount":1,"includeSeries":true"""));
        Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        var result = Result(response, "transition");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.ToString());
        var series = result.GetProperty("series");
        Assert.Equal(1m, Assert.Single(Values(series.GetProperty("Changed"))));
        Assert.Equal(0m, Assert.Single(Values(series.GetProperty("FromPhase"))));
        Assert.Equal(2m, Assert.Single(Values(series.GetProperty("ToPhase"))));
        Assert.Equal(2m, Assert.Single(Values(series.GetProperty("PriorBars"))));
    }

    [Fact]
    public async Task SwingRetestLevelsUsesHiddenPredecessorOnFirstVisibleBar()
    {
        SeedResidualChannel(_fixture, new[] { 20m, 12m, 18m, 12m, 11m, 14m, 12m, 13m, 18m });
        var dispatcher = await StartAsync();
        const string indicators = """[{"id":"retest","type":"SwingRetestLevels"}]""";
        using var response = await CallAsync(dispatcher, Args(indicators,
            extra: ""","lookbackBars":1,"outputTailCount":1,"includeSeries":true"""));
        Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        var result = Result(response, "retest");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.ToString());
        var series = result.GetProperty("series");
        Assert.Equal(-1m, Assert.Single(Values(series.GetProperty("Retest"))));
        Assert.Equal(18m, Assert.Single(Values(series.GetProperty("TestedTop"))));
        Assert.Equal(18m, Assert.Single(Values(series.GetProperty("TestedBottom"))));
    }

    [Fact]
    public async Task DailyAmdRangeUsesHiddenPredecessorOnFirstVisibleBar()
    {
        var bars = Enumerable.Range(0, 12).Select(i => new CandleData(new DateTime(2024, 1, 1).AddDays(i), 102m, 105m, 100m, 102m, 1000)).ToArray();
        bars[10] = new CandleData(new DateTime(2024, 1, 11), 100m, 104m, 99m, 100m, 1000);
        bars[11] = new CandleData(new DateTime(2024, 1, 12), 106m, 106m, 101m, 106m, 1000);
        SeedDailyCandles(_fixture, bars);

        var dispatcher = await StartAsync();
        const string indicators = """[{"id":"amdRange","type":"DailyAmdRange"}]""";
        using var response = await CallAsync(dispatcher, Args(indicators,
            extra: ""","lookbackBars":2,"outputTailCount":2,"includeSeries":true"""));
        Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        var result = Result(response, "amdRange");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.ToString());
        var series = result.GetProperty("series");
        Assert.Equal(new decimal?[] { 105m, 105m }, Values(series.GetProperty("RangeHigh")));
        Assert.Equal(new decimal?[] { 100m, 100m }, Values(series.GetProperty("RangeLow")));
        Assert.Equal(new decimal?[] { 1m, 1m }, Values(series.GetProperty("PhaseAge")));
    }

    [Fact]
    public async Task CalendarMarginalsUsesHiddenPredecessorOnFirstVisibleBar()
    {
        var bars = new[]
        {
            new CandleData(new DateTime(2024, 1, 1), 100m, 100m, 100m, 100m, 1000),
            new CandleData(new DateTime(2024, 1, 2), 110m, 110m, 110m, 110m, 1000),
            new CandleData(new DateTime(2024, 1, 3), 110m, 110m, 110m, 110m, 1000),
            new CandleData(new DateTime(2024, 2, 6), 99m, 99m, 99m, 99m, 1000),
        };
        SeedDailyCandles(_fixture, bars);

        var dispatcher = await StartAsync();
        const string indicators = """[{"id":"marginals","type":"CalendarMarginals"}]""";
        using var response = await CallAsync(dispatcher, Args(indicators,
            extra: ""","lookbackBars":2,"outputTailCount":2,"includeSeries":true"""));
        Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        var result = Result(response, "marginals");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.ToString());
        var series = result.GetProperty("series");
        Assert.Equal(new decimal?[] { 1m, 0m }, Values(series.GetProperty("MonthSamples")));
        Assert.Equal(new decimal?[] { 0.1m, null }, Values(series.GetProperty("MonthMean")));
        Assert.Equal(new decimal?[] { 1m, null }, Values(series.GetProperty("MonthWinRate")));
        Assert.Equal(new decimal?[] { 0m, 1m }, Values(series.GetProperty("WeekdaySamples")));
        Assert.Equal(new decimal?[] { null, 0.1m }, Values(series.GetProperty("WeekdayMean")));
        Assert.Equal(new decimal?[] { null, 1m }, Values(series.GetProperty("WeekdayWinRate")));
    }

    [Fact]
    public async Task SpreadVolumeEvidenceUsesHiddenPredecessorOnFirstVisibleBar()
    {
        var bars = Enumerable.Range(0, 20)
            .Select(i => new CandleData(new DateTime(2024, 1, 1).AddDays(i), 100m, 105m, 95m, i == 19 ? 101m : 100m, 100))
            .Append(new CandleData(new DateTime(2024, 1, 21), 100m, 103m, 97m, 100m, 50))
            .ToArray();
        SeedDailyCandles(_fixture, bars);

        var dispatcher = await StartAsync();
        const string indicators = """[{"id":"vsa","type":"SpreadVolumeEvidence"}]""";
        using var response = await CallAsync(dispatcher, Args(indicators,
            extra: ""","lookbackBars":1,"outputTailCount":1,"includeSeries":true"""));
        Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        var result = Result(response, "vsa");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.ToString());
        var series = result.GetProperty("series");
        Assert.Equal(1m, Assert.Single(Values(series.GetProperty("Direction"))));
        Assert.Equal(0.6m, Assert.Single(Values(series.GetProperty("SpreadRatio"))));
        Assert.Equal(0.5m, Assert.Single(Values(series.GetProperty("VolumeRatio"))));
        Assert.Equal(0.5m, Assert.Single(Values(series.GetProperty("CloseLocation"))));
    }

    [Fact]
    public async Task ReversalContextUsesHiddenPredecessorOnFirstVisibleBar()
    {
        var bars = new CandleData[21];
        for (int i = 0; i < 17; i++)
        {
            decimal c = i < 15 ? 102m : 100m;
            bars[i] = new CandleData(new DateTime(2024, 1, 1).AddDays(i), c, c + 1m, c - 1m, c, 95);
        }
        bars[17] = new CandleData(new DateTime(2024, 1, 18), 92m, 93m, 89m, 90m, 95);
        bars[18] = new CandleData(new DateTime(2024, 1, 19), 92m, 93m, 89m, 90m, 90);
        bars[19] = new CandleData(new DateTime(2024, 1, 20), 92m, 93m, 89m, 90m, 200);
        bars[20] = new CandleData(new DateTime(2024, 1, 21), 90m, 90m, 90m, 90m, 1);
        SeedDailyCandles(_fixture, bars);

        var dispatcher = await StartAsync();
        const string indicators = """[{"id":"revCtx","type":"ReversalContext"}]""";
        using var response = await CallAsync(dispatcher, Args(indicators,
            extra: ""","lookbackBars":1,"outputTailCount":1,"includeSeries":true"""));
        Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        var result = Result(response, "revCtx");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.ToString());
        var series = result.GetProperty("series");
        Assert.Equal(1m, Assert.Single(Values(series.GetProperty("Setup"))));
        Assert.Equal(0m, Assert.Single(Values(series.GetProperty("Reversal"))));
    }

    [Fact]
    public async Task OrderedStructureEvidenceUsesHiddenPredecessorOnFirstVisibleBar()
    {
        var random = new Random(102);
        decimal close = 390m;
        var baseBars = Enumerable.Range(0, 163).Select(t =>
        {
            decimal o = close + random.Next(-65, 66) / 10m;
            close = Math.Max(50m, o + (t % 52 < 27 ? 1m : -1m) * random.Next(15, 101) / 10m + random.Next(-100, 101) / 10m);
            return new CandleData(
                new DateTime(2020, 1, 1).AddDays(t),
                o,
                Math.Max(o, close) + random.Next(1, 81) / 10m,
                Math.Min(o, close) - random.Next(1, 81) / 10m,
                close,
                random.Next(2500));
        }).ToArray();

        var wickRng = new Random(102);
        var bars = baseBars.Select(v =>
        {
            if (wickRng.Next(7) != 0) return v;
            decimal pad = wickRng.Next(10, 65);
            return wickRng.Next(2) == 0 ? v with { High = v.High + pad } : v with { Low = Math.Max(1m, v.Low - pad) };
        }).ToArray();
        SeedDailyCandles(_fixture, bars);

        var dispatcher = await StartAsync();
        const string indicators = """[{"id":"ordSmc","type":"OrderedStructureEvidence"}]""";
        using var response = await CallAsync(dispatcher, Args(indicators,
            extra: ""","lookbackBars":1,"outputTailCount":1,"includeSeries":true"""));
        Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        var result = Result(response, "ordSmc");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.ToString());
        var series = result.GetProperty("series");
        Assert.Equal(1m, Assert.Single(Values(series.GetProperty("Event"))));
        Assert.Equal(0m, Assert.Single(Values(series.GetProperty("Stage"))));
    }

    [Fact]
    public async Task ResidualChannelSameCutoffNeverRestartsAtShorterOutputWindow()
    {
        SeedResidualChannel(_fixture, Enumerable.Repeat(1m, 21).Select((v, i) => i == 0 ? 1000000000000000m : v).ToArray());
        var dispatcher = await StartAsync();
        const string indicators = """[{"id":"p14","type":"ResidualChannel"},{"id":"s","type":"SMA","parameters":{"Period":3}}]""";
        foreach (int count in new[] { 21, 20 })
        {
            using var response = await CallAsync(dispatcher, Args(indicators, extra: $",\"lookbackBars\":{count},\"outputTailCount\":1,\"includeSeries\":true"));
            Assert.False(McpTestSupport.IsError(response));
            Assert.False(Result(response, "p14").GetProperty("isSuccessful").GetBoolean(), response.RootElement.ToString());
            Assert.True(Result(response, "s").GetProperty("isSuccessful").GetBoolean());
        }
    }

    [Theory]
    [InlineData(39, true)]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public async Task ResidualChannelExistingCapBoundary(int stored, bool allowed)
    {
        SeedResidualChannel(_fixture, Enumerable.Repeat(1m, stored).ToArray());
        var dispatcher = await StartAsync(("MaxCandlesPerRequest", "40"), ("DefaultCandleCount", "20"), ("MaxOutputTailBars", "40"), ("DefaultOutputTailBars", "1"));
        using var response = await CallAsync(dispatcher, Args("""[{"id":"p14","type":"ResidualChannel"},{"id":"s","type":"SMA","parameters":{"Period":3}}]""", extra: ""","lookbackBars":20,"outputTailCount":1,"includeSeries":true"""));
        Assert.False(McpTestSupport.IsError(response));
        Assert.Equal(allowed, Result(response, "p14").GetProperty("isSuccessful").GetBoolean());
        Assert.True(Result(response, "s").GetProperty("isSuccessful").GetBoolean());
        if (allowed)
            foreach (string name in new[] { "Fit", "Upper", "Lower" })
                Assert.Equal(new decimal?[] { 1m }, Values(Result(response, "p14").GetProperty("series").GetProperty(name)));
        else
            Assert.Contains("full history", Result(response, "p14").GetProperty("errorMessage").GetString()!);
    }

    [Theory]
    [InlineData("W1", "2024-05-22", false)]
    [InlineData("W1", "2024-05-22", true)]
    [InlineData("MN1", "2025-09-15", false)]
    [InlineData("MN1", "2025-09-15", true)]
    public async Task ResidualChannelPeriodCutoffMatchesFullCoreWithoutLaterDailyRows(string frameName, string cutoff, bool complete)
    {
        var closes = Enumerable.Range(0, 800).Select(i => 100m + (i % 29) + i / 10m).ToArray();
        SeedResidualChannel(_fixture, closes);
        var frame = Enum.Parse<TimeFrame>(frameName);
        var date = DateTime.Parse(cutoff);
        var source = closes.Select((c, i) => new CandleData(new DateTime(2024, 1, 1).AddDays(i), c, c, c, c, 1000))
            .Where(b => b.Timestamp <= date).ToArray();
        var aggregated = TimeFrameAggregator.AggregateToPeriodStart(source, frame).ToList();
        if (complete && TimeFrameAggregator.IsPartialPeriod(aggregated[^1].Timestamp, frame, date))
            aggregated.RemoveAt(aggregated.Count - 1);
        var expected = Factory.Create(IndicatorType.ResidualChannel)!.Calculate(aggregated.Select(b => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray());
        var dispatcher = await StartAsync();
        foreach (int count in new[] { 21, 20 })
        {
            using var response = await CallAsync(dispatcher, Args("""[{"id":"p14","type":"ResidualChannel"}]""", timeFrame: frameName,
                extra: $",\"endDate\":\"{cutoff}\",\"completeBarsOnly\":{complete.ToString().ToLowerInvariant()},\"lookbackBars\":{count},\"outputTailCount\":1,\"includeSeries\":true"));
            Assert.False(McpTestSupport.IsError(response));
            var result = Result(response, "p14");
            Assert.True(result.GetProperty("isSuccessful").GetBoolean(), response.RootElement.ToString());
            foreach (string name in new[] { "Fit", "Upper", "Lower" })
                Assert.Equal(new[] { expected.GetSeries(name)![^1] }, Values(result.GetProperty("series").GetProperty(name)));
        }
    }

    [Theory]
    [InlineData("W1", "2024-07-15")]
    [InlineData("MN1", "2026-01-15")]
    public async Task ResidualChannelOwnPeriodUsesFullHistoryAndClosedPeriodAlignment(string frameName, string cutoff)
    {
        SeedResidualChannel(_fixture, Enumerable.Repeat(1m, 800).ToArray());
        var dispatcher = await StartAsync();
        var indicators = $$$"""[{"id":"p14","type":"ResidualChannel","timeFrame":"{{{frameName}}}"},{"id":"s","type":"SMA","parameters":{"Period":3}}]""";
        using var response = await CallAsync(dispatcher, Args(indicators,
            extra: $",\"endDate\":\"{cutoff}\",\"lookbackBars\":20,\"outputTailCount\":1,\"includeSeries\":true"));
        Assert.False(McpTestSupport.IsError(response));
        Assert.True(Result(response, "p14").GetProperty("isSuccessful").GetBoolean(), response.RootElement.ToString());
        foreach (string name in new[] { "Fit", "Upper", "Lower" })
            Assert.Equal(new decimal?[] { 1m }, Values(Result(response, "p14").GetProperty("series").GetProperty(name)));
        Assert.True(Result(response, "s").GetProperty("isSuccessful").GetBoolean());
    }

    [Theory]
    [InlineData("W1", "2024-07-17", false)]
    [InlineData("W1", "2024-07-17", true)]
    [InlineData("MN1", "2025-09-15", false)]
    [InlineData("MN1", "2025-09-15", true)]
    public async Task G05FollowupPeriodCutoffAndOwnFrame(string frameName, string cutoff, bool complete)
    {
        var date = DateTime.ParseExact(cutoff, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var start = new DateTime(2024, 1, 1);
        var closes = Enumerable.Range(0, 800).Select(i => start.AddDays(i) <= date ? 100m + i : 1m).ToArray();
        SeedResidualChannel(_fixture, closes);
        var source = closes.Select((c, i) => new CandleData(start.AddDays(i), c, c, c, c, 1000)).Where(b => b.Timestamp <= date).ToArray();
        var frame = Enum.Parse<TimeFrame>(frameName);
        var full = TimeFrameAggregator.AggregateToPeriodStart(source, frame).ToList();
        var dispatcher = await StartAsync();
        foreach (bool own in new[] { false, true })
        {
            string ind = own ? $$"""[{"id":"x","type":"ThrustContinuity","timeFrame":"{{frameName}}"}]""" : """[{"id":"x","type":"ThrustContinuity"}]""";
            using var response = await CallAsync(dispatcher, Args(ind, timeFrame: own ? "D1" : frameName,
                extra: $",\"endDate\":\"{cutoff}\",\"completeBarsOnly\":{complete.ToString().ToLowerInvariant()},\"lookbackBars\":5,\"outputTailCount\":1,\"includeSeries\":true"));
            Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
            var item = Result(response, "x");
            Assert.True(item.GetProperty("isSuccessful").GetBoolean(), item.ToString());
            int last = full.Count - 1;
            if (own || (complete && TimeFrameAggregator.IsPartialPeriod(full[^1].Timestamp, frame, date))) last--;
            // Every completed period makes a strictly higher close than the preceding high.
            Assert.Equal((decimal?)last, Values(item.GetProperty("series").GetProperty("UpRun")).Single());
        }
    }

    [Theory]
    [InlineData(39, true)]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public async Task G05FollowupCapRejectsOnlyDependentIndicator(int count, bool permitted)
    {
        SeedResidualChannel(_fixture, Enumerable.Range(0, count).Select(i => 100m + i).ToArray());
        var dispatcher = await StartAsync(("MaxCandlesPerRequest", "40"), ("DefaultCandleCount", "20"), ("MaxOutputTailBars", "40"), ("DefaultOutputTailBars", "1"));
        using var response = await CallAsync(dispatcher, Args("""[{"id":"x","type":"ThrustContinuity"},{"id":"s","type":"SMA","parameters":{"Period":3}}]""",
            extra: ""","lookbackBars":20,"outputTailCount":1,"includeSeries":true"""));
        Assert.True(Result(response, "s").GetProperty("isSuccessful").GetBoolean());
        var item = Result(response, "x");
        Assert.Equal(permitted, item.GetProperty("isSuccessful").GetBoolean());
        if (permitted) Assert.Equal((decimal?)count - 1, Values(item.GetProperty("series").GetProperty("UpRun")).Single());
        else
        {
            string error = item.GetProperty("errorMessage").GetString()!;
            Assert.Contains("full history", error);
            Assert.DoesNotContain("Residual Channel", error);
        }
    }

    [Theory]
    [InlineData(400, true)]
    [InlineData(20, false)]
    public async Task G05FollowupOwnFrameChainUsesProvenUpstreamOrRefusesDependents(int cap, bool permitted)
    {
        SeedResidualChannel(_fixture, Enumerable.Range(0, 180).Select(i => 100m + i).ToArray());
        var dispatcher = await StartAsync(("MaxCandlesPerRequest", cap.ToString()), ("DefaultCandleCount", "20"),
            ("MaxOutputTailBars", Math.Min(cap, 40).ToString()), ("DefaultOutputTailBars", "1"));
        const string indicators = """
            [{"id":"grand","type":"SMA","timeFrame":"W1","parameters":{"Period":2},"sourceIndicatorId":"child"},
             {"id":"child","type":"SMA","timeFrame":"W1","parameters":{"Period":3},"sourceIndicatorId":"up","sourceOutputSeriesName":"UpRun"},
             {"id":"up","type":"ThrustContinuity","timeFrame":"W1"},
             {"id":"plain","type":"SMA","timeFrame":"W1","parameters":{"Period":3}},
             {"id":"plainD1","type":"SMA","parameters":{"Period":3}}]
            """;
        using var response = await CallAsync(dispatcher, Args(indicators, extra:
            $",\"lookbackBars\":{Math.Min(cap, 40)},\"outputTailCount\":1,\"includeSeries\":true,\"endDate\":\"2024-06-28\""));
        Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        foreach (var id in new[] { "up", "child", "grand" })
        {
            var result = Result(response, id);
            Assert.Equal(permitted, result.GetProperty("isSuccessful").GetBoolean());
            if (!permitted) Assert.Contains("full history", result.GetProperty("errorMessage").GetString());
        }
        if (permitted)
        {
            Assert.Equal(24m, Values(Result(response, "up").GetProperty("series").GetProperty("UpRun")).Single());
            Assert.Equal(23m, Values(Result(response, "child").GetProperty("series").EnumerateObject().Single().Value).Single());
            Assert.Equal(22.5m, Values(Result(response, "grand").GetProperty("series").EnumerateObject().Single().Value).Single());
        }
        Assert.Equal(267m, Values(Result(response, "plain").GetProperty("series").EnumerateObject().Single().Value).Single());
        Assert.Equal(278m, Values(Result(response, "plainD1").GetProperty("series").EnumerateObject().Single().Value).Single());
    }

    [Fact]
    public async Task G05FollowupRejectsUnprovenChainAndHonorsCancellation()
    {
        var pipeline = (ITimeFrameAwareIndicatorCalculation)new AnalysisPipelineService(indicatorFactory: Factory);
        var parent = Default(IndicatorType.ThrustContinuity); parent.IsEnabled = true;
        var child = Default(IndicatorType.SMA); child.IsEnabled = true; child.SourceIndicatorId = parent.Id;
        var independent = Default(IndicatorType.SMA); independent.IsEnabled = true;
        var history = Enumerable.Range(0, 180).Select(i => new CoreCandleData(new DateTime(2024, 1, 1).AddDays(i),
            100 + i, 100 + i, 100 + i, 100 + i, 1000)).ToArray();
        var window = history[^40..];
        var cutoff = DateOnly.FromDateTime(history[^1].Timestamp);
        var proof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window, history, this, "MSFT", TimeFrame.D1, cutoff);
        var rejected = await pipeline.CalculateIndicatorsAsync(proof, new[] { parent, child, independent }, null, TimeFrame.D1, cutoff.AddDays(1));
        Assert.False(rejected[parent.Id].IsSuccessful);
        Assert.False(rejected[child.Id].IsSuccessful);
        Assert.True(rejected[independent.Id].IsSuccessful);
        parent.SourceIndicatorId = independent.Id;
        rejected = await pipeline.CalculateIndicatorsAsync(proof, new[] { parent, child, independent }, null, TimeFrame.D1, cutoff);
        Assert.Contains("full history", rejected[parent.Id].ErrorMessage);
        Assert.False(rejected[child.Id].IsSuccessful);
        Assert.True(rejected[independent.Id].IsSuccessful);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.CalculateIndicatorsAsync(proof,
            new[] { parent }, null, TimeFrame.D1, cutoff, new CancellationToken(true)));
    }

    // ---- parity ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task DefaultRsiSmaAndMacdEqualADirectPipelineCallExactly()
    {
        CoreIndicatorSettings rsi = Default(IndicatorType.RSI), sma = Default(IndicatorType.SMA), macd = Default(IndicatorType.MACD);
        var (candles, direct) = await DirectAsync("MSFT", TimeFrame.D1, rsi, sma, macd);

        using var response = await CallAsync(await StartAsync(),
            Args("""[{"id":"r","type":"RSI"},{"id":"s","type":"SMA"},{"id":"m","type":"MACD"}]""", extra: ""","outputTailCount":50"""));

        JsonElement root = McpTestSupport.Structured(response);
        Assert.False(McpTestSupport.IsError(response));
        Assert.Equal(candles.Count, root.GetProperty("calculatedBarCount").GetInt32());
        Assert.Equal(50, root.GetProperty("returnedBarCount").GetInt32());
        Assert.Equal(
            candles.TakeLast(50).Select(c => c.Timestamp.ToString("yyyy-MM-dd")).ToArray(),
            root.GetProperty("timestamps").EnumerateArray().Select(t => t.GetString()).ToArray());

        void AssertSame(string id, string seriesName, IIndicatorResult expected, string expectedSeriesKey)
        {
            decimal?[] expectedTail = expected.GetSeries(expectedSeriesKey).TakeLast(50).ToArray();
            JsonElement result = Result(response, id);
            Assert.True(result.GetProperty("isSuccessful").GetBoolean());
            Assert.Equal(expectedTail, Values(result.GetProperty("series").GetProperty(seriesName)));
            using var latest = JsonDocument.Parse($"[{result.GetProperty("latestValues").GetProperty(seriesName).GetRawText()}]");
            Assert.Equal(expectedTail[^1], Values(latest.RootElement)[0]);
            int leading = expected.GetSeries(expectedSeriesKey).TakeWhile(v => v is null).Count();
            Assert.Equal(leading, result.GetProperty("leadingNullCount").GetProperty(seriesName).GetInt32());
        }

        AssertSame("r", "RSI", direct[rsi.Id], "Main");
        AssertSame("s", "SMA", direct[sma.Id], "Main");
        AssertSame("m", "MacdLine", direct[macd.Id], "MacdLine");
        AssertSame("m", "Signal", direct[macd.Id], "Signal");
        AssertSame("m", "Histogram", direct[macd.Id], "Histogram");
    }

    [Fact]
    public async Task ParametersAreAppliedCaseInsensitivelyAndEqualADirectCallWithThoseParameters()
    {
        CoreIndicatorSettings rsi = Default(IndicatorType.RSI);
        ((StockAnalyzer.Core.Models.Parameters.CoreRsiParameter)rsi.ParameterObject!).Period = 5;
        var (_, direct) = await DirectAsync("MSFT", TimeFrame.D1, rsi);

        using var response = await CallAsync(await StartAsync(), Args("""[{"id":"r","type":"rsi","parameters":{"period":5}}]"""));

        JsonElement result = Result(response, "r");
        Assert.Equal(direct[rsi.Id].MainValues.TakeLast(200).ToArray(), Values(result.GetProperty("series").GetProperty("RSI")));
        Assert.Equal("Relative Strength Index (5)", result.GetProperty("displayName").GetString());
        Assert.Equal(5, result.GetProperty("leadingNullCount").GetProperty("RSI").GetInt32());
    }

    [Fact]
    public async Task APriceSourceIsAppliedAndEchoed()
    {
        CoreIndicatorSettings sma = Default(IndicatorType.SMA);
        sma.PriceSource = PriceType.Open;
        var (_, direct) = await DirectAsync("MSFT", TimeFrame.D1, sma);

        using var response = await CallAsync(await StartAsync(), Args("""[{"id":"s","type":"SMA","priceSource":"Open"},{"id":"c","type":"SMA"}]"""));

        Assert.Equal("Open", Result(response, "s").GetProperty("priceSource").GetString());
        Assert.Equal("Close", Result(response, "c").GetProperty("priceSource").GetString());
        Assert.Equal(direct[sma.Id].MainValues.TakeLast(200).ToArray(), Values(Result(response, "s").GetProperty("series").GetProperty("SMA")));
        Assert.NotEqual(Values(Result(response, "c").GetProperty("series").GetProperty("SMA")), Values(Result(response, "s").GetProperty("series").GetProperty("SMA")));
    }

    // ---- window and tail ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheTailDefaultsToTwoHundredAndIsCappedByTheBars()
    {
        var dispatcher = await StartAsync();

        using var byDefault = await CallAsync(dispatcher, Args("""[{"id":"r","type":"RSI"}]"""));
        using var more = await CallAsync(dispatcher, Args("""[{"id":"r","type":"RSI"}]""", extra: ""","outputTailCount":500"""));

        Assert.Equal(200, McpTestSupport.Structured(byDefault).GetProperty("returnedBarCount").GetInt32());
        Assert.Equal(200, Values(Result(byDefault, "r").GetProperty("series").GetProperty("RSI")).Length);
        Assert.Equal(StoredDays, McpTestSupport.Structured(more).GetProperty("returnedBarCount").GetInt32()); // fewer bars than the tail asked for
        Assert.Equal(StoredDays, McpTestSupport.Structured(more).GetProperty("timestamps").GetArrayLength());
    }

    [Fact]
    public async Task LookbackBarsLimitsTheCalculatedHistory()
    {
        using var response = await CallAsync(await StartAsync(), Args("""[{"id":"r","type":"RSI"}]""", extra: ""","lookbackBars":30"""));

        JsonElement root = McpTestSupport.Structured(response);
        Assert.Equal(30, root.GetProperty("calculatedBarCount").GetInt32());
        Assert.Equal(30, root.GetProperty("lookbackBars").GetInt32());
        Assert.Equal(14, Result(response, "r").GetProperty("leadingNullCount").GetProperty("RSI").GetInt32());
    }

    [Fact]
    public async Task AHistoryShorterThanTheWarmUpIsAnUnsuccessfulResultNotAnError()
    {
        using var response = await CallAsync(await StartAsync(), Args("""[{"id":"r","type":"RSI"},{"id":"s","type":"SMA"}]""", extra: ""","lookbackBars":5"""));

        Assert.False(McpTestSupport.IsError(response));
        JsonElement rsi = Result(response, "r");
        Assert.False(rsi.GetProperty("isSuccessful").GetBoolean());
        Assert.Contains("warm-up", rsi.GetProperty("errorMessage").GetString());
        Assert.False(rsi.TryGetProperty("series", out _));
    }

    [Fact]
    public async Task WeeklyBarsAreAggregatedFromDailyAndThePartialOldestBarIsDropped()
    {
        var dispatcher = await StartAsync();

        using var all = await CallAsync(dispatcher, Args("""[{"id":"r","type":"SMA","parameters":{"Period":3}}]""", timeFrame: "W1"));
        using var few = await CallAsync(dispatcher, Args("""[{"id":"r","type":"SMA","parameters":{"Period":3}}]""", timeFrame: "W1", extra: ""","lookbackBars":10"""));
        using var weeklyCandles = (await McpTestSupport.CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","count":10}"""))!;

        JsonElement allRoot = McpTestSupport.Structured(all);
        Assert.InRange(allRoot.GetProperty("calculatedBarCount").GetInt32(), 50, 120);
        Assert.False(allRoot.GetProperty("droppedLeadingBar").GetBoolean());
        JsonElement fewRoot = McpTestSupport.Structured(few);
        Assert.Equal(10, fewRoot.GetProperty("calculatedBarCount").GetInt32());
        Assert.True(fewRoot.GetProperty("droppedLeadingBar").GetBoolean());
        Assert.Equal(
            McpTestSupport.Structured(weeklyCandles).GetProperty("candles").EnumerateArray().Select(c => c.GetProperty("timestamp").GetString()).ToArray(),
            fewRoot.GetProperty("timestamps").EnumerateArray().Select(t => t.GetString()).ToArray());
    }

    // ---- projected values and causality ---------------------------------------------------------------------------

    [Fact]
    public async Task IchimokuForwardProjectionIsReturnedSeparatelyAndChikouIsFlagged()
    {
        var (candles, direct) = await DirectAsync("MSFT", TimeFrame.D1, Default(IndicatorType.Ichimoku));
        using var response = await CallAsync(await StartAsync(), Args("""[{"id":"i","type":"Ichimoku"}]"""));

        JsonElement ichimoku = Result(response, "i");
        Assert.Equal(new[] { "ChikouSpan" }, ichimoku.GetProperty("nonCausalSeries").EnumerateArray().Select(n => n.GetString()).ToArray());
        decimal?[] senkouA = direct.Values.Single().GetSeries("SenkouSpanA").ToArray();
        Assert.True(senkouA.Length > candles.Count);
        Assert.Equal(senkouA.Skip(candles.Count).ToArray(), Values(ichimoku.GetProperty("projectedValues").GetProperty("SenkouSpanA")));
        Assert.Equal(senkouA.Skip(candles.Count - 200).Take(200).ToArray(), Values(ichimoku.GetProperty("series").GetProperty("SenkouSpanA")));
        Assert.False(ichimoku.GetProperty("projectedValues").TryGetProperty("TenkanSen", out _));
    }

    [Fact]
    public async Task AnIndicatorFedFromANonCausalSeriesIsFlaggedNonCausalToo()
    {
        using var response = await CallAsync(await StartAsync(),
            Args("""[{"id":"i","type":"Ichimoku"},{"id":"s","type":"SMA","parameters":{"Period":3},"sourceIndicatorId":"i","sourceOutputSeriesName":"ChikouSpan"},{"id":"t","type":"SMA","parameters":{"Period":3},"sourceIndicatorId":"i","sourceOutputSeriesName":"ChikouSpan"}]"""));

        Assert.False(McpTestSupport.IsError(response));
        Assert.Equal(new[] { "SMA" }, Result(response, "s").GetProperty("nonCausalSeries").EnumerateArray().Select(n => n.GetString()).ToArray());
    }

    // ---- indicator on indicator -----------------------------------------------------------------------------------

    [Fact]
    public async Task AChainedIndicatorEqualsADirectChainedCall()
    {
        CoreIndicatorSettings rsi = Default(IndicatorType.RSI), sma = Default(IndicatorType.SMA);
        ((StockAnalyzer.Core.Models.Parameters.CoreSmaParameter)sma.ParameterObject!).Period = 5;
        sma.SourceIndicatorId = rsi.Id;
        var (_, direct) = await DirectAsync("MSFT", TimeFrame.D1, rsi, sma);

        using var response = await CallAsync(await StartAsync(),
            Args("""[{"id":"smaOfRsi","type":"SMA","parameters":{"Period":5},"sourceIndicatorId":"rsi"},{"id":"rsi","type":"RSI"}]"""));

        Assert.Equal(direct[sma.Id].MainValues.TakeLast(200).ToArray(), Values(Result(response, "smaOfRsi").GetProperty("series").GetProperty("SMA")));
        Assert.True(Values(Result(response, "smaOfRsi").GetProperty("series").GetProperty("SMA")).All(v => v is null or < 100m)); // RSI scale, not price scale
    }

    [Fact]
    public async Task AChainedSeriesIsChosenByItsDisplayName()
    {
        CoreIndicatorSettings macd = Default(IndicatorType.MACD), sma = Default(IndicatorType.SMA);
        macd.OutputSeriesName = IndicatorOutputSeriesResolver.Normalize(IndicatorType.MACD, "Signal", macd.PriceSource, Factory);
        sma.SourceIndicatorId = macd.Id;
        var (_, direct) = await DirectAsync("MSFT", TimeFrame.D1, macd, sma);

        using var response = await CallAsync(await StartAsync(),
            Args("""[{"id":"m","type":"MACD"},{"id":"s","type":"SMA","sourceIndicatorId":"m","sourceOutputSeriesName":"signal"}]"""));

        Assert.Equal(direct[sma.Id].MainValues.TakeLast(200).ToArray(), Values(Result(response, "s").GetProperty("series").GetProperty("SMA")));
    }

    public static TheoryData<string, string, string> BadChains => new()
    {
        { """[{"id":"a","type":"SMA","sourceIndicatorId":"a"}]""", ToolErrorCodes.InvalidArgument, "indicators[0].sourceIndicatorId" },
        { """[{"id":"a","type":"SMA","sourceIndicatorId":"b"},{"id":"b","type":"SMA","sourceIndicatorId":"a"}]""", ToolErrorCodes.InvalidArgument, "indicators[1].sourceIndicatorId" },
        { """[{"id":"a","type":"SMA","dynamicPeriodIndicatorId":"b"},{"id":"b","type":"SMA","sourceIndicatorId":"a"}]""", ToolErrorCodes.InvalidArgument, "indicators[1].sourceIndicatorId" },
        { """[{"id":"a","type":"SMA","dynamicPeriodIndicatorId":"b"},{"id":"b","type":"SMA","dynamicPeriodIndicatorId":"a"}]""", ToolErrorCodes.InvalidArgument, "indicators[1].dynamicPeriodIndicatorId" },
        { """[{"id":"a","type":"SMA","sourceIndicatorId":"nobody"}]""", ToolErrorCodes.InvalidArgument, "indicators[0].sourceIndicatorId" },
        { """[{"id":"a","type":"SMA","sourceOutputSeriesName":"Main"}]""", ToolErrorCodes.InvalidArgument, "indicators[0].sourceOutputSeriesName" },
        { """[{"id":"m","type":"MACD"},{"id":"a","type":"SMA","sourceIndicatorId":"m","sourceOutputSeriesName":"Nope"}]""", ToolErrorCodes.InvalidOutputSeries, "indicators[1].sourceOutputSeriesName" },
    };

    [Fact]
    public async Task MultipleConsumersCanReadDifferentOutputSeriesFromOneUpstreamIndicator()
    {
        CoreIndicatorSettings macd = Default(IndicatorType.MACD);
        CoreIndicatorSettings smaSignal = Default(IndicatorType.SMA);
        smaSignal.SourceIndicatorId = macd.Id;
        smaSignal.SourceOutputSeriesName = "Signal";
        CoreIndicatorSettings smaHist = Default(IndicatorType.SMA);
        smaHist.SourceIndicatorId = macd.Id;
        smaHist.SourceOutputSeriesName = "Histogram";
        CoreIndicatorSettings smaDyn = Default(IndicatorType.SMA);
        smaDyn.SourceIndicatorId = macd.Id;
        smaDyn.SourceOutputSeriesName = "Signal";
        smaDyn.DynamicPeriodIndicatorId = macd.Id;
        smaDyn.DynamicPeriodOutputSeriesName = "Histogram";

        var (_, direct) = await DirectAsync("MSFT", TimeFrame.D1, macd, smaSignal, smaHist, smaDyn);

        using var response = await CallAsync(await StartAsync(), Args(
            """[{"id":"m","type":"MACD"},{"id":"a","type":"SMA","sourceIndicatorId":"m","sourceOutputSeriesName":"Signal"},{"id":"b","type":"SMA","sourceIndicatorId":"m","sourceOutputSeriesName":"Histogram"},{"id":"c","type":"SMA","sourceIndicatorId":"m","sourceOutputSeriesName":"Signal","dynamicPeriodIndicatorId":"m","dynamicPeriodOutputSeriesName":"Histogram"}]"""));

        Assert.False(McpTestSupport.IsError(response));
        decimal?[] actualA = Values(Result(response, "a").GetProperty("series").GetProperty("SMA"));
        decimal?[] actualB = Values(Result(response, "b").GetProperty("series").GetProperty("SMA"));
        decimal?[] actualC = Values(Result(response, "c").GetProperty("series").GetProperty("SMA"));

        Assert.Equal(direct[smaSignal.Id].MainValues.TakeLast(200).ToArray(), actualA);
        Assert.Equal(direct[smaHist.Id].MainValues.TakeLast(200).ToArray(), actualB);
        Assert.Equal(direct[smaDyn.Id].MainValues.TakeLast(200).ToArray(), actualC);
        Assert.NotEqual(actualA, actualB);
    }

    [Theory]
    [MemberData(nameof(BadChains))]
    public async Task BadReferencesAreRejectedBeforeTheCalculation(string indicatorsJson, string code, string parameter)
    {
        using var response = await CallAsync(await StartAsync(), Args(indicatorsJson));

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(code, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, Param(response));
    }

    // ---- binder ---------------------------------------------------------------------------------------------------

    public static TheoryData<string, string> BadParameters => new()
    {
        { """[{"id":"r","type":"RSI","parameters":{"Nope":1}}]""", "indicators[0].parameters.Nope" },
        { """[{"id":"r","type":"RSI","parameters":{"Period":0}}]""", "indicators[0].parameters.Period" },
        { """[{"id":"r","type":"RSI","parameters":{"Period":10001}}]""", "indicators[0].parameters.Period" },
        { """[{"id":"r","type":"RSI","parameters":{"Period":14.5}}]""", "indicators[0].parameters.Period" },
        { """[{"id":"r","type":"RSI","parameters":{"Period":"14"}}]""", "indicators[0].parameters.Period" },
        { """[{"id":"r","type":"RSI","parameters":{"Period":null}}]""", "indicators[0].parameters.Period" },
        { """[{"id":"r","type":"OBV","parameters":{"Period":1}}]""", "indicators[0].parameters.Period" },
    };

    [Theory]
    [MemberData(nameof(BadParameters))]
    public async Task AWrongParameterIsInvalidIndicatorParameterNamingIt(string indicatorsJson, string parameter)
    {
        using var response = await CallAsync(await StartAsync(), Args(indicatorsJson));

        Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, Param(response));
    }

    [Fact]
    public async Task AnEnumParameterTakesNamesOnly()
    {
        IndicatorCatalogEntry entry = Catalog.Entries.First(e => e.IsRegistered && !e.IsCrossTicker && e.Parameters.Any(p => p.Type == IndicatorParameterReader.EnumType));
        IndicatorParameterDescriptor enumParameter = entry.Parameters.First(p => p.Type == IndicatorParameterReader.EnumType);
        var dispatcher = await StartAsync();

        using var bad = await CallAsync(dispatcher, Args($$$"""[{"id":"x","type":"{{{entry.Type}}}","parameters":{"{{{enumParameter.Name}}}":"NotAValue"}}]"""));
        using var good = await CallAsync(dispatcher, Args($$$"""[{"id":"x","type":"{{{entry.Type}}}","parameters":{"{{{enumParameter.Name.ToLowerInvariant()}}}":"{{{enumParameter.AllowedValues![0].ToUpperInvariant()}}}"}}]"""));

        Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, McpTestSupport.ErrorCodeOf(bad));
        Assert.Contains(enumParameter.AllowedValues![0], McpTestSupport.Structured(bad).GetProperty("hint").GetString());
        Assert.False(McpTestSupport.IsError(good));
    }

    [Fact]
    public async Task EveryRegisteredNonCrossTickerIndicatorCalculatesWithItsDefaults()
    {
        var dispatcher = await StartAsync();
        // A universe-breadth type has no usable default: it needs a UniverseGroupId and the tool refuses the whole call without one (like a missing ComparisonSymbol),
        // so it is left out here. The refusal is tested in UniverseBreadthWithoutValidUniverseGroupId_ReturnsInvalidIndicatorParameter, the equality with the chart path in
        // IndicatorGuiMcpEquivalenceTests.AUniverseBreadthIndicatorGivesTheValuesOfTheChartPathForTheSameGroup.
        string[] types = Catalog.Entries
            .Where(e => e.IsRegistered && !e.IsCrossTicker && !ScreenerIndicatorEligibility.IsUniverseBreadthType(Enum.Parse<IndicatorType>(e.Type)))
            .Select(e => e.Type)
            .ToArray();

        var failed = new List<string>();
        var allNull = new List<string>();
        int succeeded = 0;
        foreach (string[] batch in types.Chunk(16))
        {
            string indicators = "[" + string.Join(",", batch.Select(t => $$$"""{"id":"{{{t}}}","type":"{{{t}}}"}""")) + "]";
            using var response = await CallAsync(dispatcher, Args(indicators, extra: ""","outputTailCount":1"""));
            Assert.False(McpTestSupport.IsError(response));
            foreach (string type in batch)
            {
                JsonElement result = Result(response, type);
                if (result.GetProperty("isSuccessful").GetBoolean())
                {
                    succeeded++;
                }
                else if (result.GetProperty("errorMessage").GetString() != CalculateIndicatorsTool.AllNullMessage)
                {
                    failed.Add($"{type}: {result.GetProperty("errorMessage").GetString()}");
                }
                else
                {
                    allNull.Add(type);
                }
            }
        }

        string[] expectedAllNullOnUniformZigZag =
        [
            nameof(IndicatorType.AscendingTriangle),
            nameof(IndicatorType.BoundaryBreakout),
            nameof(IndicatorType.DarvasBoxSignal),
            nameof(IndicatorType.DescendingTriangle),
            nameof(IndicatorType.DowConfirmation),
            nameof(IndicatorType.FallingWedge),
            nameof(IndicatorType.MarketStructureShift),
            nameof(IndicatorType.NominalCycles),
            nameof(IndicatorType.Pennant),
            nameof(IndicatorType.Rectangle),
            nameof(IndicatorType.RisingWedge),
            nameof(IndicatorType.SSACycle),
            nameof(IndicatorType.SwingChannel),
            nameof(IndicatorType.SwingRetestLevels),
            nameof(IndicatorType.SymmetricTriangle),
            nameof(IndicatorType.TripleReversal),
        ];

        // The synthetic fixture bars are uniform +1.0/-0.5 zig-zags (below 5% pivot swings), so only these pattern/pivot types legitimately return all null; any unexpected AllNull failure fails this check.
        Assert.Empty(failed);
        allNull.Sort(StringComparer.Ordinal);
        Assert.Equal(expectedAllNullOnUniformZigZag, allNull);
        Assert.Equal(types.Length - expectedAllNullOnUniformZigZag.Length, succeeded);
    }

    // ---- arguments, limits, symbols -------------------------------------------------------------------------------

    public static TheoryData<string, string, string> BadShapes => new()
    {
        { """{"symbol":"MSFT","timeFrame":"D1"}""", ToolErrorCodes.InvalidArgument, "indicators" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[]}""", ToolErrorCodes.InvalidArgument, "indicators" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"type":"RSI"}]}""", ToolErrorCodes.InvalidArgument, "indicators[0].id" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a"}]}""", ToolErrorCodes.InvalidArgument, "indicators[0].type" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"RSI","bogus":1}]}""", ToolErrorCodes.InvalidArgument, "indicators[0].bogus" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"RSI","parameters":5}]}""", ToolErrorCodes.InvalidArgument, "indicators[0].parameters" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"RSI","priceSource":"Nope"}]}""", ToolErrorCodes.InvalidArgument, "indicators[0].priceSource" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":["RSI"]}""", ToolErrorCodes.InvalidArgument, "indicators[0]" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":" ","type":"RSI"}]}""", ToolErrorCodes.InvalidArgument, "indicators[0].id" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"RSI"},{"id":"a","type":"SMA"}]}""", ToolErrorCodes.InvalidArgument, "indicators[1].id" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"RSI"}],"outputTailCount":0}""", ToolErrorCodes.InvalidArgument, "outputTailCount" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"RSI"}],"lookbackBars":10001}""", ToolErrorCodes.LimitExceeded, "lookbackBars" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"RSI"}],"outputTailCount":5001}""", ToolErrorCodes.LimitExceeded, "outputTailCount" },
        { """{"symbol":"MSFT","timeFrame":"H1","indicators":[{"id":"a","type":"RSI"}]}""", ToolErrorCodes.UnsupportedTimeFrame, "timeFrame" },
        { """{"symbol":"NOPE","timeFrame":"D1","indicators":[{"id":"a","type":"RSI"}]}""", ToolErrorCodes.SymbolNotFound, "symbol" },
        { """{"symbol":"..\\x","timeFrame":"D1","indicators":[{"id":"a","type":"RSI"}]}""", ToolErrorCodes.InvalidArgument, "symbol" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"NotAnIndicator"}]}""", ToolErrorCodes.UnknownIndicator, "indicators[0].type" },
        { """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"a","type":"5"}]}""", ToolErrorCodes.UnknownIndicator, "indicators[0].type" },
    };

    [Theory]
    [MemberData(nameof(BadShapes))]
    public async Task BadArgumentsAreRejectedWithTheCatalogueCodeAndTheArgumentPath(string argumentsJson, string code, string parameter)
    {
        using var response = await CallAsync(await StartAsync(), argumentsJson);

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(code, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, Param(response));
    }

    [Fact]
    public async Task ATypeDefinedButNotRegisteredIsUnknownIndicatorWithAHint()
    {
        string unregistered = Catalog.Entries.First(e => !e.IsRegistered).Type;

        using var response = await CallAsync(await StartAsync(), Args($$$"""[{"id":"a","type":"{{{unregistered}}}"}]"""));

        Assert.Equal(ToolErrorCodes.UnknownIndicator, McpTestSupport.ErrorCodeOf(response));
        Assert.Contains("cannot be calculated", McpTestSupport.Structured(response).GetProperty("message").GetString());
    }

    [Fact]
    public async Task MoreIndicatorsThanTheLimitAreRejected()
    {
        using var response = await CallAsync(await StartAsync(("MaxIndicatorsPerCall", "2")), Args("""[{"id":"a","type":"RSI"},{"id":"b","type":"SMA"},{"id":"c","type":"EMA"}]"""));

        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal("indicators", Param(response));
    }

    [Fact]
    public async Task AResultLargerThanTheResponseLimitIsLimitExceeded()
    {
        string indicators = "[" + string.Join(",", Enumerable.Range(0, 16).Select(i => $$$"""{"id":"s{{{i}}}","type":"SMA","parameters":{"Period":{{{i + 2}}}}}""")) + "]";

        using var response = await CallAsync(await StartAsync(("MaxResponseBytes", "65536")), Args(indicators, extra: ""","outputTailCount":300"""));

        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(response));
    }

    // ---- cross-ticker ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ACrossTickerIndicatorLoadsAndAlignsItsComparisonSymbol()
    {
        using var response = await CallAsync(await StartAsync(), Args("""[{"id":"c","type":"Correlation","parameters":{"ComparisonSymbol":"aapl"}}]"""));

        Assert.False(McpTestSupport.IsError(response));
        JsonElement result = Result(response, "c");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.GetRawText());
        Assert.Contains("AAPL", result.GetProperty("displayName").GetString());
        Assert.Contains(Values(result.GetProperty("series").EnumerateObject().First().Value), v => v is not null);
    }

    [Fact]
    public async Task PairRatioIsTheChartSymbolsCloseOverTheComparisonSymbolsCloseOfTheSameDate()
    {
        var (primary, _) = await DirectAsync("MSFT", TimeFrame.D1);
        var (comparison, _) = await DirectAsync("AAPL", TimeFrame.D1);
        Dictionary<DateTime, decimal> comparisonClose = comparison.ToDictionary(c => c.Timestamp.Date, c => c.Close);

        using var response = await CallAsync(await StartAsync(),
            Args("""[{"id":"p","type":"PairRatio","parameters":{"ComparisonSymbol":"aapl"}}]""", extra: ""","outputTailCount":20"""));

        Assert.False(McpTestSupport.IsError(response));
        JsonElement result = Result(response, "p");
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), result.GetRawText());
        Assert.Contains("AAPL", result.GetProperty("displayName").GetString());
        decimal?[] returned = Values(result.GetProperty("series").EnumerateObject().First().Value);
        CoreCandleData[] tail = primary.TakeLast(20).ToArray();

        Assert.Equal(tail.Length, returned.Length);
        Assert.Contains(returned, value => value is not null);
        int matchedBars = 0;
        for (int i = 0; i < tail.Length; i++)
        {
            // A bar whose date B does not have is carried forward upstream, so it has no same-date close to compare with.
            if (returned[i] is { } value && comparisonClose.TryGetValue(tail[i].Timestamp.Date, out decimal comparisonValue))
            {
                Assert.Equal(tail[i].Close / comparisonValue, value);
                matchedBars++;
            }
        }

        Assert.True(matchedBars > 0, "no bar had both a returned value and a same-date comparison close");
    }

    [Fact]
    public async Task ACrossTickerIndicatorWithoutAComparisonSymbolIsRejected()
    {
        using var response = await CallAsync(await StartAsync(), Args("""[{"id":"c","type":"Correlation"}]"""));

        Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal("indicators[0].parameters.ComparisonSymbol", Param(response));
    }

    [Fact]
    public async Task AnUnknownComparisonSymbolIsSymbolNotFoundAndTooManyAreLimitExceeded()
    {
        using var unknown = await CallAsync(await StartAsync(), Args("""[{"id":"c","type":"Correlation","parameters":{"ComparisonSymbol":"NOPE"}}]"""));
        using var tooMany = await CallAsync(await StartAsync(("MaxSecondarySymbolsPerCall", "1")),
            Args("""[{"id":"c","type":"Correlation","parameters":{"ComparisonSymbol":"aapl"}},{"id":"d","type":"Correlation","parameters":{"ComparisonSymbol":"7203.T"}}]"""));

        Assert.Equal(ToolErrorCodes.SymbolNotFound, McpTestSupport.ErrorCodeOf(unknown));
        Assert.Equal("indicators[0].parameters.ComparisonSymbol", Param(unknown));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(tooMany));
    }

    [Fact]
    public async Task ComparingASymbolWithItselfNeedsNoSecondaryLoad()
    {
        using var response = await CallAsync(await StartAsync(), Args("""[{"id":"c","type":"Correlation","parameters":{"ComparisonSymbol":"msft"}}]"""));

        Assert.True(Result(response, "c").GetProperty("isSuccessful").GetBoolean());
    }

    // ---- read-only guarantee and listing --------------------------------------------------------------------------

    [Fact]
    public async Task CallsNeverChangeTheDataTree()
    {
        IReadOnlyList<string> before = _fixture.Snapshot();
        var dispatcher = await StartAsync();

        (await CallAsync(dispatcher, Args("""[{"id":"r","type":"RSI"}]"""))).Dispose();
        (await CallAsync(dispatcher, Args("""[{"id":"r","type":"RSI"}]""", timeFrame: "MN1"))).Dispose();
        (await CallAsync(dispatcher, Args("""[{"id":"c","type":"Correlation","parameters":{"ComparisonSymbol":"aapl"}}]""", timeFrame: "W1"))).Dispose();
        (await CallAsync(dispatcher, Args("""[{"id":"r","type":"Nope"}]"""))).Dispose();

        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task TheToolIsListedWithAStrictNestedSchema()
    {
        var dispatcher = await StartAsync();

        using var list = JsonDocument.Parse((await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""", CancellationToken.None))!);

        JsonElement tool = list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "sa_calculate_indicators");
        JsonElement schema = tool.GetProperty("inputSchema");
        Assert.Equal(new[] { "symbol", "timeFrame", "indicators" }, schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).ToArray());
        JsonElement item = schema.GetProperty("properties").GetProperty("indicators").GetProperty("items");
        Assert.False(item.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "id", "type" }, item.GetProperty("required").EnumerateArray().Select(r => r.GetString()).ToArray());
        Assert.All(tool.GetProperty("description").GetString()!, c => Assert.True(c < 128, "descriptions are English (ASCII)"));
    }

    [Theory]
    [InlineData("MarketBreadth")]
    [InlineData("McClellanOscillator")]
    public async Task UniverseBreadthWithAWellFormedGroupIdThatIsNotAWorkspaceGroup_IsNotRefused_AndReportsNoValue(string typeName)
    {
        var dispatcher = await StartAsync();
        string groupId = Guid.NewGuid().ToString("D");

        using var response = await CallAsync(dispatcher, Args($$$"""[{"id":"ub","type":"{{{typeName}}}","parameters":{"UniverseGroupId":"{{{groupId}}}"}}]"""));

        Assert.False(McpTestSupport.IsError(response));
        JsonElement result = Result(response, "ub");
        Assert.False(result.GetProperty("isSuccessful").GetBoolean());
        Assert.Equal(CalculateIndicatorsTool.AllNullMessage, result.GetProperty("errorMessage").GetString());
    }

    [Theory]
    [InlineData("MarketBreadth", """{"id":"mb","type":"MarketBreadth"}""")]
    [InlineData("McClellanOscillator", """{"id":"mc","type":"McClellanOscillator","parameters":{"UniverseGroupId":"00000000-0000-0000-0000-000000000000"}}""")]
    [InlineData("MarketBreadth", """{"id":"mb_ws","type":"MarketBreadth","parameters":{"UniverseGroupId":"   "}}""")]
    public async Task UniverseBreadthWithoutValidUniverseGroupId_ReturnsInvalidIndicatorParameter(string typeName, string indicatorJson)
    {
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, Args($"[{indicatorJson}]"));

        Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal("indicators[0].parameters.UniverseGroupId", Param(response));
        Assert.Contains(typeName, McpTestSupport.Structured(response).GetProperty("message").GetString());
    }

    [Fact]
    public void PartialNonCausalIndicatorWithNonCausalMainSeries_PropagatesNonCausalityWhenSeriesOmitted()
    {
        var plan = new IndicatorChainPlan(Factory);
        IndicatorCatalogEntry macdBase = Catalog.Find(nameof(IndicatorType.MACD))!;

        // 1. Main series ("MacdLine") is non-causal, secondary series ("Signal") is causal -> omitting sourceOutputSeriesName reads Main -> non-causal.
        var mainNonCausalEntry = macdBase with { NonCausalSeries = new[] { "MacdLine" } };
        var upstreamMainNc = new RequestedIndicator(0, "up", mainNonCausalEntry, Default(IndicatorType.MACD), null, null, null, null);
        var smaBase = Catalog.Find(nameof(IndicatorType.SMA))!;
        var downstreamOmitted = new RequestedIndicator(1, "dn", smaBase, Default(IndicatorType.SMA), "up", null, null, null);
        var requestsMain = new[] { upstreamMainNc, downstreamOmitted };
        plan.Apply(requestsMain);

        Assert.Equal(new[] { "SMA" }, plan.NonCausalSeries(downstreamOmitted, requestsMain));
        Assert.Equal(RequestedIndicator.SourceKey, plan.NonCausalCauseOf(downstreamOmitted, requestsMain)?.Argument);

        // 2. Only secondary series ("Signal") is non-causal -> omitting sourceOutputSeriesName reads causal Main ("MACD") -> stays causal.
        var signalNonCausalEntry = macdBase with { NonCausalSeries = new[] { "Signal" } };
        var upstreamSignalNc = new RequestedIndicator(0, "up2", signalNonCausalEntry, Default(IndicatorType.MACD), null, null, null, null);
        var downstreamMain = new RequestedIndicator(1, "dnMain", smaBase, Default(IndicatorType.SMA), "up2", null, null, null);
        var requestsSignal = new[] { upstreamSignalNc, downstreamMain };
        plan.Apply(requestsSignal);

        Assert.Empty(plan.NonCausalSeries(downstreamMain, requestsSignal));
        Assert.Null(plan.NonCausalCauseOf(downstreamMain, requestsSignal));
    }

    [Fact]
    public async Task QuarantinedPrimaryAndComparisonSymbols_ReturnDataUnavailable()
    {
        StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcvBars(
            _fixture.DailyDirectory,
            "MSFT",
            (new DateTime(2026, 1, 5), 100.0m, 105.0m, 95.0m, -1.0m, 1000L));
        using (var db = new DuckDBConnectionManager())
        {
            var store = new OhlcQuarantineStore(db, Microsoft.Extensions.Options.Options.Create(_fixture.Settings));
            await store.ReconcileSymbolAsync("MSFT");
        }

        var dispatcher = await StartAsync();
        using JsonDocument primary = await CallAsync(dispatcher, Args("""[{"id":"s","type":"SMA","parameters":{"Period":5}}]""", "MSFT"));
        Assert.True(McpTestSupport.IsError(primary));
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(primary));

        using JsonDocument comparison = await CallAsync(dispatcher, Args("""[{"id":"c","type":"Correlation","parameters":{"ComparisonSymbol":"MSFT"}}]""", "AAPL"));
        Assert.True(McpTestSupport.IsError(comparison));
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(comparison));
    }
}

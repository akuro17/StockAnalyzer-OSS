using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// sa_get_portfolio_summary and sa_analyze_portfolio_risk (owner decisions U-06, U-07) through the real composition: the saved portfolio files are read as the application reads them,
/// valued at the stored prices, and the risk figures are those of <see cref="PortfolioRiskCalculator"/> on the same bars.
/// </summary>
public sealed class PortfolioToolsTests : IDisposable
{
    private const int Days = 120;
    private static readonly DateTimeOffset Day1 = new(2024, 1, 2, 0, 0, 0, TimeSpan.Zero);

    private static readonly decimal[] MsftCloses = Enumerable.Range(0, Days).Select(i => Math.Round(100m + (decimal)(10 * Math.Sin(i / 6.0)), 2)).ToArray();
    private static readonly decimal[] ToyotaCloses = Enumerable.Range(0, Days).Select(i => Math.Round(2000m + (decimal)(150 * Math.Cos(i / 8.0)), 1)).ToArray();

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(Days, "MSFT", "7203.T");
    private readonly string _portfolioRoot = Path.Combine(Path.GetTempPath(), "sa_portfolio_tools_" + Guid.NewGuid().ToString("N"));
    private readonly DuckDBConnectionManager _database = new();
    private readonly List<McpServerRuntime> _runtimes = new();

    public PortfolioToolsTests()
    {
        Directory.CreateDirectory(_portfolioRoot);
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, "MSFT", MsftCloses);
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, "7203-T", ToyotaCloses);
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _database.Dispose();
        _fixture.Dispose();
        Directory.Delete(_portfolioRoot, recursive: true);
    }

    private sealed class UnavailablePortfolioSource : IReadOnlyPortfolioSource
    {
        public Task<PortfolioReadResult> LoadAsync(CancellationToken cancellationToken = default)
            => throw new DataUnavailableException("The portfolio is being saved.");
    }

    private async Task SaveAsync(params Transaction[] transactions)
    {
        Portfolio portfolio = new PortfolioManager().RebuildPortfolio(0m, transactions);
        using var repository = new UserPortfolioRepository(_portfolioRoot);
        await repository.SavePortfolioAsync(portfolio);
    }

    private async Task<McpMessageDispatcher> StartAsync(IReadOnlyPortfolioSource? source = null)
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
            new LogSink(new StringWriter()),
            portfolioSource: source ?? new FileReadOnlyPortfolioSource(Path.Combine(_portfolioRoot, "Portfolios"), _database));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string tool, string arguments = "{}")
        => (await McpTestSupport.CallAsync(dispatcher, tool, arguments))!;

    private static Transaction Deposit(decimal amount, CurrencyCode? currency = null, ExchangeRate? rate = null)
        => new(Day1, TransactionType.Deposit, null, 0m, 0m, amount, price: currency is { } c ? new Money(0m, c) : null, appliedRate: rate);

    private static Transaction Trade(TransactionType type, string ticker, decimal quantity, decimal price, int day, CurrencyCode? currency = null)
        => new(Day1.AddDays(day), type, ticker, quantity, price, 0m, price: currency is { } c ? new Money(price, c) : null, commission: currency is { } c2 ? new Money(0m, c2) : null);

    private static JsonElement Position(JsonDocument response, string ticker, bool isShort = false)
        => McpTestSupport.Structured(response).GetProperty("positions").EnumerateArray()
            .Single(p => p.GetProperty("ticker").GetString() == ticker && p.GetProperty("isShort").GetBoolean() == isShort);

    // ---- sa_get_portfolio_summary -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Summary_ValuesTheOpenPositionsAtTheLatestStoredCloseByTheApplicationsOwnValuation()
    {
        await SaveAsync(Deposit(1_000_000m), Trade(TransactionType.Long, "MSFT", 10m, 100m, 1), Trade(TransactionType.Short, "7203-T", 3m, 2100m, 2));
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_get_portfolio_summary");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        decimal msft = MsftCloses[^1];
        decimal toyota = ToyotaCloses[^1];
        JsonElement result = McpTestSupport.Structured(response);
        Assert.True(result.GetProperty("portfolioFound").GetBoolean());
        Assert.Equal("JPY", result.GetProperty("baseCurrency").GetString());
        JsonElement longPosition = Position(response, "MSFT");
        Assert.Equal(msft, longPosition.GetProperty("latestPrice").GetDecimal());
        Assert.Equal(10m * msft, longPosition.GetProperty("marketValueInBase").GetDecimal());
        Assert.Equal(10m * (msft - 100m), longPosition.GetProperty("unrealizedPLInBase").GetDecimal());
        JsonElement shortPosition = Position(response, "7203-T", isShort: true);
        Assert.Equal(-3m * toyota, shortPosition.GetProperty("marketValueInBase").GetDecimal());
        Assert.Equal(3m * (2100m - toyota), shortPosition.GetProperty("unrealizedPLInBase").GetDecimal());

        JsonElement metrics = result.GetProperty("metrics");
        decimal cash = 1_000_000m - (10m * 100m) + (3m * 2100m);
        Assert.Equal(cash, metrics.GetProperty("cashBalance").GetDecimal());
        Assert.Equal(cash + (10m * msft) - (3m * toyota), metrics.GetProperty("totalValue").GetDecimal());
        Assert.Equal((10m * (msft - 100m)) + (3m * (2100m - toyota)), metrics.GetProperty("totalUnrealizedPL").GetDecimal());
        Assert.Equal(0, result.GetProperty("unconvertedCurrencies").GetArrayLength());
    }

    [Fact]
    public async Task Summary_ARealizedTradeIsInTheRebuiltClosedPositionsAndRealizedProfit()
    {
        await SaveAsync(Deposit(1_000_000m), Trade(TransactionType.Long, "MSFT", 10m, 100m, 1), Trade(TransactionType.ExitLong, "MSFT", 4m, 130m, 3));
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_get_portfolio_summary");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(1, result.GetProperty("closedPositionCount").GetInt32());
        Assert.Equal(120m, result.GetProperty("metrics").GetProperty("totalRealizedPL").GetDecimal());
        Assert.Equal(6m, Position(response, "MSFT").GetProperty("quantity").GetDecimal());
    }

    [Fact]
    public async Task Summary_AHoldingInAnotherCurrencyIsConvertedByTheRateTheUsersTransactionsApplied_AndOneWithoutARateIsListed()
    {
        var usdToJpy = new ExchangeRate(CurrencyCode.USD, CurrencyCode.JPY, 150m, new DateTime(2024, 1, 2));
        var eur = new CurrencyCode("EUR");
        await SaveAsync(
            Deposit(1_000_000m),
            Deposit(10_000m, CurrencyCode.USD, usdToJpy),
            Deposit(5_000m, eur),
            Trade(TransactionType.Long, "MSFT", 10m, 100m, 1, CurrencyCode.USD),
            Trade(TransactionType.Long, "7203-T", 2m, 90m, 2, eur));
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument inJpy = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"jpy"}""");
        using JsonDocument inUsd = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"USD"}""");

        decimal msft = MsftCloses[^1];
        JsonElement jpy = McpTestSupport.Structured(inJpy);
        Assert.Equal(new[] { "EUR" }, jpy.GetProperty("unconvertedCurrencies").EnumerateArray().Select(c => c.GetString()).ToArray());
        Assert.True(Position(inJpy, "MSFT").GetProperty("convertedToBase").GetBoolean());
        Assert.Equal(10m * msft * 150m, Position(inJpy, "MSFT").GetProperty("marketValueInBase").GetDecimal());
        Assert.False(Position(inJpy, "7203-T").GetProperty("convertedToBase").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Position(inJpy, "7203-T").GetProperty("marketValueInBase").ValueKind);
        Assert.Contains(jpy.GetProperty("exchangeRates").EnumerateArray(), r => r.GetProperty("baseCurrency").GetString() == "USD" && r.GetProperty("rate").GetDecimal() == 150m);

        JsonElement usd = McpTestSupport.Structured(inUsd);
        Assert.Equal(10m * msft, Position(inUsd, "MSFT").GetProperty("marketValueInBase").GetDecimal());
        Assert.Equal(new[] { "EUR" }, usd.GetProperty("unconvertedCurrencies").EnumerateArray().Select(c => c.GetString()).ToArray());
    }

    [Fact]
    public async Task Summary_NoSavedPortfolioIsAnEmptyAnswerAndNothingIsCreated()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_get_portfolio_summary");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.False(result.GetProperty("portfolioFound").GetBoolean());
        Assert.Equal(0, result.GetProperty("positions").GetArrayLength());
        Assert.Equal(0m, result.GetProperty("metrics").GetProperty("totalValue").GetDecimal());
        Assert.False(Directory.Exists(Path.Combine(_portfolioRoot, "Portfolios")));
    }

    [Fact]
    public async Task Summary_APositionWithoutAStoredPriceIsValuedAtItsCostAndSaysSo()
    {
        await SaveAsync(Deposit(1_000_000m), Trade(TransactionType.Long, "NOPRICE", 5m, 200m, 1));
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_get_portfolio_summary");

        JsonElement position = Position(response, "NOPRICE");
        Assert.False(position.GetProperty("priceAvailable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, position.GetProperty("latestPrice").ValueKind);
        Assert.Equal(1000m, position.GetProperty("marketValueInBase").GetDecimal());
        Assert.Equal(0m, position.GetProperty("unrealizedPLInBase").GetDecimal());
    }

    [Theory]
    [InlineData("""{"baseCurrency":"YEN1"}""")]
    [InlineData("""{"baseCurrency":"J1Y"}""")]
    [InlineData("""{"baseCurrency":""}""")]
    public async Task Summary_ABaseCurrencyThatIsNotAThreeLetterCodeIsInvalid(string arguments)
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_get_portfolio_summary", arguments);

        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(response));
        Assert.Equal("baseCurrency", McpTestSupport.Structured(response).GetProperty("param").GetString());
    }

    [Theory]
    [InlineData("sa_get_portfolio_summary")]
    [InlineData("sa_analyze_portfolio_risk")]
    public async Task APortfolioBeingSavedIsDataUnavailableNotAnEmptyAnswer(string tool)
    {
        McpMessageDispatcher dispatcher = await StartAsync(new UnavailablePortfolioSource());

        using JsonDocument response = await CallAsync(dispatcher, tool);

        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.ErrorCodeOf(response));
    }

    // ---- sa_analyze_portfolio_risk ------------------------------------------------------------------------------------------------

    private static IReadOnlyList<CandleData> Bars(decimal[] closes, int count)
        => closes.Select((close, i) => new CandleData(new DateTime(2024, 1, 1).AddDays(i), close, close, close, close, 1000)).TakeLast(count).ToList();

    [Fact]
    public async Task Risk_IsThePortfolioRiskCalculatorOnTheSameBarsAndTheApplicationsMarketValues()
    {
        await SaveAsync(Deposit(1_000_000m), Trade(TransactionType.Long, "MSFT", 10m, 100m, 1), Trade(TransactionType.Short, "7203-T", 3m, 2100m, 2));
        McpMessageDispatcher dispatcher = await StartAsync();
        const int Lookback = 90;

        using JsonDocument response = await CallAsync(dispatcher, "sa_analyze_portfolio_risk", $$"""{"lookbackBars":{{Lookback}},"confidenceLevel":0.9}""");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        var candles = new Dictionary<string, IReadOnlyList<CandleData>> { ["MSFT"] = Bars(MsftCloses, Lookback), ["7203-T"] = Bars(ToyotaCloses, Lookback) };
        PortfolioRiskResult expected = PortfolioRiskCalculator.Calculate(
            new[] { new PortfolioExposure("7203-T", -3m * ToyotaCloses[^1]), new PortfolioExposure("MSFT", 10m * MsftCloses[^1]) }, candles, 0.9); // the tool lists the positions by key: 7203-T_Short, MSFT
        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(expected.GrossExposure, result.GetProperty("grossExposure").GetDecimal());
        Assert.Equal(expected.NetExposure, result.GetProperty("netExposure").GetDecimal());
        Assert.Equal(expected.CommonDateCount, result.GetProperty("commonDateCount").GetInt32());
        Assert.Equal(expected.ValueAtRisk, result.GetProperty("valueAtRisk").GetDecimal());
        Assert.Equal(expected.ConditionalValueAtRisk, result.GetProperty("conditionalValueAtRisk").GetDecimal());
        Assert.Equal(expected.PortfolioVolatility, result.GetProperty("portfolioVolatility").GetDecimal());
        JsonElement[] contributions = result.GetProperty("contributions").EnumerateArray().ToArray();
        Assert.Equal(expected.Contributions.Select(c => c.Symbol), contributions.Select(c => c.GetProperty("symbol").GetString()));
        Assert.Equal(expected.Contributions.Select(c => c.Weight), contributions.Select(c => c.GetProperty("weight").GetDecimal()));
        Assert.True(contributions.Single(c => c.GetProperty("symbol").GetString() == "7203-T").GetProperty("weight").GetDecimal() < 0m);
        Assert.Equal(5, result.GetProperty("definitions").GetArrayLength());
    }

    [Fact]
    public async Task Risk_AHoldingWithoutAPriceOrARateIsExcludedWithItsReasonAndTheRestIsStillCalculated()
    {
        await SaveAsync(
            Deposit(1_000_000m), Deposit(5_000m, new CurrencyCode("EUR")),
            Trade(TransactionType.Long, "MSFT", 10m, 100m, 1),
            Trade(TransactionType.Long, "NOPRICE", 5m, 200m, 2),
            Trade(TransactionType.Long, "7203-T", 2m, 90m, 3, new CurrencyCode("EUR")));
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_analyze_portfolio_risk");

        JsonElement result = McpTestSupport.Structured(response);
        var reasons = result.GetProperty("excludedSymbols").EnumerateArray().ToDictionary(e => e.GetProperty("symbol").GetString()!, e => e.GetProperty("reason").GetString());
        Assert.Equal("No stored price", reasons["NOPRICE"]);
        Assert.Equal("No exchange rate to base currency", reasons["7203-T"]);
        Assert.Equal("MSFT", Assert.Single(result.GetProperty("contributions").EnumerateArray()).GetProperty("symbol").GetString());
        Assert.Equal(1m, result.GetProperty("contributions")[0].GetProperty("weight").GetDecimal());
        Assert.Equal(new[] { "EUR" }, result.GetProperty("unconvertedCurrencies").EnumerateArray().Select(c => c.GetString()).ToArray());
    }

    [Fact]
    public async Task Risk_ABenchmarkAddsTheBeta_AndABadConfidenceLevelOrBenchmarkIsRefused()
    {
        await SaveAsync(Deposit(1_000_000m), Trade(TransactionType.Long, "MSFT", 10m, 100m, 1), Trade(TransactionType.Long, "7203-T", 3m, 2100m, 2));
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument withBenchmark = await CallAsync(dispatcher, "sa_analyze_portfolio_risk", """{"benchmark":"msft"}""");
        using JsonDocument without = await CallAsync(dispatcher, "sa_analyze_portfolio_risk");
        using JsonDocument badLevel = await CallAsync(dispatcher, "sa_analyze_portfolio_risk", """{"confidenceLevel":0.2}""");
        using JsonDocument badBenchmark = await CallAsync(dispatcher, "sa_analyze_portfolio_risk", """{"benchmark":"NOSUCH"}""");

        Assert.Equal(JsonValueKind.Number, McpTestSupport.Structured(withBenchmark).GetProperty("beta").ValueKind);
        Assert.False(McpTestSupport.Structured(without).TryGetProperty("beta", out _));
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(badLevel));
        Assert.Equal("confidenceLevel", McpTestSupport.Structured(badLevel).GetProperty("param").GetString());
        Assert.Equal("SYMBOL_NOT_FOUND", McpTestSupport.ErrorCodeOf(badBenchmark));
    }

    [Fact]
    public async Task Risk_NoSavedPortfolioHasNoFiguresAndAnExplanation()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_analyze_portfolio_risk");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.False(result.GetProperty("portfolioFound").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("valueAtRisk").ValueKind);
        Assert.NotEqual(0, result.GetProperty("notes").GetArrayLength());
    }

    // ---- MP3: market FX valuation (spec 6.4) --------------------------------------------------------------------------------------

    private async Task<McpMessageDispatcher> StartWithFixtureAsync(
        ReadOnlyDataTreeFixture fixture,
        IReadOnlyPortfolioSource? source = null,
        params (string Key, string Value)[] extraConfig)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(fixture);
        foreach ((string key, string value) in extraConfig)
        {
            values[key] = value;
        }

        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()),
            portfolioSource: source ?? new FileReadOnlyPortfolioSource(Path.Combine(_portfolioRoot, "Portfolios"), _database));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static Transaction DepositAt(int dayOffset, decimal amount, CurrencyCode currency, ExchangeRate? rate = null)
        => new(Day1.AddDays(dayOffset), TransactionType.Deposit, null, 0m, 0m, amount, price: new Money(0m, currency), appliedRate: rate);

    private static void AssertClose(decimal expected, decimal actual, decimal tolerance)
        => Assert.True(Math.Abs(expected - actual) <= tolerance, $"Expected {expected} +- {tolerance}, got {actual}.");

    private static string[] FormatRates(JsonDocument response, bool expectSourceKey)
        => McpTestSupport.Structured(response).GetProperty("exchangeRates").EnumerateArray().Select(r =>
        {
            string pair = $"{r.GetProperty("baseCurrency").GetString()}->{r.GetProperty("quoteCurrency").GetString()}";
            bool hasSource = r.TryGetProperty("source", out JsonElement source);
            Assert.Equal(expectSourceKey, hasSource);
            if (!expectSourceKey)
            {
                Assert.False(r.TryGetProperty("symbol", out _));
                return pair;
            }

            string src = source.GetString()!;
            if (src == "market")
            {
                Assert.True(r.TryGetProperty("symbol", out JsonElement sym) && !string.IsNullOrEmpty(sym.GetString()));
                return $"{pair}(m)";
            }

            Assert.Equal("transaction", src);
            Assert.False(r.TryGetProperty("symbol", out _));
            return $"{pair}(t)";
        }).ToArray();

    [Fact]
    public async Task Summary_TwoCurrencies_MatchesTransactionsAndMarketVectors()
    {
        DateTime rateDay = new(2024, 1, 5);
        await SaveAsync(
            DepositAt(0, 6_000m, CurrencyCode.USD),
            DepositAt(1, 642_824m, CurrencyCode.JPY, new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.00622255m, rateDay)));

        using ReadOnlyDataTreeFixture fxFixture = ReadOnlyDataTreeFixture.Create(1, "JPY=X");
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fxFixture.DailyDirectory, "JPY=X", new[] { (new DateTime(2024, 2, 1), 150m) });
        McpMessageDispatcher dispatcher = await StartWithFixtureAsync(fxFixture);

        using JsonDocument txJpy = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"JPY","exchangeRateSource":"transactions"}""");
        using JsonDocument mktJpy = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"JPY","exchangeRateSource":"market"}""");
        using JsonDocument mktUsd = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"USD","exchangeRateSource":"market"}""");

        AssertClose(1607058.91976762m, McpTestSupport.Structured(txJpy).GetProperty("metrics").GetProperty("totalValue").GetDecimal(), 1e-6m);
        AssertClose(1542824m, McpTestSupport.Structured(mktJpy).GetProperty("metrics").GetProperty("totalValue").GetDecimal(), 1e-6m);
        AssertClose(10285.4933333333m, McpTestSupport.Structured(mktUsd).GetProperty("metrics").GetProperty("totalValue").GetDecimal(), 1e-9m);

        using JsonDocument omitted = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"JPY"}""");
        Assert.Equal(McpTestSupport.Structured(omitted).GetRawText(), McpTestSupport.Structured(txJpy).GetRawText());
    }

    [Theory]
    [InlineData("transactions", false, false, 450000, new[] { "EUR->USD", "JPY->USD", "USD->JPY" }, null)]
    [InlineData("market", false, false, 450000, new[] { "EUR->USD(t)", "JPY->USD(t)", "USD->JPY(t)" }, new[] { "EUR", "JPY" })]
    [InlineData("market", true, false, 465000, new[] { "EUR->USD(t)", "JPY->USD(m)" }, new[] { "EUR" })]
    [InlineData("market", false, true, 464285.714285714, new[] { "EUR->USD(m)", "JPY->USD(t)", "USD->JPY(t)" }, new[] { "JPY" })]
    [InlineData("market", true, true, 480000, new[] { "EUR->USD(m)", "JPY->USD(m)" }, new string[0])]
    public async Task Summary_ThreeCurrencies_MatchesRateOverlayAndMissingMarketRatesMatrix(
        string mode,
        bool seedJpy,
        bool seedEur,
        double expectedTotal,
        string[] expectedRates,
        string[]? expectedMissing)
    {
        DateTime d2 = new(2024, 1, 2);
        DateTime d3 = new(2024, 1, 3);
        await SaveAsync(
            DepositAt(0, 1_000m, CurrencyCode.USD),
            DepositAt(1, 1_000m, CurrencyCode.EUR, new ExchangeRate(CurrencyCode.EUR, CurrencyCode.USD, 1.10m, d2)),
            DepositAt(2, 150_000m, CurrencyCode.JPY, new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.007m, d3)));

        var entries = new List<string>();
        if (seedJpy) entries.Add("JPY=X");
        if (seedEur) entries.Add("EURUSD=X");
        using ReadOnlyDataTreeFixture fxFixture = ReadOnlyDataTreeFixture.Create(1, entries.ToArray());
        if (seedJpy) ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fxFixture.DailyDirectory, "JPY=X", new[] { (new DateTime(2024, 2, 1), 150m) });
        if (seedEur) ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fxFixture.DailyDirectory, "EURUSD=X", new[] { (new DateTime(2024, 2, 1), 1.20m) });
        McpMessageDispatcher dispatcher = await StartWithFixtureAsync(fxFixture);

        using JsonDocument response = await CallAsync(dispatcher, "sa_get_portfolio_summary", $$"""{"baseCurrency":"JPY","exchangeRateSource":"{{mode}}"}""");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        JsonElement result = McpTestSupport.Structured(response);
        AssertClose((decimal)expectedTotal, result.GetProperty("metrics").GetProperty("totalValue").GetDecimal(), 1e-6m);
        Assert.Equal(expectedRates, FormatRates(response, expectSourceKey: mode == "market"));
        if (expectedMissing is null)
        {
            Assert.False(result.TryGetProperty("missingMarketRates", out _));
        }
        else
        {
            Assert.Equal(expectedMissing, result.GetProperty("missingMarketRates").EnumerateArray().Select(x => x.GetString()!).ToArray());
        }
    }

    [Theory]
    [InlineData("jpy_only", "JPY", false, new string[0])]
    [InlineData("usd_only", "USD", false, new string[0])]
    [InlineData("empty", "JPY", false, new string[0])]
    [InlineData("usd_only", "JPY", false, new[] { "JPY" })]
    [InlineData("jpy_only", "USD", false, new[] { "JPY" })]
    [InlineData("usd_only", "JPY", true, new string[0])]
    [InlineData("eur_withdrawn_jpy_only", "JPY", false, new string[0])]
    public async Task Summary_MarketMode_LookupConditionMatchesSingleCurrencyAndMissingRules(
        string scenario,
        string baseCurrency,
        bool seedJpy150,
        string[] expectedMissing)
    {
        if (scenario == "jpy_only")
        {
            await SaveAsync(DepositAt(0, 100_000m, CurrencyCode.JPY));
        }
        else if (scenario == "usd_only")
        {
            await SaveAsync(DepositAt(0, 1_000m, CurrencyCode.USD));
        }
        else if (scenario == "eur_withdrawn_jpy_only")
        {
            await SaveAsync(
                DepositAt(0, 100_000m, CurrencyCode.JPY),
                DepositAt(1, 500m, CurrencyCode.EUR, new ExchangeRate(CurrencyCode.EUR, CurrencyCode.USD, 1.10m, new DateTime(2024, 1, 2))),
                new Transaction(Day1.AddDays(2), TransactionType.Withdrawal, null, 0m, 0m, 500m, price: new Money(0m, CurrencyCode.EUR)));
        }

        using ReadOnlyDataTreeFixture fxFixture = seedJpy150 ? ReadOnlyDataTreeFixture.Create(1, "JPY=X") : ReadOnlyDataTreeFixture.Create(1);
        if (seedJpy150) ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fxFixture.DailyDirectory, "JPY=X", new[] { (new DateTime(2024, 2, 1), 150m) });
        McpMessageDispatcher dispatcher = await StartWithFixtureAsync(fxFixture);

        using JsonDocument response = await CallAsync(dispatcher, "sa_get_portfolio_summary", $$"""{"baseCurrency":"{{baseCurrency}}","exchangeRateSource":"market"}""");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(expectedMissing, result.GetProperty("missingMarketRates").EnumerateArray().Select(x => x.GetString()!).ToArray());
        if (seedJpy150 && scenario == "usd_only")
        {
            AssertClose(150_000m, result.GetProperty("metrics").GetProperty("totalValue").GetDecimal(), 1e-6m);
        }
    }

    [Fact]
    public async Task Summary_MarketMode_ZeroCloseIsTreatedAsMissing_AndInvalidSourceIsInvalidArgument()
    {
        await SaveAsync(DepositAt(0, 1_000m, CurrencyCode.USD));
        using ReadOnlyDataTreeFixture fxFixture = ReadOnlyDataTreeFixture.Create(1, "JPY=X");
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fxFixture.DailyDirectory, "JPY=X", new[] { (new DateTime(2024, 2, 1), 0m) });
        McpMessageDispatcher dispatcher = await StartWithFixtureAsync(fxFixture);

        using JsonDocument zeroClose = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"JPY","exchangeRateSource":"market"}""");
        Assert.Equal(new[] { "JPY" }, McpTestSupport.Structured(zeroClose).GetProperty("missingMarketRates").EnumerateArray().Select(x => x.GetString()!).ToArray());

        using JsonDocument invalid = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"exchangeRateSource":"live"}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(invalid));
    }

    [Fact]
    public async Task MarketRateSettings_DefaultAndUsdjpyStartCleanly_AndUseCanonicalSpelling()
    {
        await SaveAsync(DepositAt(0, 1_000m, CurrencyCode.USD));
        using ReadOnlyDataTreeFixture fxFixture = ReadOnlyDataTreeFixture.Create(1, "USDJPY=X");
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fxFixture.DailyDirectory, "USDJPY=X", new[] { (new DateTime(2024, 2, 1), 150m) });

        // Default JPY=X / EURUSD=X and custom lowercase usdjpy=x both start cleanly and look up canonical USDJPY=X.
        McpMessageDispatcher defaults = await StartWithFixtureAsync(fxFixture);
        McpMessageDispatcher custom = await StartWithFixtureAsync(fxFixture, null,
            ($"{PortfolioMarketRateSettings.SectionName}:Jpy:Symbol", "usdjpy=x"));

        Assert.NotNull(defaults);
        using JsonDocument response = await CallAsync(custom, "sa_get_portfolio_summary", """{"baseCurrency":"JPY","exchangeRateSource":"market"}""");
        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        AssertClose(150_000m, McpTestSupport.Structured(response).GetProperty("metrics").GetProperty("totalValue").GetDecimal(), 1e-6m);
        Assert.Equal("USDJPY=X", McpTestSupport.Structured(response).GetProperty("exchangeRates")[0].GetProperty("symbol").GetString());
    }

    [Theory]
    [InlineData("Jpy:Symbol", "")]
    [InlineData("Jpy:Symbol", "   ")]
    [InlineData("Jpy:Symbol", "../JPY=X")]
    [InlineData("Jpy:Symbol", "A/B")]
    [InlineData("Jpy:Symbol", "A\\B")]
    [InlineData("Jpy:Symbol", "A:B")]
    [InlineData("Jpy:Symbol", "A+B")]
    [InlineData("Jpy:Symbol", "A*B")]
    [InlineData("Eur:Symbol", "EUR\nUSD")]
    [InlineData("Eur:Direction", "NotADirection")]
    [InlineData("Jpy:Direction", "99")]
    public async Task MarketRateSettings_InvalidSymbolOrDirection_FailsStartupNamingKeyWithExit2(string relativeKey, string badValue)
    {
        string fullKey = $"{PortfolioMarketRateSettings.SectionName}:{relativeKey}";
        using ReadOnlyDataTreeFixture fxFixture = ReadOnlyDataTreeFixture.Create(1);
        var error = Assert.Throws<PortfolioMarketRateSettingsException>(() =>
        {
            Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(fxFixture);
            values[fullKey] = badValue;
            McpServerComposition.Create(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new LogSink(new StringWriter()));
        });
        Assert.Contains(fullKey, error.Message);

        // End-to-end exit code 2 check via isolated mcp_server_settings.json (representative case to keep suite fast).
        if (relativeKey == "Jpy:Direction" && badValue == "NotADirection")
        {
            string tempRoot = TestDataIsolationBootstrap.NewTempDirectory("McpFxSettingsExit2");
            try
            {
                string configDir = Path.Combine(tempRoot, "Config");
                Directory.CreateDirectory(configDir);
                File.WriteAllText(
                    Path.Combine(configDir, McpServerSettings.UserConfigFileName),
                    """{"AiIntegration":{"PortfolioMarketRates":{"Jpy":{"Symbol":"JPY=X","Direction":"NotADirection"}}}}""");

                using Process process = McpServerHostTests.StartIsolatedServer(tempRoot, "--help");
                process.StandardInput.Close();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                Task<string> stderrTask = McpServerHostTests.ErrorOutputAsync(process).WaitAsync(cts.Token);
                await process.WaitForExitAsync(cts.Token);

                Assert.Equal(2, process.ExitCode);
                Assert.Contains(fullKey, await stderrTask);
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { /* best-effort cleanup */ }
            }
        }
    }

    [Fact]
    public void MarketRateSettings_OverLengthSymbol_FailsStartupNamingKey()
    {
        string fullKey = $"{PortfolioMarketRateSettings.SectionName}:Jpy:Symbol";
        using ReadOnlyDataTreeFixture fxFixture = ReadOnlyDataTreeFixture.Create(1);
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(fxFixture);
        values[fullKey] = new string('A', TickerSymbol.MaxLength + 1);

        var error = Assert.Throws<PortfolioMarketRateSettingsException>(() =>
            McpServerComposition.Create(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new LogSink(new StringWriter())));

        Assert.Contains(fullKey, error.Message);
    }

    [Fact]
    public async Task SummaryAndRisk_ToolDescriptionsAndCompactHintsAreUnchangedByMp3()
    {
        using ReadOnlyDataTreeFixture fxFixture = ReadOnlyDataTreeFixture.Create(1);
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(fxFixture);
        using McpServerRuntime runtime = McpServerComposition.Create(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        var summaryTool = runtime.Tools.Tools.Single(t => t.Tool.Name == "sa_get_portfolio_summary").Tool;
        var riskTool = runtime.Tools.Tools.Single(t => t.Tool.Name == "sa_analyze_portfolio_risk").Tool;

        Assert.Equal("Returns the saved portfolio's valuation, cash balances, open positions in baseCurrency (default JPY), exchange rates, and optional closedPositions/transactions history (limit default 200/200). Read-only. Docs: stockanalyzer://docs/tools/sa_get_portfolio_summary", summaryTool.Description);
        Assert.Equal("Pass a smaller limit, or set includeClosedPositions / includeTransactions to false.", summaryTool.CompactUsageHint);
        Assert.DoesNotContain("exchangeRateSource", summaryTool.Description);
        Assert.DoesNotContain("missingMarketRates", summaryTool.Description);
        Assert.DoesNotContain("exchangeRateSource", riskTool.Description);
    }
}

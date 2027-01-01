using System.Diagnostics;
using System.IO;
using System.Text;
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
using StockAnalyzer.McpServer.Tools;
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

    private sealed class FixedPortfolioSource(Portfolio portfolio) : IReadOnlyPortfolioSource
    {
        public Task<PortfolioReadResult> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new PortfolioReadResult(true, portfolio));
    }

    private static Position FxPosition(string ticker, CurrencyCode currency, decimal quantity = 1m, bool isShort = false)
        => new(ticker, quantity, 1m, isShort, new Money(1m, currency));

    private static Portfolio FxPortfolio(Position[] positions, ExchangeRate[] rates,
        CurrencyCode? cash = null, CurrencyCode? realized = null)
        => new(0m, positions.ToDictionary(p => p.Ticker + (p.IsShort ? "_Short" : "")),
            rates.Select((rate, i) => DepositAt(i, 0m, rate.BaseCurrency, rate)).ToArray(),
            cashBalances: cash is { } c ? new Dictionary<CurrencyCode, decimal> { [c] = 100m } : null,
            realizedPnLByCurrency: realized is { } z ? new Dictionary<CurrencyCode, decimal> { [z] = 2m } : null);

    private static void AssertObservedRates(JsonElement result, params ExchangeRate[] expected)
    {
        Assert.Equal(new[] { "exchangeRateSource", "exchangeRates" }, result.EnumerateObject().TakeLast(2).Select(p => p.Name).ToArray());
        Assert.Equal("transactions", result.GetProperty("exchangeRateSource").GetString());
        JsonElement[] rates = result.GetProperty("exchangeRates").EnumerateArray().ToArray();
        Assert.Equal(expected.Length, rates.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(new[] { "currency", "quoteCurrency", "rate", "asOf" }, rates[i].EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(expected[i].BaseCurrency.Value, rates[i].GetProperty("currency").GetString());
            Assert.Equal(expected[i].QuoteCurrency.Value, rates[i].GetProperty("quoteCurrency").GetString());
            Assert.Equal(expected[i].Rate, rates[i].GetProperty("rate").GetDecimal());
            if (expected[i].AsOf == default)
                Assert.Equal(JsonValueKind.Null, rates[i].GetProperty("asOf").ValueKind);
            else
                Assert.Equal(expected[i].AsOf.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), rates[i].GetProperty("asOf").GetString());
        }
    }

    [Fact]
    public async Task Risk_AbsentAndSavedEmptyAppendOnlyTheNewFields()
    {
        // Pre-change JSON-RPC snapshot of the empty risk response, including its notes, ordering and nulls.
        const string legacy = """{"portfolioFound":false,"baseCurrency":"JPY","periodUnit":"bars","lookbackBars":200,"confidenceLevel":0.95,"grossExposure":0,"netExposure":0,"commonDateCount":0,"valueAtRisk":null,"conditionalValueAtRisk":null,"portfolioVolatility":null,"contributions":[],"excludedSymbols":[],"unconvertedCurrencies":[],"definitions":["weight = signed market value in the base currency / gross exposure (sum of absolute values); a symbol held long and short is netted","portfolio return per bar = sum of weight x simple return of the symbol, on the dates every held symbol has a return","valueAtRisk = -(return at index k of the ascending-sorted portfolio returns), k = clamp(floor((1 - confidenceLevel) x commonDateCount), 0, commonDateCount - 1) (tailIndex)","conditionalValueAtRisk = -(mean of the k \u002B 1 worst portfolio returns); the tailComponentCVaR values sum to it","portfolioVolatility = sqrt(w\u0027 S w) with S the sample covariance (N-1) of the symbols\u0027 returns, per bar, not annualized; componentVolatility = weight x marginalVolatility, marginalVolatility = (S w) / portfolioVolatility"],"notes":["Sample covariance uses Bessel\u0027s correction (N-1 degrees of freedom).","Survival bias notice: calculations are performed on currently stored tickers.","The gross exposure is zero."]}""";
        using JsonDocument before = JsonDocument.Parse(legacy);
        foreach (bool found in new[] { false, true })
        {
            if (found) await SaveAsync();
            McpMessageDispatcher dispatcher = await StartAsync();
            using JsonDocument response = await CallAsync(dispatcher, "sa_analyze_portfolio_risk");
            JsonElement result = McpTestSupport.Structured(response);
            Assert.False(McpTestSupport.IsError(response));
            AssertObservedRates(result);
            var old = result.EnumerateObject().SkipLast(2).ToArray();
            Assert.Equal(before.RootElement.EnumerateObject().Select(p => p.Name), old.Select(p => p.Name));
            foreach (var property in old)
            {
                if (property.Name == "portfolioFound") Assert.Equal(found, property.Value.GetBoolean());
                else Assert.Equal(before.RootElement.GetProperty(property.Name).GetRawText(), property.Value.GetRawText());
            }
        }
    }

    [Theory]
    [InlineData("domestic", 12, 12)]
    [InlineData("direct", 1800, 1800)]
    [InlineData("inverse", 2400, 2400)]
    [InlineData("cross", 2400, 2400)]
    [InlineData("foreignNativeFallback", 12, 12)]
    [InlineData("halfPathFallback", 12, 12)]
    [InlineData("halfPathRejected", 0, 0)]
    [InlineData("USDIdentity", 1920, 1920)]
    [InlineData("sameSymbolLongShortAndDuplicateLeg", 12280, -3080)]
    [InlineData("noPrice", 0, 0)]
    [InlineData("cashOnly", 0, 0)]
    [InlineData("realizedOnly", 0, 0)]
    [InlineData("returnExcluded", 1800, 1800)]
    [InlineData("defaultDate", 24, 24)]
    public async Task Risk_ReportsOnlyObservedAdmittedMarketConversionLegs(string scenario, int expectedGross, int expectedNet)
    {
        var date = Day1.UtcDateTime;
        CurrencyCode e = CurrencyCode.EUR, j = CurrencyCode.JPY, u = CurrencyCode.USD;
        ExchangeRate ej = new(e, j, 150m, date), eu = new(e, u, 1.25m, date), ju = new(j, u, 0.00625m, date);
        ExchangeRate je = new(j, e, 0.005m, date);
        ExchangeRate noDate = new(e, j, 2m, default);
        Position[] domestic = [FxPosition("MSFT", j)], foreign = [FxPosition("MSFT", e)];
        var (book, expected) = scenario switch
        {
            "domestic" => (FxPortfolio(domestic, [ej]), Array.Empty<ExchangeRate>()),
            "direct" => (FxPortfolio(foreign, [new(e, j, 145m, date.AddDays(-1)), ju, ej]), new[] { ej }),
            "inverse" => (FxPortfolio(foreign, [je]), new[] { new ExchangeRate(e, j, 200m, date) }),
            "cross" => (FxPortfolio(foreign, [eu, ju]), new[] { eu, ju }),
            "foreignNativeFallback" => (FxPortfolio(foreign, []), Array.Empty<ExchangeRate>()),
            "halfPathFallback" => (FxPortfolio(foreign, [eu]), Array.Empty<ExchangeRate>()),
            "halfPathRejected" => (FxPortfolio(foreign, [eu], cash: j), Array.Empty<ExchangeRate>()),
            "USDIdentity" => (FxPortfolio([FxPosition("MSFT", u)], [ju, eu]), new[] { ju }),
            "sameSymbolLongShortAndDuplicateLeg" => (FxPortfolio([FxPosition("MSFT", e), FxPosition("MSFT", u, 4m, true), FxPosition("7203-T", e)], [ju, eu]), new[] { eu, ju }),
            "noPrice" => (FxPortfolio([FxPosition("NOPRICE", e)], [ej]), Array.Empty<ExchangeRate>()),
            "cashOnly" => (FxPortfolio([], [ej], cash: e), Array.Empty<ExchangeRate>()),
            "realizedOnly" => (FxPortfolio([], [ej], realized: e), Array.Empty<ExchangeRate>()),
            "returnExcluded" => (FxPortfolio(foreign, [ej]), new[] { ej }),
            "defaultDate" => (FxPortfolio(foreign, [noDate]), new[] { noDate }),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        // Exact closes make the independent exposure oracles unambiguous.
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, "MSFT",
            scenario == "returnExcluded" ? new[] { 12m } : new[] { 10m, 11m, 9m, 12m });
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, "7203-T", new[] { 10m, 10m, 11m, 11m });
        McpMessageDispatcher dispatcher = await StartAsync(new FixedPortfolioSource(book));
        using JsonDocument response = await CallAsync(dispatcher, "sa_analyze_portfolio_risk");
        JsonElement result = McpTestSupport.Structured(response);
        Assert.False(McpTestSupport.IsError(response));
        AssertObservedRates(result, expected);
        Assert.Equal((decimal)expectedGross, result.GetProperty("grossExposure").GetDecimal());
        Assert.Equal((decimal)expectedNet, result.GetProperty("netExposure").GetDecimal());
        Assert.Equal(scenario == "halfPathRejected" ? new[] { "EUR" } : Array.Empty<string>(), CurrencyArray(result, "unconvertedCurrencies"));
        if (scenario is "returnExcluded" or "noPrice" or "halfPathRejected")
        {
            string reason = scenario == "returnExcluded" ? "Fewer than 2 price bars" : scenario == "noPrice" ? "No stored price" : "No exchange rate to base currency";
            Assert.Contains(result.GetProperty("excludedSymbols").EnumerateArray(), x => x.GetProperty("reason").GetString() == reason);
        }
    }

    [Theory]
    [InlineData("0.000000000000000000001", "0", "0", false)]
    [InlineData("0.0000000001", "0.00000000000000000001", "0", true)]
    [InlineData("1", "0.0000000001", "0.00000000000000000001", true)]
    public async Task Risk_PositiveFloatPriceCanProduceLocalZeroOrConvertedZero(string closeText, string nativeText, string baseText, bool usesRate)
    {
        decimal Parse(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        decimal close = Parse(closeText);
        var rate = new ExchangeRate(CurrencyCode.EUR, CurrencyCode.JPY, 0.0000000001m, Day1.UtcDateTime);
        DateTime date = Day1.UtcDateTime;
        ParquetFixtureBuilder.SeedDailyOhlcvBars(_fixture.DailyDirectory, "MSFT", (date, close, close, close, close, 1000));
        Portfolio book = FxPortfolio([FxPosition("MSFT", CurrencyCode.EUR, 0.0000000001m)], [rate]);
        McpMessageDispatcher dispatcher = await StartAsync(new FixedPortfolioSource(book));
        using JsonDocument native = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"EUR"}""");
        using JsonDocument valued = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"baseCurrency":"JPY"}""");
        using JsonDocument risk = await CallAsync(dispatcher, "sa_analyze_portfolio_risk");
        Assert.True(Position(native, "MSFT").GetProperty("priceAvailable").GetBoolean());
        Assert.Equal(close, Position(native, "MSFT").GetProperty("latestPrice").GetDecimal());
        Assert.Equal(Parse(nativeText), Position(native, "MSFT").GetProperty("marketValueInBase").GetDecimal());
        Assert.Equal(Parse(baseText), Position(valued, "MSFT").GetProperty("marketValueInBase").GetDecimal());
        Assert.Empty(CurrencyArray(McpTestSupport.Structured(valued), "unconvertedCurrencies"));
        JsonElement result = McpTestSupport.Structured(risk);
        Assert.Empty(CurrencyArray(result, "unconvertedCurrencies"));
        Assert.Equal(Parse(baseText), result.GetProperty("grossExposure").GetDecimal());
        Assert.Equal(Parse(baseText), result.GetProperty("netExposure").GetDecimal());
        AssertObservedRates(result, usesRate ? [rate] : []);
    }

    [Fact]
    public void Risk_CollectorOrdersDistinctQuotesAndRejectsConflictingObservations()
    {
        var day = Day1.UtcDateTime;
        var uj = new ExchangeRate(CurrencyCode.USD, CurrencyCode.JPY, 150.25m, day);
        var ue = new ExchangeRate(CurrencyCode.USD, CurrencyCode.EUR, 0.8m, day.AddDays(1));
        var eu = new ExchangeRate(CurrencyCode.EUR, CurrencyCode.USD, 1.25m, default);
        var rates = new Dictionary<(string Base, string Quote), ExchangeRate>();
        foreach (ExchangeRate rate in new[] { uj, ue, uj, eu }) AnalyzePortfolioRiskTool.AddObservedRate(rates, rate);
        string payload = ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            AnalyzePortfolioRiskTool.WriteObservedRates(writer, rates.Values);
            writer.WriteEndObject();
        });
        using var result = JsonDocument.Parse(payload);
        AssertObservedRates(result.RootElement, eu, ue, uj);
        Assert.Throws<InvalidOperationException>(() => AnalyzePortfolioRiskTool.AddObservedRate(rates, new ExchangeRate(uj.BaseCurrency, uj.QuoteCurrency, uj.Rate + 1m, uj.AsOf)));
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


    [Theory]
    [InlineData(false, "\"cad\":{\"Symbol\":\"CADUSD=X\"},\"CAD\":{\"Direction\":\"UsdPerCurrency\"}", "CAD")]
    [InlineData(true, "\"CAD\":{\"Symbol\":\"CADUSD=X\"},\"CAD\":{\"Direction\":\"UsdPerCurrency\"}", "CAD")]
    [InlineData(true, "\"CAD \":{\"Symbol\":\"CADUSD=X\"}", "CAD ")]
    [InlineData(false, "\"CΑD\":{\"Symbol\":\"CADUSD=X\"}", "CΑD")]
    [InlineData(false, "\"1CD\":{\"Symbol\":\"CADUSD=X\"}", "1CD")]
    [InlineData(true, "\"jpy\":{\"Symbol\":\"JPY=X\"}", "jpy")]
    [InlineData(false, "\"EUR\":{\"Symbol\":\"EURUSD=X\"}", "EUR")]
    [InlineData(false, "\"usd\":{\"Symbol\":\"USD=X\"}", "usd")]
    public void AdditionalMarketSettings_ProviderDuplicateOrInvalidKeyNamesPath(bool userSource, string entries, string key)
    {
        string app = Path.Combine(_portfolioRoot, McpServerComposition.ConfigurationFileName);
        string user = Path.Combine(_portfolioRoot, McpServerSettings.UserConfigFileName);
        // BOM and comments use the standard JSON provider's accepted format.
        File.WriteAllText(userSource ? user : app, FxConfig(entries), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var error = Assert.Throws<PortfolioMarketRateSettingsException>(() =>
            McpServerComposition.LoadConfiguration(_portfolioRoot, user));
        Assert.Contains($"{PortfolioMarketRateSettings.SectionName}:AdditionalPairs:{key}", error.Message);
        Assert.Contains(Path.GetFileName(userSource ? user : app), error.Message);
    }

    private static string FxConfig(string entries)
        => "{\"AiIntegration\":{\"PortfolioMarketRates\":{\"AdditionalPairs\":{/*named pairs*/" + entries + "}}}}";

    [Fact]
    public void AdditionalMarketSettings_OverlayIsPerFieldAndEffectiveValuesAreValidated()
    {
        string app = Path.Combine(_portfolioRoot, McpServerComposition.ConfigurationFileName);
        string user = Path.Combine(_portfolioRoot, McpServerSettings.UserConfigFileName);
        File.WriteAllText(app, FxConfig("""
            "cad":{"Symbol":"A+B","Direction":"UsdPerCurrency"},"GBP":{"Symbol":"GBPUSD=X"}
            """));
        File.WriteAllText(user, FxConfig("""
            "CAD":{"Symbol":"cadusd=x"},"gbp":{"Direction":"UsdPerCurrency"}
            """));
        var configuration = McpServerComposition.LoadConfiguration(_portfolioRoot, user);
        using var accepted = McpServerComposition.Create(configuration, new LogSink(new StringWriter()));
        Assert.Equal("cadusd=x", configuration["AiIntegration:PortfolioMarketRates:AdditionalPairs:CAD:Symbol"]);
        Assert.Equal("UsdPerCurrency", configuration["AiIntegration:PortfolioMarketRates:AdditionalPairs:CAD:Direction"]);
        Assert.Equal("GBPUSD=X", configuration["AiIntegration:PortfolioMarketRates:AdditionalPairs:GBP:Symbol"]);

        foreach ((string snippet, string errorKey) in new[]
        {
            (""" "CAD":{"Symbol":"cadusd=x","Direction":"99"},"GBP":{"Direction":"UsdPerCurrency"} """, "CAD:Direction"),
            (""" "CAD":{"Symbol":"A+B"},"GBP":{"Direction":"UsdPerCurrency"} """, "CAD:Symbol"),
            (""" "CAD":{"Symbol":"cadusd=x"} """, "GBP:Direction"),
            (""" "CAD":{"Symbol":"cadusd=x"},"GBP":{"Direction":"UsdPerCurrency"},"AUD":{"Direction":"CurrencyPerUsd"} """, "AUD:Symbol"),
        })
        {
            File.WriteAllText(user, FxConfig(snippet));
            var invalid = McpServerComposition.LoadConfiguration(_portfolioRoot, user);
            var error = Assert.Throws<PortfolioMarketRateSettingsException>(() =>
                McpServerComposition.Create(invalid, new LogSink(new StringWriter())));
            Assert.Contains($"{PortfolioMarketRateSettings.SectionName}:AdditionalPairs:{errorKey}", error.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("CurrencyPerUsd, UsdPerCurrency", false)]
    [InlineData("UsdPerCurrency,UsdPerCurrency", false)]
    [InlineData("  UsdPerCurrency ", true)]
    [InlineData("currencyperusd", true)]
    [InlineData("0", true)]
    [InlineData("1", true)]
    public void AdditionalMarketSettings_DirectionAcceptsOnlyOneEffectiveValue(string direction, bool valid)
    {
        string app = Path.Combine(_portfolioRoot, McpServerComposition.ConfigurationFileName);
        string user = Path.Combine(_portfolioRoot, McpServerSettings.UserConfigFileName);
        const string path = PortfolioMarketRateSettings.SectionName + ":AdditionalPairs:CAD:Direction";
        File.WriteAllText(app, FxConfig(""" "CAD":{"Symbol":"CADUSD=X","Direction":"UsdPerCurrency"} """));
        File.WriteAllText(user, FxConfig("\"cad\":{\"Direction\":" + JsonSerializer.Serialize(direction) + "}"));
        var configuration = McpServerComposition.LoadConfiguration(_portfolioRoot, user);
        Assert.Equal(direction, configuration[path]);
        if (valid)
        {
            using var runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()));
        }
        else
        {
            var error = Assert.Throws<PortfolioMarketRateSettingsException>(() =>
                McpServerComposition.Create(configuration, new LogSink(new StringWriter())));
            Assert.Contains(path, error.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task MarketCoverage_DistinguishesUnknownAndUnusable_UsesLatestDaily_BothDirections()
    {
        var cad = new CurrencyCode("CAD");
        var gbp = new CurrencyCode("GBP");
        var aud = new CurrencyCode("AUD");
        var chf = new CurrencyCode("CHF");
        DateTime earlier = new(2024, 2, 1);
        DateTime latest = earlier.AddDays(4);
        await SaveAsync(
            DepositAt(0, 2m, CurrencyCode.EUR), DepositAt(1, 100m, CurrencyCode.JPY),
            DepositAt(2, 2m, cad), DepositAt(3, 2m, gbp, new ExchangeRate(gbp, CurrencyCode.USD, 2m, Day1.UtcDateTime)),
            DepositAt(4, 2m, aud), DepositAt(5, 2m, chf));
        using ReadOnlyDataTreeFixture fx = ReadOnlyDataTreeFixture.Create(2, "JPY=X", "EURUSD=X", "CADUSD=X", "AUD=X");
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fx.DailyDirectory, "JPY=X", new[] { (earlier, 110m), (latest, 100m) });
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fx.DailyDirectory, "EURUSD=X", new[] { (earlier, 1m), (latest, 1.25m) });
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fx.DailyDirectory, "CADUSD=X", new[] { (earlier, 1m), (latest, 0.5m) });
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(fx.DailyDirectory, "AUD=X", new[] { (earlier, 2m), (latest, 0m) });
        const string p = PortfolioMarketRateSettings.SectionName + ":AdditionalPairs:";
        McpMessageDispatcher dispatcher = await StartWithFixtureAsync(fx, null,
            (p + "GBP:Symbol", "GBPUSD=X"), (p + "GBP:Direction", "UsdPerCurrency"),
            (p + "CAD:Symbol", "CADUSD=X"), (p + "CAD:Direction", "UsdPerCurrency"),
            (p + "AUD:Symbol", "AUD=X"), (p + "AUD:Direction", "CurrencyPerUsd"));

        using var covered = await CallAsync(dispatcher, "sa_get_portfolio_summary", """
            {"baseCurrency":"JPY","exchangeRateSource":"market","includeMarketRateCoverage":true,"includeTransactions":true}
            """);
        var value = McpTestSupport.Structured(covered);
        Assert.False(McpTestSupport.IsError(covered), value.GetRawText());
        Assert.Equal(850m, value.GetProperty("metrics").GetProperty("totalValue").GetDecimal()); // 100 JPY + 250 EUR + 100 CAD + 400 GBP
        Assert.Equal(new[] { "AUD", "GBP" }, CurrencyArray(value, "missingMarketRates"));
        Assert.Equal(new[] { "CHF" }, CurrencyArray(value, "unconfiguredMarketCurrencies"));
        Assert.Equal(new[] { "AUD", "CHF" }, CurrencyArray(value, "unconvertedCurrencies").OrderBy(c => c, StringComparer.Ordinal).ToArray());
        var rates = value.GetProperty("exchangeRates").EnumerateArray().ToDictionary(x => x.GetProperty("baseCurrency").GetString()!);
        Check("JPY", 0.01m, "market", "JPY=X", "2024-02-05");
        Check("EUR", 1.25m, "market", "EURUSD=X", "2024-02-05");
        Check("CAD", 0.5m, "market", "CADUSD=X", "2024-02-05");
        Check("GBP", 2m, "transaction", null, "2024-01-05");

        using var noCoverage = await CallAsync(dispatcher, "sa_get_portfolio_summary", """
            {"baseCurrency":"JPY","exchangeRateSource":"market","includeMarketRateCoverage":false}
            """);
        Assert.False(McpTestSupport.Structured(noCoverage).TryGetProperty("unconfiguredMarketCurrencies", out _));
        using var transactions = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"includeTransactions":true}""");
        Assert.Equal(McpTestSupport.Structured(transactions).GetProperty("transactions").GetRawText(), value.GetProperty("transactions").GetRawText());
        using var invalid = await CallAsync(dispatcher, "sa_get_portfolio_summary", """{"includeMarketRateCoverage":true}""");
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(invalid));
        Assert.Equal("includeMarketRateCoverage", McpTestSupport.Structured(invalid).GetProperty("param").GetString());

        void Check(string c, decimal rate, string source, string? symbol, string asOf)
        {
            JsonElement item = rates[c];
            Assert.Equal(rate, item.GetProperty("rate").GetDecimal());
            Assert.Equal(source, item.GetProperty("source").GetString());
            Assert.Equal(asOf, item.GetProperty("asOf").GetString());
            Assert.Equal(symbol, item.TryGetProperty("symbol", out var s) ? s.GetString() : null);
        }
    }

    private static string[] CurrencyArray(JsonElement value, string key)
        => value.GetProperty(key).EnumerateArray().Select(x => x.GetString()!).ToArray();

    private sealed class CountingFxGateway : EmptyReadOnlyStockAnalyzerGateway
    {
        public readonly List<(string Symbol, TimeFrame Frame, int Count)> Calls = new();
        public override Task<IReadOnlyList<CandleData>> GetCandlesAsync(
            string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default)
        {
            Calls.Add((symbol, timeFrame, count));
            return Task.FromResult<IReadOnlyList<CandleData>>(new[]
            {
                new CandleData(Day1.UtcDateTime, 1m, 1m, 1m, decimal.MaxValue, 1000),
            });
        }
    }

    [Fact]
    public async Task MarketCoverage_LooksUpDistinctNeededSymbolsAndDoesNotReadWhenEmpty()
    {
        const string symbol = "TESTUSD=X";
        CurrencyCode cad = new("CAD"), chf = new("CHF"), hkd = new("HKD"), nzd = new("NZD");
        var gateway = new CountingFxGateway();
        await SaveAsync(DepositAt(0, 1m, cad), DepositAt(1, 1m, chf), DepositAt(2, 1m, hkd), DepositAt(3, 1m, nzd));
        var tool = new GetPortfolioSummaryTool(new FileReadOnlyPortfolioSource(Path.Combine(_portfolioRoot, "Portfolios"), _database),
            gateway, new McpLimits(), new PortfolioMarketRateSettings
            {
                AdditionalPairs = new Dictionary<CurrencyCode, PortfolioMarketRatePairSettings>
                {
                    [cad] = new() { Symbol = symbol, Direction = PortfolioFxQuoteDirection.CurrencyPerUsd },
                    [nzd] = new() { Symbol = symbol, Direction = PortfolioFxQuoteDirection.CurrencyPerUsd },
                },
            });
        using var request = JsonDocument.Parse("""{"exchangeRateSource":"market","baseCurrency":"USD","includeMarketRateCoverage":true}""");
        using var invalidRates = JsonDocument.Parse(await tool.InvokeAsync(request.RootElement, CancellationToken.None));
        Assert.Equal(new[] { (symbol, TimeFrame.D1, 1) }, gateway.Calls.ToArray());
        Assert.Equal(new[] { "CAD", "NZD" }, CurrencyArray(invalidRates.RootElement, "missingMarketRates"));
        Assert.Equal(new[] { "CHF", "HKD" }, CurrencyArray(invalidRates.RootElement, "unconfiguredMarketCurrencies"));

        gateway.Calls.Clear();
        await SaveAsync(DepositAt(0, 1m, CurrencyCode.USD));
        using var usd = JsonDocument.Parse(await tool.InvokeAsync(request.RootElement, CancellationToken.None));
        Assert.Empty(gateway.Calls);
        Assert.Empty(CurrencyArray(usd.RootElement, "unconfiguredMarketCurrencies"));
        Assert.Empty(CurrencyArray(usd.RootElement, "missingMarketRates"));
        await SaveAsync();
        using var empty = JsonDocument.Parse(await tool.InvokeAsync(request.RootElement, CancellationToken.None));
        Assert.Empty(gateway.Calls);
        Assert.Empty(CurrencyArray(empty.RootElement, "unconfiguredMarketCurrencies"));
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

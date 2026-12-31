using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Text.Json;
using DuckDB.NET.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>sa_list_tickers, sa_get_candles and sa_get_ticker_metadata through the real composition on a throw-away data tree.</summary>
public sealed class DataToolsTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(20, "msft", "7203.T", "zzz.empty");
    private readonly List<McpServerRuntime> _runtimes = new();

    public DataToolsTests()
    {
        File.Delete(Path.Combine(_fixture.DailyDirectory, "ZZZ-EMPTY.parquet")); // listed, but nothing stored
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
    }

    private async Task<McpMessageDispatcher> StartAsync(params (string Key, string Value)[] limitOverrides)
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

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string tool, string argumentsJson = "{}")
        => (await McpTestSupport.CallAsync(dispatcher, tool, argumentsJson))!;

    private static string[] Symbols(JsonDocument response)
        => McpTestSupport.Structured(response).GetProperty("tickers").EnumerateArray().Select(t => t.GetProperty("symbol").GetString()!).ToArray();

    // ---- sa_list_tickers ------------------------------------------------------------------------------------------

    [Fact]
    public async Task ListTickers_ReturnsCanonicalSymbolsSortedOrdinally()
    {
        using var response = await CallAsync(await StartAsync(), "sa_list_tickers");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(new[] { "7203-T", "MSFT", "ZZZ-EMPTY" }, Symbols(response));
        Assert.Equal(3, result.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, result.GetProperty("offset").GetInt32());
        Assert.Equal(100, result.GetProperty("limit").GetInt32());
        Assert.False(result.GetProperty("hasMore").GetBoolean());
    }

    [Theory]
    [InlineData(0, 2, new[] { "7203-T", "MSFT" }, true)]
    [InlineData(2, 2, new[] { "ZZZ-EMPTY" }, false)]
    [InlineData(10, 2, new string[0], false)]
    public async Task ListTickers_Pages(int offset, int limit, string[] expected, bool hasMore)
    {
        using var response = await CallAsync(await StartAsync(), "sa_list_tickers", $$$"""{"offset":{{{offset}}},"limit":{{{limit}}}}""");

        Assert.Equal(expected, Symbols(response));
        Assert.Equal(hasMore, McpTestSupport.Structured(response).GetProperty("hasMore").GetBoolean());
        Assert.Equal(3, McpTestSupport.Structured(response).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task ListTickers_SearchMatchesTheSymbolIgnoringCaseAndTheStoredShortName()
    {
        await _fixture.SeedMetadataAsync("7203-T", TickerMetadata.Unknown with { ShortName = "Toyota Motor Corp" });
        var dispatcher = await StartAsync();

        using var bySymbol = await CallAsync(dispatcher, "sa_list_tickers", """{"searchQuery":"msf"}""");
        using var byName = await CallAsync(dispatcher, "sa_list_tickers", """{"searchQuery":"TOYOTA"}""");
        using var none = await CallAsync(dispatcher, "sa_list_tickers", """{"searchQuery":"nothing-matches"}""");

        Assert.Equal(new[] { "MSFT" }, Symbols(bySymbol));
        Assert.Equal(new[] { "7203-T" }, Symbols(byName));
        Assert.Empty(Symbols(none));
        Assert.Equal(0, McpTestSupport.Structured(none).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task ListTickers_SummaryAddsTheStoredIdentityFieldsOnlyToTheReturnedPage()
    {
        await _fixture.SeedMetadataAsync("7203-T", TickerMetadata.Unknown with { ShortName = "Toyota", Sector = "Autos", Currency = "JPY" });
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, "sa_list_tickers", """{"includeMetadataSummary":true,"limit":2}""");

        JsonElement[] tickers = McpTestSupport.Structured(response).GetProperty("tickers").EnumerateArray().ToArray();
        Assert.Equal(2, tickers.Length);
        Assert.True(tickers[0].GetProperty("hasMetadata").GetBoolean());
        Assert.Equal("Toyota", tickers[0].GetProperty("shortName").GetString());
        Assert.Equal("Autos", tickers[0].GetProperty("sector").GetString());
        Assert.Equal("JPY", tickers[0].GetProperty("currency").GetString());
        Assert.False(tickers[1].GetProperty("hasMetadata").GetBoolean());
        Assert.False(tickers[1].TryGetProperty("shortName", out _));
    }

    [Fact]
    public async Task ListTickers_RejectsBadPagingAndTooLargeRequests()
    {
        var dispatcher = await StartAsync(("MaxTickersPerPage", "5"), ("DefaultTickerPageSize", "5"), ("MaxSymbolsPerMetadataCall", "2"));

        async Task<string> CodeOf(string arguments)
        {
            using var response = await CallAsync(dispatcher, "sa_list_tickers", arguments);
            return McpTestSupport.ErrorCodeOf(response);
        }

        Assert.Equal("INVALID_ARGUMENT", await CodeOf("""{"offset":-1}"""));
        Assert.Equal("INVALID_ARGUMENT", await CodeOf("""{"limit":0}"""));
        Assert.Equal("INVALID_ARGUMENT", await CodeOf("""{"searchQuery":"   "}"""));
        Assert.Equal("INVALID_ARGUMENT", await CodeOf("""{"unknown":1}"""));
        Assert.Equal("LIMIT_EXCEEDED", await CodeOf("""{"limit":6}"""));
        Assert.Equal("LIMIT_EXCEEDED", await CodeOf("""{"limit":3,"includeMetadataSummary":true}"""));
    }

    [Fact]
    public async Task ListTickers_SearchAndSummary_UseMetadataSnapshotOnceWithoutPerSymbolMetadataReads()
    {
        var snapshot = CreateSnapshot(
            records: new[]
            {
                new TickerSearchRecord(
                    CanonicalSymbol: "7203-T",
                    ShortName: "Toyota Motor Corp",
                    LongName: "Toyota Motor Corporation",
                    Region: "JP",
                    Sector: "Consumer Cyclical",
                    Industry: "Auto Manufacturers",
                    Currency: "JPY",
                    Tag: null,
                    MetadataLastUpdatedUtc: null,
                    HasBusinessSummary: false),
                new TickerSearchRecord(
                    CanonicalSymbol: "MSFT",
                    ShortName: "Microsoft Corp",
                    LongName: null,
                    Region: null,
                    Sector: null,
                    Industry: null,
                    Currency: null,
                    Tag: null,
                    MetadataLastUpdatedUtc: null,
                    HasBusinessSummary: false),
            });
        var gateway = new SnapshotCountingGateway(new[] { "7203-T", "MSFT", "NVDA" }, snapshot);
        var tool = new ListTickersTool(gateway, new McpLimits());

        using (var args = JsonDocument.Parse("""{"searchQuery":"corp","includeMetadataSummary":true}"""))
        {
            string raw = await tool.InvokeAsync(args.RootElement, CancellationToken.None);
            using var response = JsonDocument.Parse(raw);
            JsonElement root = response.RootElement;
            Assert.Equal(2, root.GetProperty("totalCount").GetInt32());

            JsonElement[] tickers = root.GetProperty("tickers").EnumerateArray().ToArray();
            Assert.Equal(2, tickers.Length);

            Assert.Equal("7203-T", tickers[0].GetProperty("symbol").GetString());
            Assert.True(tickers[0].GetProperty("hasMetadata").GetBoolean());
            Assert.Equal("Toyota Motor Corp", tickers[0].GetProperty("shortName").GetString());
            Assert.Equal("Toyota Motor Corporation", tickers[0].GetProperty("longName").GetString());
            Assert.Equal("JP", tickers[0].GetProperty("region").GetString());
            Assert.Equal("Consumer Cyclical", tickers[0].GetProperty("sector").GetString());
            Assert.Equal("Auto Manufacturers", tickers[0].GetProperty("industry").GetString());
            Assert.Equal("JPY", tickers[0].GetProperty("currency").GetString());

            Assert.Equal("MSFT", tickers[1].GetProperty("symbol").GetString());
            Assert.True(tickers[1].GetProperty("hasMetadata").GetBoolean());
            Assert.Equal("Microsoft Corp", tickers[1].GetProperty("shortName").GetString());
            Assert.Equal("MSFT", tickers[1].GetProperty("longName").GetString());
            Assert.Equal(string.Empty, tickers[1].GetProperty("region").GetString());
            Assert.Equal(string.Empty, tickers[1].GetProperty("sector").GetString());
            Assert.Equal(string.Empty, tickers[1].GetProperty("industry").GetString());
            Assert.Equal("USD", tickers[1].GetProperty("currency").GetString());
        }

        Assert.Equal(1, gateway.SnapshotCallCount);
        Assert.Equal(0, gateway.MetadataCallCount);

        using (var filteredArgs = JsonDocument.Parse("""{"includeMetadataSummary":true,"fields":["shortName","currency"]}"""))
        {
            string raw = await tool.InvokeAsync(filteredArgs.RootElement, CancellationToken.None);
            using var response = JsonDocument.Parse(raw);
            JsonElement[] tickers = response.RootElement.GetProperty("tickers").EnumerateArray().ToArray();
            Assert.Equal(3, tickers.Length);

            Assert.Equal("7203-T", tickers[0].GetProperty("symbol").GetString());
            Assert.True(tickers[0].GetProperty("hasMetadata").GetBoolean());
            Assert.Equal("Toyota Motor Corp", tickers[0].GetProperty("shortName").GetString());
            Assert.Equal("JPY", tickers[0].GetProperty("currency").GetString());
            Assert.False(tickers[0].TryGetProperty("sector", out _));
            Assert.False(tickers[0].TryGetProperty("longName", out _));

            Assert.Equal("NVDA", tickers[2].GetProperty("symbol").GetString());
            Assert.False(tickers[2].GetProperty("hasMetadata").GetBoolean());
            Assert.False(tickers[2].TryGetProperty("shortName", out _));
        }

        Assert.Equal(2, gateway.SnapshotCallCount);
        Assert.Equal(0, gateway.MetadataCallCount);
    }

    [Fact]
    public async Task ListTickers_UnreadableSymbolInSnapshot_ThrowsDataUnavailable()
    {
        var snapshot = CreateSnapshot(
            records: new[]
            {
                new TickerSearchRecord(
                    CanonicalSymbol: "7203-T",
                    ShortName: "Toyota Motor Corp",
                    LongName: "Toyota Motor Corporation",
                    Region: "JP",
                    Sector: "Autos",
                    Industry: "Auto Manufacturers",
                    Currency: "JPY",
                    Tag: null,
                    MetadataLastUpdatedUtc: null,
                    HasBusinessSummary: false),
            },
            unreadableSymbols: new[] { "BAD-T" });
        var gateway = new SnapshotCountingGateway(new[] { "7203-T", "BAD-T" }, snapshot);
        var tool = new ListTickersTool(gateway, new McpLimits());

        using (var summaryArgs = JsonDocument.Parse("""{"includeMetadataSummary":true}"""))
        {
            ToolException ex = await Assert.ThrowsAsync<ToolException>(
                () => tool.InvokeAsync(summaryArgs.RootElement, CancellationToken.None));
            Assert.Equal(ToolErrorCodes.DataUnavailable, ex.Code);
        }

        Assert.Equal(1, gateway.SnapshotCallCount);
        Assert.Equal(0, gateway.MetadataCallCount);

        using (var searchArgs = JsonDocument.Parse("""{"searchQuery":"toyota"}"""))
        {
            ToolException ex = await Assert.ThrowsAsync<ToolException>(
                () => tool.InvokeAsync(searchArgs.RootElement, CancellationToken.None));
            Assert.Equal(ToolErrorCodes.DataUnavailable, ex.Code);
        }

        Assert.Equal(2, gateway.SnapshotCallCount);
        Assert.Equal(0, gateway.MetadataCallCount);
    }

    [Fact]
    public async Task ListTickers_EmptySnapshot_FallsBackToPerSymbolMetadataRead()
    {
        var perSymbol = new Dictionary<string, TickerMetadata?>(StringComparer.OrdinalIgnoreCase)
        {
            ["7203-T"] = TickerMetadata.Unknown with
            {
                ShortName = "Toyota Motor",
                LongName = "Toyota Motor Corp",
                Sector = "Autos",
                Currency = "JPY",
            },
            ["MSFT"] = null,
        };
        var gateway = new SnapshotCountingGateway(
            new[] { "7203-T", "MSFT" },
            MetadataSearchSnapshot.Empty,
            perSymbol);
        var tool = new ListTickersTool(gateway, new McpLimits());

        using var args = JsonDocument.Parse("""{"searchQuery":"toyota","includeMetadataSummary":true}""");
        string raw = await tool.InvokeAsync(args.RootElement, CancellationToken.None);
        using var response = JsonDocument.Parse(raw);
        JsonElement[] tickers = response.RootElement.GetProperty("tickers").EnumerateArray().ToArray();

        Assert.Single(tickers);
        Assert.Equal("7203-T", tickers[0].GetProperty("symbol").GetString());
        Assert.True(tickers[0].GetProperty("hasMetadata").GetBoolean());
        Assert.Equal("Toyota Motor", tickers[0].GetProperty("shortName").GetString());
        Assert.Equal("Autos", tickers[0].GetProperty("sector").GetString());
        Assert.Equal("JPY", tickers[0].GetProperty("currency").GetString());
        Assert.Equal(1, gateway.SnapshotCallCount);
        Assert.True(gateway.MetadataCallCount > 0);
    }

    [Fact]
    public async Task ListTickers_AllSymbolsMatchQueryWithoutSummary_DoesNotFetchSnapshot()
    {
        var snapshot = CreateSnapshot(Array.Empty<TickerSearchRecord>());
        var gateway = new SnapshotCountingGateway(new[] { "MSFT", "MSF2" }, snapshot);
        var tool = new ListTickersTool(gateway, new McpLimits());

        using var args = JsonDocument.Parse("""{"searchQuery":"msf"}""");
        string raw = await tool.InvokeAsync(args.RootElement, CancellationToken.None);
        using var response = JsonDocument.Parse(raw);
        string[] symbols = response.RootElement.GetProperty("tickers").EnumerateArray().Select(t => t.GetProperty("symbol").GetString()!).ToArray();

        Assert.Equal(new[] { "MSF2", "MSFT" }, symbols);
        Assert.Equal(0, gateway.SnapshotCallCount);
        Assert.Equal(0, gateway.MetadataCallCount);
    }

    [Fact]
    public async Task ListTickers_NullShortName_DoesNotMatchSearchQueryAndFallsBackInSummary()
    {
        var snapshot = CreateSnapshot(
            records: new[]
            {
                new TickerSearchRecord(
                    CanonicalSymbol: "7203-T",
                    ShortName: null,
                    LongName: null,
                    Region: null,
                    Sector: null,
                    Industry: null,
                    Currency: null,
                    Tag: null,
                    MetadataLastUpdatedUtc: null,
                    HasBusinessSummary: false),
            });
        var gateway = new SnapshotCountingGateway(new[] { "7203-T" }, snapshot);
        var tool = new ListTickersTool(gateway, new McpLimits());

        using (var searchArgs = JsonDocument.Parse("""{"searchQuery":"toyota"}"""))
        {
            string raw = await tool.InvokeAsync(searchArgs.RootElement, CancellationToken.None);
            using var response = JsonDocument.Parse(raw);
            Assert.Equal(0, response.RootElement.GetProperty("totalCount").GetInt32());
        }

        using (var summaryArgs = JsonDocument.Parse("""{"includeMetadataSummary":true}"""))
        {
            string raw = await tool.InvokeAsync(summaryArgs.RootElement, CancellationToken.None);
            using var response = JsonDocument.Parse(raw);
            JsonElement ticker = response.RootElement.GetProperty("tickers").EnumerateArray().Single();
            Assert.True(ticker.GetProperty("hasMetadata").GetBoolean());
            Assert.Equal("7203-T", ticker.GetProperty("shortName").GetString());
            Assert.Equal("7203-T", ticker.GetProperty("longName").GetString());
            Assert.Equal(string.Empty, ticker.GetProperty("region").GetString());
            Assert.Equal(string.Empty, ticker.GetProperty("sector").GetString());
            Assert.Equal(string.Empty, ticker.GetProperty("industry").GetString());
            Assert.Equal("USD", ticker.GetProperty("currency").GetString());
        }

        Assert.Equal(2, gateway.SnapshotCallCount);
        Assert.Equal(0, gateway.MetadataCallCount);
    }

    [Fact]
    public async Task ListTickers_SnapshotThrowsDataUnavailable_TranslatesToToolError()
    {
        var gateway = new SnapshotCountingGateway(
            new[] { "7203-T" },
            MetadataSearchSnapshot.Empty,
            throwOnSnapshot: true);
        var tool = new ListTickersTool(gateway, new McpLimits());

        using (var searchArgs = JsonDocument.Parse("""{"searchQuery":"toyota"}"""))
        {
            ToolException ex = await Assert.ThrowsAsync<ToolException>(
                () => tool.InvokeAsync(searchArgs.RootElement, CancellationToken.None));
            Assert.Equal(ToolErrorCodes.DataUnavailable, ex.Code);
        }

        using (var summaryArgs = JsonDocument.Parse("""{"includeMetadataSummary":true}"""))
        {
            ToolException ex = await Assert.ThrowsAsync<ToolException>(
                () => tool.InvokeAsync(summaryArgs.RootElement, CancellationToken.None));
            Assert.Equal(ToolErrorCodes.DataUnavailable, ex.Code);
        }

        Assert.Equal(2, gateway.SnapshotCallCount);
        Assert.Equal(0, gateway.MetadataCallCount);
    }

    [Fact]
    public async Task ListTickers_ScannedEmptyDirectorySnapshot_DoesNotFallBackToPerSymbolMetadataRead()
    {
        var emptyScannedSnapshot = CreateSnapshot(
            Array.Empty<TickerSearchRecord>(),
            directoryFingerprintSha256: "scanned-empty-dir-sha256");
        var perSymbol = new Dictionary<string, TickerMetadata?>(StringComparer.OrdinalIgnoreCase)
        {
            ["7203-T"] = TickerMetadata.Unknown with { ShortName = "Toyota Motor" },
        };
        var gateway = new SnapshotCountingGateway(
            new[] { "7203-T" },
            emptyScannedSnapshot,
            perSymbol);
        var tool = new ListTickersTool(gateway, new McpLimits());

        using (var summaryArgs = JsonDocument.Parse("""{"includeMetadataSummary":true}"""))
        {
            string raw = await tool.InvokeAsync(summaryArgs.RootElement, CancellationToken.None);
            using var response = JsonDocument.Parse(raw);
            JsonElement ticker = response.RootElement.GetProperty("tickers").EnumerateArray().Single();
            Assert.Equal("7203-T", ticker.GetProperty("symbol").GetString());
            Assert.False(ticker.GetProperty("hasMetadata").GetBoolean());
        }

        using (var searchArgs = JsonDocument.Parse("""{"searchQuery":"toyota"}"""))
        {
            string raw = await tool.InvokeAsync(searchArgs.RootElement, CancellationToken.None);
            using var response = JsonDocument.Parse(raw);
            Assert.Equal(0, response.RootElement.GetProperty("totalCount").GetInt32());
        }

        Assert.Equal(2, gateway.SnapshotCallCount);
        Assert.Equal(0, gateway.MetadataCallCount);
    }

    [Fact]
    public async Task ListTickers_NullIdentityFields_SnapshotSummaryMatchesParquetStoredMetadataJson()
    {
        string parquetPath = Path.Combine(_fixture.MetadataDirectory, "7203-T.meta.parquet");
        string duckPath = parquetPath.Replace("\\", "/").Replace("'", "''");
        using (var conn = new DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using DuckDBCommand cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                COPY (
                    SELECT
                        CAST(NULL AS VARCHAR) AS short_name,
                        CAST(NULL AS VARCHAR) AS long_name,
                        CAST(NULL AS VARCHAR) AS region,
                        CAST(NULL AS VARCHAR) AS sector,
                        CAST(NULL AS VARCHAR) AS industry,
                        CAST(NULL AS VARCHAR) AS currency,
                        CAST(NULL AS TIMESTAMP) AS metadata_last_updated
                ) TO '{duckPath}' (FORMAT PARQUET)
                """;
            cmd.ExecuteNonQuery();
        }

        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument snapshotResponse = await CallAsync(dispatcher, "sa_list_tickers", """{"includeMetadataSummary":true}""");
        JsonElement snapshotTicker = McpTestSupport.Structured(snapshotResponse).GetProperty("tickers").EnumerateArray()
            .Single(t => t.GetProperty("symbol").GetString() == "7203-T");

        using var db = new DuckDBConnectionManager();
        var provider = new ParquetMarketDataProvider(db, UnavailablePythonService.Instance, Options.Create(_fixture.Settings));
        var dataSource = new ParquetReadOnlyMarketDataSource(provider);
        TickerMetadata? stored = await dataSource.TryGetStoredMetadataAsync("7203-T", CancellationToken.None);
        Assert.NotNull(stored);

        string perSymbolJson = ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("symbol", "7203-T");
            writer.WriteBoolean("hasMetadata", true);
            TickerMetadataJson.WriteSummaryFields(writer, stored.Value, onlyFields: null);
            writer.WriteEndObject();
        });

        Assert.Equal(perSymbolJson, snapshotTicker.GetRawText());
        Assert.Equal("7203-T", snapshotTicker.GetProperty("shortName").GetString());
        Assert.Equal("7203-T", snapshotTicker.GetProperty("longName").GetString());
        Assert.Equal(string.Empty, snapshotTicker.GetProperty("region").GetString());
        Assert.Equal(string.Empty, snapshotTicker.GetProperty("sector").GetString());
        Assert.Equal(string.Empty, snapshotTicker.GetProperty("industry").GetString());
        Assert.Equal("USD", snapshotTicker.GetProperty("currency").GetString());
    }

    private static MetadataSearchSnapshot CreateSnapshot(
        IEnumerable<TickerSearchRecord> records,
        IEnumerable<string>? unreadableSymbols = null,
        string directoryFingerprintSha256 = "test")
    {
        var bySymbol = records.ToDictionary(r => r.CanonicalSymbol, StringComparer.OrdinalIgnoreCase);
        ImmutableHashSet<string> unreadable = unreadableSymbols is null
            ? ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase)
            : unreadableSymbols.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);

        return new MetadataSearchSnapshot(
            recordsBySymbol: bySymbol,
            registeredTags: ImmutableArray<string>.Empty,
            tagToSymbols: ImmutableDictionary<string, ImmutableHashSet<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
            symbolToTags: ImmutableDictionary<string, ImmutableArray<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
            unreadableSymbols: unreadable,
            diagnostics: new MetadataSnapshotDiagnostics(
                DirectoryFingerprintSha256: directoryFingerprintSha256,
                IndexedFileCount: bySymbol.Count,
                UnreadableMetadataCount: unreadable.Count,
                MaxMetadataLastUpdatedUtc: null,
                BuiltAtUtc: new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
                IndexStatus: MetadataSnapshotIndexStatus.MemoryHit,
                LongTextMode: MetadataLongTextMode.Full,
                BuildElapsedMilliseconds: 0));
    }

    private sealed class SnapshotCountingGateway : EmptyReadOnlyStockAnalyzerGateway
    {
        private readonly IReadOnlyList<string> _tickers;
        private readonly MetadataSearchSnapshot _snapshot;
        private readonly IReadOnlyDictionary<string, TickerMetadata?>? _perSymbolMetadata;
        private readonly bool _throwOnSnapshot;

        public SnapshotCountingGateway(
            IReadOnlyList<string> tickers,
            MetadataSearchSnapshot snapshot,
            IReadOnlyDictionary<string, TickerMetadata?>? perSymbolMetadata = null,
            bool throwOnSnapshot = false)
        {
            _tickers = tickers;
            _snapshot = snapshot;
            _perSymbolMetadata = perSymbolMetadata;
            _throwOnSnapshot = throwOnSnapshot;
        }

        public int SnapshotCallCount { get; private set; }

        public int MetadataCallCount { get; private set; }

        public override Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_tickers);

        public override Task<MetadataSearchSnapshot> GetMetadataSearchSnapshotAsync(CancellationToken cancellationToken = default)
        {
            SnapshotCallCount++;
            if (_throwOnSnapshot)
            {
                throw new DataUnavailableException("Simulated snapshot read failure.");
            }

            return Task.FromResult(_snapshot);
        }

        public override Task<TickerMetadata?> GetStoredTickerMetadataAsync(string symbol, CancellationToken cancellationToken = default)
        {
            MetadataCallCount++;
            if (_perSymbolMetadata is not null && _perSymbolMetadata.TryGetValue(symbol, out TickerMetadata? metadata))
            {
                return Task.FromResult(metadata);
            }

            return Task.FromResult<TickerMetadata?>(null);
        }
    }

    // ---- sa_get_candles -------------------------------------------------------------------------------------------

    private async Task<IReadOnlyList<CandleData>> StoredDailyAsync(string symbol, int count)
    {
        using var db = new DuckDBConnectionManager();
        return await new ParquetDataService(db, Options.Create(_fixture.Settings)).LoadCandlesAsync(symbol, TimeFrame.D1, count);
    }

    private static JsonElement[] Candles(JsonDocument response)
        => McpTestSupport.Structured(response).GetProperty("candles").EnumerateArray().ToArray();

    [Fact]
    public async Task GetCandles_ReturnsTheStoredBarsExactlyAndInChronologicalOrder()
    {
        var stored = await StoredDailyAsync("MSFT", 20);
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"msft","timeFrame":"D1"}""");

        JsonElement result = McpTestSupport.Structured(response);
        JsonElement[] candles = Candles(response);
        Assert.Equal("MSFT", result.GetProperty("symbol").GetString());
        Assert.Equal("D1", result.GetProperty("timeFrame").GetString());
        Assert.Equal("bars", result.GetProperty("periodUnit").GetString());
        Assert.Equal("price", result.GetProperty("units").GetProperty("price").GetString());
        Assert.Equal("shares", result.GetProperty("units").GetProperty("volume").GetString());
        Assert.Equal(20, result.GetProperty("barCount").GetInt32());
        Assert.Equal(200, result.GetProperty("requestedCount").GetInt32());
        Assert.Equal("2024-01-01", result.GetProperty("earliestAvailableTimestamp").GetString());
        Assert.Equal(stored.Count, candles.Length);
        for (int i = 0; i < stored.Count; i++)
        {
            Assert.Equal(stored[i].Timestamp.ToString("yyyy-MM-dd"), candles[i].GetProperty("timestamp").GetString());
            Assert.Equal(stored[i].Open, candles[i].GetProperty("open").GetDecimal());
            Assert.Equal(stored[i].High, candles[i].GetProperty("high").GetDecimal());
            Assert.Equal(stored[i].Low, candles[i].GetProperty("low").GetDecimal());
            Assert.Equal(stored[i].Close, candles[i].GetProperty("close").GetDecimal());
            Assert.Equal(stored[i].Volume, candles[i].GetProperty("volume").GetInt64());
        }
    }

    [Fact]
    public async Task GetCandles_CountSelectsTheLatestBarsAndDotAndDashAreTheSameSymbol()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_candles", """{"symbol":"7203.t","timeFrame":"D1","count":5}""");

        JsonElement[] candles = Candles(response);
        Assert.Equal("7203-T", McpTestSupport.Structured(response).GetProperty("symbol").GetString());
        Assert.Equal(new[] { "2024-01-16", "2024-01-17", "2024-01-18", "2024-01-19", "2024-01-20" }, candles.Select(c => c.GetProperty("timestamp").GetString()).ToArray());
        Assert.False(McpTestSupport.Structured(response).GetProperty("filteredByDate").GetBoolean());
    }

    [Fact]
    public async Task GetCandles_DatesFilterInsideTheLoadedBarsInclusively()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","startDate":"2024-01-05","endDate":"2024-01-07"}""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(new[] { "2024-01-05", "2024-01-06", "2024-01-07" }, Candles(response).Select(c => c.GetProperty("timestamp").GetString()).ToArray());
        Assert.True(result.GetProperty("filteredByDate").GetBoolean());
        Assert.Equal(3, result.GetProperty("matchedBarCount").GetInt32());
        Assert.False(result.GetProperty("truncatedByLoadCap").GetBoolean());
    }

    [Fact]
    public async Task GetCandles_DatesThenCountKeepTheLatestMatchingBars()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","startDate":"2024-01-05","count":2}""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(new[] { "2024-01-19", "2024-01-20" }, Candles(response).Select(c => c.GetProperty("timestamp").GetString()).ToArray());
        Assert.Equal(16, result.GetProperty("matchedBarCount").GetInt32());
        Assert.Equal(2, result.GetProperty("barCount").GetInt32());
    }

    [Fact]
    public async Task GetCandles_ReportsWhenTheLoadCapCutsOffTheRequestedStart()
    {
        var dispatcher = await StartAsync(("MaxCandlesPerRequest", "5"), ("DefaultCandleCount", "3"), ("MaxOutputTailBars", "3"), ("DefaultOutputTailBars", "3"));

        using var response = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","startDate":"2024-01-02"}""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.True(result.GetProperty("truncatedByLoadCap").GetBoolean());
        Assert.Equal(5, result.GetProperty("loadedBarCount").GetInt32());
        Assert.Equal(3, result.GetProperty("barCount").GetInt32());
    }

    [Fact]
    public async Task GetCandles_DoesNotReportATruncationWhenTheHistoryItselfStartsLater()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","startDate":"2020-01-01"}""");

        Assert.False(McpTestSupport.Structured(response).GetProperty("truncatedByLoadCap").GetBoolean());
    }

    [Fact]
    public async Task GetCandles_WeeklyAndMonthlyBarsAreAggregatedAndTheLeadingPartialBarIsDroppedWhenSurplus()
    {
        var dispatcher = await StartAsync();

        using var two = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","count":2}""");
        using var all = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","count":3}""");
        using var month = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"MN1","count":1}""");

        Assert.Equal(2, Candles(two).Length);
        Assert.True(McpTestSupport.Structured(two).GetProperty("droppedLeadingBar").GetBoolean());
        Assert.Equal(3, Candles(all).Length);
        Assert.False(McpTestSupport.Structured(all).GetProperty("droppedLeadingBar").GetBoolean());
        string[] stamps = Candles(all).Select(c => c.GetProperty("timestamp").GetString()!).ToArray();
        Assert.Equal(stamps.OrderBy(s => s, StringComparer.Ordinal), stamps);
        Assert.Equal("W1", McpTestSupport.Structured(two).GetProperty("timeFrame").GetString());
        Assert.Single(Candles(month));
        Assert.Equal("2024-01-01", Candles(month)[0].GetProperty("timestamp").GetString());
    }

    /// <summary>MSFT: flat closes of 100 for 20 consecutive days from Monday 2024-01-01, a spike to 500 on Jan 11 and a crash to 10 on Jan 12 (open = close - 0.2, high = close + 0.5, low = close - 0.5, volume 1000).</summary>
    private void SeedSpikeAfterJan10()
    {
        var closes = Enumerable.Repeat(100m, 20).ToArray();
        closes[10] = 500m;
        closes[11] = 10m;
        StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, "MSFT", closes);
    }

    private static (string Timestamp, decimal Open, decimal High, decimal Low, decimal Close, long Volume)[] Bars(JsonDocument response)
        => Candles(response).Select(c => (c.GetProperty("timestamp").GetString()!, c.GetProperty("open").GetDecimal(), c.GetProperty("high").GetDecimal(),
            c.GetProperty("low").GetDecimal(), c.GetProperty("close").GetDecimal(), c.GetProperty("volume").GetInt64())).ToArray();

    [Fact]
    public async Task GetCandles_WeeklyWithEndDateCutsTheDailyBarsBeforeAggregatingSoNoLaterDayReachesABar()
    {
        SeedSpikeAfterJan10();

        using var response = await CallAsync(await StartAsync(), "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","endDate":"2024-01-10"}""");

        var bars = Bars(response);
        Assert.Equal(2, bars.Length);
        Assert.Equal(("2024-01-01", 99.8m, 100.5m, 99.5m, 100m, 7000L), bars[0]);
        Assert.Equal(("2024-01-08", 99.8m, 100.5m, 99.5m, 100m, 3000L), bars[1]); // Jan 8-10 only: neither the spike (Jan 11) nor the crash (Jan 12)
        JsonElement result = McpTestSupport.Structured(response);
        Assert.True(result.GetProperty("filteredByDate").GetBoolean());
        Assert.False(result.GetProperty("droppedLeadingBar").GetBoolean());
        Assert.Equal("2024-01-10", result.GetProperty("referenceDate").GetString());
        Assert.Equal("2024-01-14", result.GetProperty("lastBarPeriodEnd").GetString());
        Assert.True(result.GetProperty("lastBarPartial").GetBoolean());
        Assert.False(result.GetProperty("droppedPartialBar").GetBoolean());
    }

    [Fact]
    public async Task GetCandles_MonthlyWithEndDateHoldsOnlyTheDaysUpToItAndTheSpikeEntersFromItsOwnDay()
    {
        SeedSpikeAfterJan10();
        var dispatcher = await StartAsync();

        using var before = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"MN1","endDate":"2024-01-10"}""");
        using var onSpike = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"MN1","endDate":"2024-01-11"}""");

        Assert.Equal(("2024-01-01", 99.8m, 100.5m, 99.5m, 100m, 10000L), Assert.Single(Bars(before)));
        Assert.Equal(("2024-01-01", 99.8m, 500.5m, 99.5m, 500m, 11000L), Assert.Single(Bars(onSpike)));
        Assert.Equal("2024-01-31", McpTestSupport.Structured(before).GetProperty("lastBarPeriodEnd").GetString());
    }

    [Fact]
    public async Task GetCandles_AWeekWhoseLastDayIsReachedIsCompleteAndAnEndDateBeyondTheDataIsCappedAtTheLastStoredDay()
    {
        SeedSpikeAfterJan10();
        var dispatcher = await StartAsync();

        using var sunday = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","endDate":"2024-01-14","count":1}""");
        using var beyond = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","endDate":"2030-01-01","count":1}""");

        Assert.Equal(("2024-01-08", 99.8m, 500.5m, 9.5m, 100m, 7000L), Assert.Single(Bars(sunday)));
        Assert.False(McpTestSupport.Structured(sunday).GetProperty("lastBarPartial").GetBoolean());
        Assert.Equal("2024-01-20", McpTestSupport.Structured(beyond).GetProperty("referenceDate").GetString()); // the last stored day, not the requested one
        Assert.True(McpTestSupport.Structured(beyond).GetProperty("lastBarPartial").GetBoolean()); // week Jan 15-21 ends after Jan 20
    }

    [Fact]
    public async Task GetCandles_WithoutEndDateTheNewestWeekAndMonthArePartialAndCompleteBarsOnlyDropsThem()
    {
        var dispatcher = await StartAsync();

        using var week = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","count":3}""");
        using var weekComplete = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","count":3,"completeBarsOnly":true}""");
        using var month = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"MN1","count":1}""");

        JsonElement weekResult = McpTestSupport.Structured(week);
        Assert.Equal(3, Candles(week).Length);
        Assert.True(weekResult.GetProperty("lastBarPartial").GetBoolean());
        Assert.Equal("2024-01-20", weekResult.GetProperty("referenceDate").GetString());
        Assert.Equal("2024-01-21", weekResult.GetProperty("lastBarPeriodEnd").GetString());
        Assert.False(weekResult.GetProperty("droppedPartialBar").GetBoolean());
        JsonElement completeResult = McpTestSupport.Structured(weekComplete);
        Assert.Equal(new[] { "2024-01-01", "2024-01-08" }, Candles(weekComplete).Select(c => c.GetProperty("timestamp").GetString()).ToArray());
        Assert.True(completeResult.GetProperty("droppedPartialBar").GetBoolean());
        Assert.False(completeResult.GetProperty("lastBarPartial").GetBoolean());
        Assert.Equal("2024-01-14", completeResult.GetProperty("lastBarPeriodEnd").GetString());
        Assert.True(McpTestSupport.Structured(month).GetProperty("lastBarPartial").GetBoolean());
    }

    [Fact]
    public async Task GetCandles_DailyBarsAreNeverPartialAndKeepEveryExistingKey()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":3,"completeBarsOnly":true}""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("referenceDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("lastBarPeriodEnd").ValueKind);
        Assert.False(result.GetProperty("lastBarPartial").GetBoolean());
        Assert.False(result.GetProperty("droppedPartialBar").GetBoolean());
        Assert.Equal(3, Candles(response).Length);
        foreach (string key in new[] { "symbol", "timeFrame", "periodUnit", "timestampFormat", "units", "barCount", "requestedCount", "loadedBarCount", "matchedBarCount",
                     "earliestAvailableTimestamp", "filteredByDate", "truncatedByLoadCap", "droppedLeadingBar", "candles" })
        {
            Assert.True(result.TryGetProperty(key, out _), key);
        }
    }

    [Fact]
    public async Task GetCandles_WeeklyEndDateReachesBarsOlderThanTheLatestWindow()
    {
        var dispatcher = await StartAsync(("MaxCandlesPerRequest", "2"), ("DefaultCandleCount", "2"), ("MaxOutputTailBars", "2"), ("DefaultOutputTailBars", "2"));

        using var response = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","endDate":"2024-01-10"}""");

        // The weeks are Jan 1, Jan 8 and Jan 15; a window of the latest two (Jan 8, Jan 15) would hold no complete week up to Jan 10.
        Assert.Equal(new[] { "2024-01-01", "2024-01-08" }, Candles(response).Select(c => c.GetProperty("timestamp").GetString()).ToArray());
    }

    [Theory]
    [InlineData("M1")]
    [InlineData("M5")]
    [InlineData("M15")]
    [InlineData("M30")]
    [InlineData("H1")]
    [InlineData("H4")]
    public async Task GetCandles_IntradayFramesAreUnsupported(string frame)
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_candles", $$$"""{"symbol":"MSFT","timeFrame":"{{{frame}}}"}""");

        Assert.Equal("UNSUPPORTED_TIMEFRAME", McpTestSupport.ErrorCodeOf(response));
        Assert.Contains("D1", McpTestSupport.Structured(response).GetProperty("hint").GetString());
    }

    [Fact]
    public async Task GetCandles_RejectsBadInput()
    {
        var dispatcher = await StartAsync(("MaxCandlesPerRequest", "5"), ("DefaultCandleCount", "3"), ("MaxOutputTailBars", "3"), ("DefaultOutputTailBars", "3"));

        async Task<(string Code, string? Param)> Failure(string arguments)
        {
            using var response = await CallAsync(dispatcher, "sa_get_candles", arguments);
            JsonElement error = McpTestSupport.Structured(response);
            return (error.GetProperty("code").GetString()!, error.TryGetProperty("param", out JsonElement p) ? p.GetString() : null);
        }

        Assert.Equal(("INVALID_ARGUMENT", "timeFrame"), await Failure("""{"symbol":"MSFT","timeFrame":"X1"}"""));
        Assert.Equal(("INVALID_ARGUMENT", "symbol"), await Failure("""{"symbol":"../MSFT","timeFrame":"D1"}"""));
        Assert.Equal(("INVALID_ARGUMENT", "symbol"), await Failure("""{"symbol":"C:\\x","timeFrame":"D1"}"""));
        Assert.Equal(("INVALID_ARGUMENT", "symbol"), await Failure("""{"symbol":"a/b","timeFrame":"D1"}"""));
        Assert.Equal(("SYMBOL_NOT_FOUND", "symbol"), await Failure("""{"symbol":"NOSUCH","timeFrame":"D1"}"""));
        Assert.Equal(("INVALID_ARGUMENT", "count"), await Failure("""{"symbol":"MSFT","timeFrame":"D1","count":0}"""));
        Assert.Equal(("LIMIT_EXCEEDED", "count"), await Failure("""{"symbol":"MSFT","timeFrame":"D1","count":6}"""));
        Assert.Equal(("INVALID_ARGUMENT", "startDate"), await Failure("""{"symbol":"MSFT","timeFrame":"D1","startDate":"2024/01/05"}"""));
        Assert.Equal(("INVALID_ARGUMENT", "endDate"), await Failure("""{"symbol":"MSFT","timeFrame":"D1","endDate":"2024-13-45"}"""));
        Assert.Equal(("INVALID_ARGUMENT", "startDate"), await Failure("""{"symbol":"MSFT","timeFrame":"D1","startDate":"2024-01-10","endDate":"2024-01-09"}"""));
        Assert.Equal(("INVALID_ARGUMENT", "symbol"), await Failure("""{"symbol":"","timeFrame":"D1"}"""));
    }

    [Fact]
    public async Task GetCandles_AListedSymbolWithoutStoredBarsIsASuccessWithNoCandles()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_candles", """{"symbol":"zzz.empty","timeFrame":"D1"}""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.False(McpTestSupport.IsError(response));
        Assert.Equal(0, result.GetProperty("barCount").GetInt32());
        Assert.Empty(Candles(response));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("earliestAvailableTimestamp").ValueKind);
    }

    // ---- sa_get_ticker_metadata -----------------------------------------------------------------------------------

    private static JsonElement[] Results(JsonDocument response)
        => McpTestSupport.Structured(response).GetProperty("results").EnumerateArray().ToArray();

    [Fact]
    public async Task GetTickerMetadata_NothingStoredIsFoundFalseWithTheLatestBarDate()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_ticker_metadata", """{"symbols":["msft"]}""");

        JsonElement only = Results(response).Single();
        Assert.Equal("MSFT", only.GetProperty("symbol").GetString());
        Assert.False(only.GetProperty("found").GetBoolean());
        Assert.Equal(JsonValueKind.Null, only.GetProperty("metadata").ValueKind);
        Assert.Equal("2024-01-20", only.GetProperty("timeSeriesLastUpdated").GetString());
    }

    [Fact]
    public async Task GetTickerMetadata_ReadsLegacyDottedMetadataFileWithoutModifyingDataTree()
    {
        await _fixture.SeedMetadataAsync("7203.T", TickerMetadata.Unknown with
        {
            ShortName = "Toyota Motor",
            Sector = "Consumer Cyclical",
            Tag = "nikkei225",
            Notes = "legacy dot note",
            Reminder = "legacy dot reminder",
        });
        var before = _fixture.Snapshot();
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, "sa_get_ticker_metadata", """{"symbols":["7203-T","7203.T"]}""");

        JsonElement[] results = Results(response);
        Assert.Single(results);
        Assert.Equal("7203-T", results[0].GetProperty("symbol").GetString());
        Assert.True(results[0].GetProperty("found").GetBoolean());
        JsonElement metadata = results[0].GetProperty("metadata");
        Assert.Equal("Toyota Motor", metadata.GetProperty("shortName").GetString());
        Assert.Equal("Consumer Cyclical", metadata.GetProperty("sector").GetString());
        Assert.Equal("nikkei225", metadata.GetProperty("tag").GetString());
        Assert.Equal("legacy dot note", metadata.GetProperty("notes").GetString());
        Assert.Equal("legacy dot reminder", metadata.GetProperty("reminder").GetString());
        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task GetTickerMetadata_ReturnsTheStoredFieldsIncludingTheUsersOwnEntries()
    {
        await _fixture.SeedMetadataAsync("MSFT", TickerMetadata.Unknown with
        {
            ShortName = "Microsoft",
            Sector = "Technology",
            CurrentPrice = 123.45m,
            Tag = "core holding",
            Notes = "my private note",
            Reminder = "check earnings",
            Long = 100.5m,
            ExitLong = 130m,
            StopLossLong = 90m,
        });
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, "sa_get_ticker_metadata", """{"symbols":["MSFT"]}""");

        JsonElement only = Results(response).Single();
        JsonElement metadata = only.GetProperty("metadata");
        Assert.True(only.GetProperty("found").GetBoolean());
        Assert.Equal("Microsoft", metadata.GetProperty("shortName").GetString());
        Assert.Equal("Technology", metadata.GetProperty("sector").GetString());
        Assert.Equal(123.45m, metadata.GetProperty("currentPrice").GetDecimal());
        Assert.Equal("core holding", metadata.GetProperty("tag").GetString());
        Assert.Equal("my private note", metadata.GetProperty("notes").GetString());
        Assert.Equal("check earnings", metadata.GetProperty("reminder").GetString());
        Assert.Equal(100.5m, metadata.GetProperty("long").GetDecimal());
        Assert.Equal(130m, metadata.GetProperty("exitLong").GetDecimal());
        Assert.Equal(90m, metadata.GetProperty("stopLossLong").GetDecimal());
        Assert.False(metadata.TryGetProperty("trailingPE", out _)); // no stored value -> omitted
    }

    [Fact]
    public async Task GetTickerMetadata_DuplicatesAfterCanonicalisationAreReturnedOnceInOrder()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_ticker_metadata", """{"symbols":["7203.t","msft","7203-T"," MSFT "]}""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(new[] { "7203-T", "MSFT" }, Results(response).Select(r => r.GetProperty("symbol").GetString()).ToArray());
        Assert.Equal(4, result.GetProperty("requestedCount").GetInt32());
        Assert.Equal(2, result.GetProperty("uniqueCount").GetInt32());
    }

    [Fact]
    public async Task GetTickerMetadata_ASymbolOutsideTheTickerListIsNotFoundWithoutFailingTheCall()
    {
        using var response = await CallAsync(await StartAsync(), "sa_get_ticker_metadata", """{"symbols":["msft","NOSUCH"]}""");

        JsonElement[] results = Results(response);
        Assert.False(McpTestSupport.IsError(response));
        Assert.False(results[1].GetProperty("found").GetBoolean());
        Assert.Equal(JsonValueKind.Null, results[1].GetProperty("timeSeriesLastUpdated").ValueKind);
    }

    [Fact]
    public async Task GetTickerMetadata_RejectsBadInputAndReportsUnreadableFilesAsDataUnavailable()
    {
        var dispatcher = await StartAsync(("MaxSymbolsPerMetadataCall", "2"));
        File.WriteAllBytes(Path.Combine(_fixture.MetadataDirectory, "MSFT.meta.parquet"), new byte[] { 1, 2, 3, 4 });

        async Task<(string Code, string? Param)> Failure(string arguments)
        {
            using var response = await CallAsync(dispatcher, "sa_get_ticker_metadata", arguments);
            JsonElement error = McpTestSupport.Structured(response);
            return (error.GetProperty("code").GetString()!, error.TryGetProperty("param", out JsonElement p) ? p.GetString() : null);
        }

        Assert.Equal(("INVALID_ARGUMENT", "symbols"), await Failure("""{"symbols":[]}"""));
        Assert.Equal(("INVALID_ARGUMENT", "symbols"), await Failure("""{}"""));
        Assert.Equal(("LIMIT_EXCEEDED", "symbols"), await Failure("""{"symbols":["A","B","C"]}"""));
        Assert.Equal(("INVALID_ARGUMENT", "symbols[1]"), await Failure("""{"symbols":["MSFT","../x"]}"""));
        Assert.Equal(("DATA_UNAVAILABLE", "symbols"), await Failure("""{"symbols":["MSFT"]}"""));
    }

    // ---- shared guarantees ----------------------------------------------------------------------------------------

    [Fact]
    public async Task ASessionOfEveryToolIncludingFailuresLeavesTheDataTreeUnchanged()
    {
        await _fixture.SeedMetadataAsync("MSFT", TickerMetadata.Unknown with { ShortName = "Microsoft" });
        var before = _fixture.Snapshot();
        var dispatcher = await StartAsync();

        foreach ((string tool, string arguments) in new[]
        {
            ("sa_list_tickers", """{"includeMetadataSummary":true,"searchQuery":"micro"}"""),
            ("sa_list_tickers", """{"unknown":1}"""),
            ("sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1"}"""),
            ("sa_get_candles", """{"symbol":"MSFT","timeFrame":"W1","count":2}"""),
            ("sa_get_candles", """{"symbol":"MSFT","timeFrame":"MN1","startDate":"2024-01-01"}"""),
            ("sa_get_candles", """{"symbol":"NOSUCH","timeFrame":"D1"}"""),
            ("sa_get_candles", """{"symbol":"../x","timeFrame":"D1"}"""),
            ("sa_get_ticker_metadata", """{"symbols":["MSFT","7203.T","NOSUCH"]}"""),
        })
        {
            (await McpTestSupport.CallAsync(dispatcher, tool, arguments))!.Dispose();
        }

        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task AnIncompleteDataFolderGivesEmptyResultsAndCreatesNothing()
    {
        Directory.Delete(_fixture.Settings.WeeklyDataPath!, recursive: true);
        var before = _fixture.Snapshot();
        var dispatcher = await StartAsync();

        using var tickers = await CallAsync(dispatcher, "sa_list_tickers");
        using var candles = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1"}""");

        Assert.True(McpTestSupport.IsError(tickers));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.ErrorCodeOf(tickers));
        Assert.Contains(nameof(MarketDataSettings.WeeklyDataPath), McpTestSupport.Structured(tickers).GetProperty("message").GetString(), StringComparison.Ordinal);

        Assert.True(McpTestSupport.IsError(candles));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.ErrorCodeOf(candles));
        Assert.Contains(nameof(MarketDataSettings.WeeklyDataPath), McpTestSupport.Structured(candles).GetProperty("message").GetString(), StringComparison.Ordinal);

        Assert.Equal(before, _fixture.Snapshot());
        Assert.False(Directory.Exists(_fixture.Settings.WeeklyDataPath));
    }

    [Fact]
    public async Task EveryToolIsListedWithAnEnglishDescriptionAndAStrictSchema()
    {
        var dispatcher = await StartAsync();

        using var list = JsonDocument.Parse((await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""", CancellationToken.None))!);

        JsonElement[] tools = list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(new[] { "sa_analyze_cycles", "sa_analyze_market_structure", "sa_analyze_multivariate_stat_arb", "sa_analyze_pair_spread", "sa_analyze_portfolio_risk", "sa_backtest_pair_strategy", "sa_build_template", "sa_calculate_chart_series", "sa_calculate_cross_asset_stats", "sa_calculate_drawing_values", "sa_calculate_indicators", "sa_calculate_indicators_batch", "sa_calculate_local_market_cap", "sa_calculate_market_breadth", "sa_calculate_relative_performance", "sa_calculate_reverse_watch", "sa_calculate_volume_profile", "sa_check_portfolio_rl_preflight", "sa_check_rl_playback_preflight", "sa_detect_candle_patterns", "sa_detect_chart_patterns", "sa_detect_divergences", "sa_evaluate_expressions", "sa_evaluate_pair_risks", "sa_extract_signal_events", "sa_filter_tickers", "sa_find_support_resistance", "sa_get_active_workspace", "sa_get_candles", "sa_get_capabilities", "sa_get_chart_drawings", "sa_get_fundamentals", "sa_get_model_explanation", "sa_get_pair_screening_results", "sa_get_portfolio_summary", "sa_get_result_page", "sa_get_seasonality", "sa_get_settings", "sa_get_symbol_coverage", "sa_get_template_detail", "sa_get_ticker_metadata", "sa_list_edinet_filings", "sa_list_index_constituents", "sa_list_models", "sa_list_result_handles", "sa_list_templates", "sa_list_ticker_groups", "sa_list_tickers", "sa_list_upcoming_catalysts", "sa_optimize_backtest", "sa_project_price_path", "sa_query_company_master", "sa_query_knowledge", "sa_render_chart_image", "sa_render_sankey_image", "sa_run_backtest", "sa_run_portfolio_backtest", "sa_run_rebalance_backtest", "sa_run_screener", "sa_run_walk_forward_analysis", "sa_screen_cointegrated_pairs", "sa_search_notes", "sa_search_tickers", "sa_validate_condition_tree" }, tools.Select(t => t.GetProperty("name").GetString()).ToArray());
        Assert.All(tools, tool =>
        {
            Assert.False(tool.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean());
            Assert.All(tool.GetProperty("description").GetString()!, c => Assert.True(c < 128, "descriptions are English (ASCII)"));
        });
        JsonElement candlesSchema = tools.Single(t => t.GetProperty("name").GetString() == "sa_get_candles").GetProperty("inputSchema");
        Assert.Equal(new[] { "symbol", "timeFrame" }, candlesSchema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).ToArray());
        Assert.Equal(Enum.GetNames<TimeFrame>(), candlesSchema.GetProperty("properties").GetProperty("timeFrame").GetProperty("enum").EnumerateArray().Select(v => v.GetString()).ToArray());
    }

    // ---- TickerMetadataJson ---------------------------------------------------------------------------------------

    [Fact]
    public void EveryPublicPropertyOfTheMetadataRecordIsWrittenUnlessExplicitlyExcluded()
    {
        object boxed = TickerMetadata.Unknown;
        foreach (PropertyInfo property in typeof(TickerMetadata).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object sample = type == typeof(string) ? "s"
                : type == typeof(decimal) ? 1.5m
                : type == typeof(long) ? 7L
                : type == typeof(bool) ? true
                : type == typeof(DateTime) ? new DateTime(2024, 1, 2, 3, 4, 5)
                : throw new NotSupportedException($"Teach this test and TickerMetadataJson about {type.Name} ({property.Name}).");
            property.SetValue(boxed, sample);
        }

        string json = ToolJson.Build(writer => TickerMetadataJson.WriteAll(writer, (TickerMetadata)boxed));

        using var document = JsonDocument.Parse(json);
        string[] written = document.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        string[] expected = TickerMetadataJson.AllFields.Where(f => !TickerMetadataJson.ExcludedFields.Contains(f)).Select(TickerMetadataJson.JsonName).ToArray();
        Assert.Equal(expected.OrderBy(n => n, StringComparer.Ordinal), written.OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(typeof(TickerMetadata).GetProperties(BindingFlags.Public | BindingFlags.Instance).Length, TickerMetadataJson.AllFields.Count);
        Assert.Equal("2024-01-02T03:04:05", document.RootElement.GetProperty("metadataLastUpdated").GetString());
    }

    [Fact]
    public void TheExclusionListOnlyNamesRealProperties_AndTheOwnerChoseToHideNothing()
    {
        Assert.Empty(TickerMetadataJson.ExcludedFields.Except(TickerMetadataJson.AllFields));
        Assert.Empty(TickerMetadataJson.ExcludedFields);
        Assert.Contains(nameof(TickerMetadata.Notes), TickerMetadataJson.AllFields);
        Assert.Contains(nameof(TickerMetadata.Reminder), TickerMetadataJson.AllFields);
        Assert.Contains(nameof(TickerMetadata.Tag), TickerMetadataJson.AllFields);
        Assert.Contains(nameof(TickerMetadata.Long), TickerMetadataJson.AllFields);
    }

    [Fact]
    public async Task CorruptTickerList_ReturnsDataUnavailableInToolsRequiringRegistry()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "{corrupt json}");
        var dispatcher = await StartAsync();

        using var listResponse = await CallAsync(dispatcher, "sa_list_tickers");
        Assert.True(McpTestSupport.IsError(listResponse));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.Structured(listResponse).GetProperty("code").GetString());
        Assert.Contains("ticker list", McpTestSupport.Structured(listResponse).GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);

        using var screenerResponse = await CallAsync(dispatcher, "sa_run_screener", """{"conditionTree":{"left":{"price":"Close"},"comparison":"GreaterThan","right":150}}""");
        Assert.True(McpTestSupport.IsError(screenerResponse));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.Structured(screenerResponse).GetProperty("code").GetString());

        using var candlesResponse = await CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1"}""");
        Assert.True(McpTestSupport.IsError(candlesResponse));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.Structured(candlesResponse).GetProperty("code").GetString());

        using var groupsResponse = await CallAsync(dispatcher, "sa_list_ticker_groups");
        Assert.True(McpTestSupport.IsError(groupsResponse));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.Structured(groupsResponse).GetProperty("code").GetString());
    }

    [Fact]
    public async Task MissingTickerList_LogsTickerListAbsentAndServesStoredDailyDataWithoutCreatingTickersJson()
    {
        File.Delete(_fixture.TickerListPath);
        var before = _fixture.Snapshot();

        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var logBuffer = new StringWriter();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(logBuffer));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        string startupLogs = logBuffer.ToString();
        Assert.Contains("The ticker registration list is absent", startupLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("The data folder is incomplete", startupLogs, StringComparison.Ordinal);

        using var listResponse = await CallAsync(runtime.Dispatcher, "sa_list_tickers");
        Assert.Equal(new[] { "7203-T", "MSFT" }, Symbols(listResponse));

        using var candlesResponse = await CallAsync(runtime.Dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1"}""");
        Assert.False(McpTestSupport.IsError(candlesResponse));
        Assert.Equal(20, Candles(candlesResponse).Length);

        Assert.False(File.Exists(_fixture.TickerListPath));
        Assert.Equal(before, _fixture.Snapshot());
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    [InlineData(8)] [InlineData(9)] [InlineData(10)] [InlineData(11)]
    [InlineData(12)] [InlineData(13)] [InlineData(14)] [InlineData(15)]
    public async Task ListTickers_ExactMissingDirectoryKeysInProbeOrder(int missingMask)
    {
        (string Key, string Folder)[] directories =
        [
            (nameof(MarketDataSettings.DailyDataPath), _fixture.Settings.DailyDataPath!),
            (nameof(MarketDataSettings.WeeklyDataPath), _fixture.Settings.WeeklyDataPath!),
            (nameof(MarketDataSettings.MonthlyDataPath), _fixture.Settings.MonthlyDataPath!),
            (nameof(MarketDataSettings.MetadataPath), _fixture.Settings.MetadataPath!)
        ];
        var missing = new List<string>();
        for (int i = 0; i < directories.Length; i++)
        {
            if ((missingMask & (1 << i)) == 0) continue;
            Directory.Delete(directories[i].Folder, recursive: true);
            missing.Add(directories[i].Key);
        }

        File.Delete(_fixture.TickerListPath);
        var before = _fixture.Snapshot();
        Assert.Equal(missing, ReadOnlyDataTree.Probe(_fixture.Settings).MissingRequiredDataDirectoryItems);
        using var response = await CallAsync(await StartAsync(), "sa_list_tickers");
        Assert.Equal(missing.Count != 0, McpTestSupport.IsError(response));
        if (missing.Count != 0)
        {
            JsonElement error = McpTestSupport.Structured(response);
            Assert.Equal("DATA_UNAVAILABLE", error.GetProperty("code").GetString());
            Assert.Equal($"The data folder is incomplete (missing: {string.Join(", ", missing)}). Market data tools cannot read stored data until all required folders exist.",
                error.GetProperty("message").GetString());
            Assert.Equal("Ensure DailyDataPath, WeeklyDataPath, MonthlyDataPath, and MetadataPath exist in MarketDataSettings, then restart the server.",
                error.GetProperty("hint").GetString());
            Assert.False(error.TryGetProperty("param", out _));
        }

        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task MissingWeeklyOrMonthlyDirectory_LogsWarningWithoutPathsAndCreatesNothing()
    {
        Directory.Delete(_fixture.Settings.WeeklyDataPath!, recursive: true);
        Directory.Delete(_fixture.Settings.MonthlyDataPath!, recursive: true);
        var before = _fixture.Snapshot();

        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var logBuffer = new StringWriter();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(logBuffer));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        string startupLogs = logBuffer.ToString();
        Assert.Contains("WARN The data folder is incomplete", startupLogs, StringComparison.Ordinal);
        Assert.Contains(nameof(MarketDataSettings.WeeklyDataPath), startupLogs, StringComparison.Ordinal);
        Assert.Contains(nameof(MarketDataSettings.MonthlyDataPath), startupLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(MarketDataSettings.TickerListPath), startupLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(_fixture.Root, startupLogs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Data/Weekly", startupLogs, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task IncompleteDataFolder_ReturnsDataUnavailableWithOnlyRequiredMissingItems_NotSymbolNotFound()
    {
        Directory.Delete(_fixture.Settings.WeeklyDataPath!, recursive: true);
        Directory.Delete(_fixture.Settings.MonthlyDataPath!, recursive: true);
        Directory.Delete(_fixture.Settings.MetadataPath!, recursive: true);
        File.Delete(_fixture.TickerListPath);
        var before = _fixture.Snapshot();

        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var logBuffer = new StringWriter();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(logBuffer));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        foreach ((string tool, string args) in new[]
        {
            ("sa_render_chart_image", """{"symbol":"MSFT","timeFrame":"D1"}"""),
            ("sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1"}"""),
            ("sa_list_tickers", """{}"""),
        })
        {
            using var resp = await CallAsync(runtime.Dispatcher, tool, args);
            Assert.True(McpTestSupport.IsError(resp));
            JsonElement err = McpTestSupport.Structured(resp);
            Assert.Equal("DATA_UNAVAILABLE", err.GetProperty("code").GetString());
            string msg = err.GetProperty("message").GetString()!;
            Assert.Contains(nameof(MarketDataSettings.WeeklyDataPath), msg, StringComparison.Ordinal);
            Assert.Contains(nameof(MarketDataSettings.MonthlyDataPath), msg, StringComparison.Ordinal);
            Assert.Contains(nameof(MarketDataSettings.MetadataPath), msg, StringComparison.Ordinal);
            Assert.DoesNotContain(nameof(MarketDataSettings.TickerListPath), msg, StringComparison.Ordinal);
            Assert.DoesNotContain(_fixture.Root, msg, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task GetTickerMetadata_EmitsMeceNotFoundReasonOnlyWhenNotFound_AndOmitsWhenFound()
    {
        await _fixture.SeedMetadataAsync("7203.T", TickerMetadata.Unknown with { ShortName = "Toyota Motor" });
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, "UNREG1", 10);
        var dispatcher = await StartAsync();

        using var response = await CallAsync(
            dispatcher,
            "sa_get_ticker_metadata",
            """{"symbols":["7203-T","MSFT + 7203-T","MSFT","ZZZ-EMPTY","UNREG1","NOSUCH"],"fields":["shortName","notFoundReason"]}""");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        JsonElement[] results = Results(response);
        Assert.Equal(6, results.Length);

        // 7203-T: found == true -> notFoundReason must be completely omitted
        Assert.True(results[0].GetProperty("found").GetBoolean());
        Assert.False(results[0].TryGetProperty("notFoundReason", out _));

        // 5 MECE not-found reasons
        Assert.Equal("SyntheticSymbol", results[1].GetProperty("notFoundReason").GetString());
        Assert.Equal("MetadataMissing", results[2].GetProperty("notFoundReason").GetString());
        Assert.Equal("ListedWithoutData", results[3].GetProperty("notFoundReason").GetString());
        Assert.Equal("UnregisteredWithBars", results[4].GetProperty("notFoundReason").GetString());
        Assert.Equal("NoStoredData", results[5].GetProperty("notFoundReason").GetString());
    }

    [Fact]
    public async Task GetTickerMetadata_WithoutTickerListFile_ClassifiesFactsWithoutInversion()
    {
        File.Delete(_fixture.TickerListPath);
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, "sa_get_ticker_metadata", """{"symbols":["MSFT","NOSUCH"]}""");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        JsonElement[] results = Results(response);
        Assert.Equal("MetadataMissing", results[0].GetProperty("notFoundReason").GetString());
        Assert.Equal("NoStoredData", results[1].GetProperty("notFoundReason").GetString());
    }

    [Fact]
    public async Task GetTickerMetadata_OutputSchemaIsNull_AndAvailableTickersIsQueriedLazilyOnce()
    {
        int tickerListCalls = 0;
        var gateway = new MetadataCountingGateway(
            onGetAvailableTickers: () => { tickerListCalls++; return new[] { "MSFT", "ZZZ" }; },
            onGetMetadata: symbol => symbol == "MSFT" ? TickerMetadata.Unknown with { ShortName = "Microsoft" } : null,
            onGetLastUpdated: symbol => symbol == "UNREG" ? DateTimeOffset.UtcNow : null);
        var tool = new GetTickerMetadataTool(gateway, new McpLimits());

        Assert.Null(((IMcpTool)tool).OutputSchemaJson);

        // 1. All found -> 0 GetAvailableTickersAsync calls
        using (var args = JsonDocument.Parse("""{"symbols":["MSFT"]}"""))
        {
            string json = await tool.InvokeAsync(args.RootElement, CancellationToken.None);
            using var doc = JsonDocument.Parse(json);
            Assert.False(doc.RootElement.GetProperty("results")[0].TryGetProperty("notFoundReason", out _));
            Assert.Equal(0, tickerListCalls);
        }

        // 2. Synthetic only -> 0 GetAvailableTickersAsync calls
        using (var args = JsonDocument.Parse("""{"symbols":["MSFT + AAPL"]}"""))
        {
            string json = await tool.InvokeAsync(args.RootElement, CancellationToken.None);
            using var doc = JsonDocument.Parse(json);
            Assert.Equal("SyntheticSymbol", doc.RootElement.GetProperty("results")[0].GetProperty("notFoundReason").GetString());
            Assert.Equal(0, tickerListCalls);
        }

        // 3. Multiple non-synthetic not-found -> exactly 1 GetAvailableTickersAsync call total
        using (var args = JsonDocument.Parse("""{"symbols":["ZZZ","UNREG","NOSUCH"]}"""))
        {
            string json = await tool.InvokeAsync(args.RootElement, CancellationToken.None);
            using var doc = JsonDocument.Parse(json);
            JsonElement[] items = doc.RootElement.GetProperty("results").EnumerateArray().ToArray();
            Assert.Equal("ListedWithoutData", items[0].GetProperty("notFoundReason").GetString());
            Assert.Equal("UnregisteredWithBars", items[1].GetProperty("notFoundReason").GetString());
            Assert.Equal("NoStoredData", items[2].GetProperty("notFoundReason").GetString());
            Assert.Equal(1, tickerListCalls);
        }
    }

    private sealed class MetadataCountingGateway : EmptyReadOnlyStockAnalyzerGateway
    {
        private readonly Func<IReadOnlyList<string>> _onGetAvailableTickers;
        private readonly Func<string, TickerMetadata?> _onGetMetadata;
        private readonly Func<string, DateTimeOffset?> _onGetLastUpdated;

        public MetadataCountingGateway(
            Func<IReadOnlyList<string>> onGetAvailableTickers,
            Func<string, TickerMetadata?> onGetMetadata,
            Func<string, DateTimeOffset?> onGetLastUpdated)
        {
            _onGetAvailableTickers = onGetAvailableTickers;
            _onGetMetadata = onGetMetadata;
            _onGetLastUpdated = onGetLastUpdated;
        }

        public override Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_onGetAvailableTickers());

        public override Task<TickerMetadata?> GetStoredTickerMetadataAsync(string symbol, CancellationToken cancellationToken = default)
            => Task.FromResult(_onGetMetadata(symbol));

        public override Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string symbol, CancellationToken cancellationToken = default)
            => Task.FromResult(_onGetLastUpdated(symbol));
    }
}

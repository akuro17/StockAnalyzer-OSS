#nullable enable
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Batch 5 tests for <c>sa_export_chart_images</c>: opt-in gate, single appearance load per batch,
/// Unique/Merge manifests, overwrite precheck skip, batch limits, partial failure sanitization, and UserSettings parity.
/// </summary>
public sealed class ExportChartImagesToolTests : IDisposable
{
    private const int StoredDays = 180;
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(StoredDays, "msft", "7203.T");
    private readonly string _exportRoot = TestDataIsolationBootstrap.NewTempDirectory("McpExportToolTests");
    private readonly List<McpServerRuntime> _runtimes = new();
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public ExportChartImagesToolTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
        try
        {
            if (Directory.Exists(_exportRoot))
            {
                Directory.Delete(_exportRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort cleanup
        }
    }

    private async Task<McpMessageDispatcher> StartAsync(
        bool enableChartExport = true,
        IReadOnlyChartAppearanceSource? appearanceSource = null,
        IChartExportWriteGateway? writeGateway = null,
        params (string Key, string Value)[] limitOverrides)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        foreach ((string key, string value) in limitOverrides)
        {
            values[$"AiIntegration:{key}"] = value;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        McpServerRuntime runtime = McpServerComposition.Create(
            configuration,
            new LogSink(new StringWriter(), quiet: true),
            chartAppearanceSource: appearanceSource,
            enableChartExport: enableChartExport,
            chartExportWriteGateway: writeGateway,
            chartExportsDirectory: writeGateway is null ? _exportRoot : null);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task HostEnvelopeBudget_AtomicallyOmitsAllOutstandingTargetsAfterRealWorkerAbort()
    {
        string folder = Path.Combine(_exportRoot, "budget");
        Directory.CreateDirectory(Path.Combine(folder, "MSFT_D1.png"));
        string[] symbols = new[] { "MSFT" }.Concat(Enumerable.Range(1, 700).Select(i => $"MISS{i:D3}")).ToArray();
        string args = JsonSerializer.Serialize(new { symbols, timeFrames = new[] { "D1" }, style = "UserSettings", preset = "Sparkline",
            width = 160, height = 100, barCount = 30, allowUnregistered = true, exportSubdir = "budget", manifestMode = "Merge" });
        var dispatcher = await StartAsync(limitOverrides: [("MaxChartExportParallelism", "1")]);
        using var original = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", args))!;
        Assert.False(McpTestSupport.IsError(original), McpTestSupport.Structured(original).ToString());
        var body = McpTestSupport.Structured(original);
        Assert.True(body.GetProperty("aborted").GetBoolean());
        Assert.Equal(700, body.GetProperty("unprocessedTargets").GetArrayLength());
        int bodySize = System.Text.Encoding.UTF8.GetByteCount(body.GetRawText());
        int limit = bodySize + 128; // Raw payload fits; its text + structured transport envelope does not.
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(original.RootElement.GetProperty("result").GetRawText()) > limit);
        var limited = await StartAsync(limitOverrides: [("MaxChartExportParallelism", "1"),
            ("MaxResponseBytes", limit.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        using var result = (await McpTestSupport.CallAsync(limited, "sa_export_chart_images", args))!;
        Assert.False(McpTestSupport.IsError(result), McpTestSupport.Structured(result).ToString());
        var projected = McpTestSupport.Structured(result);
        Assert.Equal(700, projected.GetProperty("unprocessedCount").GetInt32());
        Assert.True(projected.GetProperty("unprocessedTargetsTruncated").GetBoolean());
        Assert.False(projected.TryGetProperty("unprocessedTargets", out _));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(result.RootElement.GetProperty("result").GetRawText()) <= limit);
        string manifest = Path.Combine(_exportRoot, projected.GetProperty("manifestRelativeKey").GetString()!);
        using var evidence = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest));
        Assert.Equal(701, evidence.RootElement.GetProperty("lastRunExceptions").GetArrayLength());
    }

    [Fact]
    public void Retry1_InternalResultKeepsLegacyConstructorAndDeconstruct()
    {
        var t = typeof(StockAnalyzer.McpServer.Tools.ChartExportBatchResult);
        Assert.Contains(t.GetConstructors(), c => c.GetParameters().Length == 15 &&
            c.GetParameters()[14].Name == "TypedImages");
        Assert.Contains(t.GetMethods(), m => m.Name == "Deconstruct" && m.GetParameters().Length == 15);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry1_ComparisonUsesFrozenLiteralSnapshot(bool quarantined)
    {
        using var scope = StockAnalyzer.Core.Services.SymbolLookupSnapshotScope.Enter(null);
        using var budget = new StockAnalyzer.Core.Services.ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var writer = new FileChartExportWriteGateway(_exportRoot);
        async Task<ChartBatchExportResult> Run(ChangingComparisonGateway gateway)
        {
            // Match the production engine lifetime for each directly invoked adapter.
            using var lookup = StockAnalyzer.Core.Services.SymbolLookupSnapshotScope.Enter(StockAnalyzer.Core.Services.SymbolLookupSnapshotScope.Current);
            var adapterType = typeof(ChartExportBatchEngine).GetNestedType("McpSymbolResolverAdapter", System.Reflection.BindingFlags.NonPublic)!;
            var adapter = Assert.IsAssignableFrom<IChartBatchSymbolResolver>(Activator.CreateInstance(adapterType, new SymbolResolver(gateway)));
            var service = new ChartBatchExportService(gateway, writer, budget, new CountingChartAppearanceSource(), symbolResolver: adapter);
            return await service.ExecuteAsync(new ChartBatchExportRequest
            {
                ComparisonSeries = [new("ABC-DEF", ChartType.Candlestick), new("MSFT", ChartType.Line)],
                TimeFrames = [TimeFrame.D1], BarCount = 30, LookbackBars = 30, Width = 640, Height = 480,
                IsUserSettings = true, ConflictPolicy = ChartBatchConflictPolicy.Overwrite, ManifestMode = ChartExportManifestMode.Merge,
            });
        }
        string? previousKey = null;
        byte[]? previousPng = null;
        DateTime previousTime = default;
        if (quarantined)
        {
            var seed = await Run(new ChangingComparisonGateway(false));
            Assert.Equal(1, seed.Succeeded);
            previousKey = Assert.Single((await writer.ReadManifestSnapshotAsync(null)).Document!.Entries).RelativeKey;
            string path = Path.Combine(_exportRoot, previousKey);
            previousPng = await File.ReadAllBytesAsync(path);
            previousTime = File.GetLastWriteTimeUtc(path);
        }
        var gateway = new ChangingComparisonGateway(quarantined);
        var result = await Run(gateway);
        Assert.Equal(1, gateway.Lookups);
        Assert.Contains("ABC-DEF", gateway.Requested);
        Assert.DoesNotContain("ABC - DEF", gateway.Requested);
        Assert.Equal(quarantined ? (0, 1, false) : (1, 0, false), (result.Succeeded, result.Failed, result.Aborted));
        var doc = (await writer.ReadManifestSnapshotAsync(null)).Document!;
        string key = Assert.Single(doc.Entries).RelativeKey;
        Assert.StartsWith("ABC-DEF_cmp_", key);
        if (quarantined)
        {
            Assert.Equal(previousKey, key);
            var failure = Assert.Single(doc.LastRunExceptions!);
            Assert.Equal(key, failure.RelativeKey);
            Assert.Equal("QuarantinedInvalidOhlc", failure.ReasonCode);
            string path = Assert.Single(Directory.GetFiles(_exportRoot, "*.png"));
            Assert.Equal(key, Path.GetFileName(path));
            Assert.Equal(previousPng, await File.ReadAllBytesAsync(path));
            Assert.Equal(previousTime, File.GetLastWriteTimeUtc(path));
        }
        else
            Assert.Equal(key, Path.GetFileName(Assert.Single(Directory.GetFiles(_exportRoot, "*.png"))));
        _output.WriteLine($"comparison key={key}, historical key={previousKey}, lookups={gateway.Lookups}, quarantined={quarantined}");
    }

    [Fact]
    public async Task Retry1_UnsavedAbortReturnsCompleteRowsOrExplicitlyTruncatedAtHostBudget()
    {
        string[] stored = Enumerable.Range(0, 22).Select(i => $"F{i:D3}").ToArray();
        using var tree = ReadOnlyDataTreeFixture.Create(StoredDays, stored);
        string[] all = stored.Concat(Enumerable.Range(0, 700).Select(i => $"M{i:D3}")).ToArray();
        string args = JsonSerializer.Serialize(new { symbols = all, timeFrames = new[] { "D1" }, style = "UserSettings", preset = "Sparkline",
            width = 160, height = 100, barCount = 30, allowUnregistered = true, overwrite = true, manifestMode = "Merge" });
        async Task<JsonDocument> Run(int maxBytes)
        {
            var values = McpTestSupport.DataTreeConfiguration(tree);
            values["AiIntegration:MaxChartExportParallelism"] = "1";
            values["AiIntegration:MaxResponseBytes"] = maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var writer = new AbortWithoutManifestWriter(new FileChartExportWriteGateway(_exportRoot, maxManifestBytes: 200));
            var runtime = McpServerComposition.Create(new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
                new LogSink(new StringWriter(), quiet: true), enableChartExport: true, chartExportWriteGateway: writer);
            _runtimes.Add(runtime);
            await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
            return (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_export_chart_images", args))!;
        }
        using var full = await Run(4 * 1024 * 1024);
        Assert.False(McpTestSupport.IsError(full), McpTestSupport.Structured(full).ToString());
        var body = McpTestSupport.Structured(full);
        Assert.True(body.GetProperty("aborted").GetBoolean());
        Assert.Equal(21, body.GetProperty("failed").GetInt32());
        Assert.Equal(701, body.GetProperty("unprocessedCount").GetInt32());
        Assert.Equal(20, body.GetProperty("failures").GetArrayLength());
        Assert.False(body.TryGetProperty("manifestRelativeKey", out _));
        var rows = body.GetProperty("batchEvidence").GetProperty("lastRunExceptions").EnumerateArray().ToArray();
        Assert.Equal(all, rows.Select(r => r.GetProperty("symbol").GetString()));
        Assert.Equal(Enumerable.Range(0, all.Length), rows.Select(r => r.GetProperty("unitIndex").GetInt32()));
        Assert.All(rows.Take(21), r => Assert.Equal("failed", r.GetProperty("status").GetString()));
        Assert.All(rows.Skip(21), r => Assert.Equal("unprocessed", r.GetProperty("status").GetString()));
        static int EnvelopeBytes(JsonDocument reply) =>
            System.Text.Encoding.UTF8.GetByteCount(reply.RootElement.GetProperty("result").GetRawText());
        int rawBytes = System.Text.Encoding.UTF8.GetByteCount(body.GetRawText());
        int firstBudget = EnvelopeBytes(full) - 1;
        Assert.True(firstBudget > rawBytes);
        using var first = await Run(firstBudget);
        Assert.False(McpTestSupport.IsError(first));
        var firstBody = McpTestSupport.Structured(first);
        Assert.True(firstBody.GetProperty("unprocessedTargetsTruncated").GetBoolean());
        Assert.Equal(body.GetProperty("batchEvidence").GetRawText(), firstBody.GetProperty("batchEvidence").GetRawText());
        Assert.True(EnvelopeBytes(first) <= firstBudget);

        int secondBudget = EnvelopeBytes(first) - 1;
        Assert.True(secondBudget > rawBytes);
        using var second = await Run(secondBudget);
        Assert.False(McpTestSupport.IsError(second));
        var secondBody = McpTestSupport.Structured(second);
        Assert.True(secondBody.GetProperty("batchEvidence").GetProperty("lastRunExceptionsTruncated").GetBoolean());
        Assert.True(secondBody.GetProperty("unprocessedTargetsTruncated").GetBoolean());
        Assert.True(EnvelopeBytes(second) <= secondBudget);

        using var low = await Run(65536);
        Assert.False(McpTestSupport.IsError(low));
        body = McpTestSupport.Structured(low);
        var evidence = body.GetProperty("batchEvidence");
        Assert.True(evidence.GetProperty("manifestEvidenceMissing").GetBoolean());
        Assert.True(evidence.GetProperty("lastRunExceptionsTruncated").GetBoolean());
        Assert.False(evidence.TryGetProperty("lastRunExceptions", out _));
        Assert.True(body.GetProperty("unprocessedTargetsTruncated").GetBoolean());
        Assert.False(body.TryGetProperty("manifestRelativeKey", out _));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(low.RootElement.GetProperty("result").GetRawText()) <= 65536);
        _output.WriteLine($"rows={rows.Length} raw={rawBytes} full={EnvelopeBytes(full)} firstBudget={firstBudget} first={EnvelopeBytes(first)} secondBudget={secondBudget} second={EnvelopeBytes(second)} lowBudget=65536 low={EnvelopeBytes(low)}");
    }

    [Theory]
    [InlineData(false, "ABC-DEF", "ABC", "DEF")]
    [InlineData(true, "ABC-DEF", "ABC", "DEF")]
    [InlineData(false, "7203-7267", "7203", "7267")]
    [InlineData(true, "7203-7267", "7203", "7267")]
    public async Task Retry2_RealGatewayKeepsLiteralThroughReadMetadataAndQuarantine(bool historical, string literal, string left, string right)
    {
        using var tree = ReadOnlyDataTreeFixture.Create(StoredDays, literal, left, right, "MSFT");
        Assert.Equal(literal == "7203-7267", StockAnalyzer.Core.Services.SymbolLookupSnapshot.IsAmbiguousHyphenatedCandidate(literal));
        Assert.Equal(literal == "7203-7267", new StockAnalyzer.Core.Services.SymbolLookupSnapshot([left, right, "MSFT"]).Classify(literal).IsSynthetic);
        var dates = Enumerable.Range(0, StoredDays).ToArray();
        StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(tree.DailyDirectory, literal, dates.Select(i => 200m + i).ToArray());
        StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(tree.DailyDirectory, TickerSymbol.Canonicalize(left), dates.Select(i => 100m + i / 2m).ToArray());
        StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(tree.DailyDirectory, TickerSymbol.Canonicalize(right), dates.Select(i => 20m + i / 4m).ToArray());
        await tree.SeedMetadataAsync(literal, StockAnalyzer.Core.Models.Portfolio.TickerMetadata.Unknown with { ShortName = "Registered literal only", Currency = "USD" });
        await tree.SeedMetadataAsync("MSFT", StockAnalyzer.Core.Models.Portfolio.TickerMetadata.Unknown with { ShortName = "MSFT", Currency = "USD" });

        var runtime = McpServerComposition.Create(new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(tree)).Build(),
            new LogSink(new StringWriter(), quiet: true));
        _runtimes.Add(runtime);
        var services = (IServiceProvider)typeof(McpServerRuntime).GetField("_services", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(runtime)!;
        var catalogProvider = new StockAnalyzer.Core.Services.ScreenerCatalogProvider();
        var factory = services.GetRequiredService<StockAnalyzer.Core.Models.Indicators.IIndicatorFactory>();
        var writer = new FileChartExportWriteGateway(_exportRoot);
        using var budget = new StockAnalyzer.Core.Services.ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        string args = historical
            ? """{"comparisonSeries":[{"symbol":"ABC-DEF","chartType":"Candlestick"},{"symbol":"MSFT","chartType":"Line"}],"style":"UserSettings","timeFrames":["D1"],"barCount":30,"width":640,"height":480,"endDate":"2024-05-15","manifestMode":"Merge","overwrite":true,"includeHeader":true}"""
            : """{"comparisonSeries":[{"symbol":"ABC-DEF","chartType":"Candlestick"},{"symbol":"MSFT","chartType":"Line"}],"style":"UserSettings","timeFrames":["D1"],"barCount":30,"width":640,"height":480,"manifestMode":"Merge","overwrite":true,"includeHeader":true}""";
        using var arguments = JsonDocument.Parse(args.Replace("ABC-DEF", literal, StringComparison.Ordinal));
        async Task<(JsonDocument Result, ChangingMarketSource Source, TrackingQuarantine Store)> Run(bool quarantined)
        {
            await File.WriteAllTextAsync(tree.TickerListPath, JsonSerializer.Serialize(new[] { literal, left, right, "MSFT" }));
            var source = new ChangingMarketSource(services.GetRequiredService<IReadOnlyMarketDataSource>(), tree.TickerListPath, [left, right, "MSFT"]);
            var store = new TrackingQuarantine(quarantined, literal);
            var gateway = ActivatorUtilities.CreateInstance<ReadOnlyStockAnalyzerGateway>(services, source, store);
            var tool = new ExportChartImagesTool(gateway, new SymbolResolver(gateway),
                new TickerGroupResolver(gateway, services.GetRequiredService<IReadOnlyWorkspaceSource>()),
                new StockAnalyzer.McpServer.Catalog.IndicatorCatalog(factory, catalogProvider),
                new StockAnalyzer.McpServer.Catalog.IndicatorSettingsBinder(catalogProvider, factory),
                new StockAnalyzer.McpServer.Catalog.IndicatorChainPlan(factory),
                runtime.Limits, writer, new ErrorMessageSanitizer([tree.Root, _exportRoot]),
                appearanceSource: new CountingChartAppearanceSource(), resourceBudget: budget);
            // Direct chart tool invocation is also the relevant non-lazy caller context used by CLI.
            using var ambient = StockAnalyzer.Core.Services.SymbolLookupSnapshotScope.Enter(null);
            var result = JsonDocument.Parse(await tool.InvokeAsync(arguments.RootElement, CancellationToken.None));
            Assert.Null(StockAnalyzer.Core.Services.SymbolLookupSnapshotScope.Current);
            return (result, source, store);
        }

        var first = await Run(false);
        using var firstReply = first.Result;
        Assert.Equal(1, firstReply.RootElement.GetProperty("succeeded").GetInt32());
        var prior = Assert.Single((await writer.ReadManifestSnapshotAsync(null)).Document!.Entries);
        string key = prior.RelativeKey;
        Assert.StartsWith(literal + "_cmp_", key, StringComparison.Ordinal);
        _output.WriteLine($"first literal={literal} historical={historical} base={prior.BaseDate ?? "<null>"}/{prior.BaseClose?.ToString() ?? "<null>"} key={key} lookups={first.Source.Lookups} metadata={string.Join(",", first.Source.MetadataReads)} quarantine={string.Join(",", first.Store.Checks)}");
        Assert.Equal(1, first.Source.Lookups);
        Assert.NotNull(prior.BaseDate);
        int baseDay = DateOnly.ParseExact(prior.BaseDate!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).DayNumber - new DateOnly(2024, 1, 1).DayNumber;
        Assert.Equal(200m + baseDay, prior.BaseClose);
        Assert.Equal(1, first.Source.Lookups);
        Assert.Contains(literal, first.Source.MetadataReads);
        Assert.Contains(literal, first.Store.Checks);
        Assert.DoesNotContain(TickerSymbol.Canonicalize(left), first.Store.Checks);
        Assert.DoesNotContain(TickerSymbol.Canonicalize(right), first.Store.Checks);
        Assert.DoesNotContain(literal, JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(tree.TickerListPath))!);
        string path = Assert.Single(Directory.GetFiles(_exportRoot, "*.png"));
        Assert.Equal(key, Path.GetFileName(path));
        byte[] bytes = await File.ReadAllBytesAsync(path);
        DateTime oldTime = File.GetLastWriteTimeUtc(path);

        var second = await Run(true);
        using var secondReply = second.Result;
        var result = secondReply.RootElement;
        Assert.Equal((0, 1, false), (result.GetProperty("succeeded").GetInt32(), result.GetProperty("failed").GetInt32(), result.GetProperty("aborted").GetBoolean()));
        Assert.Equal(1, second.Source.Lookups);
        Assert.Contains(literal, second.Store.Checks);
        Assert.DoesNotContain(TickerSymbol.Canonicalize(left), second.Store.Checks);
        Assert.DoesNotContain(TickerSymbol.Canonicalize(right), second.Store.Checks);
        var manifest = (await writer.ReadManifestSnapshotAsync(null)).Document!;
        var row = Assert.Single(manifest.LastRunExceptions!);
        Assert.Equal(key, row.RelativeKey);
        Assert.Equal("QuarantinedInvalidOhlc", row.ReasonCode);
        Assert.Equal(path, Assert.Single(Directory.GetFiles(_exportRoot, "*.png")));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.Equal(oldTime, File.GetLastWriteTimeUtc(path));
        _output.WriteLine($"historical={historical} base={prior.BaseDate}/{prior.BaseClose} key={key} bytes={bytes.Length} lookups={first.Source.Lookups}/{second.Source.Lookups} metadata={string.Join(",", first.Source.MetadataReads)} quarantine={string.Join(",", second.Store.Checks)}");
    }

    private sealed class ChangingMarketSource(IReadOnlyMarketDataSource inner, string tickerPath, string[] remaining) : IReadOnlyMarketDataSource
    {
        public int Lookups;
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> MetadataReads = new();
        public async Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken ct = default)
        {
            var snapshot = await inner.GetAvailableTickersAsync(ct);
            if (Interlocked.Increment(ref Lookups) == 1)
                await File.WriteAllTextAsync(tickerPath, JsonSerializer.Serialize(remaining), ct);
            return snapshot;
        }
        public Task<StockAnalyzer.Core.Models.Portfolio.TickerMetadata?> TryGetStoredMetadataAsync(string symbol, CancellationToken ct = default)
        {
            MetadataReads.Enqueue(symbol);
            return inner.TryGetStoredMetadataAsync(symbol, ct);
        }
        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string symbol, CancellationToken ct = default) => inner.GetTimeSeriesLastUpdatedAsync(symbol, ct);
        public Task<IReadOnlyList<string>> GetVerifiedRegisteredTickersAsync(CancellationToken ct = default) => inner.GetVerifiedRegisteredTickersAsync(ct);
    }

    // This supplies controlled stored-quarantine answers; classification and the loader are production code.
    private sealed class TrackingQuarantine(bool quarantined, string literal) : StockAnalyzer.Core.Services.IOhlcQuarantineStore
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Checks = new();
        public string ManifestPath => "fixture";
        public Task<StockAnalyzer.Core.Services.OhlcQuarantineStatus> EvaluateSymbolAsync(string symbol, CancellationToken ct = default)
        {
            Checks.Enqueue(symbol);
            var row = quarantined && symbol == literal
                ? new StockAnalyzer.Core.Services.OhlcQuarantineEntry(symbol, 1, 1, 1, 0, null, ["invalid"], DateTimeOffset.UnixEpoch) : null;
            return Task.FromResult(new StockAnalyzer.Core.Services.OhlcQuarantineStatus(row is not null, row, false));
        }
        public async Task ThrowIfQuarantinedAsync(string symbol, CancellationToken ct = default)
        {
            var status = await EvaluateSymbolAsync(symbol, ct);
            if (status.Entry is { } row) throw new StockAnalyzer.Core.Services.OhlcQuarantinedSymbolException(row);
        }
        public Task<IReadOnlyDictionary<string,StockAnalyzer.Core.Services.OhlcQuarantineEntry>> GetEntriesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task RecordQuarantineAsync(StockAnalyzer.Core.Services.OhlcQuarantineEntry entry, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ClearQuarantineAsync(string symbol, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ReconcileSymbolAsync(string symbol, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StockAnalyzer.Core.Services.OhlcQuarantineEntry>> AuditAllDailyAsync(bool syncManifest = false, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ChangingComparisonGateway(bool quarantined) : EmptyReadOnlyStockAnalyzerGateway
    {
        public int Lookups;
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Requested = new();
        private readonly CandleData[] bars = Enumerable.Range(0, 80).Select(i => new CandleData(
            new DateTime(2025, 1, 1).AddDays(i), 100m+i, 102m+i, 99m+i, 101m+i, 100_000)).ToArray();
        public override Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Interlocked.Increment(ref Lookups) == 1
                ? ["ABC-DEF", "ABC", "DEF", "MSFT"] : ["ABC", "DEF", "MSFT"]);
        public override Task<IReadOnlyList<CandleData>> GetCandlesAsync(string symbol, TimeFrame tf, int n, CancellationToken ct = default)
        {
            Requested.Enqueue(symbol);
            if (quarantined && symbol == "ABC-DEF")
                throw new StockAnalyzer.Core.Services.OhlcQuarantinedSymbolException(new("ABC-DEF", 1, 1, 1, 0, null, ["invalid"], DateTimeOffset.UnixEpoch));
            return Task.FromResult<IReadOnlyList<CandleData>>(bars.TakeLast(n).ToArray());
        }
        public override Task<IReadOnlyList<CandleData>> GetCandlesUpToAsync(string symbol, TimeFrame tf, DateOnly date, int n, CancellationToken ct = default)
            => GetCandlesAsync(symbol, tf, n, ct);
    }

    private sealed class AbortWithoutManifestWriter(FileChartExportWriteGateway inner) : IChartExportWriteGateway
    {
        private int count;
        public string ExportRootDirectory => inner.ExportRootDirectory;
        public bool TryPrecheckExistingImage(string? subdir, string fileName, out string key) => inner.TryPrecheckExistingImage(subdir, fileName, out key);
        public Task<ChartExportManifestSnapshot> ReadManifestSnapshotAsync(string? subdir, string? name = null, CancellationToken ct = default) => inner.ReadManifestSnapshotAsync(subdir, name, ct);
        public Task<ChartExportImageVerificationResult> VerifyExistingImageAsync(string? subdir, string name, CancellationToken ct = default) => inner.VerifyExistingImageAsync(subdir, name, ct);
        public Task<ChartExportManifestWriteResult> WriteManifestAsync(ChartExportManifestWriteRequest request, CancellationToken ct = default) => inner.WriteManifestAsync(request, ct);
        public Task<ChartExportManifestWriteResult> TryWriteAbortedManifestAsync(ChartExportManifestWriteRequest request, IEnumerable<string>? temps = null, CancellationToken ct = default)
            => inner.TryWriteAbortedManifestAsync(request, temps, ct);
        public Task<ChartExportImageWriteResult> WriteImageAsync(ChartExportImageWriteRequest request, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref count) == 22) throw new OperationCanceledException("Fixture local stop.");
            return Task.FromResult(new ChartExportImageWriteResult { RelativeKey = request.FileName,
                Status = ChartExportWriteStatus.Failed, Reason = "FixtureWriteFailure" });
        }
    }

    [Fact]
    public async Task ManifestFailure_StaysAnErrorWithWorkerEvidenceButNoStaleManifestKey()
    {
        var dispatcher = await StartAsync(writeGateway: new FileChartExportWriteGateway(_exportRoot, maxManifestBytes: 200));
        using var reply = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images",
            """{"symbols":["MSFT"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420}"""))!;
        Assert.True(McpTestSupport.IsError(reply));
        var json = McpTestSupport.Structured(reply);
        Assert.Equal("DATA_UNAVAILABLE", json.GetProperty("code").GetString());
        var evidence = json.GetProperty("batchEvidence");
        Assert.Equal(1, evidence.GetProperty("succeeded").GetInt32());
        Assert.False(evidence.GetProperty("manifestWritten").GetBoolean());
        Assert.True(evidence.GetProperty("manifestEvidenceMissing").GetBoolean());
        Assert.False(evidence.TryGetProperty("manifestRelativeKey", out _));
        Assert.Empty(evidence.GetProperty("lastRunExceptions").EnumerateArray());
    }

    [Fact]
    public void AffectedCliAndMcpSummary_PreservesWholeIdentityArrayOrExplicitlyOmitsIt()
    {
        var rows = Enumerable.Range(5, 45).Select(i => new ChartExportExceptionTarget($"S{i}_D1.png", $"S{i}", "D1",
            null, 0, i, ChartExportExceptionTarget.Unprocessed, null)).ToArray();
        var result = new StockAnalyzer.McpServer.Tools.ChartExportBatchResult("manifest.json", 50, 4, 0, 1, true, true,
            "UserSettings", null, null, 1, [], false, []) { UnprocessedCount = 45, ExceptionTargets = rows };
        string full = StockAnalyzer.McpServer.Tools.ExportChartImagesTool.SerializeBatchResult(result);
        int n = System.Text.Encoding.UTF8.GetByteCount(full);
        Assert.Equal(full, StockAnalyzer.McpServer.Tools.ExportChartImagesTool.SerializeBatchResult(result with { ResponseBudgetBytes = n }));
        using var fullDoc = JsonDocument.Parse(full);
        Assert.Equal(45, fullDoc.RootElement.GetProperty("unprocessedCount").GetInt32());
        var identities = fullDoc.RootElement.GetProperty("unprocessedTargets").EnumerateArray().ToArray();
        Assert.Equal(rows.Select(r => (r.RelativeKey, r.UnitIndex)), identities.Select(r =>
            (r.GetProperty("relativeKey").GetString(), r.GetProperty("unitIndex").GetInt32())));
        using var limited = JsonDocument.Parse(StockAnalyzer.McpServer.Tools.ExportChartImagesTool.SerializeBatchResult(
            result with { ResponseBudgetBytes = n - 1 }));
        Assert.True(limited.RootElement.GetProperty("unprocessedTargetsTruncated").GetBoolean());
        Assert.False(limited.RootElement.TryGetProperty("unprocessedTargets", out _));
        Assert.Equal("manifest.json", limited.RootElement.GetProperty("manifestRelativeKey").GetString());
        using var unsaved = JsonDocument.Parse(StockAnalyzer.McpServer.Tools.ExportChartImagesTool.SerializeBatchResult(
            result with { ManifestWritten = false, ManifestRelativeKey = null, ResponseBudgetBytes = n - 1 }));
        Assert.True(unsaved.RootElement.GetProperty("manifestEvidenceMissing").GetBoolean());
        Assert.False(unsaved.RootElement.TryGetProperty("manifestRelativeKey", out _));
    }

    [Fact]
    public async Task ToolIsAbsentByDefault_AndRegisteredWhenOptInFlagIsEnabled()
    {
        McpMessageDispatcher disabled = await StartAsync(enableChartExport: false);
        using (JsonDocument listDoc = JsonDocument.Parse((await disabled.DispatchAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", CancellationToken.None))!))
        {
            string[] names = listDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Select(t => t.GetProperty("name").GetString()!)
                .ToArray();
            Assert.DoesNotContain("sa_export_chart_images", names);
        }

        McpMessageDispatcher enabled = await StartAsync(enableChartExport: true);
        using (JsonDocument listDoc = JsonDocument.Parse((await enabled.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!))
        {
            JsonElement exportTool = listDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Single(t => t.GetProperty("name").GetString() == "sa_export_chart_images");
            JsonElement annotations = exportTool.GetProperty("annotations");
            Assert.False(annotations.GetProperty("readOnlyHint").GetBoolean());
            Assert.True(annotations.GetProperty("destructiveHint").GetBoolean());
        }
    }

    [Fact]
    public async Task UserSettingsBatch_LoadsAppearanceOnce_WritesPngsAndUniqueManifest()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        string args = """{"symbols":["MSFT","7203.T"],"timeFrames":["D1","W1"],"barCount":40,"width":640,"height":420,"exportSubdir":"batch_user","overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20},"seriesColors":{"Main":"#FF9900"}}]}""";
        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", args))!;

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(4, result.GetProperty("requested").GetInt32());
        Assert.Equal(4, result.GetProperty("succeeded").GetInt32());
        Assert.Equal(0, result.GetProperty("skipped").GetInt32());
        Assert.Equal(0, result.GetProperty("failed").GetInt32());
        Assert.False(result.GetProperty("aborted").GetBoolean());
        Assert.True(result.GetProperty("manifestWritten").GetBoolean());
        Assert.Equal(ChartRenderProfile.UserSettingsStyleName, result.GetProperty("style").GetString());
        Assert.Equal(64, result.GetProperty("styleHash").GetString()!.Length);
        Assert.Equal("system-default", result.GetProperty("resolvedFontFamily").GetString());
        Assert.Equal(1, appearance.LoadCount);

        string manifestKey = result.GetProperty("manifestRelativeKey").GetString()!;
        Assert.StartsWith("batch_user/", manifestKey, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_exportRoot, manifestKey.Replace('/', Path.DirectorySeparatorChar))));
        Assert.True(File.Exists(Path.Combine(_exportRoot, "batch_user", "MSFT_D1.png")));
        Assert.True(File.Exists(Path.Combine(_exportRoot, "batch_user", "7203-T_W1.png")));
    }

    [Fact]
    public async Task AiRecognitionV1_NeverLoadsAppearanceSource_AndRejectsThemeModeOrIncludeHeader()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        using (JsonDocument badTheme = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT"],"style":"AiRecognitionV1","themeMode":"Dark"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(badTheme));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(badTheme));
        }

        using (JsonDocument badHeader = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT"],"style":"AiRecognitionV1","includeHeader":true}"""))!)
        {
            Assert.True(McpTestSupport.IsError(badHeader));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(badHeader));
        }

        using JsonDocument ok = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420}"""))!;
        Assert.False(McpTestSupport.IsError(ok), McpTestSupport.Structured(ok).ToString());
        JsonElement result = McpTestSupport.Structured(ok);
        Assert.Equal(AiChartImageStyle.Name, result.GetProperty("style").GetString());
        Assert.Equal(64, result.GetProperty("styleHash").GetString()!.Length);
        Assert.Equal(0, appearance.LoadCount);
    }

    [Fact]
    public async Task OverwriteFalseSkipsExistingImages_AndOverwriteTrueReplacesThem()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);
        const string firstArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"ov_test","overwrite":false}""";

        using (JsonDocument first = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", firstArgs))!)
        {
            Assert.False(McpTestSupport.IsError(first));
            Assert.Equal(1, McpTestSupport.Structured(first).GetProperty("succeeded").GetInt32());
            Assert.Equal(0, McpTestSupport.Structured(first).GetProperty("skipped").GetInt32());
        }

        using (JsonDocument second = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", firstArgs))!)
        {
            Assert.False(McpTestSupport.IsError(second));
            Assert.Equal(0, McpTestSupport.Structured(second).GetProperty("succeeded").GetInt32());
            Assert.Equal(1, McpTestSupport.Structured(second).GetProperty("skipped").GetInt32());
        }

        const string overwriteArgs = """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"ov_test","overwrite":true}""";
        using (JsonDocument third = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", overwriteArgs))!)
        {
            Assert.False(McpTestSupport.IsError(third));
            Assert.Equal(1, McpTestSupport.Structured(third).GetProperty("succeeded").GetInt32());
            Assert.Equal(0, McpTestSupport.Structured(third).GetProperty("skipped").GetInt32());
        }
    }

    [Fact]
    public async Task MergeManifestMode_ReturnsDataUnavailableWhenExistingManifestIsCorrupt()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);
        string subdirPath = Path.Combine(_exportRoot, "corrupt_merge");
        Directory.CreateDirectory(subdirPath);
        File.WriteAllText(Path.Combine(subdirPath, "manifest.json"), "{not-valid-json");

        using JsonDocument response = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"corrupt_merge","manifestMode":"Merge"}"""))!;

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.ErrorCodeOf(response));
    }

    [Fact]
    public async Task ValidatesTargetMutualExclusion_AndEnforcesBatchLimits()
    {
        McpMessageDispatcher dispatcher = await StartAsync(
            enableChartExport: true,
            limitOverrides: new[] { ("MaxChartExportSymbols", "2"), ("MaxChartExportImages", "2") });

        using (JsonDocument neither = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"style":"AiRecognitionV1"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(neither));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(neither));
        }

        using (JsonDocument offsetWithSymbols = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT"],"offset":1,"style":"AiRecognitionV1"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(offsetWithSymbols));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(offsetWithSymbols));
        }

        using (JsonDocument tooManyImages = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", """{"symbols":["MSFT","7203.T"],"timeFrames":["D1","W1"],"style":"AiRecognitionV1"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(tooManyImages));
            Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(tooManyImages));
        }
    }

    [Fact]
    public async Task PartialFailure_RecordsSanitizedFailureWithoutLeakingHostPaths()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);
        using JsonDocument response = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT","NOSUCH"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":640,"height":420,"exportSubdir":"partial"}"""))!;

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(2, result.GetProperty("requested").GetInt32());
        Assert.Equal(1, result.GetProperty("succeeded").GetInt32());
        Assert.Equal(1, result.GetProperty("failed").GetInt32());
        Assert.True(result.GetProperty("manifestWritten").GetBoolean());

        JsonElement failure = Assert.Single(result.GetProperty("failures").EnumerateArray());
        Assert.Equal("NOSUCH", failure.GetProperty("symbol").GetString());
        Assert.Equal("SYMBOL_NOT_FOUND", failure.GetProperty("code").GetString());
        Assert.DoesNotContain(_exportRoot, failure.GetProperty("message").GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CountingChartAppearanceSource : IReadOnlyChartAppearanceSource
    {
        private int _loadCount;

        public int LoadCount => Volatile.Read(ref _loadCount);

        public Task<ChartAppearanceSnapshot> LoadSnapshotAsync(ChartAppearanceThemeRequest themeRequest, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
            AppThemeMode mode = themeRequest == ChartAppearanceThemeRequest.Dark ? AppThemeMode.Dark : AppThemeMode.Light;
            ThemeColors colors = mode == AppThemeMode.Dark ? ThemeColors.Dark : ThemeColors.Light;
            return Task.FromResult(new ChartAppearanceSnapshot(
                new GlobalChartSettings(),
                mode,
                colors,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(),
                Array.Empty<string>()));
        }
    }

    [Fact]
    public async Task AspectRatioPer100_ComputesDerivedDimensionsAndRejectsXorOrBoundViolations()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        // Width anchor 1000, R = 50 -> 1000x500
        using (JsonDocument widthResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"width":1000,"aspectRatioPer100":50,"exportSubdir":"ar_w"}"""))!)
        {
            Assert.False(McpTestSupport.IsError(widthResp), McpTestSupport.Structured(widthResp).ToString());
            JsonElement res = McpTestSupport.Structured(widthResp);
            Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
            string pngPath = Directory.GetFiles(Path.Combine(_exportRoot, "ar_w"), "*.png", SearchOption.AllDirectories).Single();
            using var bmp = global::SkiaSharp.SKBitmap.Decode(pngPath);
            Assert.Equal(1000, bmp.Width);
            Assert.Equal(500, bmp.Height);
        }

        // Height anchor 540, R = 56.25 -> 960x540
        using (JsonDocument heightResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","barCount":30,"height":540,"aspectRatioPer100":56.25,"exportSubdir":"ar_h"}"""))!)
        {
            Assert.False(McpTestSupport.IsError(heightResp), McpTestSupport.Structured(heightResp).ToString());
            string pngPath = Directory.GetFiles(Path.Combine(_exportRoot, "ar_h"), "*.png", SearchOption.AllDirectories).Single();
            using var bmp = global::SkiaSharp.SKBitmap.Decode(pngPath);
            Assert.Equal(960, bmp.Width);
            Assert.Equal(540, bmp.Height);
        }

        // Both width and height -> INVALID_ARGUMENT
        using (JsonDocument both = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","width":1000,"height":500,"aspectRatioPer100":50}"""))!)
        {
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(both));
        }

        // Neither width nor height -> INVALID_ARGUMENT
        using (JsonDocument neither = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","aspectRatioPer100":50}"""))!)
        {
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(neither));
        }

        // Derived height > max (1500 * 100 / 100 = 1500 > 1200) -> LIMIT_EXCEEDED
        using (JsonDocument tooTall = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"AiRecognitionV1","width":1500,"aspectRatioPer100":100}"""))!)
        {
            Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(tooTall));
        }
    }

    [Fact]
    public async Task SparklineWithTransparentBackgroundAndThemeMode_ExportsCompactTransparentPng()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        using JsonDocument resp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"preset":"Sparkline","background":"Transparent","themeMode":"Dark","exportSubdir":"spark_trans"}"""))!;

        Assert.False(McpTestSupport.IsError(resp), McpTestSupport.Structured(resp).ToString());
        JsonElement res = McpTestSupport.Structured(resp);
        Assert.Equal(1, res.GetProperty("succeeded").GetInt32());
        string pngPath = Path.Combine(_exportRoot, "spark_trans", "MSFT_D1.png");
        Assert.True(File.Exists(pngPath));
        using var bmp = global::SkiaSharp.SKBitmap.Decode(pngPath);
        Assert.Equal(160, bmp.Width);
        Assert.Equal(40, bmp.Height);
        Assert.Equal(0, bmp.GetPixel(0, 0).Alpha);
    }

    [Fact]
    public async Task AiRecognitionV1_RejectsSparklineAndExportIndicatorsSeparately()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        using (JsonDocument spark = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"style":"AiRecognitionV1","preset":"Sparkline"}"""))!)
        {
            Assert.True(McpTestSupport.IsError(spark));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(spark));
        }

        using (JsonDocument sep = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"style":"AiRecognitionV1","exportIndicatorsSeparately":true,"overlays":[{"id":"sma20","type":"SMA","parameters":{"Period":20}}]}"""))!)
        {
            Assert.True(McpTestSupport.IsError(sep));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(sep));
        }
    }

    [Fact]
    public async Task CustomHexBackground_ProducesDistinctStyleHashFromOmitted_AndBypassesSkipUnchangedReuse()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        using JsonDocument omittedResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"style":"UserSettings","manifestMode":"Merge","exportSubdir":"hex_diff"}"""))!;
        Assert.False(McpTestSupport.IsError(omittedResp), McpTestSupport.Structured(omittedResp).ToString());
        string omittedHash = McpTestSupport.Structured(omittedResp).GetProperty("styleHash").GetString()!;

        using JsonDocument whiteHexResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"style":"UserSettings","background":"#ffffff","themeMode":"Light","manifestMode":"Merge","skipUnchanged":true,"exportSubdir":"hex_diff"}"""))!;
        Assert.False(McpTestSupport.IsError(whiteHexResp), McpTestSupport.Structured(whiteHexResp).ToString());
        JsonElement whiteRes = McpTestSupport.Structured(whiteHexResp);
        Assert.NotEqual(omittedHash, whiteRes.GetProperty("styleHash").GetString());
        Assert.Equal(1, whiteRes.GetProperty("succeeded").GetInt32());
        Assert.Equal(0, whiteRes.GetProperty("skipped").GetInt32());
    }

    [Fact]
    public void ComputeStyleHash_AiRecognitionV1_IgnoresNonNullSnapshotThemeMode()
    {
        ChartRenderPalette palette = ChartRenderPalette.FromAiRecognitionV1(AiChartBackground.White);
        var darkSnapshot = new ChartAppearanceSnapshot(
            new GlobalChartSettings(),
            AppThemeMode.Dark,
            ThemeColors.Dark,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());

        string hashWithNull = ChartImageToolSupport.ComputeStyleHash(
            snapshot: null,
            palette,
            includeHeader: false,
            includeVolume: true,
            includeHistogram: false,
            includeSavedDrawings: false,
            width: 640,
            height: 420,
            barCount: 30,
            Array.Empty<(string, string, string, JsonElement, IReadOnlyList<string>)>(),
            Array.Empty<AiChartLegendEntry>(),
            styleName: AiChartImageStyle.Name);

        string hashWithSnapshot = ChartImageToolSupport.ComputeStyleHash(
            snapshot: darkSnapshot,
            palette,
            includeHeader: false,
            includeVolume: true,
            includeHistogram: false,
            includeSavedDrawings: false,
            width: 640,
            height: 420,
            barCount: 30,
            Array.Empty<(string, string, string, JsonElement, IReadOnlyList<string>)>(),
            Array.Empty<AiChartLegendEntry>(),
            styleName: AiChartImageStyle.Name);

        Assert.Equal(hashWithNull, hashWithSnapshot);
    }

    [Fact]
    public async Task EvidenceTruthfulness_CoversSkipIndicatorAllNullRenderErrorConcurrentRaceAndLegacyNoBackfill()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance);

        // 1. Seed a legacy schema-1 manifest + PNG without evidence fields, then skipUnchanged must NOT backfill it
        string legacySubdir = Path.Combine(_exportRoot, "ev_legacy");
        Directory.CreateDirectory(legacySubdir);
        byte[] dummyPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        await File.WriteAllBytesAsync(Path.Combine(legacySubdir, "MSFT_D1.png"), dummyPng);

        using JsonDocument firstExport = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"style":"UserSettings","overwrite":false,"exportSubdir":"ev_legacy"}"""))!;
        Assert.False(McpTestSupport.IsError(firstExport));
        string manifestRel = McpTestSupport.Structured(firstExport).GetProperty("manifestRelativeKey").GetString()!;
        using JsonDocument skipDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_exportRoot, manifestRel.Replace('/', Path.DirectorySeparatorChar))));
        JsonElement preSkipEntry = skipDoc.RootElement.GetProperty("entries")[0];
        Assert.Equal("skipped", preSkipEntry.GetProperty("status").GetString());
        Assert.False(preSkipEntry.TryGetProperty("renderConditions", out _));
        Assert.Equal(dummyPng, await File.ReadAllBytesAsync(Path.Combine(legacySubdir, "MSFT_D1.png")));

        // 2. skipUnchanged with legacy entry absent of evidence fields preserves legacy entry verbatim
        string legacyJson = """
            {
              "schemaVersion": 1,
              "generatedAtUtc": "2026-12-10T00:00:00Z",
              "aborted": false,
              "entries": [
                {
                  "relativeKey": "ev_legacy/7203-T_D1.png",
                  "symbol": "7203-T",
                  "status": "succeeded",
                  "timeFrame": "D1",
                  "style": "AiRecognitionV1",
                  "styleHash": "unused",
                  "dataAsOf": "2026-12-09",
                  "bytesWritten": 8,
                  "sourceDailyAsOf": "2026-12-09",
                  "requestedBarCount": 20
                }
              ]
            }
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
        await File.WriteAllBytesAsync(Path.Combine(legacySubdir, "7203-T_D1.png"), dummyPng);
        await File.WriteAllTextAsync(Path.Combine(legacySubdir, "manifest.json"), legacyJson + "\n");

        // Run valid merge first to record real styleHash + matching latest daily bar date while omitting evidence fields manually
        using JsonDocument seedHash = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["7203-T"],"timeFrames":["D1"],"barCount":20,"style":"AiRecognitionV1","manifestMode":"Merge","overwrite":true,"exportSubdir":"ev_legacy"}"""))!;
        Assert.False(McpTestSupport.IsError(seedHash));
        string realHash = McpTestSupport.Structured(seedHash).GetProperty("styleHash").GetString()!;
        using JsonDocument curManifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(legacySubdir, "manifest.json")));
        string sourceAsOf = curManifest.RootElement.GetProperty("entries")[0].GetProperty("sourceDailyAsOf").GetString()!;
        string strippedLegacy = $$"""
            {
              "schemaVersion": 1,
              "generatedAtUtc": "2026-12-10T00:00:00Z",
              "aborted": false,
              "entries": [
                {
                  "relativeKey": "ev_legacy/7203-T_D1.png",
                  "symbol": "7203-T",
                  "status": "succeeded",
                  "timeFrame": "D1",
                  "style": "AiRecognitionV1",
                  "styleHash": "{{realHash}}",
                  "dataAsOf": "{{sourceAsOf}}",
                  "bytesWritten": 8,
                  "sourceDailyAsOf": "{{sourceAsOf}}",
                  "requestedBarCount": 20
                }
              ]
            }
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(legacySubdir, "manifest.json"), strippedLegacy + "\n");

        using JsonDocument skippedUnchanged = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["7203-T"],"timeFrames":["D1"],"barCount":20,"style":"AiRecognitionV1","manifestMode":"Merge","skipUnchanged":true,"exportSubdir":"ev_legacy"}"""))!;
        Assert.Equal(1, McpTestSupport.Structured(skippedUnchanged).GetProperty("skipped").GetInt32());
        using JsonDocument afterUnchanged = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(legacySubdir, "manifest.json")));
        JsonElement unchangedEntry = afterUnchanged.RootElement.GetProperty("entries")[0];
        Assert.False(unchangedEntry.TryGetProperty("renderConditions", out _));
        Assert.False(unchangedEntry.TryGetProperty("priceAdjustment", out _));

        // 3. INDICATOR_ALL_NULL failure -> no renderConditions and no fabricated missingReason
        using JsonDocument allNullResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":5,"lookbackBars":5,"seriesType":"None","overlays":[{"id":"sma200","type":"SMA","parameters":{"Period":200}}],"exportSubdir":"ev_allnull"}"""))!;
        string allNullRel = McpTestSupport.Structured(allNullResp).GetProperty("manifestRelativeKey").GetString()!;
        using JsonDocument allNullDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_exportRoot, allNullRel.Replace('/', Path.DirectorySeparatorChar))));
        JsonElement allNullEntry = allNullDoc.RootElement.GetProperty("entries")[0];
        Assert.Equal("INDICATOR_ALL_NULL", allNullEntry.GetProperty("reason").GetString());
        Assert.False(allNullEntry.TryGetProperty("renderConditions", out _));
        Assert.False(allNullEntry.TryGetProperty("missingReason", out _));

        // 4. Unit-level synthetic failure (registered constituent missing its parquet file) carries derivedFrom + constituent_missing, no renderConditions
        string prevTickers = await File.ReadAllTextAsync(_fixture.TickerListPath);
        await File.WriteAllTextAsync(_fixture.TickerListPath, prevTickers.Replace("]", ",\"EMPTYLEG\"]", StringComparison.Ordinal));
        using JsonDocument missingSynthResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT * EMPTYLEG"],"timeFrames":["D1"],"barCount":20,"exportSubdir":"ev_missing"}"""))!;
        string missingRel = McpTestSupport.Structured(missingSynthResp).GetProperty("manifestRelativeKey").GetString()!;
        using JsonDocument missingDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_exportRoot, missingRel.Replace('/', Path.DirectorySeparatorChar))));
        JsonElement missingEntry = missingDoc.RootElement.GetProperty("entries")[0];
        Assert.Equal("failed", missingEntry.GetProperty("status").GetString());
        Assert.Equal("constituent_missing", missingEntry.GetProperty("missingReason").GetString());
        Assert.Equal("*", missingEntry.GetProperty("derivedFrom").GetProperty("operator").GetString());
        Assert.False(missingEntry.TryGetProperty("renderConditions", out _));

        // 5. Concurrent write race Skipped post-render must omit renderConditions
        var raceGateway = new RaceSkipWriteGateway(new FileChartExportWriteGateway(_exportRoot));
        McpMessageDispatcher raceDispatcher = await StartAsync(enableChartExport: true, appearanceSource: appearance, writeGateway: raceGateway);
        using JsonDocument raceResp = (await McpTestSupport.CallAsync(
            raceDispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"style":"UserSettings","background":"#F7EEE3","exportSubdir":"ev_race"}"""))!;
        string raceRel = McpTestSupport.Structured(raceResp).GetProperty("manifestRelativeKey").GetString()!;
        using JsonDocument raceDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_exportRoot, raceRel.Replace('/', Path.DirectorySeparatorChar))));
        JsonElement raceEntry = raceDoc.RootElement.GetProperty("entries")[0];
        Assert.Equal("skipped", raceEntry.GetProperty("status").GetString());
        Assert.False(raceEntry.TryGetProperty("renderConditions", out _));
    }

    [Fact]
    public async Task LimitSchema_OmitsUnconditionalDefaultValue_AndRetainsBoundsAndConditionalRuntimeBehavior()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);
        using JsonDocument listDoc = JsonDocument.Parse((await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":10,"method":"tools/list"}""", CancellationToken.None))!);
        JsonElement limitSchema = listDoc.RootElement
            .GetProperty("result")
            .GetProperty("tools")
            .EnumerateArray()
            .Single(t => t.GetProperty("name").GetString() == "sa_export_chart_images")
            .GetProperty("inputSchema")
            .GetProperty("properties")
            .GetProperty("limit");

        Assert.False(limitSchema.TryGetProperty("default", out _));
        Assert.Equal(1, limitSchema.GetProperty("minimum").GetInt32());
        Assert.Equal(1500, limitSchema.GetProperty("maximum").GetInt32());
        Assert.Contains("MaxCompactChartExportImages", limitSchema.GetProperty("description").GetString(), StringComparison.Ordinal);

        // Runtime conditional upper bound preserves exact behavior: limit > 50 fails non-compact, passes compact.
        using JsonDocument nonCompactOver50 = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"groupId":"00000000-0000-0000-0000-000000000001","limit":51,"barCount":20}"""))!;
        Assert.True(McpTestSupport.IsError(nonCompactOver50));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(nonCompactOver50));

        using JsonDocument compactOver50 = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"groupId":"00000000-0000-0000-0000-000000000001","limit":51,"style":"UserSettings","preset":"Sparkline"}"""))!;
        Assert.False(McpTestSupport.IsError(compactOver50), McpTestSupport.Structured(compactOver50).ToString());
    }

    [Fact]
    public async Task CandlestickWithBaseline_ReturnsInvalidArgument_AndIncompleteFolderReturnsDataUnavailable()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        using JsonDocument badBaseline = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"style":"UserSettings","baseline":{"mode":"Value","value":13455}}"""))!;
        Assert.True(McpTestSupport.IsError(badBaseline));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(badBaseline));

        Directory.Delete(_fixture.Settings.WeeklyDataPath!, recursive: true);
        McpMessageDispatcher incompleteDispatcher = await StartAsync(enableChartExport: true);
        using JsonDocument incompleteResp = (await McpTestSupport.CallAsync(
            incompleteDispatcher,
            "sa_export_chart_images",
            """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20}"""))!;
        Assert.True(McpTestSupport.IsError(incompleteResp));
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(incompleteResp));
        Assert.Contains(nameof(MarketDataSettings.WeeklyDataPath), McpTestSupport.Structured(incompleteResp).GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HorizontalLines_SupportsSeparateIndicatorExport_SkipUnchangedAndComparisonRefusal()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        using JsonDocument cmpErr = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images",
            """{"comparisonSeries":[{"symbol":"MSFT"}],"style":"UserSettings","horizontalLines":[{"price":100}]}"""))!;
        Assert.True(McpTestSupport.IsError(cmpErr));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(cmpErr));

        string baselineIndArgs = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"ind_base","exportIndicatorsSeparately":true,"overlays":[{"id":"sma5","type":"SMA","parameters":{"Period":5}}]}""";
        using JsonDocument baseResp = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", baselineIndArgs))!;
        Assert.False(McpTestSupport.IsError(baseResp), McpTestSupport.Structured(baseResp).GetRawText());
        Assert.Equal(2, McpTestSupport.Structured(baseResp).GetProperty("succeeded").GetInt32());

        string withLinesIndArgs = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"ind_lines","exportIndicatorsSeparately":true,"overlays":[{"id":"sma5","type":"SMA","parameters":{"Period":5}}],"horizontalLines":[{"price":105,"label":"Support","outOfRange":"ExpandRange"}]}""";
        using JsonDocument linesResp = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", withLinesIndArgs))!;
        Assert.False(McpTestSupport.IsError(linesResp), McpTestSupport.Structured(linesResp).GetRawText());
        Assert.Equal(2, McpTestSupport.Structured(linesResp).GetProperty("succeeded").GetInt32());

        string basePrimary = Path.Combine(_exportRoot, "ind_base", "MSFT_D1.png");
        string linesPrimary = Path.Combine(_exportRoot, "ind_lines", "MSFT_D1.png");
        string baseInd = Path.Combine(_exportRoot, "ind_base", "MSFT_D1_ind_sma5.png");
        string linesInd = Path.Combine(_exportRoot, "ind_lines", "MSFT_D1_ind_sma5.png");
        using var bmpBasePrimary = global::SkiaSharp.SKBitmap.Decode(basePrimary);
        using var bmpLinesPrimary = global::SkiaSharp.SKBitmap.Decode(linesPrimary);
        using var bmpBaseInd = global::SkiaSharp.SKBitmap.Decode(baseInd);
        using var bmpLinesInd = global::SkiaSharp.SKBitmap.Decode(linesInd);
        Assert.False(bmpBasePrimary.Bytes.AsSpan().SequenceEqual(bmpLinesPrimary.Bytes));
        Assert.True(bmpBaseInd.Bytes.AsSpan().SequenceEqual(bmpLinesInd.Bytes));

        // skipUnchanged styleHash matches identical horizontalLines and invalidates when changed
        string merge1 = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"skip_hl","manifestMode":"Merge","horizontalLines":[{"price":105,"label":"S1"}]}""";
        using JsonDocument m1 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", merge1))!;
        Assert.Equal(1, McpTestSupport.Structured(m1).GetProperty("succeeded").GetInt32());

        string merge2 = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"skip_hl","manifestMode":"Merge","skipUnchanged":true,"horizontalLines":[{"price":105,"label":"S1"}]}""";
        using JsonDocument m2 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", merge2))!;
        Assert.Equal(1, McpTestSupport.Structured(m2).GetProperty("skipped").GetInt32());

        string merge3 = """{"symbols":["MSFT"],"barCount":30,"style":"UserSettings","exportSubdir":"skip_hl","manifestMode":"Merge","skipUnchanged":true,"horizontalLines":[{"price":106,"label":"S2"}]}""";
        using JsonDocument m3 = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", merge3))!;
        Assert.Equal(1, McpTestSupport.Structured(m3).GetProperty("succeeded").GetInt32());
        Assert.Equal(0, McpTestSupport.Structured(m3).GetProperty("skipped").GetInt32());
    }

    [Fact]
    public async Task OverlayVolumeMA_MatchesRenderParity_EnforcesValidationAndIsolatesPerItemSafetyFailure()
    {
        McpMessageDispatcher dispatcher = await StartAsync(enableChartExport: true);

        // Validation errors
        foreach (string badArgs in new[]
        {
            """{"symbols":["MSFT"],"overlayVolumeMA":null,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbols":["MSFT"],"overlayVolumeMA":true,"includeVolume":false,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbols":["MSFT"],"overlayVolumeMA":true,"exportIndicatorsSeparately":true,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbols":["MSFT"],"overlayVolumeMA":true,"preset":"Sparkline","includeVolume":true,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbols":["MSFT"],"overlayVolumeMA":true,"chartType":"Candlestick","oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbols":["MSFT"],"overlayVolumeMA":true,"oscillators":[]}""",
            """{"symbols":["MSFT"],"overlayVolumeMA":true,"oscillators":[{"id":"rsi","type":"RSI"}]}""",
            """{"symbols":["MSFT"],"overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA","priceSource":"Close"}]}""",
        })
        {
            using JsonDocument err = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", badArgs))!;
            Assert.True(McpTestSupport.IsError(err), $"Expected error for: {badArgs}");
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(err));
        }

        // Height 250 fits when overlayVolumeMA:true (2 panels) and is refused when false (4 panels)
        const string heightBase = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":20,"width":400,"height":250,"includeHeader":false,"exportSubdir":"volma_h","oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}},{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}]""";
        using JsonDocument refusedH = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", heightBase + "}"))!;
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(refusedH));

        using JsonDocument admittedH = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", heightBase + ",\"overlayVolumeMA\":true}"))!;
        Assert.False(McpTestSupport.IsError(admittedH), McpTestSupport.Structured(admittedH).GetRawText());
        Assert.Equal(1, McpTestSupport.Structured(admittedH).GetProperty("succeeded").GetInt32());

        // Single-image vs batch parity (styleHash and pixel dimensions)
        const string parityArgsExport = """{"symbols":["MSFT"],"timeFrames":["D1"],"barCount":40,"lookbackBars":60,"width":800,"height":500,"style":"UserSettings","exportSubdir":"volma_parity","overlayVolumeMA":true,"overlays":[{"id":"s5","type":"SMA","parameters":{"Period":5}}],"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}},{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}]}""";
        const string parityArgsRender = """{"symbol":"MSFT","timeFrame":"D1","barCount":40,"lookbackBars":60,"width":800,"height":500,"style":"UserSettings","overlayVolumeMA":true,"overlays":[{"id":"s5","type":"SMA","parameters":{"Period":5}}],"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}},{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}]}""";

        using JsonDocument expParity = (await McpTestSupport.CallAsync(dispatcher, "sa_export_chart_images", parityArgsExport))!;
        using JsonDocument renParity = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", parityArgsRender))!;
        Assert.False(McpTestSupport.IsError(expParity));
        Assert.False(McpTestSupport.IsError(renParity));
        Assert.Equal(
            McpTestSupport.Structured(renParity).GetProperty("styleHash").GetString(),
            McpTestSupport.Structured(expParity).GetProperty("styleHash").GetString());
        byte[] exportedPng = await File.ReadAllBytesAsync(Path.Combine(_exportRoot, "volma_parity", "MSFT_D1.png"));
        byte[] renderedPng = Convert.FromBase64String(McpTestSupport.Result(renParity).GetProperty("content")[1].GetProperty("data").GetString()!);
        using var bmpExp = global::SkiaSharp.SKBitmap.Decode(exportedPng);
        using var bmpRen = global::SkiaSharp.SKBitmap.Decode(renderedPng);
        Assert.True(bmpExp.Bytes.AsSpan().SequenceEqual(bmpRen.Bytes));
    }

    private sealed class RaceSkipWriteGateway : IChartExportWriteGateway
    {
        private readonly FileChartExportWriteGateway _inner;

        public RaceSkipWriteGateway(FileChartExportWriteGateway inner) => _inner = inner;

        public string ExportRootDirectory => _inner.ExportRootDirectory;
        public bool TryPrecheckExistingImage(string? subdir, string fileName, out string relativeKey)
        {
            relativeKey = string.IsNullOrEmpty(subdir) ? fileName : $"{subdir}/{fileName}";
            return false;
        }

        public Task<ChartExportManifestSnapshot> ReadManifestSnapshotAsync(string? subdir, string? manifestFileName = null, CancellationToken ct = default)
            => _inner.ReadManifestSnapshotAsync(subdir, manifestFileName, ct);

        public Task<ChartExportImageVerificationResult> VerifyExistingImageAsync(string? subdir, string fileName, CancellationToken ct = default)
            => _inner.VerifyExistingImageAsync(subdir, fileName, ct);

        public Task<ChartExportImageWriteResult> WriteImageAsync(ChartExportImageWriteRequest request, CancellationToken ct = default)
            => Task.FromResult(new ChartExportImageWriteResult
            {
                RelativeKey = string.IsNullOrEmpty(request.Subdir) ? request.FileName : $"{request.Subdir}/{request.FileName}",
                Status = ChartExportWriteStatus.Skipped,
                Reason = FileChartExportWriteGateway.FileAlreadyExistsReason,
                BytesWritten = 0,
            });

        public Task<ChartExportManifestWriteResult> WriteManifestAsync(ChartExportManifestWriteRequest request, CancellationToken ct = default)
            => _inner.WriteManifestAsync(request, ct);

        public Task<ChartExportManifestWriteResult> TryWriteAbortedManifestAsync(ChartExportManifestWriteRequest request, IEnumerable<string>? tempFilesToCleanup = null, CancellationToken ct = default)
            => _inner.TryWriteAbortedManifestAsync(request, tempFilesToCleanup, ct);
    }
}

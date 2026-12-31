#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.Backtest.Rebalance;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.PairTrading;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("ChildProcess")]
public sealed class OhlcQuarantineStoreTests : IDisposable
{
    private readonly string _root;
    private readonly MarketDataSettings _settings;
    private readonly IOptions<MarketDataSettings> _options;
    private readonly DuckDBConnectionManager _dbManager;

    public OhlcQuarantineStoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sa_ohlc_quarantine_tests_" + Guid.NewGuid().ToString("N"));
        _settings = new MarketDataSettings
        {
            DailyDataPath = Path.Combine(_root, "Daily"),
            WeeklyDataPath = Path.Combine(_root, "Weekly"),
            MonthlyDataPath = Path.Combine(_root, "Monthly"),
            MetadataPath = Path.Combine(_root, "Metadata"),
            TickerListPath = Path.Combine(_root, "tickers.json"),
        };
        Directory.CreateDirectory(_settings.DailyDataPath);
        Directory.CreateDirectory(_settings.WeeklyDataPath);
        Directory.CreateDirectory(_settings.MonthlyDataPath);
        Directory.CreateDirectory(_settings.MetadataPath);
        _options = Options.Create(_settings);
        _dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
    }

    public void Dispose()
    {
        _dbManager.Dispose();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch { }
    }

    private void WriteDailyParquet(string symbol, params (DateTime Date, decimal Open, decimal High, decimal Low, decimal Close, long Volume)[] bars)
        => StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcvBars(_settings.DailyDataPath!, symbol, bars);

    [Fact]
    public async Task CanonicalKeys_MissingManifest_AndCorruptManifest_BehaveStrictly()
    {
        var store = new OhlcQuarantineStore(_dbManager, _options);
        Assert.Empty(await store.GetEntriesAsync());

        WriteDailyParquet("7203-T", (new DateTime(2026, 1, 5), 100m, 105m, 95m, -1m, 1000L));
        await store.ReconcileSymbolAsync("7203.T");

        var entries = await store.GetEntriesAsync();
        Assert.Single(entries);
        Assert.True(entries.ContainsKey("7203-T"));
        Assert.Equal("7203-T", entries["7203-T"].Symbol);
        Assert.Equal(1, entries["7203-T"].InvalidBarCount);

        await File.WriteAllTextAsync(store.ManifestPath, "{corrupt-json");
        await Assert.ThrowsAsync<QuarantineManifestCorruptException>(() => store.GetEntriesAsync());
        await Assert.ThrowsAsync<QuarantineManifestCorruptException>(() => store.EvaluateSymbolAsync("7203-T"));
        await Assert.ThrowsAsync<QuarantineManifestCorruptException>(() => store.ThrowIfQuarantinedAsync("7203-T"));

        string nonCanonicalJson = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            entries = new Dictionary<string, object>
            {
                ["7203.T"] = new
                {
                    symbol = "7203-T",
                    dailyFileSizeBytes = 10,
                    dailyLastWriteTimeUtcTicks = 10,
                    invalidBarCount = 1,
                    nonMonotonicBarCount = 0,
                    firstInvalidDate = "2026-01-05",
                    reasonCodes = new[] { "NonPositivePrice" },
                    detectedAtUtc = DateTimeOffset.UtcNow,
                },
            },
        });
        await File.WriteAllTextAsync(store.ManifestPath, nonCanonicalJson);
        await Assert.ThrowsAsync<QuarantineManifestCorruptException>(() => store.GetEntriesAsync());
    }

    [Fact]
    public async Task ReadOnlyStorageState_SuppressesManifestWrites_WhileDetectingLiveViolations()
    {
        var readOnlyState = new DataStorageState(new DataStorageStatus(
            IsWritable: false,
            DataStorageReadOnlyReason.DataRootNotWritable,
            _root,
            "test read-only"));
        var store = new OhlcQuarantineStore(_dbManager, _options, readOnlyState);

        WriteDailyParquet("AAA", (new DateTime(2026, 1, 5), 100m, 105m, 95m, -2m, 100L));
        WriteDailyParquet("CL=F", (new DateTime(2026, 1, 5), -5m, -1m, -6m, -2m, 100L));

        IReadOnlyList<OhlcQuarantineEntry> audited = await store.AuditAllDailyAsync(syncManifest: true);
        Assert.False(File.Exists(store.ManifestPath));
        OhlcQuarantineEntry only = Assert.Single(audited);
        Assert.Equal("AAA", only.Symbol);

        await store.ReconcileSymbolAsync("AAA");
        await store.ClearQuarantineAsync("AAA");
        Assert.False(File.Exists(store.ManifestPath));
    }

    [Fact]
    public async Task EvaluateSymbolAsync_FingerprintMismatch_SelfHealsWhenReplacedWithCleanDailyFile()
    {
        var store = new OhlcQuarantineStore(_dbManager, _options);
        WriteDailyParquet("AAA", (new DateTime(2026, 1, 5), 100m, 105m, 95m, -1m, 100L));
        await store.ReconcileSymbolAsync("AAA");

        OhlcQuarantineStatus before = await store.EvaluateSymbolAsync("AAA");
        Assert.True(before.IsQuarantined);
        Assert.False(before.WasSelfHealed);

        // Replace with clean daily file of different length/timestamp.
        WriteDailyParquet(
            "AAA",
            (new DateTime(2026, 1, 5), 100m, 105m, 95m, 102m, 1000L),
            (new DateTime(2026, 1, 6), 102m, 106m, 101m, 104m, 1200L));

        OhlcQuarantineStatus after = await store.EvaluateSymbolAsync("AAA");
        Assert.False(after.IsQuarantined);
        Assert.True(after.WasSelfHealed);
        Assert.Empty(await store.GetEntriesAsync());
    }

    [Fact]
    public async Task ReadOnlyGateway_Coverage_MatchesContinuousFuturesParity()
    {
        WriteDailyParquet("CL=F", (new DateTime(2026, 1, 5), -5m, -1m, -6m, -2m, 100L));
        WriteDailyParquet("AAA", (new DateTime(2026, 1, 5), 10m, 11m, 9m, -1m, 100L));
        await File.WriteAllTextAsync(_settings.TickerListPath!, JsonSerializer.Serialize(new[] { "CL=F", "AAA" }));

        var readOnlyState = new DataStorageState(new DataStorageStatus(
            IsWritable: false,
            DataStorageReadOnlyReason.DataRootNotWritable,
            _root,
            "test read-only"));
        var dataService = new ParquetDataService(_dbManager, _options);
        var source = new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(_dbManager, UnavailablePythonService.Instance, _options));
        var quarantine = new OhlcQuarantineStore(_dbManager, _options, readOnlyState);
        var screener = new ScreenerService(dataService, new PythonIpcTestSettingsBase(), Array.Empty<IMarketDataProvider>(), quarantineStore: quarantine);
        var gateway = new ReadOnlyStockAnalyzerGateway(
            source,
            dataService,
            new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default),
            screener,
            new FileReadOnlyTemplateSource(Path.Combine(_root, "Templates")),
            new ScreenerTemplateEvaluator(screener),
            new BacktestRunPreparationService(dataService, quarantineStore: quarantine),
            new BacktestEvaluationService(new BacktestEngine(IndicatorFactory.Default), new BacktestReportGenerator(), new NoSamplingEvidenceTrustPolicy()),
            quarantineStore: quarantine);

        SymbolCoverage clf = await gateway.GetCoverageAsync("CL=F");
        SymbolCoverage aaa = await gateway.GetCoverageAsync("AAA");

        Assert.Equal(0, clf.TimeFrames.Single(tf => tf.TimeFrame == TimeFrame.D1).InvalidBarCount);
        Assert.Equal(1, aaa.TimeFrames.Single(tf => tf.TimeFrame == TimeFrame.D1).InvalidBarCount);
    }

    [Fact]
    public async Task ConsumerGates_ThrowOhlcQuarantinedSymbolException_ForQuarantinedSymbols()
    {
        WriteDailyParquet("BAD", (new DateTime(2026, 1, 5), 100m, 105m, 95m, -1m, 1000L));
        WriteDailyParquet(
            "MSFT",
            (new DateTime(2026, 1, 5), 100m, 105m, 95m, 102m, 1000L),
            (new DateTime(2026, 1, 6), 102m, 106m, 101m, 104m, 1200L));

        var store = new OhlcQuarantineStore(_dbManager, _options);
        await store.ReconcileSymbolAsync("BAD");
        await store.ReconcileSymbolAsync("MSFT");

        var dataService = new ParquetDataService(_dbManager, _options);
        var tfGen = new TimeFrameParquetGenerator(_dbManager, _options, NullLogger<TimeFrameParquetGenerator>.Instance, store);
        Assert.Equal(1, await tfGen.GenerateAsync("BAD"));
        Assert.False(File.Exists(Path.Combine(_settings.WeeklyDataPath!, "BAD.parquet")));

        var aligner = new Mock<IComparisonDataAligner>(MockBehavior.Strict);
        var synthetic = new SyntheticSymbolDataService(dataService, aligner.Object, quarantineStore: store);
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() => synthetic.LoadCandlesAsync("BAD + MSFT", TimeFrame.D1, 50));

        var screener = new ScreenerService(dataService, new PythonIpcTestSettingsBase(), Array.Empty<IMarketDataProvider>(), quarantineStore: store);
        ScreenerIndicatorSideConfig closeSide = ScreenerSideFrameFixtures.Close();
        var leaf = new ScreenerConditionLeaf(ScreenerSideFrameFixtures.Versus(closeSide, ComparisonOperator.GreaterThan, 0m));
        var group = new ScreenerConditionGroup(LogicalOperator.And, ImmutableArray.Create<IScreenerConditionNode>(leaf));
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() =>
            screener.ScreenAsync(new List<string> { "BAD" }, new ScreenerConditionTreeCondition(group), TimeFrame.D1, null, null, new Progress<int>(), CancellationToken.None));

        var backtestPrep = new BacktestRunPreparationService(dataService, quarantineStore: store);
        var config = new BacktestConfiguration
        {
            InitialCapital = 100_000m,
            SizingModel = PositionSizingModel.FixedQuantity,
            SizingParameter = 1m,
            InitialMarginRatio = 1m,
            MaintenanceMarginRatio = 0.5m,
        };
        var snapshot = new BacktestRunSnapshot(
            "BAD",
            TimeFrame.D1,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc),
            config,
            ImmutableArray<BacktestConditionEntry>.Empty,
            null,
            ImmutableArray<StrategyIndicatorRequest>.Empty,
            BacktestReportDefaults.BuiltIn,
            1,
            100);
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() => backtestPrep.PrepareAsync(snapshot, CancellationToken.None));

        var rebalance = new RebalanceBacktestService(
            dataService,
            screener,
            new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(_dbManager, UnavailablePythonService.Instance, _options)),
            quarantineStore: store);
        var rebalanceRequest = new RebalanceBacktestRequest(
            Symbols: new[] { "BAD", "MSFT" },
            Filter: null,
            RankBy: new[] { new RebalanceRankKey(closeSide, RebalanceSortDirection.Descending) },
            Holdings: 1,
            Frequency: RebalanceFrequency.Monthly,
            Month: 1,
            StartDate: new DateOnly(2026, 1, 1),
            EndDate: new DateOnly(2026, 1, 31),
            Account: new RebalanceAccountSettings(10_000m),
            EquityCurveGranularity: RebalanceEquityCurveGranularity.Monthly);
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() => rebalance.RunAsync(rebalanceRequest));

        var pairLoader = new PairMarketDataLoader(new Mock<IPairRawBarSource>(MockBehavior.Strict).Object, quarantineStore: store);
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() => pairLoader.ReadRawBarsNormalizedAsync("BAD", null, null, CancellationToken.None));

        var orchestrator = new TrainingOrchestrator(
            new Mock<IPythonService>(MockBehavior.Strict).Object,
            new IndicatorChannelExporter(new Mock<IMarketDataProvider>(MockBehavior.Strict).Object, IndicatorFactory.Default),
            quarantineStore: store);
        var trainingConfig = new TrainingJobConfig
        {
            Symbols = new[] { "BAD" },
            Architecture = "gbdt",
            WindowSize = 10,
            Horizon = 5,
        };
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() => orchestrator.StartTrainingAsync(trainingConfig));
    }

    [Fact]
    public async Task QuarantinedSymbol_StopsRlServices_AndSandboxDiResolvesQuarantineStore()
    {
        WriteDailyParquet("BAD", (new DateTime(2026, 1, 5), 100m, 105m, 95m, -1m, 1000L));
        var store = new OhlcQuarantineStore(_dbManager, _options);
        await store.ReconcileSymbolAsync("BAD");

        var config = new BacktestConfiguration
        {
            InitialCapital = 100_000m,
            SizingModel = PositionSizingModel.FixedQuantity,
            SizingParameter = 1m,
            InitialMarginRatio = 1m,
            MaintenanceMarginRatio = 0.5m,
        };

        var registry = new Mock<StockAnalyzer.Core.Services.ReinforcementLearning.IRlModelGenerationRegistry>(MockBehavior.Strict).Object;
        var rlTraining = new StockAnalyzer.Core.Services.ReinforcementLearning.RlTrainingService(registry, dataRoot: _root, quarantineStore: store);
        var rlJob = new StockAnalyzer.Core.Models.ReinforcementLearning.RlTrainingJob("BAD", new DateOnly(2025, 1, 1), new DateOnly(2026, 2, 1), config);
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() => rlTraining.RunAsync(rlJob));

        var portfolioSettings = new StockAnalyzer.Core.Models.Settings.RlPortfolioSettings();
        var rlPortfolio = new StockAnalyzer.Core.Services.ReinforcementLearning.RlPortfolioService(portfolioSettings, dataRoot: _root, quarantineStore: store);
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() =>
            rlPortfolio.PreflightAsync(new[] { "BAD", "MSFT" }, new DateOnly(2025, 1, 1), new DateOnly(2026, 2, 1), false,
                StockAnalyzer.Core.Models.ReinforcementLearning.RlPanelEvaluationMode.Standard, CancellationToken.None));
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() =>
            rlPortfolio.SuggestStartAsync(new[] { "BAD", "MSFT" }, new DateOnly(2026, 2, 1),
                StockAnalyzer.Core.Models.ReinforcementLearning.RlPanelEvaluationMode.Standard, CancellationToken.None));
        var portfolioRequest = new StockAnalyzer.Core.Services.ReinforcementLearning.RlPortfolioRunRequest(
            ImmutableArray.Create("BAD", "MSFT"),
            new DateOnly(2025, 1, 1),
            new DateOnly(2026, 2, 1),
            false,
            StockAnalyzer.Core.Models.ReinforcementLearning.RlPanelEvaluationMode.Standard,
            config,
            SmokeOnly: true);
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() =>
            rlPortfolio.RunAsync(portfolioRequest, null, CancellationToken.None));

        var rlTransfer = new StockAnalyzer.Core.Services.ReinforcementLearning.RlPortfolioTransferService(portfolioSettings, dataRoot: _root, quarantineStore: store);
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() =>
            rlTransfer.EvaluateStoredModelAsync(Guid.NewGuid(), portfolioRequest, CancellationToken.None));

        var qValue = new StockAnalyzer.Core.Services.ReinforcementLearning.QValueService(registry, dataRoot: _root, quarantineStore: store);
        string sandboxDir = Path.Combine(StockAnalyzer.Core.Execution.EphemeralSandbox.Root, $"qtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(sandboxDir);
        string dummyOnnx = Path.Combine(sandboxDir, "dummy.onnx");
        try
        {
            await File.WriteAllBytesAsync(dummyOnnx, Array.Empty<byte>());
            await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() =>
                qValue.ReplayEphemeralAsync(dummyOnnx, "BAD", new DateOnly(2026, 1, 5), 0));
        }
        finally
        {
            try { Directory.Delete(sandboxDir, recursive: true); } catch { }
        }

        var diServices = new ServiceCollection();
        StockAnalyzer.Core.Execution.SandboxedExecutionServiceCollectionExtensions.AddStockAnalyzerSandboxedExecution(
            diServices, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        var orchestratorDescriptor = Assert.Single(diServices, d => d.ServiceType == typeof(ITrainingOrchestrator));
        Assert.NotNull(orchestratorDescriptor.ImplementationFactory);

        var marketDataSource = new Mock<IReadOnlyMarketDataSource>(MockBehavior.Loose).Object;
        var fakeProvider = new Mock<IServiceProvider>();
        fakeProvider.Setup(p => p.GetService(typeof(IReadOnlyMarketDataSource))).Returns(marketDataSource);
        fakeProvider.Setup(p => p.GetService(typeof(IIndicatorFactory))).Returns(IndicatorFactory.Default);
        fakeProvider.Setup(p => p.GetService(typeof(IOhlcQuarantineStore))).Returns(store);
        fakeProvider.Setup(p => p.GetService(typeof(StockAnalyzer.Core.Execution.IPythonExecutableResolver)))
            .Returns(new Mock<StockAnalyzer.Core.Execution.IPythonExecutableResolver>().Object);

        var sandboxOrchestrator = Assert.IsType<TrainingOrchestrator>(orchestratorDescriptor.ImplementationFactory!(fakeProvider.Object));
        const System.Reflection.BindingFlags nonPublicInstance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        Assert.Same(store, typeof(TrainingOrchestrator).GetField("_quarantineStore", nonPublicInstance)!.GetValue(sandboxOrchestrator));
    }

    [Fact]
    public async Task Qr01_AssetClassProfiles_AllowNonPositivePricesOnlyForContinuousFutures()
    {
        WriteDailyParquet("CL=F", (new DateTime(2026, 1, 5), -5m, -1m, -6m, -2m, 100L));
        WriteDailyParquet("ES=F", (new DateTime(2026, 1, 5), 0m, 10m, 0m, 5m, 100L));
        WriteDailyParquet("USDJPY=X", (new DateTime(2026, 1, 5), 100m, 105m, 95m, -1m, 100L)); // FX: NO currency exemption
        WriteDailyParquet("^GSPC", (new DateTime(2026, 1, 5), 100m, 105m, 95m, 0m, 100L));    // Index: rejected
        WriteDailyParquet("7203-T", (new DateTime(2026, 1, 5), 100m, 105m, 95m, -2m, 100L));   // Equity: rejected
        WriteDailyParquet("SYNTH_01", (new DateTime(2026, 1, 5), 100m, 105m, 95m, -3m, 100L)); // Non-futures/unmapped: rejected

        var store = new OhlcQuarantineStore(_dbManager, _options);
        OhlcDiagnosticDryRunReport report = await store.AuditDiagnosticDryRunAsync();

        Assert.False(report.IsIncomplete);
        Assert.Equal(6, report.CanonicalSymbolCount);
        Assert.Equal(4, report.AnomalousSymbolCount);
        Assert.Equal(new[] { "7203-T", "SYNTH_01", "USDJPY=X", "^GSPC" }, report.Entries.Select(e => e.Symbol).ToArray());
    }

    [Theory]
    [InlineData(19, 1, OhlcDiagnosticBreakerState.Clear, false)]
    [InlineData(20, 1, OhlcDiagnosticBreakerState.Clear, false)]
    [InlineData(20, 2, OhlcDiagnosticBreakerState.Trip, true)]
    [InlineData(1000, 50, OhlcDiagnosticBreakerState.Clear, false)]
    [InlineData(1020, 51, OhlcDiagnosticBreakerState.Trip, true)]
    [InlineData(0, 0, OhlcDiagnosticBreakerState.Skipped, false)]
    public void Qr02_EvaluateDiagnosticBreaker_ExactThresholds_AndNullUnknownProjection(
        int total, int anomalous, OhlcDiagnosticBreakerState expectedState, bool expectedTripped)
    {
        OhlcDiagnosticDryRunReport report = OhlcQuarantineStore.EvaluateDiagnosticBreaker(total, anomalous, projectedOwnedBytes: null);

        Assert.False(report.IsIncomplete);
        Assert.Equal(expectedState, report.BreakerState);
        Assert.Equal(expectedTripped, report.IsTripped);
        Assert.Null(report.ProjectedOwnedBytes);
        Assert.Equal(100L * 1024L * 1024L, report.OwnedBytesThreshold);

        if (total > 0)
        {
            Assert.Equal(OhlcDiagnosticBreakerState.Trip,
                OhlcQuarantineStore.EvaluateDiagnosticBreaker(1, 0, projectedOwnedBytes: 100L * 1024L * 1024L).BreakerState);
            Assert.Equal(OhlcDiagnosticBreakerState.Clear,
                OhlcQuarantineStore.EvaluateDiagnosticBreaker(1, 0, projectedOwnedBytes: (100L * 1024L * 1024L) - 1).BreakerState);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => OhlcQuarantineStore.EvaluateDiagnosticBreaker(1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => OhlcQuarantineStore.EvaluateDiagnosticBreaker(1, 0, projectedOwnedBytes: -1));
    }

    [Fact]
    public async Task Qr02_And_Qr03_DiagnosticDryRun_DetectsDuplicatesAsIncomplete_AndNeverMutatesOnMalformedOrCanceled()
    {
        WriteDailyParquet("7203-T", (new DateTime(2026, 1, 5), 100m, 105m, 95m, 102m, 1000L));
        WriteDailyParquet("7203.T", (new DateTime(2026, 1, 5), 100m, 105m, 95m, 102m, 1000L));
        await File.WriteAllBytesAsync(Path.Combine(_settings.DailyDataPath!, "CORRUPT.parquet"), new byte[] { 1, 2, 3, 4 });

        var snapshot = Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToDictionary(p => p, p => (Bytes: File.ReadAllBytes(p), LastWriteUtc: File.GetLastWriteTimeUtc(p)));

        var store = new OhlcQuarantineStore(_dbManager, _options);
        OhlcDiagnosticDryRunReport report = await store.AuditDiagnosticDryRunAsync();

        Assert.True(report.IsIncomplete);
        Assert.Equal(OhlcDiagnosticBreakerState.Incomplete, report.BreakerState);
        Assert.Contains("conflicting_duplicate:7203-T", report.IncompleteReasons);
        Assert.Null(report.ProjectedOwnedBytes);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.AuditDiagnosticDryRunAsync(cancellationToken: cts.Token));

        var after = Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(snapshot.Keys.ToArray(), after);
        foreach (string path in after)
        {
            Assert.Equal(snapshot[path].Bytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(snapshot[path].LastWriteUtc, File.GetLastWriteTimeUtc(path));
        }
        Assert.False(File.Exists(store.ManifestPath));
    }
}

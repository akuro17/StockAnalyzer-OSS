using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// Rigorous contract tests for CMT02: bounded causal binary multiplication (<c>*</c>),
/// pre-OHLC validation, 4-corner interval envelope, exact <c>Int64</c> missing-rate gating,
/// As-Of causal leg clipping, non-fallback on W1/MN1 rejection, and deterministic <c>__h&lt;hash8&gt;</c> filenames.
/// </summary>
public sealed class SyntheticMultiplicationContractTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(60, "LEG_A", "LEG_B");

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Multiply_FourCornerIntervalEnvelope_MixedSigns_EnforcesAwayFromZeroAndOhlcInvariant()
    {
        var ts1 = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var ts2 = new DateTime(2024, 1, 3, 0, 0, 0, DateTimeKind.Utc);
        var aligned = new ComparisonAlignedData(
            "A",
            new[] { ts1, ts2 },
            new Dictionary<string, CandleData?[]>
            {
                ["A"] = new CandleData?[]
                {
                    new CandleData(ts1, -2m, 3m, -5m, 1m, 500L),
                    new CandleData(ts2, 0m, 0m, 0m, 0m, -10L),
                },
                ["B"] = new CandleData?[]
                {
                    new CandleData(ts1, 4m, 6m, -3m, -2m, 200L),
                    new CandleData(ts2, -10m, -5m, -12m, -8m, 300L),
                },
            },
            Array.Empty<string>());

        var expr = new SyntheticSymbolExpression("A", "B", SeriesOperation.Multiply, '*', true, "A * B");
        SyntheticCandleComputationResult result = SyntheticCandleCalculator.ComputeCandlesWithDiagnostics(aligned, expr);

        Assert.Equal(SyntheticCandleStatus.Succeeded, result.Status);
        Assert.Equal(2, result.Candles.Count);

        // Bar 1 corners: H*H=18, H*L=-9, L*H=-30, L*L=15 => H=18, L=-30; O=-8, C=-2
        CandleData c1 = result.Candles[0];
        Assert.Equal(-8m, c1.Open);
        Assert.Equal(-2m, c1.Close);
        Assert.Equal(18m, c1.High);
        Assert.Equal(-30m, c1.Low);
        Assert.Equal(200L, c1.Volume);

        // Bar 2 zero leg: valid OHLC=0, negative volume clamped to 0
        CandleData c2 = result.Candles[1];
        Assert.Equal(0m, c2.Open);
        Assert.Equal(0m, c2.High);
        Assert.Equal(0m, c2.Low);
        Assert.Equal(0m, c2.Close);
        Assert.Equal(0L, c2.Volume);
    }

    [Fact]
    public void Multiply_RoundingUsesSingleAwayFromZero_AndMaintainsHighLowContainment()
    {
        var ts = new DateTime(2024, 1, 5, 0, 0, 0, DateTimeKind.Utc);
        var aligned = new ComparisonAlignedData(
            "A",
            new[] { ts },
            new Dictionary<string, CandleData?[]>
            {
                ["A"] = new CandleData?[] { new CandleData(ts, 1.00005m, 1.00005m, 1.00005m, 1.00005m, 100L) },
                ["B"] = new CandleData?[] { new CandleData(ts, 0.00005m, 0.00005m, 0.00005m, 0.00005m, 100L) },
            },
            Array.Empty<string>());

        var expr = new SyntheticSymbolExpression("A", "B", SeriesOperation.Multiply, '*', true, "A * B");
        var candles = SyntheticCandleCalculator.ComputeCandles(aligned, expr);

        Assert.Single(candles);
        // 1.00005 * 0.00005 = 0.0000500025 -> Round(..., 8, AwayFromZero) = 0.00005000m
        Assert.Equal(0.00005000m, candles[0].Open);
        Assert.True(candles[0].Low <= Math.Min(candles[0].Open, candles[0].Close));
        Assert.True(candles[0].High >= Math.Max(candles[0].Open, candles[0].Close));
    }

    [Fact]
    public void Multiply_PreOhlcViolation_Overflow_AndMagnitudeCap_FollowSingleExclusionPriority()
    {
        var d0 = new DateTime(2024, 1, 1);
        var d1 = new DateTime(2024, 1, 2);
        var d2 = new DateTime(2024, 1, 3);
        var d3 = new DateTime(2024, 1, 4);
        var d4 = new DateTime(2024, 1, 5);
        var d5 = new DateTime(2024, 1, 6);
        var d6 = new DateTime(2024, 1, 7);
        var d7 = new DateTime(2024, 1, 8);

        // 8 bars total: 5 valid (d3 at exact +10^15 cap, d4 at exact -10^15 cap, d5..d7 normal), 3 excluded (d0 gap, d1 corrupt OHLC, d2 >10^15)
        // Note 2*(8-5) = 6 <= 8 so overall batch succeeds!
        var aligned = new ComparisonAlignedData(
            "A",
            new[] { d0, d1, d2, d3, d4, d5, d6, d7 },
            new Dictionary<string, CandleData?[]>
            {
                ["A"] = new CandleData?[]
                {
                    new CandleData(d0, 10m, 10m, 10m, 10m, 100L), // gap on B + would also violate nothing
                    new CandleData(d1, 10m, 9m, 10m, 10m, 100L),  // invalid OHLC (High < Open)
                    new CandleData(d2, 1_000_000_000m, 1_000_000_001m, 1_000_000_000m, 1_000_000_000m, 100L), // exceeds 10^15
                    new CandleData(d3, 1_000_000_000m, 1_000_000_000m, 1_000_000_000m, 1_000_000_000m, 100L), // exact +10^15 (allowed)
                    new CandleData(d4, -1_000_000_000m, -1_000_000_000m, -1_000_000_000m, -1_000_000_000m, 100L), // exact -10^15 via B positive
                    new CandleData(d5, 10m, 12m, 9m, 11m, 100L),
                    new CandleData(d6, 10m, 12m, 9m, 11m, 100L),
                    new CandleData(d7, 10m, 12m, 9m, 11m, 100L),
                },
                ["B"] = new CandleData?[]
                {
                    null, // Priority 1: date_gap
                    new CandleData(d1, 2_000_000_000_000m, 2_000_000_000_000m, 2_000_000_000_000m, 2_000_000_000_000m, 100L), // invalid OHLC counted ONCE, not value_limit
                    new CandleData(d2, 1_000_000m, 1_000_000m, 1_000_000m, 1_000_000m, 100L), // 1000000001 * 1000000 > 1e15 -> value_limit
                    new CandleData(d3, 1_000_000m, 1_000_000m, 1_000_000m, 1_000_000m, 100L), // exact +1e15
                    new CandleData(d4, 1_000_000m, 1_000_000m, 1_000_000m, 1_000_000m, 100L), // exact -1e15
                    new CandleData(d5, 2m, 3m, 1m, 2m, 100L),
                    new CandleData(d6, 2m, 3m, 1m, 2m, 100L),
                    new CandleData(d7, 2m, 3m, 1m, 2m, 100L),
                },
            },
            Array.Empty<string>());

        var expr = new SyntheticSymbolExpression("A", "B", SeriesOperation.Multiply, '*', true, "A * B");
        SyntheticCandleComputationResult result = SyntheticCandleCalculator.ComputeCandlesWithDiagnostics(aligned, expr);

        Assert.Equal(SyntheticCandleStatus.Succeeded, result.Status);
        Assert.Equal(8, result.AdoptedTimelineLength);
        Assert.Equal(5, result.ValidBarCount);
        Assert.Equal(1, result.DateGapCount);
        Assert.Equal(1, result.InvalidValueCount);
        Assert.Equal(1, result.ValueLimitExcludedCount);
        Assert.Equal(SyntheticCalculationPolicy.MaxMultiplicationMagnitude, result.Candles[0].High);
        Assert.Equal(-SyntheticCalculationPolicy.MaxMultiplicationMagnitude, result.Candles[1].Low);
    }

    [Fact]
    public void Multiply_MissingRateGate_Exact50PercentPasses_Above50PercentRejectsEmpty()
    {
        var expr = new SyntheticSymbolExpression("A", "B", SeriesOperation.Multiply, '*', true, "A * B");

        // Exact 50%: T=4, N=2 => 2*(4-2) == 4 (allowed)
        var ts4 = Enumerable.Range(1, 4).Select(d => new DateTime(2024, 1, d)).ToArray();
        var alignedExact50 = new ComparisonAlignedData(
            "A",
            ts4,
            new Dictionary<string, CandleData?[]>
            {
                ["A"] = ts4.Select(t => (CandleData?)new CandleData(t, 10m, 10m, 10m, 10m, 100L)).ToArray(),
                ["B"] = new CandleData?[]
                {
                    new CandleData(ts4[0], 2m, 2m, 2m, 2m, 100L),
                    null,
                    new CandleData(ts4[2], 3m, 3m, 3m, 3m, 100L),
                    null,
                },
            },
            Array.Empty<string>());

        SyntheticCandleComputationResult pass50 = SyntheticCandleCalculator.ComputeCandlesWithDiagnostics(alignedExact50, expr);
        Assert.Equal(SyntheticCandleStatus.Succeeded, pass50.Status);
        Assert.Equal(2, pass50.Candles.Count);

        // Above 50%: T=5, N=2 => 2*(5-2)=6 > 5 (rejected)
        var ts5 = Enumerable.Range(1, 5).Select(d => new DateTime(2024, 1, d)).ToArray();
        var alignedOver50 = new ComparisonAlignedData(
            "A",
            ts5,
            new Dictionary<string, CandleData?[]>
            {
                ["A"] = ts5.Select(t => (CandleData?)new CandleData(t, 10m, 10m, 10m, 10m, 100L)).ToArray(),
                ["B"] = new CandleData?[]
                {
                    new CandleData(ts5[0], 2m, 2m, 2m, 2m, 100L),
                    null,
                    new CandleData(ts5[2], 3m, 3m, 3m, 3m, 100L),
                    null,
                    null,
                },
            },
            Array.Empty<string>());

        SyntheticCandleComputationResult rejected = SyntheticCandleCalculator.ComputeCandlesWithDiagnostics(alignedOver50, expr);
        Assert.Equal(SyntheticCandleStatus.QualityThresholdRejected, rejected.Status);
        Assert.Empty(rejected.Candles);
        Assert.Equal(5, rejected.AdoptedTimelineLength);
        Assert.Equal(2, rejected.ValidBarCount);
    }

    [Fact]
    public async Task Multiply_Weekly_NeverFallsBackToStoredWeeklyWhenDailyRejected()
    {
        var weeklyFallbackBar = new CandleData(new DateTime(2024, 1, 8), 99m, 100m, 98m, 99m, 1000L);
        var d1 = new DateTime(2024, 1, 8);
        var d2 = new DateTime(2024, 1, 9);
        var d3 = new DateTime(2024, 1, 10);
        var d4 = new DateTime(2024, 1, 11);
        var d5 = new DateTime(2024, 1, 12);

        var dataService = new DictionaryDataService(new Dictionary<(string, TimeFrame), IReadOnlyList<CandleData>>
        {
            [("A", TimeFrame.D1)] = new[]
            {
                new CandleData(d1, 10m, 10m, 10m, 10m, 100L),
                new CandleData(d2, 10m, 10m, 10m, 10m, 100L),
                new CandleData(d3, 10m, 10m, 10m, 10m, 100L),
            },
            [("B", TimeFrame.D1)] = new[]
            {
                new CandleData(d1, 2m, 2m, 2m, 2m, 100L),
                new CandleData(d4, 2m, 2m, 2m, 2m, 100L),
                new CandleData(d5, 2m, 2m, 2m, 2m, 100L), // 1/3 aligned in both directions -> quality rejected
            },
            [("A", TimeFrame.W1)] = new[] { weeklyFallbackBar },
            [("B", TimeFrame.W1)] = new[] { weeklyFallbackBar },
        });

        var service = new SyntheticSymbolDataService(dataService);
        IReadOnlyList<CandleData> weekly = await service.LoadCandlesAsync("A * B", TimeFrame.W1, 10);
        Assert.Empty(weekly);

        // When daily overlap is empty, existing '+' falls back to stored W1 while '*' MUST NOT.
        var onlyWeeklyFallback = new DictionaryDataService(new Dictionary<(string, TimeFrame), IReadOnlyList<CandleData>>
        {
            [("A", TimeFrame.D1)] = new[] { new CandleData(d1, 10m, 10m, 10m, 10m, 100L) },
            [("B", TimeFrame.D1)] = new[] { new CandleData(d2, 2m, 2m, 2m, 2m, 100L) },
            [("A", TimeFrame.W1)] = new[] { weeklyFallbackBar },
            [("B", TimeFrame.W1)] = new[] { weeklyFallbackBar },
        });
        var fallbackService = new SyntheticSymbolDataService(onlyWeeklyFallback);
        Assert.Empty(await fallbackService.LoadCandlesAsync("A * B", TimeFrame.W1, 10));
        Assert.NotEmpty(await fallbackService.LoadCandlesAsync("A + B", TimeFrame.W1, 10));
    }

    [Fact]
    public async Task Multiply_AsOfEndDate_ClipsBeforeAlignmentSoFutureBarsNeverAffectQualityGate()
    {
        var d1 = new DateTime(2024, 1, 2);
        var d2 = new DateTime(2024, 1, 3);
        var d3 = new DateTime(2024, 1, 4);
        var futureA1 = new DateTime(2025, 1, 2);
        var futureA2 = new DateTime(2025, 1, 3);
        var futureA3 = new DateTime(2025, 1, 4);
        var futureA4 = new DateTime(2025, 1, 5);
        var futureB1 = new DateTime(2025, 1, 6);
        var futureB2 = new DateTime(2025, 1, 7);
        var futureB3 = new DateTime(2025, 1, 8);
        var futureB4 = new DateTime(2025, 1, 9);

        // Pre-cutoff (<= 2024-01-04): 3/3 valid (0% missing).
        // Future (2025): LEG_A and LEG_B trade on 4 disjoint dates each, making full-history missing rate 4/7 > 50% in both directions.
        // Under strict As-Of causality, querying with endDate=2024-01-04 MUST NOT be rejected by future 2025 bars!
        var leftBars = new (DateTime Date, decimal Close)[]
        {
            (d1, 10m),
            (d2, 10m),
            (d3, 10m),
            (futureA1, 10m),
            (futureA2, 10m),
            (futureA3, 10m),
            (futureA4, 10m),
        };
        var rightBars = new (DateTime Date, decimal Close)[]
        {
            (d1, 2m),
            (d2, 3m),
            (d3, 4m),
            (futureB1, 5m),
            (futureB2, 6m),
            (futureB3, 7m),
            (futureB4, 8m),
        };

        File.Delete(Path.Combine(_fixture.DailyDirectory, "LEG_A.parquet"));
        File.Delete(Path.Combine(_fixture.DailyDirectory, "LEG_B.parquet"));
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, "LEG_A", leftBars);
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, "LEG_B", rightBars);

        using var db = new DuckDBConnectionManager();
        var provider = new ParquetMarketDataProvider(db, UnavailablePythonService.Instance, Options.Create(_fixture.Settings));
        var source = new ParquetReadOnlyMarketDataSource(provider);
        var parquet = new ParquetDataService(db, Options.Create(_fixture.Settings));
        var dataService = new SyntheticSymbolDataService(parquet, ComparisonDataAligner.CreateStrict(parquet));
        var screener = new ScreenerService(dataService, new PythonIpcTestSettingsBase(), new[] { new ReadOnlyMetadataMarketDataProvider(source) });
        var gateway = new ReadOnlyStockAnalyzerGateway(
            source,
            dataService,
            new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default),
            screener,
            new FileReadOnlyTemplateSource(Path.Combine(_fixture.Root, "Templates", "Screener")),
            new ScreenerTemplateEvaluator(screener),
            new BacktestRunPreparationService(dataService),
            new BacktestEvaluationService(new BacktestEngine(IndicatorFactory.Default), new BacktestReportGenerator(), new NoSamplingEvidenceTrustPolicy()));

        // Without endDate: future gaps trigger quality_threshold_rejected (>50% missing).
        var fullDiag = await dataService.LoadCandlesWithDiagnosticsAsync("LEG_A * LEG_B", TimeFrame.D1, 0);
        Assert.Equal(SyntheticCandleStatus.QualityThresholdRejected, fullDiag.Status);
        Assert.Empty(fullDiag.Candles);

        // With endDate = 2024-01-04: causal cut excludes 2025 future bars before alignment -> 3 valid bars!
        var cutoff = new DateOnly(2024, 1, 4);
        var upTo = await gateway.GetCandlesUpToAsync("LEG_A * LEG_B", TimeFrame.D1, cutoff, 10);
        Assert.Equal(3, upTo.Count);
        Assert.Equal(40m, upTo[^1].Close);

        var range = await gateway.GetCandlesInRangeAsync("LEG_A * LEG_B", TimeFrame.D1, new DateOnly(2024, 1, 2), cutoff, 10);
        Assert.Equal(3, range.Bars.Count);
    }

    [Fact]
    public void FilenameTokens_MultiplicationAddsDeterministicSha8_AndPreventsCollisionsWithoutChangingOtherOps()
    {
        DateTime dt = new DateTime(2026, 12, 20);
        DateOnly d = new DateOnly(2026, 12, 20);

        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes("7203-T * 7267-T"));
        string expectedHash8 = Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();
        string expectedPrefix = $"7203-T___7267-T__h{expectedHash8}";

        // Alias parity: spaced/dotted/compact all resolve to identical __h<hash8>
        string mcpSpaced = ChartExportPathValidator.BuildChartPngFileName("7203 * 7267", "D1", d);
        string mcpDotted = ChartExportPathValidator.BuildChartPngFileName("7203.T * 7267.T", "D1", d, "spark");
        string mcpInd = ChartExportPathValidator.BuildStandaloneIndicatorPngFileName("7203-T*7267-T", "D1", "sma", d);
        string guiMain = ChartExportFileNameGenerator.GenerateFileName("7203 * 7267", null, dt, ImageExportFormat.Png);
        string guiInd = ChartExportFileNameGenerator.GenerateStandaloneIndicatorFileName("7203.T * 7267.T", null, "SMA(5)", dt, ImageExportFormat.Png);

        Assert.Equal($"{expectedPrefix}_D1_20261220.png", mcpSpaced);
        Assert.Equal($"{expectedPrefix}_D1_spark_20261220.png", mcpDotted);
        Assert.Equal($"{expectedPrefix}_D1_ind_sma_20261220.png", mcpInd);
        Assert.Equal($"{expectedPrefix}-2026-12-20.png", guiMain);
        Assert.Equal($"{expectedPrefix}-SMA_5-2026-12-20.png", guiInd);

        // Collision avoidance: "7203-T * 7267-T" vs literal "7203-T___7267-T" stay distinct!
        string sanitizedLookalike = ChartExportPathValidator.BuildChartPngFileName("7203-T___7267-T", "D1", d);
        Assert.NotEqual(mcpSpaced, sanitizedLookalike);
        Assert.DoesNotContain("__h", sanitizedLookalike, StringComparison.Ordinal);

        // Non-multiplication operators preserve byte-for-byte legacy filenames
        Assert.Equal("7203-T_-_7267-T_D1_20261220.png", ChartExportPathValidator.BuildChartPngFileName("7203-T - 7267-T", "D1", d));
        Assert.Equal("7203-T_+_7267-T_D1_20261220.png", ChartExportPathValidator.BuildChartPngFileName("7203-T + 7267-T", "D1", d));
    }

    [Fact]
    public async Task Multiply_StaggeredLegEndDates_SmallPositiveCountAndNullEndDatePreserveAlignmentAndLegDates()
    {
        var leftBars = Enumerable.Range(0, 10)
            .Select(i => (new DateTime(2024, 1, 1 + i), 100m + i))
            .ToArray();
        var rightBars = Enumerable.Range(0, 5)
            .Select(i => (new DateTime(2024, 1, 1 + i), 2m + i))
            .ToArray();

        File.Delete(Path.Combine(_fixture.DailyDirectory, "LEG_A.parquet"));
        File.Delete(Path.Combine(_fixture.DailyDirectory, "LEG_B.parquet"));
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, "LEG_A", leftBars);
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, "LEG_B", rightBars);

        using var db = new DuckDBConnectionManager();
        var settings = Options.Create(_fixture.Settings);
        var parquet = new ParquetDataService(db, settings);
        var dataService = new SyntheticSymbolDataService(parquet, ComparisonDataAligner.CreateStrict(parquet));

        IReadOnlyList<CandleData> singleBar = await dataService.LoadCandlesAsync("LEG_A * LEG_B", TimeFrame.D1, count: 1);
        Assert.Single(singleBar);
        Assert.Equal(new DateTime(2024, 1, 5), singleBar[0].Timestamp.Date);
        Assert.Equal(104m * 6m, singleBar[0].Close);

        IReadOnlyList<CandleData> threeBars = await dataService.LoadCandlesAsync("LEG_A * LEG_B", TimeFrame.D1, count: 3);
        Assert.Equal(3, threeBars.Count);
        Assert.Equal(new DateTime(2024, 1, 3), threeBars[0].Timestamp.Date);
        Assert.Equal(new DateTime(2024, 1, 5), threeBars[2].Timestamp.Date);

        SyntheticCandleComputationResult diag = await dataService.LoadCandlesWithDiagnosticsAsync("LEG_A * LEG_B", TimeFrame.D1, count: 3, endDate: null);
        Assert.Equal(SyntheticCandleStatus.Succeeded, diag.Status);
        Assert.Equal(new DateOnly(2024, 1, 10), diag.LeftLatestDate);
        Assert.Equal(new DateOnly(2024, 1, 5), diag.RightLatestDate);
    }

    private sealed class DictionaryDataService : IDataService
    {
        private readonly Dictionary<(string, TimeFrame), IReadOnlyList<CandleData>> _map;

        public DictionaryDataService(Dictionary<(string, TimeFrame), IReadOnlyList<CandleData>> map) => _map = map;

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => Task.FromResult(_map.TryGetValue((symbol, timeFrame), out var list) ? list : Array.Empty<CandleData>());
    }
}

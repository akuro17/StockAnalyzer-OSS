using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Screener;

public sealed class ScreenerFiledEvaluationTests : IDisposable
{
    private readonly string _root = TestDataIsolationBootstrap.NewTempDirectory("ScreenerFiledEvalTests");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private static void WriteFacts(string fundamentalsDir, string symbol, params (string Item, decimal Value, DateOnly PeriodEnd, DateOnly FiledDate)[] rows)
    {
        Directory.CreateDirectory(fundamentalsDir);
        string path = Path.Combine(fundamentalsDir, $"{symbol}.facts.parquet");
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(path);
        var values = rows.Select(r =>
            FormattableString.Invariant(
                $"(CAST(1 AS INTEGER), CAST(1 AS INTEGER), '{symbol}', '{r.Item}', DATE '{r.PeriodEnd.AddDays(-364):yyyy-MM-dd}', DATE '{r.PeriodEnd:yyyy-MM-dd}', DATE '{r.PeriodEnd:yyyy-MM-dd}', CAST({r.Value} AS DECIMAL(28, 4)), 'USD', 'Consolidated', 'USGAAP', 'EDGAR', 'DOC-{r.PeriodEnd:yyyyMMdd}', '10-K', 'us-gaap:{r.Item}', DATE '{r.FiledDate:yyyy-MM-dd}', TIMESTAMP '2026-07-01 00:00:00')"));

        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            COPY (
                SELECT * FROM (VALUES
                    {string.Join(",\n                    ", values)}
                ) AS t(schema_version, mapping_version, symbol, item, period_start, period_end, split_basis_date, value, unit, consolidation, standard, source, doc_id, form, element, filed_date, ingested_at)
            ) TO '{escaped}' (FORMAT PARQUET)
            """;
        cmd.ExecuteNonQuery();
    }

    private static ScreenerIndicatorEntry FiledEntry(string name, int fiscalOffset, decimal threshold, LogicalOperator op = LogicalOperator.And)
        => new()
        {
            LeftHand = new ScreenerIndicatorSideConfig
            {
                CategoryType = ScreenerItemCategoryType.Column,
                OutputName = name,
                FiscalOffset = fiscalOffset
            },
            Operator = ComparisonOperator.GreaterThan,
            LogicalOperator = op,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = threshold,
            IsEnabled = true
        };

    private static ScreenerIndicatorEntry RsEntry(decimal threshold)
        => new()
        {
            LeftHand = new ScreenerIndicatorSideConfig
            {
                CategoryType = ScreenerItemCategoryType.Column,
                OutputName = "RS Rating"
            },
            Operator = ComparisonOperator.GreaterThanOrEqual,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = threshold,
            IsEnabled = true
        };

    [Fact]
    public async Task ScreenerService_EvaluatesFiledColumnsBothWithAndWithoutAsOfDate_AndPreservesRsRating()
    {
        string dailyDir = Path.Combine(_root, "Daily");
        string metaDir = Path.Combine(_root, "Metadata");
        string fundDir = Path.Combine(_root, "Fundamentals");
        Directory.CreateDirectory(dailyDir);
        Directory.CreateDirectory(metaDir);

        // 260 days of zigzag prices so RS Rating is computable (needs >= 253 closes)
        var closesHigh = Enumerable.Range(0, 260).Select(i => 100m + i * 0.5m).ToList();
        var closesLow = Enumerable.Range(0, 260).Select(i => 200m - i * 0.2m).ToList();
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(dailyDir, "AAA", closesHigh);
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(dailyDir, "BBB", closesLow);

        // AAA FY2025 filed 2025-03-01 (Rev 200), FY2026 filed 2026-03-01 (Rev 500)
        WriteFacts(fundDir, "AAA",
            ("TotalAssets", 1000m, new DateOnly(2024, 12, 31), new DateOnly(2025, 3, 1)),
            ("Revenue", 200m, new DateOnly(2024, 12, 31), new DateOnly(2025, 3, 1)),
            ("TotalAssets", 1200m, new DateOnly(2025, 12, 31), new DateOnly(2026, 3, 1)),
            ("Revenue", 500m, new DateOnly(2025, 12, 31), new DateOnly(2026, 3, 1)));
        WriteFacts(fundDir, "BBB",
            ("TotalAssets", 1000m, new DateOnly(2025, 12, 31), new DateOnly(2026, 3, 1)),
            ("Revenue", 100m, new DateOnly(2025, 12, 31), new DateOnly(2026, 3, 1)));

        var settings = new MarketDataSettings
        {
            DailyDataPath = dailyDir,
            MetadataPath = metaDir,
            FundamentalsDataPath = fundDir
        };
        using var db = new DuckDBConnectionManager();
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var dataService = new ParquetDataService(db, Options.Create(settings), readPool: pool);
        var rsProvider = new DuckDbHeatmapReturnProvider(db, Options.Create(settings));
        var fundamentalsSource = new ParquetFundamentalsSource(Options.Create(settings), pool);
        var splitSource = new ParquetSplitDividendSource(Options.Create(settings), pool);
        var fixedClock = new FixedTimeProvider(new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero));

        var service = new ScreenerService(
            dataService,
            new PythonIpcTestSettingsBase(),
            Array.Empty<IMarketDataProvider>(),
            rsRatingClosesProvider: rsProvider,
            fundamentalsSource: fundamentalsSource,
            splitDividendSource: splitSource,
            timeProvider: fixedClock);

        // 1. Without asOfDate: combines Filed Revenue > 300 AND RS Rating >= 50 -> AAA matches (RS Rating not turned null!)
        var treeWithRs = new ScreenerConditionTreeCondition(new ScreenerConditionGroup(
            LogicalOperator.And,
            [new ScreenerConditionLeaf(FiledEntry("Filed Revenue", 0, 300m)), new ScreenerConditionLeaf(RsEntry(50m))]));
        List<string> matchedRs = await service.ScreenAsync(["AAA", "BBB"], treeWithRs, TimeFrame.D1, new Progress<int>(), CancellationToken.None);
        Assert.Equal(["AAA"], matchedRs);

        // 2. With asOfDate = 2025-06-01 (before FY2025-12-31 filing): AAA Rev is 200 (not 500!), BBB has NoFilingAsOf
        var asOfSelection = new ScreenerBarSelection(new DateOnly(2024, 9, 1), CompleteBarsOnly: true);
        var treeHistorical = new ScreenerConditionTreeCondition(new ScreenerConditionGroup(
            LogicalOperator.And,
            [new ScreenerConditionLeaf(FiledEntry("Filed Revenue", 0, 300m))]));
        // 2024-09-01 is before 2025-03-01 filing -> AAA has NoFilingAsOf
        ScreenerBarsResult beforeFiling = await service.ScreenOnBarsAsync(["AAA", "BBB"], treeHistorical, TimeFrame.D1, asOfSelection, new Progress<int>(), CancellationToken.None);
        Assert.Empty(beforeFiling.Matched);

        // 3. ScreenerTemplateEvaluator preserves RS Rating + computes filed columns once (including FiscalOffset)
        var template = new ScreenerIndicatorTemplate { Name = "T1" };
        template.SetEntries([
            FiledEntry("Filed Revenue", 0, 400m, LogicalOperator.And),
            FiledEntry("Filed Revenue", 1, 150m, LogicalOperator.And),
            RsEntry(50m)
        ]);
        var evaluator = new ScreenerTemplateEvaluator(service, rsProvider);
        HashSet<string> templateHits = await evaluator.EvaluateAsync(["AAA", "BBB"], template, TimeFrame.D1, new Progress<int>(), CancellationToken.None);
        Assert.Equal(["AAA"], templateHits.ToArray());
    }

    [Fact]
    public void ScreenerValueExtractor_RefusesNonZeroBarOffsetOnFiledColumn_AndReturnsNullWithoutProvider()
    {
        var sideWithBarOffset = new ScreenerIndicatorSideConfig
        {
            CategoryType = ScreenerItemCategoryType.Column,
            OutputName = "Filed Revenue",
            Offset = 1
        };
        var validSide = new ScreenerIndicatorSideConfig
        {
            CategoryType = ScreenerItemCategoryType.Column,
            OutputName = "Filed Revenue",
            Offset = 0
        };
        var candles = new[] { new CandleData(new DateTime(2026, 4, 1), 10m, 11m, 9m, 10m, 100) };
        var ctx = ScreenerEvaluationContext.WithFiled(null, new Dictionary<FiledLookupKey, IReadOnlyDictionary<string, FiledValue>>(FiledLookupKeyComparer.Instance)
        {
            [new FiledLookupKey("FiledRevenue", 0)] = new Dictionary<string, FiledValue>(StringComparer.OrdinalIgnoreCase)
            {
                ["AAA"] = FiledValue.Of(500m)
            }
        });

        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(sideWithBarOffset, candles, default, null, "AAA", ctx));
        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(validSide, candles, default, null, "AAA", evaluationContext: null));
        Assert.Equal(500m, ScreenerValueExtractor.Default.ExtractValueNullable(validSide, candles, default, null, "AAA", ctx));
    }

    [Fact]
    public async Task FiledRelative_RanksFiscalPopulationsSeparatelyWithoutReinterpretingPITFacts()
    {
        string daily = Path.Combine(_root, "Daily");
        string fundamentals = Path.Combine(_root, "Fundamentals");
        Directory.CreateDirectory(daily);
        string[] universe = ["AAA", "BBB", "CCC", "DDD", "EEE"];
        foreach (string symbol in universe)
            ParquetFixtureBuilder.SeedDailyOhlcv(daily, symbol, 900);

        DateOnly today = new(2026, 4, 1), last = new(2025, 12, 31), prior = new(2024, 12, 31);
        Seed("AAA", 10m, 30m, -10m, today, futureCorrection: true);
        Seed("BBB", 20m, 10m, 0m, today.AddDays(-1));
        Seed("CCC", 20m, 20m, 15m, today.AddDays(-1));
        // DDD has no store. EEE has facts but these metrics are not applicable to its sector.
        Seed("EEE", 999m, 999m, 999m, today.AddDays(-1));

        var options = Options.Create(new MarketDataSettings { DailyDataPath = daily, FundamentalsDataPath = fundamentals });
        using var db = new DuckDBConnectionManager();
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var facts = new ParquetFundamentalsSource(options, pool);
        var clock = new FixedTimeProvider(new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        const string relative = "Filed Current Ratio Percentile";
        var service = new ScreenerService(new ParquetDataService(db, options, readPool: pool),
            new PythonIpcTestSettingsBase(), Array.Empty<IMarketDataProvider>(), fundamentalsSource: facts, timeProvider: clock);
        var first = FiledEntry(relative, 0, 1m); first.Operator = ComparisonOperator.LessThan;
        var second = FiledEntry(relative, 1, 99m);
        var tree = new ScreenerConditionTreeCondition(new ScreenerConditionGroup(
            LogicalOperator.And, [new ScreenerConditionLeaf(first), new ScreenerConditionLeaf(second)]));
        var reverse = new ScreenerConditionTreeCondition(new ScreenerConditionGroup(
            LogicalOperator.And, [new ScreenerConditionLeaf(second), new ScreenerConditionLeaf(first)]));
        var matched = await service.ScreenAsync(["AAA", "BBB", "CCC", "DDD"], tree, TimeFrame.D1, new Progress<int>(), CancellationToken.None);
        Assert.Equal(new[] { "AAA" }, matched);
        Assert.Equal(matched, await service.ScreenAsync(["AAA", "BBB", "CCC", "DDD"], reverse, TimeFrame.D1, new Progress<int>(), CancellationToken.None));
        var historical = await service.ScreenOnBarsAsync(["AAA","BBB","CCC"], tree, TimeFrame.D1,
            new ScreenerBarSelection(today.AddDays(-1), CompleteBarsOnly: true), new Progress<int>(), CancellationToken.None);
        Assert.Empty(historical.Matched);

        static Task<TickerMetadata> Metadata(string s) => Task.FromResult(TickerMetadata.Unknown with
        {
            Sector = s == "EEE" ? "Financial Services" : "Tech"
        });
        FiledLookupKey fy0 = new("FiledCurrentRatio", 0), fy1 = new("FiledCurrentRatio", 1);
        FiledLookupKey gp = new("FiledGrossProfitability", 0), missing = new("FiledCurrentRatio", 19);
        FiledLookupKey[] keys = [fy0, fy1, gp, missing];
        var raw = await ScreenerFiledInspector.ComputeContextAsync(universe, keys, facts, null, Metadata,
            asOfDate: null, inner: null, timeProvider: clock);
        var scored = (await ScreenerCrossSectionalInspector.ComputeFiledContextAsync(
            universe, keys, async symbol => await Metadata(symbol), raw))!;
        decimal?[][] expectedValues = [[10m,20m,20m,null,null], [30m,10m,20m,null,null], [-10m,0m,15m,null,null], [null,null,null,null,null]];
        decimal?[][] expectedPercentiles = [[0m,75m,75m,null,null], [100m,0m,50m,null,null], [0m,50m,100m,null,null], [null,null,null,null,null]];
        for (int k = 0; k < keys.Length; k++)
        {
            FiledLookupKey key = keys[k];
            var expected = CrossSectionalMetricCalculator.Calculate(universe.Select((symbol, i) =>
                new CrossSectionalObservation(symbol, "Tech", expectedValues[k][i])).ToArray());
            Assert.True(scored.HasCrossSectionalMetric(key));
            Assert.False(scored.HasCrossSectionalMetric(key.Member));
            for (int i = 0; i < universe.Length; i++)
            {
                string symbol = universe[i];
                Assert.Equal(expectedValues[k][i], raw.GetFiled(symbol, key.Member, key.FiscalOffset)?.Value);
                Assert.Equal(raw.GetFiled(symbol, key.Member, key.FiscalOffset), scored.GetFiled(symbol, key.Member, key.FiscalOffset));
                Assert.Equal(expectedPercentiles[k][i], scored.GetCrossSectionalScore(symbol, key)?.Percentile);
                Assert.Equal(expected.TryGetValue(symbol, out var score) ? (CrossSectionalScore?)score : null, scored.GetCrossSectionalScore(symbol, key));
            }
        }
        Assert.Equal(new[] { 1, 4, 4 }, universe.Take(3).Select(s => scored.GetCrossSectionalScore(s, fy0)!.Value.Quartile));
        Assert.Null(scored.GetCrossSectionalScore("AAA", fy0)!.Value.SectorRobustZ);
        Assert.Equal(1m / OrderStatisticsMath.MadToSigmaDecimal, scored.GetCrossSectionalScore("AAA", fy1)!.Value.SectorRobustZ);
        Assert.Equal(FiledReason.NoStore, raw.GetFiled("DDD", fy0.Member, 0)?.Reason);
        Assert.Equal(FiledReason.NotApplicableSector, raw.GetFiled("EEE", fy0.Member, 0)?.Reason);

        var before = await ScreenerFiledInspector.ComputeContextAsync(universe, [fy0], facts, null, Metadata,
            today.AddDays(-1), null);
        var after = await ScreenerFiledInspector.ComputeContextAsync(universe, [fy0], facts, null, Metadata,
            today.AddDays(1), null);
        Assert.Equal(30m, before.GetFiled("AAA", fy0.Member, 0)?.Value); // last FY filing not yet available
        Assert.Equal(99m, after.GetFiled("AAA", fy0.Member, 0)?.Value);  // correction visible only after its own filing date

        void Seed(string symbol, decimal latest, decimal priorValue, decimal gross, DateOnly filed, bool futureCorrection = false)
        {
            var rows = new List<(string, decimal, DateOnly, DateOnly)>
            {
                ("TotalAssets",100m,last,filed), ("GrossProfit",gross,last,filed),
                ("CurrentAssets",latest * 10m,last,filed), ("CurrentLiabilities",10m,last,filed),
                ("TotalAssets",100m,prior,prior.AddDays(60)), ("CurrentAssets",priorValue * 10m,prior,prior.AddDays(60)),
                ("CurrentLiabilities",10m,prior,prior.AddDays(60)),
            };
            if (futureCorrection) rows.Add(("CurrentAssets", 990m, last, today.AddDays(1)));
            WriteFacts(fundamentals, symbol, rows.ToArray());
        }
    }

    [Fact]
    public async Task FiledRelative_NEqualsOneAndMissingSectorDoNotMixWithExistingContext()
    {
        FiledLookupKey key = new("FiledCurrentRatio", 0);
        var raw = ScreenerEvaluationContext.WithFiled(null,
            new Dictionary<FiledLookupKey, IReadOnlyDictionary<string, FiledValue>>(FiledLookupKeyComparer.Instance)
            {
                [key] = new Dictionary<string, FiledValue>(StringComparer.OrdinalIgnoreCase)
                {
                    ["AAA"] = FiledValue.Of(0m)
                }
            });
        var scored = (await ScreenerCrossSectionalInspector.ComputeFiledContextAsync(
            ["", " AAA", "AAA", "aaa"], [key], _ => Task.FromResult<TickerMetadata?>(TickerMetadata.Unknown), raw))!;
        Assert.Equal(50m, scored.GetCrossSectionalScore(" AAA ", key)?.Percentile);
        Assert.Equal(3, scored.GetCrossSectionalScore("aaa", key)?.Quartile);
        Assert.Null(scored.GetCrossSectionalScore("AAA", key)?.SectorRobustZ);
        Assert.Null(scored.GetCrossSectionalScore("AAA", key.Member));
        Assert.Null(ScreenerEvaluationContext.ForAsOfDate(new DateOnly(2026, 4, 1), scored).GetCrossSectionalScore("AAA", key));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}

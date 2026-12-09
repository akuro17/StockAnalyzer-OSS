using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Rebalance;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Backtest;

public sealed class RebalanceBacktestTests
{
    private readonly ITestOutputHelper _output;

    public RebalanceBacktestTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task HandComputedTwoSymbolThreeDateScenario_MatchesExactCashSharesEquityAndWarnings()
    {
        // Dates:
        // June: 2024-06-28 (E1, month=6 -> Monthly picks E1)
        // July: 2024-07-01 (X1), 2024-07-31 (E2)
        // August: 2024-08-01 (X2), 2024-08-30 (E3)
        // September: 2024-09-02 (last day, E3 executes on 2024-09-02!)
        // On E1 (2024-06-28): ALPHA Close=100, BETA Close=50 -> rank Descending Close picks ALPHA (score=1).
        //   InitialCapital=10,000, Holdings=1, 0 costs/slippage -> TargetQty(ALPHA) = floor(10000/100) = 100.
        //   Exec X1 (2024-07-01): ALPHA Open=100 -> buy 100 @ 100, cost=10,000 -> cash=0, held ALPHA=100.
        // On E2 (2024-07-31): ALPHA Close=120, BETA Close=150 -> Equity(E2)=100*120=12,000. Picks BETA (score=1)!
        //   TargetQty(BETA) = floor(12000/150) = 80.
        //   Exec X2 (2024-08-01): ALPHA sells 100 @ Open=125 -> cash=12,500; BETA buys min(TargetQty=80, floor(12500/125)=100) = 80 @ Open=125 -> cost=10,000, cash=2,500, held BETA=80.
        // On E3 (2024-08-30): ALPHA Close=110, BETA Close=160 -> Equity(E3)=2,500 + 80*160 = 15,300. Picks BETA again!
        //   TargetQty(BETA) = floor(15300/160) = 95. Shortfall=15.
        //   Exec X3 (2024-09-02): BETA buys 15 @ Open=160 -> cost=2,400, cash=100, held BETA=95. Close(2024-09-02)=170.
        // FinalEquity (2024-09-02) = 100 + 95*170 = 16,250. TotalReturn = 0.625 (+62.5%).
        var dates = new[]
        {
            new DateTime(2024, 6, 28),
            new DateTime(2024, 7, 1),
            new DateTime(2024, 7, 31),
            new DateTime(2024, 8, 1),
            new DateTime(2024, 8, 30),
            new DateTime(2024, 9, 2),
        };

        var alphaBars = new[]
        {
            Bar(dates[0], 100m, 100m),
            Bar(dates[1], 100m, 105m),
            Bar(dates[2], 118m, 120m),
            Bar(dates[3], 125m, 125m),
            Bar(dates[4], 110m, 110m),
            Bar(dates[5], 110m, 110m),
        };
        var betaBars = new[]
        {
            Bar(dates[0], 50m, 50m),
            Bar(dates[1], 55m, 60m),
            Bar(dates[2], 140m, 150m),
            Bar(dates[3], 125m, 130m),
            Bar(dates[4], 155m, 160m),
            Bar(dates[5], 160m, 170m),
        };

        var data = new StubDataService(new Dictionary<string, IReadOnlyList<CandleData>>
        {
            ["ALPHA"] = alphaBars,
            ["BETA"] = betaBars
        });
        var meta = new StubMetadataSource(new Dictionary<string, TickerMetadata?>
        {
            ["ALPHA"] = new TickerMetadata { Currency = "USD" },
            ["BETA"] = new TickerMetadata { Currency = "USD" }
        });
        var engine = CreateService(data, meta);

        var request = new RebalanceBacktestRequest(
            Symbols: new[] { "ALPHA", "BETA" },
            Filter: null,
            RankBy: new[] { new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending) },
            Holdings: 1,
            Frequency: RebalanceFrequency.Monthly,
            Month: 7,
            StartDate: new DateOnly(2024, 6, 1),
            EndDate: new DateOnly(2024, 9, 30),
            Account: new RebalanceAccountSettings(InitialCapital: 10_000m),
            EquityCurveGranularity: RebalanceEquityCurveGranularity.Monthly);

        RebalanceBacktestResult result = await engine.RunAsync(request);

        Assert.Equal(3, result.EvaluationDatesCount);
        Assert.Equal(3, result.Rebalances.Count);
        Assert.Equal(16_250m, result.FinalEquity);
        Assert.Equal(MetricStatus.Valid, result.TotalReturn.Status);
        Assert.Equal(0.625m, result.TotalReturn.Value);
        Assert.Equal(MetricStatus.Valid, result.Cagr.Status);
        Assert.Equal(MetricStatus.Valid, result.MaxDrawdown.Status);
        Assert.Equal(MetricStatus.Valid, result.AnnualizedSharpe.Status);

        Assert.Equal("ALPHA", result.Rebalances[0].Selected[0].Symbol);
        Assert.Equal(100m, result.Rebalances[0].Selected[0].TargetQuantity);
        Assert.Equal("BETA", result.Rebalances[1].Selected[0].Symbol);
        Assert.Equal(80m, result.Rebalances[1].Selected[0].TargetQuantity);
        Assert.Equal("BETA", result.Rebalances[2].Selected[0].Symbol);
        Assert.Equal(95m, result.Rebalances[2].Selected[0].TargetQuantity);

        Assert.Equal(new[] { RebalanceBacktestWarnings.SurvivorshipBias, RebalanceBacktestWarnings.DividendsExcluded }, result.Warnings);
        Assert.Single(result.YearlyReturns);
        Assert.Equal(0.625m, result.YearlyReturns[0].ReturnRatio);
        Assert.NotEmpty(result.EquityCurve);

        // Bars loaded strictly once per symbol (not once per evaluation date).
        Assert.Equal(1, data.LoadCount("ALPHA"));
        Assert.Equal(1, data.LoadCount("BETA"));
    }

    [Fact]
    public async Task CompetitionRanks_Ties_AndMissingKeyDrops_BreakDeterministically()
    {
        // A & B tie on Close=100 (both rank 1), C=80 (rank 3), D has Volume=null/missing key test via ScreenerFiledColumns (NoStore for D).
        var d0 = new DateTime(2024, 7, 31);
        var d1 = new DateTime(2024, 8, 1);
        var data = new StubDataService(new Dictionary<string, IReadOnlyList<CandleData>>
        {
            ["BBB"] = new[] { Bar(d0, 100m, 100m), Bar(d1, 100m, 100m) },
            ["AAA"] = new[] { Bar(d0, 100m, 100m), Bar(d1, 100m, 100m) },
            ["CCC"] = new[] { Bar(d0, 80m, 80m), Bar(d1, 80m, 80m) },
            ["DDD"] = new[] { Bar(d0, 200m, 200m), Bar(d1, 200m, 200m) }
        });

        var facts = new StubFundamentalsSource(new Dictionary<string, IReadOnlyList<FiledFact>>
        {
            ["AAA"] = new[] { Fact("AAA", "TotalAssets", 1000m, new DateOnly(2024, 3, 31), new DateOnly(2024, 6, 15)), Fact("AAA", "Revenue", 500m, new DateOnly(2024, 3, 31), new DateOnly(2024, 6, 15)) },
            ["BBB"] = new[] { Fact("BBB", "TotalAssets", 1000m, new DateOnly(2024, 3, 31), new DateOnly(2024, 6, 15)), Fact("BBB", "Revenue", 500m, new DateOnly(2024, 3, 31), new DateOnly(2024, 6, 15)) },
            ["CCC"] = new[] { Fact("CCC", "TotalAssets", 1000m, new DateOnly(2024, 3, 31), new DateOnly(2024, 6, 15)), Fact("CCC", "Revenue", 300m, new DateOnly(2024, 3, 31), new DateOnly(2024, 6, 15)) }
            // DDD missing -> dropped on FiledRevenue rank key!
        });

        var engine = CreateService(data, fundamentals: facts);
        var request = new RebalanceBacktestRequest(
            Symbols: new[] { "BBB", "AAA", "CCC", "DDD" },
            Filter: null,
            RankBy: new[]
            {
                new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending),
                new RebalanceRankKey(ColumnSide("FiledRevenue"), RebalanceSortDirection.Descending)
            },
            Holdings: 2,
            Frequency: RebalanceFrequency.Annual,
            Month: 7,
            StartDate: new DateOnly(2024, 7, 1),
            EndDate: new DateOnly(2024, 8, 5),
            Account: new RebalanceAccountSettings(10_000m));

        RebalanceBacktestResult result = await engine.RunAsync(request);

        RebalanceEventSummary ev = Assert.Single(result.Rebalances);
        Assert.Equal(1, ev.DroppedCounts.MissingRankValueCount);
        Assert.Equal(2, ev.Selected.Count);
        // On Close: DDD=200(rank1), AAA=100(rank2), BBB=100(rank2), CCC=80(rank4). On FiledRevenue: AAA=500(1), BBB=500(1), CCC=300(3).
        // Sums: AAA=3, BBB=3 -> ordinal tie-break picks AAA first, BBB second!
        Assert.Equal(new[] { "AAA", "BBB" }, ev.Selected.Select(s => s.Symbol).ToArray());
    }

    [Fact]
    public async Task U20_DelistedVsTemporarySuspension_DistinguishesDisappearanceFromResumption_AndRespectsEndDate()
    {
        // Monthly over Jun..Nov 2024.
        // HOLD symbol "DELIST" bought on E1 (2024-06-28) -> X1 (2024-07-01 @ 100). Last bar 2024-07-10 @ 110 (L < E2 - 10d on 2024-07-31!).
        // HOLD symbol "SUSP" bought on E1 (2024-06-28) -> X1 (2024-07-01 @ 100). Halted 2024-07-10..2024-09-10, RESUMES 2024-09-11..2024-11-30 (L >= E2 - 10d -> deferred!).
        // Also test CASH stays trading through 2024-11-30 with higher price after Jun so E2 drops DELIST/SUSP in favor of CASH.
        var allDates = new[]
        {
            new DateTime(2024, 6, 28), // E1
            new DateTime(2024, 7, 1),  // X1
            new DateTime(2024, 7, 10), // Last bar of DELIST; SUSP stops here until Sep 11
            new DateTime(2024, 7, 31), // E2 (cutoff E2-10d = 2024-07-21 > 2024-07-10)
            new DateTime(2024, 8, 1),  // X2
            new DateTime(2024, 8, 30), // E3
            new DateTime(2024, 9, 2),  // X3
            new DateTime(2024, 9, 11), // SUSP resumes!
            new DateTime(2024, 9, 30), // E4
            new DateTime(2024, 10, 1), // X4 (SUSP sells here!)
            new DateTime(2024, 11, 1)  // Final date in T
        };

        var delistBars = new[]
        {
            Bar(allDates[0], 200m, 200m),
            Bar(allDates[1], 100m, 100m),
            Bar(allDates[2], 110m, 110m),
            // Future bar in December AFTER endDate=2024-11-30 MUST NOT change U-20 result when endDate=2024-11-30!
            Bar(new DateTime(2024, 12, 15), 500m, 500m)
        };
        var suspBars = new[]
        {
            Bar(allDates[0], 200m, 200m),
            Bar(allDates[1], 100m, 100m),
            Bar(allDates[2], 105m, 105m),
            Bar(allDates[7], 120m, 120m),
            Bar(allDates[8], 120m, 120m),
            Bar(allDates[9], 130m, 130m), // Sells at Open=130 on 2024-10-01!
            Bar(allDates[10], 130m, 130m)
        };
        var cashWinnerBars = allDates.Select((d, idx) => Bar(d, idx == 0 ? 50m : 300m, idx == 0 ? 50m : 300m)).ToArray();

        // Scenario A: DELIST + CASHWINNER (DELIST closes at 2024-07-10 close=110 with DELISTED_OR_STALE warning).
        var dataDelist = new StubDataService(new Dictionary<string, IReadOnlyList<CandleData>>
        {
            ["DELIST"] = delistBars,
            ["WIN"] = cashWinnerBars
        });
        var engineDelist = CreateService(dataDelist);
        RebalanceBacktestResult resDelist = await engineDelist.RunAsync(new RebalanceBacktestRequest(
            Symbols: new[] { "DELIST", "WIN" },
            Filter: null,
            RankBy: new[] { new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending) },
            Holdings: 1,
            Frequency: RebalanceFrequency.Monthly,
            Month: 7,
            StartDate: new DateOnly(2024, 6, 1),
            EndDate: new DateOnly(2024, 11, 30),
            Account: new RebalanceAccountSettings(InitialCapital: 10_000m, SlippageRatio: 0.01m)));

        Assert.Contains(RebalanceBacktestWarnings.DelistedOrStale, resDelist.Warnings);
        Assert.Equal(1, resDelist.Rebalances[1].DroppedCounts.DelistedLiquidatedCount); // At E2=2024-07-31
        Assert.Equal(new[] { "DELIST" }, resDelist.Rebalances[1].DelistedSymbols);

        // Scenario B: SUSP + CASHWINNER (SUSP defers at E2 and E3, sells normally at X4=2024-10-01 -> NO DELISTED_OR_STALE warning!).
        var dataSusp = new StubDataService(new Dictionary<string, IReadOnlyList<CandleData>>
        {
            ["SUSP"] = suspBars,
            ["WIN"] = cashWinnerBars
        });
        var engineSusp = CreateService(dataSusp);
        RebalanceBacktestResult resSusp = await engineSusp.RunAsync(new RebalanceBacktestRequest(
            Symbols: new[] { "SUSP", "WIN" },
            Filter: null,
            RankBy: new[] { new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending) },
            Holdings: 1,
            Frequency: RebalanceFrequency.Monthly,
            Month: 7,
            StartDate: new DateOnly(2024, 6, 1),
            EndDate: new DateOnly(2024, 11, 30),
            Account: new RebalanceAccountSettings(InitialCapital: 10_000m)));

        Assert.DoesNotContain(RebalanceBacktestWarnings.DelistedOrStale, resSusp.Warnings);
        Assert.Equal(0, resSusp.Rebalances[1].DroppedCounts.DelistedLiquidatedCount);
        Assert.Equal(1, resSusp.Rebalances[1].DroppedCounts.NoExecutionBarSellDeferredCount); // E2 deferred
        Assert.Equal(1, resSusp.Rebalances[2].DroppedCounts.NoExecutionBarSellDeferredCount); // E3 deferred
        Assert.Equal(0, resSusp.Rebalances[3].DroppedCounts.NoExecutionBarSellDeferredCount); // E4 sold on X4=2024-10-01
    }

    [Fact]
    public async Task ValidationRefusesCurrencyMix_SnapshotColumns_AndEmptyCalendar()
    {
        var bars = new Dictionary<string, IReadOnlyList<CandleData>>
        {
            ["AAPL"] = new[] { Bar(new DateTime(2024, 7, 31), 100m, 100m), Bar(new DateTime(2024, 8, 1), 100m, 100m) },
            ["7203-T"] = new[] { Bar(new DateTime(2024, 7, 31), 2000m, 2000m), Bar(new DateTime(2024, 8, 1), 2000m, 2000m) }
        };
        var mixedMeta = new StubMetadataSource(new Dictionary<string, TickerMetadata?>
        {
            ["AAPL"] = new TickerMetadata { Currency = "USD" },
            ["7203-T"] = new TickerMetadata { Currency = "JPY" }
        });

        var engine = CreateService(new StubDataService(bars), mixedMeta);

        RebalanceCurrencyMismatchException ex = await Assert.ThrowsAsync<RebalanceCurrencyMismatchException>(() =>
            engine.RunAsync(new RebalanceBacktestRequest(
                Symbols: new[] { "AAPL", "7203-T" },
                Filter: null,
                RankBy: new[] { new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending) },
                Holdings: 1,
                Frequency: RebalanceFrequency.Annual,
                Month: 7,
                StartDate: new DateOnly(2024, 7, 1),
                EndDate: new DateOnly(2024, 8, 5),
                Account: new RebalanceAccountSettings(10_000m))));
        Assert.Equal(new[] { "JPY", "USD" }, ex.Currencies);

        // Mixing a known currency (USD) with missing metadata currency must also be rejected.
        var partialMeta = new StubMetadataSource(new Dictionary<string, TickerMetadata?>
        {
            ["AAPL"] = new TickerMetadata { Currency = "USD" },
            ["7203-T"] = null
        });
        var partialEngine = CreateService(new StubDataService(bars), partialMeta);
        RebalanceCurrencyMismatchException partialEx = await Assert.ThrowsAsync<RebalanceCurrencyMismatchException>(() =>
            partialEngine.RunAsync(new RebalanceBacktestRequest(
                Symbols: new[] { "AAPL", "7203-T" },
                Filter: null,
                RankBy: new[] { new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending) },
                Holdings: 1,
                Frequency: RebalanceFrequency.Annual,
                Month: 7,
                StartDate: new DateOnly(2024, 7, 1),
                EndDate: new DateOnly(2024, 8, 5),
                Account: new RebalanceAccountSettings(10_000m))));
        Assert.Contains("USD", partialEx.Currencies);
        Assert.Contains("(missing)", partialEx.Currencies);

        // Snapshot column refused in rankBy and filter.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            engine.RunAsync(new RebalanceBacktestRequest(
                Symbols: new[] { "AAPL" },
                Filter: null,
                RankBy: new[] { new RebalanceRankKey(ColumnSide("Trailing P/E"), RebalanceSortDirection.Ascending) },
                Holdings: 1,
                Frequency: RebalanceFrequency.Annual,
                Month: 7,
                StartDate: new DateOnly(2024, 7, 1),
                EndDate: new DateOnly(2024, 8, 5),
                Account: new RebalanceAccountSettings(10_000m))));

        // Empty calendar throws RebalanceInsufficientDataException.
        var sameMeta = new StubMetadataSource(new Dictionary<string, TickerMetadata?> { ["AAPL"] = new TickerMetadata { Currency = "USD" } });
        var singleEngine = CreateService(new StubDataService(bars), sameMeta);
        await Assert.ThrowsAsync<RebalanceInsufficientDataException>(() =>
            singleEngine.RunAsync(new RebalanceBacktestRequest(
                Symbols: new[] { "AAPL" },
                Filter: null,
                RankBy: new[] { new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Ascending) },
                Holdings: 1,
                Frequency: RebalanceFrequency.Annual,
                Month: 1,
                StartDate: new DateOnly(2024, 7, 1),
                EndDate: new DateOnly(2024, 8, 5),
                Account: new RebalanceAccountSettings(10_000m))));
    }

    [Fact]
    public async Task LargeSyntheticUniverse_500Symbols10YearsMonthly_IsDeterministicAndMeasuresElapsedTime()
    {
        const int symbolCount = 500;
        const int years = 10;
        var start = new DateOnly(2016, 1, 1);
        var end = new DateOnly(2025, 12, 31);

        // Generate 2520 weekday bars (~10 years) shared across 500 symbols with FiledRevenue.
        var tradingDays = new List<DateTime>(2620);
        for (DateOnly d = start; d <= end; d = d.AddDays(1))
        {
            if (d.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            {
                tradingDays.Add(d.ToDateTime(TimeOnly.MinValue));
            }
        }

        var barsBySym = new Dictionary<string, IReadOnlyList<CandleData>>(symbolCount, StringComparer.OrdinalIgnoreCase);
        var factsBySym = new Dictionary<string, IReadOnlyList<FiledFact>>(symbolCount, StringComparer.OrdinalIgnoreCase);
        var metaBySym = new Dictionary<string, TickerMetadata?>(symbolCount, StringComparer.OrdinalIgnoreCase);
        var symbols = new List<string>(symbolCount);

        for (int s = 0; s < symbolCount; s++)
        {
            string sym = $"SYM{s:D4}";
            symbols.Add(sym);

            var symBars = new CandleData[tradingDays.Count];
            decimal basePrice = 50m + (s % 100);
            for (int t = 0; t < tradingDays.Count; t++)
            {
                decimal p = basePrice + ((t + s) % 40) * 0.25m;
                symBars[t] = Bar(tradingDays[t], p, p + 0.1m);
            }

            barsBySym[sym] = symBars;
            metaBySym[sym] = new TickerMetadata { Currency = "USD", Sector = "Technology" };

            var symFacts = new List<FiledFact>(years * 2);
            for (int y = 0; y < years; y++)
            {
                DateOnly periodEnd = new(2015 + y, 12, 31);
                DateOnly filedDate = new(2016 + y, 2, 15);
                symFacts.Add(Fact(sym, "TotalAssets", 1000m + y * 50m + s, periodEnd, filedDate));
                symFacts.Add(Fact(sym, "Revenue", 200m + ((s * 17 + y * 31) % 500), periodEnd, filedDate));
            }

            factsBySym[sym] = symFacts;
        }

        var data = new StubDataService(barsBySym);
        var engine = CreateService(data, new StubMetadataSource(metaBySym), new StubFundamentalsSource(factsBySym));
        var filter = new ScreenerConditionTreeCondition(
            new ScreenerConditionGroup(
                LogicalOperator.And,
                ImmutableArray.Create<IScreenerConditionNode>(
                    new ScreenerConditionLeaf(new ScreenerIndicatorEntry
                    {
                        LeftHand = ColumnSide("FiledRevenue"),
                        Operator = ComparisonOperator.GreaterThan,
                        TargetMode = RightHandTargetMode.NumericValue,
                        RightNumericValue = 250m,
                        IsEnabled = true
                    }))));

        var request = new RebalanceBacktestRequest(
            Symbols: symbols,
            Filter: filter,
            RankBy: new[] { new RebalanceRankKey(ColumnSide("FiledRevenue"), RebalanceSortDirection.Descending) },
            Holdings: 50,
            Frequency: RebalanceFrequency.Monthly,
            Month: 7,
            StartDate: start,
            EndDate: end,
            Account: new RebalanceAccountSettings(InitialCapital: 1_000_000m, CommissionFlat: 5m, SlippageRatio: 0.001m),
            EquityCurveGranularity: RebalanceEquityCurveGranularity.Monthly);

        var sw = Stopwatch.StartNew();
        RebalanceBacktestResult first = await engine.RunAsync(request);
        sw.Stop();
        long elapsedMs = sw.ElapsedMilliseconds;

        _output.WriteLine($"Large synthetic benchmark (500 symbols x 10y Monthly, 119 eval dates, FiledRevenue filter+rank): {elapsedMs} ms (FinalEquity={first.FinalEquity:F2}, Rebalances={first.TotalRebalanceRows})");

        Assert.Equal(119, first.EvaluationDatesCount); // Dec 2025 excluded because no later date in T
        Assert.Equal(500, data.TotalLoadCalls); // Loaded strictly once per symbol
        Assert.True(elapsedMs < 60_000, $"Expected large synthetic run well within HeavyToolTimeoutSeconds (took {elapsedMs} ms).");

        // Determinism check against a second run.
        RebalanceBacktestResult second = await engine.RunAsync(request);
        Assert.Equal(first.FinalEquity, second.FinalEquity);
        Assert.Equal(first.TotalReturn.Value, second.TotalReturn.Value);
        Assert.Equal(first.Rebalances.Count, second.Rebalances.Count);
    }

    [Fact]
    public async Task SellExecution_NonPositiveFillPrice_DefersSellWithoutChargingCommissionOrMutatingHoldings()
    {
        var dates = new[]
        {
            new DateTime(2024, 6, 28), // E1
            new DateTime(2024, 7, 1),  // X1: buy ALPHA @ 100
            new DateTime(2024, 7, 31), // E2: BETA wins; ALPHA scheduled to sell
            new DateTime(2024, 8, 1),  // X2: ALPHA Open = 0m -> sell deferred (not executed at 0!)
            new DateTime(2024, 8, 30), // E3: BETA wins again; ALPHA still held & scheduled to sell
            new DateTime(2024, 9, 2),  // X3: ALPHA Open = 110m -> sell executes cleanly
        };

        var alphaBars = new[]
        {
            Bar(dates[0], 100m, 100m),
            Bar(dates[1], 100m, 100m),
            Bar(dates[2], 90m, 90m),
            Bar(dates[3], 0m, 90m),
            Bar(dates[4], 105m, 105m),
            Bar(dates[5], 110m, 110m),
        };
        var betaBars = new[]
        {
            Bar(dates[0], 50m, 50m),
            Bar(dates[1], 50m, 50m),
            Bar(dates[2], 120m, 120m),
            Bar(dates[3], 120m, 120m),
            Bar(dates[4], 130m, 130m),
            Bar(dates[5], 130m, 130m),
        };

        var data = new StubDataService(new Dictionary<string, IReadOnlyList<CandleData>>
        {
            ["ALPHA"] = alphaBars,
            ["BETA"] = betaBars
        });
        var meta = new StubMetadataSource(new Dictionary<string, TickerMetadata?>
        {
            ["ALPHA"] = new TickerMetadata { Currency = "USD" },
            ["BETA"] = new TickerMetadata { Currency = "USD" }
        });
        var engine = CreateService(data, meta);

        var request = new RebalanceBacktestRequest(
            Symbols: new[] { "ALPHA", "BETA" },
            Filter: null,
            RankBy: new[] { new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending) },
            Holdings: 1,
            Frequency: RebalanceFrequency.Monthly,
            Month: 7,
            StartDate: new DateOnly(2024, 6, 1),
            EndDate: new DateOnly(2024, 9, 30),
            Account: new RebalanceAccountSettings(InitialCapital: 10_000m, CommissionFlat: 10m),
            EquityCurveGranularity: RebalanceEquityCurveGranularity.Monthly);

        RebalanceBacktestResult result = await engine.RunAsync(request);

        // E1 -> X1: buy floor((10000 - 10) / 100) = 99 ALPHA @ 100 + 10 = 9910, cash = 90.
        // E2 -> X2: ALPHA sell deferred because Open == 0 => NoExecutionBarSellDeferredCount == 1;
        //           cash remains 90 (no commission charged on deferred sell, and BETA buy skipped for insufficient cash).
        // E3 -> X3: ALPHA sells 99 @ 110 - 10 = 10880 => cash = 10970; BETA target = floor(10485 / 130) = 80 @ 130 + 10 = 10410 => cash = 560, 80 BETA @ 130 = 10400.
        // FinalEquity = 560 + 80 * 130 = 10960.
        Assert.Equal(3, result.Rebalances.Count);
        Assert.Equal(1, result.Rebalances[1].DroppedCounts.NoExecutionBarSellDeferredCount);
        Assert.Equal(0, result.Rebalances[2].DroppedCounts.NoExecutionBarSellDeferredCount);
        Assert.Equal(10_960m, result.FinalEquity);
    }

    [Fact]
    public async Task Rebalance_ExitThenReEntry_MaintainsAccurateWeeklyEquityAcrossEmptyHoldingPeriods()
    {
        // Jun (E1 = 2024-06-28): ALPHA close 110 (>80), X1 = 2024-07-01 @ open 100 -> qty=floor(10000/110)=90, cash=1000.
        // Jul (E2 = 2024-07-31): ALPHA close 70 (<80 filter), X2 = 2024-08-01 @ open 120 -> sells 90, cash=11800, held={}.
        // Aug (E3 = 2024-08-30): ALPHA close 110 (>80), X3 = 2024-09-02 @ open 100 -> qty=floor(11800/110)=107, cash=1100; Sep close 160 -> FinalEquity=1100+107*160=18220.
        var alpha = new List<CandleData>();
        var d = new DateTime(2024, 6, 1);
        for (int i = 0; i < 122; i++)
        {
            var cur = d.AddDays(i);
            decimal close = cur.Month switch
            {
                6 => 110m,
                7 => 70m,
                8 => 110m,
                _ => 160m,
            };
            decimal open = cur.Month == 7 && cur.Day == 1 ? 100m
                : cur.Month == 8 && cur.Day == 1 ? 120m
                : cur.Month == 9 && cur.Day <= 3 ? 100m
                : close;
            alpha.Add(Bar(cur, open, close));
        }

        var beta = alpha.Select(b => Bar(b.Timestamp, 50m, 50m)).ToList(); // always below filter threshold 80
        var data = new StubDataService(new Dictionary<string, IReadOnlyList<CandleData>> { ["ALPHA"] = alpha, ["BETA"] = beta });
        var meta = new StubMetadataSource(new Dictionary<string, TickerMetadata?> { ["ALPHA"] = new TickerMetadata { Currency = "USD" }, ["BETA"] = new TickerMetadata { Currency = "USD" } });
        var engine = CreateService(data, meta);

        var filter = new ScreenerIndicatorEntry
        {
            IsEnabled = true,
            LeftHand = new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, OutputName = "Close" },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 80m,
        };

        var request = new RebalanceBacktestRequest(
            Symbols: new[] { "ALPHA", "BETA" },
            Filter: filter,
            RankBy: new[] { new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending) },
            Holdings: 1,
            Frequency: RebalanceFrequency.Monthly,
            Month: 6,
            StartDate: new DateOnly(2024, 6, 1),
            EndDate: new DateOnly(2024, 9, 30),
            Account: new RebalanceAccountSettings(InitialCapital: 10_000m),
            EquityCurveGranularity: RebalanceEquityCurveGranularity.Weekly);

        RebalanceBacktestResult result = await engine.RunAsync(request);

        Assert.Equal(18_220m, result.FinalEquity);
        // After Aug 1 sell and before Aug 30 buy, weekly equity stays flat at cash = 11_800m with empty holdings.
        var augPoints = result.EquityCurve.Where(p => p.Timestamp >= new DateTime(2024, 8, 5) && p.Timestamp <= new DateTime(2024, 8, 25)).ToArray();
        Assert.NotEmpty(augPoints);
        Assert.All(augPoints, p => Assert.Equal(11_800m, p.Equity));
    }

    private static RebalanceBacktestService CreateService(
        IDataService data,
        IReadOnlyMarketDataSource? metadata = null,
        IReadOnlyFundamentalsSource? fundamentals = null,
        ISplitDividendSource? splitDividend = null)
    {
        var providers = metadata is not null
            ? new IMarketDataProvider[] { new ReadOnlyMetadataMarketDataProvider(metadata) }
            : Array.Empty<IMarketDataProvider>();
        var screener = new ScreenerService(
            data,
            new PythonIpcTestSettingsBase(),
            providers,
            fundamentalsSource: fundamentals,
            splitDividendSource: splitDividend);
        return new RebalanceBacktestService(data, screener, metadata, fundamentals, splitDividend);
    }

    private static ScreenerIndicatorSideConfig ColumnSide(string name)
        => new()
        {
            CategoryType = ScreenerItemCategoryType.Column,
            OutputName = name
        };

    private static CandleData Bar(DateTime timestamp, decimal open, decimal close)
        => new(timestamp, open, Math.Max(open, close), Math.Min(open, close), close, 1_000L);

    private static FiledFact Fact(string symbol, string item, decimal value, DateOnly periodEnd, DateOnly filedDate)
        => new(
            SchemaVersion: 1,
            MappingVersion: 1,
            Symbol: symbol,
            Item: item,
            PeriodStart: periodEnd.AddDays(-364),
            PeriodEnd: periodEnd,
            SplitBasisDate: periodEnd,
            Value: value,
            Unit: "USD",
            Consolidation: "Consolidated",
            Standard: "USGAAP",
            Source: "EDGAR",
            DocId: $"DOC-{periodEnd:yyyyMMdd}",
            Form: "10-K",
            Element: $"us-gaap:{item}",
            FiledDate: filedDate,
            IngestedAt: new DateTime(2026, 7, 1));

    private sealed class StubDataService : IDataService
    {
        private readonly IReadOnlyDictionary<string, IReadOnlyList<CandleData>> _bars;
        private readonly ConcurrentDictionary<string, int> _loads = new(StringComparer.OrdinalIgnoreCase);

        public StubDataService(IReadOnlyDictionary<string, IReadOnlyList<CandleData>> bars)
        {
            _bars = new Dictionary<string, IReadOnlyList<CandleData>>(bars, StringComparer.OrdinalIgnoreCase);
        }

        public int TotalLoadCalls => _loads.Values.Sum();
        public int LoadCount(string symbol) => _loads.GetValueOrDefault(symbol, 0);

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            if (timeFrame != TimeFrame.D1)
            {
                return Task.FromResult<IReadOnlyList<CandleData>>(Array.Empty<CandleData>());
            }

            _loads.AddOrUpdate(symbol, 1, static (_, c) => c + 1);
            return Task.FromResult(_bars.TryGetValue(symbol, out IReadOnlyList<CandleData>? list) ? list : Array.Empty<CandleData>());
        }
    }

    private sealed class StubMetadataSource : IReadOnlyMarketDataSource
    {
        private readonly IReadOnlyDictionary<string, TickerMetadata?> _metadata;

        public StubMetadataSource(IReadOnlyDictionary<string, TickerMetadata?> metadata)
        {
            _metadata = new Dictionary<string, TickerMetadata?>(metadata, StringComparer.OrdinalIgnoreCase);
        }

        public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(_metadata.Keys.ToList());

        public Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult(_metadata.TryGetValue(canonicalSymbol, out TickerMetadata? m) ? m : null);

        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<DateTimeOffset?>(null);
    }

    private sealed class StubFundamentalsSource : IReadOnlyFundamentalsSource
    {
        private readonly IReadOnlyDictionary<string, IReadOnlyList<FiledFact>> _facts;

        public StubFundamentalsSource(IReadOnlyDictionary<string, IReadOnlyList<FiledFact>> facts)
        {
            _facts = new Dictionary<string, IReadOnlyList<FiledFact>>(facts, StringComparer.OrdinalIgnoreCase);
        }

        public Task<FundamentalsReadResult> LoadFactsAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult(_facts.TryGetValue(canonicalSymbol, out IReadOnlyList<FiledFact>? list)
                ? new FundamentalsReadResult(FundamentalsReadStatus.Read, list)
                : FundamentalsReadResult.Missing);
    }
}

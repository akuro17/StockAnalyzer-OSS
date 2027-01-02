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

    private static async Task<RebalanceBacktestResult> PolicyScenario(
        Dictionary<string,(int Date,decimal Open,decimal Close)[]> series, int slots, decimal capital = 100m,
        RebalancePolicy policy = default, decimal flat = 0m, decimal unit = 0m, decimal slip = 0m,
        RebalanceRankMode mode = default, bool rankDetails = false, bool policyDetails = true, int maxRows = int.MaxValue)
    {
        static DateTime D(int n) => new(n/10000,n/100%100,n%100);
        var bars = series.ToDictionary(k=>k.Key,k=>(IReadOnlyList<CandleData>)k.Value.Select(x=>Bar(D(x.Date),x.Open,x.Close)).ToArray());
        var request = new RebalanceBacktestRequest(bars.Keys.ToArray(),null,
            new[] {new RebalanceRankKey(ColumnSide("Close"),RebalanceSortDirection.Descending)},slots,
            RebalanceFrequency.Monthly,7,new DateOnly(2024,1,1),DateOnly.FromDateTime(D(series.Values.SelectMany(s=>s).Max(s=>s.Date))),
            new(capital,flat,unit,slip),RebalanceEquityCurveGranularity.Weekly,maxRows)
            {Policy=policy, RankMode=mode, IncludeRankDetails=rankDetails, IncludePolicyDetails=policyDetails};
        return await CreateService(new StubDataService(bars)).RunAsync(request);
    }

    [Theory]
    [InlineData(RebalanceShortfallMode.KeepCash,1,70,30)]
    [InlineData(RebalanceShortfallMode.RedistributeSelected,3,10,90)]
    public async Task PolicyShortfall_TargetAndRealizedAreDistinct(RebalanceShortfallMode mode,int quantity,int cash,int value)
    {
        var result=await PolicyScenario(new(){ ["A"]=[(20240131,30,30),(20240201,30,30)] },2,policy:new(mode,0));
        var d=Assert.Single(result.Rebalances).PolicyDetails!;
        Assert.Equal(mode==RebalanceShortfallMode.KeepCash?.5m:0m,d.TargetCashWeight);
        Assert.Equal(1m-d.TargetCashWeight,Assert.Single(d.Targets).TargetWeight);
        Assert.Equal(quantity,d.Targets[0].TargetQuantity);Assert.Equal(quantity,Assert.Single(d.Executions).FilledQuantity);
        Assert.Equal(cash,d.Reconciled.Cash);Assert.Equal(value/100m,Assert.Single(d.Reconciled.Positions).Weight);
        Assert.Equal(new DateOnly(2024,2,1),d.Reconciled.Date);Assert.Equal(100m,d.Reconciled.Equity);
    }

    [Fact]
    public async Task PolicyCosts_IncludingWholeShareFloorPartialFillAndNoDoubleSlippage()
    {
        Dictionary<string,(int,decimal,decimal)[]> series = new(){ ["A"]=[(20240131,10,10),(20240201,10,10)] };
        var flat=(await PolicyScenario(series,1,flat:1)).Rebalances[0].PolicyDetails!;
        Assert.Equal(9m,flat.Targets[0].TargetQuantity);
        var d=(await PolicyScenario(series,1,flat:1,unit:.5m,slip:.1m)).Rebalances[0].PolicyDetails!;
        var fill=Assert.Single(d.Executions);
        Assert.Equal((9m,8m,11m,1m,4m,5m,8m,-93m),(fill.RequestedQuantity,fill.FilledQuantity,fill.FillPrice!.Value,
            fill.FixedFee,fill.UnitFee,fill.Commission,fill.SlippageImpact,fill.CashDelta));
        Assert.Equal(RebalanceExecutionStatus.PartialCash,fill.Status); Assert.Equal(7m,d.Reconciled.Cash);
        Assert.Equal(87m,d.Reconciled.Equity);Assert.Equal(new RebalanceCosts(1m,4m,5m,8m),d.Costs);
    }

    [Theory]
    [InlineData(0,"C","D")]
    [InlineData(1,"C","A")]
    public async Task BufferUsesActualHoldingsAndFinalOrdinalAcrossDisclosures(int buffer,string first,string second)
    {
        Dictionary<string,(int,decimal,decimal)[]> data=new(){
            ["A"]=[(20240131,10,10),(20240201,10,10),(20240229,20,20),(20240301,20,20)],
            ["B"]=[(20240131,9,9),(20240201,500,9),(20240229,1,1),(20240301,1,1)],
            ["C"]=[(20240131,2,2),(20240201,2,2),(20240229,40,40),(20240301,40,40)],
            ["D"]=[(20240131,1,1),(20240201,1,1),(20240229,30,30),(20240301,30,30)] };
        foreach (var mode in Enum.GetValues<RebalanceRankMode>())
        foreach (bool rd in new[]{false,true})
        foreach (bool pd in new[]{false,true})
        {
            var result=await PolicyScenario(data,2,policy:new(RebalanceShortfallMode.KeepCash,buffer),mode:mode,rankDetails:rd,policyDetails:pd);
            var e=result.Rebalances[1];
            Assert.Equal(new[]{first,second},e.Selected.Select(s=>s.Symbol));
            Assert.Equal(rd,e.RankDetails!=null);Assert.Equal(pd,e.PolicyDetails!=null);
            if(rd)Assert.Equal(e.Selected.Select(s=>s.Symbol),e.RankDetails!.Selected.Select(s=>s.Symbol));
            if(!pd)continue;
            var p=e.PolicyDetails!;Assert.Equal("A",Assert.Single(p.Before.Positions).Symbol);
            Assert.Equal(RebalanceExecutionStatus.SkippedCash,result.Rebalances[0].PolicyDetails!.Executions[1].Status);
            if(buffer>0)
            {
                var a=p.Targets.Single(t=>t.Symbol=="A");Assert.Equal(RebalanceSelectionReason.RetainedWithinBuffer,a.SelectionReason);
                Assert.Equal(3,a.OrdinalRank);Assert.Equal(5m,a.HeldQuantity);Assert.Equal(3m,a.TargetQuantity);
                Assert.Equal("A",p.Executions[0].Symbol);Assert.Equal(2m,p.Executions[0].FilledQuantity);
            }
        }
    }

    [Fact]
    public async Task ActualDateReplay_UsesLaterSellInDecisionButMarksBeforeSaleByMarketDate()
    {
        Dictionary<string,(int,decimal,decimal)[]> data=new(){
            ["A"]=[(20240131,10,10),(20240201,10,10),(20240229,10,10),(20240303,15,15)],
            ["B"]=[(20240131,5,5),(20240229,20,20),(20240301,20,20)] };
        var r=await PolicyScenario(data,1);var e=r.Rebalances[1].PolicyDetails!;
        Assert.Equal(new[]{"A","B"},e.Executions.Select(t=>t.Symbol));
        Assert.Equal(new[]{new DateOnly(2024,3,3),new DateOnly(2024,3,1)},e.Executions.Select(t=>t.FillDate!.Value));
        Assert.Equal(new decimal[]{150,-100},e.Executions.Select(t=>t.CashDelta));Assert.Equal(50m,e.Reconciled.Cash);
        Assert.Equal(100m,e.Reconciled.MarketValue);Assert.Equal(150m,r.FinalEquity);
        Assert.Equal(new DateOnly(2024,3,1),e.Reconciled.Positions[0].CloseDate);
        var capped=await PolicyScenario(data,1,maxRows:1);Assert.True(capped.RebalanceRowsTruncated);
        Assert.Single(capped.Rebalances);Assert.Equal(r.FinalEquity,capped.FinalEquity);
    }

    [Fact]
    public async Task NegativeEquityAndNonPositiveFirstOpenAreNotHidden()
    {
        var neg=(await PolicyScenario(new(){["A"]=[(20240131,10,10),(20240201,10,-1)]},1)).Rebalances[0].PolicyDetails!;
        Assert.Equal(-10m,neg.Reconciled.Equity);Assert.Null(neg.Reconciled.CashWeight);Assert.Null(neg.Reconciled.Positions[0].Weight);
        Assert.Equal("NonPositiveEquity",neg.Reconciled.RatioReason);
        var zero=(await PolicyScenario(new(){["A"]=[(20240131,10,10),(20240201,0,10),(20240202,10,10)]},1)).Rebalances[0].PolicyDetails!;
        var x=Assert.Single(zero.Executions);Assert.Equal(RebalanceExecutionStatus.DroppedNonPositivePrice,x.Status);
        Assert.Null(x.FillDate);Assert.Null(x.FillPrice);Assert.Equal(0m,x.ReferencePrice);
        Assert.Equal(new DateOnly(2024,2,1),x.ReferenceDate);Assert.Equal(new DateOnly(2024,2,2),zero.Reconciled.Date);
        Assert.Empty(zero.Reconciled.Positions);Assert.Equal(100m,zero.Reconciled.Cash);
    }

    [Fact]
    public void BufferProtectsBestActualEligibleHoldingsOnly_EvenAtLargeIntegerBoundary()
    {
        var symbols = new[]{"A","B","C","D","MISS"};
        var keys=new[]{new RebalanceRankKey(ColumnSide("Close"),RebalanceSortDirection.Descending)};
        var ranked=RebalanceRanker.Rank(symbols,keys,default,true,(s,_)=>s=="MISS"?null:10-Array.IndexOf(symbols,s),default);
        var actual = new Dictionary<string,decimal>{{"A",0},{"C",1},{"D",1},{"MISS",4}};
        Assert.Equal(new[]{"A","C"},ranked.Select(2,1,actual).Selected.Select(t=>t.Symbol)); // r=4 not protected
        actual["B"]=1; // 3 buffered actual positions compete for 2 slots
        var result=ranked.Select(2,int.MaxValue,actual);
        Assert.Equal(new[]{"B","C"},result.Selected.Select(t=>t.Symbol));
        Assert.Equal(new[]{2,3},result.Details!.Selected.Select(t=>t.OrdinalRank));
    }

    [Fact]
    public async Task PolicyBudgetRejectsCompleteEvidenceOnly_AndHonorsCancellation()
    {
        var service=CreateService(new StubDataService(new Dictionary<string,IReadOnlyList<CandleData>> {
            ["A"] = new[]{Bar(new(2024,1,31),10m,10m),Bar(new(2024,2,1),10m,10m)} }));
        var req=new RebalanceBacktestRequest(new[]{"A"},null,new[]{new RebalanceRankKey(ColumnSide("Close"),0)},1,
            RebalanceFrequency.Monthly,1,new(2024,1,1),new(2024,2,1),new(100m))
            {IncludePolicyDetails=true, MaxReturnedPolicyEntries=0};
        await Assert.ThrowsAsync<RebalancePolicyEvidenceLimitException>(()=>service.RunAsync(req));
        Assert.Null((await service.RunAsync(req with {IncludePolicyDetails=false})).Rebalances[0].PolicyDetails);
        Assert.Empty((await service.RunAsync(req with {MaxReturnedRebalances=0})).Rebalances);
        Assert.Single((await service.RunAsync(req with {MaxReturnedPolicyEntries=1})).Rebalances[0].PolicyDetails!.Executions);
        using var cancel=new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.RunAsync(req,cancellationToken:cancel.Token));
    }

    private static Task<RebalanceBacktestResult> RunHeldSellAsync(int age, decimal lastClose, DateTime? execution = null)
    {
        var held = new List<CandleData> { Bar(new(2024, 6, 28), 200m, 200m), Bar(new(2024, 7, 1), 100m, 100m),
            Bar(new DateTime(2024, 7, 31).AddDays(-age), lastClose, lastClose) };
        if (execution is { } date) held.Add(Bar(date, 130m, 130m));
        var win = new[] { Bar(new(2024, 6, 28), 50m, 50m), Bar(new(2024, 7, 1), 300m, 300m),
            Bar(new(2024, 7, 31), 300m, 300m), Bar(new(2024, 8, 1), 300m, 300m) };
        return CreateService(new StubDataService(new Dictionary<string, IReadOnlyList<CandleData>>
            { ["HELD"] = held, ["WIN"] = win })).RunAsync(new RebalanceBacktestRequest(
            ["held", "win"], null, [new RebalanceRankKey(ColumnSide("Close"), RebalanceSortDirection.Descending)],
            1, RebalanceFrequency.Monthly, 7, new(2024, 6, 1), new(2024, 8, 1),
            new(1000m, CommissionFlat: 1m, CommissionPerUnit: 0.1m, SlippageRatio: 0.01m),
            RebalanceEquityCurveGranularity.Monthly) { IncludePolicyDetails = true });
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, false)]
    [InlineData(11, false)]
    [InlineData(11, true)]
    public async Task U20_HeldSell_CutoffAndOrdinaryFillPreserveFinancialResults(int age, bool ordinary)
    {
        var r = await RunHeldSellAsync(age, 110m, ordinary ? new DateTime(2024, 8, 1) : null);
        var purchase = Assert.Single(r.Rebalances[0].PolicyDetails!.Executions, x => x.Symbol == "HELD");
        Assert.Equal(4m, purchase.FilledQuantity);
        var row = r.Rebalances[1];
        var sale = Assert.Single(row.PolicyDetails!.Executions, x => x.Symbol == "HELD");
        bool stale = !ordinary && age > 10;
        Assert.Equal(ordinary ? RebalanceExecutionStatus.Filled : stale ? RebalanceExecutionStatus.StaleLiquidation :
            RebalanceExecutionStatus.DeferredNoBar, sale.Status);
        Assert.Equal((ordinary || stale) ? 4m : 0m, sale.FilledQuantity);
        Assert.Equal(ordinary ? 128.70m : stale ? 110m : (decimal?)null, sale.FillPrice);
        Assert.Equal(ordinary ? 513.40m : stale ? 438.60m : 0m, sale.CashDelta);
        Assert.Equal(stale ? 1 : 0, row.DroppedCounts.DelistedLiquidatedCount);
        Assert.Equal(stale, r.Warnings.Contains(RebalanceBacktestWarnings.DelistedOrStale));
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { r.FinalEquity, r.EquityCurve, r.Rebalances, r.Warnings });
        _output.WriteLine($"age={age}; ordinary={ordinary}; status={sale.Status}; filled={sale.FilledQuantity}; price={sale.FillPrice}; cashDelta={sale.CashDelta}; financialBytes={bytes.Length}; SHA256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task U20_HeldSell_InvalidTerminalPriceDoesNotUseEarlierPositiveBar(int close)
    {
        var error = await Assert.ThrowsAsync<RebalanceDelistingDataException>(() => RunHeldSellAsync(11, close));
        Assert.Equal("INVALID_DELISTING_CLOSE", error.Reason);
        Assert.Equal("HELD", error.Symbol);
        Assert.Equal(new DateOnly(2024, 7, 31), error.EvaluationDate);
        Assert.Equal(new DateOnly(2024, 7, 20), error.LastStoredDate);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(20, null)]
    [InlineData(20, 0)]
    [InlineData(20, 19)]
    [InlineData(20, 21)]
    public void U20_MissingTerminalHistoryIsNotAnEarlierPrice(int? lastDay, int? barDay)
    {
        DateOnly eval = new(2024, 7, 31);
        DateOnly? last = lastDay is int day ? new(2024, 7, day) : null;
        CandleData[]? bars = barDay is null ? null : barDay == 0 ? [] : [Bar(new(2024, 7, barDay.Value), 110m, 110m)];
        var e = Assert.Throws<RebalanceDelistingDataException>(() =>
            RebalanceBacktestService.ResolveDelistingClose("HELD", eval, eval.AddDays(-10), last, bars));
        Assert.Equal(("MISSING_DELISTING_CLOSE", "HELD", eval, last), (e.Reason, e.Symbol, e.EvaluationDate, e.LastStoredDate));
    }

    [Fact]
    public async Task U20_StrictlyPositiveMinimumIsNotRoundedToZero_OverflowNotRemapped()
    {
        const decimal smallest = 0.0000000000000000000000000001m;
        var result = await RunHeldSellAsync(11, smallest);
        var sale = Assert.Single(result.Rebalances[1].PolicyDetails!.Executions, x => x.Symbol == "HELD");
        Assert.Equal(RebalanceExecutionStatus.StaleLiquidation, sale.Status);
        Assert.Equal(smallest, sale.FillPrice);
        Assert.Equal(4m * smallest - 1.4m, sale.CashDelta);
        await Assert.ThrowsAsync<OverflowException>(() => RunHeldSellAsync(11, decimal.MaxValue));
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

    [Theory]
    [InlineData(false,"ALPHA","100","100")]
    [InlineData(true,"ZETA","66.666666666666666666666666667","66.666666666666666666666666666")]
    public void MidrankDecimalBoundary_IndependentScalarOracle(bool control,string winner,string alpha,string zeta)
    {
        string[] symbols = ["ALPHA","ZETA","X","Y"];
        int[,] v = control ? new int[,] { {4,4,2},{3,3,4},{2,1,3},{1,2,1} } : new int[,] { {4,4,1},{3,3,3},{2,1,4},{1,2,2} };
        var keys = Enumerable.Range(0,3).Select(k=>new RebalanceRankKey(ColumnSide(k.ToString()),RebalanceSortDirection.Descending)).ToArray();
        var r = RebalanceRanker.Rank(symbols,keys,RebalanceRankMode.MidrankPercentile,true,
            (s,side)=>v[Array.IndexOf(symbols,s),Array.FindIndex(keys,k=>ReferenceEquals(k.Side,side))],default).SelectTop(4);
        var totals=new decimal[4]; var good=new decimal[4];
        string F(decimal d) => d.ToString("G29", System.Globalization.CultureInfo.InvariantCulture)+":"+
            string.Join("/",decimal.GetBits(d).Select(x=>x.ToString("X8")));
        _output.WriteLine(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
        for(int i=0;i<symbols.Length;i++)
        {
            var item=r.Details!.Selected.Single(z=>z.Symbol==symbols[i]);
            int legacy=0;
            for(int k=0;k<keys.Length;k++)
            {
                int less=0,equal=0,greater=0;
                for(int j=0;j<4;j++)
                {
                    if(v[j,k]<v[i,k]) less++;
                    else if(v[j,k]==v[i,k]) equal++;
                    else greater++;
                }
                decimal p=(less+0.5m*(equal-1))*100m/3m, q=100m-p;
                totals[i]=checked(totals[i]+q);good[i]=checked(good[i]+p);legacy+=greater+1;
                var key=item.Keys[k];
                Assert.Equal(decimal.GetBits(p),decimal.GetBits(key.RawPercentile!.Value));
                Assert.Equal(decimal.GetBits(q),decimal.GetBits(key.Points));
                Assert.Equal(greater+1,key.CompetitionRank);
                _output.WriteLine($"{symbols[i]} k{k} v={v[i,k]} r={greater+1} P={F(p)} q={F(q)} sum={F(totals[i])} good={F(good[i])}");
            }
            Assert.Equal(decimal.GetBits(totals[i]),decimal.GetBits(item.SelectionScore));
            Assert.Equal(legacy,r.Selected.Single(s=>s.Symbol==symbols[i]).Score);
        }
        Assert.Equal(decimal.Parse(alpha,System.Globalization.CultureInfo.InvariantCulture),totals[0]);
        Assert.Equal(decimal.Parse(zeta,System.Globalization.CultureInfo.InvariantCulture),totals[1]);
        Assert.Equal(winner,r.Selected[0].Symbol);
        if(control) Assert.Equal(good[0],good[1]);
        Assert.Equal(symbols.OrderBy(s=>totals[Array.IndexOf(symbols,s)]).ThenBy(s=>s,StringComparer.Ordinal),r.Selected.Select(x=>x.Symbol));
    }

    [Fact]
    public void RankDetails_DenominatorsTiesMissingZeroAndPermutation()
    {
        string[] symbols=["A","B","C","D"];
        decimal?[,] values={{10,0,null,0},{20,0,0,1},{20,0,null,null},{40,0,null,null}};
        var keys=Enumerable.Range(0,4).Select(k=>new RebalanceRankKey(ColumnSide(k.ToString()),k==3?RebalanceSortDirection.Ascending:RebalanceSortDirection.Descending)).ToArray();
        foreach(var mode in Enum.GetValues<RebalanceRankMode>())
        foreach(bool reverse in new[]{false,true})
        {
            var order=reverse?symbols.Reverse().ToArray():symbols;
            int reads=0;
            decimal? Read(string s,ScreenerIndicatorSideConfig side)
            {
                reads++;
                return values[Array.IndexOf(symbols,s),Array.FindIndex(keys,k=>ReferenceEquals(k.Side,side))];
            }
            var ranking=RebalanceRanker.Rank(order,keys,mode,true,Read,default);
            var result=ranking.SelectTop(1);var details=result.Details!;
            Assert.Equal(16,reads);Assert.Equal(4,details.CandidateCount);Assert.Equal(1,details.AllKeysValidCount);
            Assert.Equal(3,result.MissingRankValueCount);
            Assert.Equal(new[]{4,4,1,2},details.Keys.Select(k=>k.ValidCount));
            var only=Assert.Single(details.Selected);
            Assert.Equal("B",only.Symbol);Assert.Equal(1,only.OrdinalRank);Assert.Equal(6m,result.Selected[0].Score);
            Assert.Equal(mode==RebalanceRankMode.CompetitionRank?6m:250m,only.SelectionScore);Assert.Equal(0m,only.Keys[2].Value);
            var single=RebalanceRanker.Rank(order,[keys[0]],mode,true,Read,default).SelectTop(2);
            Assert.Equal(new[]{"D","B"},single.Selected.Select(s=>s.Symbol));
            Assert.Equal(new[]{1,2},single.Details!.Selected.Select(s=>s.Keys[0].CompetitionRank));
            var asc=RebalanceRanker.Rank(order,[keys[3]],mode,true,Read,default).SelectTop(1);
            Assert.Equal("A",asc.Selected[0].Symbol);
            var empty=RebalanceRanker.Rank(order,keys,mode,true,(_,_)=>null,default).SelectTop(1);
            Assert.Empty(empty.Selected);Assert.Equal(4,empty.MissingRankValueCount);Assert.All(empty.Details!.Keys,k=>Assert.Equal(0,k.ValidCount));
        }
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.Throws<OperationCanceledException>(()=>RebalanceRanker.Rank(symbols,keys,RebalanceRankMode.MidrankPercentile,true,(_,_)=>0,cancel.Token));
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

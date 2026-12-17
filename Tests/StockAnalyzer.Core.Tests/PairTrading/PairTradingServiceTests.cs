#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.PairTrading;
using StockAnalyzer.Core.Services.Screener;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairTradingServiceTests
{
    private const double GoldenTolerance = 1e-3;

    [Fact]
    public async Task ScreenPairsAsync_AppliesBhFdrOrderingSectorAndCurrencyFiltersAndTruncation()
    {
        ReferenceFixture fixture = LoadReferenceFixture();
        ImmutableArray<PairRawBar> barsA = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceA);
        ImmutableArray<PairRawBar> barsB = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceB);
        ImmutableArray<PairRawBar> barsRandom = BuildDeterministicRandomWalkBars(fixture.TradingDates, seed: 777, startPrice: 250.0);
        ImmutableArray<PairRawBar> barsOtherSector = BuildDeterministicRandomWalkBars(fixture.TradingDates, seed: 888, startPrice: 300.0);
        ImmutableArray<PairRawBar> barsOtherCurrency = BuildDeterministicRandomWalkBars(fixture.TradingDates, seed: 999, startPrice: 400.0);

        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = barsA,
            ["BBB"] = barsB,
            ["CCC"] = barsRandom,
            ["DDD"] = barsOtherSector,
            ["EEE"] = barsOtherCurrency,
        });

        var marketData = new InMemoryReadOnlyMarketDataSource(new Dictionary<string, TickerMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = new TickerMetadata("AAA", "AAA Corp", "JP", "Industrials", "Machinery", "JPY"),
            ["BBB"] = new TickerMetadata("BBB", "BBB Corp", "JP", "Industrials", "Machinery", "JPY"),
            ["CCC"] = new TickerMetadata("CCC", "CCC Corp", "JP", "Industrials", "Machinery", "JPY"),
            ["DDD"] = new TickerMetadata("DDD", "DDD Corp", "JP", "Healthcare", "Pharma", "JPY"),
            ["EEE"] = new TickerMetadata("EEE", "EEE Corp", "US", "Industrials", "Machinery", "USD"),
        });

        var service = new PairTradingService(source, marketData);

        const double bhFdrAlpha = 0.15;
        PairScreenResponse response = await service.ScreenPairsAsync(new PairScreenRequest(
            Symbols: ImmutableArray.Create("bbb", "AAA", "CCC", "DDD", "EEE", "AAA"),
            AsOfDate: null,
            FormationLookbackDays: 252,
            BhFdrAlpha: bhFdrAlpha,
            RequireSameSector: true,
            StrictPriceBasis: false,
            MaxReturnedPairs: 2));

        Assert.Equal(5, response.EvaluatedSymbolCount);
        Assert.Equal(10, response.PreFilterPairCount);
        Assert.Equal(3, response.EvaluatedPairCount);
        Assert.True(response.SignificantPairCount >= 1);
        Assert.True(response.IsTruncated);
        Assert.Null(response.ResultHandleId);
        Assert.Equal(2, response.Candidates.Length);
        Assert.Equal("AAA__BBB", response.Candidates[0].Pair.PairId);
        Assert.Equal(CointegrationGateClassification.CointegratedStationary, response.Candidates[0].GateClassification);
        Assert.True(response.Candidates[0].AdjustedQValue.HasValue);
        Assert.True(response.Candidates[1].AdjustedQValue.HasValue);
        Assert.True(response.Candidates[0].AdjustedQValue.Value!.Value <= bhFdrAlpha);
        Assert.True(response.Candidates[0].AdjustedQValue.Value!.Value <= response.Candidates[1].AdjustedQValue.Value!.Value);

        Assert.True(response.ExcludedReasonCounts.TryGetValue(PairTradingService.CurrencyMismatchReason, out int currencyExcluded));
        Assert.Equal(4, currencyExcluded);
        Assert.True(response.ExcludedReasonCounts.TryGetValue(PairTradingService.SectorMismatchReason, out int sectorExcluded));
        Assert.Equal(3, sectorExcluded);
        Assert.Contains(PairTradingService.SurvivorshipBiasWarning, response.Warnings);
        Assert.Contains(PairTradingService.StatisticalConvergenceWarning, response.Warnings);
        Assert.Contains(PairTradingService.ScreenResultsTruncatedWarning, response.Warnings);
    }

    [Fact]
    public async Task FrozenByKeepsUnknownMembersDoesNotChangeLegacyAndCapsOnlyDiagnosticRows()
    {
        ReferenceFixture fixture = LoadReferenceFixture();
        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>
        {
            ["AAA"] = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceA),
            ["BBB"] = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceB),
        });
        var metadata = new InMemoryReadOnlyMarketDataSource(new Dictionary<string, TickerMetadata>
        {
            ["AAA"] = new("AAA", "AAA", "JP", "Industrials", "Machinery", "JPY"),
            ["BBB"] = new("BBB", "BBB", "JP", "Industrials", "Machinery", "JPY"),
            ["CCC"] = new("CCC", "CCC", "JP", "Industrials", "Machinery", "JPY"),
            ["ZZZ"] = new("ZZZ", "ZZZ", "US", "Industrials", "Machinery", "USD"),
        });
        var service = new PairTradingService(source, metadata);
        var request = new PairScreenRequest(["CCC", " aaa ", "BBB", "ZZZ", "AAA"], null,
            FormationLookbackDays: 252, MaxReturnedPairs: 1);
        PairScreenResponse legacy = await service.ScreenPairsAsync(request);
        PairScreenResponse extended = await service.ScreenPairsAsync(request with { FrozenByDiagnostics = new(6, 3) });
        var by = Assert.IsType<FrozenByScreenReport>(extended.FrozenBy);

        Assert.Null(legacy.FrozenBy);
        Assert.Equal(legacy.EvaluatedPairCount, extended.EvaluatedPairCount);
        Assert.Equal(legacy.SignificantPairCount, extended.SignificantPairCount);
        Assert.Equal(legacy.Candidates.ToArray(), extended.Candidates.ToArray());
        Assert.Equal(legacy.Warnings.ToArray(), extended.Warnings.ToArray());
        Assert.Equal(3, by.FamilySize);
        Assert.Equal(1, by.AttemptedCount);
        Assert.Equal(1, by.ValidCount);
        Assert.Equal(2, by.UnassessedCount);
        Assert.Equal(3, by.PreFamilyExclusions[PairTradingService.CurrencyMismatchReason]);
        Assert.Equal(legacy.SignificantPairCount, by.ExploratoryBhPassCount);
        Assert.Equal("NOT_ESTABLISHED_PIT_OR_MARGINAL_VALIDITY", by.GuaranteeStatus);
        Assert.Equal(1, by.Rows[0].Rank);
        Assert.NotNull(by.Rows[0].RawPValue);
        Assert.Equal(Math.Min(1.0, 5.5 * by.Rows[0].RawPValue!.Value), by.Rows[0].AdjustedQValue!.Value, 14);
        Assert.All(by.Rows.Skip(1), row =>
        {
            Assert.NotNull(row.UnassessedReason);
            Assert.False(row.Attempted);
            Assert.Null(row.RawPValue);
            Assert.Null(row.AdjustedQValue);
            Assert.Null(row.Rank);
            Assert.Null(row.MeetsNumericalByThreshold);
        });

        PairScreenResponse capped = await service.ScreenPairsAsync(request with
        {
            Symbols = ["ZZZ", "BBB", "CCC", "AAA", " bbb "],
            FrozenByDiagnostics = new(6, 1),
        });
        Assert.Equal(by.FamilySha256, capped.FrozenBy!.FamilySha256);
        Assert.Equal(by.FamilySize, capped.FrozenBy.FamilySize);
        Assert.Equal(by.ValidCount, capped.FrozenBy.ValidCount);
        Assert.True(capped.FrozenBy.AreRowsCapped);
        Assert.Equal(by.Rows[0], Assert.Single(capped.FrozenBy.Rows));
    }

    [Fact]
    public async Task FrozenByDirectCoreRequiresCanonicalSymbolsWithoutChangingLegacyAliasHandling()
    {
        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>());
        var service = new PairTradingService(source);
        var request = new PairScreenRequest(["7203.T", "7203-T", "7267-T"], null, RequireSameSector: false);

        var failure = await Assert.ThrowsAsync<ArgumentException>(() => service.ScreenPairsAsync(request with
        {
            FrozenByDiagnostics = new(3, 3),
        }));
        Assert.Contains("canonical", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, source.ReadCallCount);

        PairScreenResponse legacy = await service.ScreenPairsAsync(request);
        Assert.Equal(3, legacy.PreFilterPairCount);
        Assert.Equal(3, source.ReadCallCount);
        Assert.Null(legacy.FrozenBy);
    }

    [Theory]
    [InlineData(1e-30, 0.0)]
    [InlineData(1e-27, 0.0)]
    [InlineData(0.0, 1e-30)]
    [InlineData(0.0, 1e-27)]
    [InlineData(double.PositiveInfinity, 0.0)]
    [InlineData(0.0, double.NaN)]
    [InlineData(1e13, 0.0)]
    [InlineData(0.0, -1.0)]
    public async Task CausalBacktestRejectsUnusableCostsBeforeAnyPriceRead(double costBps, double borrowPercent)
    {
        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>());
        var service = new PairTradingService(source);
        var request = new PairBacktestRequest("AAA", "BBB", null, null, FormationLookbackDays: 60, TradingPeriodDays: 40,
            OneWayCostBps: costBps, AnnualBorrowRatePercent: borrowPercent);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.RunPairBacktestWithCausalDiagnosticsAsync(request));
        Assert.Equal(0, source.ReadCallCount);
    }

    [Fact]
    public async Task LegacyBacktestRetainsItsExistingTreatmentOfRatesThatRoundToZero()
    {
        ReferenceFixture fixture = LoadReferenceFixture();
        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>
        {
            ["AAA"] = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceA),
            ["BBB"] = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceB),
        });
        var service = new PairTradingService(source);
        var request = new PairBacktestRequest("AAA", "BBB", null, null, FormationLookbackDays: 60, TradingPeriodDays: 40,
            OneWayCostBps: 0.0, AnnualBorrowRatePercent: 0.0);

        PairBacktestResponse zero = await service.RunPairBacktestAsync(request);
        PairBacktestResponse tiny = await service.RunPairBacktestAsync(request with
        {
            OneWayCostBps = 1e-27,
            AnnualBorrowRatePercent = 1e-27,
        });
        Assert.Equal(4, source.ReadCallCount);
        Assert.Equal(zero.NetTotalPnl, tiny.NetTotalPnl);
        Assert.Equal(zero.Trades.ToArray(), tiny.Trades.ToArray());
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("flat")]
    [InlineData("no-overlap")]
    [InlineData("future-invalid")]
    public async Task CausalBacktestReadsOnlyExplicitBenchmarkAndGatesOnUsableFormationReturns(string scenario)
    {
        ReferenceFixture fixture = LoadReferenceFixture();
        ImmutableArray<PairRawBar> barsA = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceA);
        ImmutableArray<PairRawBar> barsB = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceB);
        var inputs = new Dictionary<string, ImmutableArray<PairRawBar>> { ["AAA"] = barsA, ["BBB"] = barsB };
        if (scenario != "missing")
        {
            inputs["BENCH"] = scenario switch
            {
                "flat" => barsA.Select(x => x with { RawOpen = 100m, RawClose = 100m, RawHigh = 100m, RawLow = 100m }).ToImmutableArray(),
                "no-overlap" => barsA.Select(x => x with { TradingDate = x.TradingDate.AddYears(-4) }).ToImmutableArray(),
                "future-invalid" => barsA.SetItem(60, barsA[60] with { RawClose = 0m }),
                _ => barsA,
            };
        }

        var source = new InMemoryPairRawBarSource(inputs, ignoreDateBounds: scenario == "future-invalid");
        var service = new PairTradingService(source);
        var request = new PairBacktestRequest("AAA", "BBB", null, barsA[^1].TradingDate,
            FormationLookbackDays: 60, TradingPeriodDays: 40)
        {
            SpreadModel = new SpreadModelOptions
            {
                Neutralization = NeutralizationMode.MarketBetaNeutral,
                BenchmarkSymbol = " bench ",
            },
        };

        _ = await service.RunPairBacktestAsync(request);
        Assert.Equal(2, source.ReadCallCount);

        PairBacktestCausalDiagnosticsResult result = await service.RunPairBacktestWithCausalDiagnosticsAsync(request);
        Assert.Equal(5, source.ReadCallCount);
        Assert.Equal("BENCH", result.Benchmark.Symbol);
        Assert.Equal(barsA[59].TradingDate, result.Benchmark.FormationCutoff);
        Assert.True(result.Benchmark.RequiredForNewExposure);
        bool shouldEstablish = scenario is "valid" or "future-invalid";
        Assert.Equal(shouldEstablish, result.Benchmark.AllowsNewExposure);
        Assert.Empty(result.Observations);
        if (scenario == "future-invalid")
        {
            // The provider ignores its cutoff. The service must still reject the
            // future corrupt price before reconstruction and keep formation beta.
            Assert.Equal(barsA[59].TradingDate, source.RecordedEndDates[^1]);
        }

        if (shouldEstablish)
        {
            Assert.Equal(1.0, result.Benchmark.BetaY.Value!.Value, 12);
            Assert.True(result.Benchmark.BetaX.Value > 0.0);
            Assert.Null(result.Benchmark.Reason);
        }
        else
        {
            Assert.False(result.Benchmark.BetaY.HasValue);
            Assert.False(result.Benchmark.BetaX.HasValue);
            Assert.NotNull(result.Benchmark.Reason);
            Assert.Equal(0, result.Backtest.TotalTrades);
        }
    }

    [Fact]
    public async Task FrozenByAdmissionIsBoundedBeforeReadAndUnverifiedDataIsNotPValueOne()
    {
        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>());
        var service = new PairTradingService(source);
        var request = new PairScreenRequest(["AAA", "BBB", "CCC"], null, RequireSameSector: false, StrictPriceBasis: true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ScreenPairsAsync(request with
        {
            FrozenByDiagnostics = new(2, 1),
        }));
        Assert.Equal(0, source.ReadCallCount);

        PairScreenResponse response = await service.ScreenPairsAsync(request with { FrozenByDiagnostics = new(3, 3) });
        var by = Assert.IsType<FrozenByScreenReport>(response.FrozenBy);
        Assert.Equal(3, by.FamilySize);
        Assert.Equal(0, by.AttemptedCount);
        Assert.Equal(0, by.ValidCount);
        Assert.Equal(3, by.UnassessedCount);
        Assert.Equal("NO_VALID_P_VALUES", by.NumericalStatus);
        Assert.Equal(3, by.UnassessedReasonCounts[PairTradingService.StrictPriceBasisUnavailableReason]);
        Assert.All(by.Rows, row => Assert.Null(row.RawPValue));
    }

    [Fact]
    public async Task ScreenPairsAsync_EnforcesStrictAsOfDateCausalCut()
    {
        ReferenceFixture fixture = LoadReferenceFixture();
        ImmutableArray<PairRawBar> barsA = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceA);
        ImmutableArray<PairRawBar> barsB = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceB);
        DateOnly asOfDate = barsA[199].TradingDate;

        var cleanSource = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = barsA,
            ["BBB"] = barsB,
        });

        ImmutableArray<PairRawBar> mutatedA = MutateBarsAfterDate(barsA, asOfDate, multiplier: 5.0m);
        ImmutableArray<PairRawBar> mutatedB = MutateBarsAfterDate(barsB, asOfDate, multiplier: 0.2m);
        // Ignore endDate in the mutated mock to also verify PairTradingService's defensive date cut.
        var mutatedSource = new InMemoryPairRawBarSource(
            new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
            {
                ["AAA"] = mutatedA,
                ["BBB"] = mutatedB,
            },
            ignoreDateBounds: true);

        var cleanService = new PairTradingService(cleanSource);
        var mutatedService = new PairTradingService(mutatedSource);

        var request = new PairScreenRequest(
            Symbols: ImmutableArray.Create("AAA", "BBB"),
            AsOfDate: asOfDate,
            FormationLookbackDays: 200,
            BhFdrAlpha: 0.05,
            RequireSameSector: false);

        PairScreenResponse cleanResp = await cleanService.ScreenPairsAsync(request);
        PairScreenResponse mutatedResp = await mutatedService.ScreenPairsAsync(request);

        Assert.Equal(asOfDate, cleanResp.AsOfDate);
        Assert.Equal(cleanResp.EvaluatedPairCount, mutatedResp.EvaluatedPairCount);
        Assert.Equal(cleanResp.Candidates.Length, mutatedResp.Candidates.Length);
        Assert.Single(cleanResp.Candidates);
        Assert.Equal(cleanResp.Candidates[0].RawPValue.Value, mutatedResp.Candidates[0].RawPValue.Value);
        Assert.Equal(cleanResp.Candidates[0].AdjustedQValue.Value, mutatedResp.Candidates[0].AdjustedQValue.Value);
        Assert.Equal(cleanResp.Candidates[0].HedgeRatioOls.Value, mutatedResp.Candidates[0].HedgeRatioOls.Value);
        Assert.Equal(cleanResp.Candidates[0].LatestZScore.Value, mutatedResp.Candidates[0].LatestZScore.Value);
        Assert.All(cleanSource.RecordedEndDates, end => Assert.Equal(asOfDate, end));
    }

    [Fact]
    public async Task AnalyzePairSpreadAsync_GoldenFixtureMatchesReferenceMetricsAndFsm()
    {
        ReferenceFixture fixture = LoadReferenceFixture();
        ImmutableArray<PairRawBar> barsA = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceA);
        ImmutableArray<PairRawBar> barsB = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceB);

        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["SYMA"] = barsA,
            ["SYMB"] = barsB,
        });
        var marketData = new InMemoryReadOnlyMarketDataSource(new Dictionary<string, TickerMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["SYMA"] = new TickerMetadata("SYMA", "Sym A", "US", "Tech", "Software", "USD"),
            ["SYMB"] = new TickerMetadata("SYMB", "Sym B", "US", "Tech", "Software", "USD"),
        });

        var service = new PairTradingService(source, marketData);

        PairSpreadAnalysisResponse response = await service.AnalyzePairSpreadAsync(new PairSpreadAnalysisRequest(
            SymbolY: "SYMA",
            SymbolX: "SYMB",
            AsOfDate: null,
            FormationLookbackDays: 252,
            ZScoreWindow: 20,
            AllocatedGrossCapital: 2_000_000m,
            MarketProfileId: "US"));

        Assert.Equal("SYMA__SYMB", response.Pair.PairId);
        Assert.Equal("USD", response.Currency.Value);
        Assert.Equal(CointegrationGateClassification.CointegratedStationary, response.GateClassification);
        Assert.True(response.EngleGranger.PassesAtAlpha5Percent);
        Assert.True(response.EngleGranger.YOnX.HedgeRatio.HasValue);
        Assert.InRange(
            Math.Abs(response.EngleGranger.YOnX.HedgeRatio.Value!.Value - fixture.Golden.OlsBeta),
            0.0,
            GoldenTolerance);
        Assert.True(response.Johansen.CointegrationRank95 >= 1);
        Assert.True(response.OuHalfLife.IsMeanReverting);
        Assert.True(response.OuHalfLife.HalfLifeTradingDays.HasValue);
        Assert.InRange(
            Math.Abs(response.OuHalfLife.HalfLifeTradingDays.Value!.Value - fixture.Golden.OuHalfLifeTradingDays),
            0.0,
            0.1);
        Assert.True(response.LatestZScore.ZScore.HasValue);
        Assert.True(response.PositionSizing.PassedRoundingCheck);
        Assert.True(response.PositionSizing.SharesY > 0);
        Assert.True(response.PositionSizing.SharesX > 0);
        Assert.NotEqual(PairFsmState.InsufficientData, response.FsmTransition.State);
        Assert.Contains(PairTradingService.StatisticalConvergenceWarning, response.Warnings);
    }

    [Fact]
    public async Task AnalyzePairSpreadAsync_HandlesInsufficientConstantAndNonPositiveDataWithoutCrashing()
    {
        DateOnly start = new(2025, 1, 2);
        ImmutableArray<PairRawBar> shortBarsY = BuildConstantBars(start, count: 10, price: 100m);
        ImmutableArray<PairRawBar> shortBarsX = BuildConstantBars(start, count: 10, price: 50m);
        ImmutableArray<PairRawBar> constantBarsY = BuildConstantBars(start, count: 80, price: 100m);
        ImmutableArray<PairRawBar> constantBarsX = BuildConstantBars(start, count: 80, price: 50m);
        ImmutableArray<PairRawBar> badPriceBars = ImmutableArray.Create(
            new PairRawBar(start, 100m, 101m, 99m, 0m, 1000, null, null));

        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHORT_Y"] = shortBarsY,
            ["SHORT_X"] = shortBarsX,
            ["CONST_Y"] = constantBarsY,
            ["CONST_X"] = constantBarsX,
            ["BAD_Y"] = badPriceBars,
        });

        var service = new PairTradingService(source);

        PairSpreadAnalysisResponse shortResp = await service.AnalyzePairSpreadAsync(
            new PairSpreadAnalysisRequest("SHORT_Y", "SHORT_X", AsOfDate: null));
        Assert.Equal(CointegrationGateClassification.InsufficientData, shortResp.GateClassification);
        Assert.Equal(HonestValueStatus.Unassessed, shortResp.EngleGranger.BonferroniPValue.Status);
        Assert.Equal(PairFsmState.InsufficientData, shortResp.FsmTransition.State);

        PairSpreadAnalysisResponse constResp = await service.AnalyzePairSpreadAsync(
            new PairSpreadAnalysisRequest("CONST_Y", "CONST_X", AsOfDate: null));
        Assert.Equal(CointegrationGateClassification.InsufficientData, constResp.GateClassification);
        Assert.Equal(HonestValueStatus.Unassessed, constResp.EngleGranger.BonferroniPValue.Status);
        Assert.Equal(PairFsmState.InsufficientData, constResp.FsmTransition.State);

        PairSpreadAnalysisResponse badResp = await service.AnalyzePairSpreadAsync(
            new PairSpreadAnalysisRequest("BAD_Y", "SHORT_X", AsOfDate: null));
        Assert.Equal(CointegrationGateClassification.InsufficientData, badResp.GateClassification);
        Assert.Equal(HonestValueStatus.Unassessed, badResp.EngleGranger.BonferroniPValue.Status);
        Assert.Equal(PairFsmState.InsufficientData, badResp.FsmTransition.State);
        Assert.Contains(PairTradingService.NonPositivePriceReason, badResp.Warnings);
        Assert.Contains(PairTradingService.DividendAdjustmentLookaheadWarning, badResp.Warnings);
    }

    [Fact]
    public async Task RunPairBacktestAsync_RunsEndToEndAndPreservesEndDatePrefixInvariance()
    {
        (ImmutableArray<PairRawBar> barsY, ImmutableArray<PairRawBar> barsX) = BuildMeanRevertingBacktestPair(totalBars: 360);
        // 188 bars in [132 .. 319] >= FormationLookbackDays (120) + TradingPeriodDays (63).
        DateOnly startDate = barsY[132].TradingDate;
        DateOnly endDate = barsY[319].TradingDate;

        var cleanSource = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["PAIR_Y"] = barsY,
            ["PAIR_X"] = barsX,
        });

        var mutatedSource = new InMemoryPairRawBarSource(
            new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
            {
                ["PAIR_Y"] = MutateBarsAfterDate(barsY, endDate, multiplier: 4.0m),
                ["PAIR_X"] = MutateBarsAfterDate(barsX, endDate, multiplier: 0.25m),
            },
            ignoreDateBounds: true);

        var request = new PairBacktestRequest(
            SymbolY: "PAIR_Y",
            SymbolX: "PAIR_X",
            StartDate: startDate,
            EndDate: endDate,
            FormationLookbackDays: 120,
            TradingPeriodDays: 63,
            ZScoreWindow: 20,
            EntryZ: 1.5,
            ExitZ: 0.3,
            StopZ: 4.0,
            BiasZ: 0.8,
            AllocatedGrossCapital: 2_000_000m,
            MarketProfileId: "US");

        PairBacktestResponse cleanResp = await new PairTradingService(cleanSource).RunPairBacktestAsync(request);
        PairBacktestResponse mutatedResp = await new PairTradingService(mutatedSource).RunPairBacktestAsync(request);

        Assert.Equal("PAIR_X__PAIR_Y", cleanResp.Pair.PairId);
        Assert.Equal(9, cleanResp.CostSensitivityGrid.Length);
        Assert.True(cleanResp.TotalTrades >= 1);
        Assert.Equal(cleanResp.TotalTrades, mutatedResp.TotalTrades);
        Assert.Equal(cleanResp.GrossTotalPnl.Value, mutatedResp.GrossTotalPnl.Value);
        Assert.Equal(cleanResp.NetTotalPnl.Value, mutatedResp.NetTotalPnl.Value);
        Assert.Equal(cleanResp.NetSharpeRatio.Value, mutatedResp.NetSharpeRatio.Value);
        Assert.Contains(PairTradingService.SurvivorshipBiasWarning, cleanResp.Warnings);
        Assert.Contains(PairTradingService.StatisticalConvergenceWarning, cleanResp.Warnings);
        Assert.All(cleanSource.RecordedEndDates, d => Assert.Equal(endDate, d));
    }

    [Fact]
    public async Task EvaluatePairRisksAsync_ComputesBenchmarkBetaAndHandlesMissingBenchmark()
    {
        (ImmutableArray<PairRawBar> barsY, ImmutableArray<PairRawBar> barsX, ImmutableArray<PairRawBar> barsBench) =
            BuildPairWithBenchmark(totalBars: 140);

        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["RISK_Y"] = barsY,
            ["RISK_X"] = barsX,
            ["BENCH"] = barsBench,
        });

        var service = new PairTradingService(source);

        PairRiskEvaluationResponse withBench = await service.EvaluatePairRisksAsync(new PairRiskEvaluationRequest(
            SymbolY: "RISK_Y",
            SymbolX: "RISK_X",
            BenchmarkSymbol: "BENCH",
            AsOfDate: barsY[^1].TradingDate,
            LookbackDays: 120,
            AllocatedGrossCapital: 2_000_000m,
            MarketProfileId: "US"));

        Assert.Equal("BENCH", withBench.BenchmarkSymbol.Value);
        Assert.True(withBench.BetaY.HasValue);
        Assert.True(withBench.BetaX.HasValue);
        Assert.True(withBench.NetMarketBetaExposure.HasValue);
        Assert.True(withBench.LotSizing.PassedRoundingCheck);
        Assert.Equal(HonestValueStatus.Unacquired, withBench.ShortBorrowFeeEstimate.Status);
        Assert.False(withBench.ShortBorrowFeeEstimate.HasValue);
        Assert.Equal(HonestValueStatus.Unacquired, withBench.EarningsCalendarRisk.Status);
        Assert.Equal(HonestValueStatus.Unacquired, withBench.ShortSaleRestrictionRisk.Status);
        Assert.Equal(HonestValueStatus.Unacquired, withBench.OrderBookLiquidityRisk.Status);
        Assert.Contains(PairTradingService.StatisticalConvergenceWarning, withBench.Warnings);

        PairRiskEvaluationResponse withoutBench = await service.EvaluatePairRisksAsync(new PairRiskEvaluationRequest(
            SymbolY: "RISK_Y",
            SymbolX: "RISK_X",
            BenchmarkSymbol: null,
            AsOfDate: barsY[^1].TradingDate,
            LookbackDays: 120,
            AllocatedGrossCapital: 2_000_000m,
            MarketProfileId: "US"));

        Assert.False(withoutBench.BetaY.HasValue);
        Assert.False(withoutBench.BetaX.HasValue);
        Assert.False(withoutBench.NetMarketBetaExposure.HasValue);
        Assert.True(withoutBench.LotSizing.PassedRoundingCheck);
        Assert.Contains(PairTradingService.StatisticalConvergenceWarning, withoutBench.Warnings);
    }

    [Fact]
    public async Task ReadOnlyCoreDi_ResolvesPairServicesWithoutCreatingDirectoriesAndDelegatesThroughGateway()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"sa-pair-di-{Guid.NewGuid():N}");
        Assert.False(Directory.Exists(tempRoot));

        try
        {
            var settings = new MarketDataSettings
            {
                DailyDataPath = Path.Combine(tempRoot, "Daily"),
                WeeklyDataPath = Path.Combine(tempRoot, "Weekly"),
                MonthlyDataPath = Path.Combine(tempRoot, "Monthly"),
                MetadataPath = Path.Combine(tempRoot, "Metadata"),
                FundamentalsDataPath = Path.Combine(tempRoot, "Fundamentals"),
                TickerListPath = Path.Combine(tempRoot, "tickers.json"),
            };

            IConfiguration config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MarketDataSettings:DailyDataPath"] = settings.DailyDataPath,
                    ["MarketDataSettings:WeeklyDataPath"] = settings.WeeklyDataPath,
                    ["MarketDataSettings:MonthlyDataPath"] = settings.MonthlyDataPath,
                    ["MarketDataSettings:MetadataPath"] = settings.MetadataPath,
                    ["MarketDataSettings:FundamentalsDataPath"] = settings.FundamentalsDataPath,
                    ["MarketDataSettings:TickerListPath"] = settings.TickerListPath,
                })
                .Build();

            var services = new ServiceCollection();
            services.AddStockAnalyzerReadOnlyCore(config);

            ServiceDescriptor dataTreeDescriptor = Assert.Single(services, d => d.ServiceType == typeof(ReadOnlyDataTree));
            Assert.Equal(ServiceLifetime.Singleton, dataTreeDescriptor.Lifetime);
            Assert.NotNull(dataTreeDescriptor.ImplementationFactory);

            ServiceDescriptor rawBarSourceDescriptor = Assert.Single(services, d => d.ServiceType == typeof(IPairRawBarSource));
            Assert.Equal(ServiceLifetime.Singleton, rawBarSourceDescriptor.Lifetime);
            Assert.NotNull(rawBarSourceDescriptor.ImplementationFactory);

            ServiceDescriptor pairServiceDescriptor = Assert.Single(services, d => d.ServiceType == typeof(IPairTradingService));
            Assert.Equal(ServiceLifetime.Singleton, pairServiceDescriptor.Lifetime);
            Assert.NotNull(pairServiceDescriptor.ImplementationFactory);

            ServiceDescriptor gatewayDescriptor = Assert.Single(services, d => d.ServiceType == typeof(IReadOnlyStockAnalyzerGateway));
            Assert.Equal(ServiceLifetime.Singleton, gatewayDescriptor.Lifetime);
            Assert.Equal(typeof(ReadOnlyStockAnalyzerGateway), gatewayDescriptor.ImplementationType);

            var provider = new StubServiceProvider();
            provider.Register<IOptions<MarketDataSettings>>(Options.Create(settings));

            var dataTree = Assert.IsType<ReadOnlyDataTree>(dataTreeDescriptor.ImplementationFactory!(provider));
            Assert.False(dataTree.AreDataDirectoriesComplete);
            provider.Register(dataTree);

            var rawBarSource = Assert.IsAssignableFrom<IPairRawBarSource>(rawBarSourceDescriptor.ImplementationFactory!(provider));
            Assert.Same(EmptyPairRawBarSource.Instance, rawBarSource);
            provider.Register(rawBarSource);

            var pairService = Assert.IsAssignableFrom<IPairTradingService>(pairServiceDescriptor.ImplementationFactory!(provider));
            Assert.NotNull(pairService);

            IReadOnlyStockAnalyzerGateway gateway = new ReadOnlyStockAnalyzerGateway(
                Mock.Of<IReadOnlyMarketDataSource>(),
                Mock.Of<IDataService>(),
                Mock.Of<IAnalysisPipelineService>(),
                Mock.Of<IScreenerService>(),
                Mock.Of<IReadOnlyTemplateSource>(),
                Mock.Of<IScreenerTemplateEvaluator>(),
                Mock.Of<IBacktestRunPreparationService>(),
                Mock.Of<IBacktestEvaluationService>(),
                Mock.Of<IChartSeriesCalculationService>(),
                pairTradingService: pairService);

            PairScreenResponse screenResp = await gateway.RunPairScreeningAsync(new PairScreenRequest(
                Symbols: ImmutableArray.Create("AAA", "BBB"),
                AsOfDate: new DateOnly(2025, 6, 30),
                RequireSameSector: false));
            Assert.Equal(0, screenResp.EvaluatedPairCount);
            Assert.Empty(screenResp.Candidates);

            PairSpreadAnalysisResponse spreadResp = await gateway.CalculatePairSpreadAnalysisAsync(
                new PairSpreadAnalysisRequest("AAA", "BBB", AsOfDate: new DateOnly(2025, 6, 30)));
            Assert.Equal(CointegrationGateClassification.InsufficientData, spreadResp.GateClassification);

            PairRiskEvaluationResponse riskResp = await gateway.EvaluatePairRisksAsync(
                new PairRiskEvaluationRequest("AAA", "BBB", BenchmarkSymbol: null, AsOfDate: new DateOnly(2025, 6, 30)));
            Assert.False(riskResp.LotSizing.PassedRoundingCheck);

            Assert.False(Directory.Exists(tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InvalidSymbols_RejectedBeforeIoAcrossScreenAndRiskEvaluation()
    {
        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase));
        var service = new PairTradingService(source);

        // Single-symbol invalid inputs in ScreenPairsAsync must still throw before any I/O.
        await Assert.ThrowsAsync<ArgumentException>(() => service.ScreenPairsAsync(
            new PairScreenRequest(ImmutableArray.Create("BAD__SYM"), AsOfDate: null)));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ScreenPairsAsync(
            new PairScreenRequest(ImmutableArray.Create("BAD SYM"), AsOfDate: null)));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ScreenPairsAsync(
            new PairScreenRequest(ImmutableArray.Create("BAD\tSYM"), AsOfDate: null)));

        // Invalid BenchmarkSymbol in EvaluatePairRisksAsync must throw before any I/O.
        await Assert.ThrowsAsync<ArgumentException>(() => service.EvaluatePairRisksAsync(
            new PairRiskEvaluationRequest("AAA", "BBB", BenchmarkSymbol: "IDX__1", AsOfDate: null)));
        await Assert.ThrowsAsync<ArgumentException>(() => service.EvaluatePairRisksAsync(
            new PairRiskEvaluationRequest("AAA", "BBB", BenchmarkSymbol: "IDX 1", AsOfDate: null)));
        await Assert.ThrowsAsync<ArgumentException>(() => service.EvaluatePairRisksAsync(
            new PairRiskEvaluationRequest("AAA", "BBB", BenchmarkSymbol: "IDX\n1", AsOfDate: null)));

        Assert.Equal(0, source.ReadCallCount);
    }

    [Fact]
    public async Task DefaultImmutableArrayFromBarSource_DoesNotThrowNullReferenceException()
    {
        var source = new DefaultArrayPairRawBarSource();
        var service = new PairTradingService(source);

        PairScreenResponse screenResp = await service.ScreenPairsAsync(
            new PairScreenRequest(ImmutableArray.Create("AAA", "BBB"), AsOfDate: new DateOnly(2025, 6, 30), RequireSameSector: false));
        Assert.Equal(0, screenResp.EvaluatedPairCount);

        PairSpreadAnalysisResponse spreadResp = await service.AnalyzePairSpreadAsync(
            new PairSpreadAnalysisRequest("AAA", "BBB", AsOfDate: new DateOnly(2025, 6, 30)));
        Assert.Equal(CointegrationGateClassification.InsufficientData, spreadResp.GateClassification);

        PairBacktestResponse backtestResp = await service.RunPairBacktestAsync(
            new PairBacktestRequest("AAA", "BBB", StartDate: null, EndDate: new DateOnly(2025, 6, 30)));
        Assert.Equal(0, backtestResp.TotalTrades);

        PairRiskEvaluationResponse riskResp = await service.EvaluatePairRisksAsync(
            new PairRiskEvaluationRequest("AAA", "BBB", BenchmarkSymbol: "BENCH", AsOfDate: new DateOnly(2025, 6, 30)));
        Assert.False(riskResp.LotSizing.PassedRoundingCheck);
    }

    [Fact]
    public async Task BacktestAndRiskEvaluation_HandleStrictPriceBasisNonPositivePricesAndBadBenchmarkWithoutCrashing()
    {
        DateOnly start = new(2025, 1, 2);
        ImmutableArray<PairRawBar> noCaBarsY = BuildBarsWithoutCorporateActions(start, count: 160, basePrice: 100m);
        ImmutableArray<PairRawBar> noCaBarsX = BuildBarsWithoutCorporateActions(start, count: 160, basePrice: 80m);
        ImmutableArray<PairRawBar> badPriceBars = ImmutableArray.Create(
            new PairRawBar(start, 100m, 101m, 99m, 0m, 1000L, 0m, 0m));

        (ImmutableArray<PairRawBar> validY, ImmutableArray<PairRawBar> validX, _) = BuildPairWithBenchmark(totalBars: 140);

        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["NOCA_Y"] = noCaBarsY,
            ["NOCA_X"] = noCaBarsX,
            ["BAD_P"] = badPriceBars,
            ["VALID_Y"] = validY,
            ["VALID_X"] = validX,
        });

        var service = new PairTradingService(source);

        // StrictPriceBasis=true with missing CA metadata in RunPairBacktestAsync returns Unassessed + warnings.
        PairBacktestResponse strictBt = await service.RunPairBacktestAsync(new PairBacktestRequest(
            SymbolY: "NOCA_Y",
            SymbolX: "NOCA_X",
            StartDate: null,
            EndDate: null,
            StrictPriceBasis: true));
        Assert.Equal(0, strictBt.TotalTrades);
        Assert.Equal(HonestValueStatus.Unassessed, strictBt.NetTotalPnl.Status);
        Assert.Contains(PairTradingService.StrictPriceBasisUnavailableReason, strictBt.Warnings);
        Assert.Contains(PairTradingService.StatisticalConvergenceWarning, strictBt.Warnings);
        Assert.Contains(PairTradingService.DividendAdjustmentLookaheadWarning, strictBt.Warnings);
        Assert.Contains(PairTradingService.SurvivorshipBiasWarning, strictBt.Warnings);

        // Non-positive price in RunPairBacktestAsync returns Unassessed without crashing.
        PairBacktestResponse badPriceBt = await service.RunPairBacktestAsync(new PairBacktestRequest(
            SymbolY: "BAD_P",
            SymbolX: "VALID_X",
            StartDate: null,
            EndDate: null));
        Assert.Equal(0, badPriceBt.TotalTrades);
        Assert.Contains(PairTradingService.NonPositivePriceReason, badPriceBt.Warnings);

        // StrictPriceBasis=true with missing CA metadata in EvaluatePairRisksAsync returns Unassessed + warnings.
        PairRiskEvaluationResponse strictRisk = await service.EvaluatePairRisksAsync(new PairRiskEvaluationRequest(
            SymbolY: "NOCA_Y",
            SymbolX: "NOCA_X",
            BenchmarkSymbol: null,
            AsOfDate: null,
            LookbackDays: 120,
            StrictPriceBasis: true));
        Assert.False(strictRisk.LotSizing.PassedRoundingCheck);
        Assert.Contains(PairTradingService.StrictPriceBasisUnavailableReason, strictRisk.Warnings);
        Assert.Contains(PairTradingService.StatisticalConvergenceWarning, strictRisk.Warnings);
        Assert.Contains(PairTradingService.DividendAdjustmentLookaheadWarning, strictRisk.Warnings);

        // Invalid benchmark in EvaluatePairRisksAsync degrades gracefully without crashing the valid pair.
        PairRiskEvaluationResponse badBenchRisk = await service.EvaluatePairRisksAsync(new PairRiskEvaluationRequest(
            SymbolY: "VALID_Y",
            SymbolX: "VALID_X",
            BenchmarkSymbol: "BAD_P",
            AsOfDate: validY[^1].TradingDate,
            LookbackDays: 120,
            MarketProfileId: "US"));
        Assert.True(badBenchRisk.LotSizing.PassedRoundingCheck);
        Assert.False(badBenchRisk.BetaY.HasValue);
        Assert.Contains(PairTradingService.BenchmarkDataUnacquiredWarning, badBenchRisk.Warnings);
        Assert.Contains(PairTradingService.NonPositivePriceReason, badBenchRisk.Warnings);
    }

    [Fact]
    public async Task MarketMetadataReadFailure_RecordsWarningWithoutCrashing()
    {
        ReferenceFixture fixture = LoadReferenceFixture();
        ImmutableArray<PairRawBar> barsA = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceA);
        ImmutableArray<PairRawBar> barsB = BuildRawBarsFromPrices(fixture.TradingDates, fixture.PriceB);

        var source = new InMemoryPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = barsA,
            ["BBB"] = barsB,
        });
        var failingMetadata = new FailingReadOnlyMarketDataSource();
        var service = new PairTradingService(source, failingMetadata);

        PairScreenResponse screenResp = await service.ScreenPairsAsync(new PairScreenRequest(
            Symbols: ImmutableArray.Create("AAA", "BBB"),
            AsOfDate: null,
            RequireSameSector: false));
        Assert.Contains(PairTradingService.MarketMetadataReadFailedWarning, screenResp.Warnings);

        PairSpreadAnalysisResponse spreadResp = await service.AnalyzePairSpreadAsync(
            new PairSpreadAnalysisRequest("AAA", "BBB", AsOfDate: null));
        Assert.Contains(PairTradingService.MarketMetadataReadFailedWarning, spreadResp.Warnings);
    }

    [Fact]
    public async Task ReadOnlyStockAnalyzerGateway_NullServiceThrowsNotSupportedAndNullRequestThrowsArgumentNull()
    {
        var gatewayWithoutPairService = new ReadOnlyStockAnalyzerGateway(
            Mock.Of<IReadOnlyMarketDataSource>(),
            Mock.Of<IDataService>(),
            Mock.Of<IAnalysisPipelineService>(),
            Mock.Of<IScreenerService>(),
            Mock.Of<IReadOnlyTemplateSource>(),
            Mock.Of<IScreenerTemplateEvaluator>(),
            Mock.Of<IBacktestRunPreparationService>(),
            Mock.Of<IBacktestEvaluationService>(),
            Mock.Of<IChartSeriesCalculationService>(),
            pairTradingService: null);

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            gatewayWithoutPairService.RunPairScreeningAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            gatewayWithoutPairService.CalculatePairSpreadAnalysisAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            gatewayWithoutPairService.RunPairBacktestAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            gatewayWithoutPairService.EvaluatePairRisksAsync(null!));

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            gatewayWithoutPairService.RunPairScreeningAsync(
                new PairScreenRequest(ImmutableArray.Create("AAA", "BBB"), AsOfDate: null)));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            gatewayWithoutPairService.CalculatePairSpreadAnalysisAsync(
                new PairSpreadAnalysisRequest("AAA", "BBB", AsOfDate: null)));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            gatewayWithoutPairService.RunPairBacktestAsync(
                new PairBacktestRequest("AAA", "BBB", StartDate: null, EndDate: null)));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            gatewayWithoutPairService.EvaluatePairRisksAsync(
                new PairRiskEvaluationRequest("AAA", "BBB", BenchmarkSymbol: null, AsOfDate: null)));
    }

    private static ReferenceFixture LoadReferenceFixture()
    {
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "Assets",
            "PairTrading",
            "reference_fixture_seed2026_t252.json");

        Assert.True(File.Exists(path), $"Reference fixture not found at '{path}'.");
        string json = File.ReadAllText(path);
        ReferenceFixture? fixture = JsonSerializer.Deserialize<ReferenceFixture>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(fixture);
        return fixture!;
    }

    private static ImmutableArray<PairRawBar> BuildRawBarsFromPrices(
        IReadOnlyList<string> dates,
        IReadOnlyList<double> prices)
    {
        var builder = ImmutableArray.CreateBuilder<PairRawBar>(dates.Count);
        for (int i = 0; i < dates.Count; i++)
        {
            DateOnly date = DateOnly.ParseExact(dates[i], "yyyy-MM-dd", CultureInfo.InvariantCulture);
            decimal close = Math.Round((decimal)prices[i], 4);
            builder.Add(new PairRawBar(
                TradingDate: date,
                RawOpen: close,
                RawHigh: close,
                RawLow: close,
                RawClose: close,
                Volume: 100_000L,
                SplitFactor: 0m,
                RawDividend: 0m));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<PairRawBar> BuildDeterministicRandomWalkBars(
        IReadOnlyList<string> dates,
        int seed,
        double startPrice)
    {
        var rng = new Random(seed);
        var builder = ImmutableArray.CreateBuilder<PairRawBar>(dates.Count);
        double logPrice = Math.Log(startPrice);

        for (int i = 0; i < dates.Count; i++)
        {
            DateOnly date = DateOnly.ParseExact(dates[i], "yyyy-MM-dd", CultureInfo.InvariantCulture);
            double step = (rng.NextDouble() - 0.5) * 0.04;
            logPrice += step;
            decimal close = Math.Round((decimal)Math.Exp(logPrice), 4);
            builder.Add(new PairRawBar(
                TradingDate: date,
                RawOpen: close,
                RawHigh: close,
                RawLow: close,
                RawClose: close,
                Volume: 50_000L,
                SplitFactor: 0m,
                RawDividend: 0m));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<PairRawBar> BuildConstantBars(DateOnly startDate, int count, decimal price)
    {
        var builder = ImmutableArray.CreateBuilder<PairRawBar>(count);
        DateOnly current = startDate;
        while (builder.Count < count)
        {
            if (current.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            {
                builder.Add(new PairRawBar(current, price, price, price, price, 10_000L, 0m, 0m));
            }

            current = current.AddDays(1);
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<PairRawBar> BuildBarsWithoutCorporateActions(DateOnly startDate, int count, decimal basePrice)
    {
        var builder = ImmutableArray.CreateBuilder<PairRawBar>(count);
        DateOnly current = startDate;
        int idx = 0;
        while (builder.Count < count)
        {
            if (current.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            {
                decimal close = basePrice + (idx * 0.1m);
                builder.Add(new PairRawBar(current, close, close, close, close, 10_000L, null, null));
                idx++;
            }

            current = current.AddDays(1);
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<PairRawBar> MutateBarsAfterDate(
        ImmutableArray<PairRawBar> bars,
        DateOnly cutDate,
        decimal multiplier)
    {
        var builder = ImmutableArray.CreateBuilder<PairRawBar>(bars.Length);
        for (int i = 0; i < bars.Length; i++)
        {
            PairRawBar bar = bars[i];
            if (bar.TradingDate > cutDate)
            {
                decimal close = Math.Max(0.01m, Math.Round(bar.RawClose * multiplier, 4));
                builder.Add(bar with { RawOpen = close, RawHigh = close, RawLow = close, RawClose = close });
            }
            else
            {
                builder.Add(bar);
            }
        }

        return builder.ToImmutable();
    }

    private static (ImmutableArray<PairRawBar> BarsY, ImmutableArray<PairRawBar> BarsX) BuildMeanRevertingBacktestPair(int totalBars)
    {
        var rng = new Random(202606);
        var builderY = ImmutableArray.CreateBuilder<PairRawBar>(totalBars);
        var builderX = ImmutableArray.CreateBuilder<PairRawBar>(totalBars);

        DateOnly current = new(2024, 1, 2);
        double logX = Math.Log(100.0);
        double spread = 0.0;
        int generated = 0;

        while (generated < totalBars)
        {
            if (current.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            {
                double u1 = Math.Max(1e-12, rng.NextDouble());
                double u2 = rng.NextDouble();
                double z1 = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
                double z2 = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);

                logX += 0.01 * z1;
                double shock = generated % 25 == 10 ? 0.09 : (generated % 25 == 20 ? -0.09 : 0.0);
                spread = (0.72 * spread) + (0.008 * z2) + shock;
                double logY = 0.1 + (1.1 * logX) + spread;

                decimal px = Math.Round((decimal)Math.Exp(logX), 4);
                decimal py = Math.Round((decimal)Math.Exp(logY), 4);

                builderX.Add(new PairRawBar(current, px, px, px, px, 100_000L, 0m, 0m));
                builderY.Add(new PairRawBar(current, py, py, py, py, 100_000L, 0m, 0m));
                generated++;
            }

            current = current.AddDays(1);
        }

        return (builderY.ToImmutable(), builderX.ToImmutable());
    }

    private static (ImmutableArray<PairRawBar> BarsY, ImmutableArray<PairRawBar> BarsX, ImmutableArray<PairRawBar> BarsBench)
        BuildPairWithBenchmark(int totalBars)
    {
        var rng = new Random(424242);
        var builderY = ImmutableArray.CreateBuilder<PairRawBar>(totalBars);
        var builderX = ImmutableArray.CreateBuilder<PairRawBar>(totalBars);
        var builderB = ImmutableArray.CreateBuilder<PairRawBar>(totalBars);

        DateOnly current = new(2025, 1, 2);
        double logB = Math.Log(500.0);
        double logX = Math.Log(100.0);
        double logY = Math.Log(120.0);
        int generated = 0;

        while (generated < totalBars)
        {
            if (current.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            {
                double rB = (rng.NextDouble() - 0.5) * 0.03;
                double epsX = (rng.NextDouble() - 0.5) * 0.005;
                double epsY = (rng.NextDouble() - 0.5) * 0.005;

                logB += rB;
                logX += (1.0 * rB) + epsX;
                logY += (1.2 * rB) + epsY;

                decimal pb = Math.Round((decimal)Math.Exp(logB), 4);
                decimal px = Math.Round((decimal)Math.Exp(logX), 4);
                decimal py = Math.Round((decimal)Math.Exp(logY), 4);

                builderB.Add(new PairRawBar(current, pb, pb, pb, pb, 500_000L, 0m, 0m));
                builderX.Add(new PairRawBar(current, px, px, px, px, 100_000L, 0m, 0m));
                builderY.Add(new PairRawBar(current, py, py, py, py, 100_000L, 0m, 0m));
                generated++;
            }

            current = current.AddDays(1);
        }

        return (builderY.ToImmutable(), builderX.ToImmutable(), builderB.ToImmutable());
    }

    private sealed class InMemoryPairRawBarSource : IPairRawBarSource
    {
        private readonly Dictionary<string, ImmutableArray<PairRawBar>> _bars;
        private readonly bool _ignoreDateBounds;

        public InMemoryPairRawBarSource(
            Dictionary<string, ImmutableArray<PairRawBar>> bars,
            bool ignoreDateBounds = false)
        {
            _bars = bars;
            _ignoreDateBounds = ignoreDateBounds;
        }

        public List<DateOnly?> RecordedEndDates { get; } = new();

        public int ReadCallCount => RecordedEndDates.Count;

        public Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
            string symbol,
            DateOnly? startDate = null,
            DateOnly? endDate = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RecordedEndDates.Add(endDate);

            if (!_bars.TryGetValue(symbol, out ImmutableArray<PairRawBar> allBars))
            {
                return Task.FromResult(ImmutableArray<PairRawBar>.Empty);
            }

            if (_ignoreDateBounds || (!startDate.HasValue && !endDate.HasValue))
            {
                return Task.FromResult(allBars);
            }

            var filtered = ImmutableArray.CreateBuilder<PairRawBar>();
            for (int i = 0; i < allBars.Length; i++)
            {
                PairRawBar bar = allBars[i];
                if (startDate.HasValue && bar.TradingDate < startDate.Value)
                {
                    continue;
                }

                if (endDate.HasValue && bar.TradingDate > endDate.Value)
                {
                    continue;
                }

                filtered.Add(bar);
            }

            return Task.FromResult(filtered.ToImmutable());
        }
    }

    private sealed class DefaultArrayPairRawBarSource : IPairRawBarSource
    {
        public Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
            string symbol,
            DateOnly? startDate = null,
            DateOnly? endDate = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(default(ImmutableArray<PairRawBar>));
    }

    private sealed class InMemoryReadOnlyMarketDataSource : IReadOnlyMarketDataSource
    {
        private readonly Dictionary<string, TickerMetadata> _metadata;

        public InMemoryReadOnlyMarketDataSource(Dictionary<string, TickerMetadata> metadata)
        {
            _metadata = metadata;
        }

        public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(_metadata.Keys.ToList());

        public Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult(_metadata.TryGetValue(canonicalSymbol, out TickerMetadata meta) ? (TickerMetadata?)meta : null);

        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<DateTimeOffset?>(null);
    }

    private sealed class FailingReadOnlyMarketDataSource : IReadOnlyMarketDataSource
    {
        public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => throw new DataUnavailableException("Simulated metadata read failure.");

        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<DateTimeOffset?>(null);
    }

    private sealed class StubServiceProvider : IServiceProvider
    {
        private readonly Dictionary<Type, object> _services = new();

        public void Register<T>(T instance) where T : notnull
            => _services[typeof(T)] = instance;

        public object? GetService(Type serviceType)
            => _services.TryGetValue(serviceType, out object? instance) ? instance : null;
    }

    private sealed record ReferenceFixture(
        string Description,
        int Seed,
        int SampleSize,
        List<string> TradingDates,
        List<double> LogPriceA,
        List<double> LogPriceB,
        List<double> PriceA,
        List<double> PriceB,
        ReferenceGolden Golden);

    private sealed record ReferenceGolden(
        double OlsAlpha,
        double OlsBeta,
        double EgTStat,
        double EgPValue,
        double KpssStat,
        double KpssPValue,
        int KpssLags,
        bool KpssTruncated,
        int JohansenRank95,
        double JohansenTraceRank0,
        double JohansenMaxEigenRank0,
        double JohansenRank1TraceStat,
        double JohansenRank1MaxEigenStat,
        double JohansenHedgeRatio,
        double OuPhi,
        double OuHalfLifeTradingDays,
        double CusumStat,
        double CusumPValue);
}

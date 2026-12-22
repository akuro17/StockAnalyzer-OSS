#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairPhase2MultivariateTests
{
    [Fact]
    public async Task Johansen_CointegratedThreeAssetBasket_DetectsRankAndReadsEachSymbolOnce()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 260);
        (double[] pA, double[] pB, double[] pC) = BuildCointegratedThreeAssetPrices(dates.Length, seed: 42);

        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRawBars(dates, pA),
            ["BBB"] = BuildRawBars(dates, pB),
            ["CCC"] = BuildRawBars(dates, pC),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC");
        var service = new PairTradingService(source, marketData);

        MultivariateStatArbResponse response = await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.Johansen,
            Symbols = ImmutableArray.Create("AAA", "BBB", "CCC"),
            LookbackDays = 252,
            JohansenDetOrder = 0,
            JohansenArDiffLags = 1,
        });

        Assert.Equal(MultivariateStatArbMode.Johansen, response.Mode);
        Assert.Equal("USD", response.Currency);
        Assert.Equal(252, response.CommonObservationCount);
        Assert.Equal(dates[^1], response.AsOfDate);
        Assert.NotNull(response.Johansen);
        Assert.Null(response.Pca);
        Assert.Null(response.FactorResidual);
        Assert.Null(response.PortfolioNetting);

        MultivariateJohansenResult johansen = response.Johansen!;
        Assert.Equal(3, johansen.AssetCount);
        Assert.True(johansen.TraceRank95.HasValue);
        Assert.True(johansen.MaxEigenRank95.HasValue);
        Assert.True(johansen.ConsensusRank95.HasValue);
        Assert.True(johansen.ConsensusRank95.Value >= 1);
        Assert.Equal(3, johansen.EigenResults.Length);

        Assert.Equal(1, source.GetReadCount("AAA"));
        Assert.Equal(1, source.GetReadCount("BBB"));
        Assert.Equal(1, source.GetReadCount("CCC"));
    }

    [Fact]
    public async Task PcaEigenportfolio_FourAssets_ReturnsNormalizedComponentsAndExplainedVariance()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 180);
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRandomWalkBars(dates, seed: 101, startPrice: 100.0),
            ["BBB"] = BuildRandomWalkBars(dates, seed: 202, startPrice: 120.0),
            ["CCC"] = BuildRandomWalkBars(dates, seed: 303, startPrice: 80.0),
            ["DDD"] = BuildRandomWalkBars(dates, seed: 404, startPrice: 150.0),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC", "DDD");
        var service = new PairTradingService(source, marketData);

        MultivariateStatArbResponse response = await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.PcaEigenportfolio,
            Symbols = ImmutableArray.Create("AAA", "BBB", "CCC", "DDD"),
            LookbackDays = 180,
            PcaMode = PcaMatrixMode.Correlation,
            PcaTopComponents = 2,
        });

        Assert.Equal(MultivariateStatArbMode.PcaEigenportfolio, response.Mode);
        Assert.NotNull(response.Pca);
        Assert.Null(response.Johansen);

        PcaEigenportfolioResult pca = response.Pca!;
        Assert.Equal(4, pca.AssetCount);
        Assert.Equal(179, pca.ReturnObservationCount);
        Assert.Equal(2, pca.Components.Length);
        Assert.True(pca.TotalVariance.HasValue);
        Assert.InRange(pca.AllExplainedVarianceRatios.Sum(), 0.999, 1.001);

        foreach (PcaComponentResult comp in pca.Components)
        {
            double l1Norm = comp.PortfolioWeightsL1.Sum(Math.Abs);
            Assert.InRange(l1Norm, 0.999999, 1.000001);
            for (int i = 0; i < comp.RawEigenvectorL2.Length; i++)
            {
                if (comp.RawEigenvectorL2[i] != 0.0)
                {
                    Assert.Equal(Math.Sign(comp.RawEigenvectorL2[i]), Math.Sign(comp.PortfolioWeightsL1[i]));
                }
            }
        }
    }

    [Fact]
    public async Task FactorResidualRegression_TwoFactors_ComputesBetasAndOuDiagnosticsWithSingleReadPerSymbol()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 200);
        double[] spy = BuildRandomWalkPrices(dates.Length, seed: 11, startPrice: 400.0);
        double[] qqq = BuildRandomWalkPrices(dates.Length, seed: 22, startPrice: 350.0);
        double[] a = BuildFactorDrivenMeanRevertingPrices(spy, qqq, beta1: 0.8, beta2: 0.3, seed: 33);
        double[] b = BuildFactorDrivenMeanRevertingPrices(spy, qqq, beta1: 0.5, beta2: 0.6, seed: 44);
        double[] c = BuildFactorDrivenMeanRevertingPrices(spy, qqq, beta1: 1.0, beta2: 0.1, seed: 55);

        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRawBars(dates, a),
            ["BBB"] = BuildRawBars(dates, b),
            ["CCC"] = BuildRawBars(dates, c),
            ["SPY"] = BuildRawBars(dates, spy),
            ["QQQ"] = BuildRawBars(dates, qqq),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC", "SPY", "QQQ");
        var service = new PairTradingService(source, marketData);

        MultivariateStatArbResponse response = await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.FactorResidualRegression,
            Symbols = ImmutableArray.Create("AAA", "BBB", "CCC"),
            FactorSymbols = ImmutableArray.Create("SPY", "QQQ"),
            LookbackDays = 200,
        });

        Assert.Equal(MultivariateStatArbMode.FactorResidualRegression, response.Mode);
        Assert.NotNull(response.FactorResidual);

        FactorResidualRegressionResult fr = response.FactorResidual!;
        Assert.Equal(3, fr.AssetResults.Length);
        Assert.Equal(2, fr.FactorSymbols.Length);
        Assert.Equal(199, fr.ReturnObservationCount);

        foreach (FactorResidualAssetResult asset in fr.AssetResults)
        {
            Assert.Equal(2, asset.FactorBetas.Length);
            Assert.True(asset.ConditionNumber.HasValue);
            Assert.True(asset.Alpha.HasValue);
            Assert.True(asset.ResidualStdDev.HasValue);
            Assert.NotNull(asset.OuDiagnostics);
        }

        Assert.Equal(1, source.GetReadCount("AAA"));
        Assert.Equal(1, source.GetReadCount("BBB"));
        Assert.Equal(1, source.GetReadCount("CCC"));
        Assert.Equal(1, source.GetReadCount("SPY"));
        Assert.Equal(1, source.GetReadCount("QQQ"));
    }

    [Fact]
    public async Task PortfolioNetting_OffsettingSharedLeg_CompressesNetNotionalSavesBorrowAndReadsSharedSymbolOnce()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 220);
        (double[] pA, double[] pB, double[] pC) = BuildOffsettingSharedLegPrices(dates.Length);

        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRawBars(dates, pA),
            ["BBB"] = BuildRawBars(dates, pB),
            ["CCC"] = BuildRawBars(dates, pC),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC");
        var service = new PairTradingService(source, marketData);

        MultivariateStatArbResponse response = await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.PortfolioNetting,
            NettingPairs = ImmutableArray.Create(
                new NettingPairLegSpec("AAA", "BBB", 100_000m),
                new NettingPairLegSpec("BBB", "CCC", 100_000m)),
            LookbackDays = 60,
            ZScoreWindow = 20,
            EntryZ = 1.5,
            ExitZ = 0.2,
            StopZ = 6.0,
            AnnualBorrowRatePercent = 3.0,
            MarginRateRatio = 0.30,
        });

        Assert.Equal(MultivariateStatArbMode.PortfolioNetting, response.Mode);
        Assert.NotNull(response.PortfolioNetting);

        PortfolioNettingResult netting = response.PortfolioNetting!;
        Assert.True(netting.IsPostHocEstimateOnly);
        Assert.Equal(2, netting.PairCount);
        Assert.Contains(MultivariateStatArbService.PostHocNettingEstimateWarning, netting.Warnings);
        Assert.True(netting.AverageGrossNotional.HasValue);
        Assert.True(netting.AverageNetNotional.HasValue);
        Assert.True(netting.AverageGrossNotional.Value > 0m);
        Assert.True(netting.AverageNetNotional.Value < netting.AverageGrossNotional.Value);
        Assert.True(netting.GrossToNetCompressionRatio.HasValue);
        Assert.InRange(netting.GrossToNetCompressionRatio.Value!.Value, 0.01, 0.99);
        Assert.True(netting.Margin30PercentCompressionRatio.HasValue);
        Assert.InRange(netting.Margin30PercentCompressionRatio.Value!.Value, 0.01, 0.99);
        Assert.Equal(HonestValueStatus.Parameterized, netting.StandaloneTotalBorrowCost.Status);
        Assert.Equal(HonestValueStatus.Parameterized, netting.NettedTotalBorrowCost.Status);
        Assert.Equal(HonestValueStatus.Parameterized, netting.EstimatedBorrowCostSavings.Status);
        Assert.True(netting.StandaloneTotalBorrowCost.HasValue);
        Assert.True(netting.NettedTotalBorrowCost.HasValue);
        Assert.True(netting.EstimatedBorrowCostSavings.HasValue);
        Assert.True(netting.EstimatedBorrowCostSavings.Value > 0m);

        Assert.Equal(1, source.GetReadCount("AAA"));
        Assert.Equal(1, source.GetReadCount("BBB"));
        Assert.Equal(1, source.GetReadCount("CCC"));
    }

    [Fact]
    public async Task MultivariateNonStrictWithEndDate_QueriesPostDateSplitMultiplierOncePerUniqueSymbol()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 180);
        DateOnly cutoff = dates[150];
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRandomWalkBars(dates, seed: 111, startPrice: 100.0),
            ["BBB"] = BuildRandomWalkBars(dates, seed: 222, startPrice: 120.0),
            ["CCC"] = BuildRandomWalkBars(dates, seed: 333, startPrice: 80.0),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC");
        var service = new PairTradingService(source, marketData);

        await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.PcaEigenportfolio,
            Symbols = ImmutableArray.Create("AAA", "BBB", "CCC"),
            LookbackDays = 100,
            EndDate = cutoff,
            StrictPriceBasis = false,
        });

        Assert.Equal(1, source.GetPostDateSplitCount("AAA"));
        Assert.Equal(1, source.GetPostDateSplitCount("BBB"));
        Assert.Equal(1, source.GetPostDateSplitCount("CCC"));
        Assert.Equal(cutoff, source.GetLastSplitAfterDate("AAA"));

        await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.PortfolioNetting,
            NettingPairs = ImmutableArray.Create(
                new NettingPairLegSpec("AAA", "BBB", 100_000m),
                new NettingPairLegSpec("BBB", "CCC", 100_000m)),
            LookbackDays = 60,
            EndDate = cutoff,
            StrictPriceBasis = false,
        });

        Assert.Equal(2, source.GetPostDateSplitCount("AAA"));
        Assert.Equal(2, source.GetPostDateSplitCount("BBB"));
        Assert.Equal(2, source.GetPostDateSplitCount("CCC"));

        await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.PcaEigenportfolio,
            Symbols = ImmutableArray.Create("AAA", "BBB", "CCC"),
            LookbackDays = 100,
            EndDate = null,
            StrictPriceBasis = false,
        });

        Assert.Equal(2, source.GetPostDateSplitCount("AAA"));
        Assert.Equal(2, source.GetPostDateSplitCount("BBB"));
        Assert.Equal(2, source.GetPostDateSplitCount("CCC"));
    }

    [Fact]
    public async Task MultivariateNonStrictWithEndDate_InvalidSplitMultiplier_PropagatesInvalidOperationException()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 180);
        DateOnly cutoff = dates[150];
        var source = new CountingPairRawBarSource(
            new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
            {
                ["AAA"] = BuildRandomWalkBars(dates, seed: 444, startPrice: 100.0),
                ["BBB"] = BuildRandomWalkBars(dates, seed: 555, startPrice: 120.0),
                ["CCC"] = BuildRandomWalkBars(dates, seed: 666, startPrice: 80.0),
            },
            splitMultiplierOverride: () => throw new InvalidOperationException("INVALID_SPLIT_FACTOR"));
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC");
        var service = new PairTradingService(source, marketData);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
            {
                Mode = MultivariateStatArbMode.PcaEigenportfolio,
                Symbols = ImmutableArray.Create("AAA", "BBB", "CCC"),
                LookbackDays = 100,
                EndDate = cutoff,
                StrictPriceBasis = false,
            }));
    }

    [Fact]
    public async Task PortfolioNetting_SubDecimalMarginRate_ReturnsUnassessedMarginCompression()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 220);
        (double[] pA, double[] pB, double[] pC) = BuildOffsettingSharedLegPrices(dates.Length);

        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRawBars(dates, pA),
            ["BBB"] = BuildRawBars(dates, pB),
            ["CCC"] = BuildRawBars(dates, pC),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC");
        var service = new PairTradingService(source, marketData);

        MultivariateStatArbResponse response = await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.PortfolioNetting,
            NettingPairs = ImmutableArray.Create(
                new NettingPairLegSpec("AAA", "BBB", 100_000m),
                new NettingPairLegSpec("BBB", "CCC", 100_000m)),
            LookbackDays = 60,
            ZScoreWindow = 20,
            EntryZ = 1.5,
            ExitZ = 0.2,
            StopZ = 6.0,
            MarginRateRatio = 1e-30,
        });

        Assert.NotNull(response.PortfolioNetting);
        Assert.True(response.PortfolioNetting!.GrossToNetCompressionRatio.HasValue);
        Assert.Equal(HonestValueStatus.Unassessed, response.PortfolioNetting.Margin30PercentCompressionRatio.Status);
        Assert.Equal(PairTradingReasonCodes.NonFiniteInput, response.PortfolioNetting.Margin30PercentCompressionRatio.Reason);
    }

    [Fact]
    public async Task PortfolioNetting_NoActivePositions_ReturnsUnassessedNoActivePositionsGuard()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 120);
        double[] flat = Enumerable.Repeat(100.0, dates.Length).ToArray();

        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRawBars(dates, flat),
            ["BBB"] = BuildRawBars(dates, flat),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB");
        var service = new PairTradingService(source, marketData);

        MultivariateStatArbResponse response = await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.PortfolioNetting,
            NettingPairs = ImmutableArray.Create(new NettingPairLegSpec("AAA", "BBB", 100_000m)),
            LookbackDays = 40,
            ZScoreWindow = 20,
        });

        Assert.NotNull(response.PortfolioNetting);
        PortfolioNettingResult netting = response.PortfolioNetting!;
        Assert.True(netting.IsPostHocEstimateOnly);
        Assert.True(netting.AverageGrossNotional.HasValue);
        Assert.Equal(0m, netting.AverageGrossNotional.Value);
        Assert.Equal(HonestValueStatus.Unassessed, netting.GrossToNetCompressionRatio.Status);
        Assert.Equal(PairTradingReasonCodes.NoActivePositions, netting.GrossToNetCompressionRatio.Reason);
        Assert.Equal(HonestValueStatus.Unassessed, netting.Margin30PercentCompressionRatio.Status);
        Assert.Equal(PairTradingReasonCodes.NoActivePositions, netting.Margin30PercentCompressionRatio.Reason);
    }

    [Fact]
    public async Task PortfolioNetting_DuplicateOrReversedPairs_ThrowsArgumentException()
    {
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase));
        var service = new PairTradingService(source);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
            {
                Mode = MultivariateStatArbMode.PortfolioNetting,
                NettingPairs = ImmutableArray.Create(
                    new NettingPairLegSpec("AAA", "BBB", 100_000m),
                    new NettingPairLegSpec("BBB", "AAA", 100_000m)),
                LookbackDays = 60,
            }));
    }

    [Fact]
    public async Task PortfolioNetting_LookbackBelowMinimum_ThrowsArgumentOutOfRangeException()
    {
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase));
        var service = new PairTradingService(source);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
            {
                Mode = MultivariateStatArbMode.PortfolioNetting,
                NettingPairs = ImmutableArray.Create(new NettingPairLegSpec("AAA", "BBB", 100_000m)),
                LookbackDays = PairTradingDefaults.MinEngleGrangerSampleSize - 1,
            }));
    }

    [Fact]
    public async Task SingleCurrencyMismatch_ThrowsArgumentExceptionWithCurrencyMismatchReason()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 120);
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRandomWalkBars(dates, seed: 1, startPrice: 100.0),
            ["BBB"] = BuildRandomWalkBars(dates, seed: 2, startPrice: 100.0),
            ["7203-T"] = BuildRandomWalkBars(dates, seed: 3, startPrice: 2500.0),
        });
        var marketData = new InMemoryReadOnlyMarketDataSource(new Dictionary<string, TickerMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = new TickerMetadata("AAA", "AAA Corp", "US", "Tech", "Software", "USD"),
            ["BBB"] = new TickerMetadata("BBB", "BBB Corp", "US", "Tech", "Software", "USD"),
            ["7203-T"] = new TickerMetadata("7203-T", "Toyota", "JP", "Auto", "OEM", "JPY"),
        });
        var service = new PairTradingService(source, marketData);

        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
            {
                Mode = MultivariateStatArbMode.Johansen,
                Symbols = ImmutableArray.Create("AAA", "BBB", "7203.T"),
            }));

        Assert.Contains(PairTradingService.CurrencyMismatchReason, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Johansen_ExceedingDefaultAssetCap_ThrowsArgumentOutOfRangeException()
    {
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase));
        var service = new PairTradingService(source);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
            {
                Mode = MultivariateStatArbMode.Johansen,
                Symbols = ImmutableArray.Create("A1", "A2", "A3", "A4", "A5", "A6"),
            }));
    }

    [Fact]
    public async Task PortfolioNetting_ExceedingMax20Pairs_ThrowsArgumentOutOfRangeException()
    {
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase));
        var service = new PairTradingService(source);

        ImmutableArray<NettingPairLegSpec>.Builder pairs = ImmutableArray.CreateBuilder<NettingPairLegSpec>(21);
        for (int i = 0; i < 21; i++)
        {
            pairs.Add(new NettingPairLegSpec(
                string.Format(CultureInfo.InvariantCulture, "Y{0}", i),
                string.Format(CultureInfo.InvariantCulture, "X{0}", i),
                50_000m));
        }

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
            {
                Mode = MultivariateStatArbMode.PortfolioNetting,
                NettingPairs = pairs.ToImmutable(),
            }));
    }

    [Fact]
    public async Task CommonCalendar_InsufficientObservations_ReturnsUnassessedJohansen()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 8);
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRandomWalkBars(dates, seed: 10, startPrice: 100.0),
            ["BBB"] = BuildRandomWalkBars(dates, seed: 20, startPrice: 100.0),
            ["CCC"] = BuildRandomWalkBars(dates, seed: 30, startPrice: 100.0),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC");
        var service = new PairTradingService(source, marketData);

        MultivariateStatArbResponse response = await service.RunMultivariateStatArbAsync(new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.Johansen,
            Symbols = ImmutableArray.Create("AAA", "BBB", "CCC"),
        });

        Assert.Equal(8, response.CommonObservationCount);
        Assert.NotNull(response.Johansen);
        Assert.Equal(HonestValueStatus.Unassessed, response.Johansen!.TraceRank95.Status);
        Assert.Equal(HonestValueStatus.Unassessed, response.Johansen!.ConsensusRank95.Status);
    }

    [Fact]
    public async Task PairTradingService_ThreeArgConstructorDelegatesMultivariateStatArb()
    {
        DateOnly[] dates = BuildBusinessDates(new DateOnly(2024, 1, 2), 120);
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = BuildRandomWalkBars(dates, seed: 5, startPrice: 100.0),
            ["BBB"] = BuildRandomWalkBars(dates, seed: 6, startPrice: 100.0),
            ["CCC"] = BuildRandomWalkBars(dates, seed: 7, startPrice: 100.0),
        });
        var marketData = BuildUsdMarketData("AAA", "BBB", "CCC");
        var service = new PairTradingService(source, marketData);

        var request = new MultivariateStatArbRequest
        {
            Mode = MultivariateStatArbMode.PcaEigenportfolio,
            Symbols = ImmutableArray.Create("AAA", "BBB", "CCC"),
            LookbackDays = 120,
        };

        MultivariateStatArbResponse response = await service.RunMultivariateStatArbAsync(request);
        Assert.NotNull(response.Pca);
        Assert.Equal(3, response.Pca!.AssetCount);
    }

    [Fact]
    public async Task RunMultivariateStatArbAsync_CancelledToken_ThrowsOperationCanceledException()
    {
        var source = new CountingPairRawBarSource(new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.OrdinalIgnoreCase));
        var service = new PairTradingService(source);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.RunMultivariateStatArbAsync(
                new MultivariateStatArbRequest
                {
                    Mode = MultivariateStatArbMode.Johansen,
                    Symbols = ImmutableArray.Create("AAA", "BBB"),
                },
                cts.Token));
    }

    private static DateOnly[] BuildBusinessDates(DateOnly start, int count)
    {
        var dates = new DateOnly[count];
        DateOnly current = start;
        int idx = 0;
        while (idx < count)
        {
            if (current.DayOfWeek != DayOfWeek.Saturday && current.DayOfWeek != DayOfWeek.Sunday)
            {
                dates[idx++] = current;
            }

            current = current.AddDays(1);
        }

        return dates;
    }

    private static (double[] A, double[] B, double[] C) BuildCointegratedThreeAssetPrices(int count, int seed)
    {
        var rng = new Random(seed);
        double[] a = new double[count];
        double[] b = new double[count];
        double[] c = new double[count];

        double trend = Math.Log(100.0);
        double e1 = 0.0;
        double e2 = 0.0;

        for (int i = 0; i < count; i++)
        {
            trend += NextGaussian(rng) * 0.015;
            e1 = (0.55 * e1) + (NextGaussian(rng) * 0.01);
            e2 = (0.50 * e2) + (NextGaussian(rng) * 0.01);

            a[i] = Math.Exp(trend + e1);
            b[i] = Math.Exp((1.0 * trend) + 0.1 + e2);
            c[i] = Math.Exp((0.9 * trend) - 0.05 + (0.4 * e1) - (0.3 * e2));
        }

        return (a, b, c);
    }

    private static (double[] A, double[] B, double[] C) BuildOffsettingSharedLegPrices(int count)
    {
        double[] a = new double[count];
        double[] b = new double[count];
        double[] c = new double[count];

        uint state = 0x55667788u;
        double baseLog = Math.Log(100.0);

        for (int i = 0; i < count; i++)
        {
            double u1 = Math.Max(1e-12, NextXorShiftUniform(ref state));
            double u2 = NextXorShiftUniform(ref state);
            double z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            baseLog += 0.030 * z;

            double s = Math.Sin((2.0 * Math.PI * i) / 16.0);
            double wave = 0.035 * s * s * s;

            a[i] = Math.Exp(baseLog + wave);
            b[i] = Math.Exp(baseLog);
            c[i] = Math.Exp(baseLog - wave);
        }

        return (a, b, c);
    }

    private static double NextXorShiftUniform(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0xFFFFFFu) / (double)0x1000000u;
    }

    private static double[] BuildRandomWalkPrices(int count, int seed, double startPrice)
    {
        var rng = new Random(seed);
        double[] prices = new double[count];
        double logPrice = Math.Log(startPrice);
        for (int i = 0; i < count; i++)
        {
            logPrice += NextGaussian(rng) * 0.015;
            prices[i] = Math.Exp(logPrice);
        }

        return prices;
    }

    private static double[] BuildFactorDrivenMeanRevertingPrices(
        double[] factor1,
        double[] factor2,
        double beta1,
        double beta2,
        int seed)
    {
        var rng = new Random(seed);
        int n = factor1.Length;
        double[] prices = new double[n];
        double logPrice = Math.Log(100.0);
        double residual = 0.0;
        prices[0] = Math.Exp(logPrice);

        for (int i = 1; i < n; i++)
        {
            double r1 = Math.Log(factor1[i] / factor1[i - 1]);
            double r2 = Math.Log(factor2[i] / factor2[i - 1]);
            double nextResidual = (0.75 * residual) + (NextGaussian(rng) * 0.008);
            double assetReturn = (beta1 * r1) + (beta2 * r2) + (nextResidual - residual);
            residual = nextResidual;
            logPrice += assetReturn;
            prices[i] = Math.Exp(logPrice);
        }

        return prices;
    }

    private static double NextGaussian(Random rng)
    {
        double u1 = Math.Max(1e-12, rng.NextDouble());
        double u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private static ImmutableArray<PairRawBar> BuildRandomWalkBars(DateOnly[] dates, int seed, double startPrice)
        => BuildRawBars(dates, BuildRandomWalkPrices(dates.Length, seed, startPrice));

    private static ImmutableArray<PairRawBar> BuildRawBars(DateOnly[] dates, double[] prices)
    {
        var builder = ImmutableArray.CreateBuilder<PairRawBar>(dates.Length);
        for (int i = 0; i < dates.Length; i++)
        {
            decimal close = Math.Round((decimal)prices[i], 4);
            builder.Add(new PairRawBar(
                TradingDate: dates[i],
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

    private static InMemoryReadOnlyMarketDataSource BuildUsdMarketData(params string[] symbols)
    {
        var dict = new Dictionary<string, TickerMetadata>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < symbols.Length; i++)
        {
            string s = symbols[i];
            dict[s] = new TickerMetadata(s, s + " Corp", "US", "Technology", "Software", "USD");
        }

        return new InMemoryReadOnlyMarketDataSource(dict);
    }

    private sealed class CountingPairRawBarSource : IPairRawBarSource
    {
        private readonly Dictionary<string, ImmutableArray<PairRawBar>> _bars;
        private readonly Func<decimal>? _splitMultiplierOverride;
        private readonly ConcurrentDictionary<string, int> _readCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _splitCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateOnly> _lastSplitAfterDate = new(StringComparer.OrdinalIgnoreCase);

        public CountingPairRawBarSource(
            Dictionary<string, ImmutableArray<PairRawBar>> bars,
            Func<decimal>? splitMultiplierOverride = null)
        {
            _bars = bars;
            _splitMultiplierOverride = splitMultiplierOverride;
        }

        public int GetReadCount(string symbol)
            => _readCounts.TryGetValue(symbol, out int count) ? count : 0;

        public int GetPostDateSplitCount(string symbol)
            => _splitCounts.TryGetValue(symbol, out int count) ? count : 0;

        public DateOnly? GetLastSplitAfterDate(string symbol)
            => _lastSplitAfterDate.TryGetValue(symbol, out DateOnly date) ? date : null;

        public Task<decimal> GetPostDateSplitMultiplierAsync(
            string symbol,
            DateOnly afterDateExclusive,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _splitCounts.AddOrUpdate(symbol, 1, static (_, existing) => existing + 1);
            _lastSplitAfterDate[symbol] = afterDateExclusive;
            return Task.FromResult(_splitMultiplierOverride is not null ? _splitMultiplierOverride() : 1m);
        }

        public Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
            string symbol,
            DateOnly? startDate = null,
            DateOnly? endDate = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _readCounts.AddOrUpdate(symbol, 1, static (_, existing) => existing + 1);

            if (!_bars.TryGetValue(symbol, out ImmutableArray<PairRawBar> allBars))
            {
                return Task.FromResult(ImmutableArray<PairRawBar>.Empty);
            }

            ImmutableArray<PairRawBar>.Builder filtered = ImmutableArray.CreateBuilder<PairRawBar>(allBars.Length);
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
}

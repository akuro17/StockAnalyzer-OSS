using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.Tests.McpServer;

public class McpLimitsTests
{
    [Fact]
    public void TheStandardValuesAreInsideTheirBands()
    {
        McpLimitsContract.Validate(new McpLimits());
    }

    [Fact]
    public void TheStandardValuesAreThoseOfTheDecisionRegister()
    {
        var limits = new McpLimits();

        Assert.Equal(10000, limits.MaxCandlesPerRequest);
        Assert.Equal(200, limits.DefaultCandleCount);
        Assert.Equal(16, limits.MaxIndicatorsPerCall);
        Assert.Equal(16, limits.MaxDerivedSeriesPerCall);
        Assert.Equal(20, limits.DefaultSummaryTrendBars);
        Assert.Equal(32, limits.MaxLookbackOffsets);
        Assert.Equal(100, limits.MaxSymbolsPerMetadataCall);
        Assert.Equal(200, limits.MaxReturnedTrades);
        Assert.Equal(20, limits.MaxReturnedWarnings);
        Assert.Equal(5000, limits.MaxOutputTailBars);
        Assert.Equal(200, limits.DefaultOutputTailBars);
        Assert.Equal(60, limits.ToolTimeoutSeconds);
        Assert.Equal(180, limits.HeavyToolTimeoutSeconds);
        Assert.Equal(60, limits.QueueWaitSeconds);
        Assert.Equal(2, limits.MaxConcurrentReadOnlyCalls);
        Assert.Equal(50, limits.MaxBatchIndicatorSymbols);
        Assert.Equal(100, limits.MaxReturnedNotes);
        Assert.Equal(200, limits.MaxReturnedClosedPositions);
        Assert.Equal(200, limits.MaxReturnedTransactions);
        Assert.Equal(20, limits.MaxCalculatorExpressions);
        Assert.Equal(50, limits.MaxCalculatorVariables);
        Assert.Equal(365, limits.MaxCatalystHorizonDays);
        Assert.Equal(50, limits.MaxPivotStrength);
        Assert.Equal(5, limits.MaxBatchIndicatorTailBars);
        Assert.Equal(500, limits.MaxScreenerSymbols);
        Assert.Equal(200, limits.MaxReturnedMatches);
        Assert.Equal(4, limits.MaxSecondarySymbolsPerCall);
        Assert.Equal(50, limits.MaxCrossAssetSymbols);
        Assert.Equal(500, limits.MaxBreadthSymbols);
        Assert.Equal(32, limits.MaxInlineFilterRules);
        Assert.Equal(5000, limits.MaxEquityCurvePoints);
        Assert.Equal(5, limits.MaxDrawdownEpisodes);
        Assert.Equal(500, limits.MaxOptimizationCombinations);
        Assert.Equal(10, limits.MaxOptimizationTopK);
        Assert.Equal(4, limits.MaxOptimizationParameters);
        Assert.Equal(4, limits.OptimizationDegreeOfParallelism);
        Assert.Equal(8, limits.MaxWalkForwardWindows);
        Assert.Equal(1, limits.DefaultMinInSampleTrades);
        Assert.Equal(200, limits.MaxVolumeProfileBins);
        Assert.Equal(20, limits.MaxSupportResistanceLevels);
        Assert.Equal(20, limits.MaxDrawingEvaluationDates);
        Assert.Equal(50, limits.MaxCycleBins);
        Assert.Equal(100, limits.MaxReturnedPatterns);
        Assert.Equal(100, limits.MaxProjectionBars);
        Assert.Equal(50, limits.MaxSeasonalityYears);
        Assert.Equal(100, limits.MaxListedModels);
        Assert.Equal(1920, limits.MaxChartImageWidth);
        Assert.Equal(1200, limits.MaxChartImageHeight);
        Assert.Equal(1200, limits.DefaultChartImageWidth);
        Assert.Equal(800, limits.DefaultChartImageHeight);
        Assert.Equal(500, limits.MaxChartImageBars);
        Assert.Equal(200, limits.DefaultChartImageBars);
        Assert.Equal(5, limits.MaxImageOverlays);
        Assert.Equal(50, limits.MaxImageMarkers);
        Assert.Equal(50, limits.MaxImageSavedDrawings);
        Assert.Equal(1024 * 1024, limits.MaxDrawingFileBytes);
        Assert.Equal(200, limits.MaxImageBarsListed);
        Assert.Null(limits.ChartImageFontFamily);
        Assert.Equal(50, limits.MaxChartExportSymbols);
        Assert.Equal(50, limits.MaxChartExportImages);
        Assert.Equal(BacktestReportGenerator.MinReturnSamplesForRatioMetrics, limits.BacktestMinBarsForRatioMetrics);
        Assert.Equal(0.01m, limits.BacktestSizingWarnRatio);
        Assert.Equal(BacktestReport.SqnWarningMinTrades, limits.BacktestMinTradesForConfidence);
        Assert.Equal(30, limits.BacktestMinTradesForConfidence);
        Assert.Equal(WatchlistConstants.MaxRelativePerformanceTargets, limits.MaxComparisonTargets);
        Assert.Equal(McpResponseTokenLimits.Default, limits.MaxResponseTokens);
        Assert.Equal(1, McpLimitsContract.MaxConcurrentToolCalls);
    }

    [Theory]
    [InlineData(McpResponseTokenLimits.Minimum)]
    [InlineData(McpResponseTokenLimits.RecommendedStrict)]
    [InlineData(McpResponseTokenLimits.Maximum)]
    public void TheEdgesOfTheResponseTokensBandAreAccepted(int value)
    {
        McpLimitsContract.Validate(new McpLimits { MaxResponseTokens = value });
    }

    public static TheoryData<string, int> OutOfBand => new()
    {
        { nameof(McpLimits.MaxCandlesPerRequest), 0 },
        { nameof(McpLimits.MaxCandlesPerRequest), 50001 },
        { nameof(McpLimits.DefaultCandleCount), 0 },
        { nameof(McpLimits.DefaultOutputTailBars), 0 },
        { nameof(McpLimits.MaxIndicatorsPerCall), 65 },
        { nameof(McpLimits.MaxDerivedSeriesPerCall), 0 },
        { nameof(McpLimits.MaxDerivedSeriesPerCall), 65 },
        { nameof(McpLimits.DefaultSummaryTrendBars), 1 },
        { nameof(McpLimits.DefaultSummaryTrendBars), 50001 },
        { nameof(McpLimits.MaxLookbackOffsets), 0 },
        { nameof(McpLimits.MaxLookbackOffsets), 1001 },
        { nameof(McpLimits.MaxSymbolsPerMetadataCall), 501 },
        { nameof(McpLimits.MaxReturnedTrades), -1 },
        { nameof(McpLimits.MaxReturnedTrades), 1001 },
        { nameof(McpLimits.MaxReturnedWarnings), -1 },
        { nameof(McpLimits.MaxReturnedWarnings), 201 },
        { nameof(McpLimits.ToolTimeoutSeconds), 0 },
        { nameof(McpLimits.ToolTimeoutSeconds), 901 },
        { nameof(McpLimits.HeavyToolTimeoutSeconds), 1801 },
        { nameof(McpLimits.QueueWaitSeconds), -1 },
        { nameof(McpLimits.QueueWaitSeconds), 601 },
        { nameof(McpLimits.MaxReturnedNotes), 0 },
        { nameof(McpLimits.MaxReturnedNotes), 501 },
        { nameof(McpLimits.MaxReturnedClosedPositions), 0 },
        { nameof(McpLimits.MaxReturnedClosedPositions), 1001 },
        { nameof(McpLimits.MaxReturnedTransactions), 0 },
        { nameof(McpLimits.MaxReturnedTransactions), 1001 },
        { nameof(McpLimits.MaxCalculatorExpressions), 0 },
        { nameof(McpLimits.MaxCalculatorExpressions), 101 },
        { nameof(McpLimits.MaxCalculatorVariables), 0 },
        { nameof(McpLimits.MaxCalculatorVariables), 201 },
        { nameof(McpLimits.MaxCatalystHorizonDays), 0 },
        { nameof(McpLimits.MaxCatalystHorizonDays), 3651 },
        { nameof(McpLimits.MaxPivotStrength), 0 },
        { nameof(McpLimits.MaxPivotStrength), 501 },
        { nameof(McpLimits.MaxBatchIndicatorSymbols), 0 },
        { nameof(McpLimits.MaxBatchIndicatorSymbols), 201 },
        { nameof(McpLimits.MaxBatchIndicatorTailBars), 0 },
        { nameof(McpLimits.MaxBatchIndicatorTailBars), 51 },
        { nameof(McpLimits.MaxConcurrentReadOnlyCalls), 0 },
        { nameof(McpLimits.MaxConcurrentReadOnlyCalls), 17 },
        { nameof(McpLimits.MaxResponseBytes), 65535 },
        { nameof(McpLimits.MaxResponseBytes), 8 * 1024 * 1024 + 1 },
        { nameof(McpLimits.MaxResponseTokens), McpResponseTokenLimits.Minimum - 1 },
        { nameof(McpLimits.MaxResponseTokens), McpResponseTokenLimits.Maximum + 1 },
        { nameof(McpLimits.MaxRequestBytes), 4095 },
        { nameof(McpLimits.MaxScreenerSymbols), 5001 },
        { nameof(McpLimits.MaxReturnedMatches), 1001 },
        { nameof(McpLimits.MaxSecondarySymbolsPerCall), 9 },
        { nameof(McpLimits.MaxCrossAssetSymbols), 1 },
        { nameof(McpLimits.MaxCrossAssetSymbols), 501 },
        { nameof(McpLimits.MaxComparisonTargets), 0 },
        { nameof(McpLimits.MaxComparisonTargets), WatchlistConstants.MaxRelativePerformanceTargets + 1 },
        { nameof(McpLimits.MaxTickersPerPage), 5001 },
        { nameof(McpLimits.DefaultTickerPageSize), 0 },
        { nameof(McpLimits.MaxInlineFilterRules), 0 },
        { nameof(McpLimits.MaxInlineFilterRules), 129 },
        { nameof(McpLimits.MaxEquityCurvePoints), 0 },
        { nameof(McpLimits.MaxEquityCurvePoints), 50001 },
        { nameof(McpLimits.MaxDrawdownEpisodes), 0 },
        { nameof(McpLimits.MaxDrawdownEpisodes), 51 },
        { nameof(McpLimits.MaxOptimizationCombinations), 0 },
        { nameof(McpLimits.MaxOptimizationCombinations), 20001 },
        { nameof(McpLimits.MaxOptimizationTopK), 0 },
        { nameof(McpLimits.MaxOptimizationTopK), 101 },
        { nameof(McpLimits.MaxOptimizationParameters), 0 },
        { nameof(McpLimits.MaxOptimizationParameters), 9 },
        { nameof(McpLimits.OptimizationDegreeOfParallelism), 0 },
        { nameof(McpLimits.OptimizationDegreeOfParallelism), 65 },
        { nameof(McpLimits.MaxWalkForwardWindows), 0 },
        { nameof(McpLimits.MaxWalkForwardWindows), 61 },
        { nameof(McpLimits.DefaultMinInSampleTrades), -1 },
        { nameof(McpLimits.DefaultMinInSampleTrades), 1001 },
        { nameof(McpLimits.MaxVolumeProfileBins), 1 },
        { nameof(McpLimits.MaxVolumeProfileBins), 501 },
        { nameof(McpLimits.MaxSupportResistanceLevels), 0 },
        { nameof(McpLimits.MaxSupportResistanceLevels), 101 },
        { nameof(McpLimits.MaxDrawingEvaluationDates), 0 },
        { nameof(McpLimits.MaxDrawingEvaluationDates), 501 },
        { nameof(McpLimits.MaxCycleBins), 0 },
        { nameof(McpLimits.MaxCycleBins), 501 },
        { nameof(McpLimits.MaxReturnedPatterns), 0 },
        { nameof(McpLimits.MaxReturnedPatterns), 1001 },
        { nameof(McpLimits.MaxProjectionBars), 0 },
        { nameof(McpLimits.MaxProjectionBars), 101 },
        { nameof(McpLimits.MaxSeasonalityYears), 0 },
        { nameof(McpLimits.MaxSeasonalityYears), 101 },
        { nameof(McpLimits.MaxBreadthSymbols), 0 },
        { nameof(McpLimits.MaxBreadthSymbols), 5001 },
        { nameof(McpLimits.MaxListedModels), 0 },
        { nameof(McpLimits.MaxListedModels), 1001 },
        { nameof(McpLimits.MaxChartImageWidth), 319 },
        { nameof(McpLimits.MaxChartImageWidth), 4097 },
        { nameof(McpLimits.MaxChartImageHeight), 239 },
        { nameof(McpLimits.MaxChartImageHeight), 4097 },
        { nameof(McpLimits.DefaultChartImageWidth), 319 },
        { nameof(McpLimits.DefaultChartImageWidth), 1921 },
        { nameof(McpLimits.DefaultChartImageHeight), 239 },
        { nameof(McpLimits.DefaultChartImageHeight), 1201 },
        { nameof(McpLimits.MaxChartImageBars), 0 },
        { nameof(McpLimits.MaxChartImageBars), 5001 },
        { nameof(McpLimits.DefaultChartImageBars), 0 },
        { nameof(McpLimits.DefaultChartImageBars), 501 },
        { nameof(McpLimits.MaxImageOverlays), 0 },
        { nameof(McpLimits.MaxImageOverlays), 17 },
        { nameof(McpLimits.MaxImageMarkers), -1 },
        { nameof(McpLimits.MaxImageMarkers), 501 },
        { nameof(McpLimits.MaxImageSavedDrawings), 0 },
        { nameof(McpLimits.MaxImageSavedDrawings), 501 },
        { nameof(McpLimits.MaxDrawingFileBytes), 64 * 1024 - 1 },
        { nameof(McpLimits.MaxDrawingFileBytes), 64 * 1024 * 1024 + 1 },
        { nameof(McpLimits.MaxImageBarsListed), -1 },
        { nameof(McpLimits.MaxImageBarsListed), 5001 },
        { nameof(McpLimits.MaxChartExportSymbols), 0 },
        { nameof(McpLimits.MaxChartExportSymbols), 201 },
        { nameof(McpLimits.MaxChartExportImages), 0 },
        { nameof(McpLimits.MaxChartExportImages), 201 },
    };

    [Theory]
    [MemberData(nameof(OutOfBand))]
    public void AValueOutsideItsBand_FailsAndNamesTheKey(string key, int value)
    {
        var limits = new McpLimits();
        typeof(McpLimits).GetProperty(key)!.SetValue(limits, value);

        var error = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(limits));

        Assert.Equal(key, error.Key);
        Assert.Contains($"{McpLimits.SectionName}:{key}", error.Message);
    }

    [Fact]
    public void TheRelationsBetweenLimitsAreEnforced()
    {
        Assert.Equal(nameof(McpLimits.HeavyToolTimeoutSeconds),
            Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { ToolTimeoutSeconds = 100, HeavyToolTimeoutSeconds = 50 })).Key);
        Assert.Equal(nameof(McpLimits.DefaultCandleCount),
            Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxCandlesPerRequest = 100, DefaultCandleCount = 101 })).Key);
        Assert.Equal(nameof(McpLimits.MaxOutputTailBars),
            Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxCandlesPerRequest = 100, DefaultCandleCount = 10, MaxOutputTailBars = 101 })).Key);
        Assert.Equal(nameof(McpLimits.DefaultOutputTailBars),
            Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxOutputTailBars = 20, DefaultOutputTailBars = 21 })).Key);
        Assert.Equal(nameof(McpLimits.DefaultTickerPageSize),
            Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxTickersPerPage = 50, DefaultTickerPageSize = 51 })).Key);
    }

    [Fact]
    public void TheImageLimitsAreRelatedAndTheBarLimitInForceFollowsTheRequestWindow_WithoutRefusingASmallRequestLimit()
    {
        Assert.Equal(nameof(McpLimits.DefaultChartImageWidth),
            Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxChartImageWidth = 800, DefaultChartImageWidth = 801 })).Key);
        Assert.Equal(nameof(McpLimits.DefaultChartImageHeight),
            Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxChartImageHeight = 600, DefaultChartImageHeight = 601 })).Key);
        Assert.Equal(nameof(McpLimits.DefaultChartImageBars),
            Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxChartImageBars = 100, DefaultChartImageBars = 101 })).Key);

        Assert.Equal(500, McpLimitsContract.EffectiveMaxChartImageBars(new McpLimits()));
        Assert.Equal(200, McpLimitsContract.EffectiveDefaultChartImageBars(new McpLimits()));

        // MaxCandlesPerRequest = 1 is a valid configuration (the edge test above): it starts, and the image never asks for more bars than a request can read.
        var one = new McpLimits { MaxCandlesPerRequest = 1, DefaultCandleCount = 1, MaxOutputTailBars = 1, DefaultOutputTailBars = 1 };
        McpLimitsContract.Validate(one);
        Assert.Equal(1, McpLimitsContract.EffectiveMaxChartImageBars(one));
        Assert.Equal(1, McpLimitsContract.EffectiveDefaultChartImageBars(one));
    }

    [Theory]
    [InlineData(320, 240, 1, 1, 0, 0)]
    [InlineData(4096, 4096, 5000, 16, 500, 5000)]
    public void TheEdgesOfTheImageBandsAreAccepted(int width, int height, int bars, int overlays, int markers, int listed)
    {
        McpLimitsContract.Validate(new McpLimits
        {
            MaxChartImageWidth = width, DefaultChartImageWidth = width, MaxChartImageHeight = height, DefaultChartImageHeight = height,
            MaxChartImageBars = bars, DefaultChartImageBars = bars, MaxImageOverlays = overlays, MaxImageMarkers = markers, MaxImageBarsListed = listed,
        });
    }

    [Fact]
    public void TheCurveLimitInForceNeverExceedsWhatTheResponseSizeCanCarry_AndAConfigurationIsNotRefusedForIt()
    {
        // 4 MiB / 160 bytes per point = 26214 points fit; a response limit at its band minimum (64 KiB) still starts, with 409 points in force.
        Assert.Equal(5000, McpLimitsContract.EffectiveMaxEquityCurvePoints(new McpLimits()));
        Assert.Equal(26214, McpLimitsContract.EffectiveMaxEquityCurvePoints(new McpLimits { MaxEquityCurvePoints = 30000 }));
        Assert.Equal(30000, McpLimitsContract.EffectiveMaxEquityCurvePoints(new McpLimits { MaxEquityCurvePoints = 30000, MaxResponseBytes = 8 * 1024 * 1024 }));
        var smallResponse = new McpLimits { MaxResponseBytes = 64 * 1024 };
        McpLimitsContract.Validate(smallResponse);
        Assert.Equal(409, McpLimitsContract.EffectiveMaxEquityCurvePoints(smallResponse));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void TheEdgesOfTheConcurrentReadOnlyCallsBandAreAccepted(int value)
    {
        McpLimitsContract.Validate(new McpLimits { MaxConcurrentReadOnlyCalls = value });
    }

    [Fact]
    public void TheEdgesOfEveryBandAreAccepted()
    {
        McpLimitsContract.Validate(new McpLimits
        {
            MaxCandlesPerRequest = 1, DefaultCandleCount = 1, MaxOutputTailBars = 1, DefaultOutputTailBars = 1, ToolTimeoutSeconds = 1, HeavyToolTimeoutSeconds = 1,
            QueueWaitSeconds = 0, MaxReturnedTrades = 0, MaxReturnedWarnings = 0, MaxTickersPerPage = 1, DefaultTickerPageSize = 1,
        });
        McpLimitsContract.Validate(new McpLimits
        {
            ToolTimeoutSeconds = 900, HeavyToolTimeoutSeconds = 1800, QueueWaitSeconds = 600, MaxReturnedTrades = 1000, MaxReturnedWarnings = 200, MaxResponseBytes = 8 * 1024 * 1024,
        });
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(50000, 1000)]
    public void TheEdgesOfTheSummaryBandsAreAccepted(int trendBars, int offsets)
    {
        McpLimitsContract.Validate(new McpLimits { DefaultSummaryTrendBars = trendBars, MaxLookbackOffsets = offsets });
    }

    [Fact]
    public void TheTrendWindowInForceFollowsTheCalculationWindow_AndASmallRequestLimitIsNotRefusedForIt()
    {
        Assert.Equal(20, McpLimitsContract.EffectiveDefaultTrendBars(new McpLimits()));
        Assert.Equal(10000, McpLimitsContract.EffectiveMaxTrendBars(new McpLimits()));
        var small = new McpLimits { MaxCandlesPerRequest = 10, DefaultCandleCount = 10, MaxOutputTailBars = 10, DefaultOutputTailBars = 10 };
        McpLimitsContract.Validate(small);
        Assert.Equal(10, McpLimitsContract.EffectiveDefaultTrendBars(small));
        Assert.Equal(10, McpLimitsContract.EffectiveMaxTrendBars(small));
        var one = new McpLimits { MaxCandlesPerRequest = 1, DefaultCandleCount = 1, MaxOutputTailBars = 1, DefaultOutputTailBars = 1 };
        McpLimitsContract.Validate(one);
        Assert.Equal(2, McpLimitsContract.EffectiveMaxTrendBars(one));
        Assert.Equal(2, McpLimitsContract.EffectiveDefaultTrendBars(one));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    public void TheEdgesOfTheDerivedSeriesBandAreAccepted(int value)
    {
        McpLimitsContract.Validate(new McpLimits { MaxDerivedSeriesPerCall = value });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(128)]
    public void TheEdgesOfTheInlineFilterRuleBandAreAccepted(int value)
    {
        McpLimitsContract.Validate(new McpLimits { MaxInlineFilterRules = value });
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(500, 5000)]
    public void TheEdgesOfTheCrossAssetAndBreadthBandsAreAccepted(int crossAssetSymbols, int breadthSymbols)
    {
        McpLimitsContract.Validate(new McpLimits { MaxCrossAssetSymbols = crossAssetSymbols, MaxBreadthSymbols = breadthSymbols });
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(50000, 50)]
    public void TheEdgesOfTheBacktestDiagnosticsBandsAreAccepted(int points, int episodes)
    {
        McpLimitsContract.Validate(new McpLimits { MaxEquityCurvePoints = points, MaxDrawdownEpisodes = episodes });
    }

    [Theory]
    [InlineData(1, 1, 1, 1, 1, 0)]
    [InlineData(20000, 100, 8, 64, 60, 1000)]
    public void TheEdgesOfTheOptimizationBandsAreAccepted(int combinations, int topK, int parameters, int parallelism, int windows, int minTrades)
    {
        McpLimitsContract.Validate(new McpLimits
        {
            MaxOptimizationCombinations = combinations, MaxOptimizationTopK = topK, MaxOptimizationParameters = parameters, OptimizationDegreeOfParallelism = parallelism, MaxWalkForwardWindows = windows, DefaultMinInSampleTrades = minTrades,
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(WatchlistConstants.MaxRelativePerformanceTargets)]
    public void TheEdgesOfTheComparisonTargetBandAreAccepted(int value)
    {
        McpLimitsContract.Validate(new McpLimits { MaxComparisonTargets = value });
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(100, 200)]
    public void TheEdgesOfTheCalculatorBandsAreAccepted(int expressions, int variables)
    {
        McpLimitsContract.Validate(new McpLimits { MaxCalculatorExpressions = expressions, MaxCalculatorVariables = variables });
    }

    [Fact]
    public void ConfigurationBindsOverTheStandardValuesAndLeavesTheRestAlone()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{McpLimits.SectionName}:{nameof(McpLimits.MaxCandlesPerRequest)}"] = "6000",
                [$"{McpLimits.SectionName}:{nameof(McpLimits.QueueWaitSeconds)}"] = "0",
                [$"{McpLimits.SectionName}:{nameof(McpLimits.MaxComparisonTargets)}"] = "7",
            })
            .Build();

        McpLimits limits = configuration.GetSection(McpLimits.SectionName).Get<McpLimits>()!;

        Assert.Equal(6000, limits.MaxCandlesPerRequest);
        Assert.Equal(0, limits.QueueWaitSeconds);
        Assert.Equal(7, limits.MaxComparisonTargets);
        Assert.Equal(200, limits.DefaultCandleCount);
        McpLimitsContract.Validate(limits);
    }

    [Theory]
    [InlineData(2, 0.0)]
    [InlineData(1000, 1.0)]
    public void TheEdgesOfTheBacktestAdvisoryBandsAreAccepted(int minBars, decimal sizingWarnRatio)
    {
        McpLimitsContract.Validate(new McpLimits
        {
            BacktestMinBarsForRatioMetrics = minBars,
            BacktestSizingWarnRatio = sizingWarnRatio,
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100000)]
    public void TheEdgesOfTheMinimumTradesForConfidenceAreAccepted(int minTrades)
    {
        McpLimitsContract.Validate(new McpLimits { BacktestMinTradesForConfidence = minTrades });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100001)]
    public void AnOutOfBandMinimumTradesForConfidenceIsRejected(int minTrades)
    {
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { BacktestMinTradesForConfidence = minTrades }));
    }

    [Theory]
    [InlineData(1, 0.01)]
    [InlineData(1001, 0.01)]
    [InlineData(20, -0.001)]
    [InlineData(20, 1.01)]
    public void OutOfBandBacktestAdvisorySettingsAreRejected(int minBars, decimal sizingWarnRatio)
    {
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits
        {
            BacktestMinBarsForRatioMetrics = minBars,
            BacktestSizingWarnRatio = sizingWarnRatio,
        }));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(5000, 500, 600)]
    public void RebalanceBacktestLimitsAcceptBandEndpoints(int universe, int holdings, int dates)
    {
        McpLimitsContract.Validate(new McpLimits
        {
            MaxRebalanceUniverseSymbols = universe,
            MaxRebalanceHoldings = holdings,
            MaxRebalanceDates = dates,
        });
    }

    [Theory]
    [InlineData(0, 50, 120, nameof(McpLimits.MaxRebalanceUniverseSymbols))]
    [InlineData(5001, 50, 120, nameof(McpLimits.MaxRebalanceUniverseSymbols))]
    [InlineData(500, 0, 120, nameof(McpLimits.MaxRebalanceHoldings))]
    [InlineData(500, 501, 120, nameof(McpLimits.MaxRebalanceHoldings))]
    [InlineData(500, 50, 0, nameof(McpLimits.MaxRebalanceDates))]
    [InlineData(500, 50, 601, nameof(McpLimits.MaxRebalanceDates))]
    public void OutOfBandRebalanceBacktestLimitsAreRejected(int universe, int holdings, int dates, string expectedKey)
    {
        var ex = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits
        {
            MaxRebalanceUniverseSymbols = universe,
            MaxRebalanceHoldings = holdings,
            MaxRebalanceDates = dates,
        }));
        Assert.Equal(expectedKey, ex.Key);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void HostMemoryShareRatio_AcceptsRangeEndpointsAndDefault(double ratio)
    {
        McpLimitsContract.Validate(new McpLimits { HostMemoryShareRatio = ratio });
    }

    [Theory]
    [InlineData(0.099)]
    [InlineData(1.001)]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void HostMemoryShareRatio_RejectsOutOfRangeOrNonFiniteValues(double ratio)
    {
        var ex = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { HostMemoryShareRatio = ratio }));
        Assert.Equal(nameof(McpLimits.HostMemoryShareRatio), ex.Key);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(200, 200)]
    public void ChartExportLimits_AcceptBandEndpoints(int maxSymbols, int maxImages)
    {
        McpLimitsContract.Validate(new McpLimits
        {
            MaxChartExportSymbols = maxSymbols,
            MaxChartExportImages = maxImages,
        });
    }

    [Fact]
    public void ChartImageFontFamily_AcceptsNullValidNameAndMaxLength()
    {
        McpLimitsContract.Validate(new McpLimits { ChartImageFontFamily = null });
        McpLimitsContract.Validate(new McpLimits { ChartImageFontFamily = "Yu Gothic UI" });
        McpLimitsContract.Validate(new McpLimits { ChartImageFontFamily = new string('A', McpLimitsContract.ChartImageFontFamilyMaxLength) });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Font\nName")]
    [InlineData("Font\tName")]
    [InlineData("Font\0Name")]
    public void ChartImageFontFamily_RejectsWhitespaceAndControlCharacters(string invalidValue)
    {
        var ex = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { ChartImageFontFamily = invalidValue }));
        Assert.Equal(nameof(McpLimits.ChartImageFontFamily), ex.Key);
    }

    [Fact]
    public void ChartImageFontFamily_RejectsStringsLongerThanMaxLength()
    {
        string tooLong = new('A', McpLimitsContract.ChartImageFontFamilyMaxLength + 1);
        var ex = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { ChartImageFontFamily = tooLong }));
        Assert.Equal(nameof(McpLimits.ChartImageFontFamily), ex.Key);
    }

    [Fact]
    public void ChartExportExtensionLimits_HaveExpectedDefaultsAndPassValidation()
    {
        var limits = new McpLimits();
        McpLimitsContract.Validate(limits);

        Assert.Equal(64, limits.MinCompactImageWidthPx);
        Assert.Equal(20, limits.MinCompactImageHeightPx);
        Assert.Equal(32_768, limits.CompactChartMaxPixels);
        Assert.Equal(1_500, limits.MaxCompactChartExportImages);
        Assert.Equal(2_000, limits.MaxChartExportGroupMembers);
        Assert.Equal(115_200_000L, limits.MaxBatchTotalPixels);
        Assert.Equal(4, limits.MaxChartExportParallelism);
        Assert.Equal(4 * 1024 * 1024, limits.MaxManifestBytes);
        Assert.Equal(0.5m, limits.MinLineBarSpacingPx);
        Assert.Equal(5.0m, limits.CompactVerticalPaddingPercent);
        Assert.Equal(2, limits.MinBarsToRenderNormalized);
        Assert.Equal(60, limits.DefaultNormalizationBars);
        Assert.Equal("#2E7D32", limits.DefaultBaselineAboveColor);
        Assert.Equal("#C62828", limits.DefaultBaselineBelowColor);
        Assert.Equal("#757575", limits.DefaultBaselineLineColor);
    }

    [Theory]
    [InlineData(31)]
    [InlineData(321)]
    public void MinCompactImageWidthPx_RejectsOutOfBand(int value)
    {
        var ex = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MinCompactImageWidthPx = value }));
        Assert.Equal(nameof(McpLimits.MinCompactImageWidthPx), ex.Key);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(241)]
    public void MinCompactImageHeightPx_RejectsOutOfBand(int value)
    {
        var ex = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MinCompactImageHeightPx = value }));
        Assert.Equal(nameof(McpLimits.MinCompactImageHeightPx), ex.Key);
    }

    [Theory]
    [InlineData("not-a-color")]
    [InlineData("#002E7D32")]
    [InlineData("")]
    public void DefaultBaselineAboveColor_RejectsInvalidOrZeroAlphaHex(string invalidHex)
    {
        var ex = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { DefaultBaselineAboveColor = invalidHex }));
        Assert.Equal(nameof(McpLimits.DefaultBaselineAboveColor), ex.Key);
    }

    [Fact]
    public void MinBarsToRenderNormalized_GreaterThanDefaultNormalizationBars_IsRejected()
    {
        var ex = Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits
        {
            MinBarsToRenderNormalized = 20,
            DefaultNormalizationBars = 10,
        }));
        Assert.Equal(nameof(McpLimits.MinBarsToRenderNormalized), ex.Key);
    }
}

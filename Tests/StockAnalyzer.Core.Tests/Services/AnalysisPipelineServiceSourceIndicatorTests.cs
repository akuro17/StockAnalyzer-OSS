using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public class AnalysisPipelineServiceSourceIndicatorTests : IDisposable
{
    private readonly SourceIndicatorService _sourceIndicatorService;
    private readonly AnalysisPipelineService _pipelineService;
    private readonly string _sourceFilePath;

    public AnalysisPipelineServiceSourceIndicatorTests()
    {
        _sourceFilePath = Path.Combine(Path.GetTempPath(), $"source_indicators_pipeline_test_{Guid.NewGuid():N}.json");
        _sourceIndicatorService = new SourceIndicatorService(_sourceFilePath);
        _pipelineService = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default,
            sourceIndicatorService: _sourceIndicatorService);
    }

    public void Dispose()
    {
        _sourceIndicatorService.Dispose();
        if (File.Exists(_sourceFilePath))
        {
            try { File.Delete(_sourceFilePath); } catch { }
        }
    }

    private static List<CoreCandleData> CreateTestCandles(int count = 50)
    {
        var startDate = new DateTime(2025, 1, 1);
        var candles = new List<CoreCandleData>();
        decimal price = 100m;
        for (int i = 0; i < count; i++)
        {
            // Up and down oscillation to generate valid RSI movements
            price += (i % 2 == 0 ? 2m : -1m);
            candles.Add(new CoreCandleData(
                startDate.AddDays(i),
                price,
                price + 1.5m,
                price - 1.5m,
                price,
                1000L));
        }
        return candles;
    }

    [Fact]
    public void CalculateIndicators_WithOffChartSourceIndicator_ResolvesAndCalculatesChain()
    {
        // Arrange
        // Register an off-chart RSI source indicator
        var sourceRsi = new CoreIndicatorSettings
        {
            Id = "Source_RSI_14",
            TypeEnum = IndicatorType.RSI,
            DisplayName = "Registered RSI (14)",
            IsEnabled = true,
            IsOverlay = false,
            ParameterObject = new CoreRsiParameter { Period = 14 }
        };
        _sourceIndicatorService.SaveSourceIndicatorAsync(sourceRsi).GetAwaiter().GetResult();

        // Consumer: SMA with SourceIndicatorId set to the registered RSI
        var consumerSma = new CoreIndicatorSettings
        {
            Id = "SMA_Over_RSI",
            TypeEnum = IndicatorType.SMA,
            DisplayName = "SMA (5) of RSI",
            IsEnabled = true,
            IsOverlay = false,
            SourceIndicatorId = "Source_RSI_14",
            ParameterObject = new CoreSmaParameter { Period = 5 }
        };

        var candles = CreateTestCandles(50);
        // Note: Only consumerSma is passed to the pipeline (sourceRsi is NOT in the chart settings)
        var chartSettings = new List<CoreIndicatorSettings> { consumerSma };

        // Act
        var results = _pipelineService.CalculateIndicators(candles, chartSettings);

        // Assert
        Assert.NotNull(results);
        // 1. Off-chart source indicator must have been computed
        Assert.True(results.ContainsKey("Source_RSI_14"), "Registered Source Indicator should be resolved and computed.");
        var rsiResult = results["Source_RSI_14"];
        Assert.True(rsiResult.IsSuccessful);
        Assert.NotEmpty(rsiResult.MainValues);

        // 2. Consumer SMA must have been computed using RSI values
        Assert.True(results.ContainsKey("SMA_Over_RSI"));
        var smaResult = results["SMA_Over_RSI"];
        Assert.True(smaResult.IsSuccessful);
        Assert.NotEmpty(smaResult.MainValues);

        // Verify values are in RSI scale (0-100), not raw candle price scale (~100-150)
        var nonNullSma = smaResult.MainValues.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        Assert.NotEmpty(nonNullSma);
        Assert.All(nonNullSma, v => Assert.InRange(v, 0m, 100m));
    }

    [Fact]
    public async Task CalculateIndicatorsAsync_WithOffChartSourceIndicator_ResolvesAndCalculatesChain()
    {
        // Arrange
        var sourceRsi = new CoreIndicatorSettings
        {
            Id = "Source_RSI_Async",
            TypeEnum = IndicatorType.RSI,
            DisplayName = "Registered RSI Async",
            IsEnabled = true,
            IsOverlay = false,
            ParameterObject = new CoreRsiParameter { Period = 14 }
        };
        await _sourceIndicatorService.SaveSourceIndicatorAsync(sourceRsi);

        var consumerSma = new CoreIndicatorSettings
        {
            Id = "SMA_Async_RSI",
            TypeEnum = IndicatorType.SMA,
            DisplayName = "SMA Async of RSI",
            IsEnabled = true,
            IsOverlay = false,
            SourceIndicatorId = "Source_RSI_Async",
            ParameterObject = new CoreSmaParameter { Period = 5 }
        };

        var candles = CreateTestCandles(50);
        var chartSettings = new List<CoreIndicatorSettings> { consumerSma };

        // Act
        var results = await _pipelineService.CalculateIndicatorsAsync(candles, chartSettings);

        // Assert
        Assert.NotNull(results);
        Assert.True(results.ContainsKey("Source_RSI_Async"));
        Assert.True(results.ContainsKey("SMA_Async_RSI"));
        var smaResult = results["SMA_Async_RSI"];
        Assert.True(smaResult.IsSuccessful);

        var nonNullSma = smaResult.MainValues.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        Assert.NotEmpty(nonNullSma);
        Assert.All(nonNullSma, v => Assert.InRange(v, 0m, 100m));
    }

    [Fact]
    public void CalculateIndicators_WithMultiOutputSourceIndicator_ResolvesSelectedOutputSeries()
    {
        // Arrange
        // Register MACD with OutputSeriesName = "Signal"
        var sourceMacd = new CoreIndicatorSettings
        {
            Id = "Source_MACD_Signal",
            TypeEnum = IndicatorType.MACD,
            DisplayName = "Registered MACD Signal",
            IsEnabled = true,
            IsOverlay = false,
            OutputSeriesName = "Signal",
            ParameterObject = new CoreMacdParameter { ShortPeriod = 12, LongPeriod = 26, SignalPeriod = 9 }
        };
        _sourceIndicatorService.SaveSourceIndicatorAsync(sourceMacd).GetAwaiter().GetResult();

        // Consumer SMA referencing the MACD source indicator
        var consumerSma = new CoreIndicatorSettings
        {
            Id = "SMA_Over_MACD_Signal",
            TypeEnum = IndicatorType.SMA,
            DisplayName = "SMA (5) of MACD Signal",
            IsEnabled = true,
            IsOverlay = false,
            SourceIndicatorId = "Source_MACD_Signal",
            ParameterObject = new CoreSmaParameter { Period = 5 }
        };

        var candles = CreateTestCandles(60);
        var chartSettings = new List<CoreIndicatorSettings> { consumerSma };

        // Act
        var results = _pipelineService.CalculateIndicators(candles, chartSettings);

        // Assert
        Assert.NotNull(results);
        Assert.True(results.ContainsKey("Source_MACD_Signal"));
        var macdResult = results["Source_MACD_Signal"];
        Assert.True(macdResult.IsSuccessful);

        var signalSeries = macdResult.GetSeries("Signal");
        Assert.NotEmpty(signalSeries);

        Assert.True(results.ContainsKey("SMA_Over_MACD_Signal"));
        var smaResult = results["SMA_Over_MACD_Signal"];
        Assert.True(smaResult.IsSuccessful);
        Assert.NotEmpty(smaResult.MainValues);
    }

    [Fact]
    public void CalculateIndicators_WithUnresolvedSourceIndicatorId_FallsBackToPriceAndSetsWarning()
    {
        // Arrange: SourceIndicatorId references an id that was never registered (e.g. deleted from
        // the catalog after being selected). No SourceIndicatorService.SaveSourceIndicatorAsync call
        // is made for it, so the pipeline cannot resolve it.
        var consumerSma = new CoreIndicatorSettings
        {
            Id = "SMA_Over_Deleted_Source",
            TypeEnum = IndicatorType.SMA,
            DisplayName = "SMA (5)",
            IsEnabled = true,
            IsOverlay = false,
            SourceIndicatorId = "Nonexistent_Deleted_Source_Id",
            ParameterObject = new CoreSmaParameter { Period = 5 }
        };

        var candles = CreateTestCandles(50);
        var chartSettings = new List<CoreIndicatorSettings> { consumerSma };

        // Act
        var results = _pipelineService.CalculateIndicators(candles, chartSettings);

        // Assert: calculation still proceeds (falls back to the Price series) rather than failing outright...
        Assert.True(results.ContainsKey("SMA_Over_Deleted_Source"));
        var smaResult = results["SMA_Over_Deleted_Source"];
        Assert.True(smaResult.IsSuccessful);
        Assert.NotEmpty(smaResult.MainValues);

        // ...but the fallback is surfaced as a non-null warning on the setting itself, so the UI's
        // existing per-row warning icon (bound to CoreIndicatorSettings.ErrorMessage) can show it,
        // instead of silently substituting the raw Price series with no visible signal.
        Assert.False(string.IsNullOrEmpty(consumerSma.ErrorMessage));
        Assert.Contains("Base Indicator", consumerSma.ErrorMessage);
    }

    [Fact]
    public async Task CalculateIndicators_ChainedProfileAwareIndicator_ExecutesDynamicPeriodViaCalculateSeriesWithProfile()
    {
        string profilePath = Path.Combine(Path.GetTempPath(), $"perf_chain_test_{Guid.NewGuid():N}.json");
        try
        {
            var snapshot = new StockAnalyzer.Core.Models.Settings.HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
            var profileService = new PerformanceProfileService(profilePath, snapshot);
            await profileService.SelectProfileAsync(StockAnalyzer.Core.Models.Settings.PerformanceProfile.BuiltInHighPerformanceId);

            using var coordinator = new ResourceBudgetCoordinator(profileService);
            var pipeline = new AnalysisPipelineService(
                pythonService: null,
                indicatorFactory: IndicatorFactory.Default,
                sourceIndicatorService: _sourceIndicatorService,
                logger: null,
                dynamicPeriodDriverService: null,
                marketBreadthProvider: null,
                performanceProfileService: profileService,
                resourceBudgetCoordinator: coordinator);

            var baseSma = new CoreIndicatorSettings
            {
                Id = "Base_SMA_For_Chain",
                TypeEnum = IndicatorType.SMA,
                DisplayName = "SMA (5)",
                IsEnabled = true,
                ParameterObject = new CoreSmaParameter { Period = 5 }
            };

            // Period 85 > static TheilSenMaxPeriod (70), chained onto Base_SMA_For_Chain.
            var chainedTheilSen = new CoreIndicatorSettings
            {
                Id = "Chained_TheilSen_85",
                TypeEnum = IndicatorType.TheilSenRegression,
                DisplayName = "Theil-Sen (85)",
                IsEnabled = true,
                SourceIndicatorId = "Base_SMA_For_Chain",
                ParameterObject = new CoreTheilSenRegressionParameter { Period = 85 }
            };

            var candles = CreateTestCandles(150);
            var settings = new List<CoreIndicatorSettings> { baseSma, chainedTheilSen };

            var syncResults = pipeline.CalculateIndicators(candles, settings);
            Assert.True(syncResults["Chained_TheilSen_85"].IsSuccessful);
            Assert.NotNull(syncResults["Chained_TheilSen_85"].MainValues[^1]);

            var asyncResults = await pipeline.CalculateIndicatorsAsync(
                candles,
                settings,
                secondaryCandlesBySymbol: null,
                timeFrame: TimeFrame.D1);
            Assert.True(asyncResults["Chained_TheilSen_85"].IsSuccessful);
            Assert.Equal(syncResults["Chained_TheilSen_85"].MainValues[^1], asyncResults["Chained_TheilSen_85"].MainValues[^1]);
            Assert.Equal(0L, coordinator.CurrentReservedBytes);
        }
        finally
        {
            if (File.Exists(profilePath))
            {
                try { File.Delete(profilePath); } catch { }
            }
        }
    }

    [Fact]
    public async Task CalculateIndicatorsWithDiagnosticsAsync_AggregatesMultipleSoftWarnings()
    {
        string profilePath = Path.Combine(Path.GetTempPath(), $"perf_diag_test_{Guid.NewGuid():N}.json");
        try
        {
            var snapshot = new StockAnalyzer.Core.Models.Settings.HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
            var profileService = new PerformanceProfileService(profilePath, snapshot);
            await profileService.CreateCustomProfileAsync(
                "Low Soft Warn",
                StockAnalyzer.Core.Models.Settings.PerformanceProfile.BuiltInStandardId,
                profileService.ActiveProfile.Parameters with
                {
                    HeavyIndicatorSoftWarningPeriod = 15,
                    MaxIndicatorPeriod = 500
                },
                setActive: true);

            var pipeline = new AnalysisPipelineService(
                pythonService: null,
                indicatorFactory: IndicatorFactory.Default,
                sourceIndicatorService: _sourceIndicatorService,
                performanceProfileService: profileService);

            var candles = CreateTestCandles(80);
            var settings = new List<CoreIndicatorSettings>
            {
                new()
                {
                    Id = "Warn_TheilSen",
                    TypeEnum = IndicatorType.TheilSenRegression,
                    DisplayName = "Theil-Sen (35)",
                    IsEnabled = true,
                    ParameterObject = new CoreTheilSenRegressionParameter { Period = 35 }
                },
                new()
                {
                    Id = "Warn_Hurst",
                    TypeEnum = IndicatorType.HurstExponent,
                    DisplayName = "Hurst (40)",
                    IsEnabled = true,
                    ParameterObject = new CoreHurstExponentParameter { Period = 40 }
                }
            };

            var run = await pipeline.CalculateIndicatorsWithDiagnosticsAsync(
                candles,
                settings,
                secondaryCandlesBySymbol: null,
                timeFrame: TimeFrame.D1);

            Assert.True(run.Results["Warn_TheilSen"].IsSuccessful);
            Assert.True(run.Results["Warn_Hurst"].IsSuccessful);
            Assert.True(run.Diagnostics.EstimatedWorkloadOps > 0);
            Assert.True(run.Diagnostics.Warnings.Count >= 2);
            Assert.Contains(run.Diagnostics.Warnings, w => w.Contains("Theil-Sen"));
            Assert.Contains(run.Diagnostics.Warnings, w => w.Contains("Hurst"));
        }
        finally
        {
            if (File.Exists(profilePath))
            {
                try { File.Delete(profilePath); } catch { }
            }
        }
    }

    [Fact]
    public async Task CalculateIndicatorsWithDiagnosticsAsync_ChainedProfileAware_AcquiresAndReleasesBudgetAsync()
    {
        string profilePath = Path.Combine(Path.GetTempPath(), $"perf_chained_budget_{Guid.NewGuid():N}.json");
        try
        {
            var snapshot = new StockAnalyzer.Core.Models.Settings.HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
            var profileService = new PerformanceProfileService(profilePath, snapshot);
            var coordinator = new ResourceBudgetCoordinator(profileService, explicitCeilingBytes: 1_000_000);
            var pipeline = new AnalysisPipelineService(
                pythonService: null,
                indicatorFactory: IndicatorFactory.Default,
                sourceIndicatorService: _sourceIndicatorService,
                performanceProfileService: profileService,
                resourceBudgetCoordinator: coordinator);

            var candles = CreateTestCandles(100);
            var settings = new List<CoreIndicatorSettings>
            {
                new()
                {
                    Id = "Base_SMA",
                    TypeEnum = IndicatorType.SMA,
                    DisplayName = "SMA (10)",
                    IsEnabled = true,
                    ParameterObject = new CoreSmaParameter { Period = 10 }
                },
                new()
                {
                    Id = "Chained_TheilSen",
                    TypeEnum = IndicatorType.TheilSenRegression,
                    DisplayName = "Theil-Sen (Chained)",
                    IsEnabled = true,
                    SourceIndicatorId = "Base_SMA",
                    ParameterObject = new CoreTheilSenRegressionParameter { Period = 20 }
                }
            };

            var run = await pipeline.CalculateIndicatorsWithDiagnosticsAsync(
                candles,
                settings,
                secondaryCandlesBySymbol: null,
                timeFrame: TimeFrame.D1);

            Assert.True(run.Results["Base_SMA"].IsSuccessful);
            Assert.True(run.Results["Chained_TheilSen"].IsSuccessful, run.Results["Chained_TheilSen"].ErrorMessage);
            Assert.Equal(0L, coordinator.CurrentReservedBytes);
        }
        finally
        {
            if (File.Exists(profilePath))
            {
                try { File.Delete(profilePath); } catch { }
            }
        }
    }
}

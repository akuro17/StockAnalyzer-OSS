using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Statistics;

namespace StockAnalyzer.Core.Tests.Models;

public class DefaultCoreIndicatorSettingsTests
{
    [Fact]
    public void GetDefault_ShouldReturnExpectedNumberOfIndicators()
    {
        var defaults = DefaultCoreIndicatorSettings.GetDefault();
        // 67 base + 3 Polar Coordinate Transform Decomposition indicators
        // + 1 Autocorrelation + 1 EfficiencyRatio + 1 DMI + 1 FDI + 1 TimeAtPrice
        // + 1 ClothoidOscillator + 1 ClothoidMovingAverage + 1 CrossCorrelation + 1 RollingBeta + 1 RollingAlpha
        // + 1 Ratiocator + 1 RollingRSquared + 1 CointegrationSpread + 1 ClassicPivotPoints + 1 PivotPointsAdvanced
        // + 1 StandardDeviation + 1 MassIndex + 1 Donchian (disabled by default, added 2026-10-20)
        // + 1 PairRatio + 1 PairSpread (disabled by default, added 2026-10-28).
        // + 1 CrossTickerDtw + 1 PACF + 1 RankCorrelation (disabled by default, added 2026-11-09).
        // + 1 Keltner (disabled by default, added 2026-11-13).
        // + 1 KST (disabled by default, added 2026-11-13, plan 02 T1).
        // + 1 AnchoredVWAP (disabled by default, added 2026-11-13, plan 02 T5).
        // + 1 ChandelierExit + 1 T3 (disabled by default, added 2026-11-14, plan 03 T1/T2).
        // + 1 McGinleyDynamic + 1 TSI (disabled by default, added 2026-11-14, plan 03 T3/T4).
        // + 1 StochRSI + 1 KVO (disabled by default, added 2026-11-14, plan 03 T5/T6).
        // + 1 VolumeProfileLevels (disabled by default, added 2026-11-14, plan 03 T7).
        // + 1 ParkinsonVolatility + 1 RogersSatchellVolatility (disabled by default, added 2026-11-14, plan 04 T1/T2).
        // + 1 Garch11 (disabled by default, added 2026-11-14, plan 04 T3).
        // + 1 HurstExponent + 1 Entropy (disabled by default, added 2026-11-14, plan 04 T4/T5).
        // + 1 MansfieldRS (disabled by default, added 2026-11-15, plan 09 T1).
        // + 1 McClellanOscillator + 1 MarketBreadth (disabled by default, added 2026-11-15, plan 10 T2/T3).
        // + 1 HarRv (disabled by default, added 2026-11-16, Plan 02 Task 2B).
        // + 1 Bocpd (disabled by default, added 2026-11-16, Plan 04 Task 4B).
        // + 2 GrangerCausality + JohansenCointegration (disabled by default, added 2026-11-16, Plan 05 Task 5A).
        // + 3 SkewnessKurtosis + JarqueBera + LjungBoxQ (disabled by default, added 2026-11-17, statistical functions plan R3).
        // + 2 DownsideDeviation + BipowerVariation (disabled by default, added 2026-11-17, statistical functions plan R4).
        // + 1 ADFStationarity (disabled by default, added 2026-11-17, statistical functions plan R5).
        // + 1 VarianceRatio (disabled by default, added 2026-11-17, statistical functions plan R6).
        // + 3 QuantileBands + TheilSenRegression + CornishFisherVaR (disabled by default, added 2026-11-17, statistical functions plan R7).
        // + 4 Renko + PointAndFigure + Kagi + ThreeLineBreak (disabled by default, added 2026-11-20, block chart overlays plan T4).
        // + 43 candlestick pattern flags CandleBullishMarubozu ... CandleBearishBreakaway (disabled by default, added 2026-11-25, chart patterns plan ChartPatterns56 run 2; rows of PatternFlagIndicatorCatalog).
        // + 6 PatternHeadAndShoulders + PatternDoubleTopBottom + PatternFlag + MarketStructureBos + MarketStructureChoch + MarketStructureHhHl (disabled by default, added 2026-11-25, chart patterns plan run 3).
        // + 3 HarmonicGartley + HarmonicButterfly + HarmonicBat (disabled by default, added 2026-11-25, chart patterns plan run V2-6).
        // + 4 GranvilleBuySignal + GranvilleSellSignal + ElliottWaveImpulse + ElliottWaveCorrective (disabled by default, added 2026-11-25, chart patterns plan run V2-7).
        // + 1 MarketStructureLlLh (disabled by default, added 2026-11-26, U-W10 bearish mirror of MarketStructureHhHl).
        // + 2 Skewness + Kurtosis (disabled by default, SA-SPEC-SKEW-KURT-DIST-001).
        // + 3 KpssStationarity + RollingSharpe + RollingMaxDrawdown (disabled by default, DSL indicator and drawing tool expansion run I-1).
        // + 4 TreynorRatio + InformationRatio + TrackingError + RollingCovariance (disabled by default, DSL indicator and drawing tool expansion run I-2).
        // + 6 TrimmedMA + WinsorizedMA + HuberMA + BiweightMA + GeometricMA + HarmonicMA (disabled by default, DSL expansion run I-3).
        // + 2 PolynomialRegression + NonlinearRegression (disabled by default, DSL expansion run I-4).
        // + 5 OneSampleTTest + TwoSampleTTest + KsTwoSampleTest + MannWhitneyUTest + KlDivergence (disabled by default, DSL expansion run I-5).
        // + 6 SmcMarketStructureShift + SmcLiquiditySweep + SmcOrderBlock + SmcBreakerBlock + SmcFairValueGap + SmcInversionFvg (disabled by default, SMC suite). Canonical specification: ../../../docs/Github/ChartPatterns/02_Market_Structure/SMC_SPEC_VERSION.md.
        // + 4 PatternFlag OHLCV/Formation flags (WilliamsFractal + RsiFailureSwing + SpreadVolume + TripleReversal) + 15 OHLCV indicators (ThrustContinuity ... LiquidityMap).
        // + 7 Split Boundary Breakout indicators (Rectangle, RisingWedge, FallingWedge, AscendingTriangle, DescendingTriangle, SymmetricTriangle, Pennant).
        // + 3 recovered indicators appended after all 7 existing split types.
        // 6 indicator types de-registered from IndicatorFactory/DefaultCoreIndicatorSettings while keeping source files:
        // IchimokuProjections, FibonacciMap, GannMap, LiquidityMap, FailedSwingZone, CupHandle.
        Assert.Equal(250, defaults.Count);
#pragma warning disable CS0618 // Deliberately verifying de-registered CupHandle exclusion
        Assert.DoesNotContain(defaults, s => s.TypeEnum is IndicatorType.IchimokuProjections
            or IndicatorType.FibonacciMap
            or IndicatorType.GannMap
            or IndicatorType.LiquidityMap
            or IndicatorType.FailedSwingZone
            or IndicatorType.CupHandle);
#pragma warning restore CS0618
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.OrderedStructureEvidence));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.OrderedStructureEvidence).ToList();
        Assert.Equal(249, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.ReversalContext));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.ReversalContext).ToList();
        Assert.Equal(248, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.SpreadVolumeEvidence));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.SpreadVolumeEvidence).ToList();
        Assert.Equal(247, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.CalendarMarginals));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.CalendarMarginals).ToList();
        Assert.Equal(246, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.DailyAmdRange));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.DailyAmdRange).ToList();
        Assert.Equal(245, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.SwingRetestLevels));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.SwingRetestLevels).ToList();
        Assert.Equal(244, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.MarketPhaseTransitions));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.MarketPhaseTransitions).ToList();
        Assert.Equal(243, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.DowConfirmation));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.DowConfirmation).ToList();
        Assert.Equal(242, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.MarketPhases));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.MarketPhases).ToList();
        Assert.Equal(241, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.ReversalEvidence));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.ReversalEvidence).ToList();
        Assert.Equal(240, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.StructureConfluence));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.StructureConfluence).ToList();
        Assert.Equal(239, defaults.Count);
        Assert.Single(defaults.Where(s => s.TypeEnum == IndicatorType.NominalCycles));
        defaults = defaults.Where(s => s.TypeEnum != IndicatorType.NominalCycles).ToList();
        Assert.Equal(238, defaults.Count);
        Assert.Equal(237, defaults.Count(s => s.TypeEnum != IndicatorType.DailyAmd));
        var beforeSplitBoundary = defaults.Where(s => !StockAnalyzer.Core.Models.Indicators.Ohlcv.CoreBoundaryPatternIndicatorBase.IsBoundaryPatternType(s.TypeEnum)).ToArray();
        Assert.Equal(231, beforeSplitBoundary.Length);
        var beforeDailyAmd = beforeSplitBoundary.Where(s => s.TypeEnum != IndicatorType.DailyAmd).ToArray();
        Assert.Equal(230, beforeDailyAmd.Length);
    }

#pragma warning disable CS0618 // Deliberately testing legacy CupHandle parameter conflict metadata
    [Theory]
    [InlineData(322, nameof(CoreCupHandleParameter), nameof(IndicatorType.CupHandle))]
    [InlineData(323, nameof(CoreFailedSwingZoneParameter), nameof(IndicatorType.FailedSwingZone))]
    [InlineData(324, nameof(CoreDailyAmdParameter), nameof(IndicatorType.DailyAmd))]
    public void AutoHeal_RejectsIdentifiableLegacyCollisionBeforeMutation(int storedType, string parameterType, string legacyName)
    {
        byte[] source = JsonSerializer.SerializeToUtf8Bytes(new
        {
            SchemaVersion = 2,
            Indicators = new[] { new { TypeEnum = storedType, ParameterObject = new Dictionary<string, string> { ["$type"] = parameterType } } }
        });
        using var reader = new WorkspaceSerializationService();
        var workspace = Assert.IsType<WorkspaceSettings>(reader.Deserialize(source));
        var setting = Assert.Single(workspace.Indicators);
        Assert.Equal(parameterType, setting.ParameterObject?.GetType().Name);
        var options = WorkspaceSerializationService.SharedJsonOptions;
        string before = JsonSerializer.Serialize(setting, options);
        string reason = $"Stored indicator type conflicts with its parameter type (legacy {legacyName}); automatic migration is not supported.";
        Assert.Equal(reason, Assert.Throws<System.InvalidOperationException>(() => DefaultCoreIndicatorSettings.AutoHeal(setting)).Message);
        Assert.Equal(before, JsonSerializer.Serialize(setting, options));
        var warning = Assert.Single(WorkspaceSettingsNormalizer.Normalize(workspace));
        Assert.Equal(WorkspaceWarningSeverity.Lossy, warning.Severity);
        Assert.Contains(reason, warning.Message);
        Assert.Empty(workspace.Indicators);
    }

    [Theory]
    [InlineData(322, nameof(IndicatorType.CupHandle), false)]
    [InlineData(323, nameof(IndicatorType.FailedSwingZone), false)]
    [InlineData(324, nameof(IndicatorType.DailyAmd), false)]
    [InlineData(322, nameof(IndicatorType.CupHandle), true)]
    [InlineData(323, nameof(IndicatorType.FailedSwingZone), true)]
    [InlineData(324, nameof(IndicatorType.DailyAmd), true)]
    public async Task SavedList_RejectsLegacyCollisionWithoutChangingEitherFile(int id, string legacyName, bool driver)
    {
        string path = Path.Combine(Path.GetTempPath(), $"indicator-conflict-{Guid.NewGuid():N}.json");
        string backup = path + ".corrupted";
        byte[] source = JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            new { Id = "valid", TypeEnum = (int)IndicatorType.SMA, ParameterObject = new Dictionary<string, string> { ["$type"] = nameof(CoreSmaParameter) } },
            new { Id = "old", TypeEnum = id, ParameterObject = new Dictionary<string, string> { ["$type"] = $"Core{legacyName}Parameter" } }
        });
        byte[] prior = { 9, 8, 7 };
        string reason = $"Stored indicator type conflicts with its parameter type (legacy {legacyName}); automatic migration is not supported.";
        IDisposable Open() => driver ? new DynamicPeriodDriverService(path) : new SourceIndicatorService(path);
        try
        {
            File.WriteAllBytes(path, source);
            foreach (bool hasBackup in new[] { false, true })
            {
                if (hasBackup) File.WriteAllBytes(backup, prior);
                Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() => { using var store = Open(); }).Message);

                // A transient first read permits construction. Each subsequent read or write must still refuse.
                IDisposable service;
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) service = Open();
                using (service)
                {
                    var setting = IndicatorFactory.CreateStatic(IndicatorType.SMA)!.GetDefaultSettings();
                    Func<Task> read, save, delete;
                    if (service is DynamicPeriodDriverService d)
                    {
                        read = () => d.GetDynamicPeriodDriversAsync();
                        save = () => d.SaveDynamicPeriodDriverAsync(setting);
                        delete = () => d.DeleteDynamicPeriodDriverAsync("valid");
                    }
                    else
                    {
                        var s = (SourceIndicatorService)service;
                        read = () => s.GetSourceIndicatorsAsync();
                        save = () => s.SaveSourceIndicatorAsync(setting);
                        delete = () => s.DeleteSourceIndicatorAsync("valid");
                    }
                    Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(read)).Message);
                    Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(save)).Message);
                    Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(delete)).Message);
                }
                Assert.Equal(source, File.ReadAllBytes(path));
                if (hasBackup) Assert.Equal(prior, File.ReadAllBytes(backup));
                else Assert.False(File.Exists(backup));
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(backup);
        }
    }

    [Theory]
    [InlineData(322, nameof(IndicatorType.CupHandle), false)]
    [InlineData(323, nameof(IndicatorType.FailedSwingZone), false)]
    [InlineData(324, nameof(IndicatorType.DailyAmd), false)]
    [InlineData(322, nameof(IndicatorType.CupHandle), true)]
    [InlineData(323, nameof(IndicatorType.FailedSwingZone), true)]
    [InlineData(324, nameof(IndicatorType.DailyAmd), true)]
    public async Task SavedList_RecognizedLegacyConflictRefusesCachedReadsUntilSuccessfulReload(int id, string legacyName, bool driver)
    {
        string path = Path.Combine(Path.GetTempPath(), $"indicator-conflict-reload-{Guid.NewGuid():N}.json");
        string backup = path + ".corrupted";
        var valid = new { Id = "valid", TypeEnum = (int)IndicatorType.SMA, ParameterObject = new Dictionary<string, string> { ["$type"] = nameof(CoreSmaParameter) } };
        byte[] source = JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            valid, new { Id = "old", TypeEnum = id, ParameterObject = new Dictionary<string, string> { ["$type"] = $"Core{legacyName}Parameter" } }
        });
        byte[] prior = { 9, 8, 7 };
        string reason = $"Stored indicator type conflicts with its parameter type (legacy {legacyName}); automatic migration is not supported.";
        try
        {
            File.WriteAllBytes(path, source);
            File.WriteAllBytes(backup, prior);
            IDisposable service;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                service = driver ? new DynamicPeriodDriverService(path) : new SourceIndicatorService(path);
            using (service)
            {
                Func<Task<IReadOnlyList<CoreIndicatorSettings>>> read;
                Func<IReadOnlyList<CoreIndicatorSettings>> all;
                Func<string, CoreIndicatorSettings?> single;
                Func<Task> save, delete;
                var setting = IndicatorFactory.CreateStatic(IndicatorType.SMA)!.GetDefaultSettings();
                if (service is DynamicPeriodDriverService d)
                {
                    read = d.GetDynamicPeriodDriversAsync;
                    all = d.GetDynamicPeriodDrivers;
                    single = d.GetDynamicPeriodDriver;
                    save = () => d.SaveDynamicPeriodDriverAsync(setting);
                    delete = () => d.DeleteDynamicPeriodDriverAsync("valid");
                }
                else
                {
                    var s = (SourceIndicatorService)service;
                    read = s.GetSourceIndicatorsAsync;
                    all = s.GetSourceIndicators;
                    single = s.GetSourceIndicator;
                    save = () => s.SaveSourceIndicatorAsync(setting);
                    delete = () => s.DeleteSourceIndicatorAsync("valid");
                }

                // Ordinary transient read failure has not identified a legacy conflict.
                Assert.Empty(all());
                Assert.Null(single("valid"));
                Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(read)).Message);
                Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() => { _ = all(); }).Message);
                Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() => { _ = single("valid"); }).Message);

                Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(save)).Message);
                Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(delete)).Message);

                // A subsequent transient read may not erase the known refusal.
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(read)).Message);
                    await Assert.ThrowsAsync<IOException>(save);
                    await Assert.ThrowsAsync<IOException>(delete);
                    Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() => { _ = all(); }).Message);
                    Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() => { _ = single("valid"); }).Message);
                }
                Assert.Equal(source, File.ReadAllBytes(path));
                Assert.Equal(prior, File.ReadAllBytes(backup));

                // An operator replaces the synthetic input with valid settings; the next async read recovers.
                byte[] repaired = JsonSerializer.SerializeToUtf8Bytes(new[] { valid });
                File.WriteAllBytes(path, repaired);
                Assert.Equal("valid", Assert.Single(await read()).Id);
                Assert.Equal("valid", Assert.Single(all()).Id);
                Assert.Equal("valid", single("valid")!.Id);
                Assert.Null(single("missing"));
                Assert.Equal(repaired, File.ReadAllBytes(path));
                Assert.Equal(prior, File.ReadAllBytes(backup));
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(backup);
        }
    }

    [Fact]
    public async Task SavedList_StillQuarantinesInvalidJson()
    {
        string path = Path.Combine(Path.GetTempPath(), $"indicator-corrupt-{Guid.NewGuid():N}.json");
        string backup = path + ".corrupted";
        try
        {
            File.WriteAllText(path, "[invalid");
            File.WriteAllText(backup, "older copy");
            using var service = new SourceIndicatorService(path);
            Assert.Empty(await service.GetSourceIndicatorsAsync());
            Assert.Equal("[invalid", File.ReadAllText(path));
            Assert.Equal("[invalid", File.ReadAllText(backup));
        }
        finally
        {
            File.Delete(path);
            File.Delete(backup);
        }
    }

    [Theory]
    [InlineData(322, IndicatorType.Rectangle)]
    [InlineData(323, IndicatorType.RisingWedge)]
    [InlineData(324, IndicatorType.FallingWedge)]
    [InlineData(325, IndicatorType.AscendingTriangle)]
    [InlineData(326, IndicatorType.DescendingTriangle)]
    [InlineData(327, IndicatorType.SymmetricTriangle)]
    [InlineData(328, IndicatorType.Pennant)]
    [InlineData(331, IndicatorType.DailyAmd)]
    public void AutoHeal_PreservesCurrentNumericTypesWithOrWithoutSavedParameters(int value, IndicatorType type)
    {
        Assert.Equal(value, (int)type);
        using var reader = new WorkspaceSerializationService();
        var valid = IndicatorFactory.CreateStatic(type)!.GetDefaultSettings();
        foreach (bool omitParameters in new[] { false, true })
        {
            if (omitParameters) valid.ParameterObject = null;
            var fixture = new WorkspaceSettings { Indicators = { valid } };
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(fixture, WorkspaceSerializationService.SharedJsonOptions);
            var restored = Assert.IsType<WorkspaceSettings>(reader.Deserialize(data));
            Assert.DoesNotContain(WorkspaceSettingsNormalizer.Normalize(restored), w => w.Severity == WorkspaceWarningSeverity.Lossy);
            var item = Assert.Single(restored.Indicators);
            Assert.Equal(type, item.TypeEnum);
            Assert.IsType(IndicatorFactory.CreateStatic(type)!.GetDefaultSettings().ParameterObject!.GetType(), item.ParameterObject);
        }
    }

    [Fact]
    public void GetDefault_AllIndicators_ShouldHaveNonNullTypeEnum()
    {
        var defaults = DefaultCoreIndicatorSettings.GetDefault();
        foreach (var setting in defaults)
        {
            Assert.NotNull(setting.TypeEnum);
        }
    }

    [Fact]
    public void GetDefault_AllParameterizedIndicators_ShouldHaveNonNullParameterObject()
    {
        // Indicators listed here intentionally have no parameter object
        var parameterlessTypes = new[]
        {
            IndicatorType.Volume, IndicatorType.PVT, IndicatorType.VPT, IndicatorType.OBV,
            IndicatorType.VWAP,
            IndicatorType.TrueHigh, IndicatorType.TrueLow, IndicatorType.TrueRange,
            IndicatorType.Price,
            IndicatorType.ClassicPivotPoints
        };
        var defaults = DefaultCoreIndicatorSettings.GetDefault()
            .Where(s => !parameterlessTypes.Contains(s.TypeEnum!.Value));
        foreach (var setting in defaults)
        {
            Assert.NotNull(setting.ParameterObject);
        }
    }

    [Theory]
    [InlineData(IndicatorType.PolarAmplitudeRatio)]
    [InlineData(IndicatorType.PolarPhase)]
    public void GetDefault_PolarIndicators_AreDisabledUntilExplicitlyEnabled(IndicatorType type)
    {
        var setting = DefaultCoreIndicatorSettings.GetDefault()
            .Single(s => s.TypeEnum == type);

        Assert.False(setting.IsEnabled);
        Assert.NotNull(setting.ParameterObject);
    }

    [Fact]
    public void GetDefault_SmaDefaults_ShouldMatchConstants()
    {
        var sma = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.SMA);

        var param = Assert.IsType<CoreSmaParameter>(sma.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.SmaPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.SmaColor.R, sma.Color.R);
        Assert.Equal(IndicatorDefaultConstants.SmaColor.G, sma.Color.G);
        Assert.Equal(IndicatorDefaultConstants.SmaColor.B, sma.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultOverlayThickness, sma.Thickness);
    }

    [Fact]
    public void GetDefault_EmaDefaults_ShouldMatchConstants()
    {
        var ema = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.EMA);

        var param = Assert.IsType<CoreEmaParameter>(ema.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.EmaPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.EmaColor.R, ema.Color.R);
    }

    [Fact]
    public void GetDefault_KamaDefaults_ShouldMatchConstants()
    {
        var kama = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.KAMA);

        var param = Assert.IsType<CoreKamaParameter>(kama.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.KamaPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.KamaFastPeriod, param.Fast);
        Assert.Equal(IndicatorDefaultConstants.KamaSlowPeriod, param.Slow);
        Assert.Equal(IndicatorDefaultConstants.KamaColor.R, kama.Color.R);
        Assert.Equal(IndicatorDefaultConstants.KamaColor.G, kama.Color.G);
        Assert.Equal(IndicatorDefaultConstants.KamaColor.B, kama.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultOverlayThickness, kama.Thickness);
        Assert.True(kama.IsOverlay);
    }

    [Fact]
#pragma warning disable CS0618 // Deliberately testing the deprecated (Obsolete) enum member
    public void GetDefault_Ama_ShouldNotBeRegisteredInDefaults()
    {
        var defaults = DefaultCoreIndicatorSettings.GetDefault();
        Assert.DoesNotContain(defaults, s => s.TypeEnum == IndicatorType.AMA);
    }

    [Fact]
    public void GetDefault_ThreeLineBreakSignal_ShouldNotBeRegisteredInDefaults()
    {
        var defaults = DefaultCoreIndicatorSettings.GetDefault();
        Assert.DoesNotContain(defaults, s => s.TypeEnum == IndicatorType.ThreeLineBreakSignal);
    }

    [Fact]
    public void GetDefault_CupHandle_ShouldNotBeRegisteredInDefaults()
    {
        var defaults = DefaultCoreIndicatorSettings.GetDefault();
        Assert.DoesNotContain(defaults, s => s.TypeEnum == IndicatorType.CupHandle);
    }
#pragma warning restore CS0618


    [Fact]
    public void GetDefault_BollingerDefaults_ShouldMatchConstants()
    {
        var bb = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.BB);

        var param = Assert.IsType<CoreBollingerBandsParameter>(bb.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.BollingerPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.BollingerStdDevMultiplier, param.StdDevMultiplier);
        Assert.Equal(2, bb.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_RsiDefaults_ShouldMatchConstants()
    {
        var rsi = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.RSI);

        var param = Assert.IsType<CoreRsiParameter>(rsi.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.RsiPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.RsiMinValue, rsi.MinValue);
        Assert.Equal(IndicatorDefaultConstants.RsiMaxValue, rsi.MaxValue);
        Assert.False(rsi.IsOverlay);
    }

    [Fact]
    public void GetDefault_ParabolicSarDefaults_ShouldMatchConstants()
    {
        var psar = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.ParabolicSAR);

        var param = Assert.IsType<CoreParabolicSarParameter>(psar.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.ParabolicAccelerationStart, param.AccelerationStart);
        Assert.Equal(IndicatorDefaultConstants.ParabolicAccelerationStep, param.AccelerationStep);
        Assert.Equal(IndicatorDefaultConstants.ParabolicAccelerationMax, param.AccelerationMax);
        Assert.True(psar.IsOverlay);
        Assert.True(psar.UseUpDownColors);
    }

    [Fact]
    public void GetDefault_VolumeProfileDefaults_ShouldMatchConstants()
    {
        var vp = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.VolumeProfile);

        var param = Assert.IsType<CoreVolumeProfileParameter>(vp.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.VolumeProfilePeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.VolumeProfileRowCount, param.RowCount);
        Assert.Equal(IndicatorDefaultConstants.VolumeProfileOpacity, param.Opacity);
        Assert.True(vp.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Chart, vp.Category);

        // AutoHeal verification: healing fixes IsOverlay, Category, and clears OverlayPanelId
        var corrupted = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.VolumeProfile,
            IsOverlay = false,
            Category = CoreIndicatorCategory.Volume,
            OverlayPanelId = "Panel1"
        };
        DefaultCoreIndicatorSettings.AutoHeal(corrupted);
        Assert.True(corrupted.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Chart, corrupted.Category);
        Assert.Null(corrupted.OverlayPanelId);
    }

    [Fact]
    public void GetDefault_PrimeNumberBandsDefaults_ShouldMatchConstants()
    {
        var pnb = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.PrimeNumberBands);

        var param = Assert.IsType<CorePrimeNumberBandsParameter>(pnb.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.PrimeNumberBandsPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.PrimeNumberBandsScaleMultiplier, param.ScaleMultiplier);
        Assert.True(pnb.IsOverlay);
        Assert.Equal(2, pnb.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_FFTCycleDefaults_ShouldMatchConstants()
    {
        var fftCycle = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.FFTCycle);

        Assert.IsType<CoreFFTCycleParameter>(fftCycle.ParameterObject);
        Assert.False(fftCycle.IsOverlay);
        Assert.Equal(3, fftCycle.SeriesColors.Count);
        Assert.Contains(fftCycle.SeriesColors, c => c.TargetSeries.Contains("Main") && c.DisplayName == "FFT Cycle");
        Assert.Contains(fftCycle.SeriesColors, c => c.TargetSeries.Contains("CycleStrength") && c.DisplayName == "FFT Cycle Strength");
        Assert.Contains(fftCycle.SeriesColors, c => c.TargetSeries.Contains("Oscillator") && c.DisplayName == "FFT Cycle Oscillator");
    }

    [Fact]
    public void GetDefault_IfftInstantaneousPhaseDefaults_ShouldMatchConstants()
    {
        var phase = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.IFFTInstantaneousPhase);

        Assert.IsType<CoreIfftInstantaneousPhaseParameter>(phase.ParameterObject);
        Assert.False(phase.IsOverlay);
        // SineWave/LeadSine are sin()-bounded to exactly [-1, +1]; the panel's Y axis is fixed
        // to that range so it never auto-scales to a different window based on visible data.
        Assert.Equal(IndicatorDefaultConstants.IfftInstantaneousPhaseSineMinValue, phase.MinValue);
        Assert.Equal(IndicatorDefaultConstants.IfftInstantaneousPhaseSineMaxValue, phase.MaxValue);
        // "Phase" (Main, 0-360 deg) is deliberately absent: IndicatorRenderer suppresses it from
        // the chart (its scale would dominate the sub-panel's Y axis and hide SineWave/LeadSine),
        // so it must not appear in the settings dialogs' per-series color list either.
        Assert.Equal(2, phase.SeriesColors.Count);
        Assert.DoesNotContain(phase.SeriesColors, c => c.TargetSeries.Contains("Main"));
        Assert.Contains(phase.SeriesColors, c => c.TargetSeries.Contains("SineWave") && c.DisplayName == "Sine Wave");
        Assert.Contains(phase.SeriesColors, c => c.TargetSeries.Contains("LeadSine") && c.DisplayName == "Lead Sine");
    }

    [Fact]
    public void GetDefault_PolarCycleAngularFrequencyDefaults_ShouldExposeMainPlusTwoDiagnosticSeries()
    {
        var polar = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.PolarCycleAngularFrequency);

        Assert.IsType<CorePolarCycleAngularFrequencyParameter>(polar.ParameterObject);
        Assert.False(polar.IsOverlay);
        // Main (cycle angular frequency) + PhaseAngularVelocity + PhaseFrequencyError diagnostics,
        // all on the same rad/bar sub-panel (no fixed Y range).
        Assert.Null(polar.MinValue);
        Assert.Null(polar.MaxValue);
        Assert.Equal(3, polar.SeriesColors.Count);
        Assert.Contains(polar.SeriesColors, c => c.TargetSeries.Contains("Main") && c.DisplayName == "Polar Cycle Angular Frequency");
        Assert.Contains(polar.SeriesColors, c => c.TargetSeries.Contains("PhaseAngularVelocity") && c.DisplayName == "Phase Angular Velocity");
        Assert.Contains(polar.SeriesColors, c => c.TargetSeries.Contains("PhaseFrequencyError") && c.DisplayName == "Phase Frequency Error");
    }

    [Fact]
    public void GetDefault_AdaptiveRsiDefaults_ShouldMatchConstants()
    {
        var adaptiveRsi = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.AdaptiveRSI);

        var param = Assert.IsType<CoreAdaptiveRsiParameter>(adaptiveRsi.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.AdaptiveRsiDefaultWindowSize, param.WindowSize);
        Assert.Equal(IndicatorDefaultConstants.AdaptiveRsiDefaultPeriod, param.DefaultPeriod);
        Assert.Equal(IndicatorDefaultConstants.AdaptiveRsiMinPeriod, param.MinPeriod);
        Assert.Equal(IndicatorDefaultConstants.AdaptiveRsiMaxPeriod, param.MaxPeriod);
        Assert.False(adaptiveRsi.IsOverlay);
        Assert.Equal(2, adaptiveRsi.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_HilbertTransformDefaults_ShouldMatchConstants()
    {
        var ht = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.HilbertTransform);

        var param = Assert.IsType<CoreHilbertTransformParameter>(ht.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.HilbertTransformDefaultPeriod, param.DefaultPeriod);
        Assert.Equal(IndicatorDefaultConstants.HilbertTransformMinPeriod, param.MinPeriod);
        Assert.Equal(IndicatorDefaultConstants.HilbertTransformMaxPeriod, param.MaxPeriod);
        Assert.Equal(IndicatorDefaultConstants.HilbertTransformDefaultSmoothBeta, param.SmoothBeta);
        Assert.Equal(IndicatorDefaultConstants.HilbertTransformDefaultDeltaLimit, param.DeltaLimit);
        Assert.False(ht.IsOverlay);
        Assert.Equal(3, ht.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_HilbertSineDefaults_ShouldMatchConstants()
    {
        var hs = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.HilbertSine);

        var param = Assert.IsType<CoreHilbertSineParameter>(hs.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.HilbertTransformDefaultPeriod, param.DefaultPeriod);
        Assert.False(hs.IsOverlay);
        Assert.Equal(IndicatorDefaultConstants.HilbertSineMinValue, hs.MinValue);
        Assert.Equal(IndicatorDefaultConstants.HilbertSineMaxValue, hs.MaxValue);
        Assert.Equal(2, hs.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_HilbertTrendlineDefaults_ShouldMatchConstants()
    {
        var ht = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.HilbertTrendline);

        var param = Assert.IsType<CoreHilbertTrendlineParameter>(ht.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.HilbertTransformDefaultPeriod, param.DefaultPeriod);
        Assert.True(ht.IsOverlay);
        Assert.Single(ht.SeriesColors);
    }

    [Fact]
    public void GetDefault_HilbertTrendModeDefaults_ShouldMatchConstants()
    {
        var htm = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.HilbertTrendMode);

        var param = Assert.IsType<CoreHilbertTrendModeParameter>(htm.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.HilbertTransformDefaultPeriod, param.DefaultPeriod);
        Assert.Equal(IndicatorDefaultConstants.HilbertTrendModeDefaultStabilityThreshold, param.StabilityThreshold);
        Assert.False(htm.IsOverlay);
        Assert.Equal(IndicatorDefaultConstants.HilbertTrendModeMinValue, htm.MinValue);
        Assert.Equal(IndicatorDefaultConstants.HilbertTrendModeMaxValue, htm.MaxValue);
        Assert.Single(htm.SeriesColors);
    }

    [Fact]
    public void GetDefault_VwapDefaults_ShouldMatchConstants()
    {
        var vwap = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.VWAP);

        // Plan 02 T4: the parameter object exists now (ResetPeriod, ShowBands, StdDevMultiplier); its defaults reproduce the old cumulative VWAP.
        var parameter = Assert.IsType<CoreVwapParameter>(vwap.ParameterObject);
        Assert.Equal(VwapResetPeriod.Cumulative, parameter.ResetPeriod);
        Assert.False(parameter.ShowBands);
        Assert.Equal(PriceType.Typical, vwap.PriceSource);
        Assert.True(vwap.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Volume, vwap.Category);
    }

    [Fact]
    public void AutoHeal_WithLegacyFftCyclePeriodDisplayName_MigratesToFftCycle()
    {
        // Arrange legacy instance loaded from old workspace JSON
        var legacyFftCycle = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.FFTCycle,
            SeriesColors = new System.Collections.ObjectModel.ObservableCollection<SeriesColorConfig>
            {
                new SeriesColorConfig { Name = "Period", DisplayName = "FFT Cycle Period", Color = IndicatorDefaultConstants.FftCycleColor, TargetSeries = new System.Collections.Generic.List<string> { "Main" } },
                new SeriesColorConfig { Name = "Strength", DisplayName = "FFT Cycle Strength", Color = IndicatorDefaultConstants.FftCycleStrengthColor, TargetSeries = new System.Collections.Generic.List<string> { "CycleStrength" } },
                new SeriesColorConfig { Name = "Oscillator", DisplayName = "FFT Cycle Oscillator", Color = IndicatorDefaultConstants.FftCycleOscillatorColor, TargetSeries = new System.Collections.Generic.List<string> { "Oscillator" } }
            }
        };

        // Act
        DefaultCoreIndicatorSettings.AutoHeal(legacyFftCycle);

        // Assert
        var periodConfig = legacyFftCycle.SeriesColors.First(c => c.Name == "Period");
        Assert.Equal("FFT Cycle", periodConfig.DisplayName);
    }

    [Fact]
    public void AutoHeal_WithLegacyIfftInstantaneousPhaseMissingRange_BackfillsMinAndMaxValue()
    {
        // Arrange: an instance persisted (workspace/template JSON) before the -1..1 fixed
        // range was added to the defaults -- MinValue/MaxValue are still null, which without
        // healing keeps the panel auto-scaling forever even after the app is rebuilt.
        var legacyPhase = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.IFFTInstantaneousPhase,
            SeriesColors = new System.Collections.ObjectModel.ObservableCollection<SeriesColorConfig>
            {
                new SeriesColorConfig { Name = "SineWave", DisplayName = "Sine Wave", Color = IndicatorDefaultConstants.IfftInstantaneousPhaseSineColor, TargetSeries = new System.Collections.Generic.List<string> { "SineWave" } },
                new SeriesColorConfig { Name = "LeadSine", DisplayName = "Lead Sine", Color = IndicatorDefaultConstants.IfftInstantaneousPhaseLeadSineColor, TargetSeries = new System.Collections.Generic.List<string> { "LeadSine" } }
            }
        };
        Assert.Null(legacyPhase.MinValue);
        Assert.Null(legacyPhase.MaxValue);

        // Act
        DefaultCoreIndicatorSettings.AutoHeal(legacyPhase);

        // Assert
        Assert.Equal(IndicatorDefaultConstants.IfftInstantaneousPhaseSineMinValue, legacyPhase.MinValue);
        Assert.Equal(IndicatorDefaultConstants.IfftInstantaneousPhaseSineMaxValue, legacyPhase.MaxValue);
    }

    [Fact]
    public void AutoHeal_WithUserCustomizedMinMaxValue_DoesNotOverwriteExistingValue()
    {
        // Arrange: the user manually customized the fixed range in the Indicator Properties
        // dialog. AutoHeal must never clobber an explicit, already-set value.
        var customizedPhase = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.IFFTInstantaneousPhase,
            MinValue = -2m,
            MaxValue = 2m
        };

        // Act
        DefaultCoreIndicatorSettings.AutoHeal(customizedPhase);

        // Assert
        Assert.Equal(-2m, customizedPhase.MinValue);
        Assert.Equal(2m, customizedPhase.MaxValue);
    }

    [Fact]
    public void AutoHeal_WithLegacyNullParameterObject_OnTypeWithoutStaticDefaultEntry_BackfillsFromReflectionFallback()
    {
        // Arrange: CMO has no DefaultCoreIndicatorSettings entry, so before the catalog-select fix
        // (DynamicPeriodDriverRegistrationViewModel.OnSelectedCatalogItemChanged) existed, instances
        // registered from its catalog were persisted with a permanently null ParameterObject - leaving
        // Period un-editable forever, even after the app was rebuilt with the fix, because that fix only
        // runs on a fresh catalog selection, never when a previously-saved instance is reloaded from disk.
        var legacyCmo = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.CMO,
            ParameterObject = null
        };

        // Act
        DefaultCoreIndicatorSettings.AutoHeal(legacyCmo);

        // Assert
        var param = Assert.IsType<CoreSmaParameter>(legacyCmo.ParameterObject);
        Assert.Equal(14, param.Period);
    }

    [Fact]
    public void AutoHeal_WithExistingParameterObject_DoesNotOverwriteIt()
    {
        // Arrange: AutoHeal must never clobber a ParameterObject the user already configured.
        var cmo = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.CMO,
            ParameterObject = new CoreSmaParameter { Period = 42 }
        };

        // Act
        DefaultCoreIndicatorSettings.AutoHeal(cmo);

        // Assert
        var param = Assert.IsType<CoreSmaParameter>(cmo.ParameterObject);
        Assert.Equal(42, param.Period);
    }

    [Fact]
    public void AutoHeal_WithNullParameterObject_OnTrulyParameterlessType_StaysNull()
    {
        // Arrange: TrueHigh has no configurable parameters at all (it is registered with ParameterObject = null) - the
        // reflection fallback must also yield null for it, so AutoHeal must not fabricate a parameter object where none
        // belongs. (This test used VWAP until plan 02 T4 gave VWAP its parameters.)
        var legacy = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.TrueHigh,
            ParameterObject = null
        };

        // Act
        DefaultCoreIndicatorSettings.AutoHeal(legacy);

        // Assert
        Assert.Null(legacy.ParameterObject);
    }

    [Fact]
    public void AutoHeal_WithNullParameterObject_OnASavedVwap_BackfillsTheCumulativeDefault()
    {
        // A VWAP saved before plan 02 T4 has no parameter object; it gets the defaults that reproduce its old output.
        var legacyVwap = new CoreIndicatorSettings { TypeEnum = IndicatorType.VWAP, ParameterObject = null };

        DefaultCoreIndicatorSettings.AutoHeal(legacyVwap);

        var parameter = Assert.IsType<CoreVwapParameter>(legacyVwap.ParameterObject);
        Assert.Equal(VwapResetPeriod.Cumulative, parameter.ResetPeriod);
        Assert.False(parameter.ShowBands);
    }

    [Fact]
    public void GetDefault_HmmDefaults_ShouldMatchConstants()
    {
        var hmm = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.HiddenMarkovModel);

        var param = Assert.IsType<CoreHmmParameter>(hmm.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.HmmStates, param.States);
        Assert.Equal(IndicatorDefaultConstants.HmmPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.HmmMaxIterations, param.MaxIterations);
        Assert.Equal(IndicatorDefaultConstants.HmmTolerance, param.Tolerance);
        Assert.Equal(IndicatorDefaultConstants.HmmColor.R, hmm.Color.R);
        Assert.Equal(IndicatorDefaultConstants.HmmColor.G, hmm.Color.G);
        Assert.Equal(IndicatorDefaultConstants.HmmColor.B, hmm.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultSubPanelThickness, hmm.Thickness);
        Assert.Equal(IndicatorDefaultConstants.HmmMinValue, hmm.MinValue);
        Assert.Equal(IndicatorDefaultConstants.HmmMaxValue, hmm.MaxValue);
        Assert.False(hmm.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Math, hmm.Category);
    }

    [Fact]
    public void GetDefault_CorrelationDefaults_ShouldMatchConstants()
    {
        var corr = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.Correlation);

        var param = Assert.IsType<CoreCorrelationParameter>(corr.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.CorrelationPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.CorrelationColor.R, corr.Color.R);
        Assert.Equal(IndicatorDefaultConstants.CorrelationColor.G, corr.Color.G);
        Assert.Equal(IndicatorDefaultConstants.CorrelationColor.B, corr.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultSubPanelThickness, corr.Thickness);
        Assert.Equal(IndicatorDefaultConstants.CorrelationMinValue, corr.MinValue);
        Assert.Equal(IndicatorDefaultConstants.CorrelationMaxValue, corr.MaxValue);
        Assert.False(corr.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Other, corr.Category);
    }

    [Fact]
    public void GetDefault_FrechetOscillatorDefaults_ShouldMatchConstants()
    {
        var frechet = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.FrechetOscillator);

        var param = Assert.IsType<CoreFrechetOscillatorParameter>(frechet.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.FrechetOscillatorDefaultPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.FrechetOscillatorDefaultLag, param.Lag);
        Assert.Equal(IndicatorDefaultConstants.FrechetOscillatorColor.R, frechet.Color.R);
        Assert.Equal(IndicatorDefaultConstants.FrechetOscillatorColor.G, frechet.Color.G);
        Assert.Equal(IndicatorDefaultConstants.FrechetOscillatorColor.B, frechet.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultSubPanelThickness, frechet.Thickness);
        Assert.False(frechet.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Oscillator, frechet.Category);
    }

    [Fact]
    public void GetDefault_SsaDefaults_ShouldMatchConstants()
    {
        var ssa = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.SSA);

        var param = Assert.IsType<CoreSSAParameter>(ssa.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.SsaDefaultWindowSize, param.WindowSize);
        Assert.Equal(IndicatorDefaultConstants.SsaDefaultEmbeddingDimension, param.EmbeddingDimension);
        Assert.Equal(IndicatorDefaultConstants.SsaDefaultNumComponents, param.NumComponents);
        Assert.Equal(IndicatorDefaultConstants.SsaColor.R, ssa.Color.R);
        Assert.Equal(IndicatorDefaultConstants.SsaColor.G, ssa.Color.G);
        Assert.Equal(IndicatorDefaultConstants.SsaColor.B, ssa.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultOverlayThickness, ssa.Thickness);
        Assert.True(ssa.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Trend, ssa.Category);
    }

    [Fact]
    public void GetDefault_SsaResidualBandDefaults_ShouldMatchConstants()
    {
        var ssaBand = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.SSAResidualBand);

        var param = Assert.IsType<CoreSSAResidualBandParameter>(ssaBand.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.SsaResidualBandDefaultWindowSize, param.WindowSize);
        Assert.Equal(IndicatorDefaultConstants.SsaResidualBandDefaultEmbeddingDimension, param.EmbeddingDimension);
        Assert.Equal(IndicatorDefaultConstants.SsaResidualBandDefaultNumComponents, param.NumComponents);
        Assert.Equal(IndicatorDefaultConstants.SsaResidualBandDefaultMultiplier, param.Multiplier);
        Assert.Equal(IndicatorDefaultConstants.SsaResidualBandCenterColor.R, ssaBand.Color.R);
        Assert.Equal(IndicatorDefaultConstants.DefaultBandThickness, ssaBand.Thickness);
        Assert.True(ssaBand.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Volatility, ssaBand.Category);
        Assert.Equal(2, ssaBand.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_SsaCycleDefaults_ShouldMatchConstants()
    {
        var ssaCycle = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.SSACycle);

        var param = Assert.IsType<CoreSSACycleParameter>(ssaCycle.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.SsaCycleDefaultWindowSize, param.WindowSize);
        Assert.Equal(IndicatorDefaultConstants.SsaCycleDefaultEmbeddingDimension, param.EmbeddingDimension);
        Assert.Equal(IndicatorDefaultConstants.SsaCycleDefaultDeltaPair, param.DeltaPair);
        Assert.Equal(IndicatorDefaultConstants.SsaCycleColor.R, ssaCycle.Color.R);
        Assert.Equal(IndicatorDefaultConstants.DefaultSubPanelThickness, ssaCycle.Thickness);
        Assert.False(ssaCycle.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Oscillator, ssaCycle.Category);
        Assert.Equal(4, ssaCycle.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_SsaEntropyDefaults_ShouldMatchConstants()
    {
        var ssaEntropy = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.SSAEntropy);

        var param = Assert.IsType<CoreSSAEntropyParameter>(ssaEntropy.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.SsaEntropyDefaultWindowSize, param.WindowSize);
        Assert.Equal(IndicatorDefaultConstants.SsaEntropyDefaultEmbeddingDimension, param.EmbeddingDimension);
        Assert.Equal(IndicatorDefaultConstants.SsaEntropyColor.R, ssaEntropy.Color.R);
        Assert.Equal(IndicatorDefaultConstants.DefaultSubPanelThickness, ssaEntropy.Thickness);
        Assert.False(ssaEntropy.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Oscillator, ssaEntropy.Category);
        Assert.Equal(IndicatorDefaultConstants.SsaEntropyMinValue, ssaEntropy.MinValue);
        Assert.Equal(IndicatorDefaultConstants.SsaEntropyMaxValue, ssaEntropy.MaxValue);
    }

    [Fact]
    public void GetDefault_SsaSqueezeDefaults_ShouldMatchConstants()
    {
        var squeeze = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.SSASqueeze);

        var param = Assert.IsType<CoreSSASqueezeParameter>(squeeze.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.SsaSqueezeDefaultWindowSize, param.WindowSize);
        Assert.Equal(IndicatorDefaultConstants.SsaSqueezeDefaultEmbeddingDimension, param.EmbeddingDimension);
        Assert.Equal(IndicatorDefaultConstants.SsaSqueezeDefaultNumComponents, param.NumComponents);
        Assert.Equal(IndicatorDefaultConstants.SsaSqueezeDefaultSsaMultiplier, param.SsaMultiplier);
        Assert.Equal(IndicatorDefaultConstants.SsaSqueezeDefaultAtrPeriod, param.AtrPeriod);
        Assert.Equal(IndicatorDefaultConstants.SsaSqueezeDefaultAtrMultiplier, param.AtrMultiplier);
        Assert.Equal(IndicatorDefaultConstants.SsaSqueezeDefaultMomentumPeriod, param.MomentumPeriod);
        Assert.Equal(IndicatorDefaultConstants.SsaSqueezeDefaultSqueezeThreshold, param.SqueezeThreshold);
        Assert.False(squeeze.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Oscillator, squeeze.Category);
        Assert.Equal(3, squeeze.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_SsaSnrDefaults_ShouldMatchConstants()
    {
        var snr = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.SSASNR);

        var param = Assert.IsType<CoreSSASNRParameter>(snr.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.SsaSnrDefaultWindowSize, param.WindowSize);
        Assert.Equal(IndicatorDefaultConstants.SsaSnrDefaultEmbeddingDimension, param.EmbeddingDimension);
        Assert.Equal(IndicatorDefaultConstants.SsaSnrDefaultNumComponents, param.NumComponents);
        Assert.Equal(IndicatorDefaultConstants.SsaSnrDefaultThresholdHigh, param.ThresholdHigh);
        Assert.Equal(IndicatorDefaultConstants.SsaSnrDefaultThresholdLow, param.ThresholdLow);
        Assert.False(snr.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Oscillator, snr.Category);
        Assert.Equal(4, snr.SeriesColors.Count);
    }

    [Fact]
    public void GetDefault_ArimaDefaults_ShouldMatchConstants()
    {
        var arima = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.ARIMA);

        var param = Assert.IsType<CoreArimaParameter>(arima.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.ArimaDefaultP, param.P);
        Assert.Equal(IndicatorDefaultConstants.ArimaDefaultD, param.D);
        Assert.Equal(IndicatorDefaultConstants.ArimaDefaultQ, param.Q);
        Assert.Equal(IndicatorDefaultConstants.ArimaDefaultPeriod, param.Period);
        Assert.True(arima.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Math, arima.Category);
        Assert.Equal(IndicatorDefaultConstants.ArimaColor.R, arima.Color.R);
        Assert.Equal(IndicatorDefaultConstants.ArimaColor.G, arima.Color.G);
        Assert.Equal(IndicatorDefaultConstants.ArimaColor.B, arima.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultOverlayThickness, arima.Thickness);
    }

    [Fact]
    public void GetDefault_PriceDefaults_ShouldHavePriceCloseAndDisplayNameClose()
    {
        var price = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.Price);

        Assert.Equal("Close", price.DisplayName);
        Assert.Equal(PriceType.Close, price.PriceSource);
        Assert.True(price.IsOverlay);
    }

    [Fact]
    public void CoreIndicatorSettings_PriceType_UpdateDisplayNameAndPriceSourceChange_UpdatesDisplayName()
    {
        var settings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.Price,
            PriceSource = PriceType.Close
        };
        settings.UpdateDisplayName();
        Assert.Equal("Close", settings.DisplayName);

        // Change price source to Median
        settings.PriceSource = PriceType.Median;
        Assert.Equal("Median (H+L)/2", settings.DisplayName);

        // Change price source to Heikin-Ashi Close
        settings.PriceSource = PriceType.HeikinAshiClose;
        Assert.Equal("Heikin-Ashi Close", settings.DisplayName);
    }

    [Fact]
    public void CoreIndicatorSettings_UpdateDisplayName_RespectsUseShortNameAndIncludesPeriod()
    {
        var settings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 25 },
            UseShortName = false
        };
        settings.UpdateDisplayName();
        Assert.Equal("Simple Moving Average (25)", settings.DisplayName);
        Assert.Equal("SMA(25)", settings.ShortDisplayName);

        settings.UseShortName = true;
        Assert.Equal("SMA(25)", settings.DisplayName);
    }

    [Fact]
    public void GetDefault_EfficiencyRatio_ShouldHaveExpectedDefaults()
    {
        var er = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.EfficiencyRatio);

        Assert.Equal(CoreIndicatorCategory.Oscillator, er.Category);
        Assert.False(er.IsOverlay);
        Assert.Equal(IndicatorDefaultConstants.EfficiencyRatioMinValue, er.MinValue);
        Assert.Equal(IndicatorDefaultConstants.EfficiencyRatioMaxValue, er.MaxValue);
        Assert.IsType<CoreEfficiencyRatioParameter>(er.ParameterObject);
        var param = (CoreEfficiencyRatioParameter)er.ParameterObject!;
        Assert.Equal(IndicatorDefaultConstants.EfficiencyRatioPeriod, param.Period);
    }

    [Fact]
    public void GetDefault_DmiDefaults_ShouldMatchConstants()
    {
        var dmi = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.DMI);

        Assert.Equal(CoreIndicatorCategory.Trend, dmi.Category);
        Assert.False(dmi.IsOverlay);
        var param = Assert.IsType<CoreDmiParameter>(dmi.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.DmiDefaultPeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.DmiPlusDiColor.R, dmi.Color.R);
        Assert.Equal(IndicatorDefaultConstants.DmiPlusDiColor.G, dmi.Color.G);
        Assert.Equal(IndicatorDefaultConstants.DmiPlusDiColor.B, dmi.Color.B);

        Assert.NotNull(dmi.SeriesColors);
        Assert.Equal(2, dmi.SeriesColors.Count);

        var plusDi = dmi.SeriesColors[0];
        Assert.Equal("PlusDI", plusDi.Name);
        Assert.Equal("+DI", plusDi.DisplayName);
        Assert.Equal(IndicatorDefaultConstants.DmiPlusDiColor.R, plusDi.Color.R);
        Assert.Contains("PlusDI", plusDi.TargetSeries);

        var minusDi = dmi.SeriesColors[1];
        Assert.Equal("MinusDI", minusDi.Name);
        Assert.Equal("-DI", minusDi.DisplayName);
        Assert.Equal(IndicatorDefaultConstants.DmiMinusDiColor.R, minusDi.Color.R);
        Assert.Contains("MinusDI", minusDi.TargetSeries);
    }

    [Fact]
    public void GetDefault_TimeAtPriceDefaults_ShouldMatchConstants()
    {
        var tap = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.TimeAtPrice);

        var param = Assert.IsType<CoreTimeAtPriceParameter>(tap.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.VolumeProfilePeriod, param.Period);
        Assert.Equal(IndicatorDefaultConstants.VolumeProfileRowCount, param.RowCount);
        Assert.Equal(PriceType.Close, param.PriceType);
        Assert.True(tap.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Chart, tap.Category);
    }

    [Fact]
    public void GetDefault_ClothoidOscillatorDefaults_ShouldHaveNullMinMaxForAutoScaling()
    {
        var osc = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.ClothoidOscillator);

        Assert.Null(osc.MinValue);
        Assert.Null(osc.MaxValue);
        Assert.False(osc.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Oscillator, osc.Category);
    }

    [Fact]
    public void AutoHeal_ClothoidOscillator_LegacyMinMax_HealsToNull()
    {
        var legacyOsc = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.ClothoidOscillator,
            MinValue = IndicatorDefaultConstants.ClothoidOscillatorMinValue, // -100m
            MaxValue = IndicatorDefaultConstants.ClothoidOscillatorMaxValue  // 100m
        };

        DefaultCoreIndicatorSettings.AutoHeal(legacyOsc);

        Assert.Null(legacyOsc.MinValue);
        Assert.Null(legacyOsc.MaxValue);
    }

    [Fact]
    public void AutoHeal_ClothoidOscillator_UserCustomizedMinMax_Preserved()
    {
        var customOsc = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.ClothoidOscillator,
            MinValue = -50m,
            MaxValue = 50m
        };

        DefaultCoreIndicatorSettings.AutoHeal(customOsc);

        Assert.Equal(-50m, customOsc.MinValue);
        Assert.Equal(50m, customOsc.MaxValue);
    }

    [Fact]
    public void GetDefault_RatiocatorDefaults_ShouldMatchConstants()
    {
        var ratiocator = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.Ratiocator);

        Assert.Equal(CoreIndicatorCategory.Oscillator, ratiocator.Category);
        Assert.False(ratiocator.IsOverlay);
        Assert.Equal(IndicatorDefaultConstants.RatiocatorColor.R, ratiocator.Color.R);
        Assert.Equal(IndicatorDefaultConstants.RatiocatorColor.G, ratiocator.Color.G);
        Assert.Equal(IndicatorDefaultConstants.RatiocatorColor.B, ratiocator.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultSubPanelThickness, ratiocator.Thickness);
        var param = Assert.IsType<CoreRatiocatorParameter>(ratiocator.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.RatiocatorSmoothingPeriod, param.SmoothingPeriod);
        Assert.Equal(IndicatorDefaultConstants.RatiocatorLookbackPeriod, param.LookbackPeriod);
        Assert.Equal(RatiocatorCalculationMode.RollingRatio, param.CalculationMode);
        Assert.Equal(string.Empty, param.ComparisonSymbol);
        Assert.Equal(PriceType.Close, param.ComparisonPriceSource);
    }

    [Fact]
    public void GetDefault_RollingRSquaredDefaults_ShouldMatchConstants()
    {
        var rsq = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.RollingRSquared);

        Assert.Equal(CoreIndicatorCategory.Other, rsq.Category);
        Assert.False(rsq.IsOverlay);
        Assert.True(rsq.IncludeZeroBaseline);
        Assert.Equal(0m, rsq.MinValue);
        Assert.Equal(1m, rsq.MaxValue);
        Assert.Equal(IndicatorDefaultConstants.RollingRSquaredColor.R, rsq.Color.R);
        Assert.Equal(IndicatorDefaultConstants.RollingRSquaredColor.G, rsq.Color.G);
        Assert.Equal(IndicatorDefaultConstants.RollingRSquaredColor.B, rsq.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultSubPanelThickness, rsq.Thickness);
        var param = Assert.IsType<CoreRollingRSquaredParameter>(rsq.ParameterObject);
        Assert.Equal(IndicatorDefaultConstants.RollingRSquaredPeriod, param.Period);
        Assert.Equal(string.Empty, param.ComparisonSymbol);
        Assert.Equal(PriceType.Close, param.ComparisonPriceSource);
        Assert.Equal(BetaCalculationMode.SimpleReturn, param.CalculationMode);
    }

    [Fact]
    public void AutoHeal_RollingAlpha_RemovesOrphanRSquaredSeries()
    {
        var alphaSetting = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.RollingAlpha,
            SeriesColors = new System.Collections.ObjectModel.ObservableCollection<SeriesColorConfig>
            {
                new SeriesColorConfig { Name = "Values", DisplayName = "Alpha" },
                new SeriesColorConfig { Name = "RSquared", DisplayName = "R²" }
            }
        };

        DefaultCoreIndicatorSettings.AutoHeal(alphaSetting);

        Assert.Contains(alphaSetting.SeriesColors, sc => sc.Name == "Values");
        Assert.DoesNotContain(alphaSetting.SeriesColors, sc => sc.Name == "RSquared");
    }

    [Fact]
    public void GetDefault_ClassicPivotPointsDefaults_ShouldMatchConstants()
    {
        var pp = DefaultCoreIndicatorSettings.GetDefault()
            .First(s => s.TypeEnum == IndicatorType.ClassicPivotPoints);

        // Plan 02 T2: the SourcePeriod parameter object exists now; its default (PreviousBar) is the behaviour before the parameter.
        var parameter = Assert.IsType<CoreClassicPivotPointsParameter>(pp.ParameterObject);
        Assert.Equal(PivotSourcePeriod.PreviousBar, parameter.SourcePeriod);
        Assert.True(pp.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Chart, pp.Category);
        Assert.Equal(IndicatorDefaultConstants.ClassicPivotPointsPivotColor.R, pp.Color.R);
        Assert.Equal(IndicatorDefaultConstants.ClassicPivotPointsPivotColor.G, pp.Color.G);
        Assert.Equal(IndicatorDefaultConstants.ClassicPivotPointsPivotColor.B, pp.Color.B);
        Assert.Equal(IndicatorDefaultConstants.DefaultBandThickness, pp.Thickness);
        Assert.NotNull(pp.SeriesColors);
        Assert.Equal(7, pp.SeriesColors.Count);
        Assert.Contains(pp.SeriesColors, c => c.TargetSeries.Contains("Main") && c.Name == "Pivot");
        Assert.Contains(pp.SeriesColors, c => c.TargetSeries.Contains("R1") && c.Name == "R1");
        Assert.Contains(pp.SeriesColors, c => c.TargetSeries.Contains("R2") && c.Name == "R2");
        Assert.Contains(pp.SeriesColors, c => c.TargetSeries.Contains("R3") && c.Name == "R3");
        Assert.Contains(pp.SeriesColors, c => c.TargetSeries.Contains("S1") && c.Name == "S1");
        Assert.Contains(pp.SeriesColors, c => c.TargetSeries.Contains("S2") && c.Name == "S2");
        Assert.Contains(pp.SeriesColors, c => c.TargetSeries.Contains("S3") && c.Name == "S3");
    }

    [Fact]
    public void KeltnerDefaultSettings_HasKeltnerParameter()
    {
        // The instance path (what a catalog/registration dialog uses) must hand out the Keltner parameter class;
        // the naming rule of the base class looks for CoreKeltnerChannelParameter, which does not exist.
        var instanceSettings = IndicatorFactory.CreateStatic(IndicatorType.Keltner)!.GetDefaultSettings();
        var instanceParam = Assert.IsType<CoreKeltnerParameter>(instanceSettings.ParameterObject);
        Assert.Equal(new CoreKeltnerParameter().EmaPeriod, instanceParam.EmaPeriod);

        var registered = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.Keltner);
        Assert.IsType<CoreKeltnerParameter>(registered.ParameterObject);
        Assert.Equal(instanceSettings.Category, registered.Category);
        Assert.Equal(instanceSettings.IsOverlay, registered.IsOverlay);
        Assert.Equal(instanceSettings.Thickness, registered.Thickness);
        Assert.Equal(instanceSettings.Style, registered.Style);
        Assert.Equal(new[] { "Main", "UpperBand", "LowerBand" }, registered.SeriesColors.Select(c => c.TargetSeries.Single()).ToArray());
    }

    [Fact]
    public void EveryRegisteredDefault_InstancePathReturnsSameParameterType()
    {
        // GetDefault() (static registry) and IndicatorFactory.CreateStatic(type).GetDefaultSettings() (instance path)
        // must agree on the parameter class, otherwise a dialog opened from the catalog shows "No parameters".
        var mismatches = new List<string>();
        foreach (var registered in DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum.HasValue && s.ParameterObject != null))
        {
            var instance = IndicatorFactory.CreateStatic(registered.TypeEnum!.Value);
            Assert.NotNull(instance);
            var instanceType = instance!.GetDefaultSettings().ParameterObject?.GetType();
            if (instanceType != registered.ParameterObject!.GetType())
            {
                mismatches.Add($"{registered.TypeEnum}: registry={registered.ParameterObject.GetType().Name}, instance={instanceType?.Name ?? "null"}");
            }
        }

        Assert.True(mismatches.Count == 0, "Parameter type mismatch: " + string.Join("; ", mismatches));
    }

    // These five indicators build their instance-path default parameter object in an override of GetDefaultSettings() because the naming rule finds no
    // class for them; the same object is also written in the DefaultCoreIndicatorSettings entry. The type guard above cannot see a drifted initial value,
    // so every public property is compared here. (TMA, VAMA and LSMA also differ between the registry and the instance path today: Period 20 vs 14/14/25.
    // That is older than these overrides, changes what users see, and is not part of this guard.)
    [Theory]
    [InlineData(IndicatorType.Keltner)]
    [InlineData(IndicatorType.BandWidth)]
    [InlineData(IndicatorType.BollingerBandsRatio)]
    [InlineData(IndicatorType.PriceOscillator)]
    [InlineData(IndicatorType.VaR)]
    public void OverriddenInstanceDefault_HasTheSamePropertyValuesAsTheRegistryEntry(IndicatorType type)
    {
        var registered = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == type).ParameterObject;
        var instance = IndicatorFactory.CreateStatic(type)!.GetDefaultSettings().ParameterObject;

        Assert.NotNull(registered);
        Assert.NotNull(instance);
        Assert.Equal(registered!.GetType(), instance!.GetType());

        var differences = new List<string>();
        foreach (var property in registered.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
            object fromRegistry = property.GetValue(registered);
            object fromInstance = property.GetValue(instance);
            if (!Equals(fromRegistry, fromInstance)) differences.Add($"{property.Name}: registry={fromRegistry}, instance={fromInstance}");
        }

        Assert.True(differences.Count == 0, $"{type}: " + string.Join("; ", differences));
    }

    // Registry (DefaultCoreIndicatorSettings.GetDefault()) versus instance path (IndicatorFactory.CreateStatic(type).GetDefaultSettings()): the value of every simple
    // property (primitive, enum, string, decimal, or a Nullable of those) of the registry parameter object must equal the instance-path value. The set of differing
    // (type, property) pairs must equal KnownDefaultDivergences EXACTLY, so a NEW divergence fails and a repaired one forces its removal from the list.
    // TMA, VAMA and LSMA differ today (registry Period 20 vs 14, 14 and 25): older than this guard and changes what users see, so the owner decides which side is right
    // (docs/ja/Future_Improvements.md, 2026-11-13). Never add a pair here without that decision.
    private static readonly string[] KnownDefaultDivergences =
    {
        $"{IndicatorType.TMA}: Period",
        $"{IndicatorType.VAMA}: Period",
        $"{IndicatorType.LSMA}: Period"
    };

    private static bool IsSimpleValueType(System.Type propertyType)
    {
        var type = System.Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal);
    }

    [Fact]
    public void EveryRegisteredDefault_InstancePathHasSamePropertyValues_ExceptKnownDivergences()
    {
        var typesWithoutInstance = new List<string>();
        var divergences = new List<string>();
        foreach (var registered in DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum.HasValue && s.ParameterObject != null))
        {
            var type = registered.TypeEnum!.Value;
            var instance = IndicatorFactory.CreateStatic(type);
            if (instance == null)
            {
                typesWithoutInstance.Add(type.ToString());
                continue;
            }

            var fromRegistry = registered.ParameterObject!;
            var fromInstance = instance.GetDefaultSettings().ParameterObject;
            // A missing or different parameter class is reported by EveryRegisteredDefault_InstancePathReturnsSameParameterType.
            if (fromInstance == null || fromInstance.GetType() != fromRegistry.GetType()) continue;

            foreach (var property in fromRegistry.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                         .OrderBy(p => p.Name, System.StringComparer.Ordinal))
            {
                if (!property.CanRead || property.GetIndexParameters().Length > 0 || !IsSimpleValueType(property.PropertyType)) continue;
                if (!Equals(property.GetValue(fromRegistry), property.GetValue(fromInstance)))
                {
                    divergences.Add($"{type}: {property.Name}");
                }
            }
        }

        Assert.True(typesWithoutInstance.Count == 0, "Registered types the factory cannot create: " + string.Join(", ", typesWithoutInstance));

        var unexpected = divergences.Except(KnownDefaultDivergences).OrderBy(x => x, System.StringComparer.Ordinal).ToList();
        var repaired = KnownDefaultDivergences.Except(divergences).OrderBy(x => x, System.StringComparer.Ordinal).ToList();
        Assert.True(unexpected.Count == 0, "New divergence between the registry and the instance-path default (do NOT add to KnownDefaultDivergences without the owner's decision): " + string.Join("; ", unexpected));
        Assert.True(repaired.Count == 0, "No longer divergent; remove from KnownDefaultDivergences: " + string.Join("; ", repaired));
    }

    [Fact]
    public void GetDefault_EveryFixedPanelRange_HasAMinimumBelowItsMaximum()
    {
        // The AI chart image (and its documentation) rely on this: a fixed range of a registry default is never inverted or empty, and the MCP tools take their
        // indicator settings from these defaults without setting a range of their own.
        var settingsWithFixedRange = DefaultCoreIndicatorSettings.GetDefault().Where(s => s.MinValue.HasValue || s.MaxValue.HasValue).ToList();

        Assert.NotEmpty(settingsWithFixedRange);
        foreach (var setting in settingsWithFixedRange)
        {
            Assert.True(setting.MinValue.HasValue && setting.MaxValue.HasValue, $"{setting.TypeEnum}: only one end of the fixed range is set.");
            Assert.True(setting.MaxValue!.Value > setting.MinValue!.Value, $"{setting.TypeEnum}: fixed range {setting.MinValue}..{setting.MaxValue} is not a range.");
        }
    }

    [Fact]
    public void McClellanOscillatorDefaultSettings_HasOnlyMainSeriesColor_AndAutoHealRemovesUnrenderedOrphans()
    {
        CoreIndicatorSettings defaults = DefaultCoreIndicatorSettings.GetDefault()
            .Single(s => s.TypeEnum == IndicatorType.McClellanOscillator);

        Assert.Single(defaults.SeriesColors);
        Assert.Equal(IndicatorResult.MainSeriesName, defaults.SeriesColors[0].Name);

        var legacySetting = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.McClellanOscillator,
            ParameterObject = new CoreMcClellanOscillatorParameter(),
            SeriesColors = new System.Collections.ObjectModel.ObservableCollection<SeriesColorConfig>
            {
                new() { Name = IndicatorResult.MainSeriesName, DisplayName = "McClellan Oscillator", Color = IndicatorDefaultConstants.RsiColor, TargetSeries = new List<string> { IndicatorResult.MainSeriesName } },
                new() { Name = CoreMcClellanOscillatorIndicator.SummationIndexSeriesName, DisplayName = "Summation Index", Color = IndicatorDefaultConstants.MacdSignalColor, TargetSeries = new List<string> { CoreMcClellanOscillatorIndicator.SummationIndexSeriesName } },
                new() { Name = CoreMcClellanOscillatorIndicator.AdLineSeriesName, DisplayName = "A/D Line", Color = IndicatorDefaultConstants.MacdHistogramColor, TargetSeries = new List<string> { CoreMcClellanOscillatorIndicator.AdLineSeriesName } }
            }
        };

        DefaultCoreIndicatorSettings.AutoHeal(legacySetting);

        Assert.Single(legacySetting.SeriesColors);
        Assert.Equal(IndicatorResult.MainSeriesName, legacySetting.SeriesColors[0].Name);
    }

    [Fact]
    public void GrangerAndJohansenDefaultSettings_ExcludeSuppressedSeries_AndAutoHealRemovesOrphans()
    {
        var defaults = DefaultCoreIndicatorSettings.GetDefault();
        var grangerDefaults = defaults.Single(s => s.TypeEnum == IndicatorType.GrangerCausality);
        var johansenDefaults = defaults.Single(s => s.TypeEnum == IndicatorType.JohansenCointegration);

        Assert.DoesNotContain(grangerDefaults.SeriesColors, sc => sc.Name == CoreGrangerCausalityIndicator.DccCorrelationSeriesName);
        Assert.DoesNotContain(johansenDefaults.SeriesColors, sc => sc.Name == CoreJohansenCointegrationIndicator.CointegrationSpreadZScoreSeriesName);

        var legacyGranger = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.GrangerCausality,
            ParameterObject = new CoreGrangerCausalityParameter(),
            SeriesColors = new System.Collections.ObjectModel.ObservableCollection<SeriesColorConfig>
            {
                new() { Name = "Values", DisplayName = "Granger F (Y -> X)", Color = IndicatorDefaultConstants.CointegrationSpreadColor, TargetSeries = new List<string> { IndicatorResult.MainSeriesName } },
                new() { Name = CoreGrangerCausalityIndicator.DccCorrelationSeriesName, DisplayName = "DCC(1,1) Corr", Color = IndicatorDefaultConstants.CointegrationSpreadAdfColor, TargetSeries = new List<string> { CoreGrangerCausalityIndicator.DccCorrelationSeriesName } }
            }
        };
        DefaultCoreIndicatorSettings.AutoHeal(legacyGranger);
        Assert.DoesNotContain(legacyGranger.SeriesColors, sc => sc.Name == CoreGrangerCausalityIndicator.DccCorrelationSeriesName);

        var legacyJohansen = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.JohansenCointegration,
            ParameterObject = new CoreJohansenCointegrationParameter(),
            SeriesColors = new System.Collections.ObjectModel.ObservableCollection<SeriesColorConfig>
            {
                new() { Name = "Values", DisplayName = "Trace Stat (r=0)", Color = IndicatorDefaultConstants.CointegrationSpreadColor, TargetSeries = new List<string> { IndicatorResult.MainSeriesName } },
                new() { Name = CoreJohansenCointegrationIndicator.CointegrationSpreadZScoreSeriesName, DisplayName = "Coint Spread Z-Score", Color = IndicatorDefaultConstants.CointegrationSpreadAdfColor, TargetSeries = new List<string> { CoreJohansenCointegrationIndicator.CointegrationSpreadZScoreSeriesName } }
            }
        };
        DefaultCoreIndicatorSettings.AutoHeal(legacyJohansen);
        Assert.DoesNotContain(legacyJohansen.SeriesColors, sc => sc.Name == CoreJohansenCointegrationIndicator.CointegrationSpreadZScoreSeriesName);
    }

    [Theory]
    [InlineData(IndicatorType.MESA, PriceType.Median)]
    [InlineData(IndicatorType.FFTCycle, PriceType.Median)]
    [InlineData(IndicatorType.IFFTInstantaneousPhase, PriceType.Median)]
    [InlineData(IndicatorType.IFFTInstantaneousAmplitude, PriceType.Median)]
    [InlineData(IndicatorType.IFFTBandPassFilter, PriceType.Median)]
    [InlineData(IndicatorType.PolarAmplitudeRatio, PriceType.Typical)]
    [InlineData(IndicatorType.PolarPhase, PriceType.Typical)]
    [InlineData(IndicatorType.PolarCycleAngularFrequency, PriceType.Typical)]
    [InlineData(IndicatorType.HilbertTransform, PriceType.Typical)]
    [InlineData(IndicatorType.HilbertSine, PriceType.Typical)]
    [InlineData(IndicatorType.HilbertTrendline, PriceType.Typical)]
    [InlineData(IndicatorType.HilbertTrendMode, PriceType.Typical)]
    public void GetDefault_NonCloseDefaultIndicators_SyncPriceSourceWithoutAutoHealOverwrite(
        IndicatorType type,
        PriceType expectedPriceSource)
    {
        var setting = DefaultCoreIndicatorSettings.GetDefault()
            .Single(s => s.TypeEnum == type);
        Assert.Equal(expectedPriceSource, setting.PriceSource);

        var savedUserSetting = new CoreIndicatorSettings
        {
            TypeEnum = type,
            PriceSource = PriceType.Close,
            ParameterObject = setting.ParameterObject
        };
        DefaultCoreIndicatorSettings.AutoHeal(savedUserSetting);
        Assert.Equal(PriceType.Close, savedUserSetting.PriceSource);
    }
}

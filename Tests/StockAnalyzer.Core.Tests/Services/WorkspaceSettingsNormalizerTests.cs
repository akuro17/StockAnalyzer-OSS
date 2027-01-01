using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>Stage 1 normalisation (D-3', Run B / W2). Pure function over a settings instance.</summary>
public sealed class WorkspaceSettingsNormalizerTests
{
    [Fact]
    public void GuiProtectsUnregisteredOnlyAndDoesNotChangeLegacyNormalization()
    {
        var factory = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.Default;
        var archive = new CoreIndicatorSettings { Id = "u", TypeEnum = IndicatorType.CupHandle, Timeframe = IndicatorTimeframe.Weekly,
            ParameterObject = new CoreCupHandleParameter { MinCupBars = 19 }, DisplayName = "kept", SourceIndicatorId = "s" };
        var source = Indicator("s"); source.Timeframe = IndicatorTimeframe.Weekly;
        var model = new WorkspaceSettings { Indicators = [archive,source] };
        string expected = Json(archive);
        var warnings = WorkspaceSettingsNormalizer.NormalizeForGui(model,factory);
        Assert.Equal(expected,Json(archive));
        Assert.Equal(IndicatorTimeframe.SameAsChart,source.Timeframe);
        Assert.DoesNotContain(warnings,w=>w.Severity==WorkspaceWarningSeverity.Lossy);
        var legacy = new WorkspaceSettings { Indicators = [archive.Snapshot()] };
        WorkspaceSettingsNormalizer.Normalize(legacy);
        Assert.NotEqual(expected,Json(legacy.Indicators[0]));
        foreach (var pair in new (IndicatorType type, CoreIndicatorParameterBase param)[] {
            (IndicatorType.Rectangle,new CoreCupHandleParameter()), (IndicatorType.RisingWedge,new CoreFailedSwingZoneParameter()),
            (IndicatorType.FallingWedge,new CoreDailyAmdParameter()) })
        {
            var conflict = new WorkspaceSettings { Indicators=[new CoreIndicatorSettings {TypeEnum=pair.type,ParameterObject=pair.param}] };
            Assert.Equal(WorkspaceWarningSeverity.Lossy,Assert.Single(WorkspaceSettingsNormalizer.NormalizeForGui(conflict,factory)).Severity);
            Assert.Empty(conflict.Indicators);
        }
    }

    private static string Json(object value) => JsonSerializer.Serialize(value, WorkspaceSerializationService.SharedJsonOptions);

    private static CoreIndicatorSettings Indicator(string id) => new()
    {
        Id = id,
        TypeEnum = IndicatorType.SMA,
        ParameterObject = new CoreSmaParameter { Period = 14 }
    };

    private static void AssertSingle(IReadOnlyList<WorkspaceLoadWarning> warnings, WorkspaceWarningSeverity severity, string path)
    {
        var warning = Assert.Single(warnings);
        Assert.Equal(severity, warning.Severity);
        Assert.Equal(path, warning.Path);
    }

    [Fact]
    public void Normalize_NullSettings_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => WorkspaceSettingsNormalizer.Normalize(null!));
    }

    [Fact]
    public void Normalize_HealthyWorkspace_ReportsNothingAndChangesNothing()
    {
        var settings = new WorkspaceSettings { SelectedTimeframe = "Daily", ChartType = "Candlestick", SelectedTicker = "AAPL" };
        settings.Indicators.Add(Indicator("a"));
        settings.PanelCharts.Add(new PanelChartSettings { TabId = "t0", Indicators = { Indicator("p") } });
        settings.DetachedTabs.Add(new DetachedTabInfo { TabId = "d0", Indicators = { Indicator("d") } });
        settings.SelectedWatchlistId = settings.WatchlistProfiles[0].Id;
        var before = Json(settings);

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Empty(warnings);
        Assert.Equal(before, Json(settings));
    }

    [Fact]
    public void Normalize_IsIdempotent()
    {
        var settings = new WorkspaceSettings { SelectedTimeframe = "nope", ChartType = "nope", LeftPanelWidth = double.NaN };
        settings.Indicators.Add(null!);
        settings.TagFilters = null!;

        Assert.NotEmpty(WorkspaceSettingsNormalizer.Normalize(settings));
        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
    }

    // ---- lists ----------------------------------------------------------------------------------------------

    [Fact]
    public void Normalize_NullTopLevelList_BecomesEmptyList()
    {
        var settings = new WorkspaceSettings { TagFilters = null! };

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.NotNull(settings.TagFilters);
        Assert.Empty(settings.TagFilters);
        AssertSingle(warnings, WorkspaceWarningSeverity.Cosmetic, "TagFilters");
    }

    [Fact]
    public void Normalize_NullWatchlistProfiles_BecomesEmptyListAndClearsTheSelection()
    {
        var settings = new WorkspaceSettings { WatchlistProfiles = null!, SelectedWatchlistId = Guid.NewGuid() };

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Empty(settings.WatchlistProfiles);
        Assert.Null(settings.SelectedWatchlistId);
        Assert.Equal(new[] { "WatchlistProfiles", "SelectedWatchlistId" }, warnings.Select(w => w.Path));
        Assert.All(warnings, w => Assert.Equal(WorkspaceWarningSeverity.Cosmetic, w.Severity));
    }

    [Fact]
    public void Normalize_NullEntriesInIndicators_AreRemovedWithOneCosmeticWarning()
    {
        var settings = new WorkspaceSettings();
        settings.Indicators.AddRange(new[] { null!, Indicator("a"), null!, Indicator("b") });

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Equal(new[] { "a", "b" }, settings.Indicators.Select(i => i.Id));
        AssertSingle(warnings, WorkspaceWarningSeverity.Cosmetic, "Indicators");
    }

    [Fact]
    public void Normalize_NullEntriesInOtherLists_AreRemoved()
    {
        var settings = new WorkspaceSettings();
        settings.PanelCharts.Add(null!);
        settings.PanelCharts.Add(new PanelChartSettings { TabId = "t0" });
        settings.DetachedTabs.Add(null!);
        settings.TickerListVisibleColumns.AddRange(new[] { "A", null!, "B" });

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Equal("t0", Assert.Single(settings.PanelCharts).TabId);
        Assert.Empty(settings.DetachedTabs);
        Assert.Equal(new[] { "A", "B" }, settings.TickerListVisibleColumns);
        Assert.Equal(3, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(WorkspaceWarningSeverity.Cosmetic, w.Severity));
    }

    [Fact]
    public void Normalize_NestedIndicatorLists_NullListNullEntryAndHealing()
    {
        var settings = new WorkspaceSettings();
        settings.PanelCharts.Add(new PanelChartSettings { TabId = "t0", Indicators = null! });
        settings.PanelCharts.Add(new PanelChartSettings { TabId = "t1", Indicators = { null!, Indicator("p") } });
        settings.DetachedTabs.Add(new DetachedTabInfo { TabId = "d0", Indicators = null! });
        settings.DetachedTabs.Add(new DetachedTabInfo { TabId = "d1", Indicators = { Indicator("d"), null! } });

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Empty(settings.PanelCharts[0].Indicators);
        Assert.Equal("p", Assert.Single(settings.PanelCharts[1].Indicators).Id);
        Assert.Empty(settings.DetachedTabs[0].Indicators);
        Assert.Equal("d", Assert.Single(settings.DetachedTabs[1].Indicators).Id);
        Assert.Equal(
            new[] { "PanelCharts[0].Indicators", "PanelCharts[1].Indicators", "DetachedTabs[0].Indicators", "DetachedTabs[1].Indicators" },
            warnings.Select(w => w.Path));
        Assert.All(warnings, w => Assert.Equal(WorkspaceWarningSeverity.Cosmetic, w.Severity));
    }

    // ---- indicator healing -----------------------------------------------------------------------------------

    [Fact]
    public void Normalize_HealsLegacyIndicatorsInPlaceWithoutWarnings()
    {
        var legacy = new CoreIndicatorSettings { Id = "cmo", TypeEnum = IndicatorType.CMO, ParameterObject = null };
        var settings = new WorkspaceSettings();
        settings.Indicators.Add(legacy);

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Empty(warnings);
        Assert.NotNull(Assert.Single(settings.Indicators).ParameterObject);
    }

    [Fact]
    public void Normalize_IndicatorThatCannotBeHealed_IsRemovedAsLossyAndTheRestSurvive()
    {
        var settings = new WorkspaceSettings();
        settings.Indicators.Add(Indicator("a"));
        settings.Indicators.Add(UnhealableIndicator());
        settings.Indicators.Add(Indicator("c"));
        settings.PanelCharts.Add(new PanelChartSettings { TabId = "t0", Indicators = { UnhealableIndicator(), Indicator("p") } });

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Equal(new[] { "a", "c" }, settings.Indicators.Select(i => i.Id));
        Assert.Equal("p", Assert.Single(settings.PanelCharts[0].Indicators).Id);
        Assert.Equal(new[] { "Indicators[1]", "PanelCharts[0].Indicators[0]" }, warnings.Select(w => w.Path));
        Assert.All(warnings, w => Assert.Equal(WorkspaceWarningSeverity.Lossy, w.Severity));
    }

    /// <summary>
    /// An indicator whose healing really throws: a persisted series-colour list that contains a null entry makes
    /// AutoHeal dereference it (found by probing; an undefined TypeEnum value does NOT throw).
    /// </summary>
    private static CoreIndicatorSettings UnhealableIndicator()
    {
        var typeWithSeriesColors = DefaultCoreIndicatorSettings.GetDefault().First(d => d.SeriesColors is { Count: > 0 }).TypeEnum;
        return new CoreIndicatorSettings
        {
            Id = "bad",
            TypeEnum = typeWithSeriesColors,
            SeriesColors = new System.Collections.ObjectModel.ObservableCollection<SeriesColorConfig> { null! }
        };
    }

    [Fact]
    public void AutoHeal_IsIdempotent_ForEveryDefaultIndicatorAndItsLegacyShape()
    {
        var mismatches = new List<string>();
        foreach (var legacyShape in new[] { false, true })
        {
            foreach (var indicator in DefaultCoreIndicatorSettings.GetDefault())
            {
                if (legacyShape)
                {
                    indicator.ParameterObject = null;
                }

                DefaultCoreIndicatorSettings.AutoHeal(indicator);
                var once = Json(indicator);
                DefaultCoreIndicatorSettings.AutoHeal(indicator);
                var twice = Json(indicator);
                if (once != twice)
                {
                    mismatches.Add($"{indicator.TypeEnum} legacyShape={legacyShape}");
                }
            }
        }

        Assert.Empty(mismatches);
    }

    [Fact]
    public void AutoHeal_IsIdempotent_ForLegacyFixedRanges()
    {
        var legacy = new[]
        {
            new CoreIndicatorSettings { Id = "c", TypeEnum = IndicatorType.ClothoidOscillator, MinValue = -100m, MaxValue = 100m },
            new CoreIndicatorSettings { Id = "r", TypeEnum = IndicatorType.RollingBeta, MinValue = -3m, MaxValue = 3m }
        };
        foreach (var indicator in legacy)
        {
            DefaultCoreIndicatorSettings.AutoHeal(indicator);
            var once = Json(indicator);
            DefaultCoreIndicatorSettings.AutoHeal(indicator);
            Assert.Equal(once, Json(indicator));
        }
    }

    // ---- enum text --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Daily")]
    [InlineData("daily")]
    public void Normalize_KnownTimeframe_IsKept(string text)
    {
        var settings = new WorkspaceSettings { SelectedTimeframe = text };

        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
        Assert.Equal(text, settings.SelectedTimeframe);
    }

    [Theory]
    [InlineData("Fortnightly")]
    [InlineData("")]
    [InlineData("987654")]
    public void Normalize_UnknownTimeframe_BecomesNull(string text)
    {
        var settings = new WorkspaceSettings { SelectedTimeframe = text };

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Null(settings.SelectedTimeframe);
        AssertSingle(warnings, WorkspaceWarningSeverity.Cosmetic, "SelectedTimeframe");
    }

    [Fact]
    public void Normalize_ChartType_FollowsTheCaseSensitiveApplySite()
    {
        var known = new WorkspaceSettings { ChartType = nameof(ChartType.HeikinAshi) };
        var wrongCase = new WorkspaceSettings { ChartType = "heikinashi" };
        var unknown = new WorkspaceSettings { ChartType = "Pyramid" };

        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(known));
        Assert.Equal(nameof(ChartType.HeikinAshi), known.ChartType);
        AssertSingle(WorkspaceSettingsNormalizer.Normalize(wrongCase), WorkspaceWarningSeverity.Cosmetic, "ChartType");
        Assert.Null(wrongCase.ChartType);
        AssertSingle(WorkspaceSettingsNormalizer.Normalize(unknown), WorkspaceWarningSeverity.Cosmetic, "ChartType");
        Assert.Null(unknown.ChartType);
    }

    [Fact]
    public void Normalize_NullEnumText_StaysNullWithoutWarning()
    {
        var settings = new WorkspaceSettings { SelectedTimeframe = null, ChartType = null };

        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
    }

    // ---- geometry ---------------------------------------------------------------------------------------------

    [Fact]
    public void Normalize_NonFinitePanelSizes_BecomeLayoutDefaults()
    {
        var settings = new WorkspaceSettings
        {
            LeftPanelWidth = double.NaN,
            RightPanelWidth = double.PositiveInfinity,
            TopPanelHeight = double.NegativeInfinity,
            BottomPanelHeight = double.NaN
        };

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Equal(LayoutConstants.DefaultLeftWidth, settings.LeftPanelWidth);
        Assert.Equal(LayoutConstants.DefaultRightWidth, settings.RightPanelWidth);
        Assert.Equal(LayoutConstants.DefaultTopHeight, settings.TopPanelHeight);
        Assert.Equal(LayoutConstants.DefaultBottomHeight, settings.BottomPanelHeight);
        Assert.Equal(4, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(WorkspaceWarningSeverity.Cosmetic, w.Severity));
    }

    [Fact]
    public void Normalize_FiniteButOutOfRangeSizes_AreLeftToTheApplyCodeClamp()
    {
        var settings = new WorkspaceSettings { LeftPanelWidth = -5, RightPanelWidth = 1e9, TopPanelHeight = 0, BottomPanelHeight = 5000 };

        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
        Assert.Equal(-5, settings.LeftPanelWidth);
        Assert.Equal(1e9, settings.RightPanelWidth);
    }

    [Fact]
    public void Normalize_NonFiniteDetachedWindowGeometry_BecomesDefaults()
    {
        var settings = new WorkspaceSettings();
        settings.DetachedTabs.Add(new DetachedTabInfo { TabId = "d0", X = double.NaN, Y = double.PositiveInfinity, Width = double.NaN, Height = 300 });

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        var tab = Assert.Single(settings.DetachedTabs);
        Assert.Equal(LayoutConstants.DefaultDetachedWindowX, tab.X);
        Assert.Equal(LayoutConstants.DefaultDetachedWindowY, tab.Y);
        Assert.Equal(LayoutConstants.DefaultDetachedWindowWidth, tab.Width);
        Assert.Equal(300, tab.Height);
        Assert.Equal(new[] { "DetachedTabs[0].X", "DetachedTabs[0].Y", "DetachedTabs[0].Width" }, warnings.Select(w => w.Path));
    }

    // ---- watchlist selection ----------------------------------------------------------------------------------

    [Fact]
    public void Normalize_SelectedWatchlistMissingFromProfiles_IsCleared()
    {
        var settings = new WorkspaceSettings { SelectedWatchlistId = Guid.NewGuid() };

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Null(settings.SelectedWatchlistId);
        AssertSingle(warnings, WorkspaceWarningSeverity.Cosmetic, "SelectedWatchlistId");
    }

    [Fact]
    public void Normalize_SelectedWatchlistPresent_IsKept()
    {
        var settings = new WorkspaceSettings();
        settings.SelectedWatchlistId = settings.WatchlistProfiles[0].Id;

        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
        Assert.NotNull(settings.SelectedWatchlistId);
    }

    // ---- together with the reader ----------------------------------------------------------------------------

    [Fact]
    public async Task ReaderThenNormalizer_FreshlySavedWorkspace_NeedsNoLock()
    {
        var path = Path.Combine(Path.GetTempPath(), "sa_normalizer_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using var service = new WorkspaceSerializationService();
            var original = new WorkspaceSettings { SelectedTimeframe = "Daily", ChartType = "Candlestick" };
            original.Indicators.Add(Indicator("a"));
            await service.SaveAsync(original, path);

            var result = await new WorkspaceTolerantReader().ReadAsync(path);
            var all = result.Warnings.Concat(WorkspaceSettingsNormalizer.Normalize(result.Settings!)).ToArray();

            Assert.Equal(WorkspaceReadStatus.Ok, result.Status);
            Assert.Empty(all);
            Assert.False(new WorkspaceLoadResult(result.Status, result.Settings, all).RequiresAutoSaveLock);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ReaderThenNormalizer_JsonNullWatchlistList_IsNormalisedWithoutALock()
    {
        var path = Path.Combine(Path.GetTempPath(), "sa_normalizer_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(path, "{ \"WatchlistProfiles\": null, \"SelectedTimeframe\": \"Daily\" }");

            var result = await new WorkspaceTolerantReader().ReadAsync(path);
            var warnings = WorkspaceSettingsNormalizer.Normalize(result.Settings!);

            Assert.Equal(WorkspaceReadStatus.Ok, result.Status);
            AssertSingle(warnings, WorkspaceWarningSeverity.Cosmetic, "WatchlistProfiles");
            Assert.False(new WorkspaceLoadResult(result.Status, result.Settings, warnings).RequiresAutoSaveLock);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ReaderThenNormalizer_RecoveredFileKeepsItsLock()
    {
        var path = Path.Combine(Path.GetTempPath(), "sa_normalizer_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(path, "{ \"Indicators\": 5, \"SelectedTimeframe\": \"bogus\" }");

            var result = await new WorkspaceTolerantReader().ReadAsync(path);
            var all = result.Warnings.Concat(WorkspaceSettingsNormalizer.Normalize(result.Settings!)).ToArray();

            Assert.Equal(WorkspaceReadStatus.Recovered, result.Status);
            Assert.Contains(all, w => w.Severity == WorkspaceWarningSeverity.Lossy && w.Path == "Indicators");
            Assert.Contains(all, w => w.Severity == WorkspaceWarningSeverity.Cosmetic && w.Path == "SelectedTimeframe");
            Assert.True(new WorkspaceLoadResult(result.Status, result.Settings, all).RequiresAutoSaveLock);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- indicator timeframe (Indicator Timeframe, Sprint 1 / T2) -------------------------------------------------

    private static CoreIndicatorSettings WithTimeframe(string id, IndicatorType type, CoreIndicatorParameterBase? parameter, IndicatorTimeframe timeframe)
    {
        var indicator = new CoreIndicatorSettings { Id = id, TypeEnum = type, ParameterObject = parameter };
        indicator.Timeframe = timeframe;
        return indicator;
    }

    [Fact]
    public void Normalize_SupportedIndicatorWithWeeklyTimeframe_IsKeptAndSilent()
    {
        var settings = new WorkspaceSettings();
        settings.Indicators.Add(WithTimeframe("a", IndicatorType.SMA, new CoreSmaParameter { Period = 14 }, IndicatorTimeframe.Weekly));

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Empty(warnings);
        Assert.Equal(IndicatorTimeframe.Weekly, settings.Indicators[0].Timeframe);
    }

    [Fact]
    public void Normalize_UndefinedTimeframeValue_IsResetWithOneCosmeticWarning()
    {
        var settings = new WorkspaceSettings();
        settings.Indicators.Add(WithTimeframe("a", IndicatorType.SMA, new CoreSmaParameter { Period = 14 }, (IndicatorTimeframe)99));

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        AssertSingle(warnings, WorkspaceWarningSeverity.Cosmetic, "Indicators[0]");
        Assert.Equal(IndicatorTimeframe.SameAsChart, settings.Indicators[0].Timeframe);
        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
    }

    [Theory]
    [InlineData(IndicatorType.PivotPointsAdvanced)]
    [InlineData(IndicatorType.ClassicPivotPoints)]
    [InlineData(IndicatorType.Renko)]
    [InlineData(IndicatorType.ThreeLineBreak)]
    [InlineData(IndicatorType.MarketBreadth)]
    [InlineData(IndicatorType.Price)]
    [InlineData(IndicatorType.AnchoredVWAP)]
    public void Normalize_UnsupportedIndicatorWithMonthlyTimeframe_IsResetWithOneCosmeticWarning(IndicatorType type)
    {
        var settings = new WorkspaceSettings();
        var indicator = new CoreIndicatorSettings { Id = "a", TypeEnum = type };
        DefaultCoreIndicatorSettings.AutoHeal(indicator); // gives the type its real parameter object, as a loaded workspace has
        indicator.Timeframe = IndicatorTimeframe.Monthly;
        settings.Indicators.Add(indicator);

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        AssertSingle(warnings, WorkspaceWarningSeverity.Cosmetic, "Indicators[0]");
        Assert.Equal(IndicatorTimeframe.SameAsChart, settings.Indicators[0].Timeframe);
        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
    }

    [Theory]
    [InlineData(IndicatorType.Correlation)]
    [InlineData(IndicatorType.PairRatio)]
    public void Normalize_CrossTickerIndicatorWithMonthlyTimeframe_PreservesTimeframeWithoutWarning(IndicatorType type)
    {
        var settings = new WorkspaceSettings();
        var indicator = new CoreIndicatorSettings { Id = "a", TypeEnum = type };
        DefaultCoreIndicatorSettings.AutoHeal(indicator);
        indicator.Timeframe = IndicatorTimeframe.Monthly;
        settings.Indicators.Add(indicator);

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Empty(warnings);
        Assert.Equal(IndicatorTimeframe.Monthly, settings.Indicators[0].Timeframe);
    }

    [Fact]
    public void Normalize_ChainedIndicators_UpstreamAndDownstreamAreResetWithOneWarningEach()
    {
        var settings = new WorkspaceSettings();
        var upstream = WithTimeframe("up", IndicatorType.SMA, new CoreSmaParameter { Period = 5 }, IndicatorTimeframe.Weekly);
        var downstream = WithTimeframe("down", IndicatorType.EMA, new CoreEmaParameter { Period = 5 }, IndicatorTimeframe.Monthly);
        downstream.SourceIndicatorId = "up";
        var free = WithTimeframe("free", IndicatorType.SMA, new CoreSmaParameter { Period = 9 }, IndicatorTimeframe.Weekly);
        settings.Indicators.Add(upstream);
        settings.Indicators.Add(downstream);
        settings.Indicators.Add(free);

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(WorkspaceWarningSeverity.Cosmetic, w.Severity));
        Assert.Contains(warnings, w => w.Path == "Indicators[0]");
        Assert.Contains(warnings, w => w.Path == "Indicators[1]");
        Assert.Equal(IndicatorTimeframe.SameAsChart, upstream.Timeframe);
        Assert.Equal(IndicatorTimeframe.SameAsChart, downstream.Timeframe);
        Assert.Equal(IndicatorTimeframe.Weekly, free.Timeframe);
        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
    }

    [Fact]
    public void Normalize_DynamicPeriodDriverChain_IsResetOnBothSides_AlsoInPanelCharts()
    {
        var settings = new WorkspaceSettings();
        var driver = WithTimeframe("driver", IndicatorType.SMA, new CoreSmaParameter { Period = 5 }, IndicatorTimeframe.Weekly);
        var driven = WithTimeframe("driven", IndicatorType.EMA, new CoreEmaParameter { Period = 5 }, IndicatorTimeframe.Weekly);
        driven.DynamicPeriodIndicatorId = "driver";
        settings.PanelCharts.Add(new PanelChartSettings { TabId = "t0", Indicators = { driver, driven } });

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.StartsWith("PanelCharts[0].Indicators[", w.Path));
        Assert.Equal(IndicatorTimeframe.SameAsChart, driver.Timeframe);
        Assert.Equal(IndicatorTimeframe.SameAsChart, driven.Timeframe);
        Assert.Empty(WorkspaceSettingsNormalizer.Normalize(settings));
    }

    [Fact]
    public void Normalize_ChainedIndicator_WarnsWithTheChainReason_AndAnUnsupportedOneWithTheNotApplicableReason()
    {
        var settings = new WorkspaceSettings();
        var downstream = WithTimeframe("down", IndicatorType.EMA, new CoreEmaParameter { Period = 5 }, IndicatorTimeframe.Weekly);
        downstream.SourceIndicatorId = "up";
        var unsupported = new CoreIndicatorSettings { Id = "p", TypeEnum = IndicatorType.Price };
        DefaultCoreIndicatorSettings.AutoHeal(unsupported);
        unsupported.Timeframe = IndicatorTimeframe.Weekly;
        settings.Indicators.Add(downstream);
        settings.Indicators.Add(unsupported);

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Equal(2, warnings.Count);
        Assert.Contains("indicator chain", warnings.Single(w => w.Path == "Indicators[0]").Message);
        Assert.Contains("does not apply", warnings.Single(w => w.Path == "Indicators[1]").Message);
        Assert.Equal(IndicatorTimeframe.SameAsChart, downstream.Timeframe);
    }

    [Theory]
    [InlineData(true, false, IndicatorTimeframe.SameAsChart)]
    [InlineData(false, true, IndicatorTimeframe.SameAsChart)]
    [InlineData(false, false, IndicatorTimeframe.Weekly)]
    public void AutoHeal_ResetsTheTimeframeOfAnIndicatorThatReadsAnotherIndicator_AndOnlyThen(bool hasSource, bool hasDriver, IndicatorTimeframe expected)
    {
        var indicator = WithTimeframe("a", IndicatorType.SMA, new CoreSmaParameter { Period = 14 }, IndicatorTimeframe.Weekly);
        if (hasSource) indicator.SourceIndicatorId = "other";
        if (hasDriver) indicator.DynamicPeriodIndicatorId = "other";

        DefaultCoreIndicatorSettings.AutoHeal(indicator);

        Assert.Equal(expected, indicator.Timeframe);
        Assert.Equal(expected == IndicatorTimeframe.Weekly, indicator.DisplayName.EndsWith("[W1]", StringComparison.Ordinal));
    }

    [Fact]
    public void Normalize_ReferenceToAnIndicatorOutsideTheList_DoesNotChainAnythingElse()
    {
        var settings = new WorkspaceSettings();
        var other = WithTimeframe("other", IndicatorType.SMA, new CoreSmaParameter { Period = 5 }, IndicatorTimeframe.Weekly);
        settings.Indicators.Add(other);
        settings.PanelCharts.Add(new PanelChartSettings { TabId = "t0", Indicators = { WithTimeframe("x", IndicatorType.EMA, new CoreEmaParameter { Period = 5 }, IndicatorTimeframe.SameAsChart) } });
        settings.PanelCharts[0].Indicators[0].SourceIndicatorId = "other"; // a different list: no chain inside either list

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Empty(warnings);
        Assert.Equal(IndicatorTimeframe.Weekly, other.Timeframe);
    }

    [Fact]
    public void Normalize_InformationHud_FixesNullLayoutAndInvalidValues()
    {
        var brokenHud = new InformationHudSettings
        {
            AnchorTimeKind = (DateTimeKind)99,
            Thickness = double.NaN,
            FillOpacity = 150,
            BorderOpacity = -10,
            FontSize = 3.0,
            IndicatorsSlotMode = (InformationSlotLayoutMode)99,
            DrawingsSlotMode = (InformationSlotLayoutMode)77,
            LayoutItems = null!
        };
        var nullCloned = brokenHud.Clone();
        Assert.Empty(nullCloned.LayoutItems);

        var panelHud = new InformationHudSettings
        {
            Thickness = 0.0,
            LayoutItems = new List<InformationLayoutItemRecord> { null!, new InformationLayoutItemRecord { Kind = (InformationItemKind)99, FieldKey = null! } }
        };

        var settings = new WorkspaceSettings
        {
            InformationHud = brokenHud,
            PanelCharts = { new PanelChartSettings { TabId = "p0", InformationHud = panelHud } },
            DetachedTabs = { new DetachedTabInfo { TabId = "d0", InformationHud = new InformationHudSettings { FontSize = double.PositiveInfinity } } }
        };

        var warnings = WorkspaceSettingsNormalizer.Normalize(settings);

        Assert.Equal(DateTimeKind.Utc, brokenHud.AnchorTimeKind);
        Assert.Equal(1.0, brokenHud.Thickness);
        Assert.Equal(100, brokenHud.FillOpacity);
        Assert.Equal(0, brokenHud.BorderOpacity);
        Assert.Null(brokenHud.FontSize);
        Assert.Equal(InformationSlotLayoutMode.Vertical, brokenHud.IndicatorsSlotMode);
        Assert.Equal(InformationSlotLayoutMode.Vertical, brokenHud.DrawingsSlotMode);
        Assert.NotNull(brokenHud.LayoutItems);

        Assert.Equal(1.0, panelHud.Thickness);
        Assert.Single(panelHud.LayoutItems);
        Assert.Equal(InformationItemKind.Field, panelHud.LayoutItems[0].Kind);
        Assert.Equal(string.Empty, panelHud.LayoutItems[0].FieldKey);
        Assert.Null(settings.DetachedTabs[0].InformationHud!.FontSize);
        Assert.All(warnings, w => Assert.Equal(WorkspaceWarningSeverity.Cosmetic, w.Severity));
    }

}

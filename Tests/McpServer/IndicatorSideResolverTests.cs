using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

public sealed class IndicatorSideResolverTests
{
    private readonly IndicatorCatalog _catalog;
    private readonly IndicatorSideResolver _resolver;

    public IndicatorSideResolverTests()
    {
        var factory = IndicatorFactory.Default;
        var catalogProvider = new ScreenerCatalogProvider();
        _catalog = new IndicatorCatalog(factory, catalogProvider);
        _resolver = new IndicatorSideResolver(_catalog, new IndicatorSettingsBinder(catalogProvider, factory));
    }

    private static JsonElement ParseSide(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void T_ISR_01_Screener_AllNonCausalDefaultSeries_UsesScreenerEligibilityAndNeverMentionsBacktestOrSaRunScreener()
    {
        IndicatorCatalogEntry nonCausal = _catalog.Entries.First(e =>
            e.IsRegistered &&
            e.OutputSeriesNames.Count > 0 &&
            e.OutputSeriesNames.All(s => e.NonCausalSeries.Contains(s, StringComparer.Ordinal)));

        JsonElement side = ParseSide($$$"""{"indicator":"{{{nonCausal.Type}}}"}""");
        var ex = Assert.Throws<ToolException>(() => _resolver.Resolve(
            side,
            nonCausal.Type,
            "the screener",
            "conditionTree.left",
            allowCrossTicker: true,
            consumer: IndicatorSideConsumer.Screener));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Contains(nonCausal.ScreenerEligibility!, ex.Message, StringComparison.Ordinal);
        Assert.Contains("later bars", ex.Hint!, StringComparison.Ordinal);
        Assert.DoesNotContain("sa_run_screener", ex.Hint!, StringComparison.Ordinal);
    }

    [Fact]
    public void T_ISR_02_Backtest_AllNonCausalDefaultSeries_NeverSuggestsSaRunScreener()
    {
        IndicatorCatalogEntry nonCausal = _catalog.Entries.First(e =>
            e.IsRegistered &&
            e.OutputSeriesNames.Count > 0 &&
            e.OutputSeriesNames.All(s => e.NonCausalSeries.Contains(s, StringComparer.Ordinal)));

        JsonElement side = ParseSide($$$"""{"indicator":"{{{nonCausal.Type}}}"}""");
        var ex = Assert.Throws<ToolException>(() => _resolver.Resolve(
            side,
            nonCausal.Type,
            "a backtest",
            "conditions.entryLong.left",
            allowCrossTicker: true,
            eligibility: BacktestRunIndicatorEligibility.Check,
            consumer: IndicatorSideConsumer.Backtest));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Contains("later bars", ex.Hint!, StringComparison.Ordinal);
        Assert.DoesNotContain("sa_run_screener", ex.Hint!, StringComparison.Ordinal);
    }

    [Fact]
    public void T_ISR_03_Backtest_ExplicitNonCausalSeriesWithUsableAlternatives_ListsUsableSeriesWithoutSaRunScreener()
    {
        JsonElement side = ParseSide("""{"indicator":"Ichimoku","outputSeriesName":"ChikouSpan"}""");
        var ex = Assert.Throws<ToolException>(() => _resolver.Resolve(
            side,
            "Ichimoku",
            "a backtest",
            "conditions.entryLong.left",
            allowCrossTicker: true,
            eligibility: BacktestRunIndicatorEligibility.Check,
            consumer: IndicatorSideConsumer.Backtest));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Contains("TenkanSen", ex.Hint!, StringComparison.Ordinal);
        Assert.DoesNotContain("sa_run_screener", ex.Hint!, StringComparison.Ordinal);
    }

    [Fact]
    public void T_ISR_04_Screener_ExplicitNonCausalSeries_ListsUsableSeriesWithoutSaRunScreener()
    {
        JsonElement side = ParseSide("""{"indicator":"Ichimoku","outputSeriesName":"ChikouSpan"}""");
        var ex = Assert.Throws<ToolException>(() => _resolver.Resolve(
            side,
            "Ichimoku",
            "the screener",
            "conditionTree.left",
            allowCrossTicker: true,
            consumer: IndicatorSideConsumer.Screener));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Contains("TenkanSen", ex.Hint!, StringComparison.Ordinal);
        Assert.DoesNotContain("sa_run_screener", ex.Hint!, StringComparison.Ordinal);
    }

    [Fact]
    public void T_ISR_05_Backtest_SynchronousUnsupportedButScreenerAllowed_SuggestsSaRunScreener()
    {
        IndicatorCatalogEntry? screenerOnly = _catalog.Entries.FirstOrDefault(e =>
            e.IsRegistered &&
            !string.Equals(e.BacktestEligibility, IndicatorCatalog.AllowedEligibility, StringComparison.Ordinal) &&
            !string.Equals(e.BacktestEligibility, nameof(BacktestIndicatorViolationReason.NonCausal), StringComparison.Ordinal) &&
            string.Equals(e.ScreenerEligibility, IndicatorCatalog.AllowedEligibility, StringComparison.Ordinal));

        if (screenerOnly is null)
        {
            return;
        }

        JsonElement side = ParseSide($$$"""{"indicator":"{{{screenerOnly.Type}}}"}""");
        var ex = Assert.Throws<ToolException>(() => _resolver.Resolve(
            side,
            screenerOnly.Type,
            "a backtest",
            "conditions.entryLong.left",
            allowCrossTicker: true,
            eligibility: BacktestRunIndicatorEligibility.Check,
            consumer: IndicatorSideConsumer.Backtest));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Contains("sa_run_screener", ex.Hint!, StringComparison.Ordinal);
    }

    [Fact]
    public void T_ISR_06_Backtest_BlockedInBothBacktestAndScreener_NeverSuggestsSaRunScreener()
    {
        IndicatorCatalogEntry? blockedBoth = _catalog.Entries.FirstOrDefault(e =>
            e.IsRegistered &&
            !string.Equals(e.BacktestEligibility, IndicatorCatalog.AllowedEligibility, StringComparison.Ordinal) &&
            !string.Equals(e.BacktestEligibility, nameof(BacktestIndicatorViolationReason.NonCausal), StringComparison.Ordinal) &&
            !string.Equals(e.ScreenerEligibility, IndicatorCatalog.AllowedEligibility, StringComparison.Ordinal));

        if (blockedBoth is null)
        {
            return;
        }

        JsonElement side = ParseSide($$$"""{"indicator":"{{{blockedBoth.Type}}}"}""");
        var ex = Assert.Throws<ToolException>(() => _resolver.Resolve(
            side,
            blockedBoth.Type,
            "a backtest",
            "conditions.entryLong.left",
            allowCrossTicker: true,
            eligibility: BacktestRunIndicatorEligibility.Check,
            consumer: IndicatorSideConsumer.Backtest));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.DoesNotContain("sa_run_screener", ex.Hint!, StringComparison.Ordinal);
    }

    [Fact]
    public void T_ISR_07_Screener_UnsupportedSeriesOrType_NeverSuggestsSaRunScreener()
    {
        IndicatorCatalogEntry? blockedInScreener = _catalog.Entries.FirstOrDefault(e =>
            e.IsRegistered &&
            !string.Equals(e.ScreenerEligibility, IndicatorCatalog.AllowedEligibility, StringComparison.Ordinal) &&
            !string.Equals(e.ScreenerEligibility, nameof(BacktestIndicatorViolationReason.NonCausal), StringComparison.Ordinal));

        if (blockedInScreener is null)
        {
            // Verify at least via custom consumer eligibility delegate returning SynchronousCalculationUnsupported.
            JsonElement smaSide = ParseSide("""{"indicator":"SMA"}""");
            var ex = Assert.Throws<ToolException>(() => _resolver.Resolve(
                smaSide,
                "SMA",
                "the screener",
                "conditionTree.left",
                allowCrossTicker: true,
                eligibility: (_, _) => BacktestIndicatorViolationReason.SynchronousCalculationUnsupported,
                consumer: IndicatorSideConsumer.Screener));
            Assert.DoesNotContain("sa_run_screener", ex.Hint!, StringComparison.Ordinal);
            return;
        }

        JsonElement side = ParseSide($$$"""{"indicator":"{{{blockedInScreener.Type}}}"}""");
        var blockedEx = Assert.Throws<ToolException>(() => _resolver.Resolve(
            side,
            blockedInScreener.Type,
            "the screener",
            "conditionTree.left",
            allowCrossTicker: true,
            consumer: IndicatorSideConsumer.Screener));

        Assert.Equal(ToolErrorCodes.InvalidArgument, blockedEx.Code);
        Assert.DoesNotContain("sa_run_screener", blockedEx.Hint!, StringComparison.Ordinal);
    }

    [Fact]
    public void T_ISR_08_ScreenerConditionBinder_DefaultSideSkipsNonCausalSeriesAndAcceptsCausalSeries()
    {
        JsonElement ichimoku = ParseSide("""{"indicator":"Ichimoku"}""");
        ResolvedIndicatorSide resolved = _resolver.Resolve(
            ichimoku,
            "Ichimoku",
            "the screener",
            "conditionTree.left",
            allowCrossTicker: true,
            consumer: IndicatorSideConsumer.Screener);

        Assert.Equal(IndicatorType.Ichimoku, resolved.Type);
        Assert.NotEqual("ChikouSpan", resolved.Series);
    }
}

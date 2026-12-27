#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class IndicatorOutputUnitCatalogTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CausalHaarTransformDependsOnSeriesRule_AndUnregisteredLiquidityMapIsUnknown(bool overlay)
    {
        Assert.Equal(ComparisonIndicatorTransformKind.PriceLevel, IndicatorOutputUnitCatalog.ClassifyForComparison(IndicatorType.CausalHaar, "Main", overlay));
        Assert.Equal(ComparisonIndicatorTransformKind.PriceLevel, IndicatorOutputUnitCatalog.ClassifyForComparison(IndicatorType.CausalHaar, "Approximation", overlay));
        Assert.Equal(ComparisonIndicatorTransformKind.PriceDifference, IndicatorOutputUnitCatalog.ClassifyForComparison(IndicatorType.CausalHaar, "Detail", overlay));
        foreach (string key in new[] { "Main", "BuyLevel", "SellLevel", "EqualHigh", "EqualLow", "Illiquidity" })
            Assert.Equal(ComparisonIndicatorTransformKind.Unknown, IndicatorOutputUnitCatalog.ClassifyForComparison(IndicatorType.LiquidityMap, key, overlay));
    }

    private static readonly HashSet<string> CanonicalTokens = new(StringComparer.Ordinal)
    {
        "same_as_input",
        "price",
        "percent",
        "percent_0_100",
        "percent_minus100_0",
        "ratio",
        "volume",
        "index_points",
        "bars",
        "radians",
        "degrees",
        "boolean",
        "signal",
        "dimensionless",
        "inverse_traded_value",
    };

    [Fact]
    public void EveryRegisteredIndicatorAndDisplaySeriesHasValidCanonicalUnit()
    {
        var factory = IndicatorFactory.Default;
        IReadOnlyList<IndicatorType> registered = factory.GetRegisteredTypes().ToArray();
        Assert.NotEmpty(registered);

        foreach (IndicatorType type in registered)
        {
            IReadOnlyList<string> displayNames = IndicatorOutputSeriesResolver.GetDisplayNames(type, factory);
            IReadOnlyDictionary<string, string>? seriesUnits = IndicatorOutputUnitCatalog.GetSeriesUnits(type, factory);

            Assert.NotNull(seriesUnits);
            Assert.Equal(displayNames.Count, seriesUnits!.Count);
            foreach (string seriesName in displayNames)
            {
                Assert.True(seriesUnits.TryGetValue(seriesName, out string? token), $"{type}: missing series '{seriesName}'.");
                Assert.Contains(token!, CanonicalTokens);
                Assert.NotEqual(IndicatorOutputUnitCatalog.MixedUnitToken, token);
            }

            string? indicatorUnit = IndicatorOutputUnitCatalog.GetIndicatorUnit(seriesUnits);
            Assert.NotNull(indicatorUnit);
            int distinctCount = seriesUnits.Values.Distinct(StringComparer.Ordinal).Count();
            if (distinctCount >= 2)
            {
                Assert.Equal(IndicatorOutputUnitCatalog.MixedUnitToken, indicatorUnit);
            }
            else
            {
                Assert.Equal(seriesUnits.Values.First(), indicatorUnit);
                Assert.Contains(indicatorUnit!, CanonicalTokens);
            }
        }
    }

    [Fact]
    public void UnregisteredTypesReturnNullSeriesUnits_AndEveryDslUnitMapsToCanonicalToken()
    {
        var factory = IndicatorFactory.Default;
        foreach (IndicatorType type in Enum.GetValues<IndicatorType>().Distinct().Where(t => !factory.IsRegistered(t)))
        {
            Assert.Null(IndicatorOutputUnitCatalog.GetSeriesUnits(type, factory));
        }

        string[] mapped = Enum.GetValues<DslIndicatorUnit>()
            .Select(IndicatorOutputUnitCatalog.ToCanonicalToken)
            .ToArray();
        Assert.Equal(CanonicalTokens.Count, mapped.Length);
        Assert.Equal(CanonicalTokens.OrderBy(x => x, StringComparer.Ordinal), mapped.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(IndicatorType.RangeImpulse, "mixed")]
    [InlineData(IndicatorType.AmihudIlliquidity, "dimensionless")]
    [InlineData(IndicatorType.SMA, "same_as_input")]
    [InlineData(IndicatorType.ATR, "price")]
    [InlineData(IndicatorType.ROC, "percent")]
    [InlineData(IndicatorType.RSI, "percent_0_100")]
    [InlineData(IndicatorType.WilliamsR, "percent_minus100_0")]
    [InlineData(IndicatorType.OBV, "volume")]
    [InlineData(IndicatorType.CCI, "index_points")]
    [InlineData(IndicatorType.CandleHammer, "boolean")]
    [InlineData(IndicatorType.ElderImpulse, "signal")]
    [InlineData(IndicatorType.PairRatio, "ratio")]
    [InlineData(IndicatorType.PairSpread, "price")]
    [InlineData(IndicatorType.HoughTrendAngle, "degrees")]
    [InlineData(IndicatorType.HoughTrendStrength, "percent_0_100")]
    [InlineData(IndicatorType.PolarCycleAngularFrequency, "radians")]
    [InlineData(IndicatorType.ZScore, "dimensionless")]
    [InlineData(IndicatorType.SSACycle, "mixed")]
    [InlineData(IndicatorType.AdaptiveRSI, "mixed")]
    [InlineData(IndicatorType.CointegrationSpread, "mixed")]
    [InlineData(IndicatorType.Ichimoku, "price")]
    [InlineData(IndicatorType.ZigZag, "price")]
    public void RepresentativeIndicatorsExposeExpectedUnit(IndicatorType type, string expectedUnit)
    {
        IReadOnlyDictionary<string, string>? seriesUnits = IndicatorOutputUnitCatalog.GetSeriesUnits(type);
        Assert.NotNull(seriesUnits);
        Assert.Equal(expectedUnit, IndicatorOutputUnitCatalog.GetIndicatorUnit(seriesUnits));
    }

    [Fact]
    public void SsaCycleSeriesUnitsExposeDistinctCanonicalUnitsForEachSeries()
    {
        IReadOnlyDictionary<string, string>? seriesUnits = IndicatorOutputUnitCatalog.GetSeriesUnits(IndicatorType.SSACycle);
        Assert.NotNull(seriesUnits);
        Assert.Equal("mixed", IndicatorOutputUnitCatalog.GetIndicatorUnit(seriesUnits));
        Assert.Equal("same_as_input", seriesUnits!["Cycle"]);
        Assert.Equal("same_as_input", seriesUnits["InPhase"]);
        Assert.Equal("same_as_input", seriesUnits["Quadrature"]);
        Assert.Equal("radians", seriesUnits["Phase"]);
        Assert.Equal("bars", seriesUnits["DominantPeriod"]);
    }
}

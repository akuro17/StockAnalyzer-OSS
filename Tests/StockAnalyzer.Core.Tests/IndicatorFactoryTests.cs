using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.MovingAverages;
using StockAnalyzer.Core.Models.Parameters;
using Xunit;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// Tests for IndicatorFactory to verify auto-registration mechanism.
/// </summary>
public class IndicatorFactoryTests
{
    public IndicatorFactoryTests()
    {
    }

    [Fact]
    public void IsRegistered_WithUnattributedType_ShouldReturnFalse()
    {
        // Arrange
        IIndicatorFactory factory = new IndicatorFactory();

        // Act - Use a value that is NOT defined in the enum
        var isRegistered = factory.IsRegistered((IndicatorType)9999);

        // Assert - should be false since no attribute is applied
        Assert.False(isRegistered);
    }

    [Fact]
    public void Create_WithUnregisteredType_ShouldReturnNull()
    {
        // Arrange
        IIndicatorFactory factory = new IndicatorFactory();

        // Act
        // Use a value that is NOT defined in the enum or at least not attributed.
        var indicator = factory.Create((IndicatorType)9999);

        // Assert
        Assert.Null(indicator);
    }

    [Fact]
    public void IsRegistered_WithSMA_ShouldReturnTrue()
    {
        // Arrange
        IIndicatorFactory factory = new IndicatorFactory();

        // Act - SMA is now attributed with [StockAnalyzerIndicator]
        var isRegistered = factory.IsRegistered(IndicatorType.SMA);

        // Assert
        Assert.True(isRegistered);
    }

    [Fact]
    public void GetRegisteredTypes_ShouldContainSMA()
    {
        // Arrange
        IIndicatorFactory factory = new IndicatorFactory();

        // Act
        var types = factory.GetRegisteredTypes();

        // Assert - SMA should be registered
        Assert.Contains(IndicatorType.SMA, types);
    }

    [Fact]
    public void Create_WithSMA_ShouldReturnCoreSmaIndicator()
    {
        // Arrange
        IIndicatorFactory factory = new IndicatorFactory();

        // Act
        var indicator = factory.Create(IndicatorType.SMA);

        // Assert
        Assert.NotNull(indicator);
        Assert.IsType<CoreSmaIndicator>(indicator);
    }

    [Fact]
    public void Create_WithSMAAndParameters_ShouldConfigureIndicator()
    {
        // Arrange
        IIndicatorFactory factory = new IndicatorFactory();
        var parameters = new CoreSmaParameter { Period = 50 };

        // Act
        var indicator = factory.Create(IndicatorType.SMA, parameters);

        // Assert
        Assert.NotNull(indicator);
        var smaIndicator = Assert.IsType<CoreSmaIndicator>(indicator);
        Assert.Equal(50, smaIndicator.Period);
    }

    [Fact]
    public void Create_SMA_CalculatesCorrectly()
    {
        // Arrange
        IIndicatorFactory factory = new IndicatorFactory();
        var parameters = new CoreSmaParameter { Period = 3 };
        var indicator = factory.Create(IndicatorType.SMA, parameters)!;
        var candles = new List<CoreCandleData>
        {
            new(DateTime.Now, 10m, 10m, 10m, 10m, 100),
            new(DateTime.Now, 20m, 20m, 20m, 20m, 100),
            new(DateTime.Now, 30m, 30m, 30m, 30m, 100),
            new(DateTime.Now, 40m, 40m, 40m, 40m, 100),
            new(DateTime.Now, 50m, 50m, 50m, 50m, 100)
        };

        // Act
        indicator.Calculate(candles);

        // Assert
        Assert.Equal(5, indicator.Values.Count);
        Assert.Null(indicator.Values[0]); // Not enough data
        Assert.Null(indicator.Values[1]); // Not enough data
        Assert.Equal(20m, indicator.Values[2]); // (10+20+30)/3
        Assert.Equal(30m, indicator.Values[3]); // (20+30+40)/3
        Assert.Equal(40m, indicator.Values[4]); // (30+40+50)/3
    }

    [Fact]
    public void StaticFallbacks_ShouldWorkCorrectly()
    {
        var isRegistered = IndicatorFactory.IsRegisteredStatic(IndicatorType.SMA);
        var indicator = IndicatorFactory.CreateStatic(IndicatorType.SMA);

        Assert.True(isRegistered);
        Assert.NotNull(indicator);
        Assert.IsType<CoreSmaIndicator>(indicator);
    }

    [Fact]
#pragma warning disable CS0618 // Deliberately testing the deprecated (Obsolete) enum member
    public void Create_WithObsoleteHighLowBand_ShouldReturnNullNotThrow()
    {
        // HighLowBand was replaced by Highest/Lowest and de-registered from the factory,
        // but the enum member itself is kept (Obsolete, not deleted) so that existing
        // serialized templates referencing its ordinal do not shift other indicators' values.
        // Loading such a template must degrade gracefully (null result), never crash.
        IIndicatorFactory factory = new IndicatorFactory();

        Assert.False(factory.IsRegistered(IndicatorType.HighLowBand));
        Assert.Null(factory.Create(IndicatorType.HighLowBand));
    }

    [Fact]
    public void Create_WithObsoleteAma_ShouldReturnNullNotThrow()
    {
        // AMA is a duplicate of KAMA and de-registered from the factory,
        // but the enum member is kept (Obsolete) for ordinal stability.
        IIndicatorFactory factory = new IndicatorFactory();

        Assert.False(factory.IsRegistered(IndicatorType.AMA));
        Assert.Null(factory.Create(IndicatorType.AMA));
    }

    [Fact]
    public void Create_WithObsoleteThreeLineBreakSignal_ShouldReturnNullNotThrow()
    {
        // ThreeLineBreakSignal is deprecated and de-registered from the factory,
        // but the enum member is kept (Obsolete) for ordinal stability.
        IIndicatorFactory factory = new IndicatorFactory();

        Assert.False(factory.IsRegistered(IndicatorType.ThreeLineBreakSignal));
        Assert.Null(factory.Create(IndicatorType.ThreeLineBreakSignal));
    }

    [Fact]
    public void Create_WithObsoleteCupHandle_ShouldReturnNullNotThrow()
    {
        // CupHandle is deprecated and de-registered from the factory,
        // but the enum member is kept (Obsolete) for ordinal stability.
        IIndicatorFactory factory = new IndicatorFactory();

        Assert.False(factory.IsRegistered(IndicatorType.CupHandle));
        Assert.Null(factory.Create(IndicatorType.CupHandle));
    }
#pragma warning restore CS0618

    [Fact]
    public void Create_WithHighestAndLowest_ShouldReturnRegisteredIndicators()
    {
        IIndicatorFactory factory = new IndicatorFactory();

        Assert.True(factory.IsRegistered(IndicatorType.Highest));
        Assert.True(factory.IsRegistered(IndicatorType.Lowest));
        Assert.NotNull(factory.Create(IndicatorType.Highest));
        Assert.NotNull(factory.Create(IndicatorType.Lowest));
    }

    [Theory]
    [InlineData(IndicatorType.Garch11)]
    [InlineData(IndicatorType.Entropy)]
    [InlineData(IndicatorType.HurstExponent)]
    public void FormerStubIndicators_AreNowRegisteredInFactoryAndOfferedInCatalog(IndicatorType formerStubType)
    {
        // WebAiExpansion plan 04 implemented these three (they used to be unregistered placeholders that returned only nulls).
        IIndicatorFactory factory = new IndicatorFactory();

        Assert.True(factory.IsRegistered(formerStubType));
        Assert.NotNull(factory.Create(formerStubType));

        var catalogProvider = new StockAnalyzer.Core.Services.ScreenerCatalogProvider();
        var catalogItems = catalogProvider.GetCatalogItems(factory);
        Assert.Contains(catalogItems, item => item.IndicatorType == formerStubType);
    }

    [Fact]
    public void Create_WithInvalidParameters_ThrowsArgumentException()
    {
        IIndicatorFactory factory = new IndicatorFactory();
        var invalidParams = new CoreSmaParameter { Period = 0 };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            factory.Create(IndicatorType.SMA, invalidParams);
        });
    }

    [Fact]
    public void AllRegisteredIndicators_DefaultParameters_PassValidateWithoutException()
    {
        IIndicatorFactory factory = new IndicatorFactory();
        var registeredTypes = factory.GetRegisteredTypes();

        foreach (var type in registeredTypes)
        {
            var indicator = factory.Create(type);
            Assert.NotNull(indicator);

            var defaultSettings = indicator.GetDefaultSettings();
            if (defaultSettings?.ParameterObject != null)
            {
                var exception = Record.Exception(() => defaultSettings.ParameterObject.Validate());
                Assert.True(exception == null, $"IndicatorType.{type} default parameter validation threw: {exception?.Message}");

                // Also ensure passing defaultSettings.ParameterObject to Create does not throw
                var configuredIndicator = factory.Create(type, defaultSettings.ParameterObject);
                Assert.NotNull(configuredIndicator);
            }
        }
    }
}


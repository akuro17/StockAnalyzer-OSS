using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models.Training;

/// <summary>
/// Round-trip and validation coverage for <see cref="FeatureSpec"/> and the
/// <see cref="PredictionFeatureMode.ComposedFeatures"/> wiring added for the composed-features
/// (Group 3) training path: an ordered, variable-width mix of individually selected price channels
/// and registered indicators, each with its own <see cref="ChannelNormalization"/>.
/// </summary>
public class FeatureSpecJsonTests
{
    private static TrainingJobConfig ComposedConfig(FeatureSpec spec) => new()
    {
        Symbols = new[] { "7203-T" },
        Architecture = "lstm",
        WindowSize = 60,
        Horizon = 5,
        FeatureMode = PredictionFeatureMode.ComposedFeatures,
        FeatureSpec = spec,
    };

    private static FeatureSpec SampleSpec() => new()
    {
        Channels = new List<FeatureChannel>
        {
            new() { Kind = FeatureChannelKind.Price, Price = PriceType.Close, Normalization = ChannelNormalization.WindowMinMax },
            new() { Kind = FeatureChannelKind.Price, Price = PriceType.High, Normalization = ChannelNormalization.WindowMinMax },
            new()
            {
                Kind = FeatureChannelKind.Indicator,
                Indicator = IndicatorType.RSI,
                Params = new Dictionary<string, string> { ["period"] = "14" },
                Normalization = ChannelNormalization.None,
            },
            new()
            {
                Kind = FeatureChannelKind.Indicator,
                Indicator = IndicatorType.SMA,
                Params = new Dictionary<string, string> { ["period"] = "20" },
                Normalization = ChannelNormalization.WindowZScore,
            },
        },
    };

    [Fact]
    public void ComposedConfig_RoundTrip_PreservesFeatureSpec()
    {
        var original = ComposedConfig(SampleSpec());

        var json = TrainingConfigJson.Serialize(original);
        var roundTripped = TrainingConfigJson.DeserializeConfig(json);

        Assert.Equal(PredictionFeatureMode.ComposedFeatures, roundTripped.FeatureMode);
        Assert.NotNull(roundTripped.FeatureSpec);
        Assert.Equal(FeatureSpec.CurrentSchemaVersion, roundTripped.FeatureSpec!.SchemaVersion);

        // Serializing again yields byte-identical JSON: the wire form is a fixed point.
        Assert.Equal(json, TrainingConfigJson.Serialize(roundTripped));

        var before = original.FeatureSpec!.Channels;
        var after = roundTripped.FeatureSpec!.Channels;
        Assert.Equal(before.Count, after.Count);
        for (int i = 0; i < before.Count; i++)
        {
            Assert.Equal(before[i].Kind, after[i].Kind);
            Assert.Equal(before[i].Price, after[i].Price);
            Assert.Equal(before[i].Indicator, after[i].Indicator);
            Assert.Equal(before[i].Normalization, after[i].Normalization);
            Assert.Equal(before[i].Params, after[i].Params);
        }
    }

    [Fact]
    public void ComposedConfig_Serialize_UsesReadableWireStrings()
    {
        var json = TrainingConfigJson.Serialize(ComposedConfig(SampleSpec()));

        Assert.Contains("\"feature_mode\": \"composed_features\"", json);
        Assert.Contains("\"kind\": \"price\"", json);
        Assert.Contains("\"price\": \"close\"", json);
        Assert.Contains("\"indicator\": \"RSI\"", json);
        Assert.Contains("\"normalization\": \"window_min_max\"", json);
        Assert.Contains("\"normalization\": \"window_zscore\"", json);
    }

    [Fact]
    public void NonComposedConfig_OmitsFeatureSpec()
    {
        var config = new TrainingJobConfig
        {
            Symbols = new[] { "7203-T" },
            Architecture = "lstm",
            WindowSize = 60,
            Horizon = 5,
            FeatureMode = PredictionFeatureMode.OhlcvMinMax,
        };

        var json = TrainingConfigJson.Serialize(config);

        Assert.DoesNotContain("\"feature_spec\"", json);
        Assert.Null(TrainingConfigJson.DeserializeConfig(json).FeatureSpec);
    }

    [Fact]
    public void Deserialize_UnknownIndicatorName_ThrowsJsonException()
    {
        const string json = """
        {"symbols":["7203-T"],"architecture":"lstm","window_size":60,"horizon":5,
         "feature_mode":"composed_features",
         "feature_spec":{"channels":[{"kind":"indicator","indicator":"NotAnIndicator","normalization":"none"}]}}
        """;

        Assert.Throws<JsonException>(() => TrainingConfigJson.DeserializeConfig(json));
    }

    [Fact]
    public void Validate_Composed_WithValidSpec_DoesNotThrow()
        => ComposedConfig(SampleSpec()).Validate();

    [Fact]
    public void Validate_Composed_MissingSpec_Throws()
    {
        var config = new TrainingJobConfig
        {
            Symbols = new[] { "7203-T" },
            Architecture = "lstm",
            WindowSize = 60,
            Horizon = 5,
            FeatureMode = PredictionFeatureMode.ComposedFeatures,
        };

        var ex = Assert.Throws<System.InvalidOperationException>(config.Validate);
        Assert.Contains("FeatureSpec", ex.Message);
    }

    [Fact]
    public void Validate_Composed_EmptyChannels_Throws()
    {
        var config = ComposedConfig(new FeatureSpec { Channels = new List<FeatureChannel>() });

        Assert.Throws<System.InvalidOperationException>(config.Validate);
    }

    [Fact]
    public void Validate_NonComposed_WithSpec_Throws()
    {
        var config = new TrainingJobConfig
        {
            Symbols = new[] { "7203-T" },
            Architecture = "lstm",
            WindowSize = 60,
            Horizon = 5,
            FeatureMode = PredictionFeatureMode.OhlcvMinMax,
            FeatureSpec = SampleSpec(),
        };

        Assert.Throws<System.InvalidOperationException>(config.Validate);
    }

    [Fact]
    public void FeatureChannel_PriceKindWithIndicatorPayload_IsInvalid()
    {
        var channel = new FeatureChannel
        {
            Kind = FeatureChannelKind.Price,
            Price = PriceType.Close,
            Indicator = IndicatorType.RSI,
        };

        Assert.False(channel.IsValid(out var error));
        Assert.NotNull(error);
    }

    private static List<FeatureChannel> RepeatedPriceChannels(int count)
    {
        var channels = new List<FeatureChannel>(count);
        for (int i = 0; i < count; i++)
        {
            channels.Add(new FeatureChannel { Kind = FeatureChannelKind.Price, Price = PriceType.Close });
        }

        return channels;
    }

    [Fact]
    public void IsValid_ChannelCountAtMaxChannels_ReturnsTrue()
    {
        var spec = new FeatureSpec { Channels = RepeatedPriceChannels(FeatureSpec.MaxChannels) };

        Assert.True(spec.IsValid(out var error));
        Assert.Null(error);
    }

    [Fact]
    public void IsValid_ChannelCountOverMaxChannels_ReturnsFalse()
    {
        var spec = new FeatureSpec { Channels = RepeatedPriceChannels(FeatureSpec.MaxChannels + 1) };

        Assert.False(spec.IsValid(out var error));
        Assert.Contains("MaxChannels", error);
    }

    [Theory]
    [InlineData(PriceType.Open, "open")]
    [InlineData(PriceType.High, "high")]
    [InlineData(PriceType.Low, "low")]
    [InlineData(PriceType.Close, "close")]
    [InlineData(PriceType.Median, "median")]
    [InlineData(PriceType.Midpoint, "midpoint")]
    [InlineData(PriceType.Typical, "typical")]
    [InlineData(PriceType.Weighted, "weighted")]
    [InlineData(PriceType.Average, "average")]
    [InlineData(PriceType.HeikinAshiOpen, "heikin_ashi_open")]
    [InlineData(PriceType.HeikinAshiHigh, "heikin_ashi_high")]
    [InlineData(PriceType.HeikinAshiLow, "heikin_ashi_low")]
    [InlineData(PriceType.HeikinAshiClose, "heikin_ashi_close")]
    [InlineData(PriceType.TrueHigh, "true_high")]
    [InlineData(PriceType.TrueLow, "true_low")]
    public void FeatureChannel_AllFifteenPriceTypes_RoundTripCleanly(PriceType type, string wireString)
    {
        var spec = new FeatureSpec
        {
            Channels = new List<FeatureChannel>
            {
                new() { Kind = FeatureChannelKind.Price, Price = type }
            }
        };
        var config = ComposedConfig(spec);

        var json = TrainingConfigJson.Serialize(config);
        Assert.Contains($"\"price\": \"{wireString}\"", json);

        var roundTripped = TrainingConfigJson.DeserializeConfig(json);
        Assert.NotNull(roundTripped.FeatureSpec);
        var row = Assert.Single(roundTripped.FeatureSpec!.Channels);
        Assert.Equal(type, row.Price);
    }

    [Fact]
    public void AddStockAnalyzerSettingsOptions_ReplacesDefaultArraysAndBindsFeatureSpec()
    {
        var configData = new Dictionary<string, string?>
        {
            ["Python:EssentialPackages:0"] = "numpy",
            ["Python:EssentialPackages:1"] = "pandas",
            ["Prediction:WindowSize"] = "40",
            ["Prediction:FeatureMode"] = nameof(PredictionFeatureMode.ComposedFeatures),
            ["Prediction:ClassLabels:0"] = "Buy",
            ["Prediction:ClassLabels:1"] = "Sell",
            ["Prediction:FeatureSpec:SchemaVersion"] = "1",
            ["Prediction:FeatureSpec:Channels:0:Kind"] = "Price",
            ["Prediction:FeatureSpec:Channels:0:Price"] = "Close",
            ["Prediction:FeatureSpec:Channels:0:Normalization"] = "WindowMinMax",
            ["Prediction:FeatureSpec:Channels:1:Kind"] = "Indicator",
            ["Prediction:FeatureSpec:Channels:1:Indicator"] = "RSI",
            ["Prediction:FeatureSpec:Channels:1:Params:period"] = "14",
            ["Prediction:FeatureSpec:Channels:1:Normalization"] = "None",
            ["Prediction:FeatureSpec:Lags:0"] = "1",
            ["Prediction:FeatureSpec:Lags:1"] = "5"
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configData)
            .Build();

        var services = new ServiceCollection();
        services.AddStockAnalyzerSettingsOptions(configuration);

        static T ResolveOptions<T>(IServiceCollection serviceCollection) where T : class, new()
        {
            IConfigureOptions<T>[] setups = serviceCollection
                .Where(d => d.ServiceType == typeof(IConfigureOptions<T>))
                .Select(d => Assert.IsAssignableFrom<IConfigureOptions<T>>(d.ImplementationInstance))
                .ToArray();
            Assert.NotEmpty(setups);
            return new OptionsFactory<T>(setups, Array.Empty<IPostConfigureOptions<T>>()).Create(Options.DefaultName);
        }

        PythonSettings python = ResolveOptions<PythonSettings>(services);
        Assert.Equal(new[] { "numpy", "pandas" }, python.EssentialPackages);

        PredictionSettings prediction = ResolveOptions<PredictionSettings>(services);
        Assert.Equal(40, prediction.WindowSize);
        Assert.Equal(PredictionFeatureMode.ComposedFeatures, prediction.FeatureMode);
        Assert.Equal(new[] { "Buy", "Sell" }, prediction.ClassLabels);
        Assert.NotNull(prediction.FeatureSpec);
        Assert.True(prediction.FeatureSpec!.IsValid(out string? error), error);
        Assert.Equal(2, prediction.FeatureSpec.Channels.Count);
        Assert.Equal(FeatureChannelKind.Price, prediction.FeatureSpec.Channels[0].Kind);
        Assert.Equal(PriceType.Close, prediction.FeatureSpec.Channels[0].Price);
        Assert.Equal(FeatureChannelKind.Indicator, prediction.FeatureSpec.Channels[1].Kind);
        Assert.Equal(IndicatorType.RSI, prediction.FeatureSpec.Channels[1].Indicator);
        Assert.Equal("14", prediction.FeatureSpec.Channels[1].Params["period"]);
        Assert.Equal(new[] { 1, 5 }, prediction.FeatureSpec.Lags);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Single place that binds the configuration sections read by <see cref="StockAnalyzerSettings"/> and
/// <see cref="MarketDataSettings"/>. Shared by the GUI and the read-only composition so the section names exist once.
/// </summary>
public static class StockAnalyzerOptionsServiceCollectionExtensions
{
    public static IServiceCollection AddStockAnalyzerSettingsOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions();
        services.Configure<PythonSettings>(options => BindPythonSettings(configuration.GetSection("Python"), options));
        services.Configure<ChartDefaultSettings>(configuration.GetSection("Chart"));
        services.Configure<PredictionSettings>(options => BindPredictionSettings(configuration.GetSection("Prediction"), options));
        services.Configure<MarketDataSettings>(configuration.GetSection("MarketDataSettings"));
        services.Configure<ScreenerSettings>(configuration.GetSection("Screener"));
        services.Configure<ScatterMetricSettings>(configuration.GetSection(ScatterMetricSettingsValidator.SectionName));
        services.Configure<SmartScreenerSettings>(configuration.GetSection("SmartScreener"));
        services.Configure<InfrastructureSettings>(configuration.GetSection("Infrastructure"));
        services.Configure<MarketStructureSettings>(configuration.GetSection("MarketStructure"));
        services.Configure<PatternRecognitionSettings>(configuration.GetSection("PatternRecognition"));
        services.Configure<ResilienceSettings>(configuration.GetSection("Resilience"));
        services.Configure<LocalizationSettings>(configuration.GetSection("Localization"));
        services.Configure<BacktestSettings>(configuration.GetSection("Backtest"));
        services.Configure<PythonIpcSettings>(configuration.GetSection("PythonIpc"));
        services.Configure<PythonPackageCheckSettings>(configuration.GetSection(PythonPackageCheckSettings.SectionName));
        services.Configure<DrawingInteractionSettings>(configuration.GetSection("DrawingInteraction"));
        services.Configure<RenderingSettings>(configuration.GetSection(RenderingSettings.SectionName));
        services.Configure<CrossTickerAlignmentSettings>(configuration.GetSection(CrossTickerAlignmentSettings.SectionName));
        return services;
    }

    private static void BindPythonSettings(IConfigurationSection section, PythonSettings options)
    {
        // Clear default elements when configuration defines EssentialPackages so ConfigurationBinder
        // replaces instead of appending onto the non-empty default array.
        if (section.GetSection(nameof(PythonSettings.EssentialPackages)).Exists())
        {
            options.EssentialPackages = Array.Empty<string>();
        }

        section.Bind(options);
    }

    private static void BindPredictionSettings(IConfigurationSection section, PredictionSettings options)
    {
        if (section.GetSection(nameof(PredictionSettings.ClassLabels)).Exists())
        {
            options.ClassLabels = Array.Empty<string>();
        }

        IConfigurationSection featureSpecSection = section.GetSection(nameof(PredictionSettings.FeatureSpec));
        if (featureSpecSection.Exists())
        {
            var entries = new List<KeyValuePair<string, string?>>();
            foreach (IConfigurationSection child in section.GetChildren())
            {
                if (string.Equals(child.Key, nameof(PredictionSettings.FeatureSpec), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                FlattenSection(child, child.Key, entries);
            }

            if (entries.Count > 0)
            {
                new ConfigurationBuilder()
                    .AddInMemoryCollection(entries)
                    .Build()
                    .Bind(options);
            }

            options.FeatureSpec = BindFeatureSpec(featureSpecSection);
        }
        else
        {
            section.Bind(options);
        }
    }

    private static void FlattenSection(IConfigurationSection section, string prefix, List<KeyValuePair<string, string?>> target)
    {
        if (section.Value is not null)
        {
            target.Add(new KeyValuePair<string, string?>(prefix, section.Value));
        }

        foreach (IConfigurationSection child in section.GetChildren())
        {
            FlattenSection(child, $"{prefix}:{child.Key}", target);
        }
    }

    private static FeatureSpec BindFeatureSpec(IConfigurationSection section)
    {
        int schemaVersion = FeatureSpec.CurrentSchemaVersion;
        string? rawSchemaVersion = section[nameof(FeatureSpec.SchemaVersion)];
        if (!string.IsNullOrWhiteSpace(rawSchemaVersion))
        {
            if (!int.TryParse(rawSchemaVersion, NumberStyles.Integer, CultureInfo.InvariantCulture, out schemaVersion))
            {
                throw new InvalidOperationException($"Prediction:FeatureSpec:SchemaVersion '{rawSchemaVersion}' is not a valid integer.");
            }
        }

        var channels = new List<FeatureChannel>();
        IConfigurationSection channelsSection = section.GetSection(nameof(FeatureSpec.Channels));
        foreach (IConfigurationSection channelSection in OrderIndexedChildren(channelsSection))
        {
            string? rawKind = channelSection[nameof(FeatureChannel.Kind)];
            if (string.IsNullOrWhiteSpace(rawKind)
                || !Enum.TryParse<FeatureChannelKind>(rawKind, ignoreCase: true, out var kind)
                || !Enum.IsDefined(kind))
            {
                throw new InvalidOperationException($"Prediction:FeatureSpec:Channels[{channelSection.Key}]:Kind '{rawKind}' is not a valid FeatureChannelKind.");
            }

            PriceType? price = null;
            string? rawPrice = channelSection[nameof(FeatureChannel.Price)];
            if (!string.IsNullOrWhiteSpace(rawPrice))
            {
                if (!Enum.TryParse<PriceType>(rawPrice, ignoreCase: true, out var parsedPrice) || !Enum.IsDefined(parsedPrice))
                {
                    throw new InvalidOperationException($"Prediction:FeatureSpec:Channels[{channelSection.Key}]:Price '{rawPrice}' is not a valid PriceType.");
                }
                price = parsedPrice;
            }

            IndicatorType? indicator = null;
            string? rawIndicator = channelSection[nameof(FeatureChannel.Indicator)];
            if (!string.IsNullOrWhiteSpace(rawIndicator))
            {
                if (!Enum.TryParse<IndicatorType>(rawIndicator, ignoreCase: true, out var parsedIndicator) || !Enum.IsDefined(parsedIndicator))
                {
                    throw new InvalidOperationException($"Prediction:FeatureSpec:Channels[{channelSection.Key}]:Indicator '{rawIndicator}' is not a valid IndicatorType.");
                }
                indicator = parsedIndicator;
            }

            ChannelNormalization normalization = ChannelNormalization.None;
            string? rawNorm = channelSection[nameof(FeatureChannel.Normalization)];
            if (!string.IsNullOrWhiteSpace(rawNorm))
            {
                if (!Enum.TryParse<ChannelNormalization>(rawNorm, ignoreCase: true, out normalization) || !Enum.IsDefined(normalization))
                {
                    throw new InvalidOperationException($"Prediction:FeatureSpec:Channels[{channelSection.Key}]:Normalization '{rawNorm}' is not a valid ChannelNormalization.");
                }
            }

            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            IConfigurationSection paramsSection = channelSection.GetSection(nameof(FeatureChannel.Params));
            if (paramsSection.Exists())
            {
                foreach (IConfigurationSection paramChild in paramsSection.GetChildren())
                {
                    if (paramChild.Value is not null)
                    {
                        parameters[paramChild.Key] = paramChild.Value;
                    }
                }
            }

            channels.Add(new FeatureChannel
            {
                Kind = kind,
                Price = price,
                Indicator = indicator,
                Normalization = normalization,
                Params = parameters
            });
        }

        int[] lags = Array.Empty<int>();
        IConfigurationSection lagsSection = section.GetSection(nameof(FeatureSpec.Lags));
        if (lagsSection.Exists())
        {
            var lagList = new List<int>();
            foreach (IConfigurationSection lagChild in OrderIndexedChildren(lagsSection))
            {
                if (!int.TryParse(lagChild.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lagVal))
                {
                    throw new InvalidOperationException($"Prediction:FeatureSpec:Lags[{lagChild.Key}] '{lagChild.Value}' is not a valid integer.");
                }
                lagList.Add(lagVal);
            }
            lags = lagList.ToArray();
        }

        return new FeatureSpec
        {
            SchemaVersion = schemaVersion,
            Channels = channels,
            Lags = lags
        };
    }

    private static IEnumerable<IConfigurationSection> OrderIndexedChildren(IConfigurationSection parent)
    {
        if (!parent.Exists())
        {
            return Array.Empty<IConfigurationSection>();
        }

        return parent.GetChildren()
            .OrderBy(c => int.TryParse(c.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) ? idx : int.MaxValue)
            .ThenBy(c => c.Key, StringComparer.Ordinal);
    }
}

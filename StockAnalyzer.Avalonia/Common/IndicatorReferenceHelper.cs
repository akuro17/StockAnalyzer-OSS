using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Data.Converters;
using StockAnalyzer.Core.Services;
using System.Collections.ObjectModel;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Avalonia.Common;

/// <summary>
/// Helper for constructing reference options in indicator chaining and dynamic driver selection dropdowns.
/// Single Source of Truth (SSoT) for indicator reference option lists.
/// </summary>
public static class IndicatorReferenceHelper
{
    // The list still selects the original settings object. Additional bindings notify the text
    // when a user edits that object; the projected label never enters a store or template.
    public static IMultiValueConverter RegisteredLabelConverter { get; } = new RegisteredLabelProjection();
    private sealed class RegisteredLabelProjection : IMultiValueConverter
    {
        public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
            => values.Count > 0 && values[0] is CoreIndicatorSettings entry ? FormatRegisteredLabel(entry) : string.Empty;
    }

    internal static string FormatRegisteredLabel(CoreIndicatorSettings settings)
    {
        string formatted = settings.GetFormattedDisplayName();
        string? output = settings.OutputSeriesName;
        if (settings.TypeEnum is not { } type || type == IndicatorType.Price || string.IsNullOrWhiteSpace(output))
            return formatted;

        var names = IndicatorOutputSeriesResolver.GetDisplayNames(type);
        if (names.Count < 2) return formatted; // No ambiguity for a single-series indicator.
        string baseName = string.IsNullOrEmpty(settings.DisplayName) ? formatted : settings.DisplayName;
        if (string.Equals(IndicatorOutputSeriesResolver.Normalize(type, output, settings.PriceSource),
                IndicatorResult.MainSeriesName, StringComparison.OrdinalIgnoreCase))
            return baseName;

        // Never guess an unrecognized legacy key from its saved label.
        string? known = names.FirstOrDefault(name => string.Equals(name, output.Trim(), StringComparison.OrdinalIgnoreCase));
        if (known is null || string.Equals(IndicatorOutputSeriesResolver.Normalize(type, known, settings.PriceSource),
                IndicatorResult.MainSeriesName, StringComparison.OrdinalIgnoreCase))
            return formatted;
        string suffix = $"({known})";
        return baseName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? baseName : $"{baseName} {suffix}";
    }

    /// <summary>
    /// Populates the source indicators and dynamic period drivers collections.
    /// </summary>
    public static void PopulateReferenceOptions(
        ObservableCollection<IndicatorReferenceOption> sourceCollection,
        ObservableCollection<IndicatorReferenceOption> driverCollection,
        IEnumerable<CoreIndicatorSettings>? allIndicators,
        string? currentIndicatorId,
        string? selectedSourceId = null,
        string? selectedDriverId = null,
        IEnumerable<CoreIndicatorSettings>? registeredSourceIndicators = null,
        IEnumerable<CoreIndicatorSettings>? registeredDrivers = null)
        => PopulateReferenceOptions(sourceCollection, driverCollection, allIndicators, currentIndicatorId,
            selectedSourceId, selectedDriverId, registeredSourceIndicators, registeredDrivers, null, null);

    internal static void PopulateReferenceOptions(
        ObservableCollection<IndicatorReferenceOption> sourceCollection,
        ObservableCollection<IndicatorReferenceOption> driverCollection,
        IEnumerable<CoreIndicatorSettings>? allIndicators,
        string? currentIndicatorId,
        string? selectedSourceId,
        string? selectedDriverId,
        IEnumerable<CoreIndicatorSettings>? registeredSourceIndicators,
        IEnumerable<CoreIndicatorSettings>? registeredDrivers,
        CoreIndicatorSettings? consumer,
        DynamicPeriodEditSession? edit)
    {
        sourceCollection.Clear();
        driverCollection.Clear();

        var defaultSourceLabel = LocalizationManager.Instance["Label_DefaultPriceSource"] ?? "(Default / Price Type)";
        var defaultDriverLabel = LocalizationManager.Instance["Label_DefaultStaticPeriod"] ?? "(None / Static Parameter)";
        var disabledSuffix = LocalizationManager.Instance["Suffix_Disabled"] ?? " (Disabled)";
        var periodNativeSuffix = LocalizationManager.Instance["Suffix_PeriodNative"] ?? " [Period-native]";

        sourceCollection.Add(new IndicatorReferenceOption { Id = null, DisplayName = defaultSourceLabel, IsOverlay = true });
        driverCollection.Add(new IndicatorReferenceOption { Id = null, DisplayName = defaultDriverLabel, IsOverlay = true });

        var sourceAddedIds = new HashSet<string>();
        var driverAddedIds = new HashSet<string>();

        // 1. Upper tier: Active chart indicators
        if (allIndicators != null)
        {
            foreach (var ind in allIndicators)
            {
                bool isSelf = ind.Id == currentIndicatorId;
                bool isReferenced = ind.Id == selectedSourceId || ind.Id == selectedDriverId;

                if (!isSelf && !string.IsNullOrEmpty(ind.DisplayName) && (ind.IsEnabled || isReferenced)
                    && IndicatorTimeframeUiRules.IsUsableAsChainInput(ind, isReferenced))
                {
                    string suffix = ind.IsEnabled ? string.Empty : disabledSuffix;
                    bool isPeriodNative = consumer is not null && edit?.IsNative(consumer, ind) == true;
                    string nativeTag = isPeriodNative ? periodNativeSuffix : string.Empty;

                    sourceCollection.Add(new IndicatorReferenceOption
                    {
                        Id = ind.Id,
                        DisplayName = $"{ind.DisplayName}{suffix}",
                        IsOverlay = ind.IsOverlay,
                        OverlayPanelId = ind.OverlayPanelId
                    });
                    driverCollection.Add(new DynamicPeriodReferenceOption(ind)
                    {
                        Id = ind.Id,
                        DisplayName = $"{ind.DisplayName}{suffix}{nativeTag}",
                        IsOverlay = ind.IsOverlay,
                        OverlayPanelId = ind.OverlayPanelId
                    });

                    if (!string.IsNullOrEmpty(ind.Id))
                    {
                        sourceAddedIds.Add(ind.Id);
                        driverAddedIds.Add(ind.Id);
                    }
                }
            }
        }

        // 2. Lower tier for sourceCollection: Registered Source Indicators
        if (registeredSourceIndicators != null)
        {
            foreach (var ind in registeredSourceIndicators)
            {
                if (string.IsNullOrEmpty(ind.Id) || ind.Id == currentIndicatorId || sourceAddedIds.Contains(ind.Id)
                    || !IndicatorTimeframeUiRules.IsUsableAsChainInput(ind, ind.Id == selectedSourceId))
                {
                    continue;
                }

                string menuDisplayName = FormatRegisteredLabel(ind);

                if (!string.IsNullOrEmpty(menuDisplayName))
                {
                    sourceCollection.Add(new IndicatorReferenceOption
                    {
                        Id = ind.Id,
                        DisplayName = menuDisplayName,
                        IsOverlay = ind.IsOverlay,
                        OverlayPanelId = ind.OverlayPanelId
                    });

                    sourceAddedIds.Add(ind.Id);

                    // Backward compatibility: If registeredDrivers was omitted, also populate driverCollection as before
                    if (registeredDrivers == null && !driverAddedIds.Contains(ind.Id))
                    {
                        bool isPeriodNative = consumer is not null && edit?.IsNative(consumer, ind) == true;
                        string nativeTag = isPeriodNative ? periodNativeSuffix : string.Empty;

                        driverCollection.Add(new DynamicPeriodReferenceOption(ind)
                        {
                            Id = ind.Id,
                            DisplayName = $"{menuDisplayName}{nativeTag}",
                            IsOverlay = ind.IsOverlay,
                            OverlayPanelId = ind.OverlayPanelId
                        });

                        driverAddedIds.Add(ind.Id);
                    }
                }
            }
        }

        // 3. Lower tier for driverCollection: Registered Dynamic Period Drivers
        if (registeredDrivers != null)
        {
            foreach (var ind in registeredDrivers)
            {
                if (string.IsNullOrEmpty(ind.Id) || ind.Id == currentIndicatorId || driverAddedIds.Contains(ind.Id)
                    || !IndicatorTimeframeUiRules.IsUsableAsChainInput(ind, ind.Id == selectedDriverId))
                {
                    continue;
                }

                string menuDisplayName = FormatRegisteredLabel(ind);

                if (!string.IsNullOrEmpty(menuDisplayName))
                {
                    bool isPeriodNative = consumer is not null && edit?.IsNative(consumer, ind) == true;
                    string nativeTag = isPeriodNative ? periodNativeSuffix : string.Empty;

                    driverCollection.Add(new DynamicPeriodReferenceOption(ind)
                    {
                        Id = ind.Id,
                        DisplayName = $"{menuDisplayName}{nativeTag}",
                        IsOverlay = ind.IsOverlay,
                        OverlayPanelId = ind.OverlayPanelId
                    });

                    driverAddedIds.Add(ind.Id);
                }
            }
        }
    }
}

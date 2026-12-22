using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Configuration.Memory;

namespace StockAnalyzer.McpServer.Limits;

internal readonly record struct McpLimitBand(string Key, object Value, object Minimum, object Maximum);

/// <summary>One immutable snapshot of validated numeric configuration, not a resource or memory guarantee.</summary>
internal sealed class McpLimitsSnapshot
{
    private const string DefaultSource = "default";
    private const string AppSettingsSource = "appsettings";
    private const string UserSettingsSource = "userSettings";
    private const string OverrideSource = "override";

    // Free text may contain private names; styles are not numeric safety limits. Keep them out of this surface.
    internal static IReadOnlySet<string> NonNumericKeys { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(McpLimits.ChartImageFontFamily),
        nameof(McpLimits.DefaultBaselineAboveColor),
        nameof(McpLimits.DefaultBaselineBelowColor),
        nameof(McpLimits.DefaultBaselineLineColor),
    };

    private static readonly IReadOnlyDictionary<string, McpLimitBand> Defaults =
        McpLimitsContract.DescribeValidated(new McpLimits()).ToDictionary(band => band.Key, StringComparer.Ordinal);

    private readonly Entry[] _entries;

    private readonly record struct Entry(McpLimitBand Band, object Default, string Source);

    private McpLimitsSnapshot(Entry[] entries) => _entries = entries;

    internal static McpLimitsSnapshot Create(McpLimits limits, IConfiguration configuration)
    {
        IReadOnlyList<McpLimitBand> bands = McpLimitsContract.DescribeValidated(limits);
        IConfigurationProvider[]? providers = (configuration as IConfigurationRoot)?.Providers.ToArray();
        var entries = new Entry[bands.Count];
        for (int i = 0; i < bands.Count; i++)
        {
            McpLimitBand band = bands[i];
            entries[i] = new Entry(band, Defaults[band.Key].Value, GetSource(configuration, providers, band.Key));
        }

        return new McpLimitsSnapshot(entries);
    }

    internal static bool IsAppSettingsOnly(string key)
        => string.Equals(key, nameof(McpLimits.HostMemoryShareRatio), StringComparison.Ordinal);

    internal static string ConfigurationHint(string key, string primaryAdvice)
    {
        if (!Defaults.TryGetValue(key, out McpLimitBand limit))
        {
            return primaryAdvice;
        }

        string where = IsAppSettingsOnly(key) ? "administrator appsettings" : "user settings or appsettings";
        string band = string.Create(CultureInfo.InvariantCulture, $"{limit.Minimum}..{limit.Maximum}");
        return $"{primaryAdvice} Setting: {McpLimits.SectionName}:{key} ({where}; standard bounds {band} {UnitOf(key)}).";
    }

    private static string GetSource(IConfiguration configuration, IConfigurationProvider[]? providers, string key)
    {
        string fullKey = $"{McpLimits.SectionName}:{key}";
        if (providers is null)
        {
            return configuration[fullKey] is null ? DefaultSource : OverrideSource;
        }

        // Match ConfigurationRoot's last-provider-wins rule, even when the winning value is null.
        for (int i = providers.Length - 1; i >= 0; i--)
        {
            IConfigurationProvider provider = providers[i];
            if (!provider.TryGet(fullKey, out string? text))
            {
                continue;
            }

            return text is null ? DefaultSource : provider switch
            {
                AppSettingsProvider => AppSettingsSource,
                UserOverlayProvider => UserSettingsSource,
                _ => OverrideSource,
            };
        }

        return DefaultSource;
    }

    internal void WriteJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("limits");
        foreach (Entry entry in _entries)
        {
            McpLimitBand band = entry.Band;
            writer.WriteStartObject(band.Key);
            WriteNumber(writer, "effectiveValue", band.Value);
            WriteNumber(writer, "default", entry.Default);
            WriteNumber(writer, "min", band.Minimum);
            WriteNumber(writer, "max", band.Maximum);
            writer.WriteString("unit", UnitOf(band.Key));
            writer.WriteString("scope", IsAppSettingsOnly(band.Key) ? "appsettingsOnly" : "userConfigurable");
            writer.WriteString("source", entry.Source);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteNumber(Utf8JsonWriter writer, string name, object value)
    {
        switch (value)
        {
            case int smallInteger: writer.WriteNumber(name, smallInteger); break;
            case long largeInteger: writer.WriteNumber(name, largeInteger); break;
            case decimal decimalValue: writer.WriteNumber(name, decimalValue); break;
            case double doubleValue: writer.WriteNumber(name, doubleValue); break;
            default: throw new InvalidOperationException("A published limit must be numeric.");
        }
    }

    private static string UnitOf(string key) => key switch
    {
        nameof(McpLimits.ToolTimeoutSeconds) or nameof(McpLimits.HeavyToolTimeoutSeconds)
            or nameof(McpLimits.QueueWaitSeconds) or nameof(McpLimits.MaxAbandonedAgeSeconds) => "seconds",
        nameof(McpLimits.MaxRequestBytes) or nameof(McpLimits.MaxResponseBytes)
            or nameof(McpLimits.MaxDrawingFileBytes) or nameof(McpLimits.MaxManifestBytes) => "bytes",
        nameof(McpLimits.MaxResponseTokens) => "tokens",
        nameof(McpLimits.MaxSymbolsPerMetadataCall) or nameof(McpLimits.MaxScreenerSymbols)
            or nameof(McpLimits.MaxSecondarySymbolsPerCall) or nameof(McpLimits.MaxCrossAssetSymbols)
            or nameof(McpLimits.MaxBreadthSymbols) or nameof(McpLimits.MaxPortfolioBacktestSymbols)
            or nameof(McpLimits.MaxRebalanceUniverseSymbols) or nameof(McpLimits.MaxRebalanceHoldings)
            or nameof(McpLimits.MaxBatchIndicatorSymbols) or nameof(McpLimits.MaxComparisonTargets)
            or nameof(McpLimits.DefaultTickerPageSize) or nameof(McpLimits.MaxTickersPerPage)
            or nameof(McpLimits.MaxFilterEvaluationSymbols) or nameof(McpLimits.MaxChartExportSymbols)
            or nameof(McpLimits.MaxPairScreenSymbols) or nameof(McpLimits.MaxChartExportGroupMembers) => "symbols",
        nameof(McpLimits.MaxCandlesPerRequest) or nameof(McpLimits.DefaultCandleCount)
            or nameof(McpLimits.DefaultSummaryTrendBars)
            or nameof(McpLimits.MaxForwardBars) or nameof(McpLimits.MaxOutputTailBars)
            or nameof(McpLimits.DefaultOutputTailBars) or nameof(McpLimits.MaxBatchIndicatorTailBars)
            or nameof(McpLimits.MaxChartImageBars) or nameof(McpLimits.DefaultChartImageBars)
            or nameof(McpLimits.MaxImageBarsListed) or nameof(McpLimits.BacktestMinBarsForRatioMetrics)
            or nameof(McpLimits.MaxPairSpreadSeriesBars) or nameof(McpLimits.DefaultPairSpreadSeriesBars)
            or nameof(McpLimits.MaxProjectionBars) or nameof(McpLimits.MinBarsToRenderNormalized)
            or nameof(McpLimits.DefaultNormalizationBars) or nameof(McpLimits.MaxPivotStrength) => "bars",
        nameof(McpLimits.MaxCatalystHorizonDays) => "calendarDays",
        nameof(McpLimits.MaxRebalanceDates) or nameof(McpLimits.MaxDrawingEvaluationDates) => "dates",
        nameof(McpLimits.MaxSeasonalityYears) => "years",
        nameof(McpLimits.MaxChartImageWidth) or nameof(McpLimits.MaxChartImageHeight)
            or nameof(McpLimits.DefaultChartImageWidth) or nameof(McpLimits.DefaultChartImageHeight)
            or nameof(McpLimits.MinCompactImageWidthPx) or nameof(McpLimits.MinCompactImageHeightPx)
            or nameof(McpLimits.CompactChartMaxPixels) or nameof(McpLimits.MaxBatchTotalPixels)
            or nameof(McpLimits.MinLineBarSpacingPx) => "pixels",
        nameof(McpLimits.BacktestSizingWarnRatio) or nameof(McpLimits.HostMemoryShareRatio) => "ratio",
        nameof(McpLimits.CompactVerticalPaddingPercent) => "percent",
        _ => "count",
    };

    internal sealed class AppSettingsConfigurationSource : JsonConfigurationSource
    {
        internal Action<Stream>? ValidateJson { get; init; }

        public override IConfigurationProvider Build(IConfigurationBuilder builder)
        {
            EnsureDefaults(builder);
            return new AppSettingsProvider(this);
        }
    }

    private sealed class AppSettingsProvider(AppSettingsConfigurationSource source) : JsonConfigurationProvider(source)
    {
        public override void Load(Stream stream)
        {
            if (source.ValidateJson is null)
            {
                base.Load(stream);
                return;
            }

            // Reuse the opened file stream where possible, otherwise buffer only this provider.
            if (stream.CanSeek)
            {
                long position = stream.Position;
                source.ValidateJson(stream);
                stream.Position = position;
                base.Load(stream);
                return;
            }

            using var json = new MemoryStream();
            stream.CopyTo(json);
            json.Position = 0;
            source.ValidateJson(json);
            json.Position = 0;
            base.Load(json);
        }
    }

    internal sealed class UserOverlayConfigurationSource(IEnumerable<KeyValuePair<string, string?>> allowedEntries) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder)
            => new UserOverlayProvider(new MemoryConfigurationSource { InitialData = allowedEntries });
    }

    private sealed class UserOverlayProvider(MemoryConfigurationSource source) : MemoryConfigurationProvider(source) { }
}

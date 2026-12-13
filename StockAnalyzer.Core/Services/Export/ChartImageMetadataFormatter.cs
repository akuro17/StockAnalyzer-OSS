using System;
using System.Collections.Generic;
using System.Globalization;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Shared Single Source of Truth for normalizing and formatting <see cref="ChartImageMetadata"/> fields
/// across image metadata encoders (PNG iTXt, JPEG EXIF).
/// </summary>
public static class ChartImageMetadataFormatter
{
    public static string TrimOrEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    public static string FormatDateRange(DateTime start, DateTime end)
        => string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM-dd} ~ {end:yyyy-MM-dd}");

    public static string FormatSoftware(string? applicationName, string? version)
        => $"{TrimOrEmpty(applicationName)} v{TrimOrEmpty(version)}";

    public static List<(string Key, string Value)> BuildEntries(ChartImageMetadata metadata)
    {
        var entries = new List<(string Key, string Value)>();
        var symbol = TrimOrEmpty(metadata.Symbol);
        var company = TrimOrEmpty(metadata.CompanyName);
        var timeframe = TrimOrEmpty(metadata.Timeframe);
        var indicators = TrimOrEmpty(metadata.IndicatorsSummary);
        var appName = TrimOrEmpty(metadata.ApplicationName);
        var version = TrimOrEmpty(metadata.Version);

        if (!string.IsNullOrEmpty(symbol))
        {
            entries.Add(("Symbol", symbol));
            entries.Add(("Title", string.IsNullOrEmpty(company)
                ? $"StockAnalyzer Chart - {symbol}"
                : $"StockAnalyzer Chart - {symbol} ({company})"));
        }

        if (!string.IsNullOrEmpty(company))
        {
            entries.Add(("Company", company));
        }

        if (!string.IsNullOrEmpty(timeframe))
        {
            entries.Add(("Timeframe", timeframe));
        }

        if (metadata.StartDate.HasValue && metadata.EndDate.HasValue)
        {
            entries.Add(("DateRange", FormatDateRange(metadata.StartDate.Value, metadata.EndDate.Value)));
        }

        if (!string.IsNullOrEmpty(indicators))
        {
            entries.Add(("Indicators", indicators));
        }

        entries.Add(("Creation Time", metadata.GeneratedAt.ToString("o", CultureInfo.InvariantCulture)));
        entries.Add(("Software", FormatSoftware(appName, version)));

        var style = TrimOrEmpty(metadata.Style);
        if (!string.IsNullOrEmpty(style))
        {
            entries.Add(("Style", style));
        }

        var styleHash = TrimOrEmpty(metadata.StyleHash);
        if (!string.IsNullOrEmpty(styleHash))
        {
            entries.Add(("StyleHash", styleHash));
        }

        var dataAsOf = TrimOrEmpty(metadata.DataAsOf);
        if (!string.IsNullOrEmpty(dataAsOf))
        {
            entries.Add(("DataAsOf", dataAsOf));
        }

        if (!string.IsNullOrWhiteSpace(metadata.DetailedJson))
        {
            entries.Add(("Comment", metadata.DetailedJson.Trim()));
        }

        return entries;
    }
}

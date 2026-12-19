using System.Globalization;
using System.Text;
using System.Text.Json;
using StockAnalyzer.McpServer.Resources;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>JSON output conventions of the tools: compact text, invariant culture, decimals written as numbers (never through double).</summary>
internal static class ToolJson
{
    /// <summary>The date format of every date a tool accepts or returns.</summary>
    public const string DateFormat = "yyyy-MM-dd";
    public const string InclusiveEndDateDescription = $"Inclusive evaluation cutoff ({DateFormat}).";

    /// <summary>The date-time format of stored times: as stored, no offset and no Z (stored bar times are not UTC-qualified).</summary>
    public const string DateTimeFormat = "yyyy-MM-ddTHH:mm:ss";

    /// <summary>A moment in UTC with a fixed 24-character shape (milliseconds always written, even when zero), so the text sorts in time order.</summary>
    public const string TimestampUtcFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public const string ToolDocPrefix = $"{McpResourceRegistry.UriScheme}docs/tools/";

    public static string DocUri(string toolName) => $"{ToolDocPrefix}{toolName}";

    public static string DocLink(string toolName) => $"Docs: {DocUri(toolName)}";

    public static string Build(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Writes <paramref name="value"/> as a number, or a JSON null when it has no value (a decimal is written as a number, never through double).</summary>
    public static void WriteNullableNumber(Utf8JsonWriter writer, string name, decimal? value)
    {
        if (value is { } present)
        {
            writer.WriteNumber(name, present);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    /// <summary>Writes <paramref name="value"/> as a whole number, or a JSON null when it has no value.</summary>
    public static void WriteNullableNumber(Utf8JsonWriter writer, string name, long? value)
    {
        if (value is { } present)
        {
            writer.WriteNumber(name, present);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    public static void WriteStringArray(Utf8JsonWriter writer, string name, IReadOnlyList<string> values)
    {
        writer.WriteStartArray(name);
        foreach (string value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    public static void WriteNullableValue(Utf8JsonWriter writer, decimal? value)
    {
        if (value is { } present)
        {
            writer.WriteNumberValue(present);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    public static void WriteNullableValue(Utf8JsonWriter writer, int? value)
    {
        if (value is { } present)
        {
            writer.WriteNumberValue(present);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    public static void WriteNullableValue(Utf8JsonWriter writer, string? value)
    {
        if (value is { } present)
        {
            writer.WriteStringValue(present);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    public static string FormatDate(DateTime value) => value.ToString(DateFormat, CultureInfo.InvariantCulture);

    public static string FormatDate(DateOnly value) => value.ToString(DateFormat, CultureInfo.InvariantCulture);

    public static string FormatTimestampUtc(DateTimeOffset value) => value.UtcDateTime.ToString(TimestampUtcFormat, CultureInfo.InvariantCulture);

    public static string FormatDateTime(DateTime value) => value.ToString(DateTimeFormat, CultureInfo.InvariantCulture);
}

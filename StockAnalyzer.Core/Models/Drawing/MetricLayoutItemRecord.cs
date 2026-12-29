using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Models.Drawing;

/// <summary>
/// Per-metric canvas display visibility and order entry for range diagnostic/distribution drawings.
/// Independent of Data-tab and MCP <c>GetCalculatedValues</c> output, which always exposes all calculated metrics.
/// </summary>
public sealed class MetricLayoutItemRecord : ICloneable, IEquatable<MetricLayoutItemRecord>
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("isVisible")]
    public bool IsVisible { get; set; } = true;

    public MetricLayoutItemRecord Clone() => new()
    {
        Key = Key,
        IsVisible = IsVisible
    };

    object ICloneable.Clone() => Clone();

    public bool Equals(MetricLayoutItemRecord? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return string.Equals(Key, other.Key, StringComparison.Ordinal)
            && IsVisible == other.IsVisible;
    }

    public override bool Equals(object? obj) => Equals(obj as MetricLayoutItemRecord);

    public override int GetHashCode() => HashCode.Combine(Key, IsVisible);

    public static List<MetricLayoutItemRecord> CloneList(IReadOnlyList<MetricLayoutItemRecord>? source)
    {
        if (source is null || source.Count == 0)
        {
            return new List<MetricLayoutItemRecord>();
        }

        var copy = new List<MetricLayoutItemRecord>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            if (source[i] is { } item)
            {
                copy.Add(item.Clone());
            }
        }
        return copy;
    }
}

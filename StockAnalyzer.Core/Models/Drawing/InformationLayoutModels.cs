using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Models.Drawing;

public enum InformationItemKind
{
    Field = 0,
    LineBreak = 1
}

public enum InformationSlotLayoutMode
{
    Vertical = 0,
    Horizontal = 1
}

/// <summary>
/// Configurable entry inside the Information HUD layout list.
/// Represents either a Data-tab field/slot or an explicit user-inserted line break.
/// Uses nullable ARGB uint so null ("inherit semantic/card color") vs explicit color
/// round-trips identically in both Core WorkspaceSettings and Avalonia drawing serialization.
/// </summary>
public sealed class InformationLayoutItemRecord : ICloneable, IEquatable<InformationLayoutItemRecord>
{
    [JsonPropertyName("entryId")]
    public Guid EntryId { get; set; } = Guid.NewGuid();

    [JsonPropertyName("kind")]
    public InformationItemKind Kind { get; set; } = InformationItemKind.Field;

    [JsonPropertyName("fieldKey")]
    public string FieldKey { get; set; } = string.Empty;

    [JsonPropertyName("isVisible")]
    public bool IsVisible { get; set; } = true;

    [JsonPropertyName("customFontColorArgb")]
    public uint? CustomFontColorArgb { get; set; }

    public InformationLayoutItemRecord Clone() => new()
    {
        EntryId = EntryId,
        Kind = Kind,
        FieldKey = FieldKey,
        IsVisible = IsVisible,
        CustomFontColorArgb = CustomFontColorArgb
    };

    object ICloneable.Clone() => Clone();

    public bool Equals(InformationLayoutItemRecord? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return EntryId == other.EntryId
            && Kind == other.Kind
            && string.Equals(FieldKey, other.FieldKey, StringComparison.Ordinal)
            && IsVisible == other.IsVisible
            && CustomFontColorArgb == other.CustomFontColorArgb;
    }

    public override bool Equals(object? obj) => Equals(obj as InformationLayoutItemRecord);

    public override int GetHashCode() => HashCode.Combine(EntryId, Kind, FieldKey, IsVisible, CustomFontColorArgb);
}

/// <summary>
/// Workspace/tab-level persistent state for the Information HUD card.
/// Stored in WorkspaceSettings / PanelChartSettings / DetachedTabInfo (never per-ticker drawing files).
/// </summary>
public sealed class InformationHudSettings
{
    public bool IsActive { get; set; }
    public bool IsPinnedToChart { get; set; } = true;
    public long AnchorTimeTicks { get; set; }
    public DateTimeKind AnchorTimeKind { get; set; } = DateTimeKind.Utc;
    public decimal AnchorPrice { get; set; }
    public string? CustomName { get; set; }
    public uint StrokeColorArgb { get; set; }
    public double Thickness { get; set; } = 1.0;
    public uint? FillColorArgb { get; set; }
    public int FillOpacity { get; set; } = 10;
    public int BorderOpacity { get; set; } = 100;
    public uint? FontColorArgb { get; set; }
    public double? FontSize { get; set; }
    public bool IsVisible { get; set; } = true;
    public bool IsLocked { get; set; }
    public InformationSlotLayoutMode IndicatorsSlotMode { get; set; } = InformationSlotLayoutMode.Vertical;
    public InformationSlotLayoutMode DrawingsSlotMode { get; set; } = InformationSlotLayoutMode.Vertical;
    public List<InformationLayoutItemRecord> LayoutItems { get; set; } = new();

    public InformationHudSettings Clone()
    {
        var sourceItems = LayoutItems ?? new List<InformationLayoutItemRecord>();
        var copy = new InformationHudSettings
        {
            IsActive = IsActive,
            IsPinnedToChart = IsPinnedToChart,
            AnchorTimeTicks = AnchorTimeTicks,
            AnchorTimeKind = AnchorTimeKind,
            AnchorPrice = AnchorPrice,
            CustomName = CustomName,
            StrokeColorArgb = StrokeColorArgb,
            Thickness = Thickness,
            FillColorArgb = FillColorArgb,
            FillOpacity = FillOpacity,
            BorderOpacity = BorderOpacity,
            FontColorArgb = FontColorArgb,
            FontSize = FontSize,
            IsVisible = IsVisible,
            IsLocked = IsLocked,
            IndicatorsSlotMode = IndicatorsSlotMode,
            DrawingsSlotMode = DrawingsSlotMode,
            LayoutItems = new List<InformationLayoutItemRecord>(sourceItems.Count)
        };
        for (int i = 0; i < sourceItems.Count; i++)
        {
            if (sourceItems[i] != null)
            {
                copy.LayoutItems.Add(sourceItems[i].Clone());
            }
        }
        return copy;
    }
}

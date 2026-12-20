using System;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>The catalyst order shared by the v4 fallback and GUI snapshots; matches v5 SQL.</summary>
public static class CatalystNoteOrdering
{
    public static int Compare(Note a, Note b)
    {
        int dateCompare = Nullable.Compare(a.CatalystDate?.Date, b.CatalystDate?.Date);
        if (dateCompare != 0) return dateCompare;
        int ticksCompare = NoteRowCodec.ToUtcTicks(b.CreatedAt).CompareTo(NoteRowCodec.ToUtcTicks(a.CreatedAt));
        if (ticksCompare != 0) return ticksCompare;
        return string.CompareOrdinal(b.Id.ToString("D"), a.Id.ToString("D"));
    }
}

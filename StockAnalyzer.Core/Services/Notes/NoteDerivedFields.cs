using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>The fields a Note derives from what was typed; every writer of notes.db applies this before saving.</summary>
public static class NoteDerivedFields
{
    public static Note Apply(Note note) => note with
    {
        Hashtags = HashtagExtractor.Extract(note.Body),
        LinkUrls = UrlExtractor.Extract(note.Body),
        CatalystDate = note.CatalystDate?.Date,
    };
}

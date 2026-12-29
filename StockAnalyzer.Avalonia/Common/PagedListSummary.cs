using System;
using System.Globalization;

namespace StockAnalyzer.Avalonia.Common;

/// <summary>
/// Orthogonal fetch/query completion state shared by paged Notes UI lists
/// (<c>UpcomingCatalysts</c> and <c>NoteTimelineViewModel</c> main timeline; <c>N-08 U1=A</c>).
/// Separate from both <see cref="PagedListSummary.HasMore"/> (additional items in the matched set)
/// and <see cref="PagedListSummary.IsSearchTruncated"/> (scan-window limit reached).
/// </summary>
public enum PagedListReadState
{
    Unknown = 0,
    Confirmed = 1,
    Failed = 2,
    Canceled = 3,
}

/// <summary>
/// Immutable single source of truth for paged list counts and truncation states shared across
/// <c>UpcomingCatalysts</c> and the main timeline of <c>NoteTimelineViewModel</c>.
///
/// <para><b>MCP vs UI Terminology Mapping (N-08):</b></para>
/// <list type="table">
/// <item><term>sa_search_notes.truncated / sa_list_upcoming_catalysts.truncated</term><description>UI <see cref="HasMore"/> (<c>HasNextCatalystsPage</c> / <c>HasMoreVisibleNotes</c>)</description></item>
/// <item><term>sa_search_notes.isSearchTruncated</term><description>UI <see cref="IsSearchTruncated"/> (<c>IsSearchTruncatedVisible</c> standalone banner; N/A for Catalysts)</description></item>
/// <item><term>totalMatched</term><description>UI <see cref="TotalMatched"/> (<c>int?</c>, <see langword="null"/> when <see cref="ReadState"/> != <see cref="PagedListReadState.Confirmed"/>)</description></item>
/// <item><term>returnedCount</term><description>UI <see cref="ReturnedCount"/> (<c>R</c>, strictly restricted to matched-set IDs so <c>0 &lt;= R &lt;= N</c>)</description></item>
/// </list>
/// </summary>
public readonly record struct PagedListSummary(
    PagedListReadState ReadState,
    int Offset,
    int ReturnedCount,
    int? TotalMatched,
    bool HasMore,
    bool IsSearchTruncated)
{
    /// <summary>Creates a normalized <see cref="PagedListSummary"/> preserving <see langword="null"/> when unconfirmed.</summary>
    public static PagedListSummary Create(
        PagedListReadState readState,
        int offset,
        int returnedCount,
        int? totalMatched,
        bool hasMore,
        bool isSearchTruncated = false)
    {
        int safeOffset = Math.Max(0, offset);
        int safeReturned = Math.Max(0, returnedCount);
        int? safeTotal = readState == PagedListReadState.Confirmed && totalMatched is { } total
            ? Math.Max(0, total)
            : null;
        return new PagedListSummary(readState, safeOffset, safeReturned, safeTotal, hasMore, isSearchTruncated);
    }

    /// <summary>
    /// Formats the count label without appending scan-truncation suffixes (<c>N-08 U2=B</c>).
    /// Returns <see cref="string.Empty"/> when <see cref="ReadState"/> is not <see cref="PagedListReadState.Confirmed"/>
    /// or <see cref="TotalMatched"/> is <see langword="null"/>.
    /// </summary>
    public string FormatCountText(string? countFormat, string? emptyCountText, IFormatProvider? formatProvider = null)
    {
        if (ReadState != PagedListReadState.Confirmed || TotalMatched is not { } total)
        {
            return string.Empty;
        }

        if (total == 0)
        {
            return emptyCountText ?? string.Empty;
        }

        if (ReturnedCount <= 0)
        {
            return string.Empty;
        }

        return string.Format(
            formatProvider ?? CultureInfo.InvariantCulture,
            countFormat ?? "{0}-{1} of {2}",
            Offset + 1,
            (long)Offset + ReturnedCount,
            total);
    }

    /// <summary>Formats orthogonal status messages for <see cref="PagedListReadState"/>.</summary>
    public static string FormatStatusText(
        PagedListReadState readState,
        string? unknownText,
        string? failedText,
        string? canceledText) => readState switch
    {
        PagedListReadState.Unknown => unknownText ?? string.Empty,
        PagedListReadState.Failed => failedText ?? string.Empty,
        PagedListReadState.Canceled => canceledText ?? string.Empty,
        _ => string.Empty,
    };
}

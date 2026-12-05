using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>What the note tools offered with <c>--enable-notes-write</c> share: reading their arguments, answering a write and reporting why one failed.</summary>
internal static class NoteWriteToolSupport
{
    public const string NoteIdArgument = "noteId";
    public const string BodyArgument = "body";
    public const string RelatedTickerArgument = NoteClearFields.RelatedTicker;
    public const string CatalystDateArgument = NoteClearFields.CatalystDate;
    public const string ChartAnchorDateArgument = NoteClearFields.ChartAnchorDate;
    public const string ChartTimeFrameArgument = NoteClearFields.ChartTimeFrame;
    public const string ExpectedRevisionArgument = "expectedRevision";
    public const string ClearFieldsArgument = "clearFields";

    public static IReadOnlyList<string> TimeFrameNames { get; } = ReadOnlyGatewayContract.SupportedTimeFrames.Select(frame => frame.ToString()).ToArray();

    public static Guid RequiredNoteId(JsonElement arguments)
        => ParseNoteId(ToolArgs.String(arguments, NoteIdArgument) ?? string.Empty);

    public static Guid? OptionalNoteId(JsonElement arguments)
        => ToolArgs.String(arguments, NoteIdArgument) is { } text ? ParseNoteId(text) : null;

    private static Guid ParseNoteId(string text)
        => Guid.TryParse(text, out Guid id) && id != Guid.Empty
            ? id
            : throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{NoteIdArgument}' must be a non-empty UUID.", NoteIdArgument);

    /// <summary>The note text exactly as given, or null when the argument is left out.</summary>
    public static string? Body(JsonElement arguments)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, BodyArgument, out JsonElement value))
        {
            return null;
        }

        string body;
        try
        {
            body = value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            // An escape that is half a surrogate pair cannot be read as text.
            throw NotText();
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{BodyArgument}' must not be empty or white space only.", BodyArgument);
        }

        if (!IsStorableText(body))
        {
            throw NotText();
        }

        return body;

        static ToolException NotText() => new(ToolErrorCodes.InvalidArgument, $"Argument '{BodyArgument}' contains U+0000 or an unpaired surrogate.", BodyArgument);
    }

    private static bool IsStorableText(string text)
    {
        ReadOnlySpan<char> rest = text;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out Rune rune, out int consumed) != System.Buffers.OperationStatus.Done || rune.Value == 0)
            {
                return false;
            }

            rest = rest[consumed..];
        }

        return true;
    }

    /// <summary>The canonical symbol of the ticker list, or null when the argument is left out.</summary>
    public static async Task<string?> RelatedTickerAsync(JsonElement arguments, SymbolResolver symbols, CancellationToken cancellationToken)
        => NonEmpty(arguments, RelatedTickerArgument) is { } text
            ? await symbols.ResolveAsync(text, RelatedTickerArgument, cancellationToken, allowSynthetic: false).ConfigureAwait(false)
            : null;

    public static DateTime? Date(JsonElement arguments, string name) => ToolArgs.Date(arguments, name)?.ToDateTime(TimeOnly.MinValue);

    public static TimeFrame? ChartTimeFrame(JsonElement arguments)
        => ToolArgs.String(arguments, ChartTimeFrameArgument) is { } name ? ToolArgs.SupportedTimeFrame(name, ChartTimeFrameArgument) : null;

    public static string RequiredRevision(JsonElement arguments)
        => NonEmpty(arguments, ExpectedRevisionArgument)
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{ExpectedRevisionArgument}' must not be empty.", ExpectedRevisionArgument);

    private static string? NonEmpty(JsonElement arguments, string name)
    {
        string? text = ToolArgs.String(arguments, name);
        return text is { Length: 0 }
            ? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{name}' must not be empty.", name)
            : text;
    }

    /// <summary>The answer of a write, or the error that says why nothing was written. Small on purpose: a response over the size budget after the
    /// commit would report a successful write as a failure, so the text and the lists are only counted.</summary>
    /// <param name="conflictMessage">Replaces the message of a CONFLICT, for a tool whose conflict has another cause.</param>
    /// <param name="conflictHint">Replaces the hint of a CONFLICT together with <paramref name="conflictMessage"/>.</param>
    public static string Answer(NoteWriteResult result, string? conflictMessage = null, string? conflictHint = null)
    {
        string status = result.Status switch
        {
            NoteWriteStatus.Created => "created",
            NoteWriteStatus.AlreadyExists => "alreadyExists",
            NoteWriteStatus.Updated => "updated",
            NoteWriteStatus.Unchanged => "unchanged",
            NoteWriteStatus.Deleted => "deleted",
            NoteWriteStatus.AlreadyDeleted => "alreadyDeleted",
            _ => throw Failure(result.Status, conflictMessage, conflictHint),
        };
        var note = result.Note!;
        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("status", status);
            writer.WriteString(NoteIdArgument, note.Id.ToString());
            writer.WriteString("revision", NoteRevision.Of(note));
            writer.WriteString("updatedAt", ToolJson.FormatDateTime(note.UpdatedAt));
            writer.WriteNumber("hashtagCount", note.Hashtags.Length);
            writer.WriteNumber("linkUrlCount", note.LinkUrls.Length);
            writer.WriteEndObject();
        });
    }

    public static ToolException NoteNotFound()
        => new(ToolErrorCodes.NoteNotFound, "No note has this id (a note in the trash is not read).", NoteIdArgument, "Call sa_search_notes for current ids.");

    private static ToolException Failure(NoteWriteStatus status, string? conflictMessage, string? conflictHint) => status switch
    {
        NoteWriteStatus.NotFound => NoteNotFound(),
        NoteWriteStatus.InTrash => new ToolException(ToolErrorCodes.Conflict, "The note is in the trash.", NoteIdArgument,
            "The note is in the trash; restore it in the application."),
        NoteWriteStatus.Conflict => new ToolException(ToolErrorCodes.Conflict, conflictMessage ?? "The stored note differs from the one this call expects.", null,
            conflictHint ?? "Call sa_get_note and retry with its revision."),
        NoteWriteStatus.Forbidden => new ToolException(ToolErrorCodes.ForbiddenOperation, "This note was not created through MCP.", NoteIdArgument,
            $"Only notes created through MCP can be changed. The owner can set {NoteWriteSettings.SectionName}:{nameof(NoteWriteSettings.AllowModifyAppNotes)}."),
        NoteWriteStatus.ImageTokenViolation => new ToolException(ToolErrorCodes.InvalidArgument, "The new text changes which images the note shows.", BodyArgument,
            "Keep every [[note-image:...]] token and add none."),
        NoteWriteStatus.SchemaNotReady => new ToolException(ToolErrorCodes.DataUnavailable, "The notes database is not ready for writing.", null,
            "Start the current StockAnalyzer application once, then retry."),
        NoteWriteStatus.Busy => new ToolException(ToolErrorCodes.ServerBusy, "The notes database is in use by another writer.", null, "Retry in a moment."),
        NoteWriteStatus.Unavailable => new ToolException(ToolErrorCodes.DataUnavailable, "The notes database cannot be written."),
        _ => new ToolException(ToolErrorCodes.InternalError, ToolErrorCodes.UnexpectedErrorMessage),
    };
}

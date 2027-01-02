using System.Text.Json;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>What the note tools offered with <c>--enable-notes-write</c> share: reading their arguments, answering a write and reporting why one failed.</summary>
internal static class NoteWriteToolSupport
{
    public const string NoteIdArgument = "noteId";
    public const string DryRunArgument = "dryRun";
    public const string DryRunDescription = "True previews without writing; omitted/null/false applies.";
    public const string BodyArgument = "body";
    public const string RelatedTickerArgument = NoteClearFields.RelatedTicker;
    public const string CatalystDateArgument = NoteClearFields.CatalystDate;
    public const string ChartAnchorDateArgument = NoteClearFields.ChartAnchorDate;
    public const string ChartTimeFrameArgument = NoteClearFields.ChartTimeFrame;
    public const string ExpectedRevisionArgument = "expectedRevision";
    public const string ClearFieldsArgument = "clearFields";

    public static IReadOnlyList<string> TimeFrameNames { get; } = ReadOnlyGatewayContract.SupportedTimeFrames.Select(frame => frame.ToString()).ToArray();

    public static readonly string[] ClearableFields =
    {
        NoteClearFields.RelatedTicker, NoteClearFields.CatalystDate, NoteClearFields.ChartAnchorDate, NoteClearFields.ChartTimeFrame,
    };

    public static Guid RequiredNoteId(JsonElement arguments, string? parameterPath = null)
        => ParseNoteId(ToolArgs.String(arguments, NoteIdArgument) ?? string.Empty, parameterPath ?? NoteIdArgument);

    public static Guid? OptionalNoteId(JsonElement arguments, string? parameterPath = null)
        => ToolArgs.String(arguments, NoteIdArgument) is { } text ? ParseNoteId(text, parameterPath ?? NoteIdArgument) : null;

    private static Guid ParseNoteId(string text, string parameterPath)
        => Guid.TryParse(text, out Guid id) && id != Guid.Empty
            ? id
            : throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{parameterPath}' must be a non-empty UUID.", parameterPath);

    /// <summary>The note text exactly as given, or null when the argument is left out.</summary>
    public static string? Body(JsonElement arguments, string? parameterPath = null)
    {
        string path = parameterPath ?? BodyArgument;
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
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{path}' must not be empty or white space only.", path);
        }

        if (!IsStorableText(body))
        {
            throw NotText();
        }

        if (System.Text.Encoding.UTF8.GetByteCount(body) > NoteRepository.BodyHardLimitUtf8Bytes)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{path}' exceeds the maximum allowed {NoteRepository.BodyHardLimitUtf8Bytes} UTF-8 bytes.",
                path);
        }

        return body;

        ToolException NotText() => new(ToolErrorCodes.InvalidArgument, $"Argument '{path}' contains U+0000 or an unpaired surrogate.", path);
    }

    private static bool IsStorableText(string text) => StorableTextValidator.IsStorableText(text);

    /// <summary>The canonical symbol of the ticker list, or null when the argument is left out.</summary>
    public static async Task<string?> RelatedTickerAsync(JsonElement arguments, SymbolResolver symbols, CancellationToken cancellationToken)
        => NonEmpty(arguments, RelatedTickerArgument) is { } text
            ? await symbols.ResolveAsync(text, RelatedTickerArgument, cancellationToken, allowSynthetic: false).ConfigureAwait(false)
            : null;

    public static DateTime? Date(JsonElement arguments, string name, string? parameterPath = null)
    {
        try
        {
            return ToolArgs.Date(arguments, name)?.ToDateTime(TimeOnly.MinValue);
        }
        catch (ToolException error) when (parameterPath is not null && error.Code == ToolErrorCodes.InvalidArgument)
        {
            throw new ToolException(error.Code, $"Argument '{parameterPath}' must be a date in the form {ToolJson.DateFormat}.", parameterPath, error.Hint);
        }
    }

    public static TimeFrame? ChartTimeFrame(JsonElement arguments, string? parameterPath = null)
        => ToolArgs.String(arguments, ChartTimeFrameArgument) is { } name ? ToolArgs.SupportedTimeFrame(name, parameterPath ?? ChartTimeFrameArgument) : null;

    public static string RequiredRevision(JsonElement arguments)
        => NonEmpty(arguments, ExpectedRevisionArgument)
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{ExpectedRevisionArgument}' must not be empty.", ExpectedRevisionArgument);

    public static string? OptionalNonEmpty(JsonElement arguments, string name, string? parameterPath = null)
        => NonEmpty(arguments, name, parameterPath);

    public static HashSet<string> ReadClearFields(JsonElement arguments, string? parameterPath = null)
    {
        string path = parameterPath ?? ClearFieldsArgument;
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (string field in ToolArgs.StringArray(arguments, ClearFieldsArgument) ?? Array.Empty<string>())
        {
            if (!ClearableFields.Contains(field, StringComparer.Ordinal))
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{path}' names a field that cannot be emptied.",
                    path, $"Allowed values: {string.Join(", ", ClearableFields)}.");
            }

            fields.Add(field);
        }

        return fields;
    }

    public static void ValidateNoClearFieldConflicts(JsonElement arguments, IReadOnlySet<string> clearFields, string parameterPrefix = "")
    {
        foreach (string field in clearFields)
        {
            if (ToolArgs.HasNonNullProperty(arguments, field, out _))
            {
                string path = $"{parameterPrefix}{field}";
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{path}' is both set and listed in {ClearFieldsArgument}.", path);
            }
        }
    }

    private static string? NonEmpty(JsonElement arguments, string name, string? parameterPath = null)
    {
        string? text = ToolArgs.String(arguments, name);
        string path = parameterPath ?? name;
        return text is { Length: 0 }
            ? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{path}' must not be empty.", path)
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

    internal static INoteSinglePreviewService RequirePreview(INoteSinglePreviewService? preview)
        => preview ?? throw Failure(NoteWriteStatus.Unavailable, null, null);

    internal static string PreviewAnswer(NoteWritePreview result, string operation, Guid? id, string? conflictMessage = null, string? conflictHint = null)
    {
        if (result.Status is not (NoteWriteStatus.Created or NoteWriteStatus.AlreadyExists or NoteWriteStatus.Updated
            or NoteWriteStatus.Unchanged or NoteWriteStatus.Deleted or NoteWriteStatus.AlreadyDeleted))
            throw Failure(result.Status, conflictMessage, conflictHint);
        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean(DryRunArgument, true);
            writer.WriteBoolean("committed", false);
            writer.WriteString("operation", operation);
            writer.WriteString("status", result.Status.ToString());
            writer.WriteString(NoteIdArgument, id?.ToString("D"));
            writer.WriteBoolean("serverAssignedOnCommit", id is null);
            writer.WriteStartArray("changedFields");
            foreach (string field in result.ChangedFields) writer.WriteStringValue(field);
            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    public static ToolException NoteNotFound()
        => new(ToolErrorCodes.NoteNotFound, "No note has this id (a note in the trash is not read).", NoteIdArgument, "Call sa_search_notes for current ids.");

    /// <summary>Runs a read-only diagnostic notes query, mapping SQLite lock contention to SERVER_BUSY and other read failures to DATA_UNAVAILABLE.</summary>
    public static async Task<T> ReadDiagnosticAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (DataUnavailableException error) when (error.IsBusy)
        {
            throw Failure(NoteWriteStatus.Busy, null, null);
        }
        catch (DataUnavailableException error) when (error.IsSchemaUnsupported)
        {
            throw Failure(NoteWriteStatus.SchemaNotReady, null, null);
        }
        catch (DataUnavailableException)
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable, "The notes database cannot be read.", hint: "Retry in a moment.");
        }
    }

    internal static ToolException Failure(NoteWriteStatus status, string? conflictMessage, string? conflictHint) => status switch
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
        NoteWriteStatus.InvalidArgument => new ToolException(ToolErrorCodes.InvalidArgument, "The note request contains an invalid argument."),
        NoteWriteStatus.SchemaNotReady => new ToolException(ToolErrorCodes.DataUnavailable, "The notes database is not ready for writing.", null,
            "Start the current StockAnalyzer application once, then retry."),
        NoteWriteStatus.Busy => new ToolException(ToolErrorCodes.ServerBusy, "The notes database is in use by another writer.", null, "Retry in a moment."),
        NoteWriteStatus.Unavailable => new ToolException(ToolErrorCodes.DataUnavailable, "The notes database cannot be written."),
        _ => new ToolException(ToolErrorCodes.InternalError, ToolErrorCodes.UnexpectedErrorMessage),
    };

    /// <summary>Adds required <c>noteId</c> and <c>expectedRevision</c> fields for optimistic-concurrency note mutations.</summary>
    public static ToolSchema AddNoteRevisionIdentity(ToolSchema schema)
        => schema
            .String(NoteIdArgument, "Note UUID.", required: true)
            .String(ExpectedRevisionArgument, "Revision from sa_get_note or prior write.", required: true);

    /// <summary>Adds shared optional note metadata fields (<c>relatedTicker</c>, <c>catalystDate</c>, <c>chartAnchorDate</c>, <c>chartTimeFrame</c>).</summary>
    public static ToolSchema AddNoteMetadataFields(ToolSchema schema)
        => schema
            .String(RelatedTickerArgument, "Related ticker symbol.")
            .String(CatalystDateArgument, $"Event date ({ToolJson.DateFormat}).")
            .String(ChartAnchorDateArgument, $"Chart date ({ToolJson.DateFormat}).")
            .String(ChartTimeFrameArgument, "Chart time frame.", allowedValues: TimeFrameNames);
}

using System.Text.Json;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_update_note (offered with <c>--enable-notes-write</c>): changes the given fields of one note while its revision is the expected one.</summary>
internal sealed class UpdateNoteTool : INotesWriteTool
{
    private static readonly string[] ClearableFields =
    {
        NoteClearFields.RelatedTicker, NoteClearFields.CatalystDate, NoteClearFields.ChartAnchorDate, NoteClearFields.ChartTimeFrame,
    };

    private readonly INoteExternalWriteService _writer;
    private readonly SymbolResolver _symbols;
    private readonly ClientIdentity _identity;

    public UpdateNoteTool(INoteExternalWriteService writer, SymbolResolver symbols, ClientIdentity identity)
    {
        _writer = writer;
        _symbols = symbols;
        _identity = identity;
    }

    public string Name => "sa_update_note";

    public string Description =>
        "Updates one Ticker Note: omitted fields keep their value, clearFields empties fields. Needs expectedRevision from sa_get_note; " +
        "a note changed meanwhile is CONFLICT. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public bool IsDestructive => true;

    public string? TimeoutHint => "The change may or may not have been saved. Read the note with sa_get_note before retrying.";

    public string? ExampleArgumentsJson =>
        "{\"noteId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"expectedRevision\":\"2026-12-05T10:20:30.1234567+09:00\",\"body\":\"Revised view #earnings\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(NoteWriteToolSupport.NoteIdArgument, "Id of the note (UUID).", required: true)
        .String(NoteWriteToolSupport.ExpectedRevisionArgument, "The revision from sa_get_note or from the last write, unchanged.", required: true)
        .String(NoteWriteToolSupport.BodyArgument, "New note text. Keep every [[note-image:...]] token and add none.")
        .String(NoteWriteToolSupport.RelatedTickerArgument, "Related symbol of the ticker list.")
        .String(NoteWriteToolSupport.CatalystDateArgument, $"Expected event date ({ToolJson.DateFormat}).")
        .String(NoteWriteToolSupport.ChartAnchorDateArgument, $"Chart date the note is about ({ToolJson.DateFormat}).")
        .String(NoteWriteToolSupport.ChartTimeFrameArgument, "Chart time frame the note is about.", allowedValues: NoteWriteToolSupport.TimeFrameNames)
        .StringArray(NoteWriteToolSupport.ClearFieldsArgument, $"Fields to empty: {string.Join(", ", ClearableFields)}. A field cannot be set and emptied in one call.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        Guid noteId = NoteWriteToolSupport.RequiredNoteId(arguments);
        string revision = NoteWriteToolSupport.RequiredRevision(arguments);
        HashSet<string> clear = ReadClearFields(arguments);
        string? body = NoteWriteToolSupport.Body(arguments);
        DateTime? catalystDate = NoteWriteToolSupport.Date(arguments, NoteWriteToolSupport.CatalystDateArgument);
        DateTime? anchorDate = NoteWriteToolSupport.Date(arguments, NoteWriteToolSupport.ChartAnchorDateArgument);
        var timeFrame = NoteWriteToolSupport.ChartTimeFrame(arguments);
        string? ticker = await NoteWriteToolSupport.RelatedTickerAsync(arguments, _symbols, cancellationToken).ConfigureAwait(false);

        foreach (string field in clear)
        {
            if (ToolArgs.HasNonNullProperty(arguments, field, out _))
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{field}' is both set and listed in {NoteWriteToolSupport.ClearFieldsArgument}.", field);
            }
        }

        if (body is null && ticker is null && catalystDate is null && anchorDate is null && timeFrame is null && clear.Count == 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Nothing to change.", null,
                $"Give at least one field or {NoteWriteToolSupport.ClearFieldsArgument}.");
        }

        var request = new NoteUpdateRequest(noteId, revision, body, ticker, catalystDate, anchorDate, timeFrame, clear);
        return NoteWriteToolSupport.Answer(await _writer.UpdateAsync(request, _identity.Label, cancellationToken).ConfigureAwait(false));
    }

    private static HashSet<string> ReadClearFields(JsonElement arguments)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (string field in ToolArgs.StringArray(arguments, NoteWriteToolSupport.ClearFieldsArgument) ?? Array.Empty<string>())
        {
            if (!ClearableFields.Contains(field, StringComparer.Ordinal))
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{NoteWriteToolSupport.ClearFieldsArgument}' names a field that cannot be emptied.",
                    NoteWriteToolSupport.ClearFieldsArgument, $"Allowed values: {string.Join(", ", ClearableFields)}.");
            }

            fields.Add(field);
        }

        return fields;
    }
}

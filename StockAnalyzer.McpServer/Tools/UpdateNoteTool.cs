using System.Text.Json;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_update_note (offered with <c>--enable-notes-write</c>): changes the given fields of one note while its revision is the expected one.</summary>
internal sealed class UpdateNoteTool : INotesWriteTool
{
    private readonly INoteExternalWriteService _writer;
    private readonly INoteSinglePreviewService? _preview;
    private readonly SymbolResolver _symbols;
    private readonly ClientIdentity _identity;

    public UpdateNoteTool(INoteExternalWriteService writer, INoteSinglePreviewService? preview, SymbolResolver symbols, ClientIdentity identity)
    {
        _writer = writer;
        _preview = preview;
        _symbols = symbols;
        _identity = identity;
    }

    public string Name => "sa_update_note";

    public string Description =>
        "Updates one Ticker Note: omitted fields keep their value, clearFields empties fields. Needs expectedRevision from sa_get_note; a note changed meanwhile is CONFLICT. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public bool IsDestructive => true;

    public string? TimeoutHint => "The change may or may not have been saved. Read the note with sa_get_note before retrying.";

    public string? ExampleArgumentsJson =>
        "{\"noteId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"expectedRevision\":\"2026-12-05T10:20:30.1234567+09:00\",\"body\":\"Revised view #earnings\"}";

    public string InputSchemaJson => NoteWriteToolSupport.AddNoteMetadataFields(
        NoteWriteToolSupport.AddNoteRevisionIdentity(ToolSchema.Object())
            .String(NoteWriteToolSupport.BodyArgument, "New note text (preserve existing [[note-image:...]] tokens)."))
        .StringArray(NoteWriteToolSupport.ClearFieldsArgument, $"Fields to clear: {string.Join(", ", NoteWriteToolSupport.ClearableFields)} (exclusive with setting).")
        .Boolean(NoteWriteToolSupport.DryRunArgument, NoteWriteToolSupport.DryRunDescription)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        Guid noteId = NoteWriteToolSupport.RequiredNoteId(arguments);
        string revision = NoteWriteToolSupport.RequiredRevision(arguments);
        HashSet<string> clear = NoteWriteToolSupport.ReadClearFields(arguments);
        string? body = NoteWriteToolSupport.Body(arguments);
        DateTime? catalystDate = NoteWriteToolSupport.Date(arguments, NoteWriteToolSupport.CatalystDateArgument);
        DateTime? anchorDate = NoteWriteToolSupport.Date(arguments, NoteWriteToolSupport.ChartAnchorDateArgument);
        var timeFrame = NoteWriteToolSupport.ChartTimeFrame(arguments);
        string? ticker = await NoteWriteToolSupport.RelatedTickerAsync(arguments, _symbols, cancellationToken).ConfigureAwait(false);

        NoteWriteToolSupport.ValidateNoClearFieldConflicts(arguments, clear);

        if (body is null && ticker is null && catalystDate is null && anchorDate is null && timeFrame is null && clear.Count == 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Nothing to change.", null,
                $"Give at least one field or {NoteWriteToolSupport.ClearFieldsArgument}.");
        }

        var request = new NoteUpdateRequest(noteId, revision, body, ticker, catalystDate, anchorDate, timeFrame, clear);
        if (ToolArgs.Boolean(arguments, NoteWriteToolSupport.DryRunArgument) ?? false)
        {
            var preview = await NoteWriteToolSupport.RequirePreview(_preview).PreviewUpdateAsync(request, cancellationToken).ConfigureAwait(false);
            return NoteWriteToolSupport.PreviewAnswer(preview, "update", noteId);
        }

        return NoteWriteToolSupport.Answer(await _writer.UpdateAsync(request, _identity.Label, cancellationToken).ConfigureAwait(false));
    }
}

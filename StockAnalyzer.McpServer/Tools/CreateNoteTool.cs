using System.Text.Json;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_create_note (offered with <c>--enable-notes-write</c>): adds one note. With the caller's own noteId a repeated call adds nothing.</summary>
internal sealed class CreateNoteTool : INotesWriteTool
{
    // "Read the note and retry" would loop here: a deleted note is not readable, and its id must not be used again.
    private const string UsedIdMessage = "This noteId has already been used.";
    private const string UsedIdHint =
        "It cannot be reused: another note has it, or its note was moved to the trash or deleted for good. Do not retry with this id, " +
        "and do not bring back a deleted note under a new one. Use a new UUID only for a new note. sa_get_note answers only for a note that is not deleted.";

    private readonly INoteExternalWriteService _writer;
    private readonly SymbolResolver _symbols;
    private readonly ClientIdentity _identity;

    public CreateNoteTool(INoteExternalWriteService writer, SymbolResolver symbols, ClientIdentity identity)
    {
        _writer = writer;
        _symbols = symbols;
        _identity = identity;
    }

    public string Name => "sa_create_note";

    public string Description =>
        "Creates one Ticker Note. Hashtags and links come from the text (#tag). Pass your own noteId so a retry cannot create a duplicate. " +
        "Writes notes.db only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public string? TimeoutHint =>
        "The note may or may not have been saved. Repeating the call with the same noteId is safe; without a noteId, check with sa_search_notes first.";

    public string? ExampleArgumentsJson =>
        "{\"noteId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"body\":\"Earnings preview #earnings\",\"relatedTicker\":\"7203-T\",\"catalystDate\":\"2026-12-18\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(NoteWriteToolSupport.BodyArgument, "Note text, stored as given. #tag words become its hashtags.", required: true)
        .String(NoteWriteToolSupport.NoteIdArgument, "Id for the new note (UUID). Recommended: repeating the same call then answers alreadyExists.")
        .String(NoteWriteToolSupport.RelatedTickerArgument, "Related symbol of the ticker list.")
        .String(NoteWriteToolSupport.CatalystDateArgument, $"Expected event date ({ToolJson.DateFormat}).")
        .String(NoteWriteToolSupport.ChartAnchorDateArgument, $"Chart date the note is about ({ToolJson.DateFormat}).")
        .String(NoteWriteToolSupport.ChartTimeFrameArgument, "Chart time frame the note is about.", allowedValues: NoteWriteToolSupport.TimeFrameNames)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        Guid? noteId = NoteWriteToolSupport.OptionalNoteId(arguments);
        string body = NoteWriteToolSupport.Body(arguments)!;
        if (NoteImageTokenExtractor.Tokenize(body).Any(token => token.AttachmentId.HasValue))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "A new note cannot contain an image token.", NoteWriteToolSupport.BodyArgument,
                "Remove every [[note-image:...]] token; images are attached in the application.");
        }

        DateTime? catalystDate = NoteWriteToolSupport.Date(arguments, NoteWriteToolSupport.CatalystDateArgument);
        DateTime? anchorDate = NoteWriteToolSupport.Date(arguments, NoteWriteToolSupport.ChartAnchorDateArgument);
        var timeFrame = NoteWriteToolSupport.ChartTimeFrame(arguments);
        string? ticker = await NoteWriteToolSupport.RelatedTickerAsync(arguments, _symbols, cancellationToken).ConfigureAwait(false);

        var request = new NoteCreateRequest(noteId, body, ticker, catalystDate, anchorDate, timeFrame);
        var result = await _writer.CreateAsync(request, _identity.Label, cancellationToken).ConfigureAwait(false);
        return NoteWriteToolSupport.Answer(result, UsedIdMessage, UsedIdHint);
    }
}

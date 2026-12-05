using System.Text.Json;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_delete_note (offered with <c>--enable-notes-write</c>): moves one note to the trash; nothing is removed for good.</summary>
internal sealed class DeleteNoteTool : INotesWriteTool
{
    private readonly INoteExternalWriteService _writer;
    private readonly ClientIdentity _identity;

    public DeleteNoteTool(INoteExternalWriteService writer, ClientIdentity identity)
    {
        _writer = writer;
        _identity = identity;
    }

    public string Name => "sa_delete_note";

    public string Description =>
        "Moves one Ticker Note to the trash (the user can restore it; replies stay). Needs expectedRevision from sa_get_note. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public bool IsDestructive => true;

    public string? TimeoutHint =>
        "The note may or may not have been moved to the trash. Repeating the same call is safe; sa_get_note answers NOTE_NOT_FOUND when it was.";

    public string? ExampleArgumentsJson =>
        "{\"noteId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"expectedRevision\":\"2026-12-05T10:20:30.1234567+09:00\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(NoteWriteToolSupport.NoteIdArgument, "Id of the note (UUID).", required: true)
        .String(NoteWriteToolSupport.ExpectedRevisionArgument, "The revision from sa_get_note or from the last write, unchanged.", required: true)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        Guid noteId = NoteWriteToolSupport.RequiredNoteId(arguments);
        string revision = NoteWriteToolSupport.RequiredRevision(arguments);
        return NoteWriteToolSupport.Answer(await _writer.SoftDeleteAsync(noteId, revision, _identity.Label, cancellationToken).ConfigureAwait(false));
    }
}

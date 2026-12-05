using System.Text.Json;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_get_note (offered with <c>--enable-notes-write</c>): one note with the revision an update or a delete must name. A note in the trash is not read.</summary>
internal sealed class GetNoteTool : INotesWriteTool
{
    private readonly IReadOnlyNoteSource _source;
    private readonly INoteExternalWriteService _writer;

    public GetNoteTool(IReadOnlyNoteSource source, INoteExternalWriteService writer)
    {
        _source = source;
        _writer = writer;
    }

    public string Name => "sa_get_note";

    public string Description =>
        "Returns one Ticker Note by id with the revision that sa_update_note and sa_delete_note require, and whether MCP created it. " +
        "A note in the trash is not returned. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? ExampleArgumentsJson => "{\"noteId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(NoteWriteToolSupport.NoteIdArgument, "Id of the note (UUID), for example from sa_search_notes.", required: true)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        Guid id = NoteWriteToolSupport.RequiredNoteId(arguments);
        IReadOnlyDictionary<Guid, Note> found = await NoteToolSupport.ReadAsync(() => _source.GetByIdsAsync(new[] { id }, cancellationToken)).ConfigureAwait(false);
        if (!found.TryGetValue(id, out Note? note) || note.IsDeleted)
        {
            throw NoteWriteToolSupport.NoteNotFound();
        }

        bool createdByMcp = await NoteToolSupport.ReadAsync(() => _writer.IsExternallyCreatedAsync(id, cancellationToken)).ConfigureAwait(false);
        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("revision", NoteRevision.Of(note));
            writer.WriteBoolean("createdByMcp", createdByMcp);
            writer.WritePropertyName("note");
            NoteToolSupport.WriteNote(writer, note);
            writer.WriteEndObject();
        });
    }
}

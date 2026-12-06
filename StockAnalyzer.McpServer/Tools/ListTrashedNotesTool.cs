using System.Text.Json;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_list_trashed_notes (offered with <c>--enable-notes-write</c>): read-only paged metadata reader for trashed notes (never returns note bodies).</summary>
internal sealed class ListTrashedNotesTool : INotesWriteTool
{
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";
    private const string TickerArgument = "ticker";

    private readonly INoteTrashSource _source;
    private readonly McpLimits _limits;

    public ListTrashedNotesTool(INoteTrashSource source, McpLimits limits)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
    }

    public string Name => "sa_list_trashed_notes";

    public string Description =>
        "Lists metadata (no body) of Ticker Notes in the trash ordered newest first. Read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? ExampleArgumentsJson => "{\"offset\":0,\"limit\":50}";

    public string InputSchemaJson => ToolSchema.Object()
        .Integer(OffsetArgument, "Matches to skip. Default 0.", defaultValue: 0, minimum: 0)
        .Integer(LimitArgument, $"Most rows returned. Default and maximum {_limits.MaxReturnedNotes}.", defaultValue: _limits.MaxReturnedNotes, minimum: 1, maximum: _limits.MaxReturnedNotes)
        .String(TickerArgument, "Only trashed notes whose related ticker matches this symbol.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        int offset = ToolArgs.NonNegativeWithin(arguments, OffsetArgument, 0, int.MaxValue);
        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, _limits.MaxReturnedNotes, _limits.MaxReturnedNotes);
        string? ticker = ToolArgs.String(arguments, TickerArgument) is { } tickerText
            ? SymbolResolver.Canonical(tickerText, TickerArgument, allowSynthetic: false)
            : null;

        NoteTrashPage page = await NoteWriteToolSupport
            .ReadDiagnosticAsync(() => _source.ListTrashedAsync(offset, limit, ticker, cancellationToken))
            .ConfigureAwait(false);

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("totalMatched", page.TotalMatched);
            writer.WriteNumber("returnedCount", page.Notes.Count);
            if (offset > 0)
            {
                writer.WriteNumber(OffsetArgument, offset);
            }

            writer.WriteNumber(LimitArgument, limit);
            writer.WriteBoolean("hasMore", page.HasMore);
            writer.WriteStartArray("trashedNotes");
            foreach (TrashedNoteRecord row in page.Notes)
            {
                writer.WriteStartObject();
                writer.WriteString("noteId", row.NoteId.ToString());
                if (row.RelatedTicker is { } relatedTicker)
                {
                    writer.WriteString("relatedTicker", relatedTicker);
                }

                writer.WriteString("createdAt", ToolJson.FormatDateTime(row.CreatedAt));
                writer.WriteString("updatedAt", ToolJson.FormatDateTime(row.UpdatedAt));
                if (row.CatalystDate is { } catalystDate)
                {
                    writer.WriteString("catalystDate", ToolJson.FormatDate(catalystDate));
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }
}

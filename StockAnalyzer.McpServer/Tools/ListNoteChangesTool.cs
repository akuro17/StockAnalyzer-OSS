using System.Text.Json;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_list_note_changes (offered with <c>--enable-notes-write</c>): read-only forward reader over the <c>NoteExternalChanges</c> journal.</summary>
internal sealed class ListNoteChangesTool : INotesWriteTool
{
    private const string AfterSeqArgument = "afterSeq";
    private const string LimitArgument = "limit";
    private const string OnlyPendingArgument = "onlyPending";
    private const string TickerArgument = "ticker";

    private readonly INoteJournalSource _source;
    private readonly McpLimits _limits;

    public ListNoteChangesTool(INoteJournalSource source, McpLimits limits)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
    }

    public string Name => "sa_list_note_changes";

    public string Description =>
        "Lists external Ticker Note journal metadata after afterSeq in Seq order without note bodies or snapshots. Read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? ExampleArgumentsJson => "{\"afterSeq\":0,\"limit\":50}";

    public string InputSchemaJson => ToolSchema.Object()
        .Integer(AfterSeqArgument, "Only rows with Seq strictly greater than this cursor. Default 0.", defaultValue: 0, minimum: 0)
        .Integer(LimitArgument, $"Most rows returned. Default and maximum {_limits.MaxReturnedNotes}.", defaultValue: _limits.MaxReturnedNotes, minimum: 1, maximum: _limits.MaxReturnedNotes)
        .Boolean(OnlyPendingArgument, "true returns only rows not yet applied by the application (IsApplied = 0). Default false.")
        .String(TickerArgument, "Only rows whose TickerBefore or TickerAfter matches this symbol.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        long afterSeq = ToolArgs.NonNegativeLong(arguments, AfterSeqArgument, 0);
        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, _limits.MaxReturnedNotes, _limits.MaxReturnedNotes);
        bool onlyPending = ToolArgs.Boolean(arguments, OnlyPendingArgument) ?? false;
        string? ticker = ToolArgs.String(arguments, TickerArgument) is { } tickerText
            ? SymbolResolver.Canonical(tickerText, TickerArgument, allowSynthetic: false)
            : null;

        NoteJournalPage page = await NoteWriteToolSupport
            .ReadDiagnosticAsync(() => _source.ListChangesAsync(afterSeq, limit, onlyPending, ticker, cancellationToken))
            .ConfigureAwait(false);

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber(AfterSeqArgument, afterSeq);
            writer.WriteNumber("latestSeq", page.LatestSeq);
            writer.WriteNumber("returnedCount", page.Changes.Count);
            writer.WriteBoolean("hasMore", page.HasMore);
            writer.WriteStartArray("changes");
            foreach (NoteExternalChangeRecord row in page.Changes)
            {
                writer.WriteStartObject();
                writer.WriteNumber("seq", row.Seq);
                writer.WriteString("noteId", row.NoteId.ToString());
                writer.WriteString("operation", row.Operation);
                if (row.ClientName is { } clientName)
                {
                    writer.WriteString("clientName", clientName);
                }

                writer.WriteString("changedAt", ToolJson.FormatDateTime(row.ChangedAt));
                if (row.TickerBefore is { } tickerBefore)
                {
                    writer.WriteString("tickerBefore", tickerBefore);
                }

                if (row.TickerAfter is { } tickerAfter)
                {
                    writer.WriteString("tickerAfter", tickerAfter);
                }

                writer.WriteBoolean("isApplied", row.IsApplied);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }
}

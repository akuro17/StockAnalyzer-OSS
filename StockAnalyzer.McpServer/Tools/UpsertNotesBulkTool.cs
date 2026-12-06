using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

internal sealed class UpsertNotesBulkTool : INotesWriteTool
{
    private const string ItemsArgument = "items";
    private const string ModeArgument = "mode";
    private const string DryRunArgument = "dryRun";
    private const string AllowOverwriteArgument = "allowOverwriteWithoutRevision";

    private static readonly string[] Modes = { NoteBulkWire.ModeAtomic, NoteBulkWire.ModeBestEffort };

    private static readonly ToolSchema ItemSchema = ToolSchema.Object()
        .String(NoteWriteToolSupport.NoteIdArgument, "Caller-supplied note UUID (non-empty). Required for idempotency.", required: true)
        .String(NoteWriteToolSupport.BodyArgument, "Full note text (whitespace-only disallowed). Add no new [[note-image:...]] tokens.", required: true)
        .String(NoteWriteToolSupport.RelatedTickerArgument, "Related symbol of the ticker list.")
        .String(NoteWriteToolSupport.CatalystDateArgument, $"Expected event date ({ToolJson.DateFormat}).")
        .String(NoteWriteToolSupport.ChartAnchorDateArgument, $"Chart date the note is about ({ToolJson.DateFormat}).")
        .String(NoteWriteToolSupport.ChartTimeFrameArgument, "Chart time frame the note is about.", allowedValues: NoteWriteToolSupport.TimeFrameNames)
        .StringArray(NoteWriteToolSupport.ClearFieldsArgument, $"Fields to empty: {string.Join(", ", NoteWriteToolSupport.ClearableFields)}. A field cannot be set and emptied in one call.")
        .String(NoteWriteToolSupport.ExpectedRevisionArgument, "Revision from sa_get_note or prior write; required for updates unless allowOverwriteWithoutRevision is true.");

    private readonly INoteBulkWriteService _bulkWriter;
    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly McpLimits _limits;
    private readonly ClientIdentity _identity;

    public UpsertNotesBulkTool(
        INoteBulkWriteService bulkWriter,
        IReadOnlyStockAnalyzerGateway gateway,
        McpLimits limits,
        ClientIdentity identity)
    {
        _bulkWriter = bulkWriter;
        _gateway = gateway;
        _limits = limits;
        _identity = identity;
    }

    public string Name => "sa_upsert_notes_bulk";

    public string Description =>
        "Creates or updates multiple Ticker Notes in one call (atomic by default, with bestEffort and dryRun options). " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public bool IsDestructive => true;

    public string? TimeoutHint =>
        "Writes may or may not have committed; check with sa_list_note_changes or retry with the same noteId values (already-written items return unchanged).";

    public string? ExampleArgumentsJson =>
        "{\"items\":[{\"noteId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"body\":\"Earnings note #earnings\",\"relatedTicker\":\"7203-T\"}],\"mode\":\"atomic\",\"dryRun\":true}";

    public string InputSchemaJson => ToolSchema.Object()
        .ObjectArray(ItemsArgument, $"Notes to create or update (1 to {_limits.MaxBulkNoteItems} items).", ItemSchema, required: true, minItems: 1)
        .String(ModeArgument, "Transaction mode: atomic (default, rolls back all writes on any rejected item) or bestEffort (commits valid items).", allowedValues: Modes)
        .Boolean(DryRunArgument, "True to evaluate decisions without modifying notes.db or taking the write lock (default false).")
        .Boolean(AllowOverwriteArgument, "True to allow updating notes without expectedRevision (default false).")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        ToolArgs.HasNonNullProperty(arguments, ItemsArgument, out JsonElement itemsElement);
        int itemCount = itemsElement.GetArrayLength();
        if (itemCount > _limits.MaxBulkNoteItems)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"Argument '{ItemsArgument}' contains {itemCount} items, exceeding limit {_limits.MaxBulkNoteItems}.",
                ItemsArgument,
                $"Split into batches of at most {_limits.MaxBulkNoteItems} items.");
        }

        NoteBulkMode mode = ToolArgs.String(arguments, ModeArgument) switch
        {
            null or NoteBulkWire.ModeAtomic => NoteBulkMode.Atomic,
            NoteBulkWire.ModeBestEffort => NoteBulkMode.BestEffort,
            string other => throw new ToolException(ToolErrorCodes.InvalidArgument, $"Unsupported mode '{other}'.", ModeArgument),
        };
        bool dryRun = ToolArgs.Boolean(arguments, DryRunArgument) ?? false;
        bool allowOverwriteWithoutRevision = ToolArgs.Boolean(arguments, AllowOverwriteArgument) ?? false;

        var parsed = new List<NoteBulkItem>(itemCount);
        var seenNoteIds = new HashSet<Guid>();
        bool needsTickerLookup = false;

        int index = 0;
        foreach (JsonElement itemElement in itemsElement.EnumerateArray())
        {
            string prefix = $"{ItemsArgument}[{index}].";
            Guid noteId = NoteWriteToolSupport.RequiredNoteId(itemElement, prefix + NoteWriteToolSupport.NoteIdArgument);
            if (!seenNoteIds.Add(noteId))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Duplicate {NoteWriteToolSupport.NoteIdArgument} '{noteId}' in batch.",
                    prefix + NoteWriteToolSupport.NoteIdArgument);
            }

            string body = NoteWriteToolSupport.Body(itemElement, prefix + NoteWriteToolSupport.BodyArgument)!;
            HashSet<string> clearFields = NoteWriteToolSupport.ReadClearFields(itemElement, prefix + NoteWriteToolSupport.ClearFieldsArgument);
            DateTime? catalystDate = NoteWriteToolSupport.Date(itemElement, NoteWriteToolSupport.CatalystDateArgument, prefix + NoteWriteToolSupport.CatalystDateArgument);
            DateTime? anchorDate = NoteWriteToolSupport.Date(itemElement, NoteWriteToolSupport.ChartAnchorDateArgument, prefix + NoteWriteToolSupport.ChartAnchorDateArgument);
            TimeFrame? timeFrame = NoteWriteToolSupport.ChartTimeFrame(itemElement, prefix + NoteWriteToolSupport.ChartTimeFrameArgument);
            string? expectedRevision = NoteWriteToolSupport.OptionalNonEmpty(itemElement, NoteWriteToolSupport.ExpectedRevisionArgument, prefix + NoteWriteToolSupport.ExpectedRevisionArgument);
            string? rawTicker = NoteWriteToolSupport.OptionalNonEmpty(itemElement, NoteWriteToolSupport.RelatedTickerArgument, prefix + NoteWriteToolSupport.RelatedTickerArgument);
            string? canonicalTicker = rawTicker is not null
                ? SymbolResolver.Canonical(rawTicker, prefix + NoteWriteToolSupport.RelatedTickerArgument, allowSynthetic: false)
                : null;

            NoteWriteToolSupport.ValidateNoClearFieldConflicts(itemElement, clearFields, prefix);

            if (canonicalTicker is not null)
            {
                needsTickerLookup = true;
            }

            parsed.Add(new NoteBulkItem(
                noteId,
                body,
                canonicalTicker,
                catalystDate,
                anchorDate,
                timeFrame,
                clearFields,
                expectedRevision));
            index++;
        }

        if (needsTickerLookup)
        {
            IReadOnlyList<string> available = await _gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);
            var availableSet = new HashSet<string>(available, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < parsed.Count; i++)
            {
                if (parsed[i].RelatedTicker is { } ticker && !availableSet.Contains(ticker))
                {
                    parsed[i] = parsed[i] with { PreValidationErrorCode = ToolErrorCodes.SymbolNotFound };
                }
            }
        }

        var result = await _bulkWriter.UpsertAsync(
            new NoteBulkRequest(parsed, mode, dryRun, allowOverwriteWithoutRevision),
            _identity.Label,
            cancellationToken).ConfigureAwait(false);

        if (result.ServiceStatus is NoteWriteStatus.SchemaNotReady or NoteWriteStatus.Busy or NoteWriteStatus.Unavailable or NoteWriteStatus.Conflict)
        {
            throw NoteWriteToolSupport.Failure(result.ServiceStatus, null, null);
        }

        return SerializeResult(result);
    }

    private static string SerializeResult(NoteBulkResult result) => ToolJson.Build(writer =>
    {
        writer.WriteStartObject();
        writer.WriteBoolean("dryRun", result.DryRun);
        writer.WriteString("mode", NoteBulkWire.ToWireMode(result.Mode));
        writer.WriteBoolean("committed", result.Committed);

        writer.WriteStartObject("summary");
        writer.WriteNumber("total", result.Summary.Total);
        writer.WriteNumber("created", result.Summary.Created);
        writer.WriteNumber("updated", result.Summary.Updated);
        writer.WriteNumber("unchanged", result.Summary.Unchanged);
        writer.WriteNumber("rolledBack", result.Summary.RolledBack);
        writer.WriteNumber("conflict", result.Summary.Conflict);
        writer.WriteNumber("forbidden", result.Summary.Forbidden);
        writer.WriteNumber("failed", result.Summary.Failed);
        writer.WriteEndObject();

        writer.WriteStartArray("results");
        foreach (var item in result.Results)
        {
            writer.WriteStartObject();
            writer.WriteNumber("index", item.Index);
            writer.WriteString(NoteWriteToolSupport.NoteIdArgument, item.NoteId.ToString());
            writer.WriteString("status", NoteBulkWire.ToWireStatus(item.Status));
            if (item.Reason is not null)
            {
                writer.WriteString("reason", item.Reason);
            }

            if (item.ErrorCode is not null)
            {
                writer.WriteString("errorCode", item.ErrorCode);
            }

            if (item.Revision is not null)
            {
                writer.WriteString("revision", item.Revision);
            }

            if (item.UpdatedAt is not null)
            {
                writer.WriteString("updatedAt", ToolJson.FormatDateTime(item.UpdatedAt.Value));
            }

            if (item.ContentSha256 is not null)
            {
                writer.WriteString("contentSha256", item.ContentSha256);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    });
}

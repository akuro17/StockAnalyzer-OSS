using System.Text.Json;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>Single source of truth for remediation guidance returned by <c>sa_get_notes_status</c>.</summary>
internal static class NotesStatusRemediation
{
    public const string MissingDatabase = "Start the current StockAnalyzer application once to create notes.db.";
    public const string OlderSchema = "Start the current StockAnalyzer application once to migrate notes.db.";
    public const string NewerSchema = "Update StockAnalyzer.McpServer to match the newer notes.db.";
}

/// <summary>sa_get_notes_status (offered with <c>--enable-notes-write</c>): read-only health, schema version, and permission summary for notes.db.</summary>
internal sealed class GetNotesStatusTool : INotesWriteTool
{
    private const string IndexDiagnosticsArgument = "includeIndexDiagnostics";
    private readonly INoteStatusSource _source;
    private readonly NoteWriteSettings _settings;

    public GetNotesStatusTool(INoteStatusSource source, NoteWriteSettings settings)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public string Name => "sa_get_notes_status";

    public string Description =>
        "Returns read-only notes.db health, schema readiness, counts, pending journal changes, and AllowModifyAppNotes. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? ExampleArgumentsJson => "{}";

    public string InputSchemaJson => ToolSchema.Object()
        .Boolean(IndexDiagnosticsArgument, "Add chronological index reasons; default false.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        NoteDatabaseStatus status = await NoteWriteToolSupport
            .ReadDiagnosticAsync(() => _source.GetStatusAsync(cancellationToken))
            .ConfigureAwait(false);

        string? remediation = ResolveRemediation(status);
        NoteChronologicalIndexDiagnostics? indexes = ToolArgs.Boolean(arguments, IndexDiagnosticsArgument) == true
            ? status.IndexDiagnostics ?? throw new ToolException(ToolErrorCodes.DataUnavailable, "Chronological index diagnostics are unavailable.")
            : null;

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("databaseExists", status.DatabaseExists);
            writer.WriteNumber("schemaVersion", status.SchemaVersion);
            writer.WriteNumber("requiredSchemaVersion", status.RequiredSchemaVersion);
            writer.WriteBoolean("schemaReady", status.SchemaReady);
            writer.WriteBoolean("writeFlagEnabled", true);
            writer.WriteBoolean("allowModifyAppNotes", _settings.AllowModifyAppNotes);
            writer.WriteNumber("activeNoteCount", status.ActiveNoteCount);
            writer.WriteNumber("trashedNoteCount", status.TrashedNoteCount);
            writer.WriteNumber("pendingExternalChangeCount", status.PendingExternalChangeCount);
            writer.WriteNumber("latestJournalSeq", status.LatestJournalSeq);
            if (remediation is null)
            {
                writer.WriteNull("remediation");
            }
            else
            {
                writer.WriteString("remediation", remediation);
            }
            writer.WriteBoolean("chronologicalIndexesReady", status.ChronologicalIndexesReady);
            if (indexes is not null)
            {
                writer.WriteStartArray("indexDiagnostics");
                WriteIndexDiagnostic(writer, indexes.ActiveNewest);
                WriteIndexDiagnostic(writer, indexes.CanonicalTickerNewest);
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    private static void WriteIndexDiagnostic(Utf8JsonWriter writer, NoteChronologicalIndexDiagnostic index)
    {
        writer.WriteStartObject();
        writer.WriteString("name", index.Name);
        writer.WriteString("reason", index.Reason switch
        {
            NoteChronologicalIndexReason.Ready => "ready",
            NoteChronologicalIndexReason.Missing => "missing",
            NoteChronologicalIndexReason.Incompatible => "incompatible",
            NoteChronologicalIndexReason.DatabaseMissing => "databaseMissing",
            NoteChronologicalIndexReason.UnsupportedSchema => "unsupportedSchema",
            _ => throw new ArgumentOutOfRangeException(nameof(index)),
        });
        writer.WriteEndObject();
    }

    private static string? ResolveRemediation(NoteDatabaseStatus status)
    {
        if (!status.DatabaseExists)
        {
            return NotesStatusRemediation.MissingDatabase;
        }

        if (status.SchemaVersion < status.RequiredSchemaVersion)
        {
            return NotesStatusRemediation.OlderSchema;
        }

        if (status.SchemaVersion > status.RequiredSchemaVersion)
        {
            return NotesStatusRemediation.NewerSchema;
        }

        return null;
    }
}

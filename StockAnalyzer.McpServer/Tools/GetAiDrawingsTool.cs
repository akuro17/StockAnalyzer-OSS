using System.Text.Json;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_get_ai_drawings: reads isolated AI-owned drawings, adoption state, and optional audit log entries.
/// Offered only with <c>--enable-drawings-write</c>.
/// </summary>
internal sealed class GetAiDrawingsTool : IDrawingsWriteTool
{
    public const string ToolName = "sa_get_ai_drawings";

    private const string SymbolArgument = "symbol";
    private const string TimeFrameArgument = "timeFrame";
    private const string ContextArgument = "context";
    private const string IncludeAuditArgument = "includeAudit";
    private const string AuditLimitArgument = "auditLimit";
    private static readonly TimeFrame[] StoredTimeFrames = { TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1 };

    private readonly IAiDrawingWriteService _writeService;
    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly SymbolResolver _symbols;

    public GetAiDrawingsTool(
        IAiDrawingWriteService writeService,
        IReadOnlyStockAnalyzerGateway gateway,
        SymbolResolver symbols)
    {
        _writeService = writeService ?? throw new ArgumentNullException(nameof(writeService));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _symbols = symbols ?? throw new ArgumentNullException(nameof(symbols));
    }

    public string Name => ToolName;

    public string Description =>
        "Read isolated AI-owned chart drawings, adoption statuses, and optional audit events. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? ExampleArgumentsJson => "{\"symbol\":\"7203-T\",\"timeFrame\":\"D1\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(SymbolArgument, SymbolResolver.TickerDescription, required: true)
        .String(TimeFrameArgument, "Chart time frame (D1, W1, MN1).", required: true, allowedValues: StoredTimeFrames.Select(f => f.ToString()))
        .String(ContextArgument, $"Drawing context (default {DrawingContextNames.Standard}).")
        .Boolean(SymbolResolver.AllowUnregisteredArgument, SymbolResolver.AllowUnregisteredStoredBarsDescription)
        .Boolean(IncludeAuditArgument, "Include recent audit events. Default false.")
        .Boolean("includeDeclarations", "Return original typed controls.")
        .Integer(AuditLimitArgument, "Maximum audit entries returned (1..500).", defaultValue: 50, minimum: 1, maximum: AiDrawingLimits.DefaultMaxAuditEntriesPerDocument)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        TimeFrame timeFrame = ToolArgs.SupportedTimeFrame(arguments, TimeFrameArgument);
        if (Array.IndexOf(StoredTimeFrames, timeFrame) < 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{TimeFrameArgument} must be one of: D1, W1, MN1.", TimeFrameArgument);
        }

        string context = ToolArgs.String(arguments, ContextArgument) ?? DrawingContextNames.Standard;
        bool allowUnregistered = ToolArgs.Boolean(arguments, SymbolResolver.AllowUnregisteredArgument) ?? false;
        bool includeDeclarations = ToolArgs.Boolean(arguments,"includeDeclarations") ?? false;
        bool includeAudit = ToolArgs.Boolean(arguments, IncludeAuditArgument) ?? false;
        int auditLimit = ToolArgs.PositiveWithin(arguments, AuditLimitArgument, 50, AiDrawingLimits.DefaultMaxAuditEntriesPerDocument);

        ResolvedSymbol resolved = await _symbols.ResolveAsync(ToolArgs.String(arguments, SymbolArgument)!, SymbolArgument, allowUnregistered, cancellationToken).ConfigureAwait(false);
        SymbolLookupSnapshot snapshot = await _symbols.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot.Classify(resolved.Symbol).IsSynthetic)
        {
            throw new ToolException(ToolErrorCodes.ForbiddenOperation, "Synthetic symbol expressions have no AI drawing document.", SymbolArgument);
        }

        AiDrawingDocumentState? doc;
        IReadOnlyList<AiDrawingAuditEntry> audit;
        try
        {
            (doc, audit) = await _writeService.ReadSnapshotAsync(resolved.Symbol, timeFrame, includeAudit ? auditLimit : 0, snapshot, cancellationToken).ConfigureAwait(false);
        }
        catch (DataUnavailableException ex)
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable, ex.Message);
        }

        AiDrawingContextState? ctx = doc?.Contexts.FirstOrDefault(c => string.Equals(c.ContextName, context, StringComparison.Ordinal));
        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("symbol", resolved.Symbol);
            writer.WriteString("timeFrame", timeFrame.ToString());
            writer.WriteString("context", context);
            writer.WriteBoolean("documentFound", doc is not null);
            writer.WriteNumber("revision", doc?.Revision ?? 0);

            writer.WriteStartArray("objects");
            if (ctx is not null)
            {
                foreach (AiDrawingRecord obj in ctx.Objects)
                {
                    if(obj.Declaration?.Key=="group") continue;
                    WriteRecord(obj);
                }
            }
            writer.WriteEndArray();

            if(includeDeclarations && ctx is not null && ctx.Objects.Any(o=>o.Declaration?.Key=="group"))
            {
                writer.WriteStartArray("groups");
                foreach(var group in ctx.Objects)
                    if(group.Declaration?.Key=="group") WriteRecord(group);
                writer.WriteEndArray();
            }

            void WriteRecord(AiDrawingRecord obj)
            {
                    writer.WriteStartObject();
                    writer.WriteString("objectId", obj.ObjectId);
                    writer.WriteString("owner", obj.Owner.ToString());
                    writer.WriteString("typeName", obj.TypeName);
                    writer.WriteString("adoptionStatus", obj.AdoptionStatus.ToString());
                    if (obj.AdoptedUserObjectId is { } userCopyId)
                    {
                        writer.WriteString("adoptedUserObjectId", userCopyId);
                    }

                    if (includeDeclarations && obj.Declaration is { } typed)
                    {
                        writer.WritePropertyName(typed.Key);
                        typed.Source.WriteTo(writer);
                    }
                    writer.WriteString("coordinateKind", obj.CoordinateKind.ToString());
                    writer.WriteStartObject("evidence");
                    writer.WriteString("createdBy", obj.Evidence.CreatedBy);
                    writer.WriteString("reason", obj.Evidence.Reason);
                    writer.WriteBoolean("isRetrospective", obj.Evidence.IsRetrospective);
                    if (obj.Evidence.AsOfDate is { } asOf)
                    {
                        writer.WriteString("asOfDate", ToolJson.FormatDate(asOf.ToDateTime(TimeOnly.MinValue)));
                    }

                    writer.WriteEndObject();
                    writer.WriteEndObject();
            }

            if (includeAudit)
            {
                writer.WriteStartArray("audit");
                foreach (AiDrawingAuditEntry entry in audit)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("sequence", entry.Sequence);
                    writer.WriteString("timestampUtc", ToolJson.FormatDateTime(entry.TimestampUtc));
                    writer.WriteString("operation", entry.Operation);
                    writer.WriteString("actorChannel", entry.ActorChannel);
                    writer.WriteString("createdBy", entry.CreatedBy);
                    if (entry.ObjectId is { } objId)
                    {
                        writer.WriteString("objectId", objId);
                    }

                    writer.WriteNumber("beforeRevision", entry.BeforeRevision);
                    writer.WriteNumber("afterRevision", entry.AfterRevision);
                    writer.WriteBoolean("isRetrospective", entry.IsRetrospective);
                    writer.WriteString("reason", entry.Reason);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }
}

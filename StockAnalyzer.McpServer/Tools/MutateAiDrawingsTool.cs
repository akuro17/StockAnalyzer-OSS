using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_mutate_ai_drawings: creates, updates, or deletes isolated AI-owned drawings under Data/Drawings/AI.
/// Offered only with <c>--enable-drawings-write</c>; user drawings under Data/Drawings are never mutated.
/// </summary>
internal sealed class MutateAiDrawingsTool : IDrawingsWriteTool
{
    public const string ToolName = "sa_mutate_ai_drawings";

    private const string SymbolArgument = "symbol";
    private const string TimeFrameArgument = "timeFrame";
    private const string ContextArgument = "context";
    private const string ExpectedRevisionArgument = "expectedRevision";
    private const string OperationsArgument = "operations";
    private const string AllowUnregisteredArgument = SymbolResolver.AllowUnregisteredArgument;
    private const string IncludeCalculatedValuesArgument = "includeCalculatedValues";
    private static readonly TimeFrame[] StoredTimeFrames = { TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1 };

    private readonly IAiDrawingWriteService _writeService;
    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly SymbolResolver _symbols;
    private readonly CandleWindowLoader _loader;
    private readonly ClientIdentity _identity;
    private readonly McpLimits _limits;

    public MutateAiDrawingsTool(
        IAiDrawingWriteService writeService,
        IReadOnlyStockAnalyzerGateway gateway,
        SymbolResolver symbols,
        ClientIdentity identity,
        McpLimits limits)
    {
        _writeService = writeService ?? throw new ArgumentNullException(nameof(writeService));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _symbols = symbols ?? throw new ArgumentNullException(nameof(symbols));
        _loader = new CandleWindowLoader(gateway);
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
    }

    public string Name => ToolName;

    public string Description =>
        "Create, update, or delete AI-owned chart drawings in isolated AI storage with revision CAS and audit. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public string? ExampleArgumentsJson =>
        "{\"symbol\":\"7203-T\",\"timeFrame\":\"D1\",\"expectedRevision\":0,\"operations\":[{\"kind\":\"create\",\"objectId\":\"11111111-1111-1111-1111-111111111111\",\"typeName\":\"HorizontalLine\",\"points\":[{\"utcTime\":\"2026-01-15T00:00:00Z\",\"price\":2500}],\"evidence\":{\"createdBy\":\"ai-analyst\",\"reason\":\"Key support\"}}]}";

    public string InputSchemaJson
    {
        get
        {
            ToolSchema pointSchema = ToolSchema.Object()
                .String("kind", "Coordinate kind: UtcTime (default), LogicalIndex, VolumePosition, ViewportNormalized.")
                .String("utcTime", "UTC timestamp (ISO 8601) for UtcTime points.")
                .Number("xValue", "Numeric X coordinate for non-UtcTime points.")
                .Number("price", "Price or Y value.", required: true);

            ToolSchema evidenceSchema = ToolSchema.Object()
                .String("createdBy", "Creator identifier.", required: true)
                .String("reason", "Rationale for proposal.", required: true)
                .StringArray("references", "Optional evidence reference IDs.")
                .String("asOfDate", $"Optional causal cutoff date ({ToolJson.DateFormat}).");

            ToolSchema opSchema = ToolSchema.Object()
                .String("kind", "Operation: create, update, or delete.", required: true, allowedValues: new[] { "create", "update", "delete" })
                .String("objectId", "Target drawing UUID.", required: true)
                .String("typeName", "Drawing type name (e.g. HorizontalLine, TrendLine).")
                .ObjectArray("points", "Control points.", pointSchema)
                .FreeObject("styleAndParameters", "Style/parameter map.")
                .FreeObject("path", "VectorPath controls.")
                .FreeObject("freehand", "Freehand controls.")
                .FreeObject("text", "Text declaration.")
                .FreeObject("group", "Transformed group.")
                .String("owner", "Optional owner check (only 'Ai' is valid; 'User' is rejected).")
                .NestedObject("evidence", "Provenance and asOfDate metadata.", evidenceSchema);

            return ToolSchema.Object()
                .String(SymbolArgument, SymbolResolver.TickerDescription, required: true)
                .String(TimeFrameArgument, "Chart time frame (D1, W1, MN1).", required: true, allowedValues: StoredTimeFrames.Select(f => f.ToString()))
                .String(ContextArgument, $"Drawing context (default {DrawingContextNames.Standard}).")
                .Integer(ExpectedRevisionArgument, "Expected document revision (0 for new document).", required: true, minimum: 0)
                .ObjectArray(OperationsArgument, $"Batch operations (1..{AiDrawingLimits.MaxOperationsPerCall}).", opSchema, required: true, minItems: 1)
                .Boolean(AllowUnregisteredArgument, SymbolResolver.AllowUnregisteredStoredBarsDescription)
                .Boolean(IncludeCalculatedValuesArgument, "Compute Data-tab calculatedValues after mutation. Default false.")
                .Build();
        }
    }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        TimeFrame timeFrame = ToolArgs.SupportedTimeFrame(arguments, TimeFrameArgument);
        if (Array.IndexOf(StoredTimeFrames, timeFrame) < 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{TimeFrameArgument} must be one of: D1, W1, MN1.", TimeFrameArgument);
        }

        string context = ToolArgs.String(arguments, ContextArgument) ?? DrawingContextNames.Standard;
        long expectedRevision = ToolArgs.Integer(arguments, ExpectedRevisionArgument)
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{ExpectedRevisionArgument}' is required.", ExpectedRevisionArgument);
        if (expectedRevision < 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{ExpectedRevisionArgument}' must be >= 0.", ExpectedRevisionArgument);
        }

        bool allowUnregistered = ToolArgs.Boolean(arguments, AllowUnregisteredArgument) ?? false;
        bool includeCalculatedValues = ToolArgs.Boolean(arguments, IncludeCalculatedValuesArgument) ?? false;
        string rawSymbol = ToolArgs.String(arguments, SymbolArgument)!;
        ResolvedSymbol resolved = await _symbols.ResolveAsync(rawSymbol, SymbolArgument, allowUnregistered, cancellationToken).ConfigureAwait(false);
        SymbolLookupSnapshot snapshot = await _symbols.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot.Classify(resolved.Symbol).IsSynthetic)
        {
            throw new ToolException(ToolErrorCodes.ForbiddenOperation, "Synthetic symbol expressions cannot store drawings.", SymbolArgument);
        }

        if (!arguments.TryGetProperty(OperationsArgument, out JsonElement opsElement) || opsElement.ValueKind != JsonValueKind.Array)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{OperationsArgument}' must be a non-empty array.", OperationsArgument);
        }

        var operations = ParseOperations(opsElement);

        AiDrawingWriteResult writeResult = await _writeService.ApplyBatchAsync(
            resolved.Symbol,
            timeFrame,
            context,
            expectedRevision,
            _identity.Label ?? "mcp",
            operations,
            snapshot,
            cancellationToken).ConfigureAwait(false);

        if (writeResult.Status != AiDrawingWriteStatus.Succeeded)
        {
            throw MapFailure(writeResult);
        }

        AiDrawingDocumentState? updatedDoc = await _writeService.ReadDocumentAsync(resolved.Symbol, timeFrame, snapshot, cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<Guid, (bool Supported, IReadOnlyList<DrawingCalculatedValue> Values)>? calcMap = null;
        if (includeCalculatedValues && updatedDoc is not null)
        {
            calcMap = await ComputeCalculatedValuesAsync(resolved.Symbol, timeFrame, context, updatedDoc, operations, cancellationToken).ConfigureAwait(false);
        }

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("symbol", resolved.Symbol);
            writer.WriteString("timeFrame", timeFrame.ToString());
            writer.WriteString("context", context);
            writer.WriteNumber("revision", writeResult.CurrentRevision);
            writer.WriteBoolean("isRetrospective", writeResult.IsRetrospective);

            writer.WriteStartArray("affectedObjectIds");
            foreach (Guid id in writeResult.AffectedObjectIds)
            {
                writer.WriteStringValue(id);
            }

            writer.WriteEndArray();

            if (calcMap is not null)
            {
                writer.WriteStartArray("calculated");
                foreach ((Guid id, (bool supported, IReadOnlyList<DrawingCalculatedValue> values)) in calcMap)
                {
                    writer.WriteStartObject();
                    writer.WriteString("objectId", id);
                    writer.WriteBoolean("valuesSupported", supported);
                    writer.WriteStartArray("values");
                    foreach (DrawingCalculatedValue v in values)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("key", v.Key);
                        writer.WriteString("label", v.Label);
                        ToolJson.WriteNullableNumber(writer, "value", v.NumericValue);
                        writer.WriteString("text", v.FormattedText);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            if (writeResult.Warnings is { Count: > 0 })
            {
                writer.WriteStartArray("warnings");
                foreach (string w in writeResult.Warnings)
                {
                    writer.WriteStringValue(w);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    private async Task<IReadOnlyDictionary<Guid, (bool Supported, IReadOnlyList<DrawingCalculatedValue> Values)>> ComputeCalculatedValuesAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        AiDrawingDocumentState doc,
        IReadOnlyList<AiDrawingWriteOperation> operations,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, (bool Supported, IReadOnlyList<DrawingCalculatedValue> Values)>();
        AiDrawingContextState? ctx = doc.Contexts.FirstOrDefault(c => string.Equals(c.ContextName, contextName, StringComparison.Ordinal));
        if (ctx is null)
        {
            return result;
        }

        var affectedSet = operations.Select(o => o.ObjectId).ToHashSet();
        var targets = ctx.Objects.Where(o => affectedSet.Contains(o.ObjectId)).ToList();
        if (targets.Count == 0)
        {
            return result;
        }

        // Strict causal cutoff: if any target declares AsOfDate, take earliest active AsOfDate to prevent future bar leakage.
        DateOnly? earliestAsOf = targets
            .Where(t => t.Evidence.AsOfDate.HasValue)
            .Select(t => t.Evidence.AsOfDate!.Value)
            .OrderBy(d => d)
            .Cast<DateOnly?>()
            .FirstOrDefault();

        var records = targets.Select(t => (Ai: t, Stored: t.ToDrawingObjectRecord())).ToList();
        bool needsBars = records.Any(r => GetChartDrawingsTool.IsCalculable(r.Stored, out _));
        List<CandleData> bars = new();
        if (needsBars)
        {
            bars = earliestAsOf is { } asOf
                ? await _loader.LoadUpToAsync(symbol, timeFrame, asOf, _limits.MaxCandlesPerRequest, cancellationToken).ConfigureAwait(false)
                : (await _loader.LoadAsync(symbol, timeFrame, _limits.MaxCandlesPerRequest, cancellationToken).ConfigureAwait(false)).Bars;
        }

        if (bars.Count == 0)
        {
            foreach ((AiDrawingRecord ai, _) in records)
            {
                result[ai.ObjectId] = (false, Array.Empty<DrawingCalculatedValue>());
            }

            return result;
        }

        DateTime evaluationTime = bars[^1].Timestamp;
        decimal currentPrice = bars[^1].Close;
        IReadOnlyList<CoreCandleData> coreBars = bars
            .Select(b => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume))
            .ToList();
        var warnings = new List<string>();

        foreach ((AiDrawingRecord ai, DrawingObjectRecord stored) in records)
        {
            bool supported = false;
            IReadOnlyList<DrawingCalculatedValue> values = Array.Empty<DrawingCalculatedValue>();
            if (GetChartDrawingsTool.IsCalculable(stored, out DrawingValueDescriptor? descriptor))
            {
                supported = true;
                values = GetChartDrawingsTool.Calculate(descriptor!, stored, evaluationTime, currentPrice, coreBars, warnings, ref supported);
            }

            result[ai.ObjectId] = (supported, values);
        }

        return result;
    }

    private static List<AiDrawingWriteOperation> ParseOperations(JsonElement opsElement)
    {
        int count = opsElement.GetArrayLength();
        if (count == 0 || count > AiDrawingLimits.MaxOperationsPerCall)
        {
            throw new ToolException(
                count == 0 ? ToolErrorCodes.InvalidArgument : ToolErrorCodes.LimitExceeded,
                $"'{OperationsArgument}' count must be in 1..{AiDrawingLimits.MaxOperationsPerCall}.",
                OperationsArgument);
        }

        var list = new List<AiDrawingWriteOperation>(count);
        int index = 0;
        foreach (JsonElement opEl in opsElement.EnumerateArray())
        {
            if (opEl.ValueKind != JsonValueKind.Object)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}] must be an object.", OperationsArgument);
            }

            string? kindRaw = ToolArgs.String(opEl, "kind");
            if (!Enum.TryParse(kindRaw, ignoreCase: true, out AiDrawingOperationKind kind) || !Enum.IsDefined(kind))
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}].kind must be create, update, or delete.", OperationsArgument);
            }

            string? idRaw = ToolArgs.String(opEl, "objectId");
            if (!Guid.TryParse(idRaw, out Guid objectId) || objectId == Guid.Empty)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}].objectId must be a valid non-empty UUID.", OperationsArgument);
            }

            DrawingOwnerKind? requestedOwner = null;
            string? ownerRaw = ToolArgs.String(opEl, "owner");
            if (!string.IsNullOrWhiteSpace(ownerRaw))
            {
                if (!Enum.TryParse(ownerRaw, ignoreCase: true, out DrawingOwnerKind parsedOwner) || !Enum.IsDefined(parsedOwner))
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}].owner '{ownerRaw}' is invalid.", OperationsArgument);
                }

                if (parsedOwner != DrawingOwnerKind.Ai)
                {
                    throw new ToolException(ToolErrorCodes.ForbiddenOperation, "MCP write channel cannot claim owner=User; only AI-owned drawings are permitted.", OperationsArgument);
                }

                requestedOwner = parsedOwner;
            }

            string? typeName = NormalizeStoredTypeName(ToolArgs.String(opEl, "typeName"));
            DrawingDeclaration? declaration = null;
            if (opEl.TryGetProperty("declaration", out _) || opEl.TryGetProperty("payload",out _))
                throw new ToolException(ToolErrorCodes.InvalidArgument,"Unknown drawing declaration wrapper.",OperationsArgument);
            foreach (JsonProperty field in opEl.EnumerateObject())
            {
                if (field.Name is not ("path" or "freehand" or "text" or "group")) continue;
                if (declaration is not null || kind == AiDrawingOperationKind.Delete ||
                    opEl.TryGetProperty("points",out _) || opEl.TryGetProperty("styleAndParameters",out _))
                    throw new ToolException(ToolErrorCodes.InvalidArgument,"A drawing declaration cannot be combined with another payload.",OperationsArgument);
                try
                {
                    declaration = new DrawingDeclaration(field.Name, field.Value);
                    if (typeName != declaration.TypeName) throw new JsonException("Declaration and typeName do not match.");
                }
                catch (JsonException ex) { throw new ToolException(ToolErrorCodes.InvalidArgument,ex.Message,OperationsArgument); }
            }
            if (declaration is not null)
            {
                var seenFields = new HashSet<string>(StringComparer.Ordinal);
                foreach (var field in opEl.EnumerateObject())
                    if (!seenFields.Add(field.Name) || field.Name is not ("kind" or "objectId" or "typeName" or "evidence" or "owner" or "path" or "freehand" or "text" or "group"))
                        throw new ToolException(ToolErrorCodes.InvalidArgument,"Unknown or duplicate typed drawing operation field: " + field.Name,OperationsArgument);
                if (kindRaw is null || !string.Equals(kind.ToString(),kindRaw,StringComparison.OrdinalIgnoreCase) ||
                    (ownerRaw is not null && !string.Equals(ownerRaw,"Ai",StringComparison.OrdinalIgnoreCase)))
                    throw new ToolException(ToolErrorCodes.InvalidArgument,"Operation enum values must be names.",OperationsArgument);
            }
            List<DrawingStoredPoint>? points = null;
            DrawingCoordinateKind? coordKind = null;
            if (opEl.TryGetProperty("points", out JsonElement ptsEl) && ptsEl.ValueKind != JsonValueKind.Null)
            {
                if (ptsEl.ValueKind != JsonValueKind.Array)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}].points must be an array.", OperationsArgument);
                }

                points = new List<DrawingStoredPoint>(ptsEl.GetArrayLength());
                foreach (JsonElement ptEl in ptsEl.EnumerateArray())
                {
                    DrawingStoredPoint pt = ParsePoint(ptEl, $"{OperationsArgument}[{index}].points");
                    coordKind ??= pt.Kind;
                    points.Add(pt);
                }
            }

            IReadOnlyDictionary<string, object?>? styleParams = null;
            if (opEl.TryGetProperty("styleAndParameters", out JsonElement spEl) && spEl.ValueKind != JsonValueKind.Null)
            {
                if (spEl.ValueKind != JsonValueKind.Object)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}].styleAndParameters must be an object.", OperationsArgument);
                }

                var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty p in spEl.EnumerateObject())
                {
                    dict[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.Clone();
                }

                styleParams = dict;
            }

            AiEvidenceMetadata? evidence = null;
            if (opEl.TryGetProperty("evidence", out JsonElement evEl) && evEl.ValueKind != JsonValueKind.Null)
            {
                if (evEl.ValueKind != JsonValueKind.Object)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}].evidence must be an object.", OperationsArgument);
                }

                string createdBy = ToolArgs.String(evEl, "createdBy")
                    ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}].evidence.createdBy is required.", OperationsArgument);
                string reason = ToolArgs.String(evEl, "reason")
                    ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OperationsArgument}[{index}].evidence.reason is required.", OperationsArgument);
                DateOnly? asOfDate = ToolArgs.Date(evEl, "asOfDate");
                var refs = new List<string>();
                if (evEl.TryGetProperty("references", out JsonElement refsEl) && refsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement r in refsEl.EnumerateArray())
                    {
                        if (r.ValueKind == JsonValueKind.String && r.GetString() is { } s)
                        {
                            refs.Add(s);
                        }
                    }
                }

                evidence = new AiEvidenceMetadata(createdBy, reason, refs, asOfDate, false, DateTime.UtcNow, DateTime.UtcNow);
            }

            list.Add(new AiDrawingWriteOperation(kind, objectId, typeName, PanelKey.Main, coordKind, points, styleParams, evidence, requestedOwner, declaration));
            index++;
        }

        return list;
    }

    private static string? NormalizeStoredTypeName(string? rawTypeName)
    {
        if (string.IsNullOrWhiteSpace(rawTypeName))
        {
            return rawTypeName;
        }

        foreach (DrawingValueDescriptor descriptor in DrawingValueCatalog.All)
        {
            if (string.Equals(descriptor.Name, rawTypeName, StringComparison.Ordinal))
            {
                return descriptor.StoredTypeName;
            }
        }

        return rawTypeName;
    }

    private static DrawingStoredPoint ParsePoint(JsonElement ptEl, string path)
    {
        if (ptEl.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{path} entries must be objects.", path);
        }

        string? kindRaw = ToolArgs.String(ptEl, "kind");
        DrawingCoordinateKind kind = DrawingCoordinateKind.UtcTime;
        if (!string.IsNullOrWhiteSpace(kindRaw) && (!Enum.TryParse(kindRaw, ignoreCase: true, out kind) || !Enum.IsDefined(kind)))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Invalid point kind '{kindRaw}'.", path);
        }

        if (!ptEl.TryGetProperty("price", out JsonElement priceEl) || !priceEl.TryGetDecimal(out decimal price))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Each drawing point requires decimal 'price'.", path);
        }

        if (kind == DrawingCoordinateKind.UtcTime)
        {
            string? utcRaw = ToolArgs.String(ptEl, "utcTime");
            if (string.IsNullOrWhiteSpace(utcRaw)
                || !DateTime.TryParse(utcRaw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime utc))
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "UtcTime point requires valid ISO 8601 'utcTime'.", path);
            }

            return DrawingStoredPoint.CreateUtc(utc, price);
        }

        if (!ptEl.TryGetProperty("xValue", out JsonElement xEl) || !xEl.TryGetDecimal(out decimal xVal))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{kind} point requires decimal 'xValue'.", path);
        }

        return kind switch
        {
            DrawingCoordinateKind.LogicalIndex => DrawingStoredPoint.CreateIndex(xVal, price),
            DrawingCoordinateKind.VolumePosition => DrawingStoredPoint.CreateVolume(xVal, price),
            DrawingCoordinateKind.ViewportNormalized => DrawingStoredPoint.CreateViewportNormalized(xVal, price),
            _ => throw new ToolException(ToolErrorCodes.InvalidArgument, $"Unsupported point kind '{kind}'.", path),
        };
    }

    private static ToolException MapFailure(AiDrawingWriteResult result)
    {
        string code = result.Status switch
        {
            AiDrawingWriteStatus.Conflict => ToolErrorCodes.Conflict,
            AiDrawingWriteStatus.Busy => ToolErrorCodes.ServerBusy,
            AiDrawingWriteStatus.Unavailable => ToolErrorCodes.DataUnavailable,
            AiDrawingWriteStatus.PermissionDenied or AiDrawingWriteStatus.AlreadyDecided => ToolErrorCodes.ForbiddenOperation,
            AiDrawingWriteStatus.LimitExceeded => ToolErrorCodes.LimitExceeded,
            _ => ToolErrorCodes.InvalidArgument,
        };
        return new ToolException(code, result.Message ?? "AI drawing mutation failed.");
    }
}

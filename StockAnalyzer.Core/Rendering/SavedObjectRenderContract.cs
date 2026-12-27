using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Core.Rendering;

internal enum SavedObjectOmissionReason
{
    HiddenLayer, HiddenObject, PanelNotVisible, UnsupportedCoordinateDomain, UnsupportedType, OutsideViewport,
}

internal readonly record struct SavedObjectOmission(Guid ObjectId, string Type, SavedObjectOmissionReason Reason);
internal readonly record struct SavedObjectStrokeStyle(IndicatorColor Color, float WidthPx, AiChartLineStyle LineStyle);

/// <summary>JSON-normalized saved state, with either pre-resolved strokes or an explicit request to read complete V2 strokes.</summary>
/// <remarks>Raw GUI snapshots have a different parameter representation and are not connected to this route.</remarks>
internal sealed record SavedObjectRenderRequest(
    DrawingDocumentState Document, DrawingDocumentKey Owner, string ContextName, ChartRenderAxisKind AxisKind,
    IReadOnlySet<PanelKey> VisiblePanels, IReadOnlyList<DateTime> BarTimes, int FirstDrawnBar,
    IReadOnlyDictionary<Guid, SavedObjectStrokeStyle> Styles, int MaxObjects, bool Strict,
    bool ReadExplicitPersistedStroke = false);

internal sealed record SavedObjectRenderResult(
    int InputCount, IReadOnlyList<Guid> EligibleIds, IReadOnlyList<SavedObjectOmission> Omissions,
    IReadOnlyDictionary<SavedObjectOmissionReason, int> CountsByReason, bool Painted)
{
    public IReadOnlyList<Guid> DrawnIds => Painted ? EligibleIds : Array.Empty<Guid>();
}

internal sealed class SavedObjectParityException : InvalidOperationException
{
    public SavedObjectParityException(SavedObjectRenderResult report)
        : base("Strict saved-object parity rejected one or more omissions before drawing.") => Report = report;

    /// <summary>The complete classification; eligible IDs in the report have not been painted.</summary>
    public SavedObjectRenderResult Report { get; }
}

internal readonly record struct SavedObjectPlanItem(Guid Id, string Type, AiChartDrawing? Drawing,
    SavedObjectStrokeStyle Style, SavedObjectOmissionReason? Omission);

internal static class SavedObjectRenderContract
{
    public static IReadOnlyList<SavedObjectPlanItem> Resolve(SavedObjectRenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Document.Version != DrawingDocumentState.CurrentSchemaVersion
            || request.Document.Key != request.Owner || string.IsNullOrWhiteSpace(request.Owner.Ticker)
            || !Enum.IsDefined(request.Owner.Timeframe) || string.IsNullOrWhiteSpace(request.ContextName)
            || !Enum.IsDefined(request.AxisKind) || request.Document.Contexts is null)
            throw new ArgumentException("Invalid saved drawing document owner, version or context.", nameof(request));
        ArgumentNullException.ThrowIfNull(request.VisiblePanels);
        ArgumentNullException.ThrowIfNull(request.BarTimes);
        ArgumentNullException.ThrowIfNull(request.Styles);
        if (request.ReadExplicitPersistedStroke && request.Styles.Count != 0)
            throw new ArgumentException("A resolved stroke override cannot be combined with explicit persisted stroke reading.", nameof(request));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.MaxObjects);
        if (request.FirstDrawnBar < 0 || request.FirstDrawnBar >= request.BarTimes.Count)
            throw new ArgumentException("The drawing viewport has no valid first bar.", nameof(request));
        for (int i = 1; i < request.BarTimes.Count; i++)
        {
            if (request.BarTimes[i] <= request.BarTimes[i - 1])
                throw new ArgumentException("The drawing time map is not strictly chronological.", nameof(request));
        }

        DrawingContextState? selected = null;
        foreach (var context in request.Document.Contexts)
        {
            if (!string.Equals(context.ContextName, request.ContextName, StringComparison.Ordinal))
                continue;
            if (selected.HasValue)
                throw new ArgumentException("The requested drawing context occurs more than once.", nameof(request));
            selected = context;
        }
        if (selected is not { } found || found.Objects is null || found.Layers is null)
            throw new ArgumentException("The required drawing context is missing or malformed.", nameof(request));
        if (found.Objects.Count > request.MaxObjects)
            throw new ArgumentException("The saved drawing snapshot exceeds the admitted object limit.", nameof(request));

        var objects = new Dictionary<Guid, (DrawingObjectRecord Record, AiChartDrawing? Drawing, SavedObjectStrokeStyle? PersistedStroke)>(found.Objects.Count);
        foreach (var item in found.Objects)
        {
            ValidateObject(item);
            RequireSavedJsonOption(item.StyleAndParameters, DrawingStoredOptions.IsVisibleKey, expectsBoolean: true);
            var (descriptor, kind) = SavedObjectGeometryCatalog.Resolve(item);
            if (kind == AiChartDrawingKind.TrendLine)
                RequireSavedJsonOption(item.StyleAndParameters, DrawingStoredOptions.ExtendModeKey, expectsBoolean: false);
            if (kind == AiChartDrawingKind.ParallelChannel)
                RequireSavedJsonOption(item.StyleAndParameters, DrawingStoredOptions.ChannelModeKey, expectsBoolean: false);
            if (descriptor is not null && item.Points.Count != descriptor.PointCount)
                throw new ArgumentException("A saved drawing has the wrong number of control points.", nameof(request));

            // Validate positions and supported style parameters for all input records before any visibility omission.
            var points = ResolvePointDomain(item, request);
            LineExtendMode extend = kind == AiChartDrawingKind.TrendLine
                ? DrawingStoredOptions.ReadLineExtendMode(item.StyleAndParameters) : LineExtendMode.None;
            ChannelMode channel = kind == AiChartDrawingKind.ParallelChannel
                ? DrawingStoredOptions.ReadChannelMode(item.StyleAndParameters) : ChannelMode.Parallel;
            if (!Enum.IsDefined(extend) || !Enum.IsDefined(channel))
                throw new ArgumentException("A saved drawing has an undefined extend or channel mode.", nameof(request));

            if (kind == AiChartDrawingKind.TrendLine)
                RequireSavedModeName(item.StyleAndParameters, DrawingStoredOptions.ExtendModeKey, extend.ToString());
            if (kind == AiChartDrawingKind.ParallelChannel)
                RequireSavedModeName(item.StyleAndParameters, DrawingStoredOptions.ChannelModeKey, channel.ToString());

            var drawing = kind is { } supported && points is not null ? new AiChartDrawing(supported, points, extend, channel) : null;
            SavedObjectStrokeStyle? persistedStroke = request.ReadExplicitPersistedStroke && kind.HasValue
                ? ReadExplicitStroke(item.StyleAndParameters) : null;
            if (!objects.TryAdd(item.ObjectId, (item, drawing, persistedStroke)))
                throw new ArgumentException("The saved drawing snapshot contains a duplicate object ID.", nameof(request));
        }

        foreach (var (id, style) in request.Styles)
        {
            if (!objects.ContainsKey(id) || !float.IsFinite(style.WidthPx) || style.WidthPx <= 0f || !Enum.IsDefined(style.LineStyle))
                throw new ArgumentException("A resolved saved stroke has no matching object or an invalid style.", nameof(request));
        }

        var items = new List<SavedObjectPlanItem>(objects.Count);
        var layerIds = new HashSet<Guid>();
        var assigned = new HashSet<Guid>();
        foreach (var layer in found.Layers)
        {
            if (layer.LayerId == Guid.Empty || !layerIds.Add(layer.LayerId) || layer.ObjectIds is null || !Enum.IsDefined(layer.Panel.Kind))
                throw new ArgumentException("The saved drawing snapshot contains an invalid or duplicate layer.", nameof(request));

            foreach (Guid id in layer.ObjectIds)
            {
                if (!objects.TryGetValue(id, out var entry) || !assigned.Add(id) || entry.Record.Panel != layer.Panel)
                    throw new ArgumentException("A saved drawing has an invalid, duplicate or mismatched layer membership.", nameof(request));
                var item = entry.Record;
                var reason = !layer.IsVisible ? SavedObjectOmissionReason.HiddenLayer
                    : !DrawingStoredOptions.IsVisible(item.StyleAndParameters) ? SavedObjectOmissionReason.HiddenObject
                    : !request.VisiblePanels.Contains(item.Panel) ? SavedObjectOmissionReason.PanelNotVisible
                    : layer.IsScreenSpace || DrawingStoredOptions.IsPinnedToChart(item.StyleAndParameters)
                        || item.Panel.Kind != PanelKind.Main || item.CoordinateKind != DrawingCoordinateKind.UtcTime
                        || request.AxisKind != ChartRenderAxisKind.Time ? SavedObjectOmissionReason.UnsupportedCoordinateDomain
                    : entry.Drawing is null ? SavedObjectOmissionReason.UnsupportedType
                    : (SavedObjectOmissionReason?)null;

                if (reason.HasValue)
                {
                    items.Add(new SavedObjectPlanItem(id, item.TypeName, null, default, reason));
                    continue;
                }

                if (entry.PersistedStroke is not { } style && !request.Styles.TryGetValue(id, out style))
                    throw new ArgumentException("The resolved saved stroke was not supplied for a visible supported object.", nameof(request));
                items.Add(new SavedObjectPlanItem(id, item.TypeName, entry.Drawing, style, null));
            }
        }

        if (assigned.Count != objects.Count)
            throw new ArgumentException("A saved drawing is missing its required layer membership.", nameof(request));
        return items;
    }

    private static SavedObjectStrokeStyle ReadExplicitStroke(IReadOnlyDictionary<string, object?> parameters)
    {
        string color = ReadExplicitText(parameters, "color");
        if (color.Length != 9 || color[0] != '#')
            throw new ArgumentException("An explicit V2 stroke color requires canonical #AARRGGBB.", nameof(parameters));
        ReadOnlySpan<char> digits = color.AsSpan(1);
        foreach (char ch in digits)
            if (ch is not (>= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f'))
                throw new ArgumentException("An explicit V2 stroke color requires eight ASCII hexadecimal digits.", nameof(parameters));
        if (!uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint argb))
            throw new ArgumentException("The explicit V2 stroke color is invalid.", nameof(parameters));

        if (!parameters.TryGetValue("thickness", out object? raw)
            || raw is not JsonElement { ValueKind: JsonValueKind.Number } thickness
            || !thickness.TryGetDouble(out double savedWidth) || !double.IsFinite(savedWidth) || savedWidth <= 0d)
            throw new ArgumentException("Explicit V2 stroke thickness must be a finite positive JSON number.", nameof(parameters));
        float width = (float)savedWidth;
        if (!float.IsFinite(width) || width <= 0f)
            throw new ArgumentException("Explicit V2 stroke thickness must remain finite and positive in the renderer.", nameof(parameters));

        AiChartLineStyle style = ReadExplicitText(parameters, "strokeStyle") switch
        {
            "Solid" => AiChartLineStyle.Solid,
            "Dash" => AiChartLineStyle.Dash,
            "Dot" => AiChartLineStyle.Dot,
            _ => throw new ArgumentException("Explicit V2 strokeStyle must be Solid, Dash or Dot.", nameof(parameters)),
        };
        return new(IndicatorColor.FromUInt(argb), width, style);
    }

    private static string ReadExplicitText(IReadOnlyDictionary<string, object?> parameters, string key) =>
        parameters.TryGetValue(key, out object? raw)
            && raw is JsonElement { ValueKind: JsonValueKind.String } element && element.GetString() is { } value
            ? value
            : throw new ArgumentException($"Explicit V2 stroke '{key}' requires a JSON string.", nameof(parameters));

    private static AiChartDrawingPoint[]? ResolvePointDomain(DrawingObjectRecord item, SavedObjectRenderRequest request)
    {
        // Stored non-time domains are valid records, but not mapped by this renderer.
        if (item.CoordinateKind != DrawingCoordinateKind.UtcTime)
            return null;

        var points = new AiChartDrawingPoint[item.Points.Count];
        for (int i = 0; i < points.Length; i++)
        {
            var point = item.Points[i];
            DateTime time = DateTime.SpecifyKind(point.UtcTime!.Value, DateTimeKind.Unspecified);
            double index = AiChartTimeAxis.BarPosition(request.BarTimes, time) - request.FirstDrawnBar;
            if (!double.IsFinite(index) || index < -AiChartImageRenderer.MaxDrawingBarIndexAbs
                || index > AiChartImageRenderer.MaxDrawingBarIndexAbs)
                throw new ArgumentException("A saved drawing exceeds the existing bar-index domain.", nameof(request));
            points[i] = new AiChartDrawingPoint(index, point.YValue);
        }
        return points;
    }

    private static void RequireSavedJsonOption(IReadOnlyDictionary<string, object?> parameters, string key, bool expectsBoolean)
    {
        if (!parameters.TryGetValue(key, out object? raw) || raw is null
            || raw is JsonElement { ValueKind: JsonValueKind.Null })
            return;

        if (raw is not JsonElement element || (expectsBoolean
            ? element.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            : element.ValueKind != JsonValueKind.String))
            throw new ArgumentException($"The saved drawing option '{key}' requires JSON-normalized state.", nameof(parameters));
    }

    private static void RequireSavedModeName(IReadOnlyDictionary<string, object?> parameters, string key, string canonicalName)
    {
        if (parameters.TryGetValue(key, out object? raw) && raw is JsonElement { ValueKind: JsonValueKind.String } element
            && !string.Equals(element.GetString(), canonicalName, StringComparison.Ordinal))
            throw new ArgumentException($"The saved drawing option '{key}' must name a defined mode in JSON-normalized state.", nameof(parameters));
    }

    private static void ValidateObject(DrawingObjectRecord item)
    {
        if (item.ObjectId == Guid.Empty || string.IsNullOrWhiteSpace(item.TypeName) || item.Points is null
            || item.StyleAndParameters is null || !Enum.IsDefined(item.Panel.Kind) || !Enum.IsDefined(item.CoordinateKind))
            throw new ArgumentException("A saved drawing record is malformed.", nameof(item));

        foreach (var point in item.Points)
        {
            if (point.Kind != item.CoordinateKind || (point.Kind == DrawingCoordinateKind.UtcTime
                ? point.UtcTime is not { Kind: DateTimeKind.Utc } || point.XValue.HasValue
                : point.UtcTime.HasValue || !point.XValue.HasValue))
                throw new ArgumentException("A saved drawing coordinate is missing or has inconsistent domain.", nameof(item));
        }
    }
}

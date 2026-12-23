using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using StockAnalyzer.Core.Drawing;

namespace StockAnalyzer.Core.Models.Drawing;

/// <summary>Appearance of an editable user copy; never an AI declaration input.</summary>
public sealed record DrawingDeclarationPaint(uint StrokeArgb,double StrokeWidthPx);

/// <summary>Composed declaration-space transform for one leaf; never substituted for its original controls.</summary>
public sealed record DrawingGroupWorld(GroupCoordinateDomain Domain,AffineMatrix2D Matrix)
{
    internal static Dictionary<Guid,DrawingGroupWorld> Leaves(IReadOnlyList<TransformedGroupRecord>? groups)
    {
        var result=new Dictionary<Guid,DrawingGroupWorld>();
        if(groups is null || groups.Count==0) return result;
        var nodes=groups.ToDictionary(g=>g.GroupId);
        var nested=groups.SelectMany(g=>g.Children).Where(c=>c.IsSubgroup).Select(c=>c.ChildId).ToHashSet();
        void Flatten(TransformedGroupRecord g,AffineMatrix2D world)
        {
            foreach(var ch in g.Children)
                if(ch.IsSubgroup){var sub=nodes[ch.ChildId];Flatten(sub,AffineMatrix2D.Multiply(world,sub.Transform.ToMatrix()));}
                else result.Add(ch.ChildId,new(g.Domain,world));
        }
        foreach(var g in groups) if(!nested.Contains(g.GroupId)) Flatten(g,g.Transform.ToMatrix());
        return result;
    }
    // Transient projection context only. Never serialized as part of the original graph.
    internal IReadOnlyList<DateTime>? FullTimeMap {get;init;}
    internal int WindowStart {get;init;}
    internal float Angle {get;} = (float)(Math.Atan2(Matrix.M21,Matrix.M11)*180/Math.PI);
    internal bool Reflected => Matrix.Determinant<0;
    internal bool TryData(IReadOnlyList<DateTime>? map,double x,decimal price,out double resultX,out decimal resultPrice)
    {
        resultX=Matrix.M11*x+Matrix.M12*(double)price+Matrix.OffsetX;resultPrice=0;
        if(map is null || !global::StockAnalyzer.Core.Rendering.AiChartTimeAxis.TryTimeAt(map,resultX,out _)) return false;
        try {resultPrice=checked((decimal)Matrix.M21*(decimal)x+(decimal)Matrix.M22*price+(decimal)Matrix.OffsetY);return true;}
        catch(OverflowException){return false;}
    }
    internal SkiaSharp.SKMatrix ForAxes(double ox,double oy,double dx,double dy)
    {
        if(!double.IsFinite(dx) || !double.IsFinite(dy) || dx==0 || dy==0) throw new ArgumentException("Missing group projection axis.");
        var m=Matrix;
        double a=m.M11,b=m.M12*dx/dy,c=m.M21*dy/dx,d=m.M22;
        return new((float)a,(float)b,(float)(ox+dx*m.OffsetX-a*ox-b*oy),(float)c,(float)d,(float)(oy+dy*m.OffsetY-c*ox-d*oy),0,0,1);
    }
    internal SkiaSharp.SKMatrix ForViewport(double x,double y,double w,double h)
    {
        if(w<=0 || h<=0)throw new ArgumentException("Invalid group viewport.");
        return ForAxes(x,y,w,h);
    }
}

/// <summary>Validated, detached original controls. Rendering never writes back its projected samples.</summary>
public sealed class DrawingDeclaration
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public const int AiMaxCommands = 512;

    public string Key { get; }
    public JsonElement Source { get; }
    [JsonIgnore] public string TypeName => Key switch { "path" => "VectorPath", "freehand" => "Freehand", "group" => AiDrawingGroupGraph.TypeName, _ => "Text" };
    // A group is not an IChartObject and has no dummy control points. Its identity and ownership come from the containing record.
    [JsonIgnore] internal TransformedGroupRecord? GroupTemplate { get; }
    internal TransformedGroupRecord GroupRecord(Guid id) => GroupTemplate! with { GroupId=id };
    [JsonIgnore] public VectorPathDocument? Path { get; }
    [JsonIgnore] public IReadOnlyList<DrawingStoredPoint> Controls { get; }
    [JsonIgnore] public DrawingCoordinateKind CoordinateKind { get; }
    [JsonIgnore] public StrokeSmoothingSettings Smoothing { get; } = StrokeSmoothingSettings.Default;
    [JsonIgnore] public string? Text { get; }
    [JsonIgnore] public TextStyleContract? TextStyle { get; }

    [JsonConstructor]
    public DrawingDeclaration(string key, JsonElement source)
    {
        Key = key;
        try
        {
            switch (key)
            {
                case "path":
                    Fields(source, "commands domain", "style transform");
                    var domain = EnumName<VectorPathCoordinateDomain>(source, "domain");
                    var commands = source.GetProperty("commands");
                    int n = commands.GetArrayLength();
                    if (n is < 1 or > VectorPathLimits.MaxCommands) throw Invalid("Invalid path command count.");
                    if (source.TryGetProperty("style", out var style))
                    {
                        Fields(style, "", "strokeArgb strokeWidthPx strokeOpacity strokeDash lineCap lineJoin miterLimit isFilled fillArgb fillOpacity fillRule");
                        OptionalEnum<VectorPathStrokeDash>(style,"strokeDash"); OptionalEnum<VectorPathLineCap>(style,"lineCap");
                        OptionalEnum<VectorPathLineJoin>(style,"lineJoin"); OptionalEnum<VectorPathFillRule>(style,"fillRule");
                    }
                    if (source.TryGetProperty("transform", out var t)) Fields(t,"m11 m12 m21 m22 offsetX offsetY","");
                    var controls = new List<DrawingStoredPoint>();
                    foreach (var c in commands.EnumerateArray())
                    {
                        var k = EnumName<VectorPathCommandKind>(c,"kind");
                        string required = k switch
                        {
                            VectorPathCommandKind.Close => "kind",
                            VectorPathCommandKind.QuadTo => "kind control1 point",
                            VectorPathCommandKind.CubicTo => "kind control1 control2 point",
                            VectorPathCommandKind.ArcTo => "kind rx ry xAxisRotationDeg largeArc sweepClockwise point",
                            _ => "kind point"
                        };
                        Fields(c, required, "");
                        foreach (var name in new[]{"control1","control2","point"})
                        {
                            if (!c.TryGetProperty(name,out var p)) continue;
                            if (EnumName<VectorPathCoordinateDomain>(p,"domain") != domain) throw Invalid("Mixed path coordinate domains.");
                            if (domain == VectorPathCoordinateDomain.DataTimePrice)
                            {
                                Fields(p,"domain time price","");
                                controls.Add(DrawingStoredPoint.CreateUtc(Utc(p.GetProperty("time")),p.GetProperty("price").GetDecimal()));
                            }
                            else
                            {
                                Fields(p,"domain x y","");
                                // Vector paths may deliberately extend outside the viewport; never clamp the original.
                                controls.Add(new(DrawingCoordinateKind.ViewportNormalized,null,p.GetProperty("x").GetDecimal(),p.GetProperty("y").GetDecimal()));
                            }
                        }
                    }
                    Path = source.Deserialize<VectorPathDocument>(Options) ?? throw Invalid("Empty path.");
                    var verdict = VectorPathValidator.Validate(Path);
                    if (!verdict.IsValid) throw Invalid(verdict.Errors[0].Message);
                    CoordinateKind = domain == VectorPathCoordinateDomain.DataTimePrice ? DrawingCoordinateKind.UtcTime : DrawingCoordinateKind.ViewportNormalized;
                    Controls = controls.AsReadOnly();
                    break;
                case "group":
                    Fields(source,"name domain transform children","");
                    var groupDomain=EnumName<GroupCoordinateDomain>(source,"domain");
                    var transform=source.GetProperty("transform");
                    Fields(transform,"pivotX pivotY translateX translateY rotationDeg scaleX scaleY","");
                    var children=source.GetProperty("children");
                    int childCount=children.GetArrayLength();
                    if (childCount is < 1 or > TransformedGroupLimits.MaxChildrenPerGroup)
                        throw Invalid("Invalid group child count.");
                    var childRefs=new TransformedGroupChildRef[childCount]; int ci=0;
                    foreach (var child in children.EnumerateArray())
                    {
                        Fields(child,"childId isSubgroup domain","");
                        if (!child.GetProperty("childId").TryGetGuid(out var childId) || childId==Guid.Empty)
                            throw Invalid("A group child must name an existing non-empty UUID.");
                        childRefs[ci++]=new(childId,child.GetProperty("isSubgroup").GetBoolean(),
                            EnumName<GroupCoordinateDomain>(child,"domain"),DrawingOwnerKind.Ai);
                    }
                    GroupTemplate=new(Guid.Empty,source.GetProperty("name").GetString()!,DrawingOwnerKind.Ai,groupDomain,
                        transform.Deserialize<GroupTransform2D>(Options),Array.AsReadOnly(childRefs));
                    Controls=Array.Empty<DrawingStoredPoint>();
                    CoordinateKind=groupDomain==GroupCoordinateDomain.DataTimePriceLinear ? DrawingCoordinateKind.UtcTime : DrawingCoordinateKind.ViewportNormalized;
                    break;
                case "freehand":
                    Fields(source,"points","smoothing");
                    var points = source.GetProperty("points");
                    if (points.GetArrayLength() == 0) throw Invalid("Freehand requires original points.");
                    var raw = points.EnumerateArray().Select(ReadPoint).ToArray();
                    CoordinateKind = raw[0].Kind;
                    if (Array.Exists(raw,p => p.Kind != raw[0].Kind)) throw Invalid("Mixed freehand coordinate kinds.");
                    Controls = Array.AsReadOnly(raw);
                    if (source.TryGetProperty("smoothing",out var s))
                    {
                        Fields(s,"","mode domain simplificationEpsilonPx tension cornerAngleThresholdDeg");
                        OptionalEnum<StrokeSmoothingMode>(s,"mode"); OptionalEnum<StrokeSimplificationDomain>(s,"domain");
                        Smoothing = s.Deserialize<StrokeSmoothingSettings>(Options);
                        Smoothing.Validate();
                    }
                    break;
                case "text":
                    Fields(source,"position text","style");
                    var pos = ReadPoint(source.GetProperty("position"));
                    Controls = Array.AsReadOnly(new[]{pos}); CoordinateKind = pos.Kind;
                    Text = source.GetProperty("text").GetString();
                    if (string.IsNullOrWhiteSpace(Text) || Text.Length > TextLayoutLimits.MaxTextLength) throw Invalid("Invalid text length.");
                    TextStyle = new();
                    if (source.TryGetProperty("style",out var ts))
                    {
                        Fields(ts,"","fontSizePx fontFamily isBold isItalic letterSpacingPx lineSpacingFactor maxWidthPx rotationDegrees alignment backgroundPaddingPx");
                        OptionalEnum<TextBlockAlignment>(ts,"alignment");
                        TextStyle = ts.Deserialize<TextStyleContract>(Options) ?? throw Invalid("Empty text style.");
                        if (TextStyle.FontFamily is string f && f.IndexOfAny(new[]{'/', '\\', ':'}) >= 0) throw Invalid("Font family must not be a path or URL.");
                        TextStyle.Validate();
                    }
                    break;
                default: throw Invalid("Unknown declaration type.");
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or OverflowException or KeyNotFoundException)
        { throw new JsonException("Invalid drawing declaration: " + ex.Message, ex); }
        Source = source.Clone();
    }

    // Emit only active properties of discriminated controls when an adopted object has been edited.
    public static DrawingDeclaration CapturePath(VectorPathDocument doc)
    {
        object P(VectorPathPoint p) => p.Domain == VectorPathCoordinateDomain.DataTimePrice
            ? new { domain=p.Domain.ToString(), time=p.Time, price=p.Price }
            : new { domain=p.Domain.ToString(), x=p.X, y=p.Y };
        object C(VectorPathCommand c)
        {
            var r = new Dictionary<string,object?> { ["kind"]=c.Kind.ToString() };
            if (c.Point is {} p) r["point"]=P(p);
            if (c.Control1 is {} a) r["control1"]=P(a);
            if (c.Control2 is {} b) r["control2"]=P(b);
            if (c.Kind == VectorPathCommandKind.ArcTo)
            { r["rx"]=c.Rx; r["ry"]=c.Ry; r["xAxisRotationDeg"]=c.XAxisRotationDeg; r["largeArc"]=c.LargeArc; r["sweepClockwise"]=c.SweepClockwise; }
            return r;
        }
        return new("path", JsonSerializer.SerializeToElement(new { domain=doc.Domain.ToString(),commands=doc.Commands.Select(C),style=doc.Style,transform=doc.Transform },Options));
    }

    private static object WritePoint(DrawingStoredPoint p) => p.Kind == DrawingCoordinateKind.UtcTime
        ? new { kind=p.Kind.ToString(),utcTime=p.UtcTime,price=p.YValue }
        : new { kind=p.Kind.ToString(),xValue=p.XValue,price=p.YValue };

    public static DrawingDeclaration CaptureFreehand(IEnumerable<DrawingStoredPoint> points,StrokeSmoothingSettings smoothing)
        => new("freehand",JsonSerializer.SerializeToElement(new { points=points.Select(WritePoint),smoothing },Options));

    public static DrawingDeclaration CaptureText(DrawingStoredPoint point,string text,TextStyleContract style)
        => new("text",JsonSerializer.SerializeToElement(new { position=WritePoint(point),text,style },Options));

    public void ValidateAi()
    {
        if (GroupTemplate is {} group && group.Children.Count>AiDrawingLimits.MaxChildrenPerGroup)
            throw new ArgumentOutOfRangeException(nameof(Source),"Too many AI group children.");
        if (Controls.Count > AiDrawingLimits.MaxControlPointsPerObject || (Path?.Commands.Count ?? 0) > AiMaxCommands ||
            (Text?.Length ?? 0) > AiDrawingLimits.MaxTextLength)
            throw new ArgumentOutOfRangeException(nameof(Source), "AI declaration exceeds its control, command or text limit.");
        bool closed = false;
        if (Path is not null) foreach (var c in Path.Commands)
        {
            if (c.Kind == VectorPathCommandKind.MoveTo) closed = false;
            if (c.Kind == VectorPathCommandKind.Close && closed) throw Invalid("Duplicate Close in a subpath.");
            if (c.Kind == VectorPathCommandKind.Close) closed = true;
        }
    }

    private static DrawingStoredPoint ReadPoint(JsonElement p)
    {
        var k = EnumName<DrawingCoordinateKind>(p,"kind");
        bool time = k == DrawingCoordinateKind.UtcTime;
        Fields(p,time ? "kind utcTime price" : "kind xValue price","");
        decimal price = p.GetProperty("price").GetDecimal();
        if (time) return DrawingStoredPoint.CreateUtc(Utc(p.GetProperty("utcTime")),price);
        decimal x = p.GetProperty("xValue").GetDecimal();
        if (k == DrawingCoordinateKind.ViewportNormalized && (x is < 0 or > 1 || price is < 0 or > 1)) throw Invalid("Normalized coordinates must be within [0,1].");
        return new(k,null,x,price);
    }

    private static DateTime Utc(JsonElement value)
    {
        if (!value.TryGetDateTime(out var dt)) throw Invalid("Expected ISO 8601 time.");
        return dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt,DateTimeKind.Utc) : dt.ToUniversalTime();
    }

    private static T EnumName<T>(JsonElement obj,string name) where T:struct,Enum
    {
        string? value = obj.GetProperty(name).GetString();
        return value != null && Enum.TryParse<T>(value,false,out var e) && Enum.GetName(e) == value ? e : throw Invalid("Unknown enum name: " + name);
    }

    private static void OptionalEnum<T>(JsonElement obj,string name) where T:struct,Enum
    { if (obj.TryGetProperty(name,out _)) EnumName<T>(obj,name); }

    private static void Fields(JsonElement obj,string required,string optional)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw Invalid("Expected a declaration object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var must = required.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        var may = optional.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in obj.EnumerateObject())
            if (!seen.Add(p.Name) || (!must.Contains(p.Name,StringComparer.Ordinal) && !may.Contains(p.Name,StringComparer.Ordinal)))
                throw Invalid("Unknown or duplicate declaration field: " + p.Name);
        foreach (string n in must) if (!seen.Contains(n) || obj.GetProperty(n).ValueKind == JsonValueKind.Null)
            throw Invalid("Missing declaration field: " + n);
    }

    private static JsonException Invalid(string message) => new(message);
}

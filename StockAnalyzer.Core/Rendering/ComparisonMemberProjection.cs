using System.Collections;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Rendering;

/// <summary>Projects an output from actual member observations, never the host chart's gap fillers.</summary>
internal static class ComparisonMemberProjection
{
    internal static string StyleKey(string legacy, IEnumerable<(string? Color, bool Visible)> styles)
    {
        System.Text.StringBuilder? extra = null; int index = 0;
        foreach (var (color, visible) in styles)
        {
            if (color is not null || !visible)
            {
                extra ??= new System.Text.StringBuilder(legacy);
                extra.Append("|member:").Append(index.ToString(System.Globalization.CultureInfo.InvariantCulture))
                     .Append(':').Append(color?.ToUpperInvariant() ?? "-").Append(':').Append(visible ? '1' : '0');
            }
            index++;
        }
        return extra?.ToString() ?? legacy;
    }

    internal static string WithDrawingTarget(string key, string? symbol) =>
        symbol is null ? key : key + "|saved:" + symbol.ToUpperInvariant();

    internal static int MemberIndex(PreparedNormalizedComparison comparison, string? explicitSymbol)
    {
        if (explicitSymbol is null) return 0;
        for (int i = 0; i < comparison.Series.Count; i++)
        {
            var member = comparison.Series[i];
            if (!string.Equals(member.CanonicalSymbol, explicitSymbol, StringComparison.OrdinalIgnoreCase)) continue;
            if (!member.Visible) throw new ArgumentException($"Comparison target '{explicitSymbol}' is hidden.");
            if (member.Omission is not null) throw new ArgumentException($"Comparison target '{explicitSymbol}' is omitted: {member.Omission}.");
            return i;
        }
        throw new ArgumentException($"'{explicitSymbol}' is not a canonical comparison member.");
    }

    internal static CoreCandleData[] SourceCandles(in NormalizedComparisonSeries member)
    {
        var raw = member.Authority;
        var bars = new CoreCandleData[member.WindowEnd];
        for (int i = 0; i < bars.Length; i++)
        {
            var b = raw[i].Candle;
            bars[i] = new(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume);
        }
        return bars;
    }

    internal static int[] BuildIndices(IReadOnlyList<DateOnly> dates, in NormalizedComparisonSeries member)
    {
        var indices = new int[dates.Count];
        for (int d = 0; d < dates.Count; d++)
        {
            int index = PriorObservationComparisonBasis.Boundary(member.Authority, dates[d], afterEqual: false);
            indices[d] = index >= member.WindowStart && index < member.WindowEnd && member.Authority[index].SessionDate == dates[d] ? index : -1;
        }
        return indices;
    }

    internal static bool TryScale(IReadOnlyList<decimal?> source, int[] indices, decimal basis,
        ChartNormalizationMode unit, ComparisonIndicatorTransformKind kind, out decimal?[] scaled, out bool hasPoint)
    {
        scaled = new decimal?[indices.Length];
        hasPoint = false;
        try
        {
            for (int d = 0; d < indices.Length; d++)
            {
                if (indices[d] >= 0 && source[indices[d]] is { } value)
                {
                    scaled[d] = NormalizedComparisonSeries.RebaseIndicatorValue(value, basis, unit, kind);
                    hasPoint = true;
                }
            }
            return true;
        }
        catch (OverflowException)
        {
            scaled = Array.Empty<decimal?>();
            hasPoint = false;
            return false;
        }
    }

    internal static string OverflowWarning(string id, string output) => $"NormalizationOverflow: '{id}' output '{output}' omitted.";
}

/// <summary>Marker for the existing drawing read path: map only actual sessions of this owner, never snapped host bars.</summary>
internal sealed class ComparisonDrawingAxis(PreparedNormalizedComparison comparison, int index) : IReadOnlyList<DateTime>
{
    private readonly NormalizedComparisonSeries _member = comparison.Series[index];
    public int Count => comparison.Dates.Count;
    public DateTime this[int i] => comparison.Dates[i].ToDateTime(TimeOnly.MinValue);
    public IEnumerator<DateTime> GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    internal string Symbol => _member.CanonicalSymbol;

    internal sealed record Placed(Guid ObjectId,AiChartDrawing Drawing,IReadOnlyList<(DateTime Time,decimal Price)> Anchors);

    // Shared comparison-only selector: a stored and visible user Standard layer is the sole source of geometry.
    internal IReadOnlyList<Placed> Select(StockAnalyzer.Core.ReadOnly.DrawingDocumentReadResult read,
        DateOnly? asOf,int limit,List<string> notes,List<string> warnings,out int afterDate)
    {
        afterDate=0;
        var accepted=new List<Placed>();
        if (read.Document is not { } doc) { if (read.Status==StockAnalyzer.Core.ReadOnly.DrawingDocumentReadStatus.LegacyFormat)
                warnings.Add("Legacy saved drawing format is not projected."); else notes.Add("No saved user drawing document for the selected member.");return accepted; }
        if (!string.Equals(doc.Key.Ticker,Symbol,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Saved drawing owner does not match the comparison target.");
        DrawingContextState? context=null;
        foreach (var c in doc.Contexts) if(c.ContextName==DrawingContextNames.Standard){context=c;break;}
        if (context is not { } actual) return accepted;
        var records=new Dictionary<Guid,DrawingObjectRecord>();
        foreach(var record in actual.Objects) records.TryAdd(record.ObjectId,record);
        var seen=new HashSet<Guid>(); int above=0;
        foreach(var layer in actual.Layers)
        {
            if(!layer.IsVisible) continue;
            foreach(var id in layer.ObjectIds)
            {
                if(!seen.Add(id) || !records.TryGetValue(id,out var record) || !DrawingStoredOptions.IsVisible(record.StyleAndParameters) || StoredKind(record) is not { } kind) continue;
                if(asOf is { } end && record.Points.Any(p=>p.UtcTime.HasValue && DateOnly.FromDateTime(p.UtcTime.Value)>end)){afterDate++;continue;}
                var mapped=new List<AiChartDrawingPoint>(record.Points.Count);
                var anchors=new List<(DateTime,decimal)>(record.Points.Count);
                try
                {
                    foreach(var p in record.Points)
                    {
                        if(!TryProject(p.UtcTime!.Value,p.YValue,out var point)) break;
                        mapped.Add(point);
                        anchors.Add((DateTime.SpecifyKind(p.UtcTime.Value,DateTimeKind.Unspecified),p.YValue));
                    }
                }
                catch(OverflowException){ notes.Add($"NormalizationOverflow: saved drawing '{id}' omitted.");continue; }
                if(mapped.Count!=record.Points.Count){notes.Add($"Saved drawing '{id}' omitted: no exact comparison coordinate.");continue;}
                if(accepted.Count>=limit){above++;continue;}
                accepted.Add(new(id,new(kind,mapped,
                    kind==AiChartDrawingKind.TrendLine ? DrawingStoredOptions.ReadLineExtendMode(record.StyleAndParameters):LineExtendMode.None,
                    kind==AiChartDrawingKind.ParallelChannel ? DrawingStoredOptions.ReadChannelMode(record.StyleAndParameters):ChannelMode.Parallel),anchors));
            }
        }
        if(above>0)warnings.Add(FormattableString.Invariant($"{above} more saved drawing(s) are not drawn: limit {limit}."));
        return accepted;
    }

    internal static AiChartDrawingKind? StoredKind(DrawingObjectRecord record)
    {
        if (record.Panel.Kind != PanelKind.Main
            || record.CoordinateKind != DrawingCoordinateKind.UtcTime
            || !DrawingValueCatalog.TryGetStored(record.TypeName, null, out DrawingValueDescriptor descriptor)
            || record.Points.Count != descriptor.PointCount
            || record.Points.Any(point => point.Kind != DrawingCoordinateKind.UtcTime || point.UtcTime is null))
        {
            return null;
        }

        return descriptor.Name switch
        {
            DrawingValueCatalog.HorizontalLineName => AiChartDrawingKind.HorizontalLine,
            DrawingValueCatalog.VerticalLineName => AiChartDrawingKind.VerticalLine,
            DrawingValueCatalog.TrendLineName => AiChartDrawingKind.TrendLine,
            DrawingValueCatalog.RayName => AiChartDrawingKind.Ray,
            DrawingValueCatalog.ParallelChannelName => AiChartDrawingKind.ParallelChannel,
            _ => null,
        };
    }


    internal bool TryProject(DateTime time, decimal price, out AiChartDrawingPoint projected)
    {
        projected = null!;
        DateOnly date = DateOnly.FromDateTime(time);
        int a = PriorObservationComparisonBasis.Boundary(_member.Authority, date, afterEqual: false);
        if (a >= _member.Authority.Length || _member.Authority[a].SessionDate != date || Count == 0) return false;
        int lo = 0, hi = Count;
        while (lo < hi) { int m = lo + ((hi - lo) >> 1); if (comparison.Dates[m] < date) lo = m + 1; else hi = m; }
        int x;
        if (lo < Count && comparison.Dates[lo] == date) x = lo;
        else
        {
            // A real control point can lie outside the viewport: extend its index using only observed sessions.
            DateOnly bound = lo == 0 ? comparison.Dates[0] : comparison.Dates[^1];
            var outside = new HashSet<DateOnly>();
            foreach (var source in comparison.Series)
            {
                if (source.Omission is not null) continue;
                var auth = source.Authority;
                int f = PriorObservationComparisonBasis.Boundary(auth, lo == 0 ? date : bound, afterEqual: lo != 0);
                int t = PriorObservationComparisonBasis.Boundary(auth, lo == 0 ? bound : date, afterEqual: lo != 0);
                for (int j = f; j < t; j++) outside.Add(auth[j].SessionDate);
            }
            x = lo == 0 ? -outside.Count : Count - 1 + outside.Count;
        }
        projected = new AiChartDrawingPoint(x, NormalizedComparisonSeries.RebaseIndicatorValue(price, _member.Basis!.Value.Close, comparison.Unit, ComparisonIndicatorTransformKind.PriceLevel));
        return true;
    }
}

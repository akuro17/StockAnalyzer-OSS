using System;
using System.Collections.Generic;
using System.Globalization;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Core.Services.ChartSpec;

/// <summary>
/// Headless image projection built from a validated <see cref="ChartSpecV1"/> and immutable <see cref="ChartAppearanceSnapshot"/>.
/// </summary>
public sealed record ChartSpecImageProjection(
    AiChartImageRequest Request,
    ChartBackgroundSpec BackgroundSpec,
    string StyleHash,
    DateTime? DataAsOfUtc,
    int DrawnBarCount);

/// <summary>
/// Projects <see cref="ChartSpecV1"/> into headless <see cref="AiChartImageRequest"/> payloads without mutating <see cref="Models.Settings.GlobalChartSettings"/>.
/// </summary>
public static class ChartSpecImageProjector
{
    public const string EmptyCandlesReason = "EMPTY_CANDLE_WINDOW";
    public const string UnsupportedChartTypeReason = "UNSUPPORTED_CHART_TYPE_IN_HEADLESS_RENDERER";
    public const string LinearScaleFallbackReason = "NONLINEAR_SCALE_FALLBACK_TO_LINEAR";
    public const string IndicatorCalculationFailedReason = "INDICATOR_CALCULATION_FAILED";
    public const string UnsupportedIndicatorTimeframeReason = "UNSUPPORTED_INDICATOR_TIMEFRAME_IN_PROJECTOR";
    public const string UnsupportedDrawingKindReason = "UNSUPPORTED_DRAWING_FOR_IMAGE_PROJECTION";
    public const string UnsupportedDrawingCoordinateReason = "UNSUPPORTED_DRAWING_COORDINATE_KIND";

    public static ChartSpecProjectionResult<ChartSpecImageProjection> Project(
        ChartSpecV1 spec,
        IReadOnlyList<CandleData> candles,
        ChartAppearanceSnapshot? appearance = null,
        ChartSpecProjectionMode mode = ChartSpecProjectionMode.Strict,
        SymbolLookupSnapshot? symbolSnapshot = null,
        IIndicatorFactory? indicatorFactory = null)
    {
        ArgumentNullException.ThrowIfNull(candles);

        ChartSpecProjectionResult<ChartSpecV1> validation = ChartSpecValidator.Validate(spec, symbolSnapshot);
        if (!validation.IsSuccess)
        {
            return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(validation.OmittedItems);
        }

        ChartAppearanceSnapshot snapshot = appearance ?? WorkspaceChartSpecAdapter.CreateDefaultAppearanceSnapshot();
        var omitted = new List<ChartSpecUnsupportedItem>();

        // 1. ChartType mapping to currently supported headless primary series
        if (!TryMapSeriesType(spec.ChartType, spec.Appearance.SeriesType, out AiChartPrimarySeriesType seriesType))
        {
            var item = new ChartSpecUnsupportedItem(
                spec.ChartType.ToString(),
                "ChartType",
                UnsupportedChartTypeReason,
                $"ChartType '{spec.ChartType}' is not yet supported by the headless core renderer; falling back to Candlestick.");
            if (mode == ChartSpecProjectionMode.Strict)
            {
                return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[] { item });
            }

            omitted.Add(item);
            seriesType = AiChartPrimarySeriesType.Candlestick;
        }

        if (spec.PriceScale != PriceScaleType.Linear)
        {
            var item = new ChartSpecUnsupportedItem(
                spec.PriceScale.ToString(),
                "PriceScale",
                LinearScaleFallbackReason,
                $"PriceScale '{spec.PriceScale}' falls back to Linear in the current headless renderer.");
            if (mode == ChartSpecProjectionMode.Strict)
            {
                return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[] { item });
            }

            omitted.Add(item);
        }

        // 2. Slice candles according to discriminated Range
        (List<CandleData> fullScope, int windowStart, int windowCount) = SliceWindow(candles, spec.Range);
        if (windowCount == 0)
        {
            return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[]
            {
                new ChartSpecUnsupportedItem(nameof(candles), "MarketData", EmptyCandlesReason, "No candles match the requested ChartSpec range."),
            });
        }

        var drawnCandles = new List<CandleData>(windowCount);
        for (int i = windowStart; i < windowStart + windowCount; i++)
        {
            drawnCandles.Add(fullScope[i]);
        }

        // 3. Calculate enabled indicators on fullScope and trim to drawn window
        IIndicatorFactory factory = indicatorFactory ?? IndicatorFactory.Default;
        var coreCandles = new List<CoreCandleData>(fullScope.Count);
        for (int i = 0; i < fullScope.Count; i++)
        {
            CandleData c = fullScope[i];
            coreCandles.Add(new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume));
        }

        var overlays = new List<AiChartOverlay>();
        var oscillators = new List<AiChartOscillator>();
        for (int i = 0; i < spec.Indicators.Count; i++)
        {
            ChartSpecIndicatorEntry entry = spec.Indicators[i];
            if (!entry.IsEnabled)
            {
                continue;
            }

            if (entry.Timeframe != IndicatorTimeframe.SameAsChart)
            {
                var tfItem = new ChartSpecUnsupportedItem(
                    entry.Id,
                    "Indicator",
                    UnsupportedIndicatorTimeframeReason,
                    $"Indicator '{entry.Type}' specifies timeframe '{entry.Timeframe}', which is not calculated by the single-frame ChartSpecImageProjector.");
                if (mode == ChartSpecProjectionMode.Strict)
                {
                    return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[] { tfItem });
                }

                omitted.Add(tfItem);
                continue;
            }

            ICoreIndicator? indicator = factory.Create(entry.Type);
            if (indicator is null)
            {
                var item = new ChartSpecUnsupportedItem(entry.Id, "Indicator", WorkspaceChartSpecAdapter.UnsupportedIndicatorReason, $"Unknown IndicatorType '{entry.Type}'.");
                if (mode == ChartSpecProjectionMode.Strict)
                {
                    return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[] { item });
                }

                omitted.Add(item);
                continue;
            }

            CoreIndicatorSettings settings = indicator.GetDefaultSettings();
            WorkspaceChartSpecAdapter.ApplyParameters(settings.ParameterObject, entry.Parameters);
            IIndicatorResult result = indicator.Calculate(coreCandles);
            if (!result.IsSuccessful)
            {
                var item = new ChartSpecUnsupportedItem(entry.Id, "Indicator", IndicatorCalculationFailedReason, result.ErrorMessage ?? "Indicator calculation failed.");
                if (mode == ChartSpecProjectionMode.Strict)
                {
                    return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[] { item });
                }

                omitted.Add(item);
                continue;
            }

            IReadOnlyList<AiChartSelectedSeries> selected = AiChartSeriesSelector.Select(entry.Type, result, windowStart, windowCount, settings.ParameterObject);
            IReadOnlyList<decimal?>? histogram = !entry.IsOverlay && spec.Appearance.IncludeHistogram
                ? AiChartSeriesSelector.SelectHistogram(entry.Type, result, windowStart, windowCount, settings.ParameterObject)
                : null;
            if (selected.Count == 0 && histogram is null)
            {
                continue;
            }

            var lineSeries = new List<AiChartLineSeries>(selected.Count);
            for (int s = 0; s < selected.Count; s++)
            {
                lineSeries.Add(new AiChartLineSeries(selected[s].Name, selected[s].Values));
            }

            string? colorHex = entry.ColorsArgb.Count > 0
                ? $"#{entry.ColorsArgb[0] & 0x00FFFFFF:X6}"
                : null;

            if (entry.IsOverlay)
            {
                overlays.Add(new AiChartOverlay(
                    Id: entry.Id,
                    Type: entry.Type,
                    RepresentativePeriod: null,
                    Series: lineSeries,
                    ColorHexOverride: colorHex));
            }
            else
            {
                oscillators.Add(new AiChartOscillator(
                    Id: entry.Id,
                    Series: lineSeries,
                    FixedMin: entry.MinValue,
                    FixedMax: entry.MaxValue,
                    IncludeZeroBaseline: entry.IncludeZeroBaseline,
                    HistogramValues: histogram,
                    Type: entry.Type,
                    ColorHexOverride: colorHex));
            }
        }

        // 4. Project Drawings if requested
        var drawings = new List<AiChartDrawing>();
        if (spec.Appearance.IncludeSavedDrawings && spec.Drawings.Count > 0)
        {
            var groupWorld=DrawingGroupWorld.Leaves(spec.TransformedGroups);
            var barTimes = new List<DateTime>(fullScope.Count);
            for (int i = 0; i < fullScope.Count; i++)
            {
                barTimes.Add(fullScope[i].Timestamp);
            }

            for (int i = 0; i < spec.Drawings.Count; i++)
            {
                ChartSpecDrawingRef d = spec.Drawings[i];
                groupWorld.TryGetValue(d.ObjectId,out var world);
                if(world?.Domain==GroupCoordinateDomain.DataTimePriceLinear) world=world with {FullTimeMap=barTimes,WindowStart=windowStart};
                if (!d.IsVisible)
                {
                    continue;
                }

                if (d.Declaration is {} declaration)
                {
                    if (d.Panel.Kind != PanelKind.Main || d.CoordinateKind == DrawingCoordinateKind.VolumePosition ||
                        declaration.Path is { } vp && !VectorPathValidator.Validate(vp,spec.PriceScale).IsValid)
                    {
                        var item=new ChartSpecUnsupportedItem(d.ObjectId.ToString(),"Drawing",UnsupportedDrawingCoordinateReason,"No compatible panel, volume mapping or price transform for declaration.");
                        if (mode==ChartSpecProjectionMode.Strict) return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[]{item});
                        omitted.Add(item);continue;
                    }
                    var projected=new List<AiChartDrawingPoint>(declaration.Controls.Count);
                    foreach(var point in declaration.Controls)
                    {
                        double x=point.Kind switch
                        {
                            DrawingCoordinateKind.UtcTime => AiChartTimeAxis.BarPosition(barTimes,DateTime.SpecifyKind(point.UtcTime!.Value,DateTimeKind.Unspecified))-windowStart,
                            DrawingCoordinateKind.LogicalIndex => (double)point.XValue!.Value-windowStart,
                            _ => (double)point.XValue!.Value
                        };
                        projected.Add(new(x,point.YValue));
                    }
                    if(world is {Domain:GroupCoordinateDomain.DataTimePriceLinear} && projected.Any(p=>!world.TryData(barTimes,p.BarIndex+windowStart,p.Price,out _,out _)))
                        return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[]{new ChartSpecUnsupportedItem(d.ObjectId.ToString(),"Drawing",UnsupportedDrawingCoordinateReason,"Group is outside its chronological axis.")});
                    drawings.Add(new(AiChartDrawingKind.Declaration,projected,Declaration:declaration,UserPaint:d.UserPaint,GroupWorld:world));continue;
                }
                if (!TryMapDrawingKind(d.TypeName, out AiChartDrawingKind kind))
                {
                    var item = new ChartSpecUnsupportedItem(d.ObjectId.ToString(), "Drawing", UnsupportedDrawingKindReason, $"Drawing '{d.TypeName}' cannot be projected to headless AiChartDrawing.");
                    if (mode == ChartSpecProjectionMode.Strict)
                    {
                        return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[] { item });
                    }

                    omitted.Add(item);
                    continue;
                }

                bool normalizedGroup=world?.Domain==GroupCoordinateDomain.NormalizedScreenOverlay && d.CoordinateKind==DrawingCoordinateKind.ViewportNormalized;
                if ((!normalizedGroup && d.CoordinateKind != DrawingCoordinateKind.UtcTime) || d.Panel.Kind != PanelKind.Main)
                {
                    var item = new ChartSpecUnsupportedItem(d.ObjectId.ToString(), "Drawing", UnsupportedDrawingCoordinateReason, $"Drawing '{d.ObjectId}' requires Main panel + UtcTime coordinates.");
                    if (mode == ChartSpecProjectionMode.Strict)
                    {
                        return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[] { item });
                    }

                    omitted.Add(item);
                    continue;
                }

                var points = new List<AiChartDrawingPoint>(d.Points.Count);
                for (int p = 0; p < d.Points.Count; p++)
                {
                    DrawingStoredPoint pt = d.Points[p];
                    if(normalizedGroup){points.Add(new AiChartDrawingPoint((double)pt.XValue!.Value,pt.YValue));continue;}
                    DateTime time = DateTime.SpecifyKind(pt.UtcTime!.Value, DateTimeKind.Unspecified);
                    double barPos = AiChartTimeAxis.BarPosition(barTimes, time) - windowStart;
                    if(world is {Domain:GroupCoordinateDomain.DataTimePriceLinear} && !world.TryData(barTimes,barPos+windowStart,pt.YValue,out _,out _))
                        return ChartSpecProjectionResult<ChartSpecImageProjection>.Failure(new[]{new ChartSpecUnsupportedItem(d.ObjectId.ToString(),"Drawing",UnsupportedDrawingCoordinateReason,"Group is outside its chronological axis.")});
                    points.Add(new AiChartDrawingPoint(barPos, pt.YValue));
                }

                drawings.Add(new AiChartDrawing(kind, points, d.Extend, d.ChannelMode,UserPaint:world is null?null:d.UserPaint,GroupWorld:world));
            }
        }

        ChartBackgroundSpec bgSpec = ChartBackgroundSpec.Default;
        if (spec.Appearance.Background is not null)
        {
            ChartBackgroundSpec.TryParse(spec.Appearance.Background, out bgSpec);
        }

        var layoutOptions = new AiChartLayoutOptions(
            Preset: spec.Appearance.Preset,
            SeriesType: seriesType,
            Normalization: spec.Appearance.Normalization,
            MinBarsToRender: spec.Appearance.MinBarsToRender ?? AiChartLayoutOptions.DefaultMinBarsToRender,
            RequestedBarCount: spec.Range.Kind == ChartRangeKind.CausalWindow ? spec.Range.CausalWindow?.BarCount : drawnCandles.Count,
            Baseline: spec.Appearance.Baseline,
            Minimal: spec.Appearance.Minimal,
            YAxisScaleMode: spec.Appearance.YAxisScaleMode,
            CompactVerticalPaddingPercent: spec.Appearance.CompactVerticalPaddingPercent ?? AiChartLayoutOptions.DefaultCompactVerticalPaddingPercent,
            IncludeHeader: spec.Appearance.IncludeHeader);

        DateTime lastBarUtc = DateTime.SpecifyKind(drawnCandles[^1].Timestamp, DateTimeKind.Utc);
        var header = spec.Appearance.IncludeHeader
            ? new AiChartHeaderMetadata(
                Symbol: spec.Symbol,
                Timeframe: spec.TimeFrame.ToString(),
                DataAsOf: lastBarUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : null;

        var request = new AiChartImageRequest(
            Candles: drawnCandles,
            WidthPx: spec.Appearance.WidthPx,
            HeightPx: spec.Appearance.HeightPx,
            Background: bgSpec.ToAiChartBackground(),
            IncludeVolume: spec.Appearance.IncludeVolume,
            Overlays: overlays,
            Oscillators: oscillators,
            Markers: null,
            Drawings: drawings,
            PriceScale: spec.PriceScale,
            HeaderMetadata: header,
            LayoutOptions: layoutOptions);

        string styleHash = WorkspaceChartSpecAdapter.ComputeSpecStyleHash(snapshot, spec.Appearance, spec.Indicators, spec.Range, spec.ChartType);
        var projection = new ChartSpecImageProjection(request, bgSpec, styleHash, lastBarUtc, drawnCandles.Count);
        return ChartSpecProjectionResult<ChartSpecImageProjection>.Success(projection, omitted);
    }

    private static bool TryMapSeriesType(ChartType chartType, AiChartPrimarySeriesType requestedSeriesType, out AiChartPrimarySeriesType resolved)
    {
        switch (chartType)
        {
            case ChartType.Candlestick:
                resolved = requestedSeriesType;
                return true;
            case ChartType.Line:
                resolved = AiChartPrimarySeriesType.CloseLine;
                return true;
            case ChartType.Area:
                resolved = AiChartPrimarySeriesType.CloseArea;
                return true;
            case ChartType.Invisible:
                resolved = AiChartPrimarySeriesType.None;
                return true;
            default:
                resolved = AiChartPrimarySeriesType.Candlestick;
                return false;
        }
    }

    private static bool TryMapDrawingKind(string typeName, out AiChartDrawingKind kind)
    {
        switch (typeName)
        {
            case DrawingValueCatalog.HorizontalLineName:
            case "HorizontalLineObject":
                kind = AiChartDrawingKind.HorizontalLine;
                return true;
            case DrawingValueCatalog.VerticalLineName:
            case "VerticalLineObject":
                kind = AiChartDrawingKind.VerticalLine;
                return true;
            case DrawingValueCatalog.TrendLineName:
            case "TrendLineObject":
                kind = AiChartDrawingKind.TrendLine;
                return true;
            case DrawingValueCatalog.RayName:
            case "RayObject":
                kind = AiChartDrawingKind.Ray;
                return true;
            case DrawingValueCatalog.ParallelChannelName:
            case "ParallelChannelObject":
                kind = AiChartDrawingKind.ParallelChannel;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static (List<CandleData> Scope, int WindowStart, int WindowCount) SliceWindow(IReadOnlyList<CandleData> candles, ChartRangeSpec range)
    {
        var scope = new List<CandleData>(candles.Count);
        if (range.Kind == ChartRangeKind.CausalWindow && range.CausalWindow is not null)
        {
            DateOnly? endDate = range.CausalWindow.EndDate;
            for (int i = 0; i < candles.Count; i++)
            {
                CandleData bar = candles[i];
                if (endDate is { } ed && DateOnly.FromDateTime(bar.Timestamp) > ed)
                {
                    continue;
                }

                scope.Add(bar);
            }

            if (scope.Count == 0)
            {
                return (scope, 0, 0);
            }

            int count = Math.Min(range.CausalWindow.BarCount, scope.Count);
            int start = scope.Count - count;
            return (scope, start, count);
        }

        if (range.Kind == ChartRangeKind.VisibleViewport && range.VisibleViewport is not null)
        {
            DateTime startUtc = range.VisibleViewport.StartUtc;
            DateTime endUtc = range.VisibleViewport.EndUtc;
            int firstIdx = -1;
            int lastIdx = -1;

            for (int i = 0; i < candles.Count; i++)
            {
                CandleData bar = candles[i];
                DateTime tsUtc = bar.Timestamp.Kind == DateTimeKind.Utc
                    ? bar.Timestamp
                    : DateTime.SpecifyKind(bar.Timestamp, DateTimeKind.Utc);
                if (tsUtc <= endUtc)
                {
                    scope.Add(bar);
                    if (tsUtc >= startUtc)
                    {
                        if (firstIdx < 0)
                        {
                            firstIdx = scope.Count - 1;
                        }

                        lastIdx = scope.Count - 1;
                    }
                }
            }

            if (firstIdx < 0 || lastIdx < firstIdx)
            {
                return (scope, 0, 0);
            }

            return (scope, firstIdx, lastIdx - firstIdx + 1);
        }

        return (scope, 0, 0);
    }
}

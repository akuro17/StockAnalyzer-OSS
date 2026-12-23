using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Avalonia.Services.Export;

internal readonly record struct ExportViewport(ChartDataSnapshot Snapshot, long Revision,
    double Start, double End, Rect VolumeBounds);

internal sealed class ExportConversionException(string reason) : InvalidOperationException(
    LocalizationManager.Instance.Get("Dialog_ExportChartImage_Conversion_" + reason));

/// <summary>Dialog-local source identity. No price or candle on the displayed chart is changed.</summary>
public sealed class SingleChartExportSource
{
    internal ChartViewModel Owner { get; }
    internal ChartDataSnapshot Snapshot { get; }
    internal SingleChartSceneBuilder Builder { get; }
    internal ExportViewport Viewport { get; }
    internal ReverseWatchCurveData? Reverse { get; }
    internal IReadOnlyList<CoreCandleData> Raw { get; }
    internal bool Comparison { get; }
    internal ChartLayoutContext Layout { get; }
    private readonly long _revision, _objects, _layers;
    private readonly string _symbol;
    private readonly TimeframeType _timeframe;
    private readonly ChartDataSnapshot? _liveSnapshot;

    internal SingleChartExportSource(ChartViewModel vm, ChartDataSnapshot snapshot,
        ChartLayoutContext layout, SingleChartSceneBuilder builder)
    {
        Owner = vm;
        Snapshot = snapshot;
        Builder = builder;
        Layout = layout;
        Raw = vm.Candles;
        Viewport = vm.ExportViewport;
        Reverse = vm.CurrentReverseWatchData;
        Comparison = vm.IsSameAxisComparisonEnabled || snapshot.SameAxisComparison != null;
        _liveSnapshot = vm.CurrentSnapshot;
        _revision = vm.DataRevision;
        _objects = vm.ObjectManager.Revision;
        _layers = vm.LayerService.Revision;
        _symbol = vm.Symbol;
        _timeframe = vm.SelectedTimeFrame;
    }

    internal bool IsCurrent =>
        Owner.DataRevision == _revision && ReferenceEquals(Raw, Owner.Candles) &&
        Owner.Symbol == _symbol && Owner.SelectedTimeFrame == _timeframe &&
        Owner.ChartType == Snapshot.ChartType && ReferenceEquals(Owner.CurrentSnapshot, _liveSnapshot) &&
        Owner.ObjectManager.Revision == _objects && Owner.LayerService.Revision == _layers &&
        Owner.ExportViewport == Viewport && Snapshot.TypedExportGeneration?.Lifetime.IsCancellationRequested != true &&
        Snapshot.TypedExportGeneration?.CanPublish?.Invoke() != false;

    internal void Validate()
    {
        if (!IsCurrent) throw new ExportConversionException("Stale");
        if (Comparison) throw new ExportConversionException("Comparison");
        if (Snapshot.ChartType.IsIndexBased() || Snapshot.ChartType == ChartType.ReverseWatch)
        {
            if (Viewport.Revision != _revision || !ReferenceEquals(Viewport.Snapshot, Snapshot))
                throw new ExportConversionException("Range");
        }
    }

    internal static (int Start, int End) ResolveRange(ChartDataSnapshot snapshot,
        IReadOnlyList<CoreCandleData> raw, ExportViewport viewport, ReverseWatchCurveData? reverse,
        CancellationToken token)
    {
        static ExportConversionException Ambiguous() => new("Range");
        if (raw.Count == 0 || snapshot.Candles.Count == 0) throw Ambiguous();
        for (int i = 1; i < raw.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (raw[i].Timestamp <= raw[i - 1].Timestamp) throw Ambiguous();
        }

        int Locate(DateTime time, bool day = false)
        {
            int lo = 0, hi = raw.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                var date = raw[mid].Timestamp;
                if ((day ? date.Date : date) < time) lo = mid + 1;
                else hi = mid;
            }
            if (lo == raw.Count || (day ? raw[lo].Timestamp.Date : raw[lo].Timestamp) != time ||
                (day && lo + 1 < raw.Count && raw[lo + 1].Timestamp.Date == time)) throw Ambiguous();
            return lo;
        }

        int first = -1, last = -1, previousStart = -1;
        void Include(int start, int end)
        {
            if (start < 0 || end < start || end >= raw.Count || start < previousStart || end < last)
                throw Ambiguous();
            if (first < 0) first = start;
            previousStart = start;
            last = end;
        }

        if (snapshot.ChartType == ChartType.ReverseWatch)
        {
            if (reverse == null) throw Ambiguous();
            var bounds = viewport.VolumeBounds;
            bool gap = false;
            foreach (var point in reverse.Points)
            {
                token.ThrowIfCancellationRequested();
                if (bounds != default && (point.VolumeAverage < (decimal)bounds.Left ||
                    point.VolumeAverage > (decimal)bounds.Right || point.PriceAverage < (decimal)bounds.Top ||
                    point.PriceAverage > (decimal)bounds.Bottom))
                {
                    if (first >= 0) gap = true;
                    continue;
                }
                int slot = Locate(point.Date.Date, true);
                if (gap || slot <= last) throw Ambiguous();
                Include(slot, slot);
            }
        }
        else if (snapshot.ChartType.IsIndexBased())
        {
            if (snapshot.TypedExportGeneration is not { } generation ||
                generation.Spec.ChartType != snapshot.ChartType || generation.SourceCount != raw.Count ||
                !generation.Source.SequenceEqual(raw) || !double.IsFinite(viewport.Start) ||
                !double.IsFinite(viewport.End)) throw Ambiguous();
            var blocks = snapshot.ChartType == ChartType.ThreeLineBreak
                ? ThreeLineBreakConverter.Convert(raw, generation.Spec.LineCount!.Value,
                    generation.Spec.Tolerance!.Value, generation.Spec.MinimumMove!.Value) : default;
            for (int i = 0; i < snapshot.Candles.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                int slot = checked(snapshot.StartIndex + i);
                int x = snapshot.ChartType == ChartType.Kagi
                    ? snapshot.KagiColumnMap?[i] ?? throw Ambiguous() : slot;
                if (x < viewport.Start || x > viewport.End) continue;
                var bar = snapshot.Candles[i];
                if (snapshot.ChartType == ChartType.Renko)
                {
                    if (generation.Adapter is not { } adapter || slot >= adapter.OriginalRanges.Length ||
                        adapter.Timestamps.Span[slot] != bar.Timestamp) throw Ambiguous();
                    var range = adapter.OriginalRanges.Span[slot];
                    int end = Locate(bar.Timestamp);
                    // Renko AddBrick stores the inclusive end in its second field. Validate
                    // against the dated bar instead of treating another adapter's length as an end.
                    if (range.Length != end && (long)range.Start + range.Length - 1 != end) throw Ambiguous();
                    Include(range.Start, end);
                }
                else if (snapshot.ChartType == ChartType.ThreeLineBreak)
                {
                    if (slot >= blocks.Length) throw Ambiguous();
                    var b = blocks[slot];
                    if (bar.Timestamp != b.EndDate || bar.Open != b.OpenPrice || bar.High != b.High ||
                        bar.Low != b.Low || bar.Close != b.ClosePrice) throw Ambiguous();
                    Include(Locate(b.StartDate), Locate(b.EndDate));
                }
                else
                {
                    if (snapshot.ElementDates is not { } dates || slot >= dates.Count) throw Ambiguous();
                    Include(Locate(dates[slot].Start), Locate(dates[slot].End));
                }
            }
        }
        else
        {
            int start = Locate(snapshot.Candles[0].Timestamp);
            if (snapshot.Candles.Count > raw.Count - start) throw Ambiguous();
            for (int i = 0; i < snapshot.Candles.Count; i++)
                if (snapshot.Candles[i].Timestamp != raw[start + i].Timestamp) throw Ambiguous();
            Include(start, start + snapshot.Candles.Count - 1);
        }
        if (first < 0) throw Ambiguous();
        if (last < 1) throw new ExportConversionException("History");
        return (first, last);
    }
}

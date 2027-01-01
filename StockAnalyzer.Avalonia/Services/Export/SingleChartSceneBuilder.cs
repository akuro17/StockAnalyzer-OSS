using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Strategies;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Utilities;
using StockAnalyzer.ZeroAllocation;

namespace StockAnalyzer.Avalonia.Services.Export;

/// <summary>A converted scene owns its drawing copies and budget through the last renderer.</summary>
internal sealed record SingleChartScene(ExportChartTypeContext Chart, ExportDrawingProjection Drawings,
    DateTime Start, DateTime End, string Notice, IDisposable Reservation, ReverseWatchCurveData? Reverse) : IDisposable
{
    private int _references = 1;
    internal SemaphoreSlim RenderGate { get; } = new(1, 1);

    internal SingleChartScene Retain()
    {
        Interlocked.Increment(ref _references);
        return this;
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _references) != 0) return;
        RenderGate.Dispose();
        try { Drawings.Dispose(); }
        finally { Reservation.Dispose(); }
    }
}

internal sealed class SingleChartSceneBuilder(IChartStrategyFactory strategies, IAnalysisPipelineService analysis,
    IResourceBudgetCoordinator budget, IReadOnlyStockAnalyzerGateway gateway, IDataService dataService,
    ITimeFrameManager? timeFrameManager = null)
{
    private sealed record Inputs(ChartType Type, string Symbol, TimeFrame Frame, ChartStrategyParameters? Strategy,
        int LineCount, decimal MinimumMove, int Period, bool MaBased, bool LogVolume, int PointCount,
        string[] Targets, ComparisonMode Mode, int ZPeriod, IReadOnlyList<CoreIndicatorSettings> Indicators,
        IReadOnlyList<CoreCandleData>? Extended, int Warmup, bool ShowPanels, bool ShowMain, bool Waves,
        bool CanProveDaily, bool CanProveFull, SymbolLookupSnapshot? LookupSnapshot);

    internal async Task<SingleChartScene> PrepareAsync(SingleChartExportSource source, ChartType type,
        CancellationToken token)
    {
        source.Validate();
        var vm = source.Owner;
        var original = source.Snapshot;
        if (!Enum.IsDefined(type)) throw new ExportConversionException("Unavailable");

        var settings = vm.Indicators.Select(i => i.Snapshot()).ToArray();
        var enabled = settings.Where(i => i.IsEnabled).ToArray();
        var supports = ChartTypeCapabilitiesRegistry.Get(type).SupportsIndicators;
        var eligible = supports ? ChartViewModel.ApplyDynamicUniverseGroupId(
            ChartViewModel.ApplyChartTypeTimeframePolicy(settings, type, out _), vm.ExportUniverseGroup)
            : Array.Empty<CoreIndicatorSettings>();
        var coreFrame = vm.SelectedTimeFrame.ToCoreTimeFrame();
        bool timeBased = type.IsTimeBased();
        var input = new Inputs(type, vm.Symbol, coreFrame,
            type is ChartType.Renko or ChartType.Kagi or ChartType.PointAndFigure
                ? ChartParameterBuilder.Build(type, vm) : null,
            vm.ThreeLineBreakLineCount, vm.ThreeLineBreakMinMove, vm.ReverseWatchPeriod, vm.ReverseWatchIsMaBased,
            vm.ReverseWatchIsLogScaleVolume, vm.ReverseWatchDataCount, vm.ComparisonTargets.ToArray(),
            vm.ComparisonMode, vm.ComparisonZScorePeriod, eligible, vm.ExportLookback, vm.ExportLookbackCount,
            supports && vm.IsSubWindowVisible, vm.IsMainWindowVisible, type switch
            {
                ChartType.Renko => vm.RenkoShowMultiWavePatterns || vm.RenkoShowGhostProjections,
                ChartType.PointAndFigure => vm.PnfShowMultiWavePatterns || vm.PnfShowGhostProjections,
                ChartType.Kagi => vm.KagiShowMultiWavePatterns || vm.KagiShowGhostProjections,
                ChartType.ThreeLineBreak => vm.TlbShowMultiWavePatterns || vm.TlbShowGhostProjections,
                _ => false
            },
            timeBased && coreFrame == TimeFrame.D1 && vm.HasCanonicalDailyProof(source.Raw),
            timeBased && vm.HasFullHistoryProof(source.Raw, coreFrame),
            vm.CurrentLookupSnapshot);
        var old = source.Layout;
        var layout = ChartLayoutService.CreateLayout(old.TotalBounds, type, eligible, input.ShowPanels, input.ShowMain,
            old.MarginTop, old.MarginBottom, old.MarginRight, old.MarginLeft);
        var profile = ChartTypeProfileRegistry.Get(type);
        if (profile.Type != type) throw new ExportConversionException("Range");

        // Bound the raw copy, converted OHLCV, range maps and aligned indicator data separately
        // from the existing image surface reservation.
        long rows = checked((long)source.Raw.Count + input.Warmup);
        long slots = type.IsIndexBased() ? ChartSeriesCalculationService.MaxGeneratedElements : rows;
        long bytes = checked(rows * (Unsafe.SizeOf<CandleData>() + IntPtr.Size +
            (long)enabled.Length * Unsafe.SizeOf<decimal?>()) +
            slots * (Unsafe.SizeOf<CandleData>() + Unsafe.SizeOf<ElementDates>() +
                     Unsafe.SizeOf<OriginalIndexRange>() + 3L * IntPtr.Size));
        if (bytes <= 0 || !budget.TryAcquire(bytes, out var lease) || lease == null)
            throw new ExportConversionException("Budget");
        ExportDrawingProjection? drawings = null;
        try
        {
            var prepared = await Task.Run(async () =>
            {
                var (start, end) = SingleChartExportSource.ResolveRange(original, source.Raw,
                    source.Viewport, source.Reverse, token);
                var raw = source.Raw.Take(end + 1).ToArray();
                if (raw.Length != end + 1 || !raw.SequenceEqual(source.Raw.Take(end + 1)))
                    throw new ExportConversionException("Stale");
                var result = await BuildAsync(input, raw, start, layout, original.PriceScale, token).ConfigureAwait(false);
                return (Scene: result, Start: raw[start].Timestamp, End: raw[end].Timestamp);
            }, token);
            token.ThrowIfCancellationRequested();
            source.Validate();
            var scene = prepared.Scene;
            var snapshot = scene.Snapshot;
            var transform = ChartExportTransformHelper.CreateExportTransform(layout, snapshot, type,
                snapshot.AllCandles, input.ShowPanels, input.ShowMain, snapshot.PriceScale, scene.Reverse);
            var colors = new SeriesColorIndex();
            if (scene.Comparison != null)
                foreach (var symbol in scene.Comparison.Series.Keys.OrderBy(s => s)) colors.GetOrAdd(symbol);
            var target = new ExportChartTypeContext.TargetSettings(vm, type, scene.Size,
                snapshot.KagiColumnMap?.FirstOrDefault(), input.ShowPanels, colors);
            var config = profile.CreateRenderConfig(target, snapshot.Candles[^1].Close,
                snapshot.StartIndex, snapshot.VisibleCandleCount, default, transform, 1.0, scene.Reverse, scene.Comparison);
            if (config.ChartType != type || snapshot.ChartType != type || transform.Metadata.BaseChartType != type)
                throw new ExportConversionException("Range");
            var chart = new ExportChartTypeContext(type, snapshot, layout, transform, profile.CreateRenderer, config);
            var exclusions = new List<string>();
            foreach (var item in enabled)
            {
                string? reason = !supports ? "Indicator" :
                    !scene.Results.TryGetValue(item.Id, out var result) || !result.IsSuccessful
                        ? FailureReason(item.TypeEnum, scene.DailyProof, scene.FullProof) : null;
                if (reason != null) exclusions.Add(Exclusion(item.DisplayName ?? item.Id, reason));
            }
            var calculation = new DrawingCalculationContext(snapshot.AllCandles, scene.Results, eligible, input.Symbol);
            drawings = ExportDrawingProjection.Create(source, chart, scene.Reverse, calculation, exclusions);
            await drawings.PreparePinnedAsync(source, calculation, exclusions, token);
            token.ThrowIfCancellationRequested();
            source.Validate();
            return new(chart, drawings, prepared.Start, prepared.End, string.Join(Environment.NewLine, exclusions), lease, scene.Reverse);
        }
        catch
        {
            drawings?.Dispose();
            lease.Dispose();
            throw;
        }
    }

    internal static string Exclusion(string name, string key) =>
        $"{name} — {LocalizationManager.Instance.Get("Dialog_ExportChartImage_Conversion_" + key)}";

    internal enum ProofStatus { Absent, Ineligible, Pending, Proven, Mismatch, LoadFailed, VerificationFailed }

    internal static string FailureReason(IndicatorType? type, ProofStatus daily, ProofStatus full)
    {
        if (type is null || !IndicatorTimeframePolicy.RequiresCanonicalDaily(type.Value)) daily = ProofStatus.Absent;
        if (!ScreenerHistoryRequirements.NeedsVerifiedHistory(type)) full = ProofStatus.Absent;
        if (daily == ProofStatus.LoadFailed || full == ProofStatus.LoadFailed) return "ProofLoadFailed";
        if (daily == ProofStatus.Mismatch || full == ProofStatus.Mismatch) return "ProofMismatch";
        if (daily == ProofStatus.VerificationFailed || full == ProofStatus.VerificationFailed) return "ProofVerificationFailed";
        if (daily == ProofStatus.Ineligible || full == ProofStatus.Ineligible) return "ProofUnavailable";
        return "Unavailable";
    }

    private sealed record Data(ChartDataSnapshot Snapshot, decimal? Size, ReverseWatchCurveData? Reverse,
        ComparisonAlignedData? Comparison, IReadOnlyDictionary<string, IIndicatorResult> Results,
        ProofStatus DailyProof, ProofStatus FullProof);

    private async Task<Data> BuildAsync(Inputs input, CoreCandleData[] raw, int start, ChartLayoutContext layout,
        PriceScaleType scale, CancellationToken token)
    {
        int count = raw.Length - start;
        var type = input.Type;
        var bars = new List<CoreCandleData>();
        List<int>? columns = null;
        IReadOnlyList<ElementDates>? dates = null;
        decimal? size = null, min = null, max = null;
        ReverseWatchCurveData? reverse = null;
        ComparisonAlignedData? comparison = null;
        Dictionary<string, decimal?[]>? values = null;
        Dictionary<string, string>? labels = null;
        var calculator = ChartTypeProfileRegistry.Get(type).PriceRangeCalculator;
        token.ThrowIfCancellationRequested();
        switch (type)
        {
            case ChartType.HeikinAshi:
                HeikinAshiConverter.Convert(raw, bars);
                if (bars.Count != raw.Length || bars.Where((c, i) => c.Timestamp != raw[i].Timestamp).Any())
                    throw new ExportConversionException("Range");
                break;
            case ChartType.Renko:
            case ChartType.PointAndFigure:
            case ChartType.Kagi:
                var strategy = strategies.GetStrategy(type);
                if (strategy?.TargetType != type) throw new ExportConversionException("Unavailable");
                try { ChartSeriesCalculationService.ValidateExportSize(raw, input.Strategy!); }
                catch (Exception error) when (error is InvalidOperationException or ArithmeticException or ArgumentOutOfRangeException)
                {
                    throw new ExportConversionException("Budget");
                }
                token.ThrowIfCancellationRequested();
                var result = strategy.Calculate(raw, input.Strategy!);
                if (result?.Adapter is not ChartSegmentAdapter adapter || adapter.Count == 0 ||
                    result.EffectiveSize <= 0) throw new ExportConversionException("History");
                if (adapter.Count > ChartSeriesCalculationService.MaxGeneratedElements)
                    throw new ExportConversionException("Budget");
                size = result.EffectiveSize;
                if (type == ChartType.PointAndFigure) calculator = PnfProfile.GetPriceRangeCalculator(size.Value);
                for (int i = 0; i < adapter.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    bars.Add(new(adapter.Timestamps.Span[i], adapter.Opens.Span[i], adapter.Highs.Span[i],
                        adapter.Lows.Span[i], adapter.Closes.Span[i], adapter.Volumes.Span[i]));
                }
                if (adapter.ElementDates.Length == bars.Count) dates = adapter.ElementDates.ToArray();
                break;
            case ChartType.ThreeLineBreak:
                var blocks = new List<ThreeLineBreakBlock>();
                ThreeLineBreakConverter.ConvertToCoreCandleData(raw, bars, blocks, input.LineCount, input.MinimumMove);
                dates = blocks.Select(b => new ElementDates(b.StartDate, b.EndDate)).ToArray();
                break;
            case ChartType.ReverseWatch:
                if (raw.Length < input.Period) throw new ExportConversionException("History");
                reverse = analysis.CalculateReverseWatch(raw, input.Period, input.Symbol, input.MaBased,
                    input.LogVolume, Math.Min(count, input.PointCount));
                if (reverse == null || reverse.Points.Count == 0) throw new ExportConversionException("History");
                min = reverse.Bounds.MinPrice;
                max = reverse.Bounds.MaxPrice;
                bars.AddRange(raw);
                break;
            case ChartType.RelativePerformance:
                if (input.Targets.Length == 0) throw new ExportConversionException("Targets");
                var prefix = raw.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
                comparison = await ChartBatchExportService.AlignExportComparisonAsync(budget,
                    new CoreChartBatchCandleLoader(gateway), input.Symbol, prefix, input.Targets, input.Frame, token);
                if (comparison.PrimarySymbol != input.Symbol || comparison.Timestamps.Length != raw.Length ||
                    !comparison.Timestamps.SequenceEqual(raw.Select(c => c.Timestamp)) ||
                    comparison.Series.Values.Any(v => v.Length != raw.Length)) throw new ExportConversionException("Targets");
                var series = ComparisonSeriesCalculator.Calculate(comparison, start, count, input.Mode, input.ZPeriod);
                calculator = new ComparisonPriceRangeCalculator(comparison, start, input.Mode, input.ZPeriod);
                values = new();
                labels = new();
                foreach (var (symbol, line) in series.Series)
                {
                    values[symbol] = line.Values;
                    if (line.Values.LastOrDefault(v => v.HasValue) is not { } last) continue;
                    labels[symbol] = DisplayFormat.ComparisonValue(input.Mode, last);
                    if (symbol == input.Symbol && input.Mode is ComparisonMode.Ratio or ComparisonMode.Spread) continue;
                    foreach (var v in line.Values)
                    {
                        if (!v.HasValue) continue;
                        if (!min.HasValue || v < min) min = v;
                        if (!max.HasValue || v > max) max = v;
                    }
                }
                if (!labels.Keys.Any(s => !SymbolHelper.IsSameSymbol(s, input.Symbol)))
                    throw new ExportConversionException("Targets");
                bars.AddRange(raw);
                break;
            default:
                bars.AddRange(raw);
                break;
        }
        token.ThrowIfCancellationRequested();
        if (type.IsIndexBased())
        {
            var first = raw[start].Timestamp;
            start = bars.FindIndex(c => c.Timestamp >= first);
            if (start < 0) throw new ExportConversionException("History");
            count = bars.Count - start;
            if (type == ChartType.Kagi)
            {
                columns = new();
                KagiColumns.BuildColumnMap(bars, 0, columns);
                columns = columns.GetRange(start, count);
            }
        }
        if (scale == PriceScaleType.Log)
        {
            bool invalid = comparison != null ? min is null or <= 0m :
                reverse != null ? reverse.Points.Any(p => p.PriceAverage <= 0m) :
                bars.Skip(start).Any(b => b.Low <= 0m);
            if (invalid) throw new ExportConversionException("Scale");
        }
        IReadOnlyList<MultiWaveSignal>? waves = null;
        if (input.Waves)
        {
            var engine = new MultiWavePatternEngine();
            foreach (var bar in bars)
            {
                token.ThrowIfCancellationRequested();
                engine.ProcessNextBlock(bar);
            }
            waves = engine.Signals.ToArray();
        }
        var (indicators, dailyProof, fullProof) = await IndicatorsAsync(input, raw, token);
        var snapshot = new ChartDataSnapshot(candles: bars, symbol: input.Symbol, timeframe: input.Frame.ToString(),
            indicatorResults: indicators, indicatorSettings: input.Indicators, startIndex: start, count: count,
            multiWaveSignals: waves,
            paddingTopPx: ChartDataCoordinator.StandardPricePaddingPx, paddingBottomPx: ChartDataCoordinator.StandardPricePaddingPx,
            chartHeightPx: (decimal)layout.ChartArea.Height, minBrickSize: size ?? 0m, maxBrickSize: size ?? 0m,
            allPnfCandles: bars, chartType: type, threeLineBreakCount: type == ChartType.ThreeLineBreak ? input.LineCount : null,
            priceRangeCalculator: calculator, renderingMetadata: labels, comparisonSeries: values, overrideMinPrice: min,
            overrideMaxPrice: max, visibleCandleCount: count, kagiColumnMap: columns, priceScale: scale, elementDates: dates)
        { UseExportColumnBounds = type == ChartType.Kagi };
        if (snapshot.Candles.Count == 0) throw new ExportConversionException("History");
        return new(snapshot, size, reverse, comparison, indicators, dailyProof, fullProof);
    }

    private async Task<(Dictionary<string, IIndicatorResult>, ProofStatus, ProofStatus)> IndicatorsAsync(Inputs input,
        CoreCandleData[] raw, CancellationToken token)
    {
        if (!input.Indicators.Any(i => i.IsEnabled)) return (new(), ProofStatus.Absent, ProofStatus.Absent);
        var calculation = raw;
        if (input.Warmup > 0)
        {
            if (input.Extended == null || !input.Extended.Skip(input.Warmup).Take(raw.Length).SequenceEqual(raw))
                throw new ExportConversionException("History");
            calculation = input.Extended.Take(checked(input.Warmup + raw.Length)).ToArray();
        }
        var secondary = new Dictionary<string, IReadOnlyList<CoreCandleData?>>(StringComparer.OrdinalIgnoreCase);
        var daily = new Dictionary<string, IReadOnlyList<CoreCandleData>>(StringComparer.OrdinalIgnoreCase);
        var symbols = ChartViewModel.ExportComparisonSymbols(input.Indicators);
        var external = symbols.Where(s => !SymbolHelper.IsSameSymbol(s, input.Symbol))
            .Take(StockAnalyzer.Core.Models.Watchlist.WatchlistConstants.MaxRelativePerformanceTargets).ToArray();
        foreach (var symbol in symbols.Where(s => SymbolHelper.IsSameSymbol(s, input.Symbol)))
        {
            secondary[symbol] = secondary[input.Symbol] = calculation.Select(c => (CoreCandleData?)c).ToArray();
            daily[symbol] = daily[input.Symbol] = calculation;
        }
        if (external.Length > 0)
        {
            var loaded = await ScreenerSecondaryCandles.LoadForSpellingsAsync(dataService, external, input.Frame, 0, token);
            var mtf = input.Indicators.Any(i => i.IsEnabled && i.Timeframe != IndicatorTimeframe.SameAsChart)
                ? await ScreenerSecondaryCandles.LoadForSpellingsAsync(dataService, external, TimeFrame.D1, 0, token)
                : null;
            foreach (var symbol in external)
            {
                if (loaded.Get(symbol) is { } bars)
                    secondary[symbol] = bars.Where(c => c == null || c.Timestamp <= raw[^1].Timestamp).ToArray();
                if (mtf?.Get(symbol) is { } history)
                    daily[symbol] = history.OfType<CoreCandleData>().Where(c => c.Timestamp <= raw[^1].Timestamp).ToArray();
            }
        }
        token.ThrowIfCancellationRequested();
        IReadOnlyList<CoreCandleData> calculationInput = calculation;
        ProofStatus Initial(bool requested, bool canProve) => !requested ? ProofStatus.Absent :
            canProve && calculation.Length > 0 && !string.IsNullOrEmpty(input.Symbol) ? ProofStatus.Pending : ProofStatus.Ineligible;
        var dailyProof = Initial(input.Indicators.Any(i => i.IsEnabled && i.TypeEnum is { } t && IndicatorTimeframePolicy.RequiresCanonicalDaily(t)), input.CanProveDaily);
        var fullProof = Initial(input.Indicators.Any(i => i.IsEnabled && ScreenerHistoryRequirements.NeedsVerifiedHistory(i.TypeEnum)), input.CanProveFull);
        if (dailyProof == ProofStatus.Pending || fullProof == ProofStatus.Pending)
        {
            var failure = ProofStatus.LoadFailed;
            try
            {
                using IDisposable? scopeGuard = input.LookupSnapshot is not null
                    ? SymbolLookupSnapshotScope.Enter(input.LookupSnapshot)
                    : null;
                var history = timeFrameManager is not null
                    ? await timeFrameManager.GetCandlesAsync(input.Symbol, input.Frame, 0, token).ConfigureAwait(false)
                    : await dataService.LoadCandlesAsync(input.Symbol, input.Frame, 0).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                DateTime cutoff = calculation[^1].Timestamp;
                var full = history.Where(c => c.Timestamp <= cutoff)
                    .Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
                failure = ProofStatus.VerificationFailed;
                if (dailyProof == ProofStatus.Pending)
                {
                    calculationInput = CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(calculationInput, full, input.Frame);
                    dailyProof = calculationInput is CanonicalDailyIndicatorInput<CoreCandleData> ? ProofStatus.Proven : ProofStatus.Mismatch;
                }
                if (fullProof == ProofStatus.Pending)
                {
                    calculationInput = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(
                        calculationInput, full, (object?)timeFrameManager ?? dataService, input.Symbol, input.Frame, null);
                    fullProof = calculationInput is FullHistoryIndicatorInput<CoreCandleData> ? ProofStatus.Proven : ProofStatus.Mismatch;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch
            {
                if (dailyProof == ProofStatus.Pending) dailyProof = failure;
                if (fullProof == ProofStatus.Pending) fullProof = failure;
            }
        }
        var results = analysis is ICrossTickerTimeFrameCalculation cross
            ? await cross.CalculateIndicatorsAsync(calculationInput, input.Indicators, secondary, daily, input.Frame, null, token)
            : analysis is ITimeFrameAwareIndicatorCalculation framed
                ? await framed.CalculateIndicatorsAsync(calculationInput, input.Indicators, secondary, input.Frame, token)
                : await analysis.CalculateIndicatorsAsync(calculationInput, input.Indicators, secondary);
        if (input.Warmup == 0) return (new(results), dailyProof, fullProof);
        var trimmed = new Dictionary<string, IIndicatorResult>();
        foreach (var (id, result) in results)
            trimmed[id] = new SlicedIndicatorResult(result, input.Warmup,
                ExtendedLookbackHelper.CalculateRetainedCount(result, raw.Length, calculation.Length));
        return (trimmed, dailyProof, fullProof);
    }
}

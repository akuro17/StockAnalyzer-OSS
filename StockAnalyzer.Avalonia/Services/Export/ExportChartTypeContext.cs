using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.Services.Export;

public sealed record ExportChartTypeContext(ChartType Type, ChartDataSnapshot Snapshot,
    ChartLayoutContext Layout, ICoordinateTransform Transform, Func<IChartRenderer> CreateRenderer, IChartRenderConfig Config)
{
    internal static IReadOnlyList<ChartType> RawStyles { get; } = Array.AsReadOnly(new[]
    {
        ChartType.Candlestick, ChartType.OHLCBar, ChartType.Line, ChartType.Area, ChartType.Dot
    });

    internal static bool CanSwitch(ChartDataSnapshot snapshot, ChartType source) =>
        snapshot.ChartType == source && RawStyles.Contains(source) && snapshot.Candles.Count > 0 &&
        snapshot.SameAxisComparison is null && snapshot.TypedExportGeneration is null;

    internal static IReadOnlyDictionary<ChartType, ExportChartTypeContext>? CaptureAlternatives(
        ChartDataSnapshot snapshot, ChartLayoutContext layout, ICoordinateTransform transform,
        IChartRenderSettings settings, decimal price, ILogger? logger)
    {
        if (!CanSwitch(snapshot, settings.ChartType)) return null;
        var alternatives = new Dictionary<ChartType, ExportChartTypeContext>();
        try
        {
            foreach (var target in RawStyles)
            {
                if (target == settings.ChartType) continue;
                var profile = ChartTypeProfileRegistry.Get(target);
                var config = profile.CreateRenderConfig(new TargetSettings(settings, target), price,
                    snapshot.StartIndex, snapshot.VisibleCandleCount, new Point(0, 0), transform, 1.0);
                if (profile.Type != target || config.ChartType != target) return null;
                alternatives.Add(target, new(target, new ChartDataSnapshot(snapshot, target),
                    layout, transform, profile.CreateRenderer, config));
            }
            return new ReadOnlyDictionary<ChartType, ExportChartTypeContext>(alternatives);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger?.LogWarning(ex, "Unable to prepare alternate export styles for {ChartType}", snapshot.ChartType);
            return null;
        }
    }

    // Profile factories read both style-specific colors and ChartType. Never switch the live chart.
    internal sealed class TargetSettings(IChartRenderSettings source, ChartType type,
        decimal? effectiveSize = null, int? initialColumn = null, bool? subWindow = null,
        SeriesColorIndex? colors = null) : IChartRenderSettings
    {
        public ChartType ChartType => type;
        public IThemeManager? ThemeManager => source.ThemeManager;
        public int VisibleStartIndex => source.VisibleStartIndex;
        public bool ShowLineMarkers => source.ShowLineMarkers;
        public bool ShowAreaMarkers => source.ShowAreaMarkers;
        public IReadOnlyList<string> ComparisonTargets => source.ComparisonTargets;
        public SeriesColorIndex SeriesColorIndex => colors ?? source.SeriesColorIndex;
        public ComparisonMode ComparisonMode => source.ComparisonMode;
        public int ComparisonZScorePeriod => source.ComparisonZScorePeriod;
        public bool ShowTickerInsteadOfValue => source.ShowTickerInsteadOfValue;
        public bool IsSubWindowVisible => subWindow ?? source.IsSubWindowVisible;
        public bool InvertOscillator => source.InvertOscillator;
        public bool RenkoShowMultiWavePatterns => source.RenkoShowMultiWavePatterns;
        public int RenkoMultiWaveMaxLines => source.RenkoMultiWaveMaxLines;
        public HsvData RenkoMultiWaveBullishColor => source.RenkoMultiWaveBullishColor;
        public HsvData RenkoMultiWaveBearishColor => source.RenkoMultiWaveBearishColor;
        public bool RenkoShowGhostProjections => source.RenkoShowGhostProjections;
        public float RenkoGhostProjectionFontSize => source.RenkoGhostProjectionFontSize;
        public bool RenkoShowGhostLabelsOnHoverOnly => source.RenkoShowGhostLabelsOnHoverOnly;
        public bool PnfShowMultiWavePatterns => source.PnfShowMultiWavePatterns;
        public int PnfMultiWaveMaxLines => source.PnfMultiWaveMaxLines;
        public bool PnfShowGhostProjections => source.PnfShowGhostProjections;
        public float PnfGhostProjectionFontSize => source.PnfGhostProjectionFontSize;
        public bool PnfShowGhostLabelsOnHoverOnly => source.PnfShowGhostLabelsOnHoverOnly;
        public bool KagiShowMultiWavePatterns => source.KagiShowMultiWavePatterns;
        public int KagiMultiWaveMaxLines => source.KagiMultiWaveMaxLines;
        public HsvData KagiMultiWaveBullishColor => source.KagiMultiWaveBullishColor;
        public HsvData KagiMultiWaveBearishColor => source.KagiMultiWaveBearishColor;
        public bool KagiShowGhostProjections => source.KagiShowGhostProjections;
        public float KagiGhostProjectionFontSize => source.KagiGhostProjectionFontSize;
        public bool KagiShowGhostLabelsOnHoverOnly => source.KagiShowGhostLabelsOnHoverOnly;
        public bool TlbShowMultiWavePatterns => source.TlbShowMultiWavePatterns;
        public int TlbMultiWaveMaxLines => source.TlbMultiWaveMaxLines;
        public HsvData TlbMultiWaveBullishColor => source.TlbMultiWaveBullishColor;
        public HsvData TlbMultiWaveBearishColor => source.TlbMultiWaveBearishColor;
        public bool TlbShowGhostProjections => source.TlbShowGhostProjections;
        public float TlbGhostProjectionFontSize => source.TlbGhostProjectionFontSize;
        public bool TlbShowGhostLabelsOnHoverOnly => source.TlbShowGhostLabelsOnHoverOnly;
        public bool ShowReverseWatchGrid => source.ShowReverseWatchGrid;
        public bool ReverseWatchIsMaBased => source.ReverseWatchIsMaBased;
        public bool ReverseWatchIsLogScaleVolume => source.ReverseWatchIsLogScaleVolume;
        public int ReverseWatchDataCount => source.ReverseWatchDataCount;
        public HsvData BullishColor => source.BullishColor;
        public HsvData BearishColor => source.BearishColor;
        public HsvData NeutralColor => source.NeutralColor;
        public HsvData HeikinBullishColor => source.HeikinBullishColor;
        public HsvData HeikinBearishColor => source.HeikinBearishColor;
        public HsvData OhlcBullishColor => source.OhlcBullishColor;
        public HsvData OhlcBearishColor => source.OhlcBearishColor;
        public HsvData LineChartColor => source.LineChartColor;
        public HsvData AreaChartColor => source.AreaChartColor;
        public HsvData DotUpColor => source.DotUpColor;
        public HsvData DotDownColor => source.DotDownColor;
        public HsvData DotNaturalColor => source.DotNaturalColor;
        public double DotBaseRadius => source.DotBaseRadius;
        public DotShapeType DotShape => source.DotShape;
        public PriceType DotPriceType => source.DotPriceType;
        public HsvData RenkoBullishColor => source.RenkoBullishColor;
        public HsvData RenkoBearishColor => source.RenkoBearishColor;
        public HsvData PnfBullishColor => source.PnfBullishColor;
        public HsvData PnfBearishColor => source.PnfBearishColor;
        public HsvData PnfBreakoutBullishColor => source.PnfBreakoutBullishColor;
        public HsvData PnfBreakoutBearishColor => source.PnfBreakoutBearishColor;
        public HsvData KagiBullishColor => source.KagiBullishColor;
        public HsvData KagiBearishColor => source.KagiBearishColor;
        public HsvData ThreeLineBreakBullishColor => source.ThreeLineBreakBullishColor;
        public HsvData ThreeLineBreakBearishColor => source.ThreeLineBreakBearishColor;
        public HsvData ReverseWatchPhase1Color => source.ReverseWatchPhase1Color;
        public HsvData ReverseWatchPhase2Color => source.ReverseWatchPhase2Color;
        public HsvData ReverseWatchPhase3Color => source.ReverseWatchPhase3Color;
        public HsvData ReverseWatchPhase4Color => source.ReverseWatchPhase4Color;
        public HsvData ReverseWatchPhase5Color => source.ReverseWatchPhase5Color;
        public HsvData ReverseWatchPhase6Color => source.ReverseWatchPhase6Color;
        public HsvData ReverseWatchPhase7Color => source.ReverseWatchPhase7Color;
        public HsvData ReverseWatchPhase8Color => source.ReverseWatchPhase8Color;
        public decimal EffectiveRenkoBrickSize => effectiveSize ?? source.EffectiveRenkoBrickSize;
        public int RenkoReversal => source.RenkoReversal;
        public decimal EffectivePnfBoxSize => effectiveSize ?? source.EffectivePnfBoxSize;
        public int PnfReversal => source.PnfReversal;
        public bool PnfShowDoubleBreakout => source.PnfShowDoubleBreakout;
        public bool PnfShowTripleBreakout => source.PnfShowTripleBreakout;
        public bool PnfShowTrendlineBreakout => source.PnfShowTrendlineBreakout;
        public bool PnfShowTriangleBreakout => source.PnfShowTriangleBreakout;
        public bool PnfShowCatapultBreakout => source.PnfShowCatapultBreakout;
        public decimal EffectiveKagiReversalAmount => effectiveSize ?? source.EffectiveKagiReversalAmount;
        public ChartSizingMode KagiReversalMode => source.KagiReversalMode;
        public decimal KagiReversalPercent => source.KagiReversalPercent;
        public float KagiLineThickness => source.KagiLineThickness;
        public int KagiInitialColumn => initialColumn ?? source.KagiInitialColumn;
        public int ThreeLineBreakLineCount => source.ThreeLineBreakLineCount;
        public bool ShowThreeLineBreakReversalLine => source.ShowThreeLineBreakReversalLine;
        public bool ShowThreeLineBreakReversalPrice => source.ShowThreeLineBreakReversalPrice;
        public HsvData ThreeLineBreakReversalLineColor => source.ThreeLineBreakReversalLineColor;
        public float ReverseWatchLineThickness => source.ReverseWatchLineThickness;
        public float GhostProjectionFontSize => source.GhostProjectionFontSize;
        public bool ShowGhostLabelsOnHoverOnly => source.ShowGhostLabelsOnHoverOnly;
        public double DefaultDrawingThickness => source.DefaultDrawingThickness;
        public bool CrosshairLabelVisible => source.CrosshairLabelVisible;
        public PriceScaleType PriceScale => source.PriceScale;
        public RenderReason ConsumeRenderReason() => source.ConsumeRenderReason();
        public event Action? SettingsChanged
        {
            add => source.SettingsChanged += value;
            remove => source.SettingsChanged -= value;
        }
    }
}

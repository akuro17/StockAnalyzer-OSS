using System;
using System.Collections.Immutable;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// Immutable capture of the whole chart view (visible range, main Y range, every sub-panel Y range) taken just before
/// an <see cref="AxisHoldScaleMode"/> session starts, plus the identity needed to prove it is still applicable.
/// </summary>
/// <remarks>
/// A Y axis that was Auto-Fit at capture time is restored to Auto-Fit (never frozen into manual values).
/// The logical visible range is authoritative; the horizontal scale (pixels per unit) is re-derived on restore and
/// therefore not stored.
/// </remarks>
public sealed class AxisViewSnapshot
{
    public required double ViewportStartUnit { get; init; }
    public required double ViewportEndUnit { get; init; }
    public required bool MainIsManual { get; init; }
    public decimal? MainMin { get; init; }
    public decimal? MainMax { get; init; }
    public ImmutableDictionary<PanelKey, (decimal Min, decimal Max)>? PanelRanges { get; init; }
    public required string Symbol { get; init; }
    public required ChartType ChartType { get; init; }
    public required TimeframeType TimeFrame { get; init; }
    public required PriceScaleType PriceScale { get; init; }
    public required ChartViewModel Owner { get; init; }

    /// <summary>Captures the current view state of <paramref name="vm"/> and <paramref name="viewport"/>.</summary>
    public static AxisViewSnapshot Capture(ChartViewModel vm, ViewportManager viewport)
    {
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(viewport);

        bool mainManual = vm.IsManualYScale && vm.ManualMinPrice.HasValue && vm.ManualMaxPrice.HasValue;
        return new AxisViewSnapshot
        {
            ViewportStartUnit = viewport.VisibleStartUnit,
            ViewportEndUnit = viewport.VisibleEndUnit,
            MainIsManual = mainManual,
            MainMin = mainManual ? vm.ManualMinPrice : null,
            MainMax = mainManual ? vm.ManualMaxPrice : null,
            PanelRanges = vm.CreateManualPanelRangesSnapshot(),
            Symbol = vm.Symbol,
            ChartType = vm.ChartType,
            TimeFrame = vm.SelectedTimeFrame,
            PriceScale = vm.PriceScale,
            Owner = vm
        };
    }

    /// <summary>
    /// True while <paramref name="vm"/> is the captured view model and its identity (symbol, chart type, time frame,
    /// price scale) is unchanged, manual scaling is available and data is present. Value and reference comparisons only
    /// (no allocation) because it runs on every view model property change.
    /// </summary>
    public bool IsContextValid(ChartViewModel? vm)
        => ReferenceEquals(vm, Owner)
           && vm is not null
           && string.Equals(vm.Symbol, Symbol, StringComparison.Ordinal)
           && vm.ChartType == ChartType
           && vm.SelectedTimeFrame == TimeFrame
           && vm.PriceScale == PriceScale
           && vm.CanUseManualYScale
           && vm.Candles.Count > 0;

    /// <summary>
    /// Rolls the view back to the captured state. Calls the view model and viewport directly (no
    /// <c>*FromControl</c> helpers): the caller wraps this single call in one notification-suppression guard.
    /// </summary>
    public void Restore(ChartViewModel vm, ViewportManager viewport)
    {
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(viewport);

        viewport.ForceVisibleRange(ViewportStartUnit, ViewportEndUnit);
        vm.RestoreManualYScale(MainIsManual, MainMin, MainMax);
        vm.RestoreManualPanelRanges(PanelRanges);
    }
}

using System.Collections.Frozen;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Chart;
using StockAnalyzer.Core.Services.Backtest.Engine;

namespace StockAnalyzer.Core.Rendering;

internal enum NativeGeometryKind { Unverified, VolumeBars, VolumeBins, ResidenceTimeBins, TimeBarSteps, MarketStructureMarks, GranvilleSignals }
internal enum NativeGeometryPanel { Price, DedicatedVolume, OptionalSignalSubwindow }
internal enum NativeGeometryUnit { Price, Volume, Bars, SignalOrdinal }
internal enum NativeGeometryCausalEvidence { Unverified, Causal, NonCausal }

internal enum NativeGeometryDisposition
{
    OutsideCatalog, UnregisteredIndicator, UnverifiedContract, UnsupportedChartDomain, PanelMismatch, UnitMismatch, MissingProvenance,
    InvalidInput, OwnerMismatch, StaleGeneration, FutureInput, NonCausalInput, UnverifiedCausality, MissingInput,
    UnavailableInput, RendererNotImplemented,
}

internal sealed record NativeGeometryCapability(IndicatorType Type, NativeGeometryKind Kind,
    NativeGeometryPanel? Panel, NativeGeometryUnit? AxisUnit, NativeGeometryUnit? HorizontalQuantity = null,
    NativeGeometryPanel? OptionalPanel = null, NativeGeometryUnit? OptionalPanelUnit = null);

/// <summary>Owner and causal destination against which a snapshot is being checked. The viewport key is not a freshness substitute.</summary>
internal sealed record NativeGeometryDomain(string CanonicalSymbol, TimeFrame Timeframe, long Generation,
    DateTime Cutoff, string? ViewportRequestKey = null);

/// <summary>Provenance from the calculator/viewport owner, not inferred from result lengths or chart coordinates.</summary>
internal sealed record NativeGeometryProvenance(IndicatorType Type, string CanonicalSymbol, TimeFrame Timeframe,
    long Generation, DateTime Start, DateTime End, NativeGeometryCausalEvidence Causality);

internal sealed record NativeGeometryInput(NativeGeometryPanel Panel, NativeGeometryUnit AxisUnit,
    NativeGeometryProvenance? Provenance, IReadOnlyList<CoreCandleData>? TimeBars = null,
    IIndicatorResult? Calculation = null, VolumeProfileViewportResult? ViewportProfile = null,
    bool? GranvilleSignalSubwindowVisible = null);

internal readonly record struct NativeGeometryDecision(NativeGeometryDisposition Disposition)
{
    public const string NotRenderableCode = "UNSUPPORTED_INDICATOR_RENDERING";
    public bool HasEligibleEvidence => Disposition == NativeGeometryDisposition.RendererNotImplemented;
}

/// <summary>Shape candidates and evidence gates only. No entry registers, renders or advertises a native image shape.</summary>
internal static class IndicatorGeometryCatalog
{
    private static readonly FrozenDictionary<IndicatorType, NativeGeometryCapability> Types =
        AiChartUndrawableTypes.All.ToFrozenDictionary(type => type, Describe);

    public static IReadOnlyDictionary<IndicatorType, NativeGeometryCapability> Capabilities => Types;

    public static NativeGeometryDecision Evaluate(IndicatorType type, ResolvedChartRenderSpec chart,
        NativeGeometryDomain domain, NativeGeometryInput input)
    {
        ArgumentNullException.ThrowIfNull(chart);
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(input);

        if (!Types.TryGetValue(type, out NativeGeometryCapability? capability))
            return Decision(NativeGeometryDisposition.OutsideCatalog);
        if (!IndicatorFactory.Default.IsRegistered(type))
            return Decision(NativeGeometryDisposition.UnregisteredIndicator);
        if (capability.Kind == NativeGeometryKind.Unverified)
            return Decision(NativeGeometryDisposition.UnverifiedContract);
        if (chart.AxisKind != ChartRenderAxisKind.Time || !ChartTypeCapabilitiesRegistry.Get(chart.ChartType).SupportsIndicators)
            return Decision(NativeGeometryDisposition.UnsupportedChartDomain);
        bool usesOptionalPanel = input.Panel == capability.OptionalPanel;
        if (input.Panel != capability.Panel && !usesOptionalPanel)
            return Decision(NativeGeometryDisposition.PanelMismatch);
        if (input.AxisUnit != (usesOptionalPanel ? capability.OptionalPanelUnit : capability.AxisUnit))
            return Decision(NativeGeometryDisposition.UnitMismatch);
        if (usesOptionalPanel && input.GranvilleSignalSubwindowVisible is not true)
            return Decision(input.GranvilleSignalSubwindowVisible is null
                ? NativeGeometryDisposition.MissingInput : NativeGeometryDisposition.PanelMismatch);
        if (input.Provenance is not { } source || string.IsNullOrWhiteSpace(source.CanonicalSymbol))
            return Decision(NativeGeometryDisposition.MissingProvenance);
        if (source.Start > source.End || !Enum.IsDefined(source.Timeframe) || !Enum.IsDefined(source.Causality))
            return Decision(NativeGeometryDisposition.InvalidInput);
        if (source.Type != type || !string.Equals(source.CanonicalSymbol, domain.CanonicalSymbol, StringComparison.Ordinal)
            || source.Timeframe != domain.Timeframe)
            return Decision(NativeGeometryDisposition.OwnerMismatch);
        if (source.Generation != domain.Generation)
            return Decision(NativeGeometryDisposition.StaleGeneration);
        if (source.End > domain.Cutoff)
            return Decision(NativeGeometryDisposition.FutureInput);
        if (source.Causality == NativeGeometryCausalEvidence.NonCausal)
            return Decision(NativeGeometryDisposition.NonCausalInput);
        if (source.Causality != NativeGeometryCausalEvidence.Causal)
            return Decision(NativeGeometryDisposition.UnverifiedCausality);

        // The current shift indicator backfills the historical pivot with confirmation from later bars.
        // Never promote event-shaped data to causal geometry for that producer.
        if (capability.Kind == NativeGeometryKind.MarketStructureMarks
            && BacktestIndicatorEligibility.NonCausalIndicatorTypes.Contains(type))
            return Decision(NativeGeometryDisposition.NonCausalInput);

        if (capability.Kind is NativeGeometryKind.VolumeBins or NativeGeometryKind.ResidenceTimeBins)
            return ClassifyEvidence(type, ValidateProfile(input.ViewportProfile, domain, source, input.TimeBars));

        if (input.TimeBars is not { Count: > 0 } bars || input.Calculation is null)
            return Decision(NativeGeometryDisposition.MissingInput);
        if (!input.Calculation.IsSuccessful)
            return Decision(NativeGeometryDisposition.UnavailableInput);
        if (bars[0].Timestamp != source.Start || bars[^1].Timestamp != source.End)
            return Decision(NativeGeometryDisposition.InvalidInput);
        for (int i = 1; i < bars.Count; i++)
        {
            if (bars[i].Timestamp <= bars[i - 1].Timestamp)
                return Decision(NativeGeometryDisposition.InvalidInput);
        }

        return ClassifyEvidence(type, capability.Kind switch
        {
            NativeGeometryKind.VolumeBars => ValidateVolume(bars, input.Calculation.MainValues),
            NativeGeometryKind.TimeBarSteps => ValidateBlockEvidence(type, bars.Count, input.Calculation),
            NativeGeometryKind.GranvilleSignals => ValidateGranville(bars.Count, input.Calculation, usesOptionalPanel),
            _ => NativeGeometryDisposition.UnverifiedContract,
        });
    }

    private static NativeGeometryCapability Describe(IndicatorType type)
    {
        if (BlockChartOverlayTypes.Contains(type))
            return new(type, NativeGeometryKind.TimeBarSteps, NativeGeometryPanel.Price, NativeGeometryUnit.Price);

        return type switch
        {
            IndicatorType.Volume => new(type, NativeGeometryKind.VolumeBars, NativeGeometryPanel.DedicatedVolume, NativeGeometryUnit.Volume),
            IndicatorType.VolumeProfile => new(type, NativeGeometryKind.VolumeBins, NativeGeometryPanel.Price, NativeGeometryUnit.Price, NativeGeometryUnit.Volume),
            IndicatorType.TimeAtPrice => new(type, NativeGeometryKind.ResidenceTimeBins, NativeGeometryPanel.Price, NativeGeometryUnit.Price, NativeGeometryUnit.Bars),
         IndicatorType.MarketStructureShift => new(type, NativeGeometryKind.MarketStructureMarks, NativeGeometryPanel.Price, NativeGeometryUnit.Price),
            // Main panel MA and optional subwindow signal histogram are separate; no main-chart signal labels.
            IndicatorType.GranvilleLaw => new(type, NativeGeometryKind.GranvilleSignals, NativeGeometryPanel.Price, NativeGeometryUnit.Price,
                OptionalPanel: NativeGeometryPanel.OptionalSignalSubwindow, OptionalPanelUnit: NativeGeometryUnit.SignalOrdinal),
            _ => new(type, NativeGeometryKind.Unverified, null, null),
        };
    }

    private static NativeGeometryDecision ClassifyEvidence(IndicatorType type, NativeGeometryDisposition evidence)
    {
        // A caller's claimed causal provenance cannot override the established whole-indicator rule.
        // Type-specific evidence can still be diagnosed; it never makes these three indicators renderable.
        if (evidence == NativeGeometryDisposition.RendererNotImplemented
            && BacktestIndicatorEligibility.NonCausalIndicatorTypes.Contains(type))
            return Decision(NativeGeometryDisposition.NonCausalInput);
        return Decision(evidence);
    }

    private static NativeGeometryDecision Decision(NativeGeometryDisposition disposition) => new(disposition);

    private static NativeGeometryDisposition ValidateProfile(VolumeProfileViewportResult? result, NativeGeometryDomain domain,
        NativeGeometryProvenance source, IReadOnlyList<CoreCandleData>? bars)
    {
        if (result is null)
            return NativeGeometryDisposition.MissingInput;
        if (string.IsNullOrWhiteSpace(domain.ViewportRequestKey) || string.IsNullOrWhiteSpace(result.RequestKey))
            return NativeGeometryDisposition.MissingProvenance;
        if (!string.Equals(result.RequestKey, domain.ViewportRequestKey, StringComparison.Ordinal))
            return NativeGeometryDisposition.StaleGeneration;
        if (result.Status != VolumeProfileResultStatus.Success || result.Segments.Count == 0)
            return NativeGeometryDisposition.UnavailableInput;
        if (bars is not { Count: > 0 })
            return NativeGeometryDisposition.MissingInput;
        if (bars[0].Timestamp != source.Start || bars[^1].Timestamp != source.End)
            return NativeGeometryDisposition.InvalidInput;

        foreach (VolumeProfileSegment segment in result.Segments)
        {
            if (segment.StartIndex < 0 || segment.StartIndex >= bars.Count || segment.Count <= 0
                || segment.Count > bars.Count - segment.StartIndex || segment.StartTime > segment.EndTime)
                return NativeGeometryDisposition.InvalidInput;
            if (segment.EndTime > domain.Cutoff)
                return NativeGeometryDisposition.FutureInput;
            int end = segment.StartIndex + segment.Count - 1;
            if (segment.StartTime != bars[segment.StartIndex].Timestamp || segment.EndTime != bars[end].Timestamp
                || segment.StartTime < source.Start || segment.EndTime > source.End)
                return NativeGeometryDisposition.InvalidInput;
            if (segment.Bins.Count == 0)
                return NativeGeometryDisposition.MissingInput;
            foreach (VolumeBin bin in segment.Bins)
            {
                if (bin.LowerBound > bin.Price || bin.Price > bin.UpperBound || bin.TotalVolume < 0
                    || !double.IsFinite(bin.WidthPercent) || bin.WidthPercent < 0d || bin.WidthPercent > 1d)
                    return NativeGeometryDisposition.InvalidInput;
            }
        }

        return NativeGeometryDisposition.RendererNotImplemented;
    }

    private static NativeGeometryDisposition ValidateVolume(IReadOnlyList<CoreCandleData> bars, IReadOnlyList<decimal?> values)
    {
        if (values.Count != bars.Count)
            return NativeGeometryDisposition.InvalidInput;
        for (int i = 0; i < bars.Count; i++)
        {
            if (bars[i].Volume < 0 || values[i] != bars[i].Volume)
                return NativeGeometryDisposition.InvalidInput;
        }
        return NativeGeometryDisposition.RendererNotImplemented;
    }

    private static NativeGeometryDisposition ValidateAlignedValues(int barCount, IReadOnlyList<decimal?> values)
    {
        if (values.Count != barCount)
            return NativeGeometryDisposition.InvalidInput;
        return values.Any(value => value.HasValue)
            ? NativeGeometryDisposition.RendererNotImplemented : NativeGeometryDisposition.UnavailableInput;
    }

    private static NativeGeometryDisposition ValidateBlockEvidence(IndicatorType type, int count, IIndicatorResult calculation)
    {
        var close = calculation.MainValues;
        NativeGeometryDisposition basic = ValidateAlignedValues(count, close);
        if (basic != NativeGeometryDisposition.RendererNotImplemented)
            return basic;
        string reversalName = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        if (!calculation.HasSeries(reversalName) || !calculation.HasSeries(IndicatorSeriesNames.UpTrendFlag))
            return NativeGeometryDisposition.UnverifiedContract; // The GUI StepLine alone consumes Main; it is not dedicated block evidence.

        var reversal = calculation.GetSeries(reversalName);
        var trend = calculation.GetSeries(IndicatorSeriesNames.UpTrendFlag);
        if (reversal.Count != count || trend.Count != count)
            return NativeGeometryDisposition.InvalidInput;
        for (int i = 0; i < count; i++)
        {
            if (close[i].HasValue != reversal[i].HasValue || close[i].HasValue != trend[i].HasValue
                || (trend[i] is { } flag && flag is not (0m or 1m)))
                return NativeGeometryDisposition.InvalidInput;
        }

        // CoreRenkoChartIndicator and CorePointAndFigureChartIndicator supply UpdateValues.
        // The Kagi and Three Line Break producers omit the series entirely.
        string updateName = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        bool expectsUpdate = type is IndicatorType.Renko or IndicatorType.PointAndFigure;
        bool hasUpdate = calculation.HasSeries(updateName);
        if (expectsUpdate && !hasUpdate)
            return NativeGeometryDisposition.UnverifiedContract;
        if (!expectsUpdate && hasUpdate)
            return NativeGeometryDisposition.InvalidInput;
        if (hasUpdate)
        {
            var update = calculation.GetSeries(updateName);
            if (update.Count != count)
                return NativeGeometryDisposition.InvalidInput;
            for (int i = 0; i < count; i++)
            {
                if (!close[i].HasValue && update[i].HasValue)
                    return NativeGeometryDisposition.InvalidInput;
            }
        }
        return NativeGeometryDisposition.RendererNotImplemented;
    }

    private static NativeGeometryDisposition ValidateGranville(int barCount, IIndicatorResult calculation, bool signalsPanel)
    {
        // Exact output keys from CoreGranvilleLawIndicator and two distinct current chart placements.
        string name = signalsPanel ? "Signals" : "MA";
        if (!calculation.HasSeries(name))
            return NativeGeometryDisposition.MissingInput;
        var values = calculation.GetSeries(name);
        var disposition = ValidateAlignedValues(barCount, values);
        if (!signalsPanel || disposition != NativeGeometryDisposition.RendererNotImplemented)
            return disposition;
        IReadOnlyList<decimal?> signals = values;
        if (signals.Count != barCount)
            return NativeGeometryDisposition.InvalidInput;
        foreach (decimal? entry in signals)
        {
            if (entry is { } code && (code != decimal.Truncate(code) || code < int.MinValue || code > int.MaxValue
                || !Enum.IsDefined((GranvilleLawSignalType)(int)code)))
                return NativeGeometryDisposition.InvalidInput;
        }
        return NativeGeometryDisposition.RendererNotImplemented;
    }
}

using System.Collections.Immutable;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Core.Rendering;

internal enum ComparisonSeriesOmission
{
    NoObservationAtOrBeforeAnchor,
    NonPositiveBase,
    NormalizationOverflow,
}

internal readonly record struct NormalizedComparisonSeries(
    string CanonicalSymbol,
    ResolvedChartRenderSpec Chart,
    string NativeCurrency,
    PriorObservationComparisonBasis? Basis,
    ComparisonSeriesOmission? Omission,
    int WindowStart,
    int WindowEnd,
    ImmutableArray<ComparisonObservation> Authority,
    ChartNormalizationMode CommonUnit,
    IndicatorColor? CustomColor = null,
    bool Visible = true)
{
    internal IndicatorColor ResolveColor(int order, bool dark) => CustomColor ?? StockAnalyzer.Core.Theme.ChartColorPalette.Get(order, dark);

    internal int VisibleObservationCount => Omission is null ? WindowEnd - WindowStart : 0;

    // Access real bars only; no dense symbols×dates matrix, synthetic candle, or forward filling.
    internal CandleData? At(DateOnly sessionDate)
    {
        if (Omission is not null)
            return null;

        int index = PriorObservationComparisonBasis.Boundary(Authority, sessionDate, afterEqual: false);
        if (index < WindowStart || index >= WindowEnd || Authority[index].SessionDate != sessionDate)
            return null;

        return Rebase(Authority[index].Candle, Basis!.Value.Close, CommonUnit);
    }

    internal static ImmutableArray<ComparisonObservation> BuildHeikinAshiAuthority(
        ImmutableArray<ComparisonObservation> chronological, int? endExclusive = null)
    {
        if (chronological.IsDefaultOrEmpty)
        {
            return chronological;
        }

        int count = endExclusive ?? chronological.Length;
        var builder = ImmutableArray.CreateBuilder<ComparisonObservation>(count);
        decimal prevHaOpen = 0m;
        decimal prevHaClose = 0m;
        for (int i = 0; i < count; i++)
        {
            ComparisonObservation obs = chronological[i];
            CandleData c = obs.Candle;
            var core = new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            CoreCandleData ha;
            if (i == 0)
            {
                decimal haClose = (c.Open + c.High + c.Low + c.Close) / 4m;
                decimal haOpen = (c.Open + c.Close) / 2m;
                decimal haHigh = Math.Max(c.High, Math.Max(haOpen, haClose));
                decimal haLow = Math.Min(c.Low, Math.Min(haOpen, haClose));
                ha = new CoreCandleData(c.Timestamp, haOpen, haHigh, haLow, haClose, c.Volume);
            }
            else
            {
                ha = HeikinAshiConverter.ConvertSingle(core, prevHaOpen, prevHaClose);
            }

            prevHaOpen = ha.Open;
            prevHaClose = ha.Close;
            builder.Add(new ComparisonObservation(obs.SessionDate, new CandleData(ha.Timestamp, ha.Open, ha.High, ha.Low, ha.Close, c.Volume)));
        }

        return builder.MoveToImmutable();
    }

    internal static decimal RebaseIndicatorValue(
        decimal rawValue,
        decimal positiveBasis,
        ChartNormalizationMode unit,
        ComparisonIndicatorTransformKind kind) => kind switch
    {
        ComparisonIndicatorTransformKind.PriceLevel => Normalize(rawValue, positiveBasis, unit),
        ComparisonIndicatorTransformKind.PriceDifference => checked(rawValue * 100m / positiveBasis),
        ComparisonIndicatorTransformKind.Invariant => rawValue,
        _ => throw new AiChartRenderException("INVALID_ARGUMENT", "Comparison indicator output unit is unknown and cannot be mapped."),
    };

    internal static CandleData Rebase(CandleData raw, decimal positiveBasis, ChartNormalizationMode unit)
        => raw with
        {
            Open = Normalize(raw.Open, positiveBasis, unit),
            High = Normalize(raw.High, positiveBasis, unit),
            Low = Normalize(raw.Low, positiveBasis, unit),
            Close = Normalize(raw.Close, positiveBasis, unit),
        };

    private static decimal Normalize(decimal value, decimal positiveBasis, ChartNormalizationMode unit)
    {
        decimal percentage = checked((value - positiveBasis) * 100m / positiveBasis);
        return unit == ChartNormalizationMode.Index100 ? checked(100m + percentage) : percentage;
    }
}

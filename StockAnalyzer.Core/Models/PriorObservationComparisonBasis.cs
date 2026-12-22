using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models;

/// <summary>One real traded bar and its already resolved exchange/session date.</summary>
internal readonly record struct ComparisonObservation(DateOnly SessionDate, CandleData Candle);

/// <summary>The actual observed source, not the requested anchor or an aligned synthetic candle.</summary>
internal readonly record struct PriorObservationComparisonBasis(DateOnly SessionDate, DateTime Timestamp, decimal Close)
{
    internal static PriorObservationComparisonBasis? Find(
        ImmutableArray<ComparisonObservation> chronological, DateOnly anchor)
    {
        int index = Boundary(chronological, anchor, afterEqual: true) - 1;
        if (index < 0)
            return null;

        ComparisonObservation observation = chronological[index];
        return new(observation.SessionDate, observation.Candle.Timestamp, observation.Candle.Close);
    }

    internal static int Boundary(ImmutableArray<ComparisonObservation> chronological, DateOnly date, bool afterEqual)
    {
        int low = 0;
        int high = chronological.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            DateOnly session = chronological[middle].SessionDate;
            if (session < date || (afterEqual && session == date))
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }
}

using System.Collections;

namespace StockAnalyzer.Core.Models.Indicators;

internal sealed class CanonicalDailyHistoryLimitException(string symbol, int count, int maximum)
    : Exception($"Canonical daily history for '{symbol}' has {count} bars, exceeding the limit of {maximum}.") { }

internal sealed class CanonicalDailyHistoryProofException(string symbol)
    : Exception($"Canonical daily history and calculation window disagree for '{symbol}'.") { }

internal interface ICanonicalDailyIndicatorOutputs
{
    void ResetDailyOutputs();
}

/// <summary>Call-local evidence supplied by a canonical D1 data-loading route. The requested window
/// must be an exact suffix of the history at the same cutoff. A replacement or transformed list
/// does not inherit this evidence. Consumers must still check the effective indicator timeframe.</summary>
internal sealed class CanonicalDailyIndicatorInput<T> : IReadOnlyList<T>
{
    private CanonicalDailyIndicatorInput(IReadOnlyList<T> window, IReadOnlyList<T> history)
    {
        Window = window;
        History = history;
    }

    public IReadOnlyList<T> Window { get; }
    public IReadOnlyList<T> History { get; }
    public int StartIndex => History.Count - Window.Count;
    public int Count => Window.Count;
    public T this[int index] => Window[index];
    public IEnumerator<T> GetEnumerator() => Window.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // Only use at an actual canonical-bar loading boundary, not to infer a source from its timestamps.
    internal static IReadOnlyList<T> FromLoadedHistory(IReadOnlyList<T> window, IReadOnlyList<T> fullHistory, TimeFrame loadedFrame)
    {
        if (loadedFrame != TimeFrame.D1 || !FullHistoryIndicatorInput<T>.IsExactSuffix(window, fullHistory))
            return window;
        return new CanonicalDailyIndicatorInput<T>(window, fullHistory);
    }

    internal static IReadOnlyList<T> Original(IReadOnlyList<T> bars)
        => bars is CanonicalDailyIndicatorInput<T> evidence ? evidence.Window : bars;

    internal static IReadOnlyList<T> ForIndicator(IReadOnlyList<T> bars, IndicatorType type)
        => IndicatorTimeframePolicy.RequiresCanonicalDaily(type) ? bars : Original(bars);
}

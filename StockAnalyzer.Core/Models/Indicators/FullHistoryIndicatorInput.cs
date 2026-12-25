using System.Collections;

namespace StockAnalyzer.Core.Models.Indicators;

/// <summary>Call-local evidence from a full-history load of the same instrument and effective
/// calculation frame. The caller's data cutoff (null means latest) and completeness rule are
/// those used by the actual loading route, not inferred from period timestamps.</summary>
internal sealed class FullHistoryIndicatorInput<T> : IReadOnlyList<T>
{
    internal const string Required = "Residual Channel requires the same-origin full history at the effective calculation timeframe; full history of the requested window could not be verified.";
    internal static string RequiredFor(IndicatorType? type) => type == IndicatorType.ResidualChannel
        ? Required : "This indicator requires the same-origin full history at the effective calculation timeframe; full history of the requested window could not be verified.";
    private FullHistoryIndicatorInput(IReadOnlyList<T> window, IReadOnlyList<T> history, object source,
        string symbol, TimeFrame frame, DateOnly? cutoff, bool? completeBarsOnly, DateOnly? sourceCutoff)
    {
        Window = window;
        History = history;
        Source = source;
        Symbol = symbol;
        Frame = frame;
        Cutoff = cutoff;
        SourceCutoff = sourceCutoff ?? cutoff;
        CompleteBarsOnly = completeBarsOnly;
    }
    public IReadOnlyList<T> Window { get; }
    public IReadOnlyList<T> History { get; }
    public object Source { get; }
    public string Symbol { get; }
    public TimeFrame Frame { get; }
    public DateOnly? Cutoff { get; }
    public DateOnly? SourceCutoff { get; }
    public bool? CompleteBarsOnly { get; }
    public int StartIndex => History.Count - Window.Count;
    public int Count => Window.Count;
    public T this[int index] => Window[index];
    public IEnumerator<T> GetEnumerator() => Window.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // The actual provider/loader must have requested either all bars or a cap+1 probe
    // and rejected any returned count beyond its existing cap before making this evidence.
    internal static IReadOnlyList<T> FromLoadedHistory(IReadOnlyList<T> window, IReadOnlyList<T> history,
        object source, string symbol, TimeFrame frame, DateOnly? cutoff, bool? completeBarsOnly = null, DateOnly? sourceCutoff = null)
        => IsExactSuffix(window, history) ? new FullHistoryIndicatorInput<T>(window, history, source, symbol, frame, cutoff, completeBarsOnly, sourceCutoff) : window;

    internal static bool IsExactSuffix(IReadOnlyList<T> window, IReadOnlyList<T> history)
    {
        if (window.Count > history.Count) return false;
        int start = history.Count - window.Count;
        if (!ReferenceEquals(window, history))
            for (int i = 0; i < window.Count; i++)
                if (!EqualityComparer<T>.Default.Equals(window[i], history[start + i])) return false;
        return true;
    }
    internal bool Matches(TimeFrame frame, DateOnly? cutoff) => Frame == frame && Cutoff == cutoff && IsExactSuffix(Window, History);
    internal static IReadOnlyList<T> Original(IReadOnlyList<T> bars) =>
        bars is FullHistoryIndicatorInput<T> evidence ? evidence.Window : bars;

    internal IIndicatorResult SliceResult(IIndicatorResult result, IndicatorType type = IndicatorType.ResidualChannel)
    {
        if (!result.IsSuccessful || StartIndex == 0) return result;
        var series = new Dictionary<string, IReadOnlyList<decimal?>>(StringComparer.Ordinal);
        var slices = new Dictionary<IReadOnlyList<decimal?>, IReadOnlyList<decimal?>>(ReferenceEqualityComparer.Instance);
        foreach (var name in result.SeriesNamesList)
        {
            var values = result.GetSeries(name);
            if (values is null || values.Count != History.Count) return IndicatorResult.Failure(RequiredFor(type));
            if (!slices.TryGetValue(values, out var slice))
                slices[values] = slice = values.Skip(StartIndex).ToArray();
            series[name] = slice;
        }
        if (type == IndicatorType.ResidualChannel && series.TryGetValue("Fit", out var fit)) series[IndicatorResult.MainSeriesName] = fit;
        return IndicatorResult.Success(series);
    }
}

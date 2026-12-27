namespace StockAnalyzer.Core.Drawing.Values;

/// <summary>Inclusive Ichimoku bar counts shared by projections and time-line drawings.</summary>
public static class IchimokuTimeNumbers
{
    public const int GrandCycle = 676;
    private const int BasicCount = 3;
    private static readonly int[] Numbers = { 9, 17, 26, 33, 42, 51, 65, 76, 83, 97, 101, 129, 172, 226, GrandCycle };

    public static ReadOnlySpan<int> AllNumbers => Numbers;
    public static ReadOnlySpan<int> BasicNumbers => Numbers.AsSpan(0, BasicCount);
}

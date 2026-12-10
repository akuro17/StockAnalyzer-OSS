using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// Configuration bound from the <c>CrossTickerAlignment</c> section of <c>appsettings.json</c>: how the indicators that compare two symbols
/// join the two bar series (<c>CrossTickerCommonDateCalculator</c>).
/// </summary>
public sealed class CrossTickerAlignmentSettings
{
    public const string SectionName = "CrossTickerAlignment";

    /// <summary>The standard value is the forward-fill limit the comparison chart lines use (<c>ComparisonDataAligner.DefaultForwardFillLimit</c>).</summary>
    public const int DefaultMaxGapBars = Services.ComparisonDataAligner.DefaultForwardFillLimit;

    public const int MinMaxGapBars = 1;

    /// <summary>Safety bound; a value this large effectively never restarts a calculation.</summary>
    public const int MaxMaxGapBars = 10000;

    private static readonly ConditionalWeakTable<CrossTickerAlignmentSettings, object> Reported = new();

    /// <summary>
    /// Most consecutive bars of the evaluated symbol without a comparison bar that a calculation continues across; a longer run restarts it.
    /// </summary>
    public int MaxGapBars { get; set; } = DefaultMaxGapBars;

    /// <summary>The value to use for <paramref name="configured"/>: itself when it is within the allowed range, else the standard value.</summary>
    public static int Resolve(int configured)
        => configured is >= MinMaxGapBars and <= MaxMaxGapBars ? configured : DefaultMaxGapBars;

    /// <summary>
    /// The value a consumer uses: the standard value without options, else <see cref="Resolve(int)"/> of the configured one. An out-of-range value is
    /// logged once per settings instance, by the first consumer that has a logger.
    /// </summary>
    public static int Resolve(IOptions<CrossTickerAlignmentSettings>? options, ILogger? logger = null)
    {
        CrossTickerAlignmentSettings? settings = options?.Value;
        if (settings is null)
        {
            return DefaultMaxGapBars;
        }

        int resolved = Resolve(settings.MaxGapBars);
        if (resolved != settings.MaxGapBars && logger is not null && Reported.TryAdd(settings, settings))
        {
            logger.LogWarning(
                "{Section}:{Key} is {Configured}, outside {Min}..{Max}; {Default} is used.",
                SectionName,
                nameof(MaxGapBars),
                settings.MaxGapBars,
                MinMaxGapBars,
                MaxMaxGapBars,
                DefaultMaxGapBars);
        }

        return resolved;
    }
}

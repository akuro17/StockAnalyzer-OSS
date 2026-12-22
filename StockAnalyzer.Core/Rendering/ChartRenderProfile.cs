using System;
using System.Threading;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Immutable, thread-safe 4-axis rendering profile injected into <see cref="AiChartImageRenderer.Render(AiChartImageRequest, ChartRenderProfile, CancellationToken)"/>.
/// Encapsulates palette, series style assignment, text/font policy, and header rendering so the renderer contains zero style branching.
/// Safe to share across parallel batch renders and safe to dispose multiple times.
/// </summary>
public sealed class ChartRenderProfile : IDisposable
{
    public const string UserSettingsStyleName = "UserSettings";

    private int _disposed;

    internal ChartRenderProfile(
        string styleName,
        ChartRenderPalette palette,
        ISeriesStyleAssigner seriesAssigner,
        IChartTextPolicy textPolicy,
        IChartHeaderRenderer headerRenderer)
    {
        StyleName = styleName ?? throw new ArgumentNullException(nameof(styleName));
        Palette = palette;
        SeriesAssigner = seriesAssigner ?? throw new ArgumentNullException(nameof(seriesAssigner));
        TextPolicy = textPolicy ?? throw new ArgumentNullException(nameof(textPolicy));
        HeaderRenderer = headerRenderer ?? throw new ArgumentNullException(nameof(headerRenderer));
    }

    public string StyleName { get; }

    public ChartRenderPalette Palette { get; }

    public ISeriesStyleAssigner SeriesAssigner { get; }

    public int HeaderHeightPx => HeaderRenderer.HeaderHeightPx;

    internal bool IsAiRecognitionV1 => string.Equals(StyleName, AiChartImageStyle.Name, StringComparison.Ordinal);

    internal IChartTextPolicy TextPolicy { get; }

    internal IChartHeaderRenderer HeaderRenderer { get; }

    internal void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    /// <summary>Creates the fixed "AiRecognitionV1" profile (stateless, 0 px header, ASCII-only text).</summary>
    public static ChartRenderProfile CreateAiRecognitionV1(AiChartBackground background)
    {
        return new ChartRenderProfile(
            AiChartImageStyle.Name,
            ChartRenderPalette.FromAiRecognitionV1(background),
            AiRecognitionSeriesStyleAssigner.Instance,
            AsciiChartTextPolicy.Instance,
            NullChartHeaderRenderer.Instance);
    }

    /// <summary>Creates a user-appearance profile from an immutable appearance snapshot.</summary>
    public static ChartRenderProfile CreateUserSettings(
        ChartAppearanceSnapshot snapshot,
        string? preferredFontFamily = null,
        bool includeHeader = true)
        => CreateUserSettings(snapshot, preferredFontFamily, includeHeader, AiChartBackground.White);

    /// <summary>Creates a user-appearance profile from an immutable appearance snapshot with an explicit background mode.</summary>
    public static ChartRenderProfile CreateUserSettings(
        ChartAppearanceSnapshot snapshot,
        string? preferredFontFamily,
        bool includeHeader,
        AiChartBackground background)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        ChartRenderPalette palette = ChartRenderPalette.FromUserAppearance(snapshot, background);
        return BuildUserSettingsProfile(snapshot, palette, preferredFontFamily, includeHeader);
    }

    /// <summary>Creates a user-appearance profile from an immutable appearance snapshot with an explicit <see cref="ChartBackgroundSpec"/>.</summary>
    public static ChartRenderProfile CreateUserSettings(
        ChartAppearanceSnapshot snapshot,
        string? preferredFontFamily,
        bool includeHeader,
        ChartBackgroundSpec backgroundSpec)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        ChartRenderPalette palette = ChartRenderPalette.FromUserAppearance(snapshot, backgroundSpec);
        return BuildUserSettingsProfile(snapshot, palette, preferredFontFamily, includeHeader);
    }

    private static ChartRenderProfile BuildUserSettingsProfile(
        ChartAppearanceSnapshot snapshot,
        ChartRenderPalette palette,
        string? preferredFontFamily,
        bool includeHeader)
    {
        var assigner = new UserSettingsSeriesStyleAssigner(snapshot.IndicatorDefaults, palette.IsDark);
        var fontResolver = new SkiaSystemFontResolver();
        var textPolicy = new UnicodeChartTextPolicy(fontResolver, preferredFontFamily, ownsResolver: true);
        IChartHeaderRenderer headerRenderer = includeHeader
            ? UserChartHeaderRenderer.Instance
            : NullChartHeaderRenderer.Instance;

        return new ChartRenderProfile(
            UserSettingsStyleName,
            palette,
            assigner,
            textPolicy,
            headerRenderer);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            TextPolicy.Dispose();
        }
    }
}

using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Rendering;

public enum AiChartPanelKind
{
    Price,
    Volume,
    Oscillator,
}

/// <summary>One panel: its rows in the image, top inclusive and bottom exclusive (pixel-edge coordinates, origin at the top left).</summary>
public readonly record struct AiChartPanelRect(AiChartPanelKind Kind, int TopPx, int BottomPx)
{
    public int HeightPx => BottomPx - TopPx;
}

/// <summary>What fits and what does not for a requested image, with the numbers that a refusal tells the caller (rules R-1 and R-4 of plan 15).</summary>
/// <param name="IsValid">True when the width, height and bar count are all acceptable.</param>
/// <param name="WidthTooNarrow">The plot area is narrower than <c>barCount x effectiveMinSpacing</c>, or the image is narrower than the style's minimum.</param>
/// <param name="HeightTooShort">Some panel would be lower than its minimum height, or the image is lower than the style's minimum.</param>
/// <param name="MaxBarsForWidth">The most bars this width can draw: <c>floor(plotWidth / effectiveMinSpacing)</c>.</param>
/// <param name="MinWidthPx">The narrowest width that draws this bar count.</param>
/// <param name="MinHeightPx">The lowest height that holds this panel layout.</param>
public readonly record struct AiChartSizeCheck(bool IsValid, bool WidthTooNarrow, bool HeightTooShort, int MaxBarsForWidth, int MinWidthPx, int MinHeightPx);

/// <summary>
/// The pixel layout of an image: optional top header band, the plot area, and the panels from top to bottom.
/// Supports standard candlestick charts, compact sparkline layouts, and single-panel indicator-only layouts.
/// </summary>
public sealed class AiChartLayout
{
    /// <summary>Upper bound for the optional reserved top header height in pixels.</summary>
    public const int MaxHeaderHeightPx = 512;

    private AiChartLayout(
        int widthPx,
        int heightPx,
        int headerHeightPx,
        int plotLeftPx,
        int plotRightPx,
        int marginTopPx,
        int marginBottomPx,
        bool includePriceAxis,
        bool includeTimeAxis,
        bool includeLegend,
        bool includeGrid,
        bool hasPricePanel,
        IReadOnlyList<AiChartPanelRect> panels)
    {
        WidthPx = widthPx;
        HeightPx = heightPx;
        HeaderHeightPx = headerHeightPx;
        PlotLeftPx = plotLeftPx;
        PlotRightPx = plotRightPx;
        MarginTopPx = marginTopPx;
        MarginBottomPx = marginBottomPx;
        IncludePriceAxis = includePriceAxis;
        IncludeTimeAxis = includeTimeAxis;
        IncludeLegend = includeLegend;
        IncludeGrid = includeGrid;
        OptionalPricePanel = hasPricePanel ? panels[0] : null;
        Panels = panels;
    }

    public int WidthPx { get; }

    public int HeightPx { get; }

    public int HeaderHeightPx { get; }

    public int PlotLeftPx { get; }

    public int PlotRightPx { get; }

    public int PlotWidthPx => PlotRightPx - PlotLeftPx;

    public int MarginTopPx { get; }

    public int MarginBottomPx { get; }

    public bool IncludePriceAxis { get; }

    public bool IncludeTimeAxis { get; }

    public bool IncludeLegend { get; }

    public bool IncludeGrid { get; }

    public IReadOnlyList<AiChartPanelRect> Panels { get; }

    /// <summary>The price panel when present, or <c>null</c> in indicator-only layouts.</summary>
    public AiChartPanelRect? OptionalPricePanel { get; }

    /// <summary>The top-most panel in the layout (price panel in standard layouts, or the indicator panel in indicator-only layouts).</summary>
    public AiChartPanelRect PrimaryPanel => Panels[0];

    /// <summary>
    /// The primary price panel. Preserves legacy non-nullable contract; throws <see cref="InvalidOperationException"/>
    /// when accessed on an indicator-only layout where no price panel exists.
    /// </summary>
    public AiChartPanelRect PricePanel
        => OptionalPricePanel ?? throw new InvalidOperationException("This chart layout does not contain a price panel.");

    /// <summary>Checks the size for a bar count, panel set, and optional top header height.</summary>
    public static AiChartSizeCheck CheckSize(
        int widthPx,
        int heightPx,
        int barCount,
        bool includeVolume,
        int oscillatorCount,
        int headerHeightPx = 0)
    {
        if (barCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(barCount), barCount, "Bar count must be at least 1.");
        }

        ValidateHeaderHeight(headerHeightPx);

        int horizontalMargins = AiChartImageStyle.MarginLeftPx + AiChartImageStyle.MarginRightPx;
        int plotWidth = widthPx <= horizontalMargins ? 0 : widthPx - horizontalMargins;
        int maxBars = plotWidth <= 0 ? 0 : (int)Math.Floor(plotWidth / AiChartImageStyle.MinBarSpacingPx);
        int minWidth = Math.Max(AiChartImageStyle.MinImageWidthPx, (int)Math.Ceiling(barCount * AiChartImageStyle.MinBarSpacingPx) + horizontalMargins);
        bool widthTooNarrow = widthPx < AiChartImageStyle.MinImageWidthPx || plotWidth < barCount * AiChartImageStyle.MinBarSpacingPx;

        List<(AiChartPanelKind Kind, double Weight, int MinHeight)> specs =
            StandardPanelComposition.Instance.BuildPanelSpecs(includeVolume, oscillatorCount, isCompact: false);
        int effectiveMinHeight = checked(AiChartImageStyle.MinImageHeightPx + headerHeightPx);
        int minHeight = RequiredHeight(
            specs,
            headerHeightPx,
            AiChartImageStyle.MinImageHeightPx,
            AiChartImageStyle.MarginTopPx,
            AiChartImageStyle.MarginBottomPx);
        bool heightTooShort = heightPx < effectiveMinHeight
            || Split(heightPx, specs, headerHeightPx, AiChartImageStyle.MarginTopPx, AiChartImageStyle.MarginBottomPx) is null;

        return new AiChartSizeCheck(!widthTooNarrow && !heightTooShort, widthTooNarrow, heightTooShort, maxBars, minWidth, minHeight);
    }

    /// <summary>Checks the size using extended <see cref="AiChartLayoutOptions"/> (compact sizing, minimal chrome, indicator-only composition).</summary>
    public static AiChartSizeCheck CheckSize(
        int widthPx,
        int heightPx,
        int barCount,
        bool includeVolume,
        int oscillatorCount,
        int headerHeightPx,
        AiChartLayoutOptions? layoutOptions)
    {
        if (layoutOptions is null)
        {
            return CheckSize(widthPx, heightPx, barCount, includeVolume, oscillatorCount, headerHeightPx);
        }

        if (barCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(barCount), barCount, "Bar count must be at least 1.");
        }

        ValidateLayoutOptionBounds(layoutOptions);

        int effectiveHeaderHeight = layoutOptions.IncludeHeader ? headerHeightPx : 0;
        ValidateHeaderHeight(effectiveHeaderHeight);

        ResolvedChrome chrome = ResolveChrome(layoutOptions);
        bool isCompact = layoutOptions.IsCompact(widthPx, heightPx);
        int minImageWidth = isCompact ? layoutOptions.MinCompactImageWidthPx : AiChartImageStyle.MinImageWidthPx;
        int minImageHeight = isCompact ? layoutOptions.MinCompactImageHeightPx : AiChartImageStyle.MinImageHeightPx;
        decimal effectiveMinSpacing = layoutOptions.EffectiveMinBarSpacingPx;

        int horizontalMargins = chrome.MarginLeft + chrome.MarginRight;
        int plotWidth = widthPx - horizontalMargins;
        int maxBars;
        if (plotWidth <= 0)
        {
            maxBars = 0;
        }
        else
        {
            decimal rawMaxBars = Math.Floor((decimal)plotWidth / effectiveMinSpacing);
            maxBars = rawMaxBars >= int.MaxValue ? int.MaxValue : (int)rawMaxBars;
        }

        decimal rawRequiredPlotWidth = Math.Ceiling((decimal)barCount * effectiveMinSpacing);
        int requiredPlotWidth = rawRequiredPlotWidth >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)rawRequiredPlotWidth);
        long minWidthLong = Math.Max((long)minImageWidth, (long)requiredPlotWidth + horizontalMargins);
        int minWidth = minWidthLong >= int.MaxValue ? int.MaxValue : (int)minWidthLong;
        bool widthTooNarrow = widthPx < minImageWidth
            || plotWidth < 1
            || (decimal)plotWidth < (decimal)barCount * effectiveMinSpacing;

        IChartPanelComposition composition = SelectComposition(layoutOptions);
        List<(AiChartPanelKind Kind, double Weight, int MinHeight)> specs =
            composition.BuildPanelSpecs(includeVolume, oscillatorCount, isCompact);

        int effectiveMinHeight = checked(minImageHeight + effectiveHeaderHeight);
        int minHeight = RequiredHeight(specs, effectiveHeaderHeight, minImageHeight, chrome.MarginTop, chrome.MarginBottom);
        AiChartPanelRect[]? panels = Split(heightPx, specs, effectiveHeaderHeight, chrome.MarginTop, chrome.MarginBottom);
        bool heightTooShort = heightPx < effectiveMinHeight || panels is null || !AllPanelsHavePositiveHeight(panels);

        return new AiChartSizeCheck(!widthTooNarrow && !heightTooShort, widthTooNarrow, heightTooShort, maxBars, minWidth, minHeight);
    }

    /// <summary>Builds a standard layout. The size must have passed <see cref="CheckSize"/>.</summary>
    public static AiChartLayout Create(
        int widthPx,
        int heightPx,
        bool includeVolume,
        int oscillatorCount,
        int headerHeightPx = 0)
    {
        ValidateHeaderHeight(headerHeightPx);

        List<(AiChartPanelKind Kind, double Weight, int MinHeight)> specs =
            StandardPanelComposition.Instance.BuildPanelSpecs(includeVolume, oscillatorCount, isCompact: false);
        int effectiveMinHeight = checked(AiChartImageStyle.MinImageHeightPx + headerHeightPx);
        if (widthPx < AiChartImageStyle.MinImageWidthPx || heightPx < effectiveMinHeight)
        {
            throw new ArgumentException($"The image size {widthPx}x{heightPx} does not hold this panel layout; check AiChartLayout.CheckSize first.");
        }

        AiChartPanelRect[]? panels = Split(heightPx, specs, headerHeightPx, AiChartImageStyle.MarginTopPx, AiChartImageStyle.MarginBottomPx);
        if (panels is null)
        {
            throw new ArgumentException($"The image size {widthPx}x{heightPx} does not hold this panel layout; check AiChartLayout.CheckSize first.");
        }

        return new AiChartLayout(
            widthPx,
            heightPx,
            headerHeightPx,
            AiChartImageStyle.MarginLeftPx,
            widthPx - AiChartImageStyle.MarginRightPx,
            AiChartImageStyle.MarginTopPx,
            AiChartImageStyle.MarginBottomPx,
            includePriceAxis: true,
            includeTimeAxis: true,
            includeLegend: true,
            includeGrid: true,
            hasPricePanel: true,
            panels);
    }

    /// <summary>Builds a layout using extended <see cref="AiChartLayoutOptions"/>.</summary>
    public static AiChartLayout Create(
        int widthPx,
        int heightPx,
        bool includeVolume,
        int oscillatorCount,
        int headerHeightPx,
        AiChartLayoutOptions? layoutOptions)
    {
        if (layoutOptions is null)
        {
            return Create(widthPx, heightPx, includeVolume, oscillatorCount, headerHeightPx);
        }

        ValidateLayoutOptionBounds(layoutOptions);

        int effectiveHeaderHeight = layoutOptions.IncludeHeader ? headerHeightPx : 0;
        ValidateHeaderHeight(effectiveHeaderHeight);

        ResolvedChrome chrome = ResolveChrome(layoutOptions);
        bool isCompact = layoutOptions.IsCompact(widthPx, heightPx);
        int minImageWidth = isCompact ? layoutOptions.MinCompactImageWidthPx : AiChartImageStyle.MinImageWidthPx;
        int minImageHeight = isCompact ? layoutOptions.MinCompactImageHeightPx : AiChartImageStyle.MinImageHeightPx;
        int plotLeft = chrome.MarginLeft;
        int plotRight = widthPx - chrome.MarginRight;

        int effectiveMinHeight = checked(minImageHeight + effectiveHeaderHeight);
        if (widthPx < minImageWidth || heightPx < effectiveMinHeight || plotRight - plotLeft < 1)
        {
            throw new ArgumentException($"The image size {widthPx}x{heightPx} does not hold this panel layout; check AiChartLayout.CheckSize first.");
        }

        IChartPanelComposition composition = SelectComposition(layoutOptions);
        List<(AiChartPanelKind Kind, double Weight, int MinHeight)> specs =
            composition.BuildPanelSpecs(includeVolume, oscillatorCount, isCompact);

        AiChartPanelRect[]? panels = Split(heightPx, specs, effectiveHeaderHeight, chrome.MarginTop, chrome.MarginBottom);
        if (panels is null || !AllPanelsHavePositiveHeight(panels))
        {
            throw new ArgumentException($"The image size {widthPx}x{heightPx} does not hold this panel layout; check AiChartLayout.CheckSize first.");
        }

        return new AiChartLayout(
            widthPx,
            heightPx,
            effectiveHeaderHeight,
            plotLeft,
            plotRight,
            chrome.MarginTop,
            chrome.MarginBottom,
            chrome.IncludePriceAxis,
            chrome.IncludeTimeAxis,
            chrome.IncludeLegend,
            chrome.IncludeGrid,
            composition.HasPricePanel,
            panels);
    }

    private readonly record struct ResolvedChrome(
        int MarginLeft,
        int MarginRight,
        int MarginTop,
        int MarginBottom,
        bool IncludePriceAxis,
        bool IncludeTimeAxis,
        bool IncludeLegend,
        bool IncludeGrid);

    private static void ValidateLayoutOptionBounds(AiChartLayoutOptions options)
    {
        if (options.MinCompactImageWidthPx < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MinCompactImageWidthPx,
                "Minimum compact image width must be at least 1 pixel.");
        }

        if (options.MinCompactImageHeightPx < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MinCompactImageHeightPx,
                "Minimum compact image height must be at least 1 pixel.");
        }

        if (options.CompactChartMaxPixels < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.CompactChartMaxPixels,
                "Compact chart maximum pixel area must be non-negative.");
        }

        if (options.MinLineBarSpacingPx <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MinLineBarSpacingPx,
                "Minimum line bar spacing must be positive.");
        }
    }

    private static ResolvedChrome ResolveChrome(AiChartLayoutOptions options)
    {
        AiChartMinimalOptions minimal = options.ResolveMinimalOptions();
        if (minimal.PaddingPx < 0 || minimal.PaddingPx > AiChartMinimalOptions.MaxPaddingPx)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                minimal.PaddingPx,
                $"Minimal paddingPx must be between 0 and {AiChartMinimalOptions.MaxPaddingPx}.");
        }

        int pad = minimal.PaddingPx;
        bool hasAnyAxis = minimal.IncludePriceAxis || minimal.IncludeTimeAxis;
        int marginLeft = hasAnyAxis ? Math.Max(pad, AiChartImageStyle.MarginLeftPx) : pad;
        int marginRight = minimal.IncludePriceAxis ? AiChartImageStyle.MarginRightPx : pad;
        int marginTop = hasAnyAxis ? Math.Max(pad, AiChartImageStyle.MarginTopPx) : pad;
        int marginBottom = minimal.IncludeTimeAxis ? AiChartImageStyle.MarginBottomPx : pad;

        return new ResolvedChrome(
            marginLeft,
            marginRight,
            marginTop,
            marginBottom,
            minimal.IncludePriceAxis,
            minimal.IncludeTimeAxis,
            minimal.IncludeLegend,
            minimal.IncludeGrid);
    }

    private static IChartPanelComposition SelectComposition(AiChartLayoutOptions options)
        => options.SeriesType == AiChartPrimarySeriesType.None
            ? IndicatorOnlyPanelComposition.Instance
            : StandardPanelComposition.Instance;

    private static bool AllPanelsHavePositiveHeight(AiChartPanelRect[] panels)
    {
        for (int i = 0; i < panels.Length; i++)
        {
            if (panels[i].HeightPx < 1)
            {
                return false;
            }
        }

        return panels.Length > 0;
    }

    private static void ValidateHeaderHeight(int headerHeightPx)
    {
        if (headerHeightPx < 0 || headerHeightPx > MaxHeaderHeightPx)
        {
            throw new ArgumentOutOfRangeException(
                nameof(headerHeightPx),
                headerHeightPx,
                $"Header height must be between 0 and {MaxHeaderHeightPx} pixels.");
        }
    }

    private static int RequiredHeight(
        List<(AiChartPanelKind Kind, double Weight, int MinHeight)> specs,
        int headerHeightPx,
        int minImageHeightPx,
        int marginTopPx,
        int marginBottomPx)
    {
        ValidateHeaderHeight(headerHeightPx);

        int height = checked(minImageHeightPx + headerHeightPx);
        while (Split(height, specs, headerHeightPx, marginTopPx, marginBottomPx) is null)
        {
            height = checked(height + 1);
        }

        return height;
    }

    private static AiChartPanelRect[]? Split(
        int heightPx,
        List<(AiChartPanelKind Kind, double Weight, int MinHeight)> specs,
        int headerHeightPx,
        int marginTopPx,
        int marginBottomPx)
    {
        int inner = heightPx - headerHeightPx - marginTopPx - marginBottomPx - AiChartImageStyle.PanelGapPx * (specs.Count - 1);
        if (inner <= 0)
        {
            return null;
        }

        double weightSum = 0;
        for (int i = 0; i < specs.Count; i++)
        {
            weightSum += specs[i].Weight;
        }

        var panels = new AiChartPanelRect[specs.Count];
        double running = 0;
        for (int i = 0; i < specs.Count; i++)
        {
            int start = (int)Math.Round(inner * running / weightSum, MidpointRounding.AwayFromZero);
            running += specs[i].Weight;
            int end = (int)Math.Round(inner * running / weightSum, MidpointRounding.AwayFromZero);
            int top = headerHeightPx + marginTopPx + start + i * AiChartImageStyle.PanelGapPx;
            panels[i] = new AiChartPanelRect(specs[i].Kind, top, top + (end - start));
            if (end - start < specs[i].MinHeight)
            {
                return null;
            }
        }

        return panels;
    }
}

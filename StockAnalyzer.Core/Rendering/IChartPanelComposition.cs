using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Strategy defining which vertical panels compose a chart image and their relative weights and minimum heights.
/// </summary>
internal interface IChartPanelComposition
{
    /// <summary>Whether this composition includes a primary price panel at index 0.</summary>
    bool HasPricePanel { get; }

    /// <summary>Builds the ordered vertical panel specifications.</summary>
    List<(AiChartPanelKind Kind, double Weight, int MinHeight)> BuildPanelSpecs(
        bool includeVolume,
        int oscillatorCount,
        bool isCompact);
}

/// <summary>
/// Standard chart panel composition: primary price panel, optional volume panel, and 0..MaxOscillatorPanels oscillator panels.
/// </summary>
internal sealed class StandardPanelComposition : IChartPanelComposition
{
    public static readonly StandardPanelComposition Instance = new();

    private StandardPanelComposition()
    {
    }

    public bool HasPricePanel => true;

    public List<(AiChartPanelKind Kind, double Weight, int MinHeight)> BuildPanelSpecs(
        bool includeVolume,
        int oscillatorCount,
        bool isCompact)
    {
        if (oscillatorCount < 0 || oscillatorCount > AiChartImageStyle.MaxOscillatorPanels)
        {
            throw new ArgumentOutOfRangeException(
                nameof(oscillatorCount),
                oscillatorCount,
                $"At most {AiChartImageStyle.MaxOscillatorPanels} oscillator panels.");
        }

        int minPriceHeight = isCompact ? 1 : AiChartImageStyle.MinPricePanelHeightPx;
        int minSubHeight = isCompact ? 1 : AiChartImageStyle.MinSubPanelHeightPx;

        var specs = new List<(AiChartPanelKind, double, int)>(1 + (includeVolume ? 1 : 0) + oscillatorCount)
        {
            (AiChartPanelKind.Price, AiChartImageStyle.PricePanelWeight, minPriceHeight),
        };

        if (includeVolume)
        {
            specs.Add((AiChartPanelKind.Volume, AiChartImageStyle.VolumePanelWeight, minSubHeight));
        }

        for (int i = 0; i < oscillatorCount; i++)
        {
            specs.Add((AiChartPanelKind.Oscillator, AiChartImageStyle.OscillatorPanelWeight, minSubHeight));
        }

        return specs;
    }
}

/// <summary>
/// Indicator-only panel composition: a single full-height indicator panel with no price panel and no 120 px price-panel floor.
/// </summary>
internal sealed class IndicatorOnlyPanelComposition : IChartPanelComposition
{
    public static readonly IndicatorOnlyPanelComposition Instance = new();

    private IndicatorOnlyPanelComposition()
    {
    }

    public bool HasPricePanel => false;

    public List<(AiChartPanelKind Kind, double Weight, int MinHeight)> BuildPanelSpecs(
        bool includeVolume,
        int oscillatorCount,
        bool isCompact)
    {
        return new List<(AiChartPanelKind, double, int)>(1)
        {
            (AiChartPanelKind.Oscillator, 1.0, 1),
        };
    }
}

using System.ComponentModel;
using StockAnalyzer.Core.Drawing.Values;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreGannMapParameter : CoreIndicatorParameterBase
{
    public const int DefaultTimeRatio = 1, DefaultPriceRatio = 1, DefaultSquareStep = 1;
    private int _timeRatio = DefaultTimeRatio, _priceRatio = DefaultPriceRatio, _squareStep = DefaultSquareStep;

    [DisplayName("Time Ratio")]
    [Description("Gann fan time multiplier (1 to 8 from the canonical 1x8..8x1 angle table).")]
    [CoreParameterRange(1, 8)]
    public int TimeRatio { get => _timeRatio; set => SetProperty(ref _timeRatio, value); }
    [DisplayName("Price Ratio")]
    [Description("Gann fan price multiplier (1 to 8 from the canonical 1x8..8x1 angle table).")]
    [CoreParameterRange(1, 8)]
    public int PriceRatio { get => _priceRatio; set => SetProperty(ref _priceRatio, value); }
    [DisplayName("Square Step (45°)")]
    [Description("Square of Nine 45-degree step index (1 = 45° up to 8 = 360°).")]
    [CoreParameterRange(1, 8)]
    public int SquareStep { get => _squareStep; set => SetProperty(ref _squareStep, value); }

    public override string GetDisplayName(string indicatorType) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{indicatorType} ({TimeRatio}:{PriceRatio}, {SquareStep})");
    public override void Validate()
    {
        if (SquareStep < 1 || SquareStep > GannSquareOfNineValues.Factors.Length)
            throw new ArgumentOutOfRangeException(nameof(SquareStep));
        foreach (var pair in GannFanValues.Ratios)
            if (pair == (TimeRatio, PriceRatio)) return;
        throw new ArgumentOutOfRangeException(nameof(TimeRatio), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Unsupported time:price ratio {TimeRatio}:{PriceRatio}."));
    }
}

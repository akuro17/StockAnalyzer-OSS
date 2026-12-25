using System.ComponentModel;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreFibonacciMapParameter : CoreIndicatorParameterBase
{
    public const decimal DefaultRetracement = 0.618m, DefaultExtension = 1.618m;
    internal const int FirstTimeBar = 1, SecondTimeBar = 2, LastTimeBar = 89;
    private decimal _retracementRatio = DefaultRetracement, _extensionRatio = DefaultExtension;

    [DisplayName("Retracement Ratio")]
    [Description("Retracement of the confirmed impulse: 0.236, 0.382, 0.5, 0.618 or 0.786.")]
    [CoreParameterRange(0.236, 0.786)]
    public decimal RetracementRatio { get => _retracementRatio; set => SetProperty(ref _retracementRatio, value); }

    [DisplayName("Extension Ratio")]
    [Description("Extension from the third confirmed pivot: 1, 1.272, 1.618 or 2.618.")]
    [CoreParameterRange(1.0, 2.618)]
    public decimal ExtensionRatio { get => _extensionRatio; set => SetProperty(ref _extensionRatio, value); }

    public override string GetDisplayName(string indicatorType) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{indicatorType} ({RetracementRatio}, {ExtensionRatio})");
    public override void Validate()
    {
        if (RetracementRatio is not (0.236m or 0.382m or 0.5m or DefaultRetracement or 0.786m))
            throw new ArgumentOutOfRangeException(nameof(RetracementRatio));
        if (ExtensionRatio is not (1m or 1.272m or DefaultExtension or 2.618m))
            throw new ArgumentOutOfRangeException(nameof(ExtensionRatio));
    }
}

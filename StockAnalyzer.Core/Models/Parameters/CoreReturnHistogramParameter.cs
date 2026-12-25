using System.ComponentModel;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreReturnHistogramParameter : CoreIndicatorParameterBase
{
    public const int ReturnCount = 100;
    public const int BinCount = 10;
    public const int MinimumBin = 0;
    public const int MaximumBin = BinCount - 1;
    public const int DefaultBin = MinimumBin;

    private int _selectedBin = DefaultBin;

    [CoreParameterRange(MinimumBin, MaximumBin)]
    [DisplayName("Selected Bin")]
    [Description("Zero-based bin of the rolling return distribution, ordered low to high.")]
    [Category("Estimation")]
    public int SelectedBin
    {
        get => _selectedBin;
        set => SetProperty(ref _selectedBin, value);
    }

    public override string GetDisplayName(string indicatorType) => $"{indicatorType} ({SelectedBin})";
    public override int GetRequiredWarmupBars() => ReturnCount + 1;
    public override void Validate() => ThrowIfOutOfRange(SelectedBin, MinimumBin, MaximumBin, nameof(SelectedBin));
}

using System.ComponentModel;

namespace StockAnalyzer.Core.Models.Parameters;

public sealed class CoreCausalHaarParameter : CoreIndicatorParameterBase
{
    public const int MinLevel = 1, MaxLevel = 8, DefaultLevel = 2;
    internal const int MaxChunkLength = 10000;
    private int _level = DefaultLevel;

    [CoreParameterRange(MinLevel, MaxLevel)]
    [DisplayName("Level")]
    [Description("Final decomposition level of the one-sided, undecimated Haar transform.")]
    [Category("Estimation")]
    public int Level
    {
        get => _level;
        set => SetProperty(ref _level, value);
    }

    public override string GetDisplayName(string indicatorType) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{indicatorType} ({Level})");
    public override int GetRequiredWarmupBars() => 1 << Level;
    public override void Validate() => ThrowIfOutOfRange(Level, MinLevel, MaxLevel, nameof(Level));
}

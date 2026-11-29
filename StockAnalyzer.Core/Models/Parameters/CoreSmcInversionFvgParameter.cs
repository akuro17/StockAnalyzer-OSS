using System;
using System.ComponentModel;
using StockAnalyzer.Core.Models.Smc;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Parameters of the SMC Inversion FVG (IFVG) flag indicator.
/// Shared FVG / IFVG settings live in <see cref="CoreSmcFvgParameterBase"/>.
/// Excludes <see cref="SmcFvgFillMode"/> per DEC-W2 (closing breaks are evaluated against immutable original bounds).
/// NEVER rename or move: the class name is the JSON type discriminator of the workspace.
/// </summary>
public class CoreSmcInversionFvgParameter : CoreSmcFvgParameterBase
{
    private SmcIfvgSignalMode _ifvgSignalMode = PatternFlagParameterLimits.SmcIfvgSignalModeDefault;

    [DisplayName("IFVG Signal Mode")]
    [Description("When Inversion FVG flags emit: On Inversion (closing break bar) or On Retest.")]
    [Category("Trigger")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public SmcIfvgSignalMode IfvgSignalMode
    {
        get => _ifvgSignalMode;
        set => SetProperty(ref _ifvgSignalMode, value);
    }

    public override void Validate()
    {
        base.Validate();
        if (!Enum.IsDefined(IfvgSignalMode)) throw new ArgumentOutOfRangeException(nameof(IfvgSignalMode));
    }
}

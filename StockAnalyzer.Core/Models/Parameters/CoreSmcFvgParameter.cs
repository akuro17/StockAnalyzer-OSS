using System;
using System.ComponentModel;
using StockAnalyzer.Core.Models.Smc;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Parameters of the SMC Fair Value Gap (FVG) flag indicator.
/// Shared FVG / IFVG settings live in <see cref="CoreSmcFvgParameterBase"/>.
/// NEVER rename or move: the class name is the JSON type discriminator of the workspace.
/// </summary>
public class CoreSmcFvgParameter : CoreSmcFvgParameterBase
{
    private SmcFvgFillMode _fillMode = PatternFlagParameterLimits.SmcFvgFillModeDefault;
    private SmcFvgSignalMode _fvgSignalMode = PatternFlagParameterLimits.SmcFvgSignalModeDefault;

    [DisplayName("Fill Mode")]
    [Description("How Fair Value Gap mitigation/fill completion is evaluated (Full, Half Consequent Encroachment, or Dynamic Shrink).")]
    [Category("General")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public SmcFvgFillMode FillMode
    {
        get => _fillMode;
        set => SetProperty(ref _fillMode, value);
    }

    [DisplayName("FVG Signal Mode")]
    [Description("When FVG flags emit: On Creation (3rd bar completion) or On Touch (mitigation retest).")]
    [Category("Trigger")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public SmcFvgSignalMode FvgSignalMode
    {
        get => _fvgSignalMode;
        set => SetProperty(ref _fvgSignalMode, value);
    }

    public override void Validate()
    {
        base.Validate();
        if (!Enum.IsDefined(FillMode)) throw new ArgumentOutOfRangeException(nameof(FillMode));
        if (!Enum.IsDefined(FvgSignalMode)) throw new ArgumentOutOfRangeException(nameof(FvgSignalMode));
    }
}

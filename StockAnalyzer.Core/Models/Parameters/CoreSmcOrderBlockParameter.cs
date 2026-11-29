using System;
using System.ComponentModel;
using StockAnalyzer.Core.Models.Smc;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Parameters of the SMC Order Block flag indicator.
/// Shared Order Block / Breaker settings live in <see cref="CoreSmcOrderBlockParameterBase"/>.
/// NEVER rename or move: the class name is the JSON type discriminator of the workspace.
/// </summary>
public class CoreSmcOrderBlockParameter : CoreSmcOrderBlockParameterBase
{
    private SmcObSignalMode _obSignalMode = PatternFlagParameterLimits.SmcObSignalModeDefault;

    [DisplayName("Order Block Signal Mode")]
    [Description("When Order Block flags emit: On Touch (retest) or On Creation (structural break bar).")]
    [Category("Trigger")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public SmcObSignalMode ObSignalMode
    {
        get => _obSignalMode;
        set => SetProperty(ref _obSignalMode, value);
    }

    public override void Validate()
    {
        base.Validate();
        if (!Enum.IsDefined(ObSignalMode)) throw new ArgumentOutOfRangeException(nameof(ObSignalMode));
    }
}

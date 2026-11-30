using System;
using System.ComponentModel;
using StockAnalyzer.Core.Models.Smc;

namespace StockAnalyzer.Core.Models.Parameters;

/// <summary>
/// Parameters of the SMC Breaker Block flag indicator.
/// Shared Order Block / Breaker settings live in <see cref="CoreSmcOrderBlockParameterBase"/>.
/// NEVER rename or move: the class name is the JSON type discriminator of the workspace.
/// </summary>
public class CoreSmcBreakerBlockParameter : CoreSmcOrderBlockParameterBase
{
    private int _sweepPrecedenceWindowBars = PatternFlagParameterLimits.SmcSweepPrecedenceWindowDefault;
    private SmcBreakerSignalMode _breakerSignalMode = PatternFlagParameterLimits.SmcBreakerSignalModeDefault;

    [DisplayName("Sweep Precedence Window (bars)")]
    [Description("Lookback window before a structural break during which a same-direction liquidity sweep qualifies an Order Block for Breaker promotion. The internal sweep and displacement checks use the default Liquidity Sweep and MSS thresholds and this indicator's ATR Period, not the settings of separate indicators. Unit: bars.")]
    [Category("Duration")]
    [CoreParameterRange(PatternFlagParameterLimits.SmcSweepPrecedenceWindowMin, PatternFlagParameterLimits.SmcSweepPrecedenceWindowMax)]
    public int SweepPrecedenceWindowBars
    {
        get => _sweepPrecedenceWindowBars;
        set => SetProperty(ref _sweepPrecedenceWindowBars, value);
    }

    [DisplayName("Breaker Signal Mode")]
    [Description("When Breaker Block flags emit: On Touch (retest) or On Flip (promotion bar).")]
    [Category("Trigger")]
    [EnumDisplaySort(SortAlphabetically = false)]
    public SmcBreakerSignalMode BreakerSignalMode
    {
        get => _breakerSignalMode;
        set => SetProperty(ref _breakerSignalMode, value);
    }

    public override void Validate()
    {
        base.Validate();
        if (!Enum.IsDefined(BreakerSignalMode)) throw new ArgumentOutOfRangeException(nameof(BreakerSignalMode));
        ThrowIfOutOfRange(SweepPrecedenceWindowBars, PatternFlagParameterLimits.SmcSweepPrecedenceWindowMin, PatternFlagParameterLimits.SmcSweepPrecedenceWindowMax, nameof(SweepPrecedenceWindowBars));
    }
}

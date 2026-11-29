using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Smc;

/// <summary>SMC Market Structure Shift with Displacement (<see cref="SmcAnalysisEngine.RunMss"/>).</summary>
[StockAnalyzerIndicator(IndicatorType.SmcMarketStructureShift)]
public sealed class CoreSmcMarketStructureShiftIndicator : CorePatternEngineIndicatorBase
{
    private CoreSmcMssParameter _parameter = new();

    public CoreSmcMarketStructureShiftIndicator()
        : base(PatternFlagIndicatorCatalog.Get(IndicatorType.SmcMarketStructureShift))
    {
    }

    /// <summary>The <c>Main</c> series (0m / 1m) under its own name (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Main => _values;

    /// <summary>The <c>Direction</c> series (-1m, 0m, +1m): tie-broken side for Screener and Backtest (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Direction => DirectionValues;

    /// <summary>Bullish Market Structure Shift with Displacement (+1m).</summary>
    public IReadOnlyList<decimal?> BullishMss => BullishValues;

    /// <summary>Bearish Market Structure Shift with Displacement (-1m).</summary>
    public IReadOnlyList<decimal?> BearishMss => BearishValues;

    protected override int MinBars => _parameter.ComputeRuntimeMinBars();

    protected override PatternDirectionMode DirectionMode => _parameter.DirectionMode;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreSmcMssParameter p)
        {
            _parameter = p;
        }
    }

    protected override PatternBarResult[] RunEngine(PatternSeriesContext context, CancellationToken cancellationToken)
        => SmcAnalysisEngine.RunMss(context, _parameter, cancellationToken);
}

/// <summary>SMC Liquidity Sweep — Single Swing, Equal Highs/Lows, and Inducement (<see cref="SmcAnalysisEngine.RunLiquiditySweep"/>).</summary>
[StockAnalyzerIndicator(IndicatorType.SmcLiquiditySweep)]
public sealed class CoreSmcLiquiditySweepIndicator : CorePatternEngineIndicatorBase
{
    private CoreSmcLiquiditySweepParameter _parameter = new();

    public CoreSmcLiquiditySweepIndicator()
        : base(PatternFlagIndicatorCatalog.Get(IndicatorType.SmcLiquiditySweep))
    {
    }

    /// <summary>The <c>Main</c> series (0m / 1m) under its own name (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Main => _values;

    /// <summary>The <c>Direction</c> series (-1m, 0m, +1m): tie-broken side for Screener and Backtest (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Direction => DirectionValues;

    /// <summary>Bullish Liquidity Sweep (+1m).</summary>
    public IReadOnlyList<decimal?> BullishSweep => BullishValues;

    /// <summary>Bearish Liquidity Sweep (-1m).</summary>
    public IReadOnlyList<decimal?> BearishSweep => BearishValues;

    protected override int MinBars => _parameter.ComputeRuntimeMinBars();

    protected override PatternDirectionMode DirectionMode => _parameter.DirectionMode;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreSmcLiquiditySweepParameter p)
        {
            _parameter = p;
        }
    }

    protected override PatternBarResult[] RunEngine(PatternSeriesContext context, CancellationToken cancellationToken)
        => SmcAnalysisEngine.RunLiquiditySweep(context, _parameter, cancellationToken);
}

/// <summary>SMC Order Block — Demand and Supply Zones (<see cref="SmcAnalysisEngine.RunOrderBlock"/>).</summary>
[StockAnalyzerIndicator(IndicatorType.SmcOrderBlock)]
public sealed class CoreSmcOrderBlockIndicator : CorePatternEngineIndicatorBase
{
    private CoreSmcOrderBlockParameter _parameter = new();

    public CoreSmcOrderBlockIndicator()
        : base(PatternFlagIndicatorCatalog.Get(IndicatorType.SmcOrderBlock))
    {
    }

    /// <summary>The <c>Main</c> series (0m / 1m) under its own name (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Main => _values;

    /// <summary>The <c>Direction</c> series (-1m, 0m, +1m): tie-broken side for Screener and Backtest (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Direction => DirectionValues;

    /// <summary>Demand Order Block (+1m).</summary>
    public IReadOnlyList<decimal?> DemandOb => BullishValues;

    /// <summary>Supply Order Block (-1m).</summary>
    public IReadOnlyList<decimal?> SupplyOb => BearishValues;

    protected override int MinBars => _parameter.ComputeRuntimeMinBars();

    protected override PatternDirectionMode DirectionMode => _parameter.DirectionMode;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreSmcOrderBlockParameter p)
        {
            _parameter = p;
        }
    }

    protected override PatternBarResult[] RunEngine(PatternSeriesContext context, CancellationToken cancellationToken)
        => SmcAnalysisEngine.RunOrderBlock(context, _parameter, cancellationToken);
}

/// <summary>SMC Breaker Block — Mitigated Order Blocks with Polarity Flip (<see cref="SmcAnalysisEngine.RunBreakerBlock"/>).</summary>
[StockAnalyzerIndicator(IndicatorType.SmcBreakerBlock)]
public sealed class CoreSmcBreakerBlockIndicator : CorePatternEngineIndicatorBase
{
    private CoreSmcBreakerBlockParameter _parameter = new();

    public CoreSmcBreakerBlockIndicator()
        : base(PatternFlagIndicatorCatalog.Get(IndicatorType.SmcBreakerBlock))
    {
    }

    /// <summary>The <c>Main</c> series (0m / 1m) under its own name (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Main => _values;

    /// <summary>The <c>Direction</c> series (-1m, 0m, +1m): tie-broken side for Screener and Backtest (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Direction => DirectionValues;

    /// <summary>Bullish Breaker Block (+1m).</summary>
    public IReadOnlyList<decimal?> BullishBreaker => BullishValues;

    /// <summary>Bearish Breaker Block (-1m).</summary>
    public IReadOnlyList<decimal?> BearishBreaker => BearishValues;

    protected override int MinBars => _parameter.ComputeRuntimeMinBars();

    protected override PatternDirectionMode DirectionMode => _parameter.DirectionMode;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreSmcBreakerBlockParameter p)
        {
            _parameter = p;
        }
    }

    protected override PatternBarResult[] RunEngine(PatternSeriesContext context, CancellationToken cancellationToken)
        => SmcAnalysisEngine.RunBreakerBlock(context, _parameter, cancellationToken);
}

/// <summary>SMC Fair Value Gap — 3-Bar Imbalance Zones (<see cref="SmcAnalysisEngine.RunFairValueGap"/>).</summary>
[StockAnalyzerIndicator(IndicatorType.SmcFairValueGap)]
public sealed class CoreSmcFairValueGapIndicator : CorePatternEngineIndicatorBase
{
    private CoreSmcFvgParameter _parameter = new();

    public CoreSmcFairValueGapIndicator()
        : base(PatternFlagIndicatorCatalog.Get(IndicatorType.SmcFairValueGap))
    {
    }

    /// <summary>The <c>Main</c> series (0m / 1m) under its own name (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Main => _values;

    /// <summary>The <c>Direction</c> series (-1m, 0m, +1m): tie-broken side for Screener and Backtest (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Direction => DirectionValues;

    /// <summary>Bullish Fair Value Gap (+1m).</summary>
    public IReadOnlyList<decimal?> BullishFvg => BullishValues;

    /// <summary>Bearish Fair Value Gap (-1m).</summary>
    public IReadOnlyList<decimal?> BearishFvg => BearishValues;

    protected override int MinBars => _parameter.ComputeRuntimeMinBars();

    protected override PatternDirectionMode DirectionMode => _parameter.DirectionMode;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreSmcFvgParameter p)
        {
            _parameter = p;
        }
    }

    protected override PatternBarResult[] RunEngine(PatternSeriesContext context, CancellationToken cancellationToken)
        => SmcAnalysisEngine.RunFairValueGap(context, _parameter, cancellationToken);
}

/// <summary>SMC Inversion FVG — Mitigated Fair Value Gaps with Polarity Flip (<see cref="SmcAnalysisEngine.RunInversionFvg"/>).</summary>
[StockAnalyzerIndicator(IndicatorType.SmcInversionFvg)]
public sealed class CoreSmcInversionFvgIndicator : CorePatternEngineIndicatorBase
{
    private CoreSmcInversionFvgParameter _parameter = new();

    public CoreSmcInversionFvgIndicator()
        : base(PatternFlagIndicatorCatalog.Get(IndicatorType.SmcInversionFvg))
    {
    }

    /// <summary>The <c>Main</c> series (0m / 1m) under its own name (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Main => _values;

    /// <summary>The <c>Direction</c> series (-1m, 0m, +1m): tie-broken side for Screener and Backtest (hidden on chart and Data tab).</summary>
    public IReadOnlyList<decimal?> Direction => DirectionValues;

    /// <summary>Bullish Inversion FVG (+1m).</summary>
    public IReadOnlyList<decimal?> BullishIfvg => BullishValues;

    /// <summary>Bearish Inversion FVG (-1m).</summary>
    public IReadOnlyList<decimal?> BearishIfvg => BearishValues;

    protected override int MinBars => _parameter.ComputeRuntimeMinBars();

    protected override PatternDirectionMode DirectionMode => _parameter.DirectionMode;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreSmcInversionFvgParameter p)
        {
            _parameter = p;
        }
    }

    protected override PatternBarResult[] RunEngine(PatternSeriesContext context, CancellationToken cancellationToken)
        => SmcAnalysisEngine.RunInversionFvg(context, _parameter, cancellationToken);
}

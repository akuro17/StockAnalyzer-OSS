using System.ComponentModel;

namespace StockAnalyzer.Core.Models.Smc;

/// <summary>Directional polarity for SMC pools, zones, and signals (explicit integer wire contract).</summary>
public enum SmcDirection : int
{
    Bullish = 1,
    Bearish = -1,
}

/// <summary>Classification of causal liquidity pools tracked by <c>SmcAnalysisEngine</c>.</summary>
public enum SmcLiquidityType : int
{
    SingleHigh = 1,
    SingleLow = 2,
    EqualHighs = 3,
    EqualLows = 4,
    Inducement = 5,
}

/// <summary>Lifecycle state of a liquidity pool in Table A.</summary>
public enum SmcLiquidityStatus : int
{
    Active = 0,
    Swept = 1,
    Consumed = 2,
    Expired = 3,
    PendingSweep = 4,
}

/// <summary>Classification of institutional zone records in Table B.</summary>
public enum SmcZoneType : int
{
    DemandOrderBlock = 1,
    SupplyOrderBlock = 2,
    BreakerBlock = 3,
    FairValueGap = 4,
    InversionFvg = 5,
}

/// <summary>Lifecycle state of an institutional zone in Table B.</summary>
public enum SmcZoneStatus : int
{
    Active = 0,
    Touched = 1,
    PartialFill = 2,
    Filled = 3,
    Invalidated = 4,
    Breaker = 5,
    Inverted = 6,
    Expired = 7,
}

/// <summary>Price bounds used when constructing an Order Block zone from its origin candle.</summary>
public enum SmcZoneRangeMode : int
{
    [Description("Full Candle (High–Low)")]
    FullCandle = 0,

    [Description("Body Only (Open–Close)")]
    BodyOnly = 1,
}

/// <summary>Mitigation fill criterion for Fair Value Gaps.</summary>
public enum SmcFvgFillMode : int
{
    [Description("Full Fill (100%)")]
    Full = 0,

    [Description("Consequent Encroachment (50%)")]
    HalfConsequentEncroachment = 1,

    [Description("Dynamic Shrink")]
    DynamicShrink = 2,
}

/// <summary>Signal emission trigger for Order Blocks.</summary>
public enum SmcObSignalMode : int
{
    [Description("On Touch")]
    OnTouch = 0,

    [Description("On Creation")]
    OnCreation = 1,
}

/// <summary>Signal emission trigger for Breaker Blocks.</summary>
public enum SmcBreakerSignalMode : int
{
    [Description("On Touch")]
    OnTouch = 0,

    [Description("On Flip")]
    OnFlip = 1,
}

/// <summary>Signal emission trigger for Fair Value Gaps.</summary>
public enum SmcFvgSignalMode : int
{
    [Description("On Creation")]
    OnCreation = 0,

    [Description("On Touch")]
    OnTouch = 1,
}

/// <summary>Signal emission trigger for Inversion Fair Value Gaps.</summary>
public enum SmcIfvgSignalMode : int
{
    [Description("On Inversion")]
    OnInversion = 0,

    [Description("On Retest")]
    OnRetest = 1,
}

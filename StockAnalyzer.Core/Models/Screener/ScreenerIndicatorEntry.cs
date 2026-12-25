using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Screener;

namespace StockAnalyzer.Core.Models.Screener;

/// <summary>
/// Represents a registered screening condition entry.
/// Can compare a Left-hand Indicator against either a scalar Numeric Value
/// or a Right-hand Indicator, each with independent TimeFrames and Offsets.
/// </summary>
public partial class ScreenerIndicatorEntry : ObservableObject, IScreeningCondition
{
    public string Name => DisplayName;

    public bool IsMet(IReadOnlyList<CandleData> candles)
    {
        return IsMet(candles, default);
    }

    public bool IsMet(IReadOnlyList<CandleData> candles, Portfolio.TickerMetadata metadata)
        => IsMet(candles, metadata, null);

    /// <summary>
    /// <see cref="IsMet(IReadOnlyList{CandleData}, Portfolio.TickerMetadata)"/> with the bars of the comparison symbols the indicators that compare two
    /// tickers read; null keeps them without a value (the Screener tab's rule).
    /// </summary>
    public bool IsMet(IReadOnlyList<CandleData> candles, Portfolio.TickerMetadata metadata, IScreenerSecondaryCandles? secondary)
        => IsMet(candles, metadata, secondary, symbol: null, evaluationContext: null);

    /// <summary>
    /// Evaluates this entry against <paramref name="candles"/>, <paramref name="metadata"/>, comparison symbol bars <paramref name="secondary"/>,
    /// evaluated <paramref name="symbol"/>, and optional cross-sectional <paramref name="evaluationContext"/>.
    /// </summary>
    public bool IsMet(
        IReadOnlyList<CandleData> candles,
        Portfolio.TickerMetadata metadata,
        IScreenerSecondaryCandles? secondary,
        string? symbol,
        IScreenerEvaluationContext? evaluationContext = null)
    {
        if (candles == null || candles.Count == 0) return false;

        // Text conditions compare the metadata text of a Column with the typed text.
        if (TargetMode == RightHandTargetMode.StringValue)
        {
            return ScreenerTextFields.IsMet(
                Operator,
                ScreenerTextFields.ResolveFieldName(LeftHand),
                ScreenerValueExtractor.Default.ExtractStringValue(LeftHand, metadata),
                RightStringValue);
        }

        (decimal? leftValNullable, bool leftIsLowerBound) = ScreenerValueExtractor.Default.ExtractValueWithLowerBound(
            LeftHand, candles, metadata, secondary, symbol, evaluationContext);
        if (!leftValNullable.HasValue) return false;

        (decimal? rightValNullable, bool rightIsLowerBound) = TargetMode == RightHandTargetMode.NumericValue
            ? (RightNumericValue, false)
            : ScreenerValueExtractor.Default.ExtractValueWithLowerBound(RightHand, candles, metadata, secondary, symbol, evaluationContext);
        if (!rightValNullable.HasValue) return false;

        return ScreenerComparison.Compare(Operator, leftValNullable.Value, leftIsLowerBound, rightValNullable.Value, rightIsLowerBound);
    }

    public ValueTask<bool> IsMetAsync(IReadOnlyList<CandleData> candles)
    {
        return ValueTask.FromResult(IsMet(candles));
    }

    public ValueTask<bool> IsMetAsync(IReadOnlyList<CandleData> candles, Portfolio.TickerMetadata metadata)
    {
        return ValueTask.FromResult(IsMet(candles, metadata));
    }

    public ValueTask<bool> IsMetAsync(IReadOnlyList<CandleData> candles, Portfolio.TickerMetadata metadata, IScreenerSecondaryCandles? secondary)
    {
        return ValueTask.FromResult(IsMet(candles, metadata, secondary));
    }

    public ValueTask<bool> IsMetAsync(
        IReadOnlyList<CandleData> candles,
        Portfolio.TickerMetadata metadata,
        IScreenerSecondaryCandles? secondary,
        string? symbol,
        IScreenerEvaluationContext? evaluationContext = null)
    {
        return ValueTask.FromResult(IsMet(candles, metadata, secondary, symbol, evaluationContext));
    }

    /// <summary>
    /// The evaluation in which each side reads the bars of its OWN time frame (<see cref="ScreenerIndicatorSideConfig.TimeFrame"/>) from <paramref name="bars"/>.
    /// A side that reads no bars (a fundamental Column) ignores its time frame. With only D1 sides the result equals
    /// <see cref="IsMet(IReadOnlyList{CandleData}, Portfolio.TickerMetadata, IScreenerSecondaryCandles?)"/> on the D1 bars. A side with no value (no bar at its Offset
    /// in its own frame, an unsupported frame, an indicator without a value) makes the entry not met.
    /// </summary>
    public bool IsMetOnBars(IScreenerBarSet bars, Portfolio.TickerMetadata metadata, IScreenerSecondaryCandles? secondary = null)
        => IsMetOnBars(bars, metadata, secondary, symbol: null, evaluationContext: null);

    public bool IsMetOnBars(
        IScreenerBarSet bars,
        Portfolio.TickerMetadata metadata,
        IScreenerSecondaryCandles? secondary,
        string? symbol,
        IScreenerEvaluationContext? evaluationContext = null)
    {
        ArgumentNullException.ThrowIfNull(bars);

        if (bars.Get(TimeFrame.D1).Count == 0) return false;

        if (TargetMode == RightHandTargetMode.StringValue)
        {
            return ScreenerTextFields.IsMet(
                Operator,
                ScreenerTextFields.ResolveFieldName(LeftHand),
                ScreenerValueExtractor.Default.ExtractStringValue(LeftHand, metadata),
                RightStringValue);
        }

        (decimal? left, bool leftIsLowerBound) = ValueOnBarsWithLowerBound(LeftHand, bars, metadata, secondary, symbol, evaluationContext);
        if (!left.HasValue) return false;

        (decimal? right, bool rightIsLowerBound) = TargetMode == RightHandTargetMode.NumericValue
            ? (RightNumericValue, false)
            : ValueOnBarsWithLowerBound(RightHand, bars, metadata, secondary, symbol, evaluationContext);
        if (!right.HasValue) return false;

        return ScreenerComparison.Compare(Operator, left.Value, leftIsLowerBound, right.Value, rightIsLowerBound);
    }

    public ValueTask<bool> IsMetOnBarsAsync(IScreenerBarSet bars, Portfolio.TickerMetadata metadata, IScreenerSecondaryCandles? secondary = null)
        => ValueTask.FromResult(IsMetOnBars(bars, metadata, secondary));

    public ValueTask<bool> IsMetOnBarsAsync(
        IScreenerBarSet bars,
        Portfolio.TickerMetadata metadata,
        IScreenerSecondaryCandles? secondary,
        string? symbol,
        IScreenerEvaluationContext? evaluationContext = null)
        => ValueTask.FromResult(IsMetOnBars(bars, metadata, secondary, symbol, evaluationContext));

    private static (decimal? Value, bool IsLowerBound) ValueOnBarsWithLowerBound(
        ScreenerIndicatorSideConfig side,
        IScreenerBarSet bars,
        Portfolio.TickerMetadata metadata,
        IScreenerSecondaryCandles? secondary,
        string? symbol,
        IScreenerEvaluationContext? evaluationContext)
    {
        TimeFrame frame = ScreenerSideFrames.FrameOf(side);
        if (!DataServiceTimeFrames.Supported.Contains(frame))
        {
            ScreenerValueExtractor.Default.Faults.Warn(ScreenerFaultLog.SiteIndicatorCalculate, $"Time frame '{frame}' is not served by the data layer; the side has no value.");
            return (null, false);
        }

        if (secondary is ScreenerComparisonFrames.Target target && ScreenerSideFrames.ReadsBars(side))
            return (target.Read(side, bars, metadata, symbol, evaluationContext), false);

        return ScreenerValueExtractor.Default.ExtractValueOnSideFrameWithLowerBound(side, bars.GetCore(frame), metadata, secondary, symbol, evaluationContext);
    }

    /// <summary>
    /// Uppercase identifier label (A, B, C...).
    /// </summary>
    [ObservableProperty]
    private string _label = string.Empty;

    /// <summary>
    /// Logical operator combining this condition with the next condition (And ∩ / Or ∪).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogicalOperatorSymbol))]
    private LogicalOperator _logicalOperator = LogicalOperator.And;

    /// <summary>
    /// Symbol representation of the logical operator ("∩" for AND, "∪" for OR).
    /// </summary>
    public string LogicalOperatorSymbol => LogicalOperator == LogicalOperator.Or ? "∪" : "∩";

    /// <summary>
    /// Left-hand indicator configuration (Source under comparison).
    /// </summary>
    public ScreenerIndicatorSideConfig LeftHand { get; set; } = new();

    /// <summary>
    /// Comparison operator (&gt;, &gt;=, &lt;, &lt;=, ==, !=, CrossAbove, CrossBelow).
    /// </summary>
    public ComparisonOperator Operator { get; set; } = ComparisonOperator.GreaterThan;

    /// <summary>
    /// Target mode for the right-hand side (NumericValue vs Indicator).
    /// </summary>
    public RightHandTargetMode TargetMode { get; set; } = RightHandTargetMode.NumericValue;

    /// <summary>
    /// Static numeric value when TargetMode is NumericValue.
    /// </summary>
    public decimal RightNumericValue { get; set; }

    /// <summary>
    /// Static string value when TargetMode is StringValue.
    /// </summary>
    public string RightStringValue { get; set; } = string.Empty;

    /// <summary>
    /// Right-hand indicator configuration (Target under comparison) when TargetMode is Indicator.
    /// </summary>
    public ScreenerIndicatorSideConfig RightHand { get; set; } = new();

    /// <summary>
    /// Category type of the catalog item (Indicator, Column, Criteria).
    /// </summary>
    public ScreenerItemCategoryType CategoryType { get; set; } = ScreenerItemCategoryType.Indicator;

    /// <summary>
    /// Gets whether this entry represents a Criteria item (where TimeFrame display is omitted).
    /// </summary>
    public bool IsCriteria => CategoryType == ScreenerItemCategoryType.Criteria;

    /// <summary>
    /// Accurate, human-readable display string for TimeFrame (e.g. Day, Week, Month).
    /// </summary>
    public string TimeFrameDisplayName => TimeFrame switch
    {
        TimeFrame.D1 => "Day",
        TimeFrame.W1 => "Week",
        TimeFrame.MN1 => "Month",
        TimeFrame.H1 => "1 Hour",
        TimeFrame.H4 => "4 Hours",
        TimeFrame.M5 => "5 Min",
        TimeFrame.M15 => "15 Min",
        TimeFrame.M30 => "30 Min",
        _ => TimeFrame.ToString()
    };

    private IEnumerable<object> NumericParameters => LeftHand.Parameters.Values.Where(v => v is not bool);

    /// <summary>
    /// Gets whether LeftHand has any numeric parameters (Period).
    /// </summary>
    public bool HasPeriod => NumericParameters.Any();

    /// <summary>
    /// Gets formatted period string (e.g. "14" or "12, 26, 9") for display in condition sub-row.
    /// </summary>
    public string PeriodDisplayName
    {
        get
        {
            var nums = NumericParameters.ToList();
            if (nums.Count == 0) return string.Empty;
            return string.Join(", ", nums);
        }
    }

    /// <summary>
    /// Whether this entry is enabled for screening.
    /// </summary>
    [ObservableProperty]
    private bool _isEnabled = true;

    // Backward-compatibility forwarding properties for LeftHand
    public IndicatorType IndicatorType
    {
        get => LeftHand.IndicatorType;
        set => LeftHand.IndicatorType = value;
    }

    public Dictionary<string, object> Parameters
    {
        get => LeftHand.Parameters;
        set => LeftHand.Parameters = value;
    }

    public TimeFrame TimeFrame
    {
        get => LeftHand.TimeFrame;
        set => LeftHand.TimeFrame = value;
    }

    public int Offset
    {
        get => LeftHand.Offset;
        set => LeftHand.Offset = value;
    }

    public string OutputName
    {
        get => LeftHand.OutputName;
        set => LeftHand.OutputName = value;
    }

    /// <summary>
    /// Display text representing the entire comparison condition.
    /// </summary>
    public string DisplayName
    {
        get
        {
            string leftStr = LeftHand.DisplayName;
            string opStr = Operator.ToSymbolString();
            if (TargetMode == RightHandTargetMode.NumericValue)
            {
                return $"{leftStr} {opStr} {RightNumericValue}";
            }
            if (TargetMode == RightHandTargetMode.StringValue)
            {
                return $"{leftStr} {opStr} \"{RightStringValue}\"";
            }
            return $"{leftStr} {opStr} {RightHand.DisplayName}";
        }
    }

    /// <summary>
    /// Creates a deep clone of this screener indicator entry.
    /// </summary>
    public ScreenerIndicatorEntry Clone()
    {
        return new ScreenerIndicatorEntry
        {
            Label = Label,
            LeftHand = LeftHand?.Clone() ?? new ScreenerIndicatorSideConfig(),
            Operator = Operator,
            TargetMode = TargetMode,
            RightNumericValue = RightNumericValue,
            RightStringValue = RightStringValue,
            RightHand = RightHand?.Clone() ?? new ScreenerIndicatorSideConfig(),
            CategoryType = CategoryType,
            LogicalOperator = LogicalOperator,
            IsEnabled = IsEnabled
        };
    }
}

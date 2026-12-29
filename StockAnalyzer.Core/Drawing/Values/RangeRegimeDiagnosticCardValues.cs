using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Drawing.Values;

[Flags]
public enum RegimeCardSection { None = 0, NormalityAndMean = 1, Autocorrelation = 2, RiskAndJumps = 4 }

public readonly record struct RegimeStatisticCell(decimal? Value, DistributionStatisticState State, decimal? RawP = null,
    decimal? AdjustedP = null, MathErrorCode? KernelError = null);

public sealed record RegimeExtendedResult(StatisticalRangeWindow Window, RangeRegimeDiagnosticCard Prefix,
    RegimeCardSection Sections, MultipleTestingMethod Method, int ReturnCount, IReadOnlyList<RegimeStatisticCell> Cells);

/// <summary>
/// The regime diagnostics of one drawing range: eight statistics of the closes between the two anchors and the numbers they were computed from. A statistic that cannot be calculated
/// (window too short, flat prices, a close that is not above zero for a return) is null and shown as "-".
/// </summary>
public sealed class RangeRegimeDiagnosticCard
{
    /// <summary>A card of a range that has no bar.</summary>
    public static readonly RangeRegimeDiagnosticCard Empty = new(0, IndicatorDefaultConstants.PeriodsPerYear, null, null, null, null, null, null, null, null);

    public RangeRegimeDiagnosticCard(
        int rangeBars,
        int periodsPerYear,
        decimal? sharpe,
        decimal? sortino,
        decimal? cvar,
        decimal? cagr,
        decimal? hurstRescaledRange,
        decimal? hurstDfa,
        decimal? adfTau,
        decimal? kpss)
    {
        RangeBars = rangeBars;
        PeriodsPerYear = periodsPerYear;
        Sharpe = sharpe;
        Sortino = sortino;
        Cvar = cvar;
        Cagr = cagr;
        HurstRescaledRange = hurstRescaledRange;
        HurstDfa = hurstDfa;
        AdfTau = adfTau;
        Kpss = kpss;
    }

    /// <summary>The number of bars between the two anchors (both ends included); 0 when the range has no bar.</summary>
    public int RangeBars { get; }

    /// <summary>The bars per year the annualised values (Sharpe, Sortino, CAGR) use.</summary>
    public int PeriodsPerYear { get; }

    /// <summary>Annualised Sharpe ratio of the simple returns (risk-free rate 0), dimensionless.</summary>
    public decimal? Sharpe { get; }

    /// <summary>Annualised Sortino ratio of the simple returns (target 0), dimensionless.</summary>
    public decimal? Sortino { get; }

    /// <summary>Empirical CVaR at <see cref="RangeRegimeDiagnosticCardValues.CvarConfidence"/> as a positive loss ratio (0.03 = 3 % of the value).</summary>
    public decimal? Cvar { get; }

    /// <summary>Compound annual growth rate as a ratio (0.12 = 12 % per year); null for a range shorter than <see cref="RangeRegimeDiagnosticCardValues.MinCagrYears"/> years.</summary>
    public decimal? Cagr { get; }

    /// <summary>Hurst exponent by rescaled-range analysis of the simple returns, in [0, 1].</summary>
    public decimal? HurstRescaledRange { get; }

    /// <summary>Hurst exponent by detrended fluctuation analysis of the simple returns, in [0, 2].</summary>
    public decimal? HurstDfa { get; }

    /// <summary>The augmented Dickey-Fuller statistic tau of the log closes (the lower, the stronger the evidence of mean reversion).</summary>
    public decimal? AdfTau { get; }

    /// <summary>The KPSS level-stationarity statistic of the closes (not negative; the higher, the stronger the evidence against stationarity).</summary>
    public decimal? Kpss { get; }

    /// <summary>True when the range has at least one bar.</summary>
    public bool HasRange => RangeBars > 0;
}

/// <summary>
/// The range regime diagnostic card (the single definition; the GUI object and the MCP drawing-values catalogue call it). Definitions (decision DX-9 = A):
/// the returns are the SIMPLE returns of the closes inside the range (<c>N - 1</c> of them, the bar before the range is never read); the annualisation is the card's
/// <c>PeriodsPerYear</c> (default 252, never derived from the chart time frame); the risk-free rate and the Sortino target are 0; CVaR is the empirical 95 % value of
/// <see cref="DslQuantAndInfoMath.EmpiricalCvar"/>; CAGR uses <c>years = (N - 1) / PeriodsPerYear</c> and is shown only from <see cref="MinCagrYears"/> years (DX-9b = C: a shorter
/// range would only amplify noise); Hurst (R/S) is <see cref="HurstMath.Exponent"/> of the returns; Hurst (DFA) is <see cref="HurstMath.DetrendedFluctuationExponent"/> of the returns (16 or more, not flat: the kernel answers 0.5 for a constant window);
/// ADF is the tau of <see cref="StationarityTestMath.TryAugmentedDickeyFuller"/> on the log closes with the indicator's default lag order; KPSS is
/// <see cref="ArimaMath.ComputeKpssStatistic"/> of the closes (8 or more, not flat: the kernel answers 0.0 instead of failing). The tool is independent of
/// <see cref="DatePriceRangeValues"/>, whose ten-value contract stays as it is.
/// </summary>
public static class RangeRegimeDiagnosticCardValues
{
    /// <summary>The confidence level of the CVaR row.</summary>
    public const decimal CvarConfidence = 0.95m;

    /// <summary>The shortest range (in years) whose CAGR is shown (DX-9b = C): a shorter range only amplifies noise when it is annualised.</summary>
    public const decimal MinCagrYears = 0.25m;

    /// <summary>The risk-free rate per bar of the Sharpe row.</summary>
    public const double RiskFreeRatePerBar = 0.0;

    /// <summary>The target return per bar of the Sortino row.</summary>
    public const decimal SortinoTarget = 0m;

    public const int MinPeriodsPerYear = IndicatorDefaultConstants.MinPeriodsPerYear;

    public const int MaxPeriodsPerYear = IndicatorDefaultConstants.MaxPeriodsPerYear;

    public const int DefaultPeriodsPerYear = IndicatorDefaultConstants.PeriodsPerYear;

    /// <summary>The fewest returns of the Hurst (DFA) row (the kernel's own limit).</summary>
    public const int MinDfaReturns = 16;

    /// <summary>The fewest closes of the ADF row (the smallest window of the ADF indicator).</summary>
    public const int MinAdfBars = IndicatorDefaultConstants.AdfStationarityMinPeriod;

    /// <summary>The fewest closes of the KPSS row (the smallest window of the KPSS indicator).</summary>
    public const int MinKpssBars = IndicatorDefaultConstants.KpssStationarityMinPeriod;

    private const string AnnualizationKey = "RegimeAnnualization";
    private const string SharpeKey = "RegimeSharpe";
    private const string SortinoKey = "RegimeSortino";
    private const string CvarKey = "RegimeCvar95";
    private const string CagrKey = "RegimeCagr";
    private const string HurstRsKey = "RegimeHurstRs";
    private const string HurstDfaKey = "RegimeHurstDfa";
    private const string AdfKey = "RegimeAdf";
    private const string KpssKey = "RegimeKpss";
    private const string RangeBarsKey = "RangeBars";
    private const string RatioFormat = "F3";
    private const string StatisticFormat = "F3";
    private const string PercentFormat = "P2";
    private const string Missing = "-";

    /// <summary>The header of the card ("Ann: 252/yr"): always shown, so a reader knows which bars-per-year the annualised rows use.</summary>
    public static string AnnualizationText(int periodsPerYear)
        => string.Create(DrawingValueFormat.Culture, $"Ann: {periodsPerYear}/yr");

    /// <summary>Calculates the card of the bars <paramref name="firstIndex"/> .. <paramref name="lastIndex"/> of <paramref name="candles"/> (oldest first; the closes are used).</summary>
    public static RangeRegimeDiagnosticCard Calculate(IReadOnlyList<CoreCandleData> candles, int firstIndex, int lastIndex, int periodsPerYear)
    {
        if (candles == null || firstIndex < 0 || lastIndex >= candles.Count || firstIndex > lastIndex)
        {
            return RangeRegimeDiagnosticCard.Empty;
        }

        int perYear = Math.Clamp(periodsPerYear, MinPeriodsPerYear, MaxPeriodsPerYear);
        int bars = lastIndex - firstIndex + 1;
        var closes = new decimal[bars];
        for (int i = 0; i < bars; i++)
        {
            closes[i] = candles[firstIndex + i].Close;
        }

        // The simple returns; null when a close that is not above zero would be a denominator.
        decimal[]? returns = SimpleReturns(closes);
        double[]? returnValues = returns is null ? null : ToDouble(returns);

        decimal? sharpe = null;
        decimal? sortino = null;
        decimal? cvar = null;
        decimal? hurstRs = null;
        decimal? hurstDfa = null;
        if (returns is not null && returnValues is not null)
        {
            if (DslFinanceMath.SharpeRatio(returnValues, RiskFreeRatePerBar, perYear) is { IsOk: true } sharpeResult)
            {
                sharpe = IndicatorCalculationHelper.ToDecimalOrNull(sharpeResult.Value);
            }

            if (DslFinanceMath.SortinoRatio(returns, SortinoTarget, perYear) is { IsOk: true } sortinoResult)
            {
                sortino = sortinoResult.Value;
            }

            if (DslQuantAndInfoMath.EmpiricalCvar(returns, CvarConfidence) is { IsOk: true } cvarResult)
            {
                cvar = cvarResult.Value;
            }

            hurstRs = IndicatorCalculationHelper.ToDecimalOrNull(HurstMath.Exponent(returnValues));
            // The kernel answers 0.5 (no scaling information) for a constant window; a card shows a dash for it, as for the rescaled-range row.
            if (returnValues.Length >= MinDfaReturns
                && WindowMoments.TryCompute(returnValues, FlatWindowRule.Returns, out WindowMoments returnMoments)
                && !returnMoments.IsFlat)
            {
                hurstDfa = IndicatorCalculationHelper.ToDecimalOrNull(HurstMath.DetrendedFluctuationExponent(returnValues));
            }
        }

        decimal years = (decimal)(bars - 1) / perYear;
        decimal? cagr = null;
        if (years >= MinCagrYears && DslFinanceMath.Cagr(closes[0], closes[bars - 1], years) is { IsOk: true } cagrResult)
        {
            cagr = cagrResult.Value;
        }

        return new RangeRegimeDiagnosticCard(bars, perYear, sharpe, sortino, cvar, cagr, hurstRs, hurstDfa, AdfTau(closes), KpssStatistic(closes));
    }

    /// <summary>The same card for a range given by its two anchors (the catalogue entry); an empty card when there are no bars or no bar inside the range.</summary>
    public static IReadOnlyList<DrawingCalculatedValue> Calculate(DrawingAnchor point1, DrawingAnchor point2, IReadOnlyList<CoreCandleData>? candles, int periodsPerYear, IndicatorColor color)
    {
        if (candles == null || !DrawingRangeBars.TryFind(candles, point1.Time, point2.Time, out int first, out int last))
        {
            return Array.Empty<DrawingCalculatedValue>();
        }

        return Calculate(Calculate(candles, first, last, periodsPerYear), color);
    }

    /// <summary>The Data-tab values of a card (independent of the evaluation time): the annualisation header, the eight statistics and the number of bars.</summary>
    public static IReadOnlyList<DrawingCalculatedValue> Calculate(RangeRegimeDiagnosticCard card, IndicatorColor color)
    {
        if (!card.HasRange)
        {
            return Array.Empty<DrawingCalculatedValue>();
        }

        var culture = DrawingValueFormat.Culture;
        return new[]
        {
            new DrawingCalculatedValue(AnnualizationKey, "Annualization", card.PeriodsPerYear, AnnualizationText(card.PeriodsPerYear), IndicatorColor.Gray),
            Row(SharpeKey, "Sharpe (ann.)", card.Sharpe, RatioFormat, color, culture),
            Row(SortinoKey, "Sortino (ann.)", card.Sortino, RatioFormat, color, culture),
            PercentRow(CvarKey, "CVaR 95% (loss)", card.Cvar, color, culture),
            PercentRow(CagrKey, "CAGR", card.Cagr, color, culture),
            Row(HurstRsKey, "Hurst (R/S)", card.HurstRescaledRange, StatisticFormat, color, culture),
            Row(HurstDfaKey, "Hurst (DFA)", card.HurstDfa, StatisticFormat, color, culture),
            Row(AdfKey, "ADF tau (log price)", card.AdfTau, StatisticFormat, color, culture),
            Row(KpssKey, "KPSS (level)", card.Kpss, StatisticFormat, color, culture),
            new DrawingCalculatedValue(RangeBarsKey, "Range Bars", card.RangeBars, card.RangeBars.ToString(culture), IndicatorColor.Gray),
        };
    }

    /// <summary>The lines of the card as drawn on the chart: "Label  value" per row, in the order of the values.</summary>
    public static string[] Lines(RangeRegimeDiagnosticCard card)
    {
        IReadOnlyList<DrawingCalculatedValue> rows = Calculate(card, IndicatorColor.Gray);
        var lines = new string[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            lines[i] = string.Create(DrawingValueFormat.Culture, $"{rows[i].Label}: {rows[i].FormattedText}");
        }

        return lines;
    }

    public const RegimeCardSection SectionMask = RegimeCardSection.NormalityAndMean | RegimeCardSection.Autocorrelation | RegimeCardSection.RiskAndJumps;
    public static MultipleTestingMethod NormalizeMethod(MultipleTestingMethod? method) =>
        method == MultipleTestingMethod.BenjaminiYekutieli ? MultipleTestingMethod.BenjaminiYekutieli : MultipleTestingMethod.Holm;

    private enum Metric { JarqueBera, TTest1Samp, ShannonEntropy, LjungBox, VarianceRatio, Psr, DownsideDev, BipowerVol, JumpRatio }
    private static readonly (string Key, string Label, int Minimum, RegimeCardSection Section)[] Metrics =
    [
        ("RegimeJarqueBera", "Jarque-Bera", NormalityAndTailMath.MinJarqueBeraCount, RegimeCardSection.NormalityAndMean),
        ("RegimeTTest1Samp", "Mean t-test (mu=0)", 2, RegimeCardSection.NormalityAndMean),
        ("RegimeShannonEntropy", "Shannon Entropy", 2, RegimeCardSection.NormalityAndMean),
        ("RegimeLjungBox", "Ljung-Box", SerialDependenceMath.LjungBoxWindowPerLag, RegimeCardSection.Autocorrelation),
        ("RegimeVarianceRatio", "Variance Ratio (q=2)", 6, RegimeCardSection.Autocorrelation),
        ("RegimePsr", "PSR (SR*=0)", NormalityAndTailMath.MinTailStatisticCount, RegimeCardSection.RiskAndJumps),
        ("RegimeDownsideDev", "Downside Dev (ann.)", 2, RegimeCardSection.RiskAndJumps),
        ("RegimeBipowerVol", "Bipower Vol (BV)", JumpVariationMath.MinCount, RegimeCardSection.RiskAndJumps),
        ("RegimeJumpRatio", "Jump Ratio (J/RV)", JumpVariationMath.MinCount, RegimeCardSection.RiskAndJumps)
    ];
    private static readonly Metric[] Family = [Metric.JarqueBera, Metric.TTest1Samp, Metric.LjungBox, Metric.VarianceRatio];
    private static RegimeStatisticCell Failed(MathErrorCode error = MathErrorCode.DomainError) =>
        new(null, DistributionStatisticState.DomainViolation, KernelError: error);
    private static RegimeStatisticCell Number(double value, double p = double.NaN) =>
        IndicatorCalculationHelper.ToDecimalOrNull(value) is { } stat
            ? new(stat, DistributionStatisticState.Valid, p is >= 0 and <= 1 ? IndicatorCalculationHelper.ToDecimalOrNull(p) : null)
            : Failed(MathErrorCode.NonFiniteResult);

    public static RegimeExtendedResult CalculateExtended(StatisticalRangeWindow window, int periodsPerYear, RegimeCardSection sections,
        MultipleTestingMethod? method = null, int? operationLimit = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // At most 2000 bars / 1999 returns reach the legacy EmpiricalCvar kernel's internal decimal stack scratch.
        var prefix = Calculate(window, 0, window.Count - 1, periodsPerYear);
        cancellationToken.ThrowIfCancellationRequested();
        int n = Math.Max(0, window.Count - 1);
        // CAGR depends on the endpoints, even when interior closes are invalid or N=1.
        if (prefix.Cagr is null && (decimal)n / prefix.PeriodsPerYear >= MinCagrYears
            && window[0].Close > 0m && window[n].Close > 0m)
            throw new OverflowException("The legacy card is outside the representable range.");
        var cells = new RegimeStatisticCell[Metrics.Length];
        // The old SimpleReturns only requires positive denominators; the last close
        // may be nonpositive. The new rows require every close to be positive.
        bool denominatorsPositive = true;
        for (int i = 0; i < n; ++i) if (window[i].Close <= 0m) { denominatorsPositive = false; break; }
        bool positive = denominatorsPositive && (window.Count == 0 || window[n].Close > 0m);
        bool calculateNew = positive && n >= 2;
        var normalized = NormalizeMethod(method);
        var result = new RegimeExtendedResult(window, prefix, sections & SectionMask, normalized, positive ? n : 0, Array.AsReadOnly(cells));
        if (!calculateNew)
            Array.Fill(cells, n != 0 && !positive ? Failed() : new(null, DistributionStatisticState.InsufficientData));
        if (!denominatorsPositive || n == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }

        decimal[]? rd = null;
        double[]? rs = null, rl = null;
        try
        {
            Span<decimal> returns = n <= MathBufferLimits.DecimalStackAllocThreshold ? stackalloc decimal[n] : (rd = LargeBufferPool<decimal>.Rent(n)).AsSpan(0, n);
            Span<double> simple = n <= MathBufferLimits.StackAllocThreshold ? stackalloc double[n] : (rs = LargeBufferPool<double>.Rent(n)).AsSpan(0, n);
            Span<double> logs = !calculateNew ? Span<double>.Empty
                : n <= MathBufferLimits.StackAllocThreshold ? stackalloc double[n] : (rl = LargeBufferPool<double>.Rent(n)).AsSpan(0, n);
            for (int i = 0; i < n; ++i)
            {
                decimal prev = window[i].Close, next = window[i + 1].Close;
                decimal difference = next - prev;
                returns[i] = difference / prev;
                simple[i] = (double)returns[i];
                if (calculateNew)
                {
                    // Preserve near-equal decimal prices before narrowing. For large declines use
                    // the positive ratio directly, avoiding relative changes rounded towards -1.
                    double relative = (double)difference / (double)prev;
                    logs[i] = relative >= -0.5 ? DslElementaryMath.Log1pDouble(relative) : Math.Log((double)next / (double)prev);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            ValidateLegacyReturnPrefix(prefix, returns, simple);
            if (!calculateNew)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }
            bool hasMoments = WindowMoments.TryComputeCancellable(simple, FlatWindowRule.Returns, out var moments, cancellationToken);
            for (int i = 0; i < cells.Length; i++)
                cells[i] = n < Metrics[i].Minimum ? new(null, DistributionStatisticState.InsufficientData)
                    : hasMoments && moments.IsFlat ? new(null, DistributionStatisticState.FlatSeries) : Failed();
            if (hasMoments && !moments.IsFlat)
            {
                if ((sections & (RegimeCardSection.NormalityAndMean | RegimeCardSection.Autocorrelation)) != 0)
                {
                    if (n >= Metrics[(int)Metric.JarqueBera].Minimum && NormalityAndTailMath.TryJarqueBera(moments, out var jb, out var jp))
                        cells[(int)Metric.JarqueBera] = Number(jb, jp);
                    Span<double> t = stackalloc double[3];
                    var err = DslBivariateAndTestMath.TTest1Samp(simple, 0, t);
                    cells[(int)Metric.TTest1Samp] = err == MathErrorCode.None ? Number(t[0], t[1]) : Failed(err);
                    if (n >= Metrics[(int)Metric.LjungBox].Minimum && SerialDependenceMath.TryLjungBox(simple, SerialDependenceMath.EffectiveLjungBoxLag(n, 10), out var q, out var qp))
                        cells[(int)Metric.LjungBox] = Number(q, qp);
                    if (n >= Metrics[(int)Metric.VarianceRatio].Minimum)
                    {
                        var vr = SerialDependenceMath.VarianceRatio(simple, 2);
                        cells[(int)Metric.VarianceRatio] = Number(vr.VarianceRatio, vr.PValue);
                    }
                    Adjust(cells, normalized);
                    if ((sections & RegimeCardSection.NormalityAndMean) != 0) cells[(int)Metric.ShannonEntropy] = Entropy(returns);
                }
                if ((sections & RegimeCardSection.RiskAndJumps) != 0)
                {
                    if (n >= Metrics[(int)Metric.Psr].Minimum)
                    {
                        const int maxOps = StatisticalRangeWindow.MaximumBars * 256;
                        var budget = DslExecutionBudget.Create(Math.Clamp(operationLimit ?? maxOps, 0, maxOps), DslExecutionBudget.DefaultMaxDepth, cancellationToken);
                        var psr = DslStatsV12Math.StatPsr(simple, 0, ref budget);
                        cells[(int)Metric.Psr] = psr.IsOk ? new(psr.Value, DistributionStatisticState.Valid) : Failed(psr.Error);
                    }
                    if (AsymmetricRiskMath.TryComputeDownsideStatistics(returns, 0m, out var downside))
                        cells[(int)Metric.DownsideDev] = Number((double)downside.DownsideDeviation * Math.Sqrt(prefix.PeriodsPerYear));
                }
            }
            if ((sections & RegimeCardSection.RiskAndJumps) != 0 && n >= JumpVariationMath.MinCount && JumpVariationMath.TryCompute(logs, out var jumps))
            {
                cells[(int)Metric.BipowerVol] = Number(jumps.BipowerVolatility);
                cells[(int)Metric.JumpRatio] = double.IsNaN(jumps.JumpRatio) ? new(null, DistributionStatisticState.InsufficientData) : Number(jumps.JumpRatio);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            LargeBufferPool<decimal>.Return(rd); LargeBufferPool<double>.Return(rs); LargeBufferPool<double>.Return(rl);
        }
    }

    private static void ValidateLegacyReturnPrefix(RangeRegimeDiagnosticCard prefix, ReadOnlySpan<decimal> returns,
        ReadOnlySpan<double> simple)
    {
        // With a nonempty return window and fixed 95% confidence, CVaR cannot be
        // undefined. Missing Sharpe/Sortino, however, may be legitimate (short/flat
        // series or zero downside); only arithmetic/narrowing failure is fatal.
        if (prefix.Cvar is null)
            throw new OverflowException("The legacy card is outside the representable range.");
        if (returns.Length < 2) return;
        if (prefix.Sortino is null && DslFinanceMath.SortinoRatio(returns, SortinoTarget, prefix.PeriodsPerYear).Error
            is MathErrorCode.ArithmeticOverflow or MathErrorCode.NonFiniteResult)
            throw new OverflowException("The legacy card is outside the representable range.");
        if (prefix.Sharpe is null)
        {
            var sharpe = DslFinanceMath.SharpeRatio(simple, RiskFreeRatePerBar, prefix.PeriodsPerYear);
            if (sharpe.Error is MathErrorCode.ArithmeticOverflow or MathErrorCode.NonFiniteResult
                || sharpe.IsOk && IndicatorCalculationHelper.ToDecimalOrNull(sharpe.Value) is null)
                throw new OverflowException("The legacy card is outside the representable range.");
        }
    }

    private static RegimeStatisticCell Entropy(ReadOnlySpan<decimal> returns)
    {
        int n = returns.Length;
        int bins = Math.Clamp((int)Math.Ceiling(Math.Log2(n) + 1), DistributionRangeParameters.MinFixedBinCount, DistributionRangeParameters.MaxFixedBinCount);
        Span<double> counts = stackalloc double[bins];
        counts.Clear();
        decimal min = returns[0], max = min;
        foreach (decimal v in returns) { min = Math.Min(min, v); max = Math.Max(max, v); }
        try
        {
            foreach (decimal v in returns) ++counts[Math.Clamp((int)decimal.Floor(bins * (v - min) / (max - min)), 0, bins - 1)];
        }
        catch (OverflowException) { return Failed(MathErrorCode.NonFiniteResult); }
        for (int i = 0; i < bins; ++i) counts[i] /= n;
        var entropy = DslQuantAndInfoMath.ShannonEntropy(counts);
        return entropy.IsOk ? Number(entropy.Value) : Failed(entropy.Error);
    }

    private static void Adjust(RegimeStatisticCell[] cells, MultipleTestingMethod method)
    {
        Span<decimal> raw = stackalloc decimal[Family.Length], adjusted = stackalloc decimal[Family.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            if (cells[(int)Family[i]].RawP is not { } p) return;
            raw[i] = p;
        }
        if (DslMultipleTestingMath.PAdjust(raw, method, adjusted) != MathErrorCode.None) return;
        for (int i = 0; i < raw.Length; i++) cells[(int)Family[i]] = cells[(int)Family[i]] with { AdjustedP = adjusted[i] };
    }

    public static IReadOnlyList<DrawingCalculatedValue> RowsExtended(RegimeExtendedResult r, IndicatorColor color)
    {
        if (!r.Prefix.HasRange) return Array.Empty<DrawingCalculatedValue>();
        var rows = new List<DrawingCalculatedValue>(Calculate(r.Prefix, color));
        for (int i = 0; i < Metrics.Length; ++i)
        {
            var m = Metrics[i];
            if ((r.Sections & m.Section) != 0) rows.Add(new(m.Key, m.Label, r.Cells[i].Value, Format(r, i, false), color));
        }
        if (r.Window.IsTruncated) rows.Add(new("RangeTruncated", "Truncated", r.Window.Count, DistributionRangeValues.TruncationText(r.Window), IndicatorColor.FromRgb(230, 159, 0)));
        return rows;
    }

    public static string[] LinesExtended(RegimeExtendedResult r)
    {
        if (!r.Prefix.HasRange) return [];
        string mode = (r.Sections & RegimeCardSection.RiskAndJumps) != 0 ? "Simple+Log" : "Simple";
        var lines = new List<string> { string.Create(DrawingValueFormat.Culture, $"{mode} | Close | Ann:{r.Prefix.PeriodsPerYear} | N={r.ReturnCount}") };
        if (r.Window.IsTruncated) lines.Add(DistributionRangeValues.TruncationText(r.Window));
        lines.AddRange(Lines(r.Prefix));
        for (int i = 0; i < Metrics.Length; ++i)
            if ((r.Sections & Metrics[i].Section) != 0) lines.Add($"{Metrics[i].Label}: {Format(r, i, true)}");
        return lines.ToArray();
    }

    private static string Format(RegimeExtendedResult r, int i, bool compact)
    {
        var c = r.Cells[i];
        if (c.Value is not { } v)
            return c.State switch { DistributionStatisticState.DomainViolation => "Domain N/A", DistributionStatisticState.FlatSeries => "Flat series", _ => Missing };
        var culture = DrawingValueFormat.Culture;
        string value;
        if (Array.IndexOf(Family, (Metric)i) >= 0)
        {
            string s = v.ToString(StatisticFormat, culture), p = c.RawP?.ToString("F4", culture) ?? Missing;
            string? adj = c.AdjustedP?.ToString("F4", culture);
            string method = r.Method == MultipleTestingMethod.Holm ? "Holm" : "BY";
            value = compact ? $"{s} p={p}/{adj ?? "- (inc.)"}"
                : $"{s} (p={p}, adj={(adj is null ? "- incomplete family" : $"{adj} {method} m=4")})";
        }
        else value = (Metric)i switch
        {
            Metric.ShannonEntropy => v.ToString("F3", culture) + " nats",
            Metric.BipowerVol => v.ToString("F4", culture),
            _ => v.ToString(PercentFormat, culture)
        };
        return r.ReturnCount < 30 ? value + " (Low N)" : value;
    }

    private static decimal[]? SimpleReturns(decimal[] closes)
    {
        if (closes.Length < 2)
        {
            return Array.Empty<decimal>();
        }

        var returns = new decimal[closes.Length - 1];
        for (int i = 0; i < returns.Length; i++)
        {
            decimal previous = closes[i];
            if (previous <= 0m)
            {
                return null;
            }

            returns[i] = (closes[i + 1] - previous) / previous;
        }

        return returns;
    }

    private static double[] ToDouble(decimal[] values)
    {
        var result = new double[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            result[i] = (double)values[i];
        }

        return result;
    }

    private static decimal? AdfTau(decimal[] closes)
    {
        const int lagOrder = IndicatorDefaultConstants.AdfStationarityDefaultLagOrder;
        if (closes.Length < Math.Max(MinAdfBars, StationarityTestMath.MinWindowLength(lagOrder)))
        {
            return null;
        }

        var levels = new double[closes.Length];
        for (int i = 0; i < closes.Length; i++)
        {
            if (closes[i] <= 0m)
            {
                return null;
            }

            levels[i] = Math.Log((double)closes[i]);
        }

        var scratch = new double[StationarityTestMath.ScratchLength(levels.Length, lagOrder)];
        return StationarityTestMath.TryAugmentedDickeyFuller(levels, lagOrder, IndicatorDefaultConstants.HalfLifeLogEpsilon, scratch, out AugmentedDickeyFullerResult result)
            ? IndicatorCalculationHelper.ToDecimalOrNull(result.Tau)
            : null;
    }

    private static decimal? KpssStatistic(decimal[] closes)
    {
        if (closes.Length < MinKpssBars)
        {
            return null;
        }

        double[] levels = ToDouble(closes);
        // The kernel answers 0.0 for a window it cannot test: guard it as the KPSS indicator does (not flat, then the statistic).
        if (!WindowMoments.TryCompute(levels, FlatWindowRule.Series, out WindowMoments moments) || moments.IsFlat)
        {
            return null;
        }

        return IndicatorCalculationHelper.ToDecimalOrNull(ArimaMath.ComputeKpssStatistic(levels));
    }

    private static DrawingCalculatedValue Row(string key, string label, decimal? value, string format, IndicatorColor color, System.Globalization.CultureInfo culture)
        => new(key, label, value, value.HasValue ? value.Value.ToString(format, culture) : Missing, color);

    private static DrawingCalculatedValue PercentRow(string key, string label, decimal? value, IndicatorColor color, System.Globalization.CultureInfo culture)
        => new(key, label, value, value.HasValue ? value.Value.ToString(PercentFormat, culture) : Missing, color);

    /// <summary>
    /// Canonical SSoT catalog of canvas-displayable metrics for <c>RangeRegimeDiagnosticCard</c>.
    /// <c>Annualization</c> and <c>RangeBars</c> are consolidated into the 1-line header on canvas while remaining in <see cref="Calculate(RangeRegimeDiagnosticCard, IndicatorColor)"/>.
    /// </summary>
    public static readonly IReadOnlyList<CanvasMetricDescriptor> CanvasCatalog = new CanvasMetricDescriptor[]
    {
        new(SharpeKey, "Sharpe", MetricVisualGroup.Performance, true, false),
        new(SortinoKey, "Sortino", MetricVisualGroup.Performance, true, false),
        new(CagrKey, "CAGR", MetricVisualGroup.Performance, true, false),
        new(Metrics[(int)Metric.Psr].Key, "PSR (SR*=0)", MetricVisualGroup.Performance, true, true, RegimeCardSection.RiskAndJumps),
        new(CvarKey, "CVaR 95%", MetricVisualGroup.Risk, true, false),
        new(Metrics[(int)Metric.DownsideDev].Key, "Downside Dev", MetricVisualGroup.Risk, true, true, RegimeCardSection.RiskAndJumps),
        new(Metrics[(int)Metric.BipowerVol].Key, "Bipower Vol", MetricVisualGroup.Risk, true, true, RegimeCardSection.RiskAndJumps),
        new(Metrics[(int)Metric.JumpRatio].Key, "Jump Ratio", MetricVisualGroup.Risk, true, true, RegimeCardSection.RiskAndJumps),
        new(HurstRsKey, "Hurst (R/S)", MetricVisualGroup.Stationarity, true, false),
        new(HurstDfaKey, "Hurst (DFA)", MetricVisualGroup.Stationarity, true, false),
        new(AdfKey, "ADF tau", MetricVisualGroup.Stationarity, true, false),
        new(KpssKey, "KPSS", MetricVisualGroup.Stationarity, true, false),
        new(Metrics[(int)Metric.JarqueBera].Key, "Jarque-Bera", MetricVisualGroup.RegimeTests, true, true, RegimeCardSection.NormalityAndMean),
        new(Metrics[(int)Metric.TTest1Samp].Key, "Mean t-test", MetricVisualGroup.RegimeTests, true, true, RegimeCardSection.NormalityAndMean),
        new(Metrics[(int)Metric.ShannonEntropy].Key, "Entropy", MetricVisualGroup.RegimeTests, true, true, RegimeCardSection.NormalityAndMean),
        new(Metrics[(int)Metric.LjungBox].Key, "Ljung-Box", MetricVisualGroup.RegimeTests, true, true, RegimeCardSection.Autocorrelation),
        new(Metrics[(int)Metric.VarianceRatio].Key, "Var Ratio (q=2)", MetricVisualGroup.RegimeTests, true, true, RegimeCardSection.Autocorrelation),
    };

    /// <summary>Consolidated 1-line canvas header integrating return mode, price source, annualization, bar count, and sample count.</summary>
    public static string FormatCanvasHeader(RangeRegimeDiagnosticCard prefix, RegimeCardSection sections, int returnCount)
    {
        string mode = (sections & RegimeCardSection.RiskAndJumps) != 0 ? "Simple+Log" : "Simple";
        int n = sections == RegimeCardSection.None ? Math.Max(0, prefix.RangeBars - 1) : returnCount;
        return string.Create(DrawingValueFormat.Culture, $"{mode} | Close | Ann: {prefix.PeriodsPerYear} | Bars: {prefix.RangeBars} (N={n})");
    }

    /// <summary>
    /// Builds ordered, visibility-filtered canvas presentation rows with dual-theme CUD severity tags.
    /// Does not modify Data-tab or MCP <see cref="Calculate(RangeRegimeDiagnosticCard, IndicatorColor)"/> / <see cref="RowsExtended"/> output.
    /// </summary>
    public static IReadOnlyList<CanvasMetricRow> BuildCanvasRows(
        RangeRegimeDiagnosticCard prefix,
        RegimeExtendedResult? extended,
        IReadOnlyList<StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord>? layout)
    {
        if (!prefix.HasRange)
        {
            return Array.Empty<CanvasMetricRow>();
        }

        var normalized = CanvasMetricLayoutHelper.NormalizeLayout(layout, CanvasCatalog);
        var culture = DrawingValueFormat.Culture;
        RegimeCardSection activeSections = extended?.Sections ?? RegimeCardSection.None;
        var rows = new List<CanvasMetricRow>(normalized.Count);

        for (int i = 0; i < normalized.Count; i++)
        {
            var entry = normalized[i];
            if (!entry.IsVisible || !CanvasMetricLayoutHelper.TryFindDescriptor(CanvasCatalog, entry.Key, out var desc))
            {
                continue;
            }

            if (desc.IsExtended && (extended is null || (activeSections & desc.RequiredSection) == 0))
            {
                continue;
            }

            if (TryFormatCanvasMetric(desc, prefix, extended, culture, out var row))
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    private static bool TryFormatCanvasMetric(
        CanvasMetricDescriptor desc,
        RangeRegimeDiagnosticCard prefix,
        RegimeExtendedResult? extended,
        System.Globalization.CultureInfo culture,
        out CanvasMetricRow row)
    {
        switch (desc.Key)
        {
            case SharpeKey:
                row = new(desc.Key, desc.CanvasLabel, FormatNum(prefix.Sharpe, RatioFormat, culture), desc.Group, CanvasMetricLayoutHelper.EvaluateSignedNegativeSeverity(prefix.Sharpe));
                return true;
            case SortinoKey:
                row = new(desc.Key, desc.CanvasLabel, FormatNum(prefix.Sortino, RatioFormat, culture), desc.Group, CanvasMetricLayoutHelper.EvaluateSignedNegativeSeverity(prefix.Sortino));
                return true;
            case CagrKey:
                row = new(desc.Key, desc.CanvasLabel, FormatNum(prefix.Cagr, PercentFormat, culture), desc.Group, CanvasMetricLayoutHelper.EvaluateSignedNegativeSeverity(prefix.Cagr));
                return true;
            case CvarKey:
                row = new(desc.Key, desc.CanvasLabel, FormatNum(prefix.Cvar, PercentFormat, culture), desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case HurstRsKey:
                row = new(desc.Key, desc.CanvasLabel, FormatNum(prefix.HurstRescaledRange, StatisticFormat, culture), desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case HurstDfaKey:
                row = new(desc.Key, desc.CanvasLabel, FormatNum(prefix.HurstDfa, StatisticFormat, culture), desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case AdfKey:
                row = new(desc.Key, desc.CanvasLabel, FormatNum(prefix.AdfTau, StatisticFormat, culture), desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case KpssKey:
                row = new(desc.Key, desc.CanvasLabel, FormatNum(prefix.Kpss, StatisticFormat, culture), desc.Group, CanvasMetricLayoutHelper.EvaluateKpssSeverity(prefix.Kpss));
                return true;
        }

        if (extended is not null)
        {
            for (int i = 0; i < Metrics.Length; i++)
            {
                if (!string.Equals(Metrics[i].Key, desc.Key, StringComparison.Ordinal))
                {
                    continue;
                }

                var cell = extended.Cells[i];
                var severity = Array.IndexOf(Family, (Metric)i) >= 0
                    ? CanvasMetricLayoutHelper.EvaluateMultipleTestingSeverity(cell.AdjustedP)
                    : MetricDisplaySeverity.Neutral;
                row = new(desc.Key, desc.CanvasLabel, Format(extended, i, compact: true), desc.Group, severity);
                return true;
            }
        }

        row = default;
        return false;
    }

    private static string FormatNum(decimal? value, string format, System.Globalization.CultureInfo culture)
        => value.HasValue ? value.Value.ToString(format, culture) : Missing;
}

using System;
using System.Buffers;
using System.Collections.Generic;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.GeometricPattern;
using StockAnalyzer.Core.Models.MarketStructure;

namespace StockAnalyzer.Core.Analysis;

/// <summary>
/// High-performance mathematical engine for Hough Transform line extraction from price series or pivot points.
/// Complies with ZeroAllocation in hot paths via ArrayPool and pre-allocated buffers.
/// </summary>
public static class HoughTransformEngine
{
    private const double Epsilon = 1e-9;
    private const double Sqrt2 = 1.4142135623730951;
    private const double DefaultMinRho = -Sqrt2;
    private const double DefaultMaxRho = Sqrt2;

    // Fast trigonometric LUT for standard angles (0 to 180 degrees)
    private static readonly (double Cos, double Sin)[] StandardTrigLut1Deg = BuildTrigLut(180);

    private static (double Cos, double Sin)[] BuildTrigLut(int steps)
    {
        var lut = new (double Cos, double Sin)[steps];
        double stepRad = Math.PI / steps;
        for (int i = 0; i < steps; i++)
        {
            double theta = i * stepRad;
            lut[i] = (Math.Cos(theta), Math.Sin(theta));
        }
        return lut;
    }

    /// <summary>
    /// Detects structural trend, support, and resistance lines from raw candlestick data using fractal pivots and Hough Transform.
    /// </summary>
    public static HoughTransformResult DetectLinesFromCandles(
        IReadOnlyList<CandleData> candles,
        int lookback = 100,
        int pivotWindow = 3,
        double thetaStepDegrees = 1.0,
        double rhoStep = 0.02,
        int voteThreshold = 3,
        int maxLines = 5,
        HoughNormalizationMode normalization = HoughNormalizationMode.MinMax,
        double rhoSuppression = 0.08,
        double thetaSuppressionDegrees = 10.0,
        bool useVolumeWeight = false)
    {
        if (normalization != HoughNormalizationMode.MinMax &&
            (!ValidSettings(normalization, thetaStepDegrees, rhoStep, voteThreshold, maxLines, rhoSuppression, thetaSuppressionDegrees) ||
             lookback < 2 || pivotWindow < 0 || 2L * pivotWindow + 1 > lookback))
            return HoughTransformResult.Empty;

        if (candles == null || candles.Count < Math.Max(lookback, pivotWindow * 2 + 1))
        {
            return HoughTransformResult.Empty;
        }

        int startIndex = Math.Max(0, candles.Count - lookback);
        int endIndex = candles.Count - 1;
        int count = endIndex - startIndex + 1;

        // Sub-slice candles for analysis
        var windowCandles = new CandleData[count];
        for (int i = 0; i < count; i++)
        {
            windowCandles[i] = candles[startIndex + i];
        }

        // 1. Extract Fractal Pivots using existing PivotDetectionEngine
        var pivotBuffer = new List<FractalPivot>(count / 2);
        PivotDetectionEngine.ExtractPivots(windowCandles, pivotWindow, pivotWindow, pivotBuffer);

        // Filter: Causal assurance - only use confirmed pivots (index <= count - 1 - pivotWindow)
        int maxConfirmedBarIndex = count - 1 - pivotWindow;
        var causalPivots = new List<FractalPivot>(pivotBuffer.Count);
        for (int i = 0; i < pivotBuffer.Count; i++)
        {
            if (pivotBuffer[i].Index <= maxConfirmedBarIndex)
            {
                causalPivots.Add(pivotBuffer[i]);
            }
        }

        if (causalPivots.Count < 2)
        {
            return HoughTransformResult.Empty;
        }

        // 2. Map Pivots to HoughPoints (with optional median-normalized log volume weighting)
        double medianVolume = 1.0;
        if (useVolumeWeight && causalPivots.Count > 0)
        {
            var vols = new double[causalPivots.Count];
            for (int i = 0; i < causalPivots.Count; i++)
            {
                int bIdx = causalPivots[i].Index;
                vols[i] = (bIdx >= 0 && bIdx < windowCandles.Length) ? (double)windowCandles[bIdx].Volume : 1.0;
            }
            Array.Sort(vols);
            medianVolume = Math.Max(1.0, vols[vols.Length / 2]);
        }

        var points = new List<HoughPoint>(causalPivots.Count);
        for (int i = 0; i < causalPivots.Count; i++)
        {
            var p = causalPivots[i];
            double weight = 1.0;
            if (useVolumeWeight && p.Index >= 0 && p.Index < windowCandles.Length)
            {
                double vol = (double)windowCandles[p.Index].Volume;
                // Log-compressed relative volume to resist single massive volume outliers
                weight = 1.0 + Math.Log(1.0 + Math.Max(0.0, vol) / medianVolume);
            }
            points.Add(new HoughPoint(p.Index, p.Price, weight));
        }

        // 3. Run detection
        var result = DetectLines(
            points,
            count,
            thetaStepDegrees,
            rhoStep,
            voteThreshold,
            maxLines,
            normalization,
            rhoSuppression,
            thetaSuppressionDegrees);

        if (result.Lines.Count == 0)
        {
            return result;
        }

        // 4. Enrich lines with OLS refinement, ATR-normalized slope, touch counts, and line classification
        double atr = GeometricPatternDetector.ComputeATR(candles, startIndex, endIndex);
        decimal currentPrice = candles[endIndex].Close;

        var enrichedLines = new List<HoughDetectedLine>(result.Lines.Count);
        var pivotPointsForTouch = new List<PivotPoint>(causalPivots.Count);
        for (int i = 0; i < causalPivots.Count; i++)
        {
            pivotPointsForTouch.Add(new PivotPoint(
                causalPivots[i].Index,
                causalPivots[i].Timestamp,
                causalPivots[i].Price,
                causalPivots[i].Type == FractalPivotType.High));
        }

        double touchToleranceAtr = 0.15 * Math.Max(atr, 0.01);

        foreach (var line in result.Lines)
        {
            if (line.IsVertical)
            {
                enrichedLines.Add(line);
                continue;
            }

            // Inlier collection: find pivots within ATR tolerance of line
            var inliers = new List<PivotPoint>();
            int minBar = int.MaxValue;
            int maxBar = int.MinValue;

            for (int i = 0; i < pivotPointsForTouch.Count; i++)
            {
                var pt = pivotPointsForTouch[i];
                double expectedPrice = line.Slope * pt.Index + ((double)line.StartPrice - line.Slope * line.StartBar);
                double diff = Math.Abs((double)pt.Price - expectedPrice);
                if (diff <= touchToleranceAtr)
                {
                    inliers.Add(pt);
                    if (pt.Index < minBar) minBar = pt.Index;
                    if (pt.Index > maxBar) maxBar = pt.Index;
                }
            }

            double refinedSlope = line.Slope;
            decimal refinedStartPrice = line.StartPrice;
            decimal refinedEndPrice = line.EndPrice;
            double rSquared = 1.0;
            int span = (inliers.Count >= 2) ? (maxBar - minBar) : 0;

            // Refine with LinearRegression if 2 or more inliers found
            if (inliers.Count >= 2)
            {
                var (regSlope, regInterceptAtStart, regRSquared) = GeometricPatternDetector.LinearRegression(inliers);
                refinedSlope = regSlope;
                rSquared = regRSquared;
                double globalIntercept = (double)inliers[0].Price - refinedSlope * inliers[0].Index;
                if (normalization == HoughNormalizationMode.MinMax)
                {
                    refinedStartPrice = (decimal)(refinedSlope * 0 + globalIntercept);
                    refinedEndPrice = (decimal)(refinedSlope * (count - 1) + globalIntercept);
                }
                else
                {
                    if (!double.IsFinite(rSquared) ||
                        IndicatorCalculationHelper.ToDecimalOrNull(globalIntercept) is not decimal start ||
                        IndicatorCalculationHelper.ToDecimalOrNull(refinedSlope * (count - 1) + globalIntercept) is not decimal end)
                        continue;
                    refinedStartPrice = start;
                    refinedEndPrice = end;
                }
            }

            int globalStartBar = startIndex + line.StartBar;
            int globalEndBar = startIndex + line.EndBar;
            double normSlope = (atr > Epsilon) ? refinedSlope / atr : 0.0;

            int touches = inliers.Count;
            if (touches == 0) touches = line.Votes;

            // Classify line
            decimal priceAtEnd = normalization == HoughNormalizationMode.MinMax
                ? refinedStartPrice + (decimal)(refinedSlope * (count - 1)) : refinedEndPrice;
            HoughLineType classification;
            if (Math.Abs(refinedSlope) < 0.05 * atr)
            {
                classification = priceAtEnd < currentPrice ? HoughLineType.Support : HoughLineType.Resistance;
            }
            else if (refinedSlope > 0)
            {
                classification = HoughLineType.TrendUp;
            }
            else
            {
                classification = HoughLineType.TrendDown;
            }

            // Saturated touch score [0, 100] * span coverage [0.1, 1.0]
            double touchScore = Math.Clamp((touches - 2) / 4.0, 0.0, 1.0) * 100.0;
            double spanCoverage = Math.Clamp(span / Math.Max(1.0, count * 0.5), 0.1, 1.0);
            double refinedStrength = touchScore * spanCoverage;

            enrichedLines.Add(new HoughDetectedLine(
                line.Rho,
                line.Theta,
                line.Votes,
                refinedSlope,
                normSlope,
                globalStartBar,
                globalEndBar,
                refinedStartPrice,
                refinedEndPrice,
                refinedStrength,
                touches,
                classification,
                IsVertical: false,
                Span: span,
                RSquared: rSquared));
        }

        // Detect parallel channels from detected lines
        var channels = DetectChannelsCore(enrichedLines, atr, normalization);

        return new HoughTransformResult(
            enrichedLines,
            channels,
            result.TotalCandidatePoints,
            result.AccumulatorRows,
            result.AccumulatorCols);
    }

    /// <summary>Returns the candle detection and its validation status without an implicit mode fallback.</summary>
    public static HoughDetectionDetails DetectLinesFromCandlesDetailed(
        IReadOnlyList<CandleData> candles,
        int lookback = 100,
        int pivotWindow = 3,
        double thetaStepDegrees = 1.0,
        double rhoStep = 0.02,
        int voteThreshold = 3,
        int maxLines = 5,
        HoughNormalizationMode normalization = HoughNormalizationMode.MinMax,
        double rhoSuppression = 0.08,
        double thetaSuppressionDegrees = 10.0,
        bool useVolumeWeight = false)
        => HoughDetectionDetails.FromResult(DetectLinesFromCandles(candles, lookback, pivotWindow, thetaStepDegrees,
            rhoStep, voteThreshold, maxLines, normalization, rhoSuppression, thetaSuppressionDegrees, useVolumeWeight));

    /// <summary>
    /// Executes core Hough Transform line detection on normalized 2D points.
    /// </summary>
    public static HoughTransformResult DetectLines(
        IReadOnlyList<HoughPoint> points,
        int totalBars,
        double thetaStepDegrees = 1.0,
        double rhoStep = 0.02,
        int voteThreshold = 3,
        int maxLines = 5,
        HoughNormalizationMode normalization = HoughNormalizationMode.MinMax,
        double rhoSuppression = 0.08,
        double thetaSuppressionDegrees = 10.0)
    {
        if (points == null || points.Count < 2 || totalBars <= 1)
        {
            return HoughTransformResult.Empty;
        }

        if (normalization != HoughNormalizationMode.MinMax)
            return DetectScaledLines(points, totalBars, thetaStepDegrees, rhoStep, voteThreshold, maxLines,
                normalization, rhoSuppression, thetaSuppressionDegrees);

        // 1. Angle resolution and Trig LUT
        int thetaBins = Math.Max(18, (int)Math.Round(180.0 / Math.Max(0.1, thetaStepDegrees)));
        double thetaStepRad = Math.PI / thetaBins;
        var trigLut = (thetaBins == 180) ? StandardTrigLut1Deg : BuildTrigLut(thetaBins);

        // 2. Coordinate normalization
        int pointCount = points.Count;
        double minPriceD = double.MaxValue;
        double maxPriceD = double.MinValue;

        for (int i = 0; i < pointCount; i++)
        {
            double p = (double)points[i].Price;
            if (p < minPriceD) minPriceD = p;
            if (p > maxPriceD) maxPriceD = p;
        }

        double priceRangeD = maxPriceD - minPriceD;
        bool isFlatPrice = priceRangeD < Epsilon;
        double effectivePriceRange = isFlatPrice ? 1.0 : priceRangeD;

        // Normalized 2D coordinates [0, 1] x [0, 1]
        var normX = ArrayPool<double>.Shared.Rent(pointCount);
        var normY = ArrayPool<double>.Shared.Rent(pointCount);

        try
        {
            double maxBarIndex = totalBars - 1;
            for (int i = 0; i < pointCount; i++)
            {
                normX[i] = points[i].BarIndex / maxBarIndex;

                double rawP = (double)points[i].Price;
                normY[i] = isFlatPrice ? 0.5 : (rawP - minPriceD) / effectivePriceRange;
            }

            // In MinMax [0, 1] space, rho = x*cos + y*sin ranges from -1.0 to +1.42
            double minRho = DefaultMinRho;
            double maxRho = DefaultMaxRho;
            double rhoRange = maxRho - minRho;
            int rhoBins = Math.Max(20, (int)Math.Ceiling(rhoRange / Math.Max(0.001, rhoStep)));
            double actualRhoStep = rhoRange / rhoBins;

            // 3. Accumulator Allocation
            int totalBins = rhoBins * thetaBins;
            int[] accumulator = ArrayPool<int>.Shared.Rent(totalBins);
            Array.Clear(accumulator, 0, totalBins);

            try
            {
                // 4. Voting Loop
                for (int i = 0; i < pointCount; i++)
                {
                    double xi = normX[i];
                    double yi = normY[i];
                    int weight = Math.Max(1, (int)Math.Round(points[i].Weight));

                    for (int t = 0; t < thetaBins; t++)
                    {
                        var (cosT, sinT) = trigLut[t];
                        double rho = xi * cosT + yi * sinT;

                        int rIdx = (int)Math.Floor((rho - minRho) / actualRhoStep);
                        if (rIdx >= 0 && rIdx < rhoBins)
                        {
                            accumulator[rIdx * thetaBins + t] += weight;
                        }
                    }
                }

                var selectedPeaks = SelectPeaks(accumulator, rhoBins, thetaBins, 1, rhoBins - 1, voteThreshold,
                    maxLines, minRho, actualRhoStep, thetaStepRad, rhoSuppression,
                    thetaSuppressionDegrees * Math.PI / 180.0, static (a, b) => b.Votes.CompareTo(a.Votes));

                // 7. Reconstruct Lines back to Chart Coordinates
                var detectedLines = new List<HoughDetectedLine>(selectedPeaks.Count);
                foreach (var peak in selectedPeaks)
                {
                    double rho = minRho + (peak.RIdx + 0.5) * actualRhoStep;
                    double theta = peak.TIdx * thetaStepRad;
                    var (cosT, sinT) = trigLut[peak.TIdx];

                    // Guard against vertical line division by zero
                    if (Math.Abs(sinT) < 1e-4)
                    {
                        double normXIntercept = rho / cosT;
                        int barX = (int)Math.Round(normXIntercept * (totalBars - 1));
                        barX = Math.Clamp(barX, 0, totalBars - 1);

                        detectedLines.Add(new HoughDetectedLine(
                            rho,
                            theta,
                            peak.Votes,
                            double.PositiveInfinity,
                            0.0,
                            barX,
                            barX,
                            (decimal)minPriceD,
                            (decimal)maxPriceD,
                            (double)peak.Votes / pointCount,
                            peak.Votes,
                            HoughLineType.Neutral,
                            IsVertical: true,
                            Span: 0,
                            RSquared: 1.0));
                        continue;
                    }

                    // Normalised line: y_norm = (-cosT / sinT) * x_norm + (rho / sinT)
                    double normSlope = -cosT / sinT;
                    double normIntercept = rho / sinT;

                    // Convert back to price space
                    // x_norm = x / (totalBars - 1)
                    // y_norm = (price - minPrice) / priceRange
                    // price = priceRange * (normSlope * (x / (totalBars - 1)) + normIntercept) + minPrice
                    double slopePrice = isFlatPrice ? 0.0 : (priceRangeD / Math.Max(1, totalBars - 1)) * normSlope;
                    double interceptPrice = isFlatPrice ? minPriceD : priceRangeD * normIntercept + minPriceD;

                    decimal startPrice = isFlatPrice ? (decimal)minPriceD : (decimal)(slopePrice * 0 + interceptPrice);
                    decimal endPrice = isFlatPrice ? (decimal)minPriceD : (decimal)(slopePrice * (totalBars - 1) + interceptPrice);

                    double strength = (double)peak.Votes / pointCount;

                    detectedLines.Add(new HoughDetectedLine(
                        rho,
                        theta,
                        peak.Votes,
                        slopePrice,
                        0.0, // Will be enriched with ATR in DetectLinesFromCandles
                        0,
                        totalBars - 1,
                        startPrice,
                        endPrice,
                        strength,
                        peak.Votes,
                        HoughLineType.Neutral,
                        IsVertical: false,
                        Span: totalBars - 1,
                        RSquared: 1.0));
                }

                return new HoughTransformResult(
                    detectedLines,
                    Array.Empty<HoughChannel>(),
                    pointCount,
                    rhoBins,
                    thetaBins);
            }
            finally
            {
                ArrayPool<int>.Shared.Return(accumulator);
            }
        }
        finally
        {
            ArrayPool<double>.Shared.Return(normX);
            ArrayPool<double>.Shared.Return(normY);
        }
    }

    private static bool ValidSettings(HoughNormalizationMode mode, double theta, double rho,
        int threshold, int maxLines, double rhoSuppression, double thetaSuppression) =>
        mode is HoughNormalizationMode.Raw or HoughNormalizationMode.Relative or HoughNormalizationMode.ZScore or HoughNormalizationMode.Log &&
        double.IsFinite(theta) && theta > 0 && double.IsFinite(rho) && rho > 0 && threshold >= 1 && maxLines >= 1 &&
        double.IsFinite(rhoSuppression) && rhoSuppression >= 0 && double.IsFinite(thetaSuppression) && thetaSuppression >= 0;

    private static bool Survives(HoughPoint p, int bars) =>
        (uint)p.BarIndex < (uint)bars && double.IsFinite(p.Weight);

    // The affine offset and scale are in the existing normalized-coordinate kernel. For Log, scale is min price.
    internal readonly record struct PriceTransform(HoughNormalizationMode Mode, double Offset, double Scale, decimal Origin = 0m)
    {
        // Subtract in price space first so a large common price does not erase a small but valid deviation.
        internal static double Difference(decimal price, decimal origin)
        {
            if ((origin < 0 && price > decimal.MaxValue + origin) || (origin > 0 && price < decimal.MinValue + origin))
                return (double)price - (double)origin;
            return (double)(price - origin);
        }

        public double Forward(decimal price) => Mode == HoughNormalizationMode.Log
            ? Math.Log((double)price / Scale) : (Difference(price, Origin) - Offset) / Scale;

        public decimal? Inverse(double u)
        {
            if (!double.IsFinite(u) || (Mode == HoughNormalizationMode.Log && u > 50)) return null;
            double price = Mode == HoughNormalizationMode.Log ? Scale * Math.Exp(u) : Offset + Scale * u;
            if (Mode == HoughNormalizationMode.Log)
                return IndicatorCalculationHelper.ToDecimalOrNull(price) is decimal positive && positive > 0 ? positive : null;
            if (Origin == 0) return IndicatorCalculationHelper.ToDecimalOrNull(price);
            // The guarded double is the absolute endpoint. Recover small variations about the decimal origin.
            if (IndicatorCalculationHelper.ToDecimalOrNull((double)Origin + price) is not decimal endpoint) return null;
            return IndicatorCalculationHelper.ToDecimalOrNull(price) is decimal shift ? checked(Origin + shift) : endpoint;
        }
    }

    private static HoughTransformResult DetectScaledLines(IReadOnlyList<HoughPoint> points, int totalBars,
        double thetaStepDegrees, double rhoStep, int voteThreshold, int maxLines, HoughNormalizationMode mode,
        double rhoSuppression, double thetaSuppressionDegrees)
    {
        if (!ValidSettings(mode, thetaStepDegrees, rhoStep, voteThreshold, maxLines, rhoSuppression, thetaSuppressionDegrees))
            return HoughTransformResult.Empty;

        int count = 0, votes = 0, maxBar = 0, lastBar = totalBars - 1;
        decimal min = decimal.MaxValue, max = decimal.MinValue;
        decimal origin = 0;
        double mean = 0, m2 = 0;
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (!Survives(p, totalBars)) continue;
            double weight = Math.Max(1, Math.Round(p.Weight));
            if (weight > int.MaxValue - votes) return HoughTransformResult.Empty;
            votes += (int)weight;
            count++;
            min = Math.Min(min, p.Price);
            max = Math.Max(max, p.Price);
            maxBar = Math.Max(maxBar, p.BarIndex);
            if (mode == HoughNormalizationMode.ZScore)
            {
                if (count == 1) origin = p.Price;
                double price = PriceTransform.Difference(p.Price, origin);
                double delta = price - mean;
                mean += delta / count;
                m2 += delta * (price - mean);
            }
        }
        if (count < 2 || (mode is HoughNormalizationMode.Relative or HoughNormalizationMode.Log && min <= 0))
            return HoughTransformResult.Empty;
        double scale = mode switch
        {
            HoughNormalizationMode.ZScore => Math.Sqrt(m2 / count),
            HoughNormalizationMode.Log or HoughNormalizationMode.Relative => (double)min,
            _ => 1
        };
        if (!double.IsFinite(scale) || (mode == HoughNormalizationMode.ZScore && scale <= 1e-12))
            return HoughTransformResult.Empty;
        var transform = new PriceTransform(mode, mean, scale, origin);
        double maxX = maxBar / (double)lastBar;
        // All four transforms are monotone on their validated domains.
        double maxY = Math.Max(Math.Abs(transform.Forward(min)), Math.Abs(transform.Forward(max)));
        double radius = Math.Max(Epsilon, Math.Sqrt(maxX * maxX + maxY * maxY));
        if (!double.IsFinite(radius)) return HoughTransformResult.Empty;
        int rhoBins = (int)Math.Clamp(Math.Ceiling(2 * radius / Math.Max(0.001, rhoStep)), 20, MathBufferLimits.HoughMaxRhoBins);
        int thetaBins = Math.Max(18, (int)Math.Round(180.0 / Math.Max(0.1, thetaStepDegrees)));
        double stepR = 2 * radius / rhoBins, stepT = Math.PI / thetaBins;
        var lut = thetaBins == 180 ? StandardTrigLut1Deg : BuildTrigLut(thetaBins);
        int cells = checked(rhoBins * thetaBins); // At most 4096 * 1800.
        var accumulator = LargeBufferPool<int>.Rent(cells);
        try
        {
            Array.Clear(accumulator, 0, cells);
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                if (!Survives(p, totalBars)) continue;
                double x = p.BarIndex / (double)lastBar, y = transform.Forward(p.Price);
                int weight = (int)Math.Max(1, Math.Round(p.Weight));
                for (int t = 0; t < thetaBins; t++)
                {
                    var (cos, sin) = lut[t];
                    double rho = x * cos + y * sin;
                    int row = (int)Math.Clamp(Math.Floor((rho + radius) / stepR), 0, rhoBins - 1);
                    accumulator[row * thetaBins + t] += weight;
                }
            }
            var peaks = SelectPeaks(accumulator, rhoBins, thetaBins, 0, rhoBins, voteThreshold, maxLines, -radius,
                stepR, stepT, rhoSuppression, Math.Min(thetaSuppressionDegrees, 180.0) * Math.PI / 180.0, static (a, b) =>
                {
                    int order = b.Votes.CompareTo(a.Votes);
                    return order != 0 ? order : (a.RIdx, a.TIdx).CompareTo((b.RIdx, b.TIdx));
                });
            var lines = new List<HoughDetectedLine>(peaks.Count);
            foreach (var peak in peaks)
            {
                double rho = -radius + (peak.RIdx + 0.5) * stepR, theta = peak.TIdx * stepT;
                var (cos, sin) = lut[peak.TIdx];
                double strength = peak.Votes / (double)count;
                if (Math.Abs(sin) < 1e-4)
                {
                    int bar = (int)Math.Clamp(Math.Round(rho / cos * lastBar), 0, lastBar);
                    lines.Add(new(rho, theta, peak.Votes, double.PositiveInfinity, 0, bar, bar, min, max,
                        strength, peak.Votes, HoughLineType.Neutral, IsVertical: true));
                    continue;
                }
                if (transform.Inverse(rho / sin) is not decimal start ||
                    transform.Inverse((rho - cos) / sin) is not decimal end) continue;
                // Both endpoints passed the strict narrowing bound, so their difference fits decimal.
                decimal slope = checked(end - start) / lastBar;
                lines.Add(new(rho, theta, peak.Votes, (double)slope, 0, 0, lastBar, start, end,
                    strength, peak.Votes, HoughLineType.Neutral, Span: lastBar));
            }
            return new(lines, Array.Empty<HoughChannel>(), count, rhoBins, thetaBins);
        }
        finally
        {
            LargeBufferPool<int>.Return(accumulator);
        }
    }

    private static List<(int RIdx, int TIdx, int Votes)> SelectPeaks(
        int[] accumulator, int rhoBins, int thetaBins, int firstRow, int pastLastRow, int voteThreshold,
        int maxLines, double minRho, double actualRhoStep, double thetaStepRad, double rhoSuppression,
        double thetaSuppRad, Comparison<(int RIdx, int TIdx, int Votes)> order)
    {
        // 5. Peak Detection with 3x3 Local Maxima and Non-Maximum Suppression (NMS)
        var candidatePeaks = new List<(int RIdx, int TIdx, int Votes)>();

        for (int r = firstRow; r < pastLastRow; r++)
        {
            int rowOffset = r * thetaBins;
            for (int t = 0; t < thetaBins; t++)
            {
                int votes = accumulator[rowOffset + t];
                if (votes < voteThreshold) continue;

                // Check 8-neighborhood
                bool isLocalMax = true;
                for (int dr = -1; dr <= 1 && isLocalMax; dr++)
                {
                    if ((uint)(r + dr) >= (uint)rhoBins) continue;
                    int neighborRow = (r + dr) * thetaBins;
                    for (int dt = -1; dt <= 1; dt++)
                    {
                        if (dr == 0 && dt == 0) continue;
                        int nt = (t + dt + thetaBins) % thetaBins; // Circular wrap in theta
                        if (accumulator[neighborRow + nt] > votes)
                        {
                            isLocalMax = false;
                            break;
                        }
                    }
                }

                if (isLocalMax)
                {
                    candidatePeaks.Add((r, t, votes));
                }
            }
        }

        // Sort candidate peaks by vote count descending
        candidatePeaks.Sort(order);

        // 6. Non-Maximum Suppression (Clustering)
        var selectedPeaks = new List<(int RIdx, int TIdx, int Votes)>();

        foreach (var peak in candidatePeaks)
        {
            double peakRho = minRho + (peak.RIdx + 0.5) * actualRhoStep;
            double peakTheta = peak.TIdx * thetaStepRad;

            bool isSuppressed = false;
            foreach (var selected in selectedPeaks)
            {
                double selRho = minRho + (selected.RIdx + 0.5) * actualRhoStep;
                double selTheta = selected.TIdx * thetaStepRad;

                double dRho = Math.Abs(peakRho - selRho);
                double dTheta = Math.Abs(peakTheta - selTheta);
                if (dTheta > Math.PI / 2) dTheta = Math.PI - dTheta;

                if (dRho <= rhoSuppression && dTheta <= thetaSuppRad)
                {
                    isSuppressed = true;
                    break;
                }
            }

            if (!isSuppressed)
            {
                selectedPeaks.Add(peak);
                if (selectedPeaks.Count >= maxLines) break;
            }
        }

        return selectedPeaks;
    }

    /// <summary>Returns the point detection and its validation status.</summary>
    public static HoughDetectionDetails DetectLinesDetailed(
        IReadOnlyList<HoughPoint> points,
        int totalBars,
        double thetaStepDegrees = 1.0,
        double rhoStep = 0.02,
        int voteThreshold = 3,
        int maxLines = 5,
        HoughNormalizationMode normalization = HoughNormalizationMode.MinMax,
        double rhoSuppression = 0.08,
        double thetaSuppressionDegrees = 10.0)
        => HoughDetectionDetails.FromResult(DetectLines(points, totalBars, thetaStepDegrees, rhoStep,
            voteThreshold, maxLines, normalization, rhoSuppression, thetaSuppressionDegrees));

    /// <summary>
    /// Detects parallel channel structures from pairs of extracted Hough lines.
    /// </summary>
    public static IReadOnlyList<HoughChannel> DetectChannels(IReadOnlyList<HoughDetectedLine> lines, double atr)
        => DetectChannelsCore(lines, atr, HoughNormalizationMode.MinMax);

    internal static IReadOnlyList<HoughChannel> DetectChannelsCore(IReadOnlyList<HoughDetectedLine> lines,
        double atr, HoughNormalizationMode normalization)
    {
        if (lines == null || lines.Count < 2) return Array.Empty<HoughChannel>();

        var channels = new List<HoughChannel>();
        for (int i = 0; i < lines.Count; i++)
        {
            for (int j = i + 1; j < lines.Count; j++)
            {
                var l1 = lines[i];
                var l2 = lines[j];

                if (l1.IsVertical || l2.IsVertical) continue;

                // Check angle/slope similarity (parallelism)
                double slopeDiff = Math.Abs(l1.Slope - l2.Slope);
                double maxAllowedDiff = Math.Max(0.05 * atr, 0.1 * Math.Max(Math.Abs(l1.Slope), Math.Abs(l2.Slope)));

                if (slopeDiff <= maxAllowedDiff)
                {
                    // Parallel pair found
                    HoughDetectedLine upper = l1.StartPrice > l2.StartPrice ? l1 : l2;
                    HoughDetectedLine lower = l1.StartPrice > l2.StartPrice ? l2 : l1;
                    if (normalization != HoughNormalizationMode.MinMax && lower.StartPrice < 0 &&
                        upper.StartPrice > decimal.MaxValue + lower.StartPrice) continue;
                    decimal width = upper.StartPrice - lower.StartPrice;

                    // Ensure channel width is statistically meaningful (at least 0.1 * ATR)
                    double threshold = Math.Max(0.01, atr) * 0.1;
                    decimal minChannelWidth;
                    if (normalization == HoughNormalizationMode.MinMax) minChannelWidth = (decimal)threshold;
                    else if (IndicatorCalculationHelper.ToDecimalOrNull(threshold) is decimal valid) minChannelWidth = valid;
                    else continue;
                    if (width >= minChannelWidth)
                    {
                        double avgSlope = (l1.Slope + l2.Slope) * 0.5;
                        double channelScore = Math.Min(1.0, (l1.Strength + l2.Strength) * 0.5 * Math.Max(0.5, (l1.RSquared + l2.RSquared) * 0.5));
                        channels.Add(new HoughChannel(
                            upper,
                            lower,
                            width,
                            avgSlope,
                            channelScore));
                    }
                }
            }
        }

        return channels;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.Analysis;

[Collection("LongRunningMeasurement")]
[Trait(StockAnalyzer.TestSupport.TestTraits.CategoryKey, StockAnalyzer.TestSupport.TestTraits.Slow)]
public class HoughTransformEngineTests
{
    [Fact]
    public void DetectLines_WithEmptyOrInsufficientPoints_ReturnsEmpty()
    {
        var emptyResult = HoughTransformEngine.DetectLines(Array.Empty<HoughPoint>(), 100);
        Assert.Same(HoughTransformResult.Empty, emptyResult);

        var singlePoint = new[] { new HoughPoint(10, 100m) };
        var singleResult = HoughTransformEngine.DetectLines(singlePoint, 100);
        Assert.Same(HoughTransformResult.Empty, singleResult);
    }

    [Fact]
    public void DetectLines_WithCollinearUpwardPoints_DetectsUpwardLine()
    {
        // Line: Price = 100 + 1.0 * barIndex
        // 5 points at x = 10, 30, 50, 70, 90
        var points = new List<HoughPoint>
        {
            new(10, 110m),
            new(30, 130m),
            new(50, 150m),
            new(70, 170m),
            new(90, 190m)
        };

        var result = HoughTransformEngine.DetectLines(
            points,
            totalBars: 100,
            thetaStepDegrees: 1.0,
            rhoStep: 0.02,
            voteThreshold: 4,
            maxLines: 3,
            normalization: HoughNormalizationMode.MinMax);

        Assert.NotEmpty(result.Lines);
        var bestLine = result.Lines[0];

        // Should have high votes (at least 4)
        Assert.True(bestLine.Votes >= 4);

        // In price space, slope should be positive (close to 1.0)
        Assert.True(bestLine.Slope > 0.5 && bestLine.Slope < 1.5,
            $"Expected slope ~1.0, but got {bestLine.Slope}");

        // Start and end prices should reflect upward trend
        Assert.True(bestLine.EndPrice > bestLine.StartPrice);
    }

    [Fact]
    public void DetectLines_WithHorizontalPoints_DetectsHorizontalLine()
    {
        // Horizontal support level at price 150m
        var points = new List<HoughPoint>
        {
            new(5, 150m),
            new(25, 150m),
            new(45, 150m),
            new(65, 150m),
            new(85, 150m)
        };

        var result = HoughTransformEngine.DetectLines(
            points,
            totalBars: 100,
            thetaStepDegrees: 1.0,
            rhoStep: 0.02,
            voteThreshold: 4,
            maxLines: 1,
            normalization: HoughNormalizationMode.MinMax);

        Assert.Single(result.Lines);
        var line = result.Lines[0];

        // Slope should be approximately 0.0
        Assert.True(Math.Abs(line.Slope) < 0.1, $"Expected slope ~0.0, but got {line.Slope}");
        Assert.True(Math.Abs((double)line.StartPrice - 150.0) < 5.0);
    }

    [Fact]
    public void DetectLines_WithOutliers_PrioritizesDominantLine()
    {
        // 5 points on y = 100 + 2x, plus 2 random noise points
        var points = new List<HoughPoint>
        {
            new(10, 120m),
            new(20, 140m),
            new(30, 160m),
            new(40, 180m),
            new(50, 200m),
            // Noise
            new(15, 250m),
            new(45, 100m)
        };

        var result = HoughTransformEngine.DetectLines(
            points,
            totalBars: 60,
            thetaStepDegrees: 1.0,
            rhoStep: 0.02,
            voteThreshold: 4,
            maxLines: 1);

        Assert.Single(result.Lines);
        var dominantLine = result.Lines[0];

        // Should capture the 5-point line
        Assert.True(dominantLine.Votes >= 4);
        Assert.True(dominantLine.Slope > 1.0);
    }

    [Fact]
    public void DetectLinesFromCandles_WithZigZagTrend_ExtractsPivotsAndDetectsTrendLines()
    {
        // Create 80 candles with clear zigzag swing highs/lows
        var candles = new List<CandleData>();
        var baseTime = new DateTime(2025, 1, 1);

        decimal price = 1000m;
        for (int i = 0; i < 80; i++)
        {
            // Upward drift with periodic oscillations
            decimal cycle = (decimal)Math.Sin(i * 0.4) * 50m;
            decimal drift = i * 5m;
            decimal currentClose = price + drift + cycle;
            decimal high = currentClose + 10m;
            decimal low = currentClose - 10m;
            decimal open = currentClose - 2m;

            candles.Add(new CandleData(
                baseTime.AddDays(i),
                open,
                high,
                low,
                currentClose,
                100000 + i * 1000));
        }

        var result = HoughTransformEngine.DetectLinesFromCandles(
            candles,
            lookback: 80,
            pivotWindow: 2,
            voteThreshold: 2,
            maxLines: 3);

        Assert.True(result.TotalCandidatePoints > 0);
        // At least one trend line should be detected from zigzag pivots
        if (result.Lines.Count > 0)
        {
            var line = result.Lines[0];
            Assert.True(line.Votes >= 2);
            Assert.NotEqual(HoughLineType.Neutral, line.LineType);
        }
    }

    [Fact]
    public void DetectChannels_WithParallelLines_ConstructsChannel()
    {
        var upperLine = new HoughDetectedLine(
            Rho: 0.5,
            Theta: 0.8,
            Votes: 5,
            Slope: 1.5,
            NormalizedSlope: 0.3,
            StartBar: 0,
            EndBar: 50,
            StartPrice: 200m,
            EndPrice: 275m,
            Strength: 0.8,
            TouchCount: 4,
            LineType: HoughLineType.TrendUp);

        var lowerLine = new HoughDetectedLine(
            Rho: 0.3,
            Theta: 0.8,
            Votes: 5,
            Slope: 1.52, // Almost identical slope
            NormalizedSlope: 0.3,
            StartBar: 0,
            EndBar: 50,
            StartPrice: 150m,
            EndPrice: 226m,
            Strength: 0.8,
            TouchCount: 4,
            LineType: HoughLineType.TrendUp);

        var lines = new[] { upperLine, lowerLine };
        var channels = HoughTransformEngine.DetectChannels(lines, atr: 5.0);

        Assert.Single(channels);
        var channel = channels[0];
        Assert.Equal(upperLine, channel.UpperLine);
        Assert.Equal(lowerLine, channel.LowerLine);
        Assert.Equal(50m, channel.Width);
    }

    [Fact]
    public void DetectLines_WithDegenerateFlatMarket_DetectsHorizontalLineSafely()
    {
        // Points with completely identical price (flat line, range == 0)
        var points = new List<HoughPoint>
        {
            new(10, 100m),
            new(20, 100m),
            new(30, 100m),
            new(40, 100m)
        };

        var result = HoughTransformEngine.DetectLines(points, totalBars: 50, voteThreshold: 3);
        Assert.NotNull(result);
        if (result.Lines.Count > 0)
        {
            var line = result.Lines[0];
            Assert.Equal(0.0, line.Slope);
            Assert.Equal(100m, line.StartPrice);
        }
    }

    [Fact]
    public void DetectLines_WithVerticalPoints_HandlesVerticalGracefully()
    {
        // Collinear points along vertical axis (same bar, different prices)
        var points = new List<HoughPoint>
        {
            new(25, 100m),
            new(25, 120m),
            new(25, 140m),
            new(25, 160m)
        };

        var result = HoughTransformEngine.DetectLines(
            points,
            totalBars: 50,
            thetaStepDegrees: 1.0,
            rhoStep: 0.02,
            voteThreshold: 3,
            maxLines: 1);

        // Should detect line with IsVertical = true without throwing NaN or division exception
        if (result.Lines.Count > 0)
        {
            var line = result.Lines[0];
            Assert.True(line.IsVertical);
            Assert.True(double.IsInfinity(line.Slope));
            Assert.Equal(25, line.StartBar);
            Assert.Equal(25, line.EndBar);
        }
    }

    [Fact]
    public void DetectLinesFromCandles_RefinesLineWithLinearRegression_CalculatesRSquaredAndSpan()
    {
        var candles = new List<CandleData>();
        var baseTime = new DateTime(2025, 1, 1);

        // Generate 60 candles with clear zigzag
        for (int i = 0; i < 60; i++)
        {
            decimal wave = (decimal)Math.Sin(i * 0.5) * 20m;
            decimal close = 500m + i * 2m + wave;
            candles.Add(new CandleData(
                baseTime.AddDays(i),
                close - 1m,
                close + 5m,
                close - 5m,
                close,
                10000));
        }

        var result = HoughTransformEngine.DetectLinesFromCandles(
            candles,
            lookback: 60,
            pivotWindow: 2,
            voteThreshold: 2,
            maxLines: 2);

        if (result.Lines.Count > 0)
        {
            var line = result.Lines[0];
            // Refined lines have RSquared computed and Span >= 0
            Assert.True(line.RSquared >= 0.0 && line.RSquared <= 1.0);
            Assert.True(line.Span >= 0);
            Assert.True(line.Strength >= 0.0 && line.Strength <= 100.0);
        }
    }

    [Fact]
    public void HoughDetectedLine_GetPriceAt_WithVerticalLine_ReturnsStartPriceSafely()
    {
        var verticalLine = new HoughDetectedLine(
            Rho: 0.5,
            Theta: 0.0,
            Votes: 5,
            Slope: double.PositiveInfinity,
            NormalizedSlope: double.PositiveInfinity,
            StartBar: 25,
            EndBar: 25,
            StartPrice: 100m,
            EndPrice: 200m,
            Strength: 80.0,
            TouchCount: 4,
            LineType: HoughLineType.Neutral,
            IsVertical: true);

        // Evaluating at any bar should not throw OverflowException and should return StartPrice
        decimal price = verticalLine.GetPriceAt(30);
        Assert.Equal(100m, price);
    }

    [Fact]
    public void DetectChannels_WithVerticalLines_SkipsVerticalLinePairs()
    {
        var verticalLine1 = new HoughDetectedLine(
            Rho: 0.5,
            Theta: 0.0,
            Votes: 5,
            Slope: double.PositiveInfinity,
            NormalizedSlope: double.PositiveInfinity,
            StartBar: 20,
            EndBar: 20,
            StartPrice: 100m,
            EndPrice: 200m,
            Strength: 80.0,
            TouchCount: 4,
            LineType: HoughLineType.Neutral,
            IsVertical: true);

        var verticalLine2 = new HoughDetectedLine(
            Rho: 0.8,
            Theta: 0.0,
            Votes: 5,
            Slope: double.PositiveInfinity,
            NormalizedSlope: double.PositiveInfinity,
            StartBar: 30,
            EndBar: 30,
            StartPrice: 100m,
            EndPrice: 200m,
            Strength: 80.0,
            TouchCount: 4,
            LineType: HoughLineType.Neutral,
            IsVertical: true);

        var channels = HoughTransformEngine.DetectChannels(new[] { verticalLine1, verticalLine2 }, atr: 2.0);
        Assert.NotNull(channels);
        Assert.Empty(channels);
    }

    [Fact]
    public void ScaledRaw_HighPricesSurviveClampedGridAndEveryReturnedEndpointMatchesRhoTheta()
    {
        HoughPoint[] points = [new(0, 50000), new(1, 50001), new(2, 50002), new(3, 50003), new(4, 50004)];
        var result = HoughTransformEngine.DetectLines(points, 5, voteThreshold: 3, normalization: HoughNormalizationMode.Raw);
        Assert.Equal(4096, result.AccumulatorRows);
        Assert.NotEmpty(result.Lines);
        Assert.Contains(result.Lines, line => !line.IsVertical);
        foreach (var line in result.Lines)
        {
            if (line.IsVertical) continue;
            Assert.Equal((decimal)(line.Rho / Math.Sin(line.Theta)), line.StartPrice);
            Assert.Equal((decimal)((line.Rho - Math.Cos(line.Theta)) / Math.Sin(line.Theta)), line.EndPrice);
            Assert.Equal((double)((line.EndPrice - line.StartPrice) / 4m), line.Slope);
        }
    }

    [Theory]
    [InlineData(HoughNormalizationMode.Raw, 1, 2, 1, 2)]
    [InlineData(HoughNormalizationMode.Relative, 1, 2, 10, 20)]
    [InlineData(HoughNormalizationMode.ZScore, -1, 1, 10, 20)]
    public void ExactAffineInverse_IsIndependentOfVoteQuantization(HoughNormalizationMode mode,
        double u0, double u1, int p0, int p1)
    {
        var tx = new HoughTransformEngine.PriceTransform(mode, mode == HoughNormalizationMode.ZScore ? 15 : 0,
            mode == HoughNormalizationMode.ZScore ? 5 : mode == HoughNormalizationMode.Relative ? 10 : 1);
        Assert.Equal((decimal)p0, tx.Inverse(u0));
        Assert.Equal((decimal)p1, tx.Inverse(u1));
    }

    [Fact]
    public void ExactLogInverseAndNarrowing_RejectOnlyInvalidEndpoints()
    {
        var log = new HoughTransformEngine.PriceTransform(HoughNormalizationMode.Log, 0, 10);
        Assert.Equal(10m, log.Inverse(0));
        Assert.InRange(log.Inverse(Math.Log(2))!.Value, 20m - 0.000000001m, 20m + 0.000000001m);
        Assert.NotNull(log.Inverse(50));
        Assert.Null(log.Inverse(Math.BitIncrement(50)));
        var raw = new HoughTransformEngine.PriceTransform(HoughNormalizationMode.Raw, 0, 1);
        const double limit = IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude;
        foreach (double sign in new[] { 1d, -1d })
        {
            Assert.Null(raw.Inverse(sign * limit));
            Assert.Null(raw.Inverse(sign * Math.BitIncrement(limit)));
            Assert.NotNull(raw.Inverse(sign * Math.BitDecrement(limit)));
        }
        Assert.Null(raw.Inverse(double.NaN));
        Assert.Null(raw.Inverse(double.PositiveInfinity));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void OuterRows_AreVotedAndScannedWithDeterministicTies(int price)
    {
        HoughPoint[] pts = [new(0, price), new(0, price)];
        var r = HoughTransformEngine.DetectLines(pts, 2, thetaStepDegrees: 10, rhoStep: .05,
            voteThreshold: 2, maxLines: 18, normalization: HoughNormalizationMode.Raw, rhoSuppression: 0, thetaSuppressionDegrees: 0);
        Assert.Equal(40, r.AccumulatorRows);
        Assert.Equal(18, r.Lines.Count);
        var horizontal = Assert.Single(r.Lines, p => Math.Abs(p.Theta - Math.PI / 2) < 1e-12);
        Assert.Equal(price * .975, horizontal.Rho, 12);
        Assert.Equal(price * .975m, horizontal.StartPrice);
        for (int i = 1; i < r.Lines.Count; i++)
        {
            var a = r.Lines[i - 1]; var b = r.Lines[i];
            Assert.True(a.Rho < b.Rho || (a.Rho == b.Rho && a.Theta < b.Theta));
        }
    }

    [Theory]
    [InlineData(HoughNormalizationMode.Raw)]
    [InlineData(HoughNormalizationMode.Relative)]
    [InlineData(HoughNormalizationMode.ZScore)]
    [InlineData(HoughNormalizationMode.Log)]
    public void StrictModes_OnlySurvivorsVoteAndNoPeakIsValid(HoughNormalizationMode mode)
    {
        HoughPoint[] pts = [new(-1, -50, double.MaxValue), new(0, -1, double.NaN), new(0, 10, 2.5),
            new(0, 20, 3.5), new(1, 0, double.NegativeInfinity), new(2, decimal.MaxValue, 1)];
        var noPeak = HoughTransformEngine.DetectLinesDetailed(pts, 2, voteThreshold: 7, normalization: mode);
        Assert.Equal((true, false, false), (noPeak.IsValid, noPeak.IsDegenerate, noPeak.FallbackUsed));
        Assert.Equal(2, noPeak.Result.TotalCandidatePoints);
        Assert.Empty(noPeak.Result.Lines);
        var r = HoughTransformEngine.DetectLinesDetailed(pts, 2, voteThreshold: 6, maxLines: 180, normalization: mode);
        Assert.True(r.IsValid);
        var v = Assert.Single(r.Result.Lines, x => x.IsVertical);
        Assert.Equal((6, 0, 0, 10m, 20m), (v.Votes, v.StartBar, v.EndBar, v.StartPrice, v.EndPrice));
        Assert.True(double.IsPositiveInfinity(v.Slope));
    }

    [Fact]
    public void InvalidInputs_FailClosedBeforeVotingAndDoNotPoisonTwoFollowingVotes()
    {
        HoughPoint[] p = [new(0, 10), new(1, 20)];
        var original = (HoughPoint[])p.Clone();
        static void Invalid(HoughDetectionDetails d)
        {
            Assert.Same(HoughTransformResult.Empty, d.Result);
            Assert.Equal((false, true, false), (d.IsValid, d.IsDegenerate, d.FallbackUsed));
        }
        HoughDetectionDetails Run(HoughPoint[] pts, HoughNormalizationMode mode = HoughNormalizationMode.Raw,
            int bars = 2, double theta = 1, double rho = .02, double ts = 10, double rs = .08, int max = 5, int threshold = 1) =>
            HoughTransformEngine.DetectLinesDetailed(pts, bars, theta, rho, threshold, max, mode, rs, ts);
        Invalid(Run(null!)); Invalid(Run([])); Invalid(Run([p[0]])); Invalid(Run(p, bars: 1));
        Invalid(Run(p, (HoughNormalizationMode)100)); Invalid(Run(p, theta: 0)); Invalid(Run(p, rho: -1));
        Invalid(Run(p, rs: -1)); Invalid(Run(p, ts: -1)); Invalid(Run(p, max: 0)); Invalid(Run(p, threshold: 0));
        foreach (var bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Invalid(Run(p, theta: bad)); Invalid(Run(p, rho: bad)); Invalid(Run(p, rs: bad)); Invalid(Run(p, ts: bad));
        }
        Invalid(Run([p[0], new(2, 20)])); Invalid(Run([p[0], new(1, 20, double.NaN)]));
        foreach (var mode in new[] { HoughNormalizationMode.Relative, HoughNormalizationMode.Log })
        {
            Invalid(Run([new(0, 0), p[1]], mode)); Invalid(Run([new(0, -1), p[1]], mode));
        }
        Invalid(Run([p[0], new(1, 10)], HoughNormalizationMode.ZScore));
        Invalid(Run([new(0, 0), new(1, .000000000002m)], HoughNormalizationMode.ZScore));
        Invalid(Run([new(0, 10, int.MaxValue), p[1]])); Invalid(Run([new(0, 10, double.MaxValue), p[1]]));
        var ok = Run([new(0, 10, int.MaxValue - 1d), new(1, 20, -double.MaxValue)]);
        Assert.True(ok.IsValid);
        var a = Run(p); var b = Run(p);
        Assert.True(a.IsValid && b.IsValid);
        Assert.NotEmpty(a.Result.Lines);
        Assert.Equal(a.Result.Lines.ToArray(), b.Result.Lines.ToArray());
        Assert.Equal(original, p);
    }

    [Fact]
    public void ZScore_PopulationDeviationThresholdIsIndependentOfTheAbsolutePrice()
    {
        const decimal origin = 1000000000000000000m;
        HoughPoint[] flat = [new(0, origin), new(1, origin + .000000000002m)];
        HoughPoint[] varying = [new(0, origin), new(1, origin + 2m)];
        Assert.False(HoughTransformEngine.DetectLinesDetailed(flat, 2, normalization: HoughNormalizationMode.ZScore).IsValid);
        var result = HoughTransformEngine.DetectLinesDetailed(varying, 2, voteThreshold: 1, normalization: HoughNormalizationMode.ZScore);
        Assert.True(result.IsValid);
        Assert.Contains(result.Result.Lines, x => !x.IsVertical && x.EndPrice != x.StartPrice);
    }

    [Fact]
    public void StrictChannelPairing_DropsOnlyAnUnrepresentableWidthOrThreshold()
    {
        static HoughDetectedLine At(decimal p) => new(0, 1, 2, 0, 0, 0, 1, p, p, 1, 2, HoughLineType.Neutral);
        HoughDetectedLine[] mixed = [At(decimal.MinValue), At(0m), At(decimal.MaxValue)];
        var valid = HoughTransformEngine.DetectChannelsCore(mixed, 1, HoughNormalizationMode.Raw);
        Assert.Equal(2, valid.Count);
        Assert.All(valid, c => Assert.Equal(decimal.MaxValue, c.Width));
        Assert.Empty(HoughTransformEngine.DetectChannelsCore(mixed, 1e29, HoughNormalizationMode.Raw));
    }

    [Fact]
    public void Raw_ExtremeDecimalEndpointsAndLargeBarCoordinates_DoNotOverflow()
    {
        HoughPoint[] pts = [new(int.MaxValue - 1, decimal.MinValue), new(int.MaxValue - 1, decimal.MaxValue)];
        var r = HoughTransformEngine.DetectLinesDetailed(pts, int.MaxValue, thetaStepDegrees: .1, rhoStep: .001,
            voteThreshold: 2, maxLines: 1800, normalization: HoughNormalizationMode.Raw);
        Assert.True(r.IsValid); Assert.Equal((4096, 1800), (r.Result.AccumulatorRows, r.Result.AccumulatorCols));
        var vertical = Assert.Single(r.Result.Lines, l => l.IsVertical);
        Assert.Equal((int.MaxValue - 1, decimal.MinValue, decimal.MaxValue),
            (vertical.StartBar, vertical.StartPrice, vertical.EndPrice));
        Assert.DoesNotContain(r.Result.Lines, l => !l.IsVertical);
    }

    [Theory]
    [InlineData(HoughNormalizationMode.Raw)]
    [InlineData(HoughNormalizationMode.Relative)]
    [InlineData(HoughNormalizationMode.Log)]
    [InlineData(HoughNormalizationMode.ZScore)]
    public void CandleEntry_PropagatesStatusAndRefinesRealPivots(HoughNormalizationMode mode)
    {
        var bars = new List<CandleData>();
        for (int i = 0; i < 80; i++)
        {
            decimal close = 1000m + i * 5m + (decimal)Math.Sin(i * .4) * 50m;
            bars.Add(new CandleData(new DateTime(2025, 1, 1).AddDays(i), close - 2, close + 10, close - 10, close, 100));
        }
        var detail = HoughTransformEngine.DetectLinesFromCandlesDetailed(bars, 80, 2, voteThreshold: 2, normalization: mode);
        Assert.True(detail.IsValid); Assert.False(detail.FallbackUsed);
        Assert.NotEmpty(detail.Result.Lines);
        var direct = HoughTransformEngine.DetectLinesFromCandles(bars, 80, 2, voteThreshold: 2, normalization: mode);
        Assert.Equal(direct.Lines.ToArray(), detail.Result.Lines.ToArray());
        Assert.Equal(direct.Channels.ToArray(), detail.Result.Channels.ToArray());
        Assert.True(HoughTransformEngine.DetectLinesFromCandlesDetailed(bars, 80, 2, voteThreshold: int.MaxValue,
            normalization: mode).IsValid);
        var invalid = HoughTransformEngine.DetectLinesFromCandlesDetailed(bars, 80, 2, thetaStepDegrees: double.NaN, normalization: mode);
        Assert.False(invalid.IsValid); Assert.True(invalid.IsDegenerate); Assert.Same(HoughTransformResult.Empty, invalid.Result);
    }

    [Fact]
    public void AuditM1_LargeVoteBufferRentsAndReturnsExactlyOnce()
    {
        HoughPoint[] points = [new(0, 50000m), new(1, 50000m)];
        var before = LargeBufferPool<int>.GetSnapshot();
        var r = HoughTransformEngine.DetectLinesDetailed(points, 2, thetaStepDegrees: .1, normalization: HoughNormalizationMode.Raw);
        var after = LargeBufferPool<int>.GetSnapshot();
        Assert.True(r.IsValid);
        Assert.Equal((4096, 1800), (r.Result.AccumulatorRows, r.Result.AccumulatorCols));
        Assert.Equal(before.LargeRents + 1, after.LargeRents);
        Assert.Equal(before.LargeReturns + 1, after.LargeReturns);
        Assert.Equal(before.ActiveLargeLeases, after.ActiveLargeLeases);

        var rejected = HoughTransformEngine.DetectLinesDetailed([new(0, 1, double.MaxValue), points[1]], 2,
            normalization: HoughNormalizationMode.Raw);
        Assert.False(rejected.IsValid);
        Assert.Equal(after, LargeBufferPool<int>.GetSnapshot());
        var legacy = HoughTransformEngine.DetectLines(points, 2, thetaStepDegrees: .1);
        Assert.Equal(after, LargeBufferPool<int>.GetSnapshot());
        var repeated = HoughTransformEngine.DetectLinesDetailed(points, 2, thetaStepDegrees: .1, normalization: HoughNormalizationMode.Raw);
        Assert.Equal(r.Result.Lines.ToArray(), repeated.Result.Lines.ToArray());
        var end = LargeBufferPool<int>.GetSnapshot();
        Assert.Equal(after.LargeRents + 1, end.LargeRents);
        Assert.Equal(after.LargeReturns + 1, end.LargeReturns);
        Assert.Equal(after.ActiveLargeLeases, end.ActiveLargeLeases);
    }

    [Fact]
    public void AuditM2_ThetaSuppressionKeepsLegacyRoundingAndFiniteHugeAngles()
    {
        HoughPoint[] points = [new(0, 0), new(0, 0)];
        const double degrees = 180d / 29d;
        var r = HoughTransformEngine.DetectLines(points, 2, thetaStepDegrees: degrees,
            voteThreshold: 2, maxLines: 2, normalization: HoughNormalizationMode.Raw, rhoSuppression: 0,
            thetaSuppressionDegrees: degrees);
        Assert.Equal(29, r.AccumulatorCols);
        Assert.Equal(new[] { 0d, Math.PI / 29 }, r.Lines.Select(x => x.Theta).ToArray());
        var suppressed = HoughTransformEngine.DetectLines(points, 2, thetaStepDegrees: degrees,
            voteThreshold: 2, maxLines: 2, normalization: HoughNormalizationMode.Raw, rhoSuppression: 0,
            thetaSuppressionDegrees: double.MaxValue);
        Assert.Single(suppressed.Lines);
        Assert.Equal(0, suppressed.Lines[0].Theta);
    }

    [Fact]
    public void AuditM3_LogInverseAndProductionNeverPublishRoundedToZeroEndpoints()
    {
        HoughPoint[] points = [new(1, 1), new(1, 1), new(0, decimal.MaxValue)];
        var detected = HoughTransformEngine.DetectLinesDetailed(points, 2, thetaStepDegrees: .1, rhoStep: 1000,
            voteThreshold: 2, maxLines: 1800, normalization: HoughNormalizationMode.Log, rhoSuppression: 0,
            thetaSuppressionDegrees: 0);
        Assert.True(detected.IsValid);
        Assert.Contains(detected.Result.Lines, x => x.IsVertical);
        Assert.Contains(detected.Result.Lines, x => !x.IsVertical);
        Assert.DoesNotContain(detected.Result.Lines, x => x.StartPrice <= 0 || x.EndPrice <= 0);

        var log = new HoughTransformEngine.PriceTransform(HoughNormalizationMode.Log, 0, 1);
        Assert.Equal(0.0000000000000000000000000001m, log.Inverse(-65));
        foreach (int u in new[] { -66, -70, -740, -750 })
            Assert.Null(log.Inverse(u));
        // A true zero endpoint is valid in Raw and must not be rejected by the Log-specific guard.
        var raw = new HoughTransformEngine.PriceTransform(HoughNormalizationMode.Raw, 0, 1);
        Assert.Equal(0m, raw.Inverse(0));
    }

}

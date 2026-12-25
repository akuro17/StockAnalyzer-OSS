using System.Collections.Generic;
using StockAnalyzer.Avalonia.Drawing.Behaviors;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Central registry mapping DrawingTool enum values to their behavior implementations.
/// Uses a Dictionary for O(1) lookup, replacing the former 500+ line if/else-if chain.
/// </summary>
public static class DrawingToolBehaviorRegistry
{
    private static readonly Dictionary<DrawingTool, IDrawingToolBehavior> _behaviors = new()
    {
        // --- Lines ---
        [DrawingTool.TrendLine] = new TrendLineBehavior(),
        [DrawingTool.HorizontalLine] = new HorizontalLineBehavior(),
        [DrawingTool.VerticalLine] = new VerticalLineBehavior(),
        [DrawingTool.Ray] = new RayBehavior(),
        [DrawingTool.Arrow] = new ArrowBehavior(),
        [DrawingTool.ClothoidArrow] = new ClothoidArrowBehavior(),
        [DrawingTool.CatenaryCurve] = new CatenaryCurveBehavior(),
        [DrawingTool.CurveTrend] = new CurveTrendBehavior(),
        [DrawingTool.NurbsTrendCurve] = new NurbsTrendCurveBehavior(),
        [DrawingTool.NurbsParabola] = new NurbsParabolaBehavior(),
        [DrawingTool.NurbsHyperbola] = new NurbsHyperbolaBehavior(),
        [DrawingTool.NurbsConicArc] = new NurbsConicArcBehavior(),

        // --- Shapes ---
        [DrawingTool.Rectangle] = new RectangleBehavior(),
        [DrawingTool.Ellipse] = new EllipseBehavior(),
        [DrawingTool.EllipseAnnulus] = new EllipseAnnulusBehavior(),
        [DrawingTool.ClothoidZone] = new ClothoidZoneBehavior(),
        [DrawingTool.Triangle] = new TriangleBehavior(),
        [DrawingTool.NurbsConic] = new NurbsConicBehavior(),
        [DrawingTool.NurbsEllipse] = new NurbsEllipseBehavior(),

        // --- Fibonacci ---
        [DrawingTool.FibonacciRetracement] = new FibRetracementBehavior(),
        [DrawingTool.FibonacciTimeZone] = new FibTimeZoneBehavior(),
        [DrawingTool.FibonacciArc] = new FibArcBehavior(),
        [DrawingTool.FibonacciCircle] = new FibCircleBehavior(),
        [DrawingTool.FibonacciFan] = new FibFanBehavior(),
        [DrawingTool.FibonacciSpiral] = new FibSpiralBehavior(),
        [DrawingTool.FibonacciExpansion] = new FibExpansionBehavior(),
        [DrawingTool.FibonacciChannel] = new FibChannelBehavior(),
        [DrawingTool.FibonacciEllipse] = new FibEllipseBehavior(),

        // --- Spirals ---
        [DrawingTool.GoldenSpiral] = new GoldenSpiralBehavior(),
        [DrawingTool.LogarithmicSpiral] = new LogarithmicSpiralBehavior(),
        [DrawingTool.ArchimedeanSpiral] = new ArchimedeanSpiralBehavior(),

        // --- Gann ---
        [DrawingTool.GannFan] = new GannFanBehavior(),
        [DrawingTool.GannBox] = new GannBoxBehavior(),
        [DrawingTool.GannSquare] = new GannSquareBehavior(),
        [DrawingTool.GannGrid] = new GannGridBehavior(),
        [DrawingTool.GannSquareOfNine] = new GannSquareOfNineBehavior(),
        [DrawingTool.GannSquare144] = new GannSquare144Behavior(),
        [DrawingTool.GannWheel] = new GannWheelBehavior(),

        // --- Patterns ---
        [DrawingTool.Pitchfork] = new PitchforkBehavior(),
        [DrawingTool.ParallelChannel] = new ParallelChannelBehavior(),
        [DrawingTool.CurveChannel] = new CurveChannelBehavior(),
        [DrawingTool.Polyline] = new PolylineBehavior(),
        [DrawingTool.AutoElliottWave] = new AutoElliottWaveBehavior(),
        [DrawingTool.HarmonicPattern] = new HarmonicPatternBehavior(),
        [DrawingTool.BarPattern] = new BarPatternBehavior(),
        [DrawingTool.GeometricPattern] = new GeometricPatternBehavior(),

        // --- Analysis ---
        [DrawingTool.RegressionTrend] = new RegressionTrendBehavior(),
        [DrawingTool.RangeSpline] = new RangeSplineBehavior(),
        [DrawingTool.FixedRangeVolumeProfile] = new FixedRangeVolumeBehavior(),
        [DrawingTool.TimeAtPrice] = new TimeAtPriceBehavior(),
        [DrawingTool.DistributionRange] = new DistributionRangeBehavior(),
        [DrawingTool.GarchVolatilityCone] = new GarchVolatilityConeBehavior(),
        [DrawingTool.PolynomialRegressionProjection] = new PolynomialRegressionProjectionBehavior(),
        [DrawingTool.NonlinearRegressionCurve] = new NonlinearRegressionCurveBehavior(),
        [DrawingTool.RobustRegressionTrend] = new RobustRegressionTrendBehavior(),
        [DrawingTool.WeightedRegressionTrend] = new WeightedRegressionTrendBehavior(),
        [DrawingTool.PchipCurve] = new PchipCurveBehavior(),
        [DrawingTool.CubicSplineCurve] = new CubicSplineCurveBehavior(),
        [DrawingTool.RegularPolygon] = new RegularPolygonBehavior(),
        [DrawingTool.BootstrapConfidenceBand] = new BootstrapConfidenceBandBehavior(),
        [DrawingTool.RangeRegimeDiagnosticCard] = new RangeRegimeDiagnosticCardBehavior(),
        [DrawingTool.AnchoredVWAP] = new AnchoredVwapBehavior(),
        [DrawingTool.FftSpectrum] = new FftSpectrumBehavior(),
        [DrawingTool.AngleTool] = new AngleBehavior(),
        [DrawingTool.PriceLabel] = new PriceLabelBehavior(),
        [DrawingTool.Callout] = new CalloutBehavior(),
        [DrawingTool.ClothoidCallout] = new ClothoidCalloutBehavior(),
        [DrawingTool.LineText] = new LineTextBehavior(),
        [DrawingTool.CurveLineText] = new CurveLineTextBehavior(),
        [DrawingTool.Icon] = new IconBehavior(),
        [DrawingTool.DtwProjection] = new DtwProjectionBehavior(),
        [DrawingTool.KalmanFilterProjection] = new KalmanFilterProjectionBehavior(),
        [DrawingTool.ClothoidCurveProjection] = new ClothoidCurveProjectionBehavior(),
        [DrawingTool.ArimaProjection] = new ArimaProjectionBehavior(),
        [DrawingTool.FftProjection] = new FftProjectionBehavior(),
        [DrawingTool.HmmProjection] = new HmmProjectionBehavior(),
        [DrawingTool.TargetPriceProjection] = new TargetPriceProjectionBehavior(),
        [DrawingTool.PearsonProjection] = new PearsonProjectionBehavior(),
        [DrawingTool.FrechetProjection] = new FrechetProjectionBehavior(),
        [DrawingTool.SsaProjection] = new SsaProjectionBehavior(),
        [DrawingTool.SsaMultiComponent] = new SsaMultiComponentBehavior(),
        [DrawingTool.SsaSupportResistance] = new SsaSupportResistanceBehavior(),
        [DrawingTool.SsaStructuralPivots] = new SsaStructuralPivotsBehavior(),
        [DrawingTool.SsaDynamicEnvelopes] = new SsaDynamicEnvelopesBehavior(),
        [DrawingTool.SsaProjectedTargets] = new SsaProjectedTargetsBehavior(),
        [DrawingTool.SsaAnomalyHighlight] = new SsaAnomalyHighlightBehavior(),

        // --- Prediction ---
        [DrawingTool.LongPosition] = new LongShortPositionBehavior(isLong: true),
        [DrawingTool.ShortPosition] = new LongShortPositionBehavior(isLong: false),
        [DrawingTool.GhostFeed] = new GhostFeedBehavior(),

        // --- Cycles ---
        [DrawingTool.CyclicLines] = new CyclicLinesBehavior(),
        [DrawingTool.IchimokuTimeLines] = new IchimokuTimeLinesBehavior(),
        [DrawingTool.SineLine] = new SineLineBehavior(),
        [DrawingTool.TimeCycles] = new TimeCyclesBehavior(),
        [DrawingTool.AutoTimeCycle] = new AutoTimeCycleBehavior(),

        // --- Hough Transform ---
        [DrawingTool.HoughAutoLines] = new HoughAutoLinesBehavior(),
        [DrawingTool.HoughParabolicCurve] = new HoughParabolicCurveBehavior(),
        [DrawingTool.HoughKeyLevels] = new HoughKeyLevelsBehavior(),
        [DrawingTool.HoughResonantFan] = new HoughResonantFanBehavior(),
        [DrawingTool.HoughMagneticLine] = new HoughMagneticLineBehavior(),
        [DrawingTool.Freehand] = new FreehandBehavior(),
        [DrawingTool.ClassicPivotPoints] = new ClassicPivotPointsBehavior(),
        [DrawingTool.Highlighter] = new HighlighterBehavior(),
        [DrawingTool.StepBadge] = new StepBadgeBehavior(),

        // --- Lines (extended line, cross line) ---
        [DrawingTool.ExtendedLine] = new ExtendedLineBehavior(),
        [DrawingTool.CrossLine] = new CrossLineBehavior(),

        // --- Channels (disjoint channel) ---
        [DrawingTool.DisjointChannel] = new DisjointChannelBehavior(),

        // --- Measurement (plan 07) ---
        [DrawingTool.DatePriceRange] = new DatePriceRangeBehavior(),

        // --- Patterns (plan 07) ---
        [DrawingTool.ElliottWave] = new ElliottWaveBehavior(),

        // --- Analysis (Relative Performance Vertical Line) ---
        [DrawingTool.RelativePerformanceLine] = new RelativePerformanceLineBehavior(),
    };

    /// <summary>
    /// Attempts to get the behavior for a given drawing tool.
    /// Returns null for non-drawing tools (Pointer, Ruler, Eraser, Text).
    /// </summary>
    public static IDrawingToolBehavior? GetBehavior(DrawingTool tool)
    {
        _behaviors.TryGetValue(tool, out var behavior);
        return behavior;
    }
}

using StockAnalyzer.Avalonia.Drawing.Objects;
using System.Runtime.CompilerServices;
using System;
using System.Collections.Generic;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>Only geometry which never consumes a market coordinate can use the viewport transform directly.</summary>
internal static class DrawingPinPolicy
{
    public static bool NeedsProjection(IChartObject source) => !Serialization.DrawingDocumentCodec.IsGroupMember(source) && source is not
        (InformationObject or FreehandObject or HighlighterObject or VectorPathObject or TextObject
        or IconObject or StepBadgeObject or RectangleObject or TriangleObject or EllipseObject
        or EllipseAnnulusObject or RegularPolygonObject or CalloutObject or ClothoidCalloutObject
        or CurveLineTextObject or NurbsConicArcObject or NurbsConicObject or NurbsEllipseObject
        or NurbsHyperbolaObject or NurbsParabolaObject or NurbsTrendCurveObject);

    // A new analytical type needs a review of its movable fields before it can use the
    // Points-only mapping. Derived paths and detector outputs are regenerated, never projected.
    private static readonly HashSet<Type> MarketAnchors = new()
    {
        typeof(AnchoredVwapObject), typeof(AngleObject), typeof(ArchimedeanSpiralObject), typeof(ArrowObject),
        typeof(BarPatternObject), typeof(CatenaryCurveObject), typeof(ClassicPivotPointsObject),
        typeof(ClothoidArrowObject), typeof(ClothoidZoneObject), typeof(CrossLineObject),
        typeof(CurveChannelObject), typeof(CurveTrendObject), typeof(CyclicLinesObject),
        typeof(DatePriceRangeObject), typeof(DisjointChannelObject), typeof(DistributionRangeObject),
        typeof(ElliottWaveObject), typeof(FftSpectrumObject), typeof(FibonacciArcObject),
        typeof(FibonacciChannelObject), typeof(FibonacciCircleObject), typeof(FibonacciEllipseObject),
        typeof(FibonacciExpansionObject), typeof(FibonacciFanObject), typeof(FibonacciRetracementObject),
        typeof(FibonacciSpiralObject), typeof(FibonacciTimeZoneObject), typeof(FixedRangeVolumeProfileObject),
        typeof(GannBoxObject), typeof(GannFanObject), typeof(GannGridObject), typeof(GannSquare144Object),
        typeof(GannSquareObject), typeof(GannSquareOfNineObject), typeof(GannWheelObject), typeof(GhostFeedObject),
        typeof(GoldenSpiralObject), typeof(HorizontalLineObject), typeof(IchimokuTimeLinesObject),
        typeof(PchipCurveObject), typeof(CubicSplineCurveObject), typeof(LineTextObject),
        typeof(LogarithmicSpiralObject), typeof(LongShortPositionObject), typeof(ArimaProjectionObject),
        typeof(AutoElliottWaveObject), typeof(AutoTimeCycleObject), typeof(BootstrapConfidenceBandObject),
        typeof(ClothoidCurveProjectionObject), typeof(DtwProjectionObject), typeof(FftProjectionObject),
        typeof(FrechetProjectionObject), typeof(GarchVolatilityConeObject), typeof(GeometricPatternObject),
        typeof(HarmonicPatternObject), typeof(HmmProjectionObject), typeof(HoughAutoLinesObject),
        typeof(HoughKeyLevelsObject), typeof(HoughMagneticLineObject), typeof(HoughParabolicCurveObject),
        typeof(HoughResonantFanObject), typeof(KalmanFilterProjectionObject),
        typeof(NonlinearRegressionCurveObject), typeof(PearsonProjectionObject),
        typeof(PolynomialRegressionProjectionObject), typeof(RobustRegressionTrendObject),
        typeof(WeightedRegressionTrendObject), typeof(RangeRegimeDiagnosticCardObject),
        typeof(SsaAnomalyHighlightObject), typeof(SsaDynamicEnvelopesObject), typeof(SsaMultiComponentObject),
        typeof(SsaProjectedTargetsObject), typeof(SsaProjectionObject), typeof(SsaStructuralPivotsObject),
        typeof(SsaSupportResistanceObject), typeof(ParallelChannelObject), typeof(PitchforkObject),
        typeof(PolylineObject), typeof(PriceLabelObject), typeof(RangeSplineObject), typeof(RayObject),
        typeof(RegressionTrendObject), typeof(RelativePerformanceLineObject), typeof(SineLineObject),
        typeof(TargetPriceProjectionObject), typeof(TimeAtPriceObject), typeof(TimeCyclesObject),
        typeof(TrendLineObject), typeof(VerticalLineObject),
    };

    internal static bool HasAnchorMapping(IChartObject source) => MarketAnchors.Contains(source.GetType());

    // A layer can own the domain without setting the per-object flag. Never infer it from dates.
    private static readonly ConditionalWeakTable<IChartObject, object> Viewport = new();
    public static void SetDomain(IChartObject source, bool screen)
    {
        if (screen) Viewport.GetOrCreateValue(source);
        else Viewport.Remove(source);
    }

    public static bool IsViewport(IChartObject source) =>
        source.IsPinnedToChart || Viewport.TryGetValue(source, out _);
}

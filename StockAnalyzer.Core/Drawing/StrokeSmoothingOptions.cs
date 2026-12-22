using System;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Drawing;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StrokeSmoothingMode
{
    None = 0,
    CatmullRomCentripetal = 1,
    CatmullRomUniform = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StrokeSimplificationDomain
{
    ScreenPixels = 0,
    NormalizedViewport = 1
}

public static class StrokeSmoothingLimits
{
    public const double MinEpsilonPx = 0.0;
    public const double MaxEpsilonPx = 50.0;
    public const double MinTension = 0.0;
    public const double MaxTension = 1.0;
    public const double MinCornerAngleDeg = 0.0;
    public const double MaxCornerAngleDeg = 180.0;
}

/// <summary>
/// Re-editable opt-in smoothing and simplification configuration for freehand strokes.
/// Default state is <see cref="StrokeSmoothingMode.None"/> with zero simplification,
/// guaranteeing exact raw stroke rendering and zero overhead for legacy objects.
/// </summary>
public readonly record struct StrokeSmoothingSettings(
    StrokeSmoothingMode Mode,
    StrokeSimplificationDomain Domain,
    double SimplificationEpsilonPx,
    double Tension,
    double? CornerAngleThresholdDeg)
{
    public static StrokeSmoothingSettings Default => new(
        StrokeSmoothingMode.None,
        StrokeSimplificationDomain.ScreenPixels,
        0.0,
        0.0,
        null);

    [JsonIgnore]
    public bool IsDefaultLegacy =>
        Mode == StrokeSmoothingMode.None &&
        SimplificationEpsilonPx <= 0.0 &&
        !CornerAngleThresholdDeg.HasValue;

    public void Validate()
    {
        if (!Enum.IsDefined(Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "Undefined StrokeSmoothingMode.");
        }

        if (!Enum.IsDefined(Domain))
        {
            throw new ArgumentOutOfRangeException(nameof(Domain), Domain, "Undefined StrokeSimplificationDomain.");
        }

        if (!double.IsFinite(SimplificationEpsilonPx) ||
            SimplificationEpsilonPx < StrokeSmoothingLimits.MinEpsilonPx ||
            SimplificationEpsilonPx > StrokeSmoothingLimits.MaxEpsilonPx)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SimplificationEpsilonPx),
                SimplificationEpsilonPx,
                $"SimplificationEpsilonPx must be finite and within [{StrokeSmoothingLimits.MinEpsilonPx}, {StrokeSmoothingLimits.MaxEpsilonPx}].");
        }

        if (!double.IsFinite(Tension) ||
            Tension < StrokeSmoothingLimits.MinTension ||
            Tension > StrokeSmoothingLimits.MaxTension)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Tension),
                Tension,
                $"Tension must be finite and within [{StrokeSmoothingLimits.MinTension}, {StrokeSmoothingLimits.MaxTension}].");
        }

        if (CornerAngleThresholdDeg.HasValue)
        {
            double angle = CornerAngleThresholdDeg.Value;
            if (!double.IsFinite(angle) ||
                angle <= StrokeSmoothingLimits.MinCornerAngleDeg ||
                angle >= StrokeSmoothingLimits.MaxCornerAngleDeg)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(CornerAngleThresholdDeg),
                    angle,
                    $"CornerAngleThresholdDeg must be finite and strictly inside ({StrokeSmoothingLimits.MinCornerAngleDeg}, {StrokeSmoothingLimits.MaxCornerAngleDeg}).");
            }
        }
    }
}

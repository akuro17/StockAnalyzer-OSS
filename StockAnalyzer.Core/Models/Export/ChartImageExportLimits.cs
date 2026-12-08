namespace StockAnalyzer.Core.Models.Export;

/// <summary>
/// Single Source of Truth for chart image export bounds, preset dimensions, quality limits, and layout constants.
/// </summary>
public static class ChartImageExportLimits
{
    public const int MinCustomDimension = 100;
    public const int MaxDimensionLimit = 8192;
    public const int MinServiceDimension = 1;
    public const int MinQuality = 10;
    public const int MaxQuality = 100;
    public const int DefaultQuality = 90;
    public const float HeaderBannerHeight = 52f;
    public const double FallbackBaseWidth = 800.0;
    public const double FallbackBaseHeight = 600.0;
    public const int PresetHdWidth = 1280;
    public const int PresetHdHeight = 720;
    public const int PresetFhdWidth = 1920;
    public const int PresetFhdHeight = 1080;
    public const int Preset4kWidth = 3840;
    public const int Preset4kHeight = 2160;
}

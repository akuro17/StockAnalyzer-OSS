using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SkiaSharp;

namespace StockAnalyzer.Core.Rendering;

/// <summary>Strategy for drawing an optional header band above the chart panels.</summary>
internal interface IChartHeaderRenderer
{
    /// <summary>Reserved height in pixels at the top of the image (0 for no header).</summary>
    int HeaderHeightPx { get; }

    /// <summary>Draws the header into the reserved top band [0, HeaderHeightPx).</summary>
    void Draw(
        SKCanvas canvas,
        AiChartLayout layout,
        ChartRenderPalette palette,
        IChartTextPolicy textPolicy,
        AiChartHeaderMetadata? metadata,
        IReadOnlyList<CandleData> candles);
}

/// <summary>No-op header renderer reserving 0 px (used by "AiRecognitionV1" and headerless user renders).</summary>
internal sealed class NullChartHeaderRenderer : IChartHeaderRenderer
{
    public static readonly NullChartHeaderRenderer Instance = new();

    private NullChartHeaderRenderer()
    {
    }

    public int HeaderHeightPx => 0;

    public void Draw(
        SKCanvas canvas,
        AiChartLayout layout,
        ChartRenderPalette palette,
        IChartTextPolicy textPolicy,
        AiChartHeaderMetadata? metadata,
        IReadOnlyList<CandleData> candles)
    {
        // Intentionally empty.
    }
}

/// <summary>
/// Renders the 52 px embedded chart header band for user-styled chart exports:
/// Row 1: left = symbol + company name (ShortName -> LongName -> omitted) + [Timeframe]; right = indicator summary (max 42% width, truncated).
/// Row 2: left = last bar date and close price (InvariantCulture); right = brand and data timestamp.
/// </summary>
internal sealed class UserChartHeaderRenderer : IChartHeaderRenderer
{
    public const int DefaultHeaderHeightPx = 52;
    public static readonly UserChartHeaderRenderer Instance = new();

    private const float Row1FontSizePx = 13f;
    private const float Row2FontSizePx = 11f;
    private const float Row1BaselineYPx = 20f;
    private const float Row2BaselineYPx = 40f;
    private const float ColumnGapPx = 12f;
    private const float MaxIndicatorWidthRatio = 0.42f;
    private const float MaxRightRow2WidthRatio = 0.45f;

    private UserChartHeaderRenderer()
    {
    }

    public int HeaderHeightPx => DefaultHeaderHeightPx;

    public void Draw(
        SKCanvas canvas,
        AiChartLayout layout,
        ChartRenderPalette palette,
        IChartTextPolicy textPolicy,
        AiChartHeaderMetadata? metadata,
        IReadOnlyList<CandleData> candles)
    {
        int width = layout.WidthPx;
        int height = HeaderHeightPx;

        using var fill = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
            Color = palette.HeaderBackground.ToSKColor(),
        };
        canvas.DrawRect(0, 0, width, height, fill);

        fill.Color = palette.HeaderBorder.ToSKColor();
        canvas.DrawRect(0, height - 1, width, 1, fill);

        float leftX = AiChartImageStyle.MarginLeftPx;
        float rightX = width - AiChartImageStyle.MarginLeftPx;
        float usableWidth = Math.Max(0f, rightX - leftX);
        if (usableWidth <= 0f)
        {
            return;
        }

        SKColor primaryColor = palette.HeaderPrimaryText.ToSKColor();
        SKColor secondaryColor = palette.HeaderSecondaryText.ToSKColor();

        canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(0, 0, width, height - 1));

            // Row 1: right indicator summary (up to 42% of usable width) and left title.
            string rawIndicators = metadata?.IndicatorSummary is { } summary ? textPolicy.Sanitize(summary).Trim() : string.Empty;
            float indicatorsWidth = 0f;
            if (rawIndicators.Length > 0)
            {
                float maxIndicatorsWidth = usableWidth * MaxIndicatorWidthRatio;
                string drawnIndicators = textPolicy.TruncateWithEllipsis(rawIndicators, Row2FontSizePx, maxIndicatorsWidth);
                if (drawnIndicators.Length > 0)
                {
                    indicatorsWidth = textPolicy.MeasureText(drawnIndicators, Row2FontSizePx);
                    textPolicy.DrawText(canvas, drawnIndicators, rightX - indicatorsWidth, Row1BaselineYPx, Row2FontSizePx, secondaryColor);
                }
            }

            string rawTitle = BuildTitleText(metadata, textPolicy);
            if (rawTitle.Length > 0)
            {
                float maxTitleWidth = indicatorsWidth > 0f
                    ? Math.Max(0f, usableWidth - indicatorsWidth - ColumnGapPx)
                    : usableWidth;
                string drawnTitle = textPolicy.TruncateWithEllipsis(rawTitle, Row1FontSizePx, maxTitleWidth, bold: true);
                if (drawnTitle.Length > 0)
                {
                    textPolicy.DrawText(canvas, drawnTitle, leftX, Row1BaselineYPx, Row1FontSizePx, primaryColor, bold: true);
                }
            }

            // Row 2: right brand / dataAsOf and left last bar date + close.
            string rawRightRow2 = BuildRightRow2Text(metadata, textPolicy);
            float rightRow2Width = 0f;
            if (rawRightRow2.Length > 0)
            {
                float maxRightWidth = usableWidth * MaxRightRow2WidthRatio;
                string drawnRightRow2 = textPolicy.TruncateWithEllipsis(rawRightRow2, Row2FontSizePx, maxRightWidth);
                if (drawnRightRow2.Length > 0)
                {
                    rightRow2Width = textPolicy.MeasureText(drawnRightRow2, Row2FontSizePx);
                    textPolicy.DrawText(canvas, drawnRightRow2, rightX - rightRow2Width, Row2BaselineYPx, Row2FontSizePx, secondaryColor);
                }
            }

            string rawLeftRow2 = BuildLeftRow2Text(candles);
            if (rawLeftRow2.Length > 0)
            {
                float maxLeftWidth = rightRow2Width > 0f
                    ? Math.Max(0f, usableWidth - rightRow2Width - ColumnGapPx)
                    : usableWidth;
                string drawnLeftRow2 = textPolicy.TruncateWithEllipsis(rawLeftRow2, Row2FontSizePx, maxLeftWidth);
                if (drawnLeftRow2.Length > 0)
                {
                    textPolicy.DrawText(canvas, drawnLeftRow2, leftX, Row2BaselineYPx, Row2FontSizePx, secondaryColor);
                }
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    internal static string BuildTitleText(AiChartHeaderMetadata? metadata, IChartTextPolicy textPolicy)
    {
        if (metadata is null)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(64);
        string? symbol = Clean(metadata.Symbol, textPolicy);
        string? company = Clean(metadata.ShortName, textPolicy) ?? Clean(metadata.LongName, textPolicy);
        string? timeframe = Clean(metadata.Timeframe, textPolicy);

        if (symbol is not null)
        {
            builder.Append(symbol);
        }

        if (company is not null)
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(company);
        }

        if (timeframe is not null)
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append('[');
            builder.Append(timeframe);
            builder.Append(']');
        }

        return builder.ToString();
    }

    internal static string BuildLeftRow2Text(IReadOnlyList<CandleData> candles)
    {
        if (candles.Count == 0)
        {
            return string.Empty;
        }

        CandleData last = candles[candles.Count - 1];
        string dateText = last.Timestamp.ToString(AiChartImageStyle.DateFormat, CultureInfo.InvariantCulture);
        string closeText = AiChartImageRenderer.FormatPrice(last.Close);
        return $"{dateText}  Close: {closeText}";
    }

    internal static string BuildRightRow2Text(AiChartHeaderMetadata? metadata, IChartTextPolicy textPolicy)
    {
        if (metadata is null)
        {
            return string.Empty;
        }

        string? brand = Clean(metadata.Brand, textPolicy);
        string? dataAsOf = Clean(metadata.DataAsOf, textPolicy);

        if (brand is not null && dataAsOf is not null)
        {
            return $"{brand} | {dataAsOf}";
        }

        return brand ?? dataAsOf ?? string.Empty;
    }

    private static string? Clean(string? value, IChartTextPolicy textPolicy)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string cleaned = textPolicy.Sanitize(value).Trim();
        return cleaned.Length > 0 ? cleaned : null;
    }
}

using System;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Avalonia.Views.Chart.Renderers;

/// <summary>
/// Renders the specified price series as discrete geometric dot markers (Dot Chart).
/// Follows ZeroAllocation principles with pre-cached paints and reusable paths.
/// </summary>
public sealed class DotChartRenderer : IChartRenderer, IDisposable
{
    private readonly SKPaint _upPaint;
    private readonly SKPaint _downPaint;
    private readonly SKPaint _naturalPaint;
    private readonly SKPath _diamondPath;

    public DotChartRenderer()
    {
        _upPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _downPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _naturalPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _diamondPath = new SKPath();
    }

    /// <summary>
    /// Bars of Heikin-Ashi history replayed before the first visible bar. The seed error of the recursion halves every bar,
    /// so 50 bars leave about 2^-50 (below 1e-15) of the seed difference.
    /// </summary>
    private const int HeikinAshiWarmupBars = 50;

    /// <summary>
    /// Advances the Heikin-Ashi (Open, Close) state by <paramref name="candle"/> through the SSoT step: the seed values while no
    /// previous state exists, otherwise <see cref="HeikinAshiConverter.NextState"/>. Allocation-free.
    /// Internal for unit testing.
    /// </summary>
    internal static void AdvanceHeikinAshiState(CoreCandleData candle, ref decimal? prevHaOpen, ref decimal? prevHaClose)
    {
        var (haOpen, haClose) = prevHaOpen.HasValue && prevHaClose.HasValue
            ? HeikinAshiConverter.NextState(candle, prevHaOpen.Value, prevHaClose.Value)
            : HeikinAshiConverter.CalculateInitialValues(candle);
        prevHaOpen = haOpen;
        prevHaClose = haClose;
    }

    /// <summary>
    /// Computes the effective rendering radius given the base radius and candle width.
    /// Clamps between MinEffectiveRadius (0.5) and baseRadius, scaling by SpacingMarginFactor (0.45).
    /// Internal for unit testing.
    /// </summary>
    internal static float CalculateEffectiveRadius(float baseRadius, float candleWidth)
    {
        return DotPrimaryGeometry.CalculateRadius(baseRadius, candleWidth);
    }

    /// <summary>
    /// Computes the scaled radius for Diamond shape to equalize visual area with Circle.
    /// Internal for unit testing.
    /// </summary>
    internal static float CalculateDiamondRadius(float effectiveRadius)
    {
        return DotPrimaryGeometry.CalculateDiamondRadius(effectiveRadius);
    }

    /// <summary>
    /// Evaluates the direction / polarity for dot marker color.
    /// Returns 1 for Up, -1 for Down, 0 for Neutral.
    /// Internal for unit testing.
    /// </summary>
    internal static int EvaluateDirection(decimal currentPrice, decimal? previousPrice)
    {
        return DotPrimaryGeometry.Direction(currentPrice, previousPrice);
    }

    public void Render(SKCanvas canvas, Rect chartArea, ChartDataSnapshot snapshot, IChartRenderConfig baseConfig)
    {
        if (baseConfig is not IDotChartRenderConfig config) return;
        if (snapshot.Candles == null || snapshot.Candles.Count == 0) return;
        if (config.Transform is not ICoordinateTransform transform) return;

        _upPaint.Color = config.DotUpColor.ToSkColor();
        _downPaint.Color = config.DotDownColor.ToSkColor();
        _naturalPaint.Color = config.DotNaturalColor.ToSkColor();

        // Calculate Interval for Time-Based Width
        TimeSpan interval = TimeSpan.FromDays(1);
        if (snapshot.Candles.Count > 1)
        {
            interval = snapshot.Candles[1].Timestamp - snapshot.Candles[0].Timestamp;
        }

        bool isIndexMode = config.ChartType.IsIndexBased();

        double x0;
        double x1;
        if (isIndexMode)
        {
            x0 = transform.ChartToScreen(new ChartPoint(new DateTime(snapshot.StartIndex), 0)).X;
            x1 = transform.ChartToScreen(new ChartPoint(new DateTime(snapshot.StartIndex + 1), 0)).X;
        }
        else
        {
            x0 = transform.ChartToScreen(new ChartPoint(snapshot.Candles[0].Timestamp, 0)).X;
            x1 = transform.ChartToScreen(new ChartPoint(snapshot.Candles[0].Timestamp + interval, 0)).X;
        }

        float candleWidth = (float)(x1 - x0);
        float baseRadius = (float)config.DotBaseRadius;
        float effectiveRadius = CalculateEffectiveRadius(baseRadius, candleWidth);
        float diameter = effectiveRadius * 2f;
        float diamondR = CalculateDiamondRadius(effectiveRadius);

        float chartLeft = (float)chartArea.Left;
        float chartTop = (float)chartArea.Top;
        float chartRight = (float)chartArea.Right;
        float chartBottom = (float)chartArea.Bottom;

        decimal? prevPrice = null;
        decimal? prevClose = null;
        decimal? prevHaOpen = null;
        decimal? prevHaClose = null;

        bool isHeikinAshi = PriceDataHelper.IsHeikinAshi(config.DotPriceType);

        // Scrolled viewport continuity: initialize prevPrice from preceding candle if available
        if (snapshot.StartIndex > 0 && snapshot.AllCandles != null && snapshot.StartIndex - 1 < snapshot.AllCandles.Count)
        {
            decimal? precedingHaOpen = null;
            decimal? precedingHaClose = null;
            if (isHeikinAshi)
            {
                // Warm up Heikin-Ashi recursive open/close state from up to HeikinAshiWarmupBars bars back for convergence
                int warmupStart = Math.Max(0, snapshot.StartIndex - HeikinAshiWarmupBars);
                // One allocation-free pass: the state through the preceding bar (input of the first visible dot) and the state
                // before it (input of the preceding bar's own price; null seeds the warm-up bar itself).
                (prevHaOpen, prevHaClose) = HeikinAshiConverter.GetStateAt(snapshot.AllCandles, snapshot.StartIndex - 1, warmupStart, out var stateBeforePreceding);
                if (stateBeforePreceding is { } before)
                {
                    precedingHaOpen = before.haOpen;
                    precedingHaClose = before.haClose;
                }
            }

            var precedingCandle = snapshot.AllCandles[snapshot.StartIndex - 1];
            prevPrice = PriceDataHelper.ExtractPrice(precedingCandle, config.DotPriceType, null, precedingHaOpen, precedingHaClose);
            prevClose = precedingCandle.Close;
        }

        for (int i = 0; i < snapshot.Candles.Count; i++)
        {
            var candle = snapshot.Candles[i];

            decimal price = PriceDataHelper.ExtractPrice(candle, config.DotPriceType, prevClose, prevHaOpen, prevHaClose);

            // Log scale boundary guard: non-positive prices cannot be projected onto log axis
            if (snapshot.PriceScale == PriceScaleType.Log && price <= 0m)
            {
                prevPrice = price;
                prevClose = candle.Close;
                if (isHeikinAshi)
                {
                    AdvanceHeikinAshiState(candle, ref prevHaOpen, ref prevHaClose);
                }
                continue;
            }

            SKPaint paint = EvaluateDirection(price, prevPrice) switch
            {
                > 0 => _upPaint,
                < 0 => _downPaint,
                _ => _naturalPaint,
            };

            // Update state for next candle
            prevPrice = price;
            prevClose = candle.Close;

            if (isHeikinAshi)
            {
                AdvanceHeikinAshiState(candle, ref prevHaOpen, ref prevHaClose);
            }

            float x;
            if (isIndexMode)
            {
                int absoluteIndex = snapshot.StartIndex + i;
                x = (float)transform.ChartToScreen(new ChartPoint(new DateTime(absoluteIndex), 0)).X + chartLeft;
            }
            else
            {
                x = (float)transform.ChartToScreen(new ChartPoint(candle.Timestamp, 0)).X + chartLeft;
            }

            float centerX = x + candleWidth / 2f;

            // Viewport boundary check: skip drawing if dot is completely outside the horizontal chart area
            if (centerX + effectiveRadius < chartLeft || centerX - effectiveRadius > chartRight)
            {
                continue;
            }

            float centerY = (float)transform.ChartToScreen(new ChartPoint(DateTime.MinValue, price)).Y + chartTop;

            // Viewport boundary check: skip drawing if dot is completely outside the vertical chart area
            if (centerY + effectiveRadius < chartTop || centerY - effectiveRadius > chartBottom)
            {
                continue;
            }

            DotPrimaryGeometry.Draw(new DotTarget(canvas, paint, _diamondPath), config.DotShape,
                centerX, centerY, effectiveRadius, diameter, diamondR);
        }
    }

    private readonly struct DotTarget(SKCanvas canvas, SKPaint paint, SKPath diamondPath) : IDotPrimaryGeometryTarget
    {
        public void Circle(float x, float y, float radius) => canvas.DrawCircle(x, y, radius, paint);
        public void Rectangle(float left, float top, float width, float height) => canvas.DrawRect(left, top, width, height, paint);
        public void Diamond(float x, float y, float top, float right, float bottom, float left)
        {
            diamondPath.Rewind();
            diamondPath.MoveTo(x, top);
            diamondPath.LineTo(right, y);
            diamondPath.LineTo(x, bottom);
            diamondPath.LineTo(left, y);
            diamondPath.Close();
            canvas.DrawPath(diamondPath, paint);
        }
    }

    public void Dispose()
    {
        _upPaint.Dispose();
        _downPaint.Dispose();
        _naturalPaint.Dispose();
        _diamondPath.Dispose();
    }
}

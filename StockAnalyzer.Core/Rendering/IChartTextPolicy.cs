using System;
using System.Text;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Internal text measurement, sanitization, truncation, and drawing policy for chart rendering.
/// Encapsulates font resolution so raw <see cref="SKTypeface"/> instances are never exposed to callers.
/// </summary>
internal interface IChartTextPolicy : IDisposable
{
    /// <summary>Sanitizes a label according to the policy (e.g. ASCII-only vs Unicode-preserving).</summary>
    string Sanitize(string text);

    /// <summary>Measures the horizontal advance width of <paramref name="text"/> in pixels.</summary>
    float MeasureText(string text, float fontSizePx, bool bold = false);

    /// <summary>Draws <paramref name="text"/> at baseline (<paramref name="x"/>, <paramref name="y"/>).</summary>
    void DrawText(SKCanvas canvas, string text, float x, float y, float fontSizePx, SKColor color, bool bold = false);

    /// <summary>Truncates <paramref name="text"/> to fit within <paramref name="maxWidthPx"/> using binary search, preserving UTF-16 surrogate pairs and appending "...".</summary>
    string TruncateWithEllipsis(string text, float fontSizePx, float maxWidthPx, bool bold = false);

    /// <summary>Measures and wraps multiline text with optional max-width and letter/line spacing.</summary>
    TextBlockLayoutResult MeasureAndWrapBlock(
        string text,
        float fontSizePx,
        bool bold = false,
        bool italic = false,
        float lineSpacingFactor = TextLayoutLimits.DefaultLineSpacingFactor,
        float? maxWidthPx = null,
        float letterSpacingPx = 0f)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Typeface = SKTypeface.Default,
            TextSize = fontSizePx,
            FakeBoldText = bold,
            TextSkewX = italic ? TextLayoutLimits.SyntheticItalicSkewX : 0f
        };
        return TextBlockLayoutEngine.MeasureAndWrap(text, paint, lineSpacingFactor, maxWidthPx, letterSpacingPx);
    }
}

/// <summary>
/// Stateless ASCII text policy used by "AiRecognitionV1".
/// Preserves byte-identical measurement and drawing behavior with <see cref="SKTypeface.Default"/> and zero-allocation fast-path for printable ASCII.
/// </summary>
internal sealed class AsciiChartTextPolicy : IChartTextPolicy
{
    public static readonly AsciiChartTextPolicy Instance = new();

    private const string Ellipsis = "...";

    private AsciiChartTextPolicy()
    {
    }

    public string Sanitize(string text) => AiChartImageRenderer.Ascii(text);

    public float MeasureText(string text, float fontSizePx, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0f;
        }

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Typeface = SKTypeface.Default,
            TextSize = fontSizePx,
            FakeBoldText = bold,
        };
        return paint.MeasureText(text);
    }

    public void DrawText(SKCanvas canvas, string text, float x, float y, float fontSizePx, SKColor color, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        using var font = new SKFont(SKTypeface.Default, fontSizePx) { Embolden = bold };
        using var paint = new SKPaint
        {
            Color = color,
            IsAntialias = true,
            Typeface = SKTypeface.Default,
            TextSize = fontSizePx,
            FakeBoldText = bold,
        };
        canvas.DrawText(text, x, y, font, paint);
    }

    public string TruncateWithEllipsis(string text, float fontSizePx, float maxWidthPx, bool bold = false)
    {
        if (string.IsNullOrEmpty(text) || maxWidthPx <= 0f)
        {
            return string.Empty;
        }

        string sanitized = Sanitize(text);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Typeface = SKTypeface.Default,
            TextSize = fontSizePx,
            FakeBoldText = bold,
        };

        return TruncateCore(sanitized, paint, maxWidthPx);
    }

    public void Dispose()
    {
        // Stateless singleton; nothing to dispose.
    }

    internal static string TruncateCore(string sanitized, SKPaint paint, float maxWidthPx)
    {
        if (paint.MeasureText(sanitized) <= maxWidthPx)
        {
            return sanitized;
        }

        if (paint.MeasureText(Ellipsis) > maxWidthPx)
        {
            return string.Empty;
        }

        int low = 0;
        int high = sanitized.Length;
        while (low < high)
        {
            int mid = low + ((high - low + 1) / 2);
            int safeMid = AdjustForSurrogateBoundary(sanitized, mid);
            string candidate = sanitized.Substring(0, safeMid) + Ellipsis;
            if (paint.MeasureText(candidate) <= maxWidthPx)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        int finalLength = AdjustForSurrogateBoundary(sanitized, low);
        return finalLength == 0 ? Ellipsis : sanitized.Substring(0, finalLength) + Ellipsis;
    }

    internal static int AdjustForSurrogateBoundary(string text, int length)
    {
        if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1]))
        {
            return length - 1;
        }

        return length;
    }
}

/// <summary>
/// Unicode-aware text policy backed by <see cref="IChartFontResolver"/> for CJK and international labels.
/// Uses SkiaSharp 2.88.9-compatible <see cref="SKPaint.MeasureText(string)"/> and disposes short-lived <see cref="SKFont"/> / <see cref="SKPaint"/> deterministically.
/// </summary>
internal sealed class UnicodeChartTextPolicy : IChartTextPolicy
{
    private readonly IChartFontResolver _fontResolver;
    private readonly string? _preferredFontFamily;
    private readonly bool _ownsResolver;
    private int _disposed;

    public UnicodeChartTextPolicy(IChartFontResolver fontResolver, string? preferredFontFamily = null, bool ownsResolver = true)
    {
        _fontResolver = fontResolver ?? throw new ArgumentNullException(nameof(fontResolver));
        _preferredFontFamily = preferredFontFamily;
        _ownsResolver = ownsResolver;
    }

    public string Sanitize(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        bool needsRewrite = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (IsDisallowedControl(c))
            {
                needsRewrite = true;
                break;
            }
        }

        if (!needsRewrite)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            builder.Append(IsDisallowedControl(c) ? ' ' : c);
        }

        return builder.ToString();
    }

    public float MeasureText(string text, float fontSizePx, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (string.IsNullOrEmpty(text))
        {
            return 0f;
        }

        using TypefaceLease lease = _fontResolver.AcquireForText(text, _preferredFontFamily);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Typeface = lease.Typeface,
            TextSize = fontSizePx,
            FakeBoldText = bold,
        };
        return paint.MeasureText(text);
    }

    public void DrawText(SKCanvas canvas, string text, float x, float y, float fontSizePx, SKColor color, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        using TypefaceLease lease = _fontResolver.AcquireForText(text, _preferredFontFamily);
        using var font = new SKFont(lease.Typeface, fontSizePx) { Embolden = bold };
        using var paint = new SKPaint
        {
            Color = color,
            IsAntialias = true,
            Typeface = lease.Typeface,
            TextSize = fontSizePx,
            FakeBoldText = bold,
        };
        canvas.DrawText(text, x, y, font, paint);
    }

    public string TruncateWithEllipsis(string text, float fontSizePx, float maxWidthPx, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (string.IsNullOrEmpty(text) || maxWidthPx <= 0f)
        {
            return string.Empty;
        }

        string sanitized = Sanitize(text);
        using TypefaceLease lease = _fontResolver.AcquireForText(sanitized, _preferredFontFamily);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Typeface = lease.Typeface,
            TextSize = fontSizePx,
            FakeBoldText = bold,
        };

        return AsciiChartTextPolicy.TruncateCore(sanitized, paint, maxWidthPx);
    }

    public TextBlockLayoutResult MeasureAndWrapBlock(
        string text,
        float fontSizePx,
        bool bold = false,
        bool italic = false,
        float lineSpacingFactor = TextLayoutLimits.DefaultLineSpacingFactor,
        float? maxWidthPx = null,
        float letterSpacingPx = 0f)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        string sanitized = TextBlockLayoutEngine.SanitizeAndCap(text);
        using TypefaceLease lease = _fontResolver.AcquireForText(sanitized, _preferredFontFamily);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Typeface = lease.Typeface,
            TextSize = fontSizePx,
            FakeBoldText = bold,
            TextSkewX = italic ? TextLayoutLimits.SyntheticItalicSkewX : 0f
        };
        return TextBlockLayoutEngine.MeasureAndWrap(sanitized, paint, lineSpacingFactor, maxWidthPx, letterSpacingPx);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _ownsResolver)
        {
            _fontResolver.Dispose();
        }
    }

    private static bool IsDisallowedControl(char c)
        => char.IsControl(c) || c == '\u2028' || c == '\u2029';
}

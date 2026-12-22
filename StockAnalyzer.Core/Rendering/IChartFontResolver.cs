using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Scoped lease over an <see cref="SKTypeface"/>.
/// Cached typefaces and <see cref="SKTypeface.Default"/> are never disposed by the lease; transient overflow typefaces are disposed when the lease ends.
/// </summary>
internal readonly struct TypefaceLease : IDisposable
{
    private readonly bool _ownsTypeface;

    public TypefaceLease(SKTypeface typeface, bool ownsTypeface)
    {
        Typeface = typeface ?? SKTypeface.Default;
        _ownsTypeface = ownsTypeface && !ReferenceEquals(Typeface, SKTypeface.Default);
    }

    public SKTypeface Typeface { get; }

    public void Dispose()
    {
        if (_ownsTypeface && !ReferenceEquals(Typeface, SKTypeface.Default))
        {
            Typeface.Dispose();
        }
    }
}

/// <summary>
/// Internal abstraction for resolving a typeface for chart text without exposing raw <see cref="SKTypeface"/> ownership to callers.
/// </summary>
internal interface IChartFontResolver : IDisposable
{
    /// <summary>Acquires a typeface lease capable of rendering <paramref name="text"/>.</summary>
    TypefaceLease AcquireForText(string text, string? preferredFontFamily = null);

    /// <summary>Resolves typeface for <paramref name="text"/> and reports truthful family fallback and missing glyph diagnostics.</summary>
    (TypefaceLease Lease, FontResolutionReport Report) ResolveWithDiagnostics(string text, string? preferredFontFamily = null)
    {
        TypefaceLease lease = AcquireForText(text, preferredFontFamily);
        string? normalized = TextBlockLayoutEngine.NormalizeRequestedFamily(preferredFontFamily);
        bool exactMatch = normalized is not null &&
            string.Equals(lease.Typeface.FamilyName, normalized, StringComparison.OrdinalIgnoreCase);
        FontResolutionReport report = TextBlockLayoutEngine.EvaluateFontResolution(preferredFontFamily, lease.Typeface, exactMatch, text);
        return (lease, report);
    }
}

/// <summary>
/// Thread-safe system font resolver backed by <see cref="SKFontManager.Default"/> with a bounded 64-entry struct-keyed cache.
/// Consolidates any CJK-containing text into a single CJK bucket (0x3042) even when preceded by punctuation or symbols,
/// caches fallback <see cref="SKTypeface.Default"/> entries within the cap, and never disposes <see cref="SKTypeface.Default"/>.
/// </summary>
internal sealed class SkiaSystemFontResolver : IChartFontResolver
{
    internal const int MaxCacheEntries = 64;
    internal const int HiraganaProbeCodePoint = 0x3042;
    internal const int KanjiProbeCodePoint = 0x682A;

    private readonly record struct FontCacheKey(string? Family, int BucketCodePoint);

    private readonly object _gate = new();
    private readonly Dictionary<FontCacheKey, SKTypeface> _cache = new();
    private int _disposed;

    internal int CacheCount
    {
        get
        {
            lock (_gate)
            {
                return _cache.Count;
            }
        }
    }

    public TypefaceLease AcquireForText(string text, string? preferredFontFamily = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        string? trimmedFamily = string.IsNullOrWhiteSpace(preferredFontFamily) ? null : preferredFontFamily.Trim();
        int bucketCodePoint = FindBucketCodePoint(text);

        if (bucketCodePoint < 0 && trimmedFamily is null)
        {
            return new TypefaceLease(SKTypeface.Default, ownsTypeface: false);
        }

        var cacheKey = new FontCacheKey(trimmedFamily, bucketCodePoint);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_cache.TryGetValue(cacheKey, out SKTypeface? cached))
            {
                return new TypefaceLease(cached, ownsTypeface: false);
            }
        }

        SKTypeface resolved = ResolveTypeface(trimmedFamily, bucketCodePoint);

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                DisposeIfOwned(resolved);
                throw new ObjectDisposedException(nameof(SkiaSystemFontResolver));
            }

            if (_cache.TryGetValue(cacheKey, out SKTypeface? existing))
            {
                if (!ReferenceEquals(resolved, existing))
                {
                    DisposeIfOwned(resolved);
                }

                return new TypefaceLease(existing, ownsTypeface: false);
            }

            if (_cache.Count < MaxCacheEntries)
            {
                _cache[cacheKey] = resolved;
                return new TypefaceLease(resolved, ownsTypeface: false);
            }

            // Cache is full: hand ownership to the caller lease for immediate disposal (never disposes Default).
            return new TypefaceLease(resolved, ownsTypeface: !ReferenceEquals(resolved, SKTypeface.Default));
        }
    }

    public (TypefaceLease Lease, FontResolutionReport Report) ResolveWithDiagnostics(string text, string? preferredFontFamily = null)
    {
        TypefaceLease lease = AcquireForText(text, preferredFontFamily);
        string? normalized = TextBlockLayoutEngine.NormalizeRequestedFamily(preferredFontFamily);
        bool exactMatch = normalized is not null &&
            string.Equals(lease.Typeface.FamilyName, normalized, StringComparison.OrdinalIgnoreCase);
        FontResolutionReport report = TextBlockLayoutEngine.EvaluateFontResolution(preferredFontFamily, lease.Typeface, exactMatch, text);
        return (lease, report);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            foreach (SKTypeface typeface in _cache.Values)
            {
                DisposeIfOwned(typeface);
            }

            _cache.Clear();
        }
    }

    internal static int FindBucketCodePoint(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return -1;
        }

        int firstNonAscii = -1;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int v = rune.Value;
            if (IsCjkCodePoint(v))
            {
                return HiraganaProbeCodePoint;
            }

            if (firstNonAscii < 0 && v > 0x7F)
            {
                firstNonAscii = v;
            }
        }

        return firstNonAscii;
    }

    private static bool IsCjkCodePoint(int v)
        => (v >= 0x3000 && v <= 0x303F)
           || (v >= 0x3040 && v <= 0x309F)
           || (v >= 0x30A0 && v <= 0x30FF)
           || (v >= 0x3400 && v <= 0x4DBF)
           || (v >= 0x4E00 && v <= 0x9FFF)
           || (v >= 0xFF00 && v <= 0xFFEF);

    private static SKTypeface ResolveTypeface(string? preferredFamily, int bucketCodePoint)
    {
        SKFontManager manager = SKFontManager.Default;

        if (preferredFamily is not null)
        {
            SKTypeface? matchedFamily = manager.MatchFamily(preferredFamily);
            if (matchedFamily is not null)
            {
                if (bucketCodePoint < 0 || HasGlyph(matchedFamily, bucketCodePoint))
                {
                    return matchedFamily;
                }

                DisposeIfOwned(matchedFamily);
            }
        }

        if (bucketCodePoint >= 0)
        {
            SKTypeface? matchedChar = manager.MatchCharacter(bucketCodePoint);
            if (matchedChar is not null)
            {
                return matchedChar;
            }

            if (bucketCodePoint != HiraganaProbeCodePoint)
            {
                SKTypeface? hiraganaFallback = manager.MatchCharacter(HiraganaProbeCodePoint);
                if (hiraganaFallback is not null)
                {
                    return hiraganaFallback;
                }
            }

            SKTypeface? kanjiFallback = manager.MatchCharacter(KanjiProbeCodePoint);
            if (kanjiFallback is not null)
            {
                return kanjiFallback;
            }
        }

        return SKTypeface.Default;
    }

    private static bool HasGlyph(SKTypeface typeface, int codePoint)
    {
        return typeface.GetGlyph(codePoint) != 0;
    }

    private static void DisposeIfOwned(SKTypeface? typeface)
    {
        if (typeface is not null && !ReferenceEquals(typeface, SKTypeface.Default))
        {
            typeface.Dispose();
        }
    }
}

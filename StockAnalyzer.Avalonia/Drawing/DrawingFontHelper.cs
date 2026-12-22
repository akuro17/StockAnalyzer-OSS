using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Central provider and resolver for chart drawing tool font families.
/// Provides Zero-Allocation typeface caching, deterministic fallback handling,
/// truthful fallback diagnostics, and an immutable list of available system fonts.
/// </summary>
public static class DrawingFontHelper
{
    public const string DefaultFontDisplayName = "(Default)";

    private readonly record struct StyledFontCacheKey(string Family, bool IsBold, bool IsItalic);

    private static readonly ConcurrentDictionary<string, SKTypeface> s_typefaceCache =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<StyledFontCacheKey, SKTypeface> s_styledTypefaceCache = new();
    private static readonly HashSet<string> s_knownFontFamilies =
        new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> AvailableFontFamilies { get; } = InitializeFontFamilies();

    private static IReadOnlyList<string> InitializeFontFamilies()
    {
        var list = new List<string> { DefaultFontDisplayName };
        var systemFamilies = SKFontManager.Default.FontFamilies
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

        foreach (var family in systemFamilies)
        {
            s_knownFontFamilies.Add(family);
            list.Add(family);
        }

        return list.AsReadOnly();
    }

    /// <summary>
    /// Resolves the specified font family name to a cached <see cref="SKTypeface"/>.
    /// Returns <see cref="DrawingThemeContext.DefaultTextTypeface"/> if the family name is null,
    /// empty, whitespace, equal to "(Default)", or does not exist on the current OS.
    /// </summary>
    public static SKTypeface ResolveTypeface(string? familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName) || familyName == DefaultFontDisplayName)
        {
            return DrawingThemeContext.DefaultTextTypeface;
        }

        return s_typefaceCache.GetOrAdd(familyName, name =>
        {
            if (!s_knownFontFamilies.Contains(name))
            {
                return DrawingThemeContext.DefaultTextTypeface;
            }

            var tf = SKTypeface.FromFamilyName(name);
            return tf ?? DrawingThemeContext.DefaultTextTypeface;
        });
    }

    public static SKTypeface ResolveTypeface(string? familyName, bool isBold, bool isItalic)
    {
        if (!isBold && !isItalic)
        {
            return ResolveTypeface(familyName);
        }

        string? normalized = TextBlockLayoutEngine.NormalizeRequestedFamily(familyName);
        string targetFamily = (normalized is not null && s_knownFontFamilies.Contains(normalized))
            ? normalized
            : (DrawingThemeContext.DefaultTextTypeface.FamilyName ?? string.Empty);

        var key = new StyledFontCacheKey(targetFamily, isBold, isItalic);
        return s_styledTypefaceCache.GetOrAdd(key, static k =>
        {
            var style = new SKFontStyle(
                k.IsBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                SKFontStyleWidth.Normal,
                k.IsItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

            if (!string.IsNullOrWhiteSpace(k.Family))
            {
                var styled = SKTypeface.FromFamilyName(k.Family, style);
                if (styled is not null)
                {
                    return styled;
                }
            }

            return DrawingThemeContext.DefaultTextTypeface;
        });
    }

    public static (SKTypeface Typeface, FontResolutionReport Report) ResolveTypefaceWithReport(
        string? familyName,
        string? sampleText = null,
        bool isBold = false,
        bool isItalic = false)
    {
        string? normalized = TextBlockLayoutEngine.NormalizeRequestedFamily(familyName);
        bool exactFamilyMatched = normalized is not null && s_knownFontFamilies.Contains(normalized);
        SKTypeface resolved = ResolveTypeface(familyName, isBold, isItalic);
        FontResolutionReport report = TextBlockLayoutEngine.EvaluateFontResolution(
            familyName,
            resolved,
            exactFamilyMatched,
            sampleText);
        return (resolved, report);
    }

    /// <summary>
    /// Testability seam: clears the internal typeface cache.
    /// </summary>
    internal static void ClearCacheForTesting()
    {
        s_typefaceCache.Clear();
        s_styledTypefaceCache.Clear();
    }
}

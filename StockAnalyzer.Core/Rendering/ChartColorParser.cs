using System;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Platform-agnostic, zero-allocation parser for chart color strings.
/// Supports <c>#RGB</c>, <c>#RRGGBB</c>, <c>#AARRGGBB</c>, and the W3C CSS opaque named colors (case-insensitive).
/// Rejects inputs longer than <see cref="MaxInputLength"/>, non-ASCII whitespace, <c>"transparent"</c>, and fully transparent colors (<c>A == 0</c>).
/// </summary>
public static class ChartColorParser
{
    /// <summary>Maximum allowed raw input length before trimming (DoS guard).</summary>
    public const int MaxInputLength = 64;

    private static readonly NamedColorEntry[] SortedCssNamedColors = BuildSortedNamedColors();

    /// <summary>Parses a nullable string into an <see cref="IndicatorColor"/>.</summary>
    public static bool TryParse(string? input, out IndicatorColor color, out string errorReason)
    {
        if (input is null)
        {
            color = default;
            errorReason = "Color value must not be null or empty.";
            return false;
        }

        return TryParse(input.AsSpan(), out color, out errorReason);
    }

    /// <summary>Parses a character span into an <see cref="IndicatorColor"/> without heap allocation.</summary>
    public static bool TryParse(ReadOnlySpan<char> input, out IndicatorColor color, out string errorReason)
    {
        color = default;

        if (input.Length > MaxInputLength)
        {
            errorReason = $"Color value exceeds maximum length of {MaxInputLength} characters.";
            return false;
        }

        ReadOnlySpan<char> trimmed = TrimAsciiWhitespace(input);
        if (trimmed.IsEmpty)
        {
            errorReason = "Color value must not be empty.";
            return false;
        }

        if (trimmed[0] == '#')
        {
            return TryParseHex(trimmed, out color, out errorReason);
        }

        return TryParseNamedColor(trimmed, out color, out errorReason);
    }

    private static bool TryParseHex(ReadOnlySpan<char> hex, out IndicatorColor color, out string errorReason)
    {
        color = default;

        byte a;
        byte r;
        byte g;
        byte b;

        switch (hex.Length)
        {
            case 4: // #RGB
                if (!TryHexNibble(hex[1], out int r4)
                    || !TryHexNibble(hex[2], out int g4)
                    || !TryHexNibble(hex[3], out int b4))
                {
                    errorReason = "Color hex literal contains an invalid hexadecimal digit.";
                    return false;
                }

                a = 255;
                r = (byte)((r4 << 4) | r4);
                g = (byte)((g4 << 4) | g4);
                b = (byte)((b4 << 4) | b4);
                break;

            case 7: // #RRGGBB
                if (!TryHexByte(hex[1], hex[2], out r)
                    || !TryHexByte(hex[3], hex[4], out g)
                    || !TryHexByte(hex[5], hex[6], out b))
                {
                    errorReason = "Color hex literal contains an invalid hexadecimal digit.";
                    return false;
                }

                a = 255;
                break;

            case 9: // #AARRGGBB
                if (!TryHexByte(hex[1], hex[2], out a)
                    || !TryHexByte(hex[3], hex[4], out r)
                    || !TryHexByte(hex[5], hex[6], out g)
                    || !TryHexByte(hex[7], hex[8], out b))
                {
                    errorReason = "Color hex literal contains an invalid hexadecimal digit.";
                    return false;
                }

                break;

            default:
                errorReason = "Hex color must use #RGB, #RRGGBB, or #AARRGGBB format.";
                return false;
        }

        if (a == 0)
        {
            errorReason = "Transparent color (alpha == 0) is not allowed.";
            return false;
        }

        color = IndicatorColor.FromArgb(a, r, g, b);
        errorReason = string.Empty;
        return true;
    }

    private static bool TryParseNamedColor(ReadOnlySpan<char> name, out IndicatorColor color, out string errorReason)
    {
        color = default;

        if (name.Length > 20)
        {
            errorReason = "Unknown CSS named color.";
            return false;
        }

        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')))
            {
                errorReason = "Color value must be a valid hex literal (#RGB, #RRGGBB, #AARRGGBB) or an ASCII CSS color name.";
                return false;
            }
        }

        int lo = 0;
        int hi = SortedCssNamedColors.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int cmp = name.CompareTo(SortedCssNamedColors[mid].Name.AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (cmp == 0)
            {
                color = IndicatorColor.FromUInt(SortedCssNamedColors[mid].Argb);
                errorReason = string.Empty;
                return true;
            }

            if (cmp < 0)
            {
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }

        errorReason = name.Equals("transparent", StringComparison.OrdinalIgnoreCase)
            ? "Transparent color is not allowed."
            : "Unknown CSS named color.";
        return false;
    }

    private static ReadOnlySpan<char> TrimAsciiWhitespace(ReadOnlySpan<char> span)
    {
        int start = 0;
        int end = span.Length - 1;
        while (start <= end && IsAsciiWhitespace(span[start]))
        {
            start++;
        }

        while (end >= start && IsAsciiWhitespace(span[end]))
        {
            end--;
        }

        return start > end ? ReadOnlySpan<char>.Empty : span.Slice(start, end - start + 1);
    }

    private static bool IsAsciiWhitespace(char c)
        => c is ' ' or '\t' or '\r' or '\n' or '\f' or '\v';

    private static bool TryHexByte(char hi, char lo, out byte value)
    {
        if (TryHexNibble(hi, out int h) && TryHexNibble(lo, out int l))
        {
            value = (byte)((h << 4) | l);
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryHexNibble(char c, out int nibble)
    {
        if (c >= '0' && c <= '9')
        {
            nibble = c - '0';
            return true;
        }

        if (c >= 'a' && c <= 'f')
        {
            nibble = 10 + (c - 'a');
            return true;
        }

        if (c >= 'A' && c <= 'F')
        {
            nibble = 10 + (c - 'A');
            return true;
        }

        nibble = 0;
        return false;
    }

    private readonly record struct NamedColorEntry(string Name, uint Argb);

    private static NamedColorEntry[] BuildSortedNamedColors()
    {
        // W3C CSS Color Module Level 4 opaque named colors (148 entries, 139 unique ARGB colors; excludes "transparent").
        NamedColorEntry[] entries =
        [
            new("aliceblue", 0xFFF0F8FF),
            new("antiquewhite", 0xFFFAEBD7),
            new("aqua", 0xFF00FFFF),
            new("aquamarine", 0xFF7FFFD4),
            new("azure", 0xFFF0FFFF),
            new("beige", 0xFFF5F5DC),
            new("bisque", 0xFFFFE4C4),
            new("black", 0xFF000000),
            new("blanchedalmond", 0xFFFFEBCD),
            new("blue", 0xFF0000FF),
            new("blueviolet", 0xFF8A2BE2),
            new("brown", 0xFFA52A2A),
            new("burlywood", 0xFFDEB887),
            new("cadetblue", 0xFF5F9EA0),
            new("chartreuse", 0xFF7FFF00),
            new("chocolate", 0xFFD2691E),
            new("coral", 0xFFFF7F50),
            new("cornflowerblue", 0xFF6495ED),
            new("cornsilk", 0xFFFFF8DC),
            new("crimson", 0xFFDC143C),
            new("cyan", 0xFF00FFFF),
            new("darkblue", 0xFF00008B),
            new("darkcyan", 0xFF008B8B),
            new("darkgoldenrod", 0xFFB8860B),
            new("darkgray", 0xFFA9A9A9),
            new("darkgreen", 0xFF006400),
            new("darkgrey", 0xFFA9A9A9),
            new("darkkhaki", 0xFFBDB76B),
            new("darkmagenta", 0xFF8B008B),
            new("darkolivegreen", 0xFF556B2F),
            new("darkorange", 0xFFFF8C00),
            new("darkorchid", 0xFF9932CC),
            new("darkred", 0xFF8B0000),
            new("darksalmon", 0xFFE9967A),
            new("darkseagreen", 0xFF8FBC8F),
            new("darkslateblue", 0xFF483D8B),
            new("darkslategray", 0xFF2F4F4F),
            new("darkslategrey", 0xFF2F4F4F),
            new("darkturquoise", 0xFF00CED1),
            new("darkviolet", 0xFF9400D3),
            new("deeppink", 0xFFFF1493),
            new("deepskyblue", 0xFF00BFFF),
            new("dimgray", 0xFF696969),
            new("dimgrey", 0xFF696969),
            new("dodgerblue", 0xFF1E90FF),
            new("firebrick", 0xFFB22222),
            new("floralwhite", 0xFFFFFAF0),
            new("forestgreen", 0xFF228B22),
            new("fuchsia", 0xFFFF00FF),
            new("gainsboro", 0xFFDCDCDC),
            new("ghostwhite", 0xFFF8F8FF),
            new("gold", 0xFFFFD700),
            new("goldenrod", 0xFFDAA520),
            new("gray", 0xFF808080),
            new("green", 0xFF008000),
            new("greenyellow", 0xFFADFF2F),
            new("grey", 0xFF808080),
            new("honeydew", 0xFFF0FFF0),
            new("hotpink", 0xFFFF69B4),
            new("indianred", 0xFFCD5C5C),
            new("indigo", 0xFF4B0082),
            new("ivory", 0xFFFFFFF0),
            new("khaki", 0xFFF0E68C),
            new("lavender", 0xFFE6E6FA),
            new("lavenderblush", 0xFFFFF0F5),
            new("lawngreen", 0xFF7CFC00),
            new("lemonchiffon", 0xFFFFFACD),
            new("lightblue", 0xFFADD8E6),
            new("lightcoral", 0xFFF08080),
            new("lightcyan", 0xFFE0FFFF),
            new("lightgoldenrodyellow", 0xFFFAFAD2),
            new("lightgray", 0xFFD3D3D3),
            new("lightgreen", 0xFF90EE90),
            new("lightgrey", 0xFFD3D3D3),
            new("lightpink", 0xFFFFB6C1),
            new("lightsalmon", 0xFFFFA07A),
            new("lightseagreen", 0xFF20B2AA),
            new("lightskyblue", 0xFF87CEFA),
            new("lightslategray", 0xFF778899),
            new("lightslategrey", 0xFF778899),
            new("lightsteelblue", 0xFFB0C4DE),
            new("lightyellow", 0xFFFFFFE0),
            new("lime", 0xFF00FF00),
            new("limegreen", 0xFF32CD32),
            new("linen", 0xFFFAF0E6),
            new("magenta", 0xFFFF00FF),
            new("maroon", 0xFF800000),
            new("mediumaquamarine", 0xFF66CDAA),
            new("mediumblue", 0xFF0000CD),
            new("mediumorchid", 0xFFBA55D3),
            new("mediumpurple", 0xFF9370DB),
            new("mediumseagreen", 0xFF3CB371),
            new("mediumslateblue", 0xFF7B68EE),
            new("mediumspringgreen", 0xFF00FA9A),
            new("mediumturquoise", 0xFF48D1CC),
            new("mediumvioletred", 0xFFC71585),
            new("midnightblue", 0xFF191970),
            new("mintcream", 0xFFF5FFFA),
            new("mistyrose", 0xFFFFE4E1),
            new("moccasin", 0xFFFFE4B5),
            new("navajowhite", 0xFFFFDEAD),
            new("navy", 0xFF000080),
            new("oldlace", 0xFFFDF5E6),
            new("olive", 0xFF808000),
            new("olivedrab", 0xFF6B8E23),
            new("orange", 0xFFFFA500),
            new("orangered", 0xFFFF4500),
            new("orchid", 0xFFDA70D6),
            new("palegoldenrod", 0xFFEEE8AA),
            new("palegreen", 0xFF98FB98),
            new("paleturquoise", 0xFFAFEEEE),
            new("palevioletred", 0xFFDB7093),
            new("papayawhip", 0xFFFFEFD5),
            new("peachpuff", 0xFFFFDAB9),
            new("peru", 0xFFCD853F),
            new("pink", 0xFFFFC0CB),
            new("plum", 0xFFDDA0DD),
            new("powderblue", 0xFFB0E0E6),
            new("purple", 0xFF800080),
            new("rebeccapurple", 0xFF663399),
            new("red", 0xFFFF0000),
            new("rosybrown", 0xFFBC8F8F),
            new("royalblue", 0xFF4169E1),
            new("saddlebrown", 0xFF8B4513),
            new("salmon", 0xFFFA8072),
            new("sandybrown", 0xFFF4A460),
            new("seagreen", 0xFF2E8B57),
            new("seashell", 0xFFFFF5EE),
            new("sienna", 0xFFA0522D),
            new("silver", 0xFFC0C0C0),
            new("skyblue", 0xFF87CEEB),
            new("slateblue", 0xFF6A5ACD),
            new("slategray", 0xFF708090),
            new("slategrey", 0xFF708090),
            new("snow", 0xFFFFFAFA),
            new("springgreen", 0xFF00FF7F),
            new("steelblue", 0xFF4682B4),
            new("tan", 0xFFD2B48C),
            new("teal", 0xFF008080),
            new("thistle", 0xFFD8BFD8),
            new("tomato", 0xFFFF6347),
            new("turquoise", 0xFF40E0D0),
            new("violet", 0xFFEE82EE),
            new("wheat", 0xFFF5DEB3),
            new("white", 0xFFFFFFFF),
            new("whitesmoke", 0xFFF5F5F5),
            new("yellow", 0xFFFFFF00),
            new("yellowgreen", 0xFF9ACD32),
        ];

        Array.Sort(entries, static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return entries;
    }
}

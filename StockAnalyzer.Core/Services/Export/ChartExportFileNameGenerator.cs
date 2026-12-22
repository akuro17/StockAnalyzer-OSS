using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Utility for generating safe, OS-compliant file names for exported chart images.
/// </summary>
public static class ChartExportFileNameGenerator
{
    private static readonly Regex InvalidCharRegex = new(@"[\\/:*?""<>|\p{C}]+", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly SearchValues<char> InvalidFileNameCharValues = SearchValues.Create(Path.GetInvalidFileNameChars());

    /// <summary>
    /// Generates a standardized, sanitized file name in the format: {Ticker}-{CompanyName}-{Date}.{ext}
    /// Binary multiplication expressions use a deterministic <c>__h&lt;hash8&gt;</c> symbol token from
    /// their canonical expression.
    /// </summary>
    public static string GenerateFileName(string symbol, string? companyName, DateTime date, ImageExportFormat format)
    {
        var cleanSymbol = FormatSymbolComponent(symbol);
        var cleanCompany = string.IsNullOrWhiteSpace(companyName) ? string.Empty : SanitizeComponent(companyName, string.Empty);

        string baseName;
        if (string.IsNullOrEmpty(cleanCompany) || string.Equals(cleanSymbol, cleanCompany, StringComparison.OrdinalIgnoreCase))
        {
            baseName = string.Create(CultureInfo.InvariantCulture, $"{cleanSymbol}-{date:yyyy-MM-dd}");
        }
        else
        {
            baseName = string.Create(CultureInfo.InvariantCulture, $"{cleanSymbol}-{cleanCompany}-{date:yyyy-MM-dd}");
        }

        baseName = EnsureNotReserved(baseName);
        var extension = GetFileExtension(format);

        return $"{baseName}{extension}";
    }

    /// <summary>
    /// Generates a standardized, sanitized file name for a GUI standalone indicator export in the format:
    /// {Ticker}-{CompanyName}-{SanitizedIndicatorName}-{yyyy-MM-dd}.{ext}
    /// (omitting CompanyName when empty or identical to Ticker).
    /// </summary>
    public static string GenerateStandaloneIndicatorFileName(
        string symbol,
        string? companyName,
        string? indicatorName,
        DateTime date,
        ImageExportFormat format)
    {
        string cleanSymbol = FormatSymbolComponent(symbol);
        string cleanCompany = string.IsNullOrWhiteSpace(companyName) ? string.Empty : SanitizeComponent(companyName, string.Empty);
        string cleanIndicator = ChartExportPathValidator.SanitizeGuiIndicatorName(indicatorName);

        string baseName;
        if (string.IsNullOrEmpty(cleanCompany) || string.Equals(cleanSymbol, cleanCompany, StringComparison.OrdinalIgnoreCase))
        {
            baseName = string.Create(CultureInfo.InvariantCulture, $"{cleanSymbol}-{cleanIndicator}-{date:yyyy-MM-dd}");
        }
        else
        {
            baseName = string.Create(CultureInfo.InvariantCulture, $"{cleanSymbol}-{cleanCompany}-{cleanIndicator}-{date:yyyy-MM-dd}");
        }

        baseName = EnsureNotReserved(baseName);
        string extension = GetFileExtension(format);

        return $"{baseName}{extension}";
    }

    /// <summary>
    /// Resolves case-insensitive filename collisions for GUI batch exports by appending
    /// <c>_2</c>, <c>_3</c>, etc. before the file extension.
    /// </summary>
    public static IReadOnlyList<string> ResolveGuiUniqueFileNames(IEnumerable<string> plannedFileNames)
        => ChartExportPathValidator.ResolveUniqueFileNames(plannedFileNames);

    /// <summary>
    /// Formats a ticker or binary formula symbol for use as a filename component. Binary multiplication expressions
    /// (<see cref="SeriesOperation.Multiply"/>) append <c>__h&lt;8-hex&gt;</c> computed from the UTF-8 canonical
    /// expression so colliding names never collapse silently; all other expressions keep exact legacy output.
    /// </summary>
    internal static string FormatSymbolComponent(string symbol)
    {
        if (SyntheticSymbolParser.TryParse(symbol, out SyntheticSymbolExpression expr) &&
            expr.Operation == SeriesOperation.Multiply)
        {
            string cleanBase = SanitizeComponent(expr.CanonicalExpression, "CHART");
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(expr.CanonicalExpression));
            string hash8 = Convert.ToHexString(digest, 0, 4).ToLowerInvariant();
            return $"{cleanBase}__h{hash8}";
        }

        return SanitizeComponent(symbol, "CHART");
    }

    /// <summary>
    /// Sanitizes an arbitrary string so it can be safely used as a file name component.
    /// </summary>
    public static string SanitizeComponent(string raw, string fallback = "chart")
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        // Normalize to NFC before character filtering
        string normalized = raw.Trim().Normalize(NormalizationForm.FormC);

        // Replace invalid chars and control characters with underscore
        var sanitized = InvalidCharRegex.Replace(normalized, "_");

        // Replace whitespace with underscore
        sanitized = WhitespaceRegex.Replace(sanitized, "_");

        // Replace any remaining invalid filename characters using cached SearchValues
        var sb = new StringBuilder(sanitized.Length);
        foreach (var c in sanitized)
        {
            sb.Append(InvalidFileNameCharValues.Contains(c) ? '_' : c);
        }

        var result = sb.ToString().Trim('.', ' ', '_');
        return string.IsNullOrEmpty(result) ? fallback : result;
    }

    /// <summary>
    /// Checks if the name matches a Windows reserved file name and prefixes it if necessary.
    /// </summary>
    public static string EnsureNotReserved(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "chart";
        }

        int dot = name.IndexOf('.');
        string firstSegment = dot >= 0 ? name[..dot] : name;
        return WindowsDeviceFileName.IsReserved(firstSegment) ? $"_{name}" : name;
    }

    /// <summary>
    /// Returns the standard file extension for the given format.
    /// </summary>
    public static string GetFileExtension(ImageExportFormat format) => format switch
    {
        ImageExportFormat.Png => ".png",
        ImageExportFormat.Jpeg => ".jpg",
        ImageExportFormat.Webp => ".webp",
        _ => ".png"
    };

    /// <summary>
    /// Returns the default export directory (MyPictures, falling back to UserProfile or CurrentDirectory).
    /// </summary>
    public static string GetDefaultExportDirectory()
    {
        var myPictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (!string.IsNullOrWhiteSpace(myPictures))
        {
            return myPictures;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            return userProfile;
        }

        return Directory.GetCurrentDirectory();
    }
}

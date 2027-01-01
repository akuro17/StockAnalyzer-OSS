using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>
/// Singleton service that manages UI localization strings.
/// Loads strings from JSON resource files and provides lookup by key.
/// </summary>
public sealed partial class LocalizationManager
{
    private static readonly Lazy<LocalizationManager> _instance = new(() => new LocalizationManager());

    /// <summary>
    /// <see cref="string.Format(string,object)"/> template for the embedded locale JSON resource of a
    /// given language code (arg 0), e.g. <c>StockAnalyzer.Avalonia.Resources.Locales.en.json</c>.
    /// Exposed so tests can enumerate/validate the shipped locales without duplicating this string.
    /// </summary>
    public const string LocaleResourceNameFormat = "StockAnalyzer.Avalonia.Resources.Locales.{0}.json";

    /// <summary>
    /// Gets the singleton instance of the LocalizationManager.
    /// </summary>
    public static LocalizationManager Instance => _instance.Value;

    // Replaced as a whole by ParseJson and never mutated after publication, so lock-free readers always see a consistent table.
    private volatile Dictionary<string, string> _strings = new();
    // A separate immutable English snapshot: fallback must not switch the active language or raise LocaleChanged.
    private static readonly Lazy<LocalizationManager> English = new(() =>
    {
        var manager = new LocalizationManager();
        manager.LoadStrings("en", null);
        return manager;
    });

    internal static string? EnglishValue(string key) =>
        English.Value.TryGet(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private string _currentLanguage = "en";

    /// <summary>
    /// Gets the current language code (e.g., "en", "ja").
    /// </summary>
    public string CurrentLanguage => _currentLanguage;

    /// <summary>Raised after locale resources are reloaded, including a reload of the same language.</summary>
    public event EventHandler? LocaleChanged;

    private LocalizationManager()
    {
        // Private constructor for singleton pattern
    }

    /// <summary>
    /// Initializes the localization manager with the specified language.
    /// Loads strings from the corresponding JSON file in Resources/Locales/.
    /// </summary>
    /// <param name="languageCode">The language code (e.g., "en", "ja")</param>
    /// <param name="resourcePath">Optional custom path to locales directory. If null, falls back to default Resources/Locales.</param>
    public void Initialize(string languageCode = "en", string? resourcePath = null)
    {
        _currentLanguage = languageCode;
        LoadStrings(languageCode, resourcePath);
        LocaleChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gets a localized string by key. An unknown key returns the key wrapped in brackets
    /// (<c>"[" + key + "]"</c>) so a missing translation is visible in the UI; a null or empty key
    /// returns <see cref="string.Empty"/>.
    /// </summary>
    /// <param name="key">The localization key</param>
    /// <returns>The localized string; <c>"[key]"</c> if the key is not found; empty string if <paramref name="key"/> is null or empty.</returns>
    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
            return string.Empty;

        return _strings.TryGetValue(key, out var value) ? value : $"[{key}]";
    }

    /// <summary>
    /// Attempts to retrieve a localized string by key without returning a bracketed fallback.
    /// </summary>
    /// <param name="key">The localization key.</param>
    /// <param name="value">The localized string if found; otherwise, null.</param>
    /// <returns>True if the key exists; otherwise, false.</returns>
    public bool TryGet(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
    {
        if (string.IsNullOrEmpty(key))
        {
            value = null;
            return false;
        }

        return _strings.TryGetValue(key, out value);
    }

    /// <summary>
    /// Determines whether the localization dictionary contains the specified key.
    /// </summary>
    public bool ContainsKey(string key)
    {
        return !string.IsNullOrEmpty(key) && _strings.ContainsKey(key);
    }

    /// <summary>
    /// Indexer for convenient access to localized strings.
    /// </summary>
    public string this[string key] => Get(key);

    private void LoadStrings(string languageCode, string? resourcePath)
    {
        try
        {
            // Try to load from embedded resource first (Highest priority for built-in locales)
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = string.Format(LocaleResourceNameFormat, languageCode);

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                ParseJson(json);
                return;
            }

            // Fallback: Try to load from file system
            var filePath = ResolveLocaleFilePath(languageCode, resourcePath, assembly);

            if (filePath != null && File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                ParseJson(json);
                return;
            }

            System.Diagnostics.Debug.WriteLine($"[LocalizationManager] Could not find localization file for '{languageCode}'");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LocalizationManager] Error loading localization: {ex.Message}");
        }
    }

    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidLanguageCodeRegex();

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private string? ResolveLocaleFilePath(string languageCode, string? customResourcePath, Assembly assembly)
    {
        if (string.IsNullOrWhiteSpace(languageCode) || !ValidLanguageCodeRegex().IsMatch(languageCode))
        {
            return null;
        }

        var fileName = $"{languageCode}.json";

        // 1. Try custom path if provided
        if (!string.IsNullOrWhiteSpace(customResourcePath))
        {
            if (TryResolveLocaleInDirectory(customResourcePath, fileName, out var customPath))
                return customPath;

            // Also try relative to base directory
            if (TryResolveLocaleInDirectory(Path.Combine(AppContext.BaseDirectory, customResourcePath), fileName, out var baseDirCustomPath))
                return baseDirCustomPath;
        }

        // 2. Try default fallback paths
        var defaultResourcePath = Path.Combine("Resources", "Locales");

        var assemblyLocation = Path.GetDirectoryName(assembly.Location) ?? AppContext.BaseDirectory;
        if (TryResolveLocaleInDirectory(Path.Combine(assemblyLocation, defaultResourcePath), fileName, out var defaultPath1))
            return defaultPath1;

        if (TryResolveLocaleInDirectory(defaultResourcePath, fileName, out var defaultPath2))
            return defaultPath2;

        return null;
    }

    private static bool TryResolveLocaleInDirectory(string baseDirectory, string fileName, out string resolvedPath)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return false;
        }

        string normalizedBase = Path.GetFullPath(baseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(normalizedBase, fileName));
        if (!candidate.StartsWith(normalizedBase, PathComparison) || !File.Exists(candidate))
        {
            return false;
        }

        resolvedPath = candidate;
        return true;
    }

    private void ParseJson(string json)
    {
        // The table is built privately and published with one reference write: a reader on another thread (for example the chart's
        // prediction text) sees either the previous complete table or the new complete one, never an empty or half-filled dictionary.
        // As before, a document that cannot be parsed leaves an empty table.
        var table = new Dictionary<string, string>();
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                // Skip metadata properties (those starting with "_")
                if (property.Name.StartsWith("_"))
                    continue;

                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    table[property.Name] = property.Value.GetString() ?? string.Empty;
                }
            }
        }
        finally
        {
            _strings = table;
        }
    }
}

using System.Buffers;
using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StockAnalyzer.Core.Calculator;

/// <summary>Presentation only. Neither summaries nor display examples are evaluator inputs.</summary>
public sealed partial class LocalizedDslFunctionCatalog
{
    internal const int MaxPackBytes = 1_048_576;
    private const string SummaryPrefix = "DslFunc_Summary_";
    private const string ExamplePrefix = "DslFunc_Example_";
    private const string ShippedJa = "StockAnalyzer.Core.Resources.DslCatalog.ja.json";
    public sealed record Entry(string Name, string Summary, string Example);
    public sealed record MissingKey(string Name, string Field, string Locale);

    public string Locale { get; }
    public IReadOnlyList<Entry> Functions { get; }
    public IReadOnlyList<MissingKey> MissingKeys { get; }
    private readonly FrozenDictionary<string, Entry> _byName;
    private LocalizedDslFunctionCatalog(string locale, List<Entry> entries, List<MissingKey> missing)
    {
        Locale = locale;
        Functions = entries.AsReadOnly();
        MissingKeys = missing.AsReadOnly();
        _byName = entries.ToFrozenDictionary(x => x.Name, StringComparer.Ordinal);
    }
    public Entry this[string name] => _byName[name];
    public static string SummaryKey(string name) => SummaryPrefix + name;

    [GeneratedRegex(@"\A[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LocaleGrammar();
    public static bool IsValidLocale(string? locale) => locale is not null && LocaleGrammar().IsMatch(locale);
    public static LocalizedDslFunctionCatalog Load(string locale, CancellationToken cancellationToken = default)
        => Load(locale, AppContext.BaseDirectory, cancellationToken);

    internal static LocalizedDslFunctionCatalog Load(string locale, string baseDirectory, CancellationToken cancellationToken = default)
    {
        if (!IsValidLocale(locale)) throw new ArgumentException("Invalid DSL catalog locale.", nameof(locale));
        cancellationToken.ThrowIfCancellationRequested();
        bool english = string.Equals(locale, "en", StringComparison.OrdinalIgnoreCase);
        bool japanese = string.Equals(locale, "ja", StringComparison.OrdinalIgnoreCase);
        using var stream = english ? null : japanese
            ? typeof(LocalizedDslFunctionCatalog).Assembly.GetManifestResourceStream(ShippedJa)
                ?? throw new InvalidDataException("Shipped Japanese DSL catalog is unavailable.")
            : OpenExternal(baseDirectory, locale);
        var pack = stream is null ? null : ReadPack(stream, cancellationToken);
        var entries = new List<Entry>(ExpressionCalculator.Functions.Count);
        var missing = new List<MissingKey>();
        foreach (var fn in ExpressionCalculator.Functions.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var meta = DslFunctionMetadataCatalog.Entries[fn.Name];
            string example = meta.Example, summary = meta.Summary;
            if (!english)
            {
                if (pack is not null && pack.TryGetValue(ExamplePrefix + fn.Name, out var localized)) example = localized;
                else if (!japanese) missing.Add(new(fn.Name, "Example", locale));
                if (pack is not null && pack.TryGetValue(SummaryKey(fn.Name), out localized)) summary = localized;
                else if (japanese) throw new InvalidDataException("Shipped Japanese DSL catalog lacks a function summary.");
                else missing.Add(new(fn.Name, "Summary", locale));
            }
            entries.Add(new(fn.Name, summary, example));
        }
        return new(locale, entries, missing);
    }

    private static Stream? OpenExternal(string baseDirectory, string locale)
    {
        // Reserved Windows device names never identify a regular locale JSON file.
        if (OperatingSystem.IsWindows() && (locale.Equals("con", StringComparison.OrdinalIgnoreCase)
            || locale.Equals("aux", StringComparison.OrdinalIgnoreCase) || locale.Equals("nul", StringComparison.OrdinalIgnoreCase)
            || locale.Equals("prn", StringComparison.OrdinalIgnoreCase))) return null;
        var path = Path.GetFullPath(Path.Combine(baseDirectory, "Resources", "DslCatalog", locale + ".json"));
        string root = Path.GetPathRoot(path)!;
        try
        {
            string current = root;
            CheckAttributes(current);
            foreach (var segment in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                CheckAttributes(current);
            }
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        static void CheckAttributes(string p)
        {
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("DSL catalog paths must not contain a reparse point.");
        }
    }

    internal static Dictionary<string, string> ReadPack(Stream stream, CancellationToken ct)
    {
        using var contents = new MemoryStream();
        byte[] chunk = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int take = Math.Min(chunk.Length, MaxPackBytes + 1 - (int)contents.Length);
                int n = stream.Read(chunk.AsSpan(0, take));
                if (n == 0) break;
                if (contents.Length + n > MaxPackBytes) throw new InvalidDataException("DSL catalog exceeds its UTF-8 byte limit.");
                contents.Write(chunk, 0, n);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(chunk); }
        try
        {
            ReadOnlyMemory<byte> json = contents.GetBuffer().AsMemory(0, (int)contents.Length);
            if (json.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("DSL catalog must be one JSON object.");
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in document.RootElement.EnumerateObject())
            {
                ct.ThrowIfCancellationRequested();
                string key = item.Name;
                bool example = key.StartsWith(ExamplePrefix, StringComparison.Ordinal) && key.Length > ExamplePrefix.Length;
                if (!(example || (key.StartsWith(SummaryPrefix, StringComparison.Ordinal) && key.Length > SummaryPrefix.Length))
                    || item.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Invalid DSL catalog field.");
                string value = item.Value.GetString()!;
                if (string.IsNullOrWhiteSpace(value) || (example && value.Length > CalculatorLimits.Default.MaxExpressionChars))
                    throw new InvalidDataException("Invalid DSL catalog text or display example length.");
                if (!result.TryAdd(key, value)) throw new InvalidDataException("Duplicate DSL catalog key.");
            }
            return result;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("Invalid UTF-8 DSL catalog JSON.", e);
        }
    }
}

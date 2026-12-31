using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// Removes absolute paths from text sent to the client: every known root (base directory, data root, home, temp, working
/// directory) and anything shaped like a Windows drive path, a UNC path, a file:// URI or an absolute path under a well-known Unix root
/// (/home, /Users, /tmp, /var, /opt, /srv, /etc, /mnt, /media, /usr, /root, /proc, /run) becomes <c>&lt;path&gt;</c>. A Unix root counts
/// only at the start of a word (not after a letter, digit, underscore or dot), so text such as <c>P/E</c>, <c>EV/EBITDA</c>, <c>7203.T/9984.T</c>
/// or a date <c>2024/01/05</c> is never touched.
/// </summary>
internal sealed class ErrorMessageSanitizer
{
    public const string Placeholder = "<path>";

    private const string AbsolutePattern = @"file://[^\s""']+|(?<![A-Za-z0-9_])[A-Za-z]:(?!//)[\\/][^\s""']+|\\\\[^\s""']+|(?<![A-Za-z0-9_.])/(?:home|Users|tmp|var|opt|srv|etc|mnt|media|usr|root|proc|run)/[^\s""']+";
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
    private static readonly Regex AbsoluteShapes = new(AbsolutePattern, Options);
    private static readonly Regex PathShapes = new(
        AbsolutePattern + @"|(?<![A-Za-z0-9_./\\>])[Dd]ata[\\/][^\s""']+", Options);

    private readonly string[] _roots;
    private readonly bool _mcpDiagnostics;

    public ErrorMessageSanitizer(IEnumerable<string?> knownRoots) : this(knownRoots, false) { }

    internal static ErrorMessageSanitizer ForMcpDiagnostics(IEnumerable<string?> knownRoots) => new(knownRoots, true);

    private ErrorMessageSanitizer(IEnumerable<string?> knownRoots, bool mcpDiagnostics)
    {
        _mcpDiagnostics = mcpDiagnostics;
        _roots = knownRoots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .SelectMany(r => new[] { r!.TrimEnd('\\', '/'), r.TrimEnd('\\', '/').Replace('\\', '/') })
            .Where(r => r.Length > 0 && (!mcpDiagnostics || !IsRelativeDataRoot(r)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(r => r.Length)
            .ToArray();
    }

    public string Sanitize(string text)
    {
        if (_mcpDiagnostics)
        {
            string masked = MaskDiagnostic(text, maskRoots: true);
            // Apply the same boundary rule to any remaining unmasked text, never to a placeholder.
            return ReferenceEquals(masked, text) ? text : MaskDiagnostic(masked, maskRoots: false);
        }

        foreach (string root in _roots)
        {
            text = text.Replace(root, Placeholder, StringComparison.OrdinalIgnoreCase);
        }

        return PathShapes.Replace(text, Placeholder);
    }

    private static bool IsRelativeDataRoot(ReadOnlySpan<char> root)
    {
        if (root.Equals("Data", StringComparison.OrdinalIgnoreCase)) return true;
        if (root.Length >= 2 && root[0] == '.' && IsSeparator(root[1])) root = root[2..];
        return StartsDataPath(root);
    }

    private static bool IsSeparator(char c) => c is '/' or '\\';

    private static bool StartsDataPath(ReadOnlySpan<char> value) =>
        value.Length >= 5 && IsSeparator(value[4]) && value[..4].Equals("Data", StringComparison.OrdinalIgnoreCase);

    private static int RelativeEnd(string text, int start)
    {
        var tail = text.AsSpan(start);
        if (tail.Length >= 2 && tail[0] == '.' && IsSeparator(tail[1])) tail = tail[2..];
        if (!StartsDataPath(tail)) return start;
        if (start == 0) return text.Length;

        char previous = text[start - 1];
        if (previous is '\'' or '"')
        {
            int closing = text.IndexOf(previous, start);
            return closing < 0 ? text.Length : closing;
        }

        if (previous is '_' or '.' or '/' or '\\' or '>') return start;
        return Rune.DecodeLastFromUtf16(text.AsSpan(0, start), out var rune, out _) == OperationStatus.Done &&
            (Rune.IsWhiteSpace(rune) || Rune.IsPunctuation(rune) || Rune.IsSymbol(rune)) ? text.Length : start;
    }

    private int KnownRootLength(ReadOnlySpan<char> tail)
    {
        foreach (string root in _roots)
            if (tail.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return root.Length;
        return 0;
    }

    private static bool IsAbsoluteRoot(ReadOnlySpan<char> root) =>
        IsSeparator(root[0]) ||
        (root.Length >= 3 && char.IsAsciiLetter(root[0]) && root[1] == ':' && IsSeparator(root[2])) ||
        root.StartsWith("file://", StringComparison.OrdinalIgnoreCase);

    private static string ReplaceKnownRoot(string text, string root)
    {
        if (!text.Contains(root, StringComparison.OrdinalIgnoreCase)) return text;
        int placeholder = text.IndexOf(Placeholder, StringComparison.Ordinal);
        if (placeholder < 0) return text.Replace(root, Placeholder, StringComparison.OrdinalIgnoreCase);

        // Do not replace inside a standalone placeholder. A root starting before it may contain
        // the literal marker as payload, in which case protect the complete root and marker.
        StringBuilder? output = null;
        int copied = 0;
        for (int i = 0; i < text.Length;)
        {
            if (i == placeholder)
            {
                i += Placeholder.Length;
                placeholder = text.IndexOf(Placeholder, i, StringComparison.Ordinal);
                continue;
            }

            if (!text.AsSpan(i).StartsWith(root, StringComparison.OrdinalIgnoreCase)) { i++; continue; }
            int end = i + root.Length;
            while (placeholder >= 0 && placeholder < end)
            {
                end = Math.Max(end, placeholder + Placeholder.Length);
                placeholder = text.IndexOf(Placeholder, placeholder + Placeholder.Length, StringComparison.Ordinal);
            }

            (output ??= new StringBuilder(text.Length)).Append(text, copied, i - copied).Append(Placeholder);
            copied = i = end;
        }

        return output is null ? text : output.Append(text, copied, text.Length - copied).ToString();
    }

    private string MaskOtherPaths(string text)
    {
        foreach (string root in _roots)
            text = ReplaceKnownRoot(text, root);
        return AbsoluteShapes.Replace(text, Placeholder);
    }

    private List<(int Start, int End)>? FindRelativeSpans(string text, bool maskRoots)
    {
        List<(int Start, int End)>? spans = null;
        int shieldUntil = 0, relativeUntil = 0;
        Match absolute = AbsoluteShapes.Match(text);
        for (int i = 0; i < text.Length; i++)
        {
            while (absolute.Success && absolute.Index < i) absolute = absolute.NextMatch();
            if (absolute.Success && absolute.Index == i) shieldUntil = Math.Max(shieldUntil, i + absolute.Length);
            if (text.AsSpan(i).StartsWith(Placeholder, StringComparison.Ordinal))
            {
                i += Placeholder.Length - 1;
                continue;
            }

            int rootLength = maskRoots ? KnownRootLength(text.AsSpan(i)) : 0;
            if (rootLength != 0 && IsAbsoluteRoot(text.AsSpan(i, rootLength)))
                shieldUntil = Math.Max(shieldUntil, i + rootLength);
            // Keep inspecting the original positions inside a selected relative span: a known
            // absolute root may begin there and extend beyond the span's closing quote.
            if (i < shieldUntil || i < relativeUntil) continue;

            int end = RelativeEnd(text, i);
            if (end == i) continue;
            (spans ??= []).Add((i, end));
            relativeUntil = end;
        }

        return spans;
    }

    private List<(int Start, int End)> MergeOverlappingPaths(string text, List<(int Start, int End)> relativeSpans)
    {
        // Sweep all original intervals. Keep only components that contain a relative Data span.
        // In particular, a known root can overlap both a quoted Data path and another path.
        var merged = new List<(int Start, int End)>();
        int spanIndex = 0, start = 0, end = 0;
        bool containsRelative = false;
        Match absolute = AbsoluteShapes.Match(text);
        for (int i = 0; i < text.Length; i++)
        {
            if (i >= end && containsRelative)
            {
                merged.Add((start, end));
                containsRelative = false;
            }

            bool relative = spanIndex < relativeSpans.Count && relativeSpans[spanIndex].Start == i;
            int extent = relative ? relativeSpans[spanIndex++].End : i;

            while (absolute.Success && absolute.Index < i) absolute = absolute.NextMatch();
            if (absolute.Success && absolute.Index == i) extent = Math.Max(extent, i + absolute.Length);
            bool placeholder = text.AsSpan(i).StartsWith(Placeholder, StringComparison.Ordinal);
            extent = Math.Max(extent, i + (placeholder ? Placeholder.Length : KnownRootLength(text.AsSpan(i))));
            if (extent == i) continue;

            if (i >= end) start = i;
            end = Math.Max(end, extent);
            containsRelative |= relative;
            if (placeholder) i += Placeholder.Length - 1;
        }

        if (containsRelative) merged.Add((start, end));
        return merged;
    }

    private string MaskDiagnostic(string text, bool maskRoots)
    {
        // Establish every relative span before applying any replacement to the original text.
        var spans = FindRelativeSpans(text, maskRoots);
        if (spans is null) return maskRoots ? MaskOtherPaths(text) : text;
        if (maskRoots) spans = MergeOverlappingPaths(text, spans);

        var output = new StringBuilder(text.Length);
        int copied = 0;
        foreach (var (start, end) in spans)
        {
            AppendUnmasked(copied, start);
            output.Append(Placeholder);
            copied = end;
        }

        AppendUnmasked(copied, text.Length);
        return output.ToString();

        void AppendUnmasked(int start, int end)
        {
            if (end <= start) return;
            if (maskRoots) output.Append(MaskOtherPaths(text[start..end]));
            else output.Append(text, start, end - start);
        }
    }
}

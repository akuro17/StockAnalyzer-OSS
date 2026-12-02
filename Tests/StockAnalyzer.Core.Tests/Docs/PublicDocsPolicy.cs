using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace StockAnalyzer.Core.Tests.Docs;

/// <summary>
/// Single definition of the documents published to StockAnalyzer-OSS, of the Japanese-character test and of the internal-environment patterns that must never reach them.
/// The sources are repository-relative paths with forward slashes (the published set is the source side; the export script maps some of them to other OSS paths).
/// </summary>
internal static class PublicDocsPolicy
{
    /// <summary>Japanese (CJK) characters: symbols and punctuation, Hiragana, Katakana, Katakana extensions, CJK ideographs (extension A, unified, compatibility), halfwidth and fullwidth forms.</summary>
    public static readonly Regex CjkCharacter = new(
        "[\u3000-\u303F\u3040-\u309F\u30A0-\u30FF\u31F0-\u31FF\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF\uFF00-\uFFEF]",
        RegexOptions.CultureInvariant);

    /// <summary>Internal-environment text. A drive letter only counts when no letter or digit precedes it (so "api:/" is not a hit). SA_*.md and docs/ja/*.md names as plain text are allowed.</summary>
    public static readonly IReadOnlyList<(string Name, Regex Pattern)> InternalLeakPatterns = new (string, Regex)[]
    {
        ("drive i: or y:", new Regex(@"(?<![A-Za-z0-9])[iIyY]:[\\/]", RegexOptions.CultureInvariant)),
        ("c:\\users", new Regex(@"c:\\users", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("file:///", new Regex(@"file:///", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("AGENTS.md", new Regex(@"AGENTS\.md", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("CLAUDE.md", new Regex(@"CLAUDE\.md", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        (".agent/", new Regex(@"\.agent[\\/]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
    };

    /// <summary>Documents that must exist; every one is part of the published set.</summary>
    public static readonly IReadOnlyList<string> RequiredDocuments = new[]
    {
        "docs/DRAWING_TOOLS_GUIDE.md",
        "docs/MCP_SERVER_COMMAND_REFERENCE.md",
        "docs/TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md",
        "docs/indicators_formulas.md",
        "docs/ja/API_SPECIFICATION.md",
        "docs/SKILL/formula_code_reference_policy.md",
    };

    /// <summary>Folders whose Markdown files are published (docs/OSS as docs/ReferenceManual, docs/MCP, docs/Github mirrored at docs/).</summary>
    public static readonly IReadOnlyList<string> PublishedFolders = new[] { "docs/OSS", "docs/MCP", "docs/Github" };

    /// <summary>Repository root files that are published when they exist.</summary>
    public static readonly IReadOnlyList<string> PublishedRootFiles = new[]
    {
        "README.md", "CHANGELOG.md", "CONTRIBUTING.md", "SECURITY.md", "THIRD_PARTY_NOTICES.md",
    };

    /// <summary>The Markdown files of the published set that exist under <paramref name="repositoryRoot"/>, ordered ordinally.</summary>
    public static IReadOnlyList<string> PublishedMarkdownFiles(string repositoryRoot)
    {
        var files = new List<string>(RequiredDocuments.Where(path => File.Exists(Absolute(repositoryRoot, path))));
        foreach (string folder in PublishedFolders)
        {
            string absolute = Absolute(repositoryRoot, folder);
            if (!Directory.Exists(absolute)) continue;
            files.AddRange(Directory.EnumerateFiles(absolute, "*.md", SearchOption.AllDirectories).Select(path => Relative(repositoryRoot, path)));
        }

        files.AddRange(PublishedRootFiles.Where(path => File.Exists(Absolute(repositoryRoot, path))));
        return files.Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal).ToList();
    }

    /// <summary>1-based line numbers of <paramref name="relativePath"/> whose text matches <paramref name="pattern"/>.</summary>
    public static IReadOnlyList<int> MatchingLines(string repositoryRoot, string relativePath, Regex pattern)
    {
        string[] lines = File.ReadAllLines(Absolute(repositoryRoot, relativePath));
        var hits = new List<int>();
        for (int index = 0; index < lines.Length; index++)
        {
            if (pattern.IsMatch(lines[index])) hits.Add(index + 1);
        }

        return hits;
    }

    /// <summary>Lines that contain any internal-environment pattern, as "line (pattern name)".</summary>
    public static IReadOnlyList<string> LeakHits(string repositoryRoot, string relativePath)
    {
        string[] lines = File.ReadAllLines(Absolute(repositoryRoot, relativePath));
        var hits = new List<string>();
        for (int index = 0; index < lines.Length; index++)
        {
            foreach ((string name, Regex pattern) in InternalLeakPatterns)
            {
                if (pattern.IsMatch(lines[index])) hits.Add($"{index + 1} ({name})");
            }
        }

        return hits;
    }

    private static string Absolute(string repositoryRoot, string relativePath) => Path.Combine(repositoryRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string Relative(string repositoryRoot, string absolutePath) => Path.GetRelativePath(repositoryRoot, absolutePath).Replace('\\', '/');
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Docs;

/// <summary>
/// Dynamically verifies the published OSS Markdown link graph (BFS distance &lt;= 3 from README.md, zero broken relative links,
/// distinct anchor texts for strategic hubs, zero canonical/noindex regressions, SEC004 identity safety, and 09_indicator_catalog.md size budget).
/// Never hardcodes document counts so newly added tools or manuals are verified automatically.
/// </summary>
public sealed class PublicDocsReachabilityTests
{
    private const int MaxHopDistance = 3;
    private const int IndicatorCatalogWarningBytes = 307_200; // 300 KiB threshold (well below ~400 KB GitHub SSR cutoff)

    private static readonly Regex MarkdownLink = new(@"(?<!!)\[([^\]]+)\]\(([^)\s]+)\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ImageLink = new(@"!\[[^\]]*\]\(([^)\s]+)\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private const string AuthorizedHandle = "akuro17";
    private static readonly Regex HandlePrefixPattern = new(AuthorizedHandle[..5], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AuthorizedHandlePattern = new(AuthorizedHandle, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Lazy<string> RepositoryRoot = new(TestRepositoryRoot.Find);

    private static string MapToOssRelativePath(string devRelPath)
    {
        string normalized = devRelPath.Replace('\\', '/');
        if (string.Equals(normalized, "docs/ja/API_SPECIFICATION.md", StringComparison.Ordinal))
        {
            return "docs/API_SPECIFICATION.md";
        }

        if (string.Equals(normalized, "docs/SKILL/formula_code_reference_policy.md", StringComparison.Ordinal))
        {
            return "docs/formula_code_reference_policy.md";
        }

        if (normalized.StartsWith("docs/OSS/", StringComparison.Ordinal))
        {
            return "docs/ReferenceManual/" + normalized["docs/OSS/".Length..];
        }

        if (normalized.StartsWith("docs/Github/", StringComparison.Ordinal))
        {
            return "docs/" + normalized["docs/Github/".Length..];
        }

        return normalized;
    }

    private static string ApplyOssRewrites(string text, string ossRelPath)
    {
        string result = text.Replace("docs/ja/API_SPECIFICATION.md", "docs/API_SPECIFICATION.md", StringComparison.Ordinal);
        result = Regex.Replace(result, @"\]\(((?:\.\./)*)ja/API_SPECIFICATION\.md", "]($1API_SPECIFICATION.md", RegexOptions.CultureInvariant);
        if (string.Equals(ossRelPath, "docs/API_SPECIFICATION.md", StringComparison.Ordinal))
        {
            result = result.Replace("](../SKILL/formula_code_reference_policy.md#", "](formula_code_reference_policy.md#", StringComparison.Ordinal);
            result = result.Replace("](../MCP", "](MCP", StringComparison.Ordinal);
        }

        if (string.Equals(ossRelPath, "docs/indicators_formulas.md", StringComparison.Ordinal))
        {
            result = result.Replace("](SKILL/formula_code_reference_policy.md#", "](formula_code_reference_policy.md#", StringComparison.Ordinal);
        }

        result = result.Replace("docs/Github/", "docs/", StringComparison.Ordinal);
        result = result.Replace("../Github/", "../", StringComparison.Ordinal);
        if (ossRelPath.StartsWith("docs/", StringComparison.Ordinal) && ossRelPath.IndexOf('/', 5) < 0)
        {
            result = result.Replace("](Github/", "](", StringComparison.Ordinal);
        }

        return result.Replace("docs/OSS/", "docs/ReferenceManual/", StringComparison.Ordinal);
    }

    private static IEnumerable<(string Anchor, string TargetOssPath)> ExtractRelativeMarkdownLinks(string markdown, string sourceOssPath)
    {
        bool inCodeFence = false;
        string sourceDir = Path.GetDirectoryName(sourceOssPath)?.Replace('\\', '/') ?? string.Empty;

        foreach (string rawLine in markdown.Split('\n'))
        {
            string trimmed = rawLine.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                continue;
            }

            if (inCodeFence)
            {
                continue;
            }

            foreach (Match match in MarkdownLink.Matches(rawLine))
            {
                string anchor = match.Groups[1].Value.Trim();
                string rawTarget = match.Groups[2].Value.Trim();
                if (rawTarget.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || rawTarget.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || rawTarget.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                    || rawTarget.StartsWith('#'))
                {
                    continue;
                }

                string pathPart = rawTarget.Split('#')[0];
                if (!pathPart.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string combined = string.IsNullOrEmpty(sourceDir) ? pathPart : sourceDir + "/" + pathPart;
                string normalized = NormalizePosixPath(combined);
                yield return (anchor, normalized);
            }
        }
    }

    private static IEnumerable<string> ExtractRelativeImageTargets(string markdown, string sourceOssPath)
    {
        bool inCodeFence = false;
        string sourceDir = Path.GetDirectoryName(sourceOssPath)?.Replace('\\', '/') ?? string.Empty;

        foreach (string rawLine in markdown.Split('\n'))
        {
            string trimmed = rawLine.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                continue;
            }

            if (inCodeFence)
            {
                continue;
            }

            foreach (Match match in ImageLink.Matches(rawLine))
            {
                string rawTarget = match.Groups[1].Value.Trim();
                if (rawTarget.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || rawTarget.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || rawTarget.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string pathPart = rawTarget.Split('#')[0];
                string combined = string.IsNullOrEmpty(sourceDir) ? pathPart : sourceDir + "/" + pathPart;
                yield return NormalizePosixPath(combined);
            }
        }
    }

    private static string NormalizePosixPath(string path)
    {
        var stack = new List<string>();
        foreach (string segment in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(segment);
        }

        return string.Join('/', stack);
    }

    private static Dictionary<string, (string DevPath, string OssText)> LoadPublishedOssMap()
    {
        string root = RepositoryRoot.Value;
        var map = new Dictionary<string, (string DevPath, string OssText)>(StringComparer.Ordinal);
        foreach (string devPath in PublicDocsPolicy.PublishedMarkdownFiles(root))
        {
            string ossPath = MapToOssRelativePath(devPath);
            string raw = File.ReadAllText(Path.Combine(root, devPath.Replace('/', Path.DirectorySeparatorChar)), Encoding.UTF8);
            map[ossPath] = (devPath, ApplyOssRewrites(raw, ossPath));
        }

        return map;
    }

    [Fact]
    public void EveryPublishedMarkdownDocument_IsReachableWithinThreeHopsFromReadme_AndHasNoBrokenMarkdownLinks()
    {
        Dictionary<string, (string DevPath, string OssText)> docs = LoadPublishedOssMap();
        Assert.True(docs.ContainsKey("README.md"), "README.md must exist in published set.");

        var adjacency = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var brokenLinks = new List<string>();

        foreach ((string sourceOss, (string _, string text)) in docs)
        {
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string _, string targetOss) in ExtractRelativeMarkdownLinks(text, sourceOss))
            {
                if (docs.ContainsKey(targetOss))
                {
                    targets.Add(targetOss);
                }
                else
                {
                    brokenLinks.Add($"{sourceOss} -> {targetOss}");
                }
            }

            adjacency[sourceOss] = targets;
        }

        Assert.True(brokenLinks.Count == 0, "Broken relative Markdown links after OSS path rewrites:\n" + string.Join('\n', brokenLinks));

        var distances = new Dictionary<string, int>(StringComparer.Ordinal) { ["README.md"] = 0 };
        var queue = new Queue<string>();
        queue.Enqueue("README.md");

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            int nextDist = distances[current] + 1;
            foreach (string next in adjacency[current])
            {
                if (!distances.ContainsKey(next))
                {
                    distances[next] = nextDist;
                    queue.Enqueue(next);
                }
            }
        }

        var unreachable = docs.Keys.Where(k => !distances.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var tooDeep = distances.Where(kv => kv.Value > MaxHopDistance).Select(kv => $"{kv.Key} (dist={kv.Value})").ToList();

        Assert.True(unreachable.Count == 0, "Orphan published documents unreachable from README.md:\n" + string.Join('\n', unreachable));
        Assert.True(tooDeep.Count == 0, $"Documents exceeding {MaxHopDistance} hops from README.md:\n" + string.Join('\n', tooDeep));
    }

    [Fact]
    public void StrategicHubs_HaveAtLeastThreeIncomingLinksWithDistinctAnchors()
    {
        Dictionary<string, (string DevPath, string OssText)> docs = LoadPublishedOssMap();
        string[] hubs =
        {
            "docs/MCP/README.md",
            "docs/ChartPatterns/00_COMMON_MATHEMATICAL_DEFINITIONS.md",
            "docs/DRAWING_TOOLS_GUIDE.md",
        };

        var incomingByHub = hubs.ToDictionary(h => h, _ => new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal);

        foreach ((string sourceOss, (string _, string text)) in docs)
        {
            foreach ((string anchor, string targetOss) in ExtractRelativeMarkdownLinks(text, sourceOss))
            {
                if (incomingByHub.TryGetValue(targetOss, out var callers) && sourceOss != targetOss)
                {
                    callers.TryAdd(sourceOss, anchor);
                }
            }
        }

        foreach (string hub in hubs)
        {
            Dictionary<string, string> callers = incomingByHub[hub];
            Assert.True(callers.Count >= 3, $"{hub} has only {callers.Count} incoming links (expected >= 3): {string.Join(", ", callers.Keys)}");

            var normalizedAnchors = callers.Values.Select(a => a.Trim().ToLowerInvariant()).ToList();
            var distinctAnchors = normalizedAnchors.Distinct(StringComparer.Ordinal).ToList();
            Assert.True(distinctAnchors.Count >= 3,
                $"{hub} has only {distinctAnchors.Count} distinct incoming anchor text(s) (expected >= 3): {string.Join(", ", distinctAnchors)}");
        }
    }

    [Fact]
    public void Readme_FollowsCanonicalDownloadAndNonAdvisoryContracts()
    {
        string readme = File.ReadAllText(Path.Combine(RepositoryRoot.Value, "README.md"), Encoding.UTF8);

        Assert.DoesNotContain("/blob/main/README.md", readme, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/tree/main", readme, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/releases/tag/latest-dev", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("https://github.com/akuro17/StockAnalyzer-OSS/releases", readme, StringComparison.Ordinal);
        Assert.Contains("not advice", readme, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PublishedMarkdown_HasNoSec004IdentityViolations()
    {
        string root = RepositoryRoot.Value;
        var hits = new List<string>();
        foreach (string devPath in PublicDocsPolicy.PublishedMarkdownFiles(root))
        {
            string[] lines = File.ReadAllLines(Path.Combine(root, devPath.Replace('/', Path.DirectorySeparatorChar)), Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string stripped = AuthorizedHandlePattern.Replace(lines[i], string.Empty);
                if (HandlePrefixPattern.IsMatch(stripped))
                {
                    hits.Add($"{devPath}:{i + 1}");
                }
            }
        }

        Assert.True(hits.Count == 0, "SEC004_IDENTITY risk (unauthorized handle outside 'akuro17'):\n" + string.Join('\n', hits));
    }

    [Fact]
    public void IndicatorCatalog_RemainsWithinSizeBudgetBelowSsrCutoff()
    {
        string devCatalogPath = Path.Combine(RepositoryRoot.Value, "docs", "OSS", "09_indicator_catalog.md");
        string ossCatalogPath = Path.Combine(RepositoryRoot.Value, "docs", "ReferenceManual", "09_indicator_catalog.md");
        bool hasDev = File.Exists(devCatalogPath);
        bool hasOss = File.Exists(ossCatalogPath);

        Assert.True(hasDev || hasOss,
            "Required indicator catalog missing at both docs/OSS/09_indicator_catalog.md and docs/ReferenceManual/09_indicator_catalog.md.");

        string catalogPath = hasDev ? devCatalogPath : ossCatalogPath;
        long bytes = new FileInfo(catalogPath).Length;
        Assert.True(bytes <= IndicatorCatalogWarningBytes,
            $"09_indicator_catalog.md grew to {bytes:N0} bytes (> {IndicatorCatalogWarningBytes:N0} B warning threshold); split or trim before approaching the 400 KB GitHub SSR cutoff.");
    }

    [Fact]
    public void PublishedMarkdown_AllRelativeImageLinksResolveInOssLayout()
    {
        string root = RepositoryRoot.Value;
        var publishedAssets = new HashSet<string>(StringComparer.Ordinal);
        foreach (string folder in PublicDocsPolicy.PublishedFolders)
        {
            string absolute = Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(absolute))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(absolute, "*.*", SearchOption.AllDirectories))
            {
                if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                publishedAssets.Add(MapToOssRelativePath(rel));
            }
        }

        Dictionary<string, (string DevPath, string OssText)> docs = LoadPublishedOssMap();
        var missing = new List<string>();
        int verifiedCount = 0;

        foreach ((string sourceOss, (string _, string text)) in docs)
        {
            foreach (string targetAsset in ExtractRelativeImageTargets(text, sourceOss))
            {
                verifiedCount++;
                if (!publishedAssets.Contains(targetAsset))
                {
                    missing.Add($"{sourceOss} -> {targetAsset}");
                }
            }
        }

        Assert.True(verifiedCount > 0, "Expected at least one published image link to verify.");
        Assert.True(missing.Count == 0, "Broken relative image links in OSS layout:\n" + string.Join('\n', missing));
    }

    [Fact]
    public void OssRewriteMirror_MatchesPagesBuilderAndCSharpRules()
    {
        string pagesBuilder = File.ReadAllText(Path.Combine(RepositoryRoot.Value, ".github", "scripts", "build_pages_docs.py"), Encoding.UTF8);
        Assert.Contains(@"text.replace(""docs/ja/API_SPECIFICATION.md"", ""docs/API_SPECIFICATION.md"")", pagesBuilder, StringComparison.Ordinal);
        Assert.Contains(@"result.replace(""](../SKILL/formula_code_reference_policy.md#"", ""](formula_code_reference_policy.md#"")", pagesBuilder, StringComparison.Ordinal);
        Assert.Contains(@"result.replace(""](../MCP"", ""](MCP"")", pagesBuilder, StringComparison.Ordinal);
        Assert.Contains(@"result.replace(""](SKILL/formula_code_reference_policy.md#"", ""](formula_code_reference_policy.md#"")", pagesBuilder, StringComparison.Ordinal);
        Assert.Contains(@"result.replace(""docs/Github/"", ""docs/"")", pagesBuilder, StringComparison.Ordinal);
        Assert.Contains(@"result.replace(""../Github/"", ""../"")", pagesBuilder, StringComparison.Ordinal);
        Assert.Contains(@"result.replace(""](Github/"", ""]("")", pagesBuilder, StringComparison.Ordinal);
        Assert.Contains(@"result.replace(""docs/OSS/"", ""docs/ReferenceManual/"")", pagesBuilder, StringComparison.Ordinal);

        Assert.Equal("docs/API_SPECIFICATION.md", MapToOssRelativePath("docs/ja/API_SPECIFICATION.md"));
        Assert.Equal("docs/formula_code_reference_policy.md", MapToOssRelativePath("docs/SKILL/formula_code_reference_policy.md"));
        Assert.Equal("docs/ReferenceManual/README.md", MapToOssRelativePath("docs/OSS/README.md"));
        Assert.Equal("docs/images/chart_overview.webp", MapToOssRelativePath("docs/Github/images/chart_overview.webp"));
        Assert.Equal("](ChartPatterns/a.md)", ApplyOssRewrites("](Github/ChartPatterns/a.md)", "docs/DRAWING_TOOLS_GUIDE.md"));
        Assert.Equal("](../ChartPatterns/a.md)", ApplyOssRewrites("](../Github/ChartPatterns/a.md)", "docs/ReferenceManual/09_indicator_catalog.md"));
    }
}

public sealed class PublicDocsPrivateReleaseTests
{
    [PrerequisiteFact]
    public void OssRewriteMirror_MatchesSharedPowerShellHelperRules()
    {
        string helperPath = TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
            ".agent", "skills", "_shared", "oss_doc_publication.ps1");
        string helper = File.ReadAllText(helperPath, Encoding.UTF8);

        Assert.Contains(@"Source = 'docs\ja\API_SPECIFICATION.md'; Destination = 'docs\API_SPECIFICATION.md'", helper, StringComparison.Ordinal);
        Assert.Contains(@"Source = 'docs\SKILL\formula_code_reference_policy.md'; Destination = 'docs\formula_code_reference_policy.md'", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('docs/ja/API_SPECIFICATION.md', 'docs/API_SPECIFICATION.md')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('](../SKILL/formula_code_reference_policy.md#', '](formula_code_reference_policy.md#')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('](../MCP', '](MCP')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('](SKILL/formula_code_reference_policy.md#', '](formula_code_reference_policy.md#')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('docs/Github/', 'docs/')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('../Github/', '../')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('](Github/', '](')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('docs/OSS/', 'docs/ReferenceManual/')", helper, StringComparison.Ordinal);
    }
}

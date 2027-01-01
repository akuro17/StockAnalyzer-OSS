using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models;

public class SmcSpecificationVersionTests
{
    private const string Index = "docs/Github/ChartPatterns/02_Market_Structure/SMC_SPEC_VERSION.md";
    private const string Declaration = "CanonicalSpecificationVersion: 3.0";
    private const string MembersHeading = "## Canonical members";
    private const string Link = @"(?<!!)\[[^\]\r\n]*\]\(([^)\r\n]*)\)";
    private static readonly string[] Members =
    [
        "05_smc_fair_value_gap_fvg.md", "06_smc_inversion_fvg_ifvg.md",
        "07_smc_market_structure_shift_mss.md", "08_smc_liquidity_sweep.md",
        "09_smc_order_block.md", "10_smc_breaker_block.md"
    ];
    private static readonly string[] Sources =
    [
        "StockAnalyzer.Core/Models/IndicatorType.cs",
        "StockAnalyzer.Core/Services/Analysis/PatternEngines/PatternSpecConstants.Smc.cs",
        "Tests/StockAnalyzer.Avalonia.Tests/ViewModels/IndicatorRegistrationCatalogCharacterizationTests.cs",
        "Tests/StockAnalyzer.Core.Tests/Models/DefaultCoreIndicatorSettingsTests.cs",
        "Tests/StockAnalyzer.Core.Tests/ScreenerDefaultParameterCacheParityTests.cs"
    ];

    private static (string IndexPath, Dictionary<string, string> Files) ReadRepository()
    {
        var root = TestRepositoryRoot.Find();
        var memberDirectory = Index[..(Index.LastIndexOf('/') + 1)];
        var names = new[] { Index }.Concat(Members.Select(name => memberDirectory + name)).Concat(Sources);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var utf8 = new UTF8Encoding(false, true);
        string? index = null;
        foreach (var name in names)
        {
            var path = ResolveTarget(root, root, name, Directory.EnumerateFileSystemEntries);
            Require(path is not null, "missing file or case mismatch", name);
            if (name == Index) index = path;
            files.Add(path!, File.ReadAllText(path!, utf8).ReplaceLineEndings("\n"));
        }
        return (index!, files);
    }

    // Resolve every component using its actual directory-entry name. GetFullPath alone
    // silently removes nonexistent intermediate directories and does not verify on-disk casing.
    private static string? ResolveTarget(string root, string directory, string target,
        Func<string, IEnumerable<string>> entries)
    {
        if (Path.IsPathRooted(target) || target.Contains('\\')) return null;
        var current = directory;
        foreach (var component in target.Split('/'))
        {
            if (!Directory.Exists(current)) return null;
            if (component.Length == 0 || component == ".") continue;
            if (component == "..")
            {
                if (current == root) return null;
                current = Path.GetDirectoryName(current)!;
                continue;
            }
            var next = entries(current).SingleOrDefault(entry => Path.GetFileName(entry) == component);
            if (next is null) return null;
            current = next;
        }
        return File.Exists(current) ? current : null;
    }

    // The canonical documents use flat Markdown headings and inline links. Ignore
    // comments and code before examining that structure, not after counting matches.
    private static string ActiveMarkdown(string markdown)
    {
        var active = new StringBuilder();
        bool inComment = false;
        string? fence = null;
        string? rawEnd = null;
        bool rawUntilBlank = false;
        foreach (var line in markdown.Split('\n'))
        {
            var marker = Regex.Match(line, @"^ {0,3}(`{3,}|~{3,})(.*)$");
            if (rawEnd is not null)
            {
                if (Regex.IsMatch(line, rawEnd, RegexOptions.IgnoreCase)) rawEnd = null;
                continue;
            }
            if (rawUntilBlank)
            {
                if (string.IsNullOrWhiteSpace(line)) rawUntilBlank = false;
                continue;
            }
            if (fence is not null)
            {
                if (marker.Success && marker.Groups[1].Value[0] == fence[0]
                    && marker.Groups[1].Length >= fence.Length && string.IsNullOrWhiteSpace(marker.Groups[2].Value))
                    fence = null;
                continue;
            }
            if (!inComment && marker.Success
                && (marker.Groups[1].Value[0] == '~' || !marker.Groups[2].Value.Contains('`')))
            {
                fence = marker.Groups[1].Value;
                continue;
            }

            if (!inComment)
            {
                // Raw HTML blocks have no Markdown links. The pre-like blocks and
                // processing instructions end on a delimiter; ordinary tag blocks
                // run through the next blank line (including <div> and <table>).
                var raw = Regex.Match(line, @"^ {0,3}<(pre|script|style|textarea)(?=[\s>])", RegexOptions.IgnoreCase);
                rawEnd = raw.Success ? $"</{raw.Groups[1].Value}\\s*>"
                    : Regex.IsMatch(line, @"^ {0,3}<\?") ? @"\?>"
                    : Regex.IsMatch(line, @"^ {0,3}<!\[CDATA\[") ? @"\]\]>"
                    : Regex.IsMatch(line, @"^ {0,3}<![A-Z]") ? ">" : null;
                if (rawEnd is not null)
                {
                    if (Regex.IsMatch(line, rawEnd, RegexOptions.IgnoreCase)) rawEnd = null;
                    continue;
                }
                if (Regex.IsMatch(line, @"^ {0,3}</?[A-Za-z][A-Za-z0-9-]*(?=[\s/>])"))
                {
                    rawUntilBlank = true;
                    continue;
                }
            }

            var visible = new StringBuilder();
            int offset = 0;
            while (offset < line.Length)
            {
                if (inComment)
                {
                    int end = line.IndexOf("-->", offset, StringComparison.Ordinal);
                    if (end < 0) break;
                    inComment = false;
                    offset = end + 3;
                }
                else
                {
                    int start = line.IndexOf("<!--", offset, StringComparison.Ordinal);
                    if (start < 0)
                    {
                        visible.Append(line.AsSpan(offset));
                        break;
                    }
                    visible.Append(line.AsSpan(offset, start - offset));
                    visible.Append(' ');
                    inComment = true;
                    offset = start + 4;
                }
            }
            var text = visible.ToString();
            if (text.StartsWith("    ", StringComparison.Ordinal) || text.StartsWith("\t", StringComparison.Ordinal))
                continue;
            active.Append(text);
            active.Append('\n');
        }
        return active.ToString();
    }

    private static string WithoutInlineCode(string markdown) =>
        Regex.Replace(markdown, @"(?<!`)(`+)(?!`).*?(?<!`)\1(?!`)", " ", RegexOptions.Singleline);

    private static string[] Targets(string markdown) =>
        Regex.Matches(markdown, Link).Where(m => !IsEscaped(markdown, m.Index))
            .Select(m => m.Groups[1].Value).ToArray();

    private static bool IsEscaped(string text, int offset)
    {
        int backslashes = 0;
        while (offset > 0 && text[--offset] == '\\') backslashes++;
        return (backslashes & 1) != 0;
    }

    private static void Require(bool condition, string reason, string context)
    {
        if (!condition) throw new InvalidDataException($"{reason}: {context}");
    }

    private static void Validate(string index, Dictionary<string, string> files)
    {
        var root = TestRepositoryRoot.Find();
        var directory = Path.GetDirectoryName(index)!;
        string Read(string path) => files.TryGetValue(path, out var content)
            ? content : throw new InvalidDataException($"missing file: {path}");
        bool PointsToIndex(string target, string from) =>
            ResolveTarget(root, Path.GetDirectoryName(from)!, target, Directory.EnumerateFileSystemEntries) == index;

        var lines = ActiveMarkdown(Read(index)).Split('\n');
        var declarations = lines.Where(l => l.TrimStart().StartsWith("CanonicalSpecificationVersion:",
            StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(declarations.Length == 1 && declarations[0] == Declaration, "declaration", index);
        Require(lines.Count(l => l == MembersHeading) == 1, "member section", index);
        var section = lines.Skip(Array.IndexOf(lines, MembersHeading) + 1)
            .TakeWhile(l => !Regex.IsMatch(l, @"^ {0,3}#{1,2}(?:\s|$)"));
        var linkLines = section.Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        var matches = linkLines.Select(l => Regex.Match(l, @"^- " + Link + "$")).ToArray();
        var links = matches.Where(m => m.Success).Select(m => m.Groups[1].Value).ToArray();
        Require(linkLines.Length == Members.Length && links.Length == Members.Length
            && new HashSet<string>(links, StringComparer.Ordinal).SetEquals(Members),
            "member links", string.Join(", ", linkLines));

        foreach (var name in links)
        {
            var path = Path.Combine(directory, name);
            var body = ActiveMarkdown(Read(path));
            var titles = Regex.Matches(body, @"^ {0,3}#[ \t]+([^\n]+)", RegexOptions.Multiline);
            Require(titles.Count == 1, "member title", name);
            var revisions = Regex.Matches(titles[0].Groups[1].Value, @"\bv[0-9]+(?:\.[0-9]+)+[\w-]*\b");
            Require(revisions.Count == 1 && revisions[0].Value == "v3.0", "title revision", name);
            var activeLinks = WithoutInlineCode(body);
            var backlinks = Targets(activeLinks).Where(t => string.Equals(Path.GetFileName(t), Path.GetFileName(index),
                StringComparison.OrdinalIgnoreCase)).ToArray();
            var standalone = Regex.Matches(activeLinks, "^" + Link + "$", RegexOptions.Multiline);
            Require(backlinks.Length == 1 && standalone.Count(m => m.Groups[1].Value == backlinks[0]) == 1
                && PointsToIndex(backlinks[0], path), "declaration backlink", name);
        }

        foreach (var source in Sources)
        {
            var path = Path.GetFullPath(source, root);
            var comments = Read(path).Split('\n').Where(l => l.TrimStart().StartsWith("//", StringComparison.Ordinal));
            var annotations = Regex.Matches(string.Join("\n", comments),
                @"(?i:\bcanonical specification):[ \t]*(?:<c>|`)?([^\s<`]+)");
            Require(annotations.Count == 1 && PointsToIndex(
                annotations[0].Groups[1].Value.TrimEnd('.', ',', ';', ':', ')', ']'), path), "source annotation", source);
        }
    }

    [Fact]
    public void RealDeclarationMembersAndSourceAnnotationsAgree()
    {
        var (index, files) = ReadRepository();
        Validate(index, files);
    }

    [Fact]
    public void HistoricalBodyVersionsAndLinksOutsideTheMemberSectionAreNotAuthorities()
    {
        var (index, files) = ReadRepository();
        files[index] += "\n## Historical\n[Archived](obsolete.md)\n";
        files[Path.Combine(Path.GetDirectoryName(index)!, Members[0])] += "\nHistory once mentioned v3.2.\n";
        Validate(index, files);
    }

    [Theory]
    [InlineData("docs")]
    [InlineData("Github")]
    [InlineData("ChartPatterns")]
    [InlineData("02_Market_Structure")]
    [InlineData("SMC_SPEC_VERSION.md")]
    public void OnDiskPathComponentsMustMatchOrdinally(string component)
    {
        var root = TestRepositoryRoot.Find();
        Assert.NotNull(ResolveTarget(root, root, Index, Directory.EnumerateFileSystemEntries));
        IEnumerable<string> ChangedCase(string directory) => Directory.EnumerateFileSystemEntries(directory)
            .Select(entry => Path.GetFileName(entry) == component
                ? Path.Combine(directory, component.ToUpperInvariant()) : entry);
        Assert.Null(ResolveTarget(root, root, Index, ChangedCase));
    }

    [Fact]
    public void InactiveDuplicatesDoNotChangeTheActiveContract()
    {
        var (index, files) = ReadRepository();
        files[index] += "\n<!--\n" + Declaration + "\n-->\n";
        files[index] = files[index].Replace(MembersHeading, MembersHeading +
            "\n\n~~~md\n" + MembersHeading + "\n- [Ignored](elsewhere.md)\n~~~\n" +
            "<!-- [Ignored](elsewhere.md) -->\n");
        files[Path.Combine(Path.GetDirectoryName(index)!, Members[0])] +=
            "\n```md\n# Ignored (v3.2)\n[Ignored](SMC_SPEC_VERSION.md)\n```\n" +
            "<pre>\n[Ignored](SMC_SPEC_VERSION.md)\n</pre>\n" +
            "<div>\n# Ignored (v3.2)\n[Ignored](SMC_SPEC_VERSION.md)\n</div>\n\n";
        Validate(index, files);
    }

    [Theory]
    [InlineData("declaration missing", "declaration")]
    [InlineData("declaration duplicate", "declaration")]
    [InlineData("declaration commented", "declaration")]
    [InlineData("declaration fenced", "declaration")]
    [InlineData("declaration raw html", "declaration")]
    [InlineData("declaration generic raw html", "declaration")]
    [InlineData("declaration version", "declaration")]
    [InlineData("section renamed", "member section")]
    [InlineData("section commented", "member section")]
    [InlineData("section fenced", "member section")]
    [InlineData("member missing", "member links")]
    [InlineData("member duplicate", "member links")]
    [InlineData("member commented", "member links")]
    [InlineData("member fenced", "member links")]
    [InlineData("member inline code", "member links")]
    [InlineData("member multiline code", "member links")]
    [InlineData("member raw html", "member links")]
    [InlineData("member generic raw html", "member links")]
    [InlineData("member reference extra", "member links")]
    [InlineData("member escaped", "member links")]
    [InlineData("member extra", "member links")]
    [InlineData("member outside section", "member links")]
    [InlineData("member case", "member links")]
    [InlineData("member escaping", "member links")]
    [InlineData("member broken", "missing file")]
    [InlineData("title missing", "member title")]
    [InlineData("title duplicate", "member title")]
    [InlineData("title commented", "member title")]
    [InlineData("title fenced", "member title")]
    [InlineData("title raw html", "member title")]
    [InlineData("title generic raw html", "member title")]
    [InlineData("title no version", "title revision")]
    [InlineData("title wrong version", "title revision")]
    [InlineData("title two versions", "title revision")]
    [InlineData("backlink missing", "declaration backlink")]
    [InlineData("backlink duplicate", "declaration backlink")]
    [InlineData("backlink commented", "declaration backlink")]
    [InlineData("backlink fenced", "declaration backlink")]
    [InlineData("backlink inline code", "declaration backlink")]
    [InlineData("backlink multiline code", "declaration backlink")]
    [InlineData("backlink raw html", "declaration backlink")]
    [InlineData("backlink generic raw html", "declaration backlink")]
    [InlineData("backlink cdata", "declaration backlink")]
    [InlineData("backlink processing instruction", "declaration backlink")]
    [InlineData("backlink broken intermediate", "declaration backlink")]
    [InlineData("backlink wrong case", "declaration backlink")]
    [InlineData("backlink escaping", "declaration backlink")]
    [InlineData("backlink broken", "declaration backlink")]
    [InlineData("source missing", "source annotation")]
    [InlineData("source duplicate", "source annotation")]
    [InlineData("source wrong case", "source annotation")]
    [InlineData("source broken", "source annotation")]
    [InlineData("source wrong base", "source annotation")]
    [InlineData("source broken intermediate", "source annotation")]
    [InlineData("source escaping root", "source annotation")]
    public void OneInMemoryMutationIsRejected(string mutation, string reason)
    {
        var (index, files) = ReadRepository();
        var name = Members[0];
        var path = Path.Combine(Path.GetDirectoryName(index)!, name);
        var source = Path.GetFullPath(Sources[0], TestRepositoryRoot.Find());
        var doc = files[index];
        var body = files[path];
        var line = doc.Split('\n').Single(l => l.Contains($"({name})", StringComparison.Ordinal));
        var title = body.Split('\n').Single(l => l.StartsWith("# ", StringComparison.Ordinal));
        var backlink = body.Split('\n').Single(l => l.Contains($"({Path.GetFileName(index)})", StringComparison.Ordinal));
        var annotation = files[source].Split('\n').Single(l => l.Contains("SMC_SPEC_VERSION.md", StringComparison.Ordinal));
        switch (mutation)
        {
            case "declaration missing": files[index] = doc.Replace(Declaration, ""); break;
            case "declaration duplicate": files[index] = doc + "\n" + Declaration; break;
            case "declaration commented": files[index] = doc.Replace(Declaration, "<!--\n" + Declaration + "\n-->"); break;
            case "declaration fenced": files[index] = doc.Replace(Declaration, "~~~md\n" + Declaration + "\n~~~"); break;
            case "declaration raw html": files[index] = doc.Replace(Declaration, "<pre>\n" + Declaration + "\n</pre>"); break;
            case "declaration generic raw html": files[index] = doc.Replace(Declaration, "<div>\n" + Declaration + "\n</div>\n"); break;
            case "declaration version": files[index] = doc.Replace(Declaration, "CanonicalSpecificationVersion: 3.2"); break;
            case "section renamed": files[index] = doc.Replace(MembersHeading, "## Historical"); break;
            case "section commented": files[index] = doc.Replace(MembersHeading, "<!--\n" + MembersHeading + "\n-->"); break;
            case "section fenced": files[index] = doc.Replace(MembersHeading, "~~~\n" + MembersHeading + "\n~~~"); break;
            case "member missing": files[index] = doc.Replace(line, ""); break;
            case "member duplicate": files[index] = doc.Replace(name, Members[1]); break;
            case "member commented": files[index] = doc.Replace(line, "<!-- " + line + " -->"); break;
            case "member fenced": files[index] = doc.Replace(line, "```md\n" + line + "\n```"); break;
            case "member inline code": files[index] = doc.Replace(line, "`" + line + "`"); break;
            case "member multiline code": files[index] = doc.Replace(line, "`\n" + line + "\n`"); break;
            case "member raw html": files[index] = doc.Replace(line, "<pre>\n" + line + "\n</pre>"); break;
            case "member generic raw html": files[index] = doc.Replace(line, "<div>\n" + line + "\n</div>\n"); break;
            case "member reference extra": files[index] = doc.Replace(line, line + "\n- [Extra][extra]\n\n[extra]: other.md"); break;
            case "member escaped": files[index] = doc.Replace(line, line.Replace("[", "\\[")); break;
            case "member extra": files[index] = doc.Replace(line, line + "\n- [Extra](other.md)"); break;
            case "member outside section": files[index] = doc.Replace(line, "") + "\n## Historical\n" + line; break;
            case "member case": files[index] = doc.Replace(name, name.ToUpperInvariant()); break;
            case "member escaping": files[index] = doc.Replace(name, "../" + name); break;
            case "member broken": files.Remove(path); break;
            case "title missing": files[path] = body.Replace(title, ""); break;
            case "title duplicate": files[path] = body + "\n" + title; break;
            case "title commented": files[path] = body.Replace(title, "<!--\n" + title + "\n-->"); break;
            case "title fenced": files[path] = body.Replace(title, "~~~md\n" + title + "\n~~~"); break;
            case "title raw html": files[path] = body.Replace(title, "<pre>\n" + title + "\n</pre>"); break;
            case "title generic raw html": files[path] = body.Replace(title, "<div>\n" + title + "\n</div>\n"); break;
            case "title no version": files[path] = body.Replace(title, title.Replace("v3.0", "")); break;
            case "title wrong version": files[path] = body.Replace(title, title.Replace("v3.0", "v3.2")); break;
            case "title two versions": files[path] = body.Replace(title, title + " (v3.0)"); break;
            case "backlink missing": files[path] = body.Replace(backlink, ""); break;
            case "backlink duplicate": files[path] = body + "\n" + backlink; break;
            case "backlink commented": files[path] = body.Replace(backlink, "<!-- " + backlink + " -->"); break;
            case "backlink fenced": files[path] = body.Replace(backlink, "```md\n" + backlink + "\n```"); break;
            case "backlink inline code": files[path] = body.Replace(backlink, "`" + backlink + "`"); break;
            case "backlink multiline code": files[path] = body.Replace(backlink, "`\n" + backlink + "\n`"); break;
            case "backlink raw html": files[path] = body.Replace(backlink, "<pre>\n" + backlink + "\n</pre>"); break;
            case "backlink generic raw html": files[path] = body.Replace(backlink, "<div>\n" + backlink + "\n</div>\n"); break;
            case "backlink cdata": files[path] = body.Replace(backlink, "<![CDATA[\n" + backlink + "\n]]>"); break;
            case "backlink processing instruction": files[path] = body.Replace(backlink, "<?example\n" + backlink + "\n?>"); break;
            case "backlink broken intermediate": files[path] = body.Replace("SMC_SPEC_VERSION.md", "no-such-member-directory/../SMC_SPEC_VERSION.md"); break;
            case "backlink wrong case": files[path] = body.Replace("SMC_SPEC_VERSION.md", "smc_spec_version.md"); break;
            case "backlink escaping": files[path] = body.Replace("SMC_SPEC_VERSION.md", "../SMC_SPEC_VERSION.md"); break;
            case "backlink broken": files[path] = body.Replace("SMC_SPEC_VERSION.md", "not-found.md"); break;
            case "source missing": files[source] = files[source].Replace(annotation, ""); break;
            case "source duplicate": files[source] += "\n" + annotation; break;
            case "source wrong case": files[source] = files[source].Replace("/Github/", "/github/"); break;
            case "source broken": files[source] = files[source].Replace("SMC_SPEC_VERSION.md", "missing.md"); break;
            case "source wrong base": files[source] = files[source].Replace("../../docs/Github/", "../docs/Github/"); break;
            case "source broken intermediate": files[source] = files[source].Replace("/Github/", "/no-such-member-directory/../Github/"); break;
            case "source escaping root": files[source] = files[source].Replace("../../docs/", "../../../" + Path.GetFileName(TestRepositoryRoot.Find()) + "/docs/"); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        var error = Assert.Throws<InvalidDataException>(() => Validate(index, files));
        Assert.StartsWith(reason + ": ", error.Message);
    }
}

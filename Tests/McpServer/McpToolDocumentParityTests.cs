using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// The tools the server lists (the default set plus the execution tools) and the tool sections of <c>docs/MCP_SERVER_COMMAND_REFERENCE.md</c>
/// are the same set of names. The README count matrix is checked against the catalog and launch registry.
/// </summary>
public sealed class McpToolDocumentParityTests
{
    private static readonly Regex Heading = new(@"^###\s+\d+\.\d+\s+`(sa_[a-z0-9_]+)`\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    internal static IReadOnlyList<string> DocumentedToolNames(string markdown)
        => Heading.Matches(markdown).Select(m => m.Groups[1].Value).ToList();

    private static async Task<IReadOnlyList<string>> ListedToolNamesAsync(
        bool enableExecution,
        bool enableDiscussion = false,
        bool enableNotesWrite = false,
        bool enablePortfolioWrite = false,
        bool enableChartExport = false,
        bool enableDrawingsWrite = false, bool enableWatchlistWrite = false, bool enableLiveChartControl = false)
    {
        string emptyRoot = Path.Combine(Path.GetTempPath(), "sa_tool_names_" + Guid.NewGuid().ToString("N"));
        using var runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(emptyRoot),
            new LogSink(TextWriter.Null),
            enableExecution: enableExecution,
            enableDiscussion: enableDiscussion,
            enableNotesWrite: enableNotesWrite,
            enablePortfolioWrite: enablePortfolioWrite,
            enableChartExport: enableChartExport,
            enableDrawingsWrite: enableDrawingsWrite, enableWatchlistWrite: enableWatchlistWrite,
            enableLiveChartControl: enableLiveChartControl);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string json = await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", CancellationToken.None);
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()!).ToList();
    }

    [Fact]
    public async Task EveryListedToolHasExactlyOneSectionInTheCommandReferenceAndNoSectionNamesAnUnknownTool()
    {
        string path = Path.Combine(TestRepositoryRoot.Find(), "docs", "MCP_SERVER_COMMAND_REFERENCE.md");
        Assert.True(File.Exists(path), $"Documentation file not found: {path}");
        IReadOnlyList<string> documented = DocumentedToolNames(File.ReadAllText(path));
        IReadOnlyList<string> listed = await ListedToolNamesAsync(
            enableExecution: true,
            enableDiscussion: true,
            enableNotesWrite: true,
            enablePortfolioWrite: true,
            enableChartExport: true,
            enableDrawingsWrite: true, enableWatchlistWrite: true, enableLiveChartControl: true);

        Assert.Equal(documented.Count, documented.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(listed.Except(documented, StringComparer.Ordinal));
        Assert.Empty(documented.Except(listed, StringComparer.Ordinal));
        Assert.NotEmpty(listed);
    }

    [Fact]
    public async Task TheExecutionToolsAreTheOnlyDifferenceBetweenTheTwoListings()
    {
        IReadOnlyList<string> defaults = await ListedToolNamesAsync(enableExecution: false);
        IReadOnlyList<string> all = await ListedToolNamesAsync(enableExecution: true);

        Assert.True(all.Count > defaults.Count);
        Assert.Empty(defaults.Except(all, StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheDiscussionToolsAreTheOnlyDifferenceTheirFlagMakes()
    {
        IReadOnlyList<string> without = await ListedToolNamesAsync(enableExecution: false);
        IReadOnlyList<string> with = await ListedToolNamesAsync(enableExecution: false, enableDiscussion: true);

        Assert.Empty(without.Except(with, StringComparer.Ordinal));
        Assert.Equal(
            new[]
            {
                "sa_discussion_attach_analysis", "sa_discussion_close", "sa_discussion_create", "sa_discussion_get_analysis", "sa_discussion_join",
                "sa_discussion_leave", "sa_discussion_post", "sa_discussion_read", "sa_discussion_status",
            },
            with.Except(without, StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheNoteToolsAreTheOnlyDifferenceTheirFlagMakes()
    {
        IReadOnlyList<string> without = await ListedToolNamesAsync(enableExecution: false);
        IReadOnlyList<string> with = await ListedToolNamesAsync(enableExecution: false, enableNotesWrite: true);

        Assert.Empty(without.Except(with, StringComparer.Ordinal));
        Assert.Equal(
            new[] { "sa_create_note", "sa_delete_note", "sa_get_note", "sa_get_notes_status", "sa_list_note_changes", "sa_list_trashed_notes", "sa_update_note", "sa_upsert_notes_bulk" },
            with.Except(without, StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ThePortfolioToolsAreTheOnlyDifferenceTheirFlagMakes()
    {
        IReadOnlyList<string> without = await ListedToolNamesAsync(enableExecution: false);
        IReadOnlyList<string> with = await ListedToolNamesAsync(enableExecution: false, enablePortfolioWrite: true);

        Assert.Empty(without.Except(with, StringComparer.Ordinal));
        Assert.Equal(
            new[] { "sa_add_portfolio_transaction", "sa_delete_portfolio_transaction", "sa_get_portfolio_transaction", "sa_update_portfolio_transaction" },
            with.Except(without, StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheChartExportToolIsTheOnlyDifferenceItsFlagMakes()
    {
        IReadOnlyList<string> without = await ListedToolNamesAsync(enableExecution: false);
        IReadOnlyList<string> with = await ListedToolNamesAsync(enableExecution: false, enableChartExport: true);

        Assert.Empty(without.Except(with, StringComparer.Ordinal));
        Assert.Equal(
            new[] { "sa_export_chart_images" },
            with.Except(without, StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void EveryErrorCodeIsDescribedInTheIntegrationSpecificationAndTheCommandReference()
    {
        string root = TestRepositoryRoot.Find();
        string integrationDocPath = Path.Combine(root, "docs", "SA_AI_INTEGRATION.md");
        string? specification = File.Exists(integrationDocPath) ? File.ReadAllText(integrationDocPath) : null;
        string reference = File.ReadAllText(Path.Combine(root, "docs", "MCP_SERVER_COMMAND_REFERENCE.md"));

        foreach (string code in StockAnalyzer.McpServer.Tools.ToolErrorCodes.All)
        {
            if (specification is not null)
            {
                Assert.Contains($"- code: {code}\n", specification);
            }

            Assert.Contains($"| `{code}` |", reference);
        }
    }

    private const string CountHeading = "### Registration count matrix";
    private const string GroupHeader = "| Registration group | Domain tools |";
    private const string LaunchHeader = "| Launch arguments | Listed | Callable |";
    private const string DefaultArguments = "(none)";
    private static string DirectAll => $"{McpCommandLine.NoProgressiveDiscoveryToken} {McpCommandLine.ToolsetToken} {McpToolsetCatalog.AllProfile}";
    private static string ProgressiveAll => $"{McpCommandLine.ProgressiveDiscoveryToken} {McpCommandLine.ToolsetToken} {McpToolsetCatalog.AllProfile}";
    private static IEnumerable<string> AllFlagTokens => McpToolsetCatalog.OptInFamilies.Values
        .Select(f => f.CliFlag).OrderBy(flag => flag, StringComparer.Ordinal);

    // Keep the historical launch distinct even if more opt-in families are registered later.
    private static readonly string[] LegacyFlagTokens =
    [
        McpCommandLine.EnableChartExportToken, McpCommandLine.EnableDiscussionToken, McpCommandLine.EnableExecutionToken,
        McpCommandLine.EnableNotesWriteToken, McpCommandLine.EnablePortfolioWriteToken,
    ];

    private static string Readme() => File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(), "docs", "MCP", "README.md"));

    private static string[] CountSection(string markdown) =>
        Section(VisibleLines(markdown), ExactAnchor(CountHeading)).Skip(1).ToArray();

    private static string[] CountCells(string line) => line[1..^1].Split('|').Select(cell => cell.Trim()).ToArray();

    private static bool IsCountTableLine(string line) => line.Length > 1 && line[0] == '|' && line[^1] == '|';

    private static string[] CountTableRows(string[] section, string header, string table, int columnCount)
    {
        Assert.Single(section.Where(line => line == header));
        int delimiterIndex = Array.IndexOf(section, header) + 1;
        Assert.True(delimiterIndex < section.Length && IsCountTableLine(section[delimiterIndex]),
            $"Missing or invalid {table} table delimiter.");
        string[] delimiter = CountCells(section[delimiterIndex]);
        Assert.True(delimiter.Length == columnCount &&
            delimiter.All(cell => Regex.IsMatch(cell, @"\A:?-{3,}:?\z", RegexOptions.CultureInvariant)),
            $"Missing or invalid {table} table delimiter.");
        // Blank lines and prose terminate Markdown tables. An orphan pipe line is not a row.
        return section[(delimiterIndex + 1)..].TakeWhile(IsCountTableLine).ToArray();
    }

    private static Dictionary<string, int[]> ParseCountRows(string[] section, string header, string table, int columnCount)
    {
        var rows = new Dictionary<string, int[]>(StringComparer.Ordinal);
        foreach (string line in CountTableRows(section, header, table, columnCount))
        {
            string[] cells = CountCells(line);
            Assert.True(cells.Length == columnCount, $"Invalid {table} row: {line}");
            string keyCell = cells[0];
            Assert.True(keyCell.Length > 2 && keyCell[0] == '`' && keyCell[^1] == '`', $"Invalid {table} key: {keyCell}");
            string key = keyCell[1..^1];
            int[] counts = cells.Skip(1).Select(cell =>
            {
                Assert.True(int.TryParse(cell, NumberStyles.None, CultureInfo.InvariantCulture, out int count),
                    $"Invalid {table} count for '{key}': {cell}");
                return count;
            }).ToArray();
            Assert.True(rows.TryAdd(key, counts), $"Duplicate {table} row: '{key}'.");
        }
        return rows;
    }

    private static McpServerRuntime CreateForCount(string selection, string emptyRoot)
    {
        string[] args = selection == DefaultArguments ? [] : selection.Split(' ');
        McpCommandLineResult launch = McpCommandLine.Parse(args);
        Assert.True(launch.Command is McpCommand.Run, $"Invalid launch arguments in count matrix: '{selection}'.");
        return McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(emptyRoot), new LogSink(TextWriter.Null),
            enableExecution: launch.EnableExecution, enableDiscussion: launch.EnableDiscussion,
            enableNotesWrite: launch.EnableNotesWrite, enablePortfolioWrite: launch.EnablePortfolioWrite,
            enableChartExport: launch.EnableChartExport, enableDrawingsWrite: launch.EnableDrawingsWrite,
            enableWatchlistWrite: launch.EnableWatchlistWrite,
            enableLiveChartControl: launch.EnableLiveChartControl,
            toolsets: launch.Toolsets, progressiveDiscovery: launch.ProgressiveDiscovery,
            notesDirectory: Path.Combine(emptyRoot, "Notes"),
            portfoliosDirectory: Path.Combine(emptyRoot, "Portfolios"),
            chartExportsDirectory: Path.Combine(emptyRoot, "Exports"),
            aiDrawingsDirectory: Path.Combine(emptyRoot, "AiDrawings"));
    }

    private static void AssertDocumentedCounts(string markdown)
    {
        string[] section = CountSection(markdown);
        var groups = ParseCountRows(section, GroupHeader, "registration group", 2);
        var launches = ParseCountRows(section, LaunchHeader, "launch", 3);
        var profileTools = McpToolsetCatalog.Profiles.Values.SelectMany(names => names).ToArray();
        Assert.Equal(profileTools.Length, profileTools.Distinct(StringComparer.Ordinal).Count());
        var expectedGroups = McpToolsetCatalog.Profiles.ToDictionary(p => p.Key, p => p.Value.Count, StringComparer.Ordinal);
        expectedGroups.Add(McpToolsetCatalog.AllProfile, profileTools.Length);
        foreach (var (flag, names) in McpToolsetCatalog.OptInFamilies.Values)
            expectedGroups.Add(flag, names.Count);
        Assert.Equal(expectedGroups.Keys.OrderBy(k => k, StringComparer.Ordinal), groups.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (key, count) in expectedGroups)
            Assert.True(groups[key][0] == count, $"Registration group '{key}': documented {groups[key][0]}, catalog {count}.");

        string allFlags = string.Join(' ', AllFlagTokens);
        string legacyFlags = string.Join(' ', LegacyFlagTokens);
        foreach (string required in new[] { DefaultArguments, McpCommandLine.NoProgressiveDiscoveryToken, DirectAll,
            $"{DirectAll} {legacyFlags}", $"{DirectAll} {allFlags}", $"{ProgressiveAll} {allFlags}" })
            Assert.True(launches.ContainsKey(required), $"Missing launch row: '{required}'.");

        string root = TestDataIsolationBootstrap.NewTempDirectory("McpDocumentCounts");
        foreach (var (selection, counts) in launches)
        {
            using var runtime = CreateForCount(selection, root);
            Assert.True(counts[0] == runtime.Tools.Tools.Count && counts[1] == runtime.Tools.CallableTools.Count,
                $"Launch '{selection}': documented {counts[0]} listed/{counts[1]} callable, registry {runtime.Tools.Tools.Count} listed/{runtime.Tools.CallableTools.Count} callable.");
            if (selection == DirectAll)
                Assert.Equal(profileTools.OrderBy(name => name, StringComparer.Ordinal), runtime.Tools.Tools.Select(t => t.Tool.Name));
        }
    }

    [Fact]
    public void ReadmeCountsMatchCatalogAndLaunchRegistry() => AssertDocumentedCounts(Readme());

    [Theory]
    [InlineData("profile", "Registration group 'core'")]
    [InlineData("total", "Registration group 'all'")]
    [InlineData("missing", "Missing launch row")]
    [InlineData("duplicate", "Duplicate registration group")]
    [InlineData("omit-final-family", "documented")]
    [InlineData("missing-family-flag", "Missing launch row")]
    [InlineData("callable", "documented")]
    [InlineData("swap-progressive", "documented")]
    public void CountGuardRejectsMutatedReadme(string mutation, string reason)
    {
        string markdown = Readme();
        string fullDirectKey = $"{DirectAll} {string.Join(' ', AllFlagTokens)}";
        string key = mutation switch { "profile" or "duplicate" => McpToolsetCatalog.CoreProfile, "total" => McpToolsetCatalog.AllProfile, "swap-progressive" => $"{ProgressiveAll} {string.Join(' ', AllFlagTokens)}", _ => fullDirectKey };
        string quoted = $"{'`'}{key}{'`'}";
        string row = Assert.Single(CountSection(markdown).Where(line => line.StartsWith($"| {quoted} |", StringComparison.Ordinal)));
        string[] cells = row.Split('|');
        int countColumn = mutation == "callable" ? 3 : 2;
        string ChangeCount()
        {
            cells[countColumn] = $" {int.Parse(cells[countColumn], CultureInfo.InvariantCulture) + 1} ";
            return string.Join('|', cells);
        }
        string OmitFinalFamily()
        {
            int omitted = McpToolsetCatalog.OptInFamilies[McpToolsetCatalog.DrawingsWriteProfile].ToolNames.Count;
            for (int i = 2; i <= 3; i++)
                cells[i] = $" {int.Parse(cells[i], CultureInfo.InvariantCulture) - omitted} ";
            return string.Join('|', cells);
        }
        string changed = mutation switch
        {
            "missing" => "",
            "duplicate" => row + "\n" + row,
            "missing-family-flag" => row.Replace($" {McpCommandLine.EnableDrawingsWriteToken}", "", StringComparison.Ordinal)
                .Replace(McpCommandLine.NoProgressiveDiscoveryToken, McpCommandLine.ProgressiveDiscoveryToken, StringComparison.Ordinal),
            "omit-final-family" => OmitFinalFamily(),
            "swap-progressive" => $"| {cells[1].Trim()} | {cells[3].Trim()} | {cells[2].Trim()} |",
            _ => ChangeCount(),
        };
        Assert.Contains(reason, Record.Exception(() => AssertDocumentedCounts(markdown.Replace(row, changed, StringComparison.Ordinal)))?.Message);
    }

    [Theory]
    [InlineData("comment")]
    [InlineData("orphan")]
    public void CountGuardDoesNotCountRowsOutsideTheVisibleTable(string placement)
    {
        string markdown = Readme();
        string row = CountTableRows(CountSection(markdown), LaunchHeader, "launch", 3)[^1];
        string misplaced = placement == "comment" ? $"<!--\n{row}\n-->" : $"\n{row}";
        string changed = markdown.Replace(row, misplaced, StringComparison.Ordinal);
        Assert.Contains(row, changed); // The row exists as source text but does not exist in the rendered table.
        Assert.Contains("Missing launch row", Record.Exception(() => AssertDocumentedCounts(changed))?.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("|---|---:|")]
    [InlineData("|not a delimiter|---:|---:|")]
    public void CountGuardRequiresAValidTableDelimiter(string replacement)
    {
        string markdown = Readme();
        string[] section = CountSection(markdown);
        string delimiter = section[Array.IndexOf(section, LaunchHeader) + 1];
        string changed = markdown.Replace(delimiter, replacement, StringComparison.Ordinal);
        Assert.Contains("Missing or invalid launch table delimiter", Record.Exception(() => AssertDocumentedCounts(changed))?.Message);
    }

    [Fact]
    public void CountGuardAcceptsAnotherValidProfileAndFlagCombination()
    {
        string configuration = $"{McpCommandLine.NoProgressiveDiscoveryToken} {McpCommandLine.ToolsetToken} {McpToolsetCatalog.PairTradingProfile} {McpCommandLine.EnableChartExportToken}";
        int count = McpToolsetCatalog.Profiles[McpToolsetCatalog.PairTradingProfile].Count
            + McpToolsetCatalog.OptInFamilies[McpToolsetCatalog.ChartExportProfile].ToolNames.Count;
        string alternateRow = $"| {'`'}{configuration}{'`'} | {count} | {count} |";
        string markdown = Readme();
        string lastRow = CountTableRows(CountSection(markdown), LaunchHeader, "launch", 3)[^1];
        markdown = markdown.Replace(lastRow, lastRow + "\n" + alternateRow, StringComparison.Ordinal);
        Assert.Contains(alternateRow, markdown);
        AssertDocumentedCounts(markdown);
    }

    private const string ArchitectureHeading = "## 1. System Overview & Architecture";
    private const string ProfilesHeading = "#### 2.2.1 `--toolset` Profiles & Role-Based Launch Templates";
    private const string ProfileHeader = "| Profile | Read-Only Tools | Typical Role |";
    private const string ExposureHeading = "    - subject: MCP Server Exposure";
    private const string ExposureLink = "../MCP/README.md#registration-count-matrix";

    private static string CommandReference() =>
        File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(), "docs", "MCP_SERVER_COMMAND_REFERENCE.md"));

    private static string ApiSpecification() =>
        File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(), "docs", "ja", "API_SPECIFICATION.md"));

    private static string[] VisibleLines(string markdown)
    {
        // Preserve line boundaries: comments cannot supply a visible heading, row or count.
        string visible = Regex.Replace(markdown, @"<!--[\s\S]*?(?:-->|\z)",
            match => new string(match.Value.Where(c => c == '\n').ToArray()), RegexOptions.CultureInvariant);
        return visible.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
    }

    private static int HeadingRank(string line)
    {
        Match heading = Regex.Match(line, @"^ {0,3}(#{1,6})(?:\s|$)", RegexOptions.CultureInvariant);
        return heading.Success ? heading.Groups[1].Length : int.MaxValue;
    }

    // Code examples cannot create a rendered heading or a registration table.
    // Preserve each line's position so the architecture diagram can opt in to the raw fenced body.
    private static string[] OutsideFences(string[] lines)
    {
        string[] visible = (string[])lines.Clone();
        char marker = '\0';
        int length = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            Match fence = Regex.Match(lines[i], @"^ {0,3}(`{3,}|~{3,})(.*)$", RegexOptions.CultureInvariant);
            if (length == 0)
            {
                if (!fence.Success || (fence.Groups[1].Value[0] == '`' && fence.Groups[2].Value.Contains('`')))
                    continue;
                marker = fence.Groups[1].Value[0];
                length = fence.Groups[1].Length;
            }
            else if (fence.Success && fence.Groups[1].Value[0] == marker
                && fence.Groups[1].Length >= length && string.IsNullOrWhiteSpace(fence.Groups[2].Value))
            {
                length = 0;
            }
            visible[i] = string.Empty;
        }
        return visible;
    }

    private static string[] Section(string[] lines, string anchorPattern, bool includeFences = false)
    {
        string[] visible = OutsideFences(lines);
        int start = Assert.Single(Enumerable.Range(0, visible.Length)
            .Where(i => Regex.IsMatch(visible[i], anchorPattern, RegexOptions.CultureInvariant)));
        int rank = HeadingRank(visible[start]);
        int end = start + 1;
        while (end < visible.Length && HeadingRank(visible[end]) > rank)
            end++;
        return (includeFences ? lines : visible)[start..end];
    }


    private static string ExactAnchor(string heading) => @"\A" + Regex.Escape(heading) + @"\z";

    private static HashSet<string> ReadOnlyNames() =>
        McpToolsetCatalog.Profiles.Values.SelectMany(names => names).ToHashSet(StringComparer.Ordinal);

    private static Dictionary<string, int> FamilyCounts() =>
        McpToolsetCatalog.OptInFamilies.Values.ToDictionary(f => f.CliFlag, f => f.ToolNames.Count, StringComparer.Ordinal);

    private static void AssertCount(string token, int expected, string slot)
    {
        Assert.True(int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
            && count == expected, $"{slot}: documented '{token}', catalog {expected}.");
    }

    private static void AssertKeys(IEnumerable<string> expected, IEnumerable<string> actual) =>
        Assert.Equal(expected.OrderBy(k => k, StringComparer.Ordinal), actual.OrderBy(k => k, StringComparer.Ordinal));

    private static void AssertClaim(string line, string pattern, int expected, string slot)
    {
        Match claim = Assert.Single(Regex.Matches(line, pattern, RegexOptions.CultureInvariant).Cast<Match>());
        AssertCount(claim.Groups[1].Value, expected, slot);
    }

    private static void AssertArchitectureCounts(string markdown)
    {
        string[] section = Section(VisibleLines(markdown), ExactAnchor(ArchitectureHeading), includeFences: true);
        int[] fences = Enumerable.Range(1, section.Length - 1)
            .Where(i => section[i] == "```").ToArray();
        Assert.Equal(2, fences.Length);
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        var readOnly = new List<string>();
        string? pending = null;
        foreach (string line in section[(fences[0] + 1)..fences[1]])
        {
            MatchCollection claims = Regex.Matches(line,
                @"- (\S+) ([A-Za-z][A-Za-z -]*?) Tools?\b|\((--[^()\s]+)\)", RegexOptions.CultureInvariant);
            Assert.True(claims.Count <= 1, $"Multiple diagram count/flag declarations: {line}");
            if (claims.Count == 0)
                continue;

            Match claim = claims[0];
            Assert.True(Regex.IsMatch(line[(claim.Index + claim.Length)..], @"\A\s*\|\z", RegexOptions.CultureInvariant),
                $"Invalid trailing diagram declaration: {line}");
            if (claim.Groups[1].Success)
            {
                Assert.Null(pending);
                if (claim.Groups[2].Value == "Read-Only")
                    readOnly.Add(claim.Groups[1].Value);
                else
                    pending = claim.Groups[1].Value;
            }
            else
            {
                string flag = claim.Groups[3].Value;
                Assert.True(pending is not null, $"Diagram flag '{flag}' has no count.");
                Assert.True(groups.TryAdd(flag, pending!), $"Duplicate diagram flag '{flag}'.");
                pending = null;
            }
        }
        Assert.Null(pending);
        AssertCount(Assert.Single(readOnly), ReadOnlyNames().Count, "Diagram read-only total");
        Dictionary<string, int> expected = FamilyCounts();
        AssertKeys(expected.Keys, groups.Keys);
        foreach (var (flag, count) in expected)
            AssertCount(groups[flag], count, $"Diagram {flag}");
    }

    private static void AssertProfileDeclarations(string markdown, string readme)
    {
        string[] section = Section(VisibleLines(markdown), ExactAnchor(ProfilesHeading));
        var profiles = McpToolsetCatalog.Profiles.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        profiles.Add(McpToolsetCatalog.AllProfile, ReadOnlyNames());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string row in CountTableRows(section, ProfileHeader, "profile", 3))
        {
            string[] cells = CountCells(row);
            Assert.Equal(3, cells.Length);
            Match key = Regex.Match(cells[0], @"\A`([a-z-]+)`\z", RegexOptions.CultureInvariant);
            Assert.True(key.Success, $"Invalid profile key '{cells[0]}'.");
            string profile = key.Groups[1].Value;
            Assert.True(seen.Add(profile), $"Duplicate profile '{profile}'.");
            Assert.True(profiles.TryGetValue(profile, out var names), $"Unknown profile '{profile}'.");
            AssertCount(cells[1], names!.Count, $"Profile {profile}");
            string[] mentioned = Regex.Matches(cells[2], @"`(sa_[a-z0-9_]+)`", RegexOptions.CultureInvariant)
                .Select(m => m.Groups[1].Value).ToArray();
            Assert.Equal(mentioned.Length, mentioned.Distinct(StringComparer.Ordinal).Count());
            Assert.Empty(mentioned.Except(names, StringComparer.Ordinal));
        }
        AssertKeys(profiles.Keys, seen);

        string countDomain = Assert.Single(section.Where(line => line.StartsWith("- **Count domain first:**", StringComparison.Ordinal)));
        int readOnly = profiles[McpToolsetCatalog.AllProfile].Count;
        AssertClaim(countDomain, @"constructs (\S+) default read-only domain registrations", readOnly, "Default registrations");
        AssertClaim(countDomain, @"`all` includes all (\S+) and", readOnly, "All registrations");

        Match split = Assert.Single(Regex.Matches(countDomain,
            @"split into `([a-z-]+)` \((\S+)\) and `([a-z-]+)` \((\S+) after adding `(sa_[a-z0-9_]+)`\)",
            RegexOptions.CultureInvariant).Cast<Match>());
        Assert.Equal(McpToolsetCatalog.TechnicalProfile, split.Groups[1].Value);
        Assert.Equal(McpToolsetCatalog.TechnicalExtendedProfile, split.Groups[3].Value);
        AssertCount(split.Groups[2].Value, profiles[McpToolsetCatalog.TechnicalProfile].Count, "Technical split");
        AssertCount(split.Groups[4].Value, profiles[McpToolsetCatalog.TechnicalExtendedProfile].Count, "Technical-extended split");
        Assert.Contains(split.Groups[5].Value, profiles[McpToolsetCatalog.TechnicalExtendedProfile]);

        // These are the prose labels used by this section, not a duplicate list of counts.
        var labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["execution"] = McpToolsetCatalog.ExecutionProfile,
            ["discussion"] = McpToolsetCatalog.DiscussionProfile,
            ["notes"] = McpToolsetCatalog.NotesWriteProfile,
            ["portfolio writing"] = McpToolsetCatalog.PortfolioWriteProfile,
            ["chart export"] = McpToolsetCatalog.ChartExportProfile,
            ["isolated AI drawings"] = McpToolsetCatalog.DrawingsWriteProfile,
            ["watchlists"] = McpToolsetCatalog.WatchlistWriteProfile,
            ["live chart control"] = McpToolsetCatalog.LiveChartControlProfile,
        };
        const string optInPrefix = "- **Then opt in:** ";
        string optIn = Assert.Single(section.Where(line => line.StartsWith(optInPrefix, StringComparison.Ordinal)));
        string declarations = optIn[optInPrefix.Length..].Split('.')[0];
        var declared = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string declaration in declarations.Split(new[] { ", ", " and " }, StringSplitOptions.None))
        {
            Match group = Regex.Match(declaration, @"\A(.+) \+(\S+)\z", RegexOptions.CultureInvariant);
            Assert.True(group.Success && labels.TryGetValue(group.Groups[1].Value, out _), $"Unknown family declaration '{declaration}'.");
            string family = labels[group.Groups[1].Value];
            string flag = McpToolsetCatalog.OptInFamilies[family].CliFlag;
            Assert.True(declared.TryAdd(flag, group.Groups[2].Value), $"Duplicate family declaration '{flag}'.");
        }
        Dictionary<string, int> families = FamilyCounts();
        AssertKeys(families.Keys, declared.Keys);
        foreach (var (flag, count) in families)
            AssertCount(declared[flag], count, $"Profile declaration {flag}");
        int domainTotal = readOnly + families.Values.Sum();
        AssertClaim(optIn, @"has (\S+) domain registrations", domainTotal, "All opt-in domains");

        // The count matrix is independently checked against each actual launch by AssertDocumentedCounts.
        string progressiveKey = $"{ProgressiveAll} {string.Join(' ', AllFlagTokens)}";
        var launches = ParseCountRows(CountSection(readme), LaunchHeader, "launch", 3);
        int[] progressive = launches[progressiveKey];
        string visibility = Assert.Single(section.Where(line => line.StartsWith("- **Then distinguish visibility:**", StringComparison.Ordinal)));
        AssertClaim(visibility, @"lists only (\S+) read-only meta tools", launches[DefaultArguments][0], "Read-only progressive listed");
        AssertClaim(visibility, @"meta tools, or (\S+) if", progressive[0], "Action progressive listed");
        AssertClaim(visibility, @"yield (\S+) listed", progressive[0], "Progressive listed");
        AssertClaim(visibility, @"listed and (\S+) callable", progressive[1], "Progressive callable");
        AssertClaim(visibility, @"including the (\S+) meta tools", progressive[0], "Progressive meta");
        AssertClaim(visibility, @"\((\S+) domain tools\)", domainTotal, "Progressive domains");
    }

    private static void AssertReadOnlyReference(string markdown)
    {
        string[] sections = VisibleLines(markdown);
        string[] readOnly = Section(sections, @"^## 6\.");
        string[] shared = Section(sections, @"^## 11\. Shared Data Read-Only Tools$");
        AssertClaim(readOnly[0], @"^## 6\. Read-Only Tools Reference \((\S+) Tools; Shared Data in Section 11\)$",
            ReadOnlyNames().Count, "Section 6 read-only total");
        AssertKeys(ReadOnlyNames(), DocumentedToolNames(string.Join('\n', readOnly.Concat(shared))));

        const string multivariate = "sa_analyze_multivariate_stat_arb";
        string[] summary = Section(readOnly, @"^### 6\.60(?:\s|$)");
        Assert.Equal($"### 6.60 `{multivariate}`", summary[0]);
        string body = string.Join('\n', summary.Skip(1));
        string path = $"MCP/tools/{multivariate}.md";
        Assert.Contains($"[{path}]({path})", body);
        Assert.True(File.Exists(Path.Combine(TestRepositoryRoot.Find(), "docs", path)), $"Missing target {path}.");
        Assert.Contains("Johansen", body);
        Assert.Contains("PcaEigenportfolio", body);
        Assert.Contains("FactorResidualRegression", body);
        Assert.DoesNotContain("Sankey", body, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertExposure(string markdown)
    {
        string[] lines = VisibleLines(markdown);
        string anchor = Assert.Single(lines.Where(line => line == ExposureHeading));
        string[] subject = lines.Skip(Array.IndexOf(lines, anchor) + 1)
            .TakeWhile(line => line.Length == 0 || (line.StartsWith("      ", StringComparison.Ordinal)
                && !line.StartsWith("      - subject:", StringComparison.Ordinal))).ToArray();
        string value = Assert.Single(subject.Where(line => line.StartsWith("      value:", StringComparison.Ordinal)));
        string body = string.Join('\n', subject);
        Assert.DoesNotMatch(@"\b\d+\s*(?:->|→)\s*\d+\b|\b\d+\s+(?:read-only |active domain |domain )?tools?\b", body);
        Match[] pairs = Regex.Matches(value, @"`(sa_[a-z0-9_]+)`, `([a-z-]+)` profile\)", RegexOptions.CultureInvariant)
            .Cast<Match>().ToArray();
        AssertKeys(new[] { GetFundamentalsTool.ToolName, RunRebalanceBacktestTool.ToolName }, pairs.Select(p => p.Groups[1].Value));
        AssertKeys(pairs.Select(p => p.Groups[1].Value),
            Regex.Matches(body, @"`(sa_[a-z0-9_]+)`").Select(m => m.Groups[1].Value));
        foreach (Match pair in pairs)
        {
            Assert.True(McpToolsetCatalog.Profiles.TryGetValue(pair.Groups[2].Value, out var names)
                && names.Contains(pair.Groups[1].Value), $"Incorrect exposure profile for {pair.Groups[1].Value}.");
        }
        Assert.Contains($"]({ExposureLink})", body);
        string linkPath = Path.Combine(TestRepositoryRoot.Find(), "docs", "ja", ExposureLink.Split('#')[0]);
        Assert.True(File.Exists(linkPath), $"Missing exposure target {linkPath}.");
        Assert.NotEmpty(CountSection(File.ReadAllText(linkPath)));
    }

    [Fact]
    public void ArchitectureCountsMatchCatalog() => AssertArchitectureCounts(CommandReference());

    [Fact]
    public void ProfileDeclarationsMatchCatalogAndCountMatrix() => AssertProfileDeclarations(CommandReference(), Readme());

    [Fact]
    public void ReadOnlyReferenceMatchesCatalog() => AssertReadOnlyReference(CommandReference());

    [Fact]
    public void ExposureUsesCatalogMembershipAndRegistrationCountLink() => AssertExposure(ApiSpecification());

    [Theory]
    [InlineData("--enable-chart-export", "missing")]
    [InlineData("--enable-drawings-write", "missing")]
    [InlineData("--enable-watchlist-write", "missing")]
    [InlineData("--enable-chart-export", "increment")]
    [InlineData("--enable-drawings-write", "increment")]
    [InlineData("--enable-watchlist-write", "increment")]
    [InlineData("--enable-execution", "duplicate")]
    [InlineData("--enable-execution", "duplicate-same-line")]
    [InlineData("--enable-execution", "extra-count-same-line")]
    [InlineData("--enable-execution", "unknown")]
    [InlineData("--enable-execution", "overflow")]
    [InlineData("--enable-execution", "negative")]
    [InlineData("--enable-execution", "no-count")]
    public void ArchitectureGuardRejectsMutatedFamily(string flag, string mutation)
    {
        string markdown = CommandReference();
        AssertArchitectureCounts(markdown);
        string[] lines = Section(VisibleLines(markdown), ExactAnchor(ArchitectureHeading), includeFences: true);
        string flagRow = Assert.Single(lines.Where(line => line.Contains($"({flag})", StringComparison.Ordinal)));
        string countRow = lines.Take(Array.IndexOf(lines, flagRow)).Last(line => Regex.IsMatch(line,
            @"- \S+ [A-Za-z][A-Za-z -]*? Tools?\s*\|\z"));
        string count = FamilyCounts()[flag].ToString(CultureInfo.InvariantCulture);
        string changed = mutation switch
        {
            "missing" => markdown.Replace(countRow, "", StringComparison.Ordinal).Replace(flagRow, "", StringComparison.Ordinal),
            "duplicate" => markdown.Replace(flagRow, flagRow + "\n" + countRow + "\n" + flagRow, StringComparison.Ordinal),
            "duplicate-same-line" => markdown.Replace(flagRow, flagRow.Replace($"({flag})", $"({flag}) ({flag})", StringComparison.Ordinal), StringComparison.Ordinal),
            "extra-count-same-line" => markdown.Replace(countRow, countRow.Replace($"- {count} ", $"- 999 Execution Tools - {count} ", StringComparison.Ordinal), StringComparison.Ordinal),
            "unknown" => markdown.Replace(flagRow, flagRow.Replace(flag, "--enable-unknown", StringComparison.Ordinal), StringComparison.Ordinal),
            _ => markdown.Replace(countRow, countRow.Replace($"- {count} ", mutation switch
            {
                "increment" => $"- {FamilyCounts()[flag] + 1} ",
                "overflow" => "- 2147483648 ",
                "negative" => "- -1 ",
                _ => "- ",
            }, StringComparison.Ordinal), StringComparison.Ordinal),
        };
        Assert.NotEqual(markdown, changed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertArchitectureCounts(changed));
    }

    [Theory]
    [InlineData("diagram-total")]
    [InlineData("section-total")]
    [InlineData("missing-heading")]
    [InlineData("wrong-tool")]
    [InlineData("sankey")]
    [InlineData("missing-link")]
    [InlineData("duplicate-section")]
    public void ReadOnlyGuardRejectsMutatedReference(string mutation)
    {
        string markdown = CommandReference();
        AssertArchitectureCounts(markdown);
        AssertReadOnlyReference(markdown);
        string total = ReadOnlyNames().Count.ToString(CultureInfo.InvariantCulture);
        string changed = mutation switch
        {
            "diagram-total" => markdown.Replace($"- {total} Read-Only Tools", "- 50 Read-Only Tools", StringComparison.Ordinal),
            "section-total" => markdown.Replace($"({total} Tools; Shared Data", "(50 Tools; Shared Data", StringComparison.Ordinal),
            "missing-heading" => markdown.Replace("### 6.60 `sa_analyze_multivariate_stat_arb`", "", StringComparison.Ordinal),
            "wrong-tool" => markdown.Replace("### 6.60 `sa_analyze_multivariate_stat_arb`", "### 6.60 `sa_render_sankey_image`", StringComparison.Ordinal),
            "sankey" => markdown.Replace(" -- runs Phase 2B multivariate statistical arbitrage diagnostics", " -- renders a Sankey diagram instead of multivariate statistical arbitrage diagnostics", StringComparison.Ordinal),
            "missing-link" => markdown.Replace("[MCP/tools/sa_analyze_multivariate_stat_arb.md](MCP/tools/sa_analyze_multivariate_stat_arb.md)", "missing link", StringComparison.Ordinal),
            _ => markdown.Replace(ArchitectureHeading, ArchitectureHeading + "\n" + ArchitectureHeading, StringComparison.Ordinal),
        };
        Assert.NotEqual(markdown, changed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
        {
            AssertArchitectureCounts(changed);
            AssertReadOnlyReference(changed);
        });
    }

    [Theory]
    [InlineData("profile-count")]
    [InlineData("family-count")]
    [InlineData("unknown-profile")]
    [InlineData("wrong-membership")]
    [InlineData("missing-profile")]
    [InlineData("duplicate-profile")]
    [InlineData("missing-heading")]
    [InlineData("progressive-swap")]
    public void ProfileGuardRejectsMutatedDeclarations(string mutation)
    {
        string markdown = CommandReference();
        string readme = Readme();
        AssertProfileDeclarations(markdown, readme);
        string[] section = Section(VisibleLines(markdown), ExactAnchor(ProfilesHeading));
        string row = Assert.Single(CountTableRows(section, ProfileHeader, "profile", 3)
            .Where(line => line.StartsWith("| `technical` |", StringComparison.Ordinal)));
        int count = McpToolsetCatalog.Profiles[McpToolsetCatalog.TechnicalProfile].Count;
        int[] progressive = ParseCountRows(CountSection(readme), LaunchHeader, "launch", 3)
            [$"{ProgressiveAll} {string.Join(' ', AllFlagTokens)}"];
        string changed = mutation switch
        {
            "profile-count" => markdown.Replace(row, row.Replace($"| {count} |", $"| {count + 1} |", StringComparison.Ordinal), StringComparison.Ordinal),
            "family-count" => markdown.Replace("execution +" + FamilyCounts()[McpCommandLine.EnableExecutionToken],
                "execution +" + (FamilyCounts()[McpCommandLine.EnableExecutionToken] + 1), StringComparison.Ordinal),
            "unknown-profile" => markdown.Replace(row, row.Replace("`technical`", "`unknown`", StringComparison.Ordinal), StringComparison.Ordinal),
            "wrong-membership" => markdown.Replace(row, row.Replace("`sa_calculate_indicators`", "`sa_get_fundamentals`", StringComparison.Ordinal), StringComparison.Ordinal),
            "missing-profile" => markdown.Replace(row + "\n", "", StringComparison.Ordinal),
            "duplicate-profile" => markdown.Replace(row, row + "\n" + row, StringComparison.Ordinal),
            "missing-heading" => markdown.Replace(ProfilesHeading, "", StringComparison.Ordinal),
            _ => markdown.Replace($"{progressive[0]} listed and {progressive[1]} callable", $"{progressive[1]} listed and {progressive[0]} callable", StringComparison.Ordinal),
        };
        Assert.NotEqual(markdown, changed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertProfileDeclarations(changed, readme));
    }

    [Theory]
    [InlineData("technical", "decrement")]
    [InlineData("technical", "increment")]
    [InlineData("technical", "999")]
    [InlineData("technical-extended", "decrement")]
    [InlineData("technical-extended", "increment")]
    [InlineData("technical-extended", "999")]
    public void ProfileGuardRejectsMutatedSplitCounts(string profile, string mutation)
    {
        string markdown = CommandReference();
        string readme = Readme();
        AssertProfileDeclarations(markdown, readme);
        int count = McpToolsetCatalog.Profiles[profile].Count;
        string claim = profile == McpToolsetCatalog.TechnicalProfile
            ? $"split into `{profile}` ({count})" : $"and `{profile}` ({count} after adding";
        int replacement = mutation switch { "decrement" => count - 1, "increment" => count + 1, _ => 999 };
        string changed = markdown.Replace(claim, claim.Replace($"({count}", $"({replacement}", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.NotEqual(markdown, changed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertProfileDeclarations(changed, readme));
    }

    [Theory]
    [InlineData("split into `technical`", "split into `core`")]
    [InlineData("after adding `sa_render_sankey_image`", "after adding `sa_get_fundamentals`")]
    public void ProfileGuardRejectsMutatedSplitMembership(string original, string replacement)
    {
        string markdown = CommandReference();
        string readme = Readme();
        AssertProfileDeclarations(markdown, readme);
        string changed = markdown.Replace(original, replacement, StringComparison.Ordinal);
        Assert.NotEqual(markdown, changed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertProfileDeclarations(changed, readme));
    }

    [Theory]
    [InlineData("~~~", "whole")]
    [InlineData("```", "whole")]
    [InlineData("~~~", "table")]
    [InlineData("```", "table")]
    public void CountGuardRejectsFencedCountMatrix(string fence, string placement)
    {
        string markdown = Readme();
        string[] section = CountSection(markdown);
        string target = placement == "whole"
            ? string.Join('\n', new[] { CountHeading }.Concat(section))
            : string.Join('\n', section.Skip(Array.IndexOf(section, GroupHeader))
                .Take(2 + CountTableRows(section, GroupHeader, "registration group", 2).Length));
        Assert.Contains(target, markdown);
        string changed = markdown.Replace(target, $"{fence}markdown\n{target}\n{fence}\n", StringComparison.Ordinal);
        Assert.NotEqual(markdown, changed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertDocumentedCounts(changed));
    }

    [Theory]
    [InlineData("~~~", "duplicate-heading")]
    [InlineData("~~~", "boundary")]
    [InlineData("````", "boundary")]
    public void CountGuardIgnoresFencedNonHeadingText(string fence, string placement)
    {
        string markdown = Readme();
        string example = $"{fence}markdown\n{CountHeading}\n```\n### Not a section\n{fence}\n";
        string changed = placement == "duplicate-heading" ? example + markdown
            : markdown.Replace(CountHeading, CountHeading + "\n\n" + example, StringComparison.Ordinal);
        Assert.NotEqual(markdown, changed);
        AssertDocumentedCounts(changed);
    }


    [Theory]
    [InlineData("transition")]
    [InlineData("total")]
    [InlineData("wrong-profile")]
    [InlineData("wrong-name")]
    [InlineData("missing-link")]
    [InlineData("missing-subject")]
    public void ExposureGuardRejectsMutatedSubject(string mutation)
    {
        string markdown = ApiSpecification();
        AssertExposure(markdown);
        string value = VisibleLines(markdown).SkipWhile(line => line != ExposureHeading).Skip(1).First();
        string changed = mutation switch
        {
            "transition" => markdown.Replace(value, value.Replace("`core` profile)", "`core` profile: 11->12)", StringComparison.Ordinal), StringComparison.Ordinal),
            "total" => markdown.Replace(value, value.Replace("`McpLimits`", "50 read-only tools total, 80 active domain tools; `McpLimits`", StringComparison.Ordinal), StringComparison.Ordinal),
            "wrong-profile" => markdown.Replace(value, value.Replace("`core` profile", "`backtest` profile", StringComparison.Ordinal), StringComparison.Ordinal),
            "wrong-name" => markdown.Replace(value, value.Replace("`sa_get_fundamentals`", "`sa_get_candles`", StringComparison.Ordinal), StringComparison.Ordinal),
            "missing-link" => markdown.Replace(value, value.Replace(ExposureLink, "../MCP/missing.md", StringComparison.Ordinal), StringComparison.Ordinal),
            _ => markdown.Replace(ExposureHeading, "    - subject: Other", StringComparison.Ordinal),
        };
        Assert.NotEqual(markdown, changed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertExposure(changed));
    }

    [Fact]
    public void CountGuardsIgnoreUnrelatedProseOutsideDeclaredSections()
    {
        const string unrelated = "\n## Unrelated discussion\n9 Tools, 16-tool, and 26 drawing tools.\n";
        string reference = CommandReference() + unrelated;
        AssertArchitectureCounts(reference);
        AssertProfileDeclarations(reference, Readme() + unrelated);
        AssertReadOnlyReference(reference);
        AssertExposure(ApiSpecification() + "\n    - subject: Other\n      value: '9 Tools, 16-tool, 26 drawing tools.'\n");
        AssertDocumentedCounts(Readme() + unrelated);
    }


    [Fact]
    public void TheCheckSeesAnInventedSectionAndAMissingOne()
    {
        // Self-check: a heading that names no tool and a missing heading must both show up as differences.
        const string text = "### 6.1 `sa_list_tickers`\n\n### 6.2 `sa_not_a_tool`\n\nsome text\n";
        IReadOnlyList<string> documented = DocumentedToolNames(text);

        Assert.Equal(new[] { "sa_list_tickers", "sa_not_a_tool" }, documented);
        Assert.Equal(new[] { "sa_get_candles" }, new[] { "sa_list_tickers", "sa_get_candles" }.Except(documented).ToArray());
        Assert.Equal(new[] { "sa_not_a_tool" }, documented.Except(new[] { "sa_list_tickers", "sa_get_candles" }).ToArray());
    }
}

using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.CommandLine;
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
        bool enableDrawingsWrite = false, bool enableWatchlistWrite = false)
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
            enableDrawingsWrite: enableDrawingsWrite, enableWatchlistWrite: enableWatchlistWrite);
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
            enableDrawingsWrite: true, enableWatchlistWrite: true);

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

    private static string[] CountSection(string markdown)
    {
        // Keep line boundaries when removing HTML comments so a hidden row cannot join two visible rows.
        string visible = Regex.Replace(markdown, @"<!--[\s\S]*?(?:-->|\z)",
            match => new string(match.Value.Where(c => c == '\n').ToArray()), RegexOptions.CultureInvariant);
        string[] lines = visible.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        Assert.Single(lines.Where(line => line == CountHeading));
        return lines.SkipWhile(line => line != CountHeading).Skip(1)
            .TakeWhile(line => !line.StartsWith('#')).ToArray();
    }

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
    public void CountGuardRejectsMutatedReadme(string mutation, string reason)
    {
        string markdown = Readme();
        string fullDirectKey = $"{DirectAll} {string.Join(' ', AllFlagTokens)}";
        string key = mutation switch { "profile" or "duplicate" => McpToolsetCatalog.CoreProfile, "total" => McpToolsetCatalog.AllProfile, _ => fullDirectKey };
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

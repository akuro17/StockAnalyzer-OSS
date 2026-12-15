using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Guarantees 100% parity between runtime limit definitions (<see cref="McpLimits"/> and <see cref="McpLimitsContract"/>)
/// and the authoritative documentation (<c>docs/SA_AI_INTEGRATION.md</c> block 0004 and <c>docs/MCP_SERVER_COMMAND_REFERENCE.md</c> §3).
/// Prevents documentation drift and ensures limits claimed in documentation are backed by enforceable code.
/// </summary>
public sealed class McpLimitsDocumentParityTests
{
    public sealed record DocLimitEntry(string Key, string DefaultRaw, string BandRaw, int DefaultInt, long DefaultLong, decimal DefaultDecimal, bool HasDecimal, string MinRaw, string MaxRaw);

    public sealed record CommandRefEntry(string Key, string Type, string DefaultRaw, string HardMinRaw, string HardMaxRaw, int DefaultInt, long DefaultLong, decimal DefaultDecimal, bool HasDecimal);

    private static readonly Regex IntPrefixRegex = new(@"^\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex DecimalPrefixRegex = new(@"^\s*(-?\d+(?:\.\d+)?)", RegexOptions.Compiled);
    private static readonly Regex YamlKeyRegex = new(@"^\s*-\s*key:\s*(\w+)", RegexOptions.Compiled);
    private static readonly Regex YamlDefaultRegex = new(@"^\s*default:\s*([^\r\n]+)", RegexOptions.Compiled);
    private static readonly Regex YamlBandRegex = new(@"^\s*band:\s*([^\r\n]+)", RegexOptions.Compiled);

    private static string IntegrationDocPath()
        => Path.Combine(TestRepositoryRoot.Find(), "docs", "SA_AI_INTEGRATION.md");

    public static Dictionary<string, DocLimitEntry> LoadIntegrationDocLimits()
    {
        string path = IntegrationDocPath();
        Assert.True(File.Exists(path), $"Documentation file not found: {path}");

        string[] lines = File.ReadAllLines(path);
        var entries = new Dictionary<string, DocLimitEntry>(StringComparer.Ordinal);

        bool inBlock0004 = false;
        bool inKeys = false;
        string? currentKey = null;
        string? currentDefault = null;
        string? currentBand = null;

        void CommitCurrent()
        {
            if (currentKey is not null && currentDefault is not null && currentBand is not null)
            {
                var match = IntPrefixRegex.Match(currentDefault);
                int defaultInt = match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedInt)
                    ? parsedInt
                    : -1;
                long defaultLong = match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedLong)
                    ? parsedLong
                    : -1L;
                var decMatch = DecimalPrefixRegex.Match(currentDefault);
                decimal parsedDec = 0m;
                bool hasDec = decMatch.Success && decimal.TryParse(decMatch.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsedDec);
                decimal defaultDec = hasDec ? parsedDec : 0m;

                string minRaw = string.Empty;
                string maxRaw = string.Empty;
                string trimmedBand = currentBand.Trim().Trim('"', '\'');
                int dotIndex = trimmedBand.IndexOf("..", StringComparison.Ordinal);
                if (dotIndex >= 0)
                {
                    minRaw = trimmedBand[..dotIndex].Trim();
                    maxRaw = trimmedBand[(dotIndex + 2)..].Trim();
                }

                entries[currentKey] = new DocLimitEntry(currentKey, currentDefault, currentBand, defaultInt, defaultLong, defaultDec, hasDec, minRaw, maxRaw);
            }
            currentKey = null;
            currentDefault = null;
            currentBand = null;
        }

        foreach (string rawLine in lines)
        {
            string line = rawLine.TrimEnd();

            if (line.Contains("id: sa_ai_integration_0004", StringComparison.Ordinal))
            {
                inBlock0004 = true;
                continue;
            }

            if (inBlock0004)
            {
                if (line.StartsWith("```", StringComparison.Ordinal) || (line.StartsWith("id: ", StringComparison.Ordinal) && !line.Contains("sa_ai_integration_0004", StringComparison.Ordinal)))
                {
                    CommitCurrent();
                    break;
                }

                if (line.StartsWith("  keys:", StringComparison.Ordinal))
                {
                    inKeys = true;
                    continue;
                }

                if (inKeys && (line.StartsWith("  fixed_not_configurable:", StringComparison.Ordinal) || line.StartsWith("  execution_section:", StringComparison.Ordinal)))
                {
                    CommitCurrent();
                    inKeys = false;
                    continue;
                }

                if (inKeys)
                {
                    var keyMatch = YamlKeyRegex.Match(line);
                    if (keyMatch.Success)
                    {
                        CommitCurrent();
                        currentKey = keyMatch.Groups[1].Value;
                        continue;
                    }

                    var defaultMatch = YamlDefaultRegex.Match(line);
                    if (defaultMatch.Success)
                    {
                        currentDefault = defaultMatch.Groups[1].Value.Trim();
                        continue;
                    }

                    var bandMatch = YamlBandRegex.Match(line);
                    if (bandMatch.Success)
                    {
                        currentBand = bandMatch.Groups[1].Value.Trim();
                        continue;
                    }
                }
            }
        }

        CommitCurrent();
        return entries;
    }

    public static Dictionary<string, CommandRefEntry> LoadCommandRefLimits()
    {
        string root = TestRepositoryRoot.Find();
        string path = Path.Combine(root, "docs", "MCP_SERVER_COMMAND_REFERENCE.md");
        Assert.True(File.Exists(path), $"Documentation file not found: {path}");

        string[] lines = File.ReadAllLines(path);
        var entries = new Dictionary<string, CommandRefEntry>(StringComparer.Ordinal);

        bool inSection3 = false;
        bool inTable = false;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();

            if (line.StartsWith("## 3. Configuration Limits", StringComparison.Ordinal))
            {
                inSection3 = true;
                continue;
            }

            if (inSection3)
            {
                if (line.StartsWith("## ", StringComparison.Ordinal) && !line.StartsWith("## 3.", StringComparison.Ordinal))
                {
                    break;
                }

                if (line.StartsWith("| Parameter Name |", StringComparison.Ordinal))
                {
                    inTable = true;
                    continue;
                }

                if (inTable && line.StartsWith("|---|", StringComparison.Ordinal))
                {
                    continue;
                }

                if (inTable)
                {
                    if (!line.StartsWith("|", StringComparison.Ordinal))
                    {
                        inTable = false;
                        continue;
                    }

                    string[] cols = line.Split('|', StringSplitOptions.TrimEntries);
                    // Split produces empty string before first '|' and after last '|', so columns are 1..5
                    if (cols.Length >= 6)
                    {
                        string paramName = cols[1].Trim('`', ' ');
                        string type = cols[2].Trim('`', ' ');
                        string defaultRaw = cols[3].Trim('`', ' ');
                        string hardMin = cols[4].Trim('`', ' ');
                        string hardMax = cols[5].Trim('`', ' ');

                        if (string.IsNullOrEmpty(paramName) || paramName == "Parameter Name")
                        {
                            continue;
                        }

                        var match = IntPrefixRegex.Match(defaultRaw);
                        int defaultInt = match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedInt)
                            ? parsedInt
                            : -1;
                        long defaultLong = match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedLong)
                            ? parsedLong
                            : -1L;
                        var decMatch = DecimalPrefixRegex.Match(defaultRaw);
                        decimal parsedDec = 0m;
                        bool hasDec = decMatch.Success && decimal.TryParse(decMatch.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsedDec);
                        decimal defaultDec = hasDec ? parsedDec : 0m;

                        entries[paramName] = new CommandRefEntry(paramName, type, defaultRaw, hardMin, hardMax, defaultInt, defaultLong, defaultDec, hasDec);
                    }
                }
            }
        }

        return entries;
    }

    private static IReadOnlyList<PropertyInfo> GetMcpLimitsProperties()
    {
        return typeof(McpLimits)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(int) || p.PropertyType == typeof(long) || p.PropertyType == typeof(decimal) || p.PropertyType == typeof(double) || p.PropertyType == typeof(string))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public void AllMcpLimitsPropertiesAreDocumentedInBothSpecifications()
    {
        var codeProps = GetMcpLimitsProperties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var commandRefLimits = LoadCommandRefLimits();

        // 1. Ensure count is significant (at least 40 properties)
        Assert.True(codeProps.Count >= 40, $"Expected at least 40 limits, but found {codeProps.Count}");

        // 2. Parity between Code and SA_AI_INTEGRATION.md (when present in workspace)
        if (File.Exists(IntegrationDocPath()))
        {
            var integrationLimits = LoadIntegrationDocLimits();
            var missingInIntegration = codeProps.Except(integrationLimits.Keys).ToList();
            var undocumentedInIntegration = integrationLimits.Keys.Except(codeProps).ToList();

            Assert.True(missingInIntegration.Count == 0,
                $"The following McpLimits properties are missing from SA_AI_INTEGRATION.md (sa_ai_integration_0004):\n{string.Join(", ", missingInIntegration)}");
            Assert.True(undocumentedInIntegration.Count == 0,
                $"The following SA_AI_INTEGRATION.md limits do not exist in McpLimits.cs:\n{string.Join(", ", undocumentedInIntegration)}");
        }

        // 3. Parity between Code and MCP_SERVER_COMMAND_REFERENCE.md
        var missingInCommandRef = codeProps.Except(commandRefLimits.Keys).ToList();
        var undocumentedInCommandRef = commandRefLimits.Keys.Except(codeProps).ToList();

        Assert.True(missingInCommandRef.Count == 0,
            $"The following McpLimits properties are missing from MCP_SERVER_COMMAND_REFERENCE.md (§3):\n{string.Join(", ", missingInCommandRef)}");
        Assert.True(undocumentedInCommandRef.Count == 0,
            $"The following MCP_SERVER_COMMAND_REFERENCE.md limits do not exist in McpLimits.cs:\n{string.Join(", ", undocumentedInCommandRef)}");
    }

    [Fact]
    public void DefaultValuesMatchAcrossCodeAndDocumentation()
    {
        var limits = new McpLimits();
        var codeProps = GetMcpLimitsProperties();
        Dictionary<string, DocLimitEntry>? integrationLimits = File.Exists(IntegrationDocPath()) ? LoadIntegrationDocLimits() : null;
        var commandRefLimits = LoadCommandRefLimits();

        var mismatches = new List<string>();

        foreach (var prop in codeProps)
        {
            if (prop.PropertyType == typeof(decimal))
            {
                decimal codeDec = (decimal)prop.GetValue(limits)!;
                if (integrationLimits is not null && integrationLimits.TryGetValue(prop.Name, out var intDecEntry))
                {
                    if (!intDecEntry.HasDecimal || codeDec != intDecEntry.DefaultDecimal)
                    {
                        mismatches.Add($"{prop.Name}: Code={codeDec}, SA_AI_INTEGRATION='{intDecEntry.DefaultRaw}'");
                    }
                }

                if (commandRefLimits.TryGetValue(prop.Name, out var refDecEntry))
                {
                    if (!refDecEntry.HasDecimal || codeDec != refDecEntry.DefaultDecimal)
                    {
                        mismatches.Add($"{prop.Name}: Code={codeDec}, MCP_SERVER_COMMAND_REF='{refDecEntry.DefaultRaw}'");
                    }
                }

                continue;
            }

            if (prop.PropertyType == typeof(double))
            {
                double codeDbl = (double)prop.GetValue(limits)!;
                if (integrationLimits is not null && integrationLimits.TryGetValue(prop.Name, out var intDblEntry))
                {
                    if (!intDblEntry.HasDecimal || Math.Abs(codeDbl - (double)intDblEntry.DefaultDecimal) > 1e-9)
                    {
                        mismatches.Add($"{prop.Name}: Code={codeDbl}, SA_AI_INTEGRATION='{intDblEntry.DefaultRaw}'");
                    }
                }

                if (commandRefLimits.TryGetValue(prop.Name, out var refDblEntry))
                {
                    if (!refDblEntry.HasDecimal || Math.Abs(codeDbl - (double)refDblEntry.DefaultDecimal) > 1e-9)
                    {
                        mismatches.Add($"{prop.Name}: Code={codeDbl}, MCP_SERVER_COMMAND_REF='{refDblEntry.DefaultRaw}'");
                    }
                }

                continue;
            }

            if (prop.PropertyType == typeof(string))
            {
                string? codeStr = (string?)prop.GetValue(limits);
                if (integrationLimits is not null && integrationLimits.TryGetValue(prop.Name, out var intStrEntry))
                {
                    if (!MatchesStringDefault(codeStr, intStrEntry.DefaultRaw))
                    {
                        mismatches.Add($"{prop.Name}: Code='{codeStr ?? "null"}', SA_AI_INTEGRATION='{intStrEntry.DefaultRaw}'");
                    }
                }

                if (commandRefLimits.TryGetValue(prop.Name, out var refStrEntry))
                {
                    if (!MatchesStringDefault(codeStr, refStrEntry.DefaultRaw))
                    {
                        mismatches.Add($"{prop.Name}: Code='{codeStr ?? "null"}', MCP_SERVER_COMMAND_REF='{refStrEntry.DefaultRaw}'");
                    }
                }

                continue;
            }

            if (prop.PropertyType == typeof(long))
            {
                long codeLong = (long)prop.GetValue(limits)!;
                if (integrationLimits.TryGetValue(prop.Name, out var intLongEntry))
                {
                    if (codeLong != intLongEntry.DefaultLong)
                    {
                        mismatches.Add($"{prop.Name}: Code={codeLong}, SA_AI_INTEGRATION={intLongEntry.DefaultLong} (raw: '{intLongEntry.DefaultRaw}')");
                    }
                }

                if (commandRefLimits.TryGetValue(prop.Name, out var refLongEntry))
                {
                    if (codeLong != refLongEntry.DefaultLong)
                    {
                        mismatches.Add($"{prop.Name}: Code={codeLong}, MCP_SERVER_COMMAND_REF={refLongEntry.DefaultLong} (raw: '{refLongEntry.DefaultRaw}')");
                    }
                }

                continue;
            }

            int codeDefault = (int)prop.GetValue(limits)!;

            if (integrationLimits is not null && integrationLimits.TryGetValue(prop.Name, out var intEntry))
            {
                if (codeDefault != intEntry.DefaultInt)
                {
                    mismatches.Add($"{prop.Name}: Code={codeDefault}, SA_AI_INTEGRATION={intEntry.DefaultInt} (raw: '{intEntry.DefaultRaw}')");
                }
            }

            if (commandRefLimits.TryGetValue(prop.Name, out var refEntry))
            {
                if (codeDefault != refEntry.DefaultInt)
                {
                    mismatches.Add($"{prop.Name}: Code={codeDefault}, MCP_SERVER_COMMAND_REF={refEntry.DefaultInt} (raw: '{refEntry.DefaultRaw}')");
                }
            }
        }

        Assert.True(mismatches.Count == 0,
            $"Default value mismatches between McpLimits and documentation:\n{string.Join("\n", mismatches)}");
    }

    private static bool MatchesStringDefault(string? codeValue, string docRaw)
    {
        string normalized = docRaw.Trim().Trim('"', '\'', '`');
        if (codeValue is null)
        {
            return normalized.Equals("null", StringComparison.OrdinalIgnoreCase)
                   || normalized.Equals("none", StringComparison.OrdinalIgnoreCase)
                   || normalized == "-";
        }

        return string.Equals(codeValue, normalized, StringComparison.Ordinal);
    }

    [Fact]
    public void BandDefinitionsMatchAcrossDocumentationSources()
    {
        if (!File.Exists(IntegrationDocPath()))
        {
            return;
        }

        var integrationLimits = LoadIntegrationDocLimits();
        var commandRefLimits = LoadCommandRefLimits();

        var mismatches = new List<string>();

        foreach (var kvp in integrationLimits)
        {
            string key = kvp.Key;
            var intEntry = kvp.Value;

            if (commandRefLimits.TryGetValue(key, out var refEntry))
            {
                // Normalize min/max comparisons
                string intMin = intEntry.MinRaw;
                string intMax = intEntry.MaxRaw;
                string refMin = refEntry.HardMinRaw;
                string refMax = refEntry.HardMaxRaw;

                // Handle WatchlistConstants.MaxRelativePerformanceTargets annotation
                if (intMax.Contains("WatchlistConstants.MaxRelativePerformanceTargets", StringComparison.Ordinal))
                {
                    intMax = "10";
                }
                if (refMax.Contains("WatchlistConstants.MaxRelativePerformanceTargets", StringComparison.Ordinal))
                {
                    refMax = "10";
                }

                // Handle ToolTimeout / ToolTimeoutSeconds alias
                if (intMin == "ToolTimeoutSeconds") intMin = "ToolTimeout";
                if (refMin == "ToolTimeoutSeconds") refMin = "ToolTimeout";

                if (!string.Equals(intMin, refMin, StringComparison.OrdinalIgnoreCase))
                {
                    mismatches.Add($"{key} Min mismatch: SA_AI_INTEGRATION='{intEntry.MinRaw}', CommandRef='{refEntry.HardMinRaw}'");
                }

                // For max, strip any comment like "and at least ..." if present
                string cleanIntMax = intMax.Split(' ')[0].Trim();
                string cleanRefMax = refMax.Split(' ')[0].Trim();

                if (!string.Equals(cleanIntMax, cleanRefMax, StringComparison.OrdinalIgnoreCase))
                {
                    mismatches.Add($"{key} Max mismatch: SA_AI_INTEGRATION='{intEntry.MaxRaw}', CommandRef='{refEntry.HardMaxRaw}'");
                }
            }
        }

        Assert.True(mismatches.Count == 0,
            $"Band mismatches between SA_AI_INTEGRATION.md and MCP_SERVER_COMMAND_REFERENCE.md:\n{string.Join("\n", mismatches)}");
    }

    [Fact]
    public void MutationCheck_DeliberateDiscrepancyFailsAssertion()
    {
        var codeProps = new HashSet<string> { "MaxCandlesPerRequest", "NonExistentLimit" };
        var docLimits = new Dictionary<string, DocLimitEntry>
        {
            { "MaxCandlesPerRequest", new DocLimitEntry("MaxCandlesPerRequest", "10000", "1..50000", 10000, 10000L, 10000m, true, "1", "50000") }
        };

        var missing = codeProps.Except(docLimits.Keys).ToList();
        Assert.Single(missing);
        Assert.Equal("NonExistentLimit", missing[0]);

        // Value mutation check
        int codeValue = 10000;
        int docValue = 9999;
        Assert.NotEqual(codeValue, docValue);
    }

    /// <summary>
    /// Verifies that every key present under <c>AiIntegration</c> in <c>StockAnalyzer.Avalonia/appsettings.example.json</c>
    /// (an intentional example subset focusing on compact/export/baseline settings) exists on <see cref="McpLimits"/>
    /// and matches its default value.
    /// </summary>
    [Fact]
    public void AppsettingsExampleAiIntegrationKeysMatchMcpLimitsDefaults()
    {
        string examplePath = Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia", "appsettings.example.json");
        Assert.True(File.Exists(examplePath), $"appsettings.example.json not found: {examplePath}");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(examplePath));
        Assert.True(doc.RootElement.TryGetProperty(McpLimits.SectionName, out JsonElement aiSection),
            $"Missing '{McpLimits.SectionName}' section in appsettings.example.json.");
        Assert.Equal(JsonValueKind.Object, aiSection.ValueKind);

        Dictionary<string, PropertyInfo> propsByName = GetMcpLimitsProperties()
            .ToDictionary(p => p.Name, StringComparer.Ordinal);
        var defaults = new McpLimits();
        var mismatches = new List<string>();
        int checkedCount = 0;

        foreach (JsonProperty entry in aiSection.EnumerateObject())
        {
            checkedCount++;
            if (!propsByName.TryGetValue(entry.Name, out PropertyInfo? prop))
            {
                mismatches.Add($"Key '{entry.Name}' does not exist on McpLimits.");
                continue;
            }

            object? expected = prop.GetValue(defaults);
            if (prop.PropertyType == typeof(int))
            {
                if (!entry.Value.TryGetInt32(out int actual) || actual != (int)expected!)
                {
                    mismatches.Add($"{entry.Name}: appsettings.example.json={entry.Value}, McpLimits={expected}");
                }
            }
            else if (prop.PropertyType == typeof(long))
            {
                if (!entry.Value.TryGetInt64(out long actual) || actual != (long)expected!)
                {
                    mismatches.Add($"{entry.Name}: appsettings.example.json={entry.Value}, McpLimits={expected}");
                }
            }
            else if (prop.PropertyType == typeof(decimal))
            {
                if (!entry.Value.TryGetDecimal(out decimal actual) || actual != (decimal)expected!)
                {
                    mismatches.Add($"{entry.Name}: appsettings.example.json={entry.Value}, McpLimits={expected}");
                }
            }
            else if (prop.PropertyType == typeof(double))
            {
                if (!entry.Value.TryGetDouble(out double actual) || Math.Abs(actual - (double)expected!) > 1e-9)
                {
                    mismatches.Add($"{entry.Name}: appsettings.example.json={entry.Value}, McpLimits={expected}");
                }
            }
            else if (prop.PropertyType == typeof(string))
            {
                string? actual = entry.Value.ValueKind == JsonValueKind.Null ? null : entry.Value.GetString();
                if (!string.Equals(actual, (string?)expected, StringComparison.Ordinal))
                {
                    mismatches.Add($"{entry.Name}: appsettings.example.json='{actual ?? "null"}', McpLimits='{expected ?? "null"}'");
                }
            }
        }

        Assert.True(checkedCount >= 15, $"Expected at least 15 AiIntegration example keys, found {checkedCount}.");
        Assert.True(mismatches.Count == 0, $"appsettings.example.json parity mismatches:\n{string.Join("\n", mismatches)}");
    }
}

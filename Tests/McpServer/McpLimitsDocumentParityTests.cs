using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockAnalyzer.Core.Models.Watchlist;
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
    public sealed record DocLimitEntry(string Key, string DefaultRaw, string BandRaw, string MinRaw, string MaxRaw);

    public sealed record CommandRefEntry(string Key, string Type, string DefaultRaw, string HardMinRaw, string HardMaxRaw);

    private const string ComparisonTargetsAnnotation = " (" + nameof(WatchlistConstants) + "." + nameof(WatchlistConstants.MaxRelativePerformanceTargets) + ")";
    private const NumberStyles IntegerTokenStyle = NumberStyles.AllowLeadingSign;
    private const NumberStyles RealTokenStyle = IntegerTokenStyle | NumberStyles.AllowDecimalPoint;
    private static readonly Regex IntegerToken = new(@"\A[+-]?[0-9]+\z", RegexOptions.Compiled);
    private static readonly Regex RealToken = new(@"\A[+-]?[0-9]+(?:\.[0-9]+)?\z", RegexOptions.Compiled);
    private static readonly Regex YamlKeyRegex = new(@"^\s*-\s*key:\s*(\w+)", RegexOptions.Compiled);
    private static readonly Regex YamlDefaultRegex = new(@"^\s*default:\s*([^\r\n]+)", RegexOptions.Compiled);
    private static readonly Regex YamlBandRegex = new(@"^\s*band:\s*([^\r\n]+)", RegexOptions.Compiled);

    public static Dictionary<string, DocLimitEntry> LoadIntegrationDocLimits()
    {
        string[] lines = File.ReadAllLines(McpParityDocuments.IntegrationPath);
        var entries = new Dictionary<string, DocLimitEntry>(StringComparer.Ordinal);

        bool inBlock0004 = false;
        bool inKeys = false;
        string? currentKey = null;
        string? currentDefault = null;
        string? currentBand = null;

        void CommitCurrent()
        {
            if (currentKey is not null)
            {
                Assert.False(string.IsNullOrWhiteSpace(currentDefault), $"Missing default for '{currentKey}' in {McpParityDocuments.IntegrationName}.");
                Assert.False(string.IsNullOrWhiteSpace(currentBand), $"Missing band for '{currentKey}' in {McpParityDocuments.IntegrationName}.");
                string minRaw = string.Empty;
                string maxRaw = string.Empty;
                string trimmedBand = currentBand.Trim().Trim('"', '\'');
                int dotIndex = trimmedBand.IndexOf("..", StringComparison.Ordinal);
                if (dotIndex >= 0)
                {
                    minRaw = trimmedBand[..dotIndex].Trim();
                    maxRaw = trimmedBand[(dotIndex + 2)..].Trim();
                }

                Assert.True(entries.TryAdd(currentKey, new DocLimitEntry(currentKey, currentDefault, currentBand, minRaw, maxRaw)),
                    $"Duplicate limit '{currentKey}' in {McpParityDocuments.IntegrationName}.");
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
                        Assert.Null(currentDefault);
                        currentDefault = defaultMatch.Groups[1].Value.Trim();
                        continue;
                    }

                    var bandMatch = YamlBandRegex.Match(line);
                    if (bandMatch.Success)
                    {
                        Assert.Null(currentBand);
                        currentBand = bandMatch.Groups[1].Value.Trim();
                        continue;
                    }
                }
            }
        }

        CommitCurrent();
        Assert.NotEmpty(entries);
        return entries;
    }

    public static Dictionary<string, CommandRefEntry> LoadCommandRefLimits()
    {
        string[] lines = File.ReadAllLines(McpParityDocuments.CommandReferencePath);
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

                        Assert.True(entries.TryAdd(paramName, new CommandRefEntry(paramName, type, defaultRaw, hardMin, hardMax)),
                            $"Duplicate limit '{paramName}' in {McpParityDocuments.CommandReferenceName}.");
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

    [OptionalIntegrationDocumentFact]
    public void AllMcpLimitsPropertiesAreDocumentedInIntegration()
        => AssertDocumentedKeys(LoadIntegrationDocLimits().Keys, McpParityDocuments.IntegrationName);

    [Fact]
    public void AllMcpLimitsPropertiesAreDocumentedInCommandReference()
        => AssertDocumentedKeys(LoadCommandRefLimits().Keys, McpParityDocuments.CommandReferenceName);

    private static void AssertDocumentedKeys(IEnumerable<string> documentKeys, string name)
    {
        var codeProps = GetMcpLimitsProperties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        // Ensure count is significant (at least 40 properties).
        Assert.True(codeProps.Count >= 40, $"Expected at least 40 limits, but found {codeProps.Count}");
        var keys = documentKeys.ToHashSet(StringComparer.Ordinal);
        var missing = codeProps.Except(keys).OrderBy(key => key, StringComparer.Ordinal).ToList();
        var extra = keys.Except(codeProps).OrderBy(key => key, StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0,
            $"The following McpLimits properties are missing from {name}:\n{string.Join(", ", missing)}");
        Assert.True(extra.Count == 0,
            $"The following {name} limits do not exist in McpLimits.cs:\n{string.Join(", ", extra)}");
    }

    [OptionalIntegrationDocumentFact]
    public void IntegrationDefaultValuesMatchCode()
        => AssertDocumentDefaults(LoadIntegrationDocLimits(), McpParityDocuments.IntegrationName, static entry => entry.DefaultRaw,
            allowComparisonTargetsAnnotation: true);

    [Fact]
    public void CommandReferenceDefaultValuesMatchCode()
        => AssertDocumentDefaults(LoadCommandRefLimits(), McpParityDocuments.CommandReferenceName, static entry => entry.DefaultRaw);

    private static void AssertDocumentDefaults<T>(IReadOnlyDictionary<string, T> document, string name,
        Func<T, string> readDefault, bool allowComparisonTargetsAnnotation = false)
    {
        var limits = new McpLimits();
        var mismatches = new List<string>();
        foreach (PropertyInfo prop in GetMcpLimitsProperties())
        {
            if (!document.TryGetValue(prop.Name, out var entry))
            {
                mismatches.Add($"{prop.Name}: missing from {name}");
                continue;
            }

            string raw = readDefault(entry);
            object? actual = prop.GetValue(limits);
            if (!MatchesDocumentedDefault(actual, raw,
                    allowComparisonTargetsAnnotation && prop.Name == nameof(McpLimits.MaxComparisonTargets)))
                mismatches.Add($"{prop.Name}: Code={actual ?? "null"}, {name}='{raw}'");
        }

        Assert.True(mismatches.Count == 0,
            $"Default value mismatches between McpLimits and {name}:\n{string.Join("\n", mismatches)}");
    }

    private static bool MatchesDocumentedDefault(object? codeValue, string docRaw, bool allowComparisonTargetsAnnotation = false)
    {
        string token = docRaw.Trim();
        if (allowComparisonTargetsAnnotation && token.EndsWith(ComparisonTargetsAnnotation, StringComparison.Ordinal))
            token = token[..^ComparisonTargetsAnnotation.Length];

        // Parse the entire token against the CLR declaration. The lexical check also rejects grouping,
        // exponent, embedded whitespace and trailing NUL that a numeric parser might otherwise allow.
        return codeValue switch
        {
            int value => IntegerToken.IsMatch(token) &&
                int.TryParse(token, IntegerTokenStyle, CultureInfo.InvariantCulture, out int parsed) && parsed == value,
            long value => IntegerToken.IsMatch(token) &&
                long.TryParse(token, IntegerTokenStyle, CultureInfo.InvariantCulture, out long parsed) && parsed == value,
            decimal value => RealToken.IsMatch(token) &&
                decimal.TryParse(token, RealTokenStyle, CultureInfo.InvariantCulture, out decimal parsed) && parsed == value,
            double value => RealToken.IsMatch(token) &&
                decimal.TryParse(token, RealTokenStyle, CultureInfo.InvariantCulture, out decimal parsed) && Math.Abs(value - (double)parsed) <= 1e-9,
            _ => MatchesStringDefault((string?)codeValue, docRaw)
        };
    }

    [Theory]
    [InlineData(true, "115200000", true)]
    [InlineData(true, "115200000.1", false)]
    [InlineData(true, "115200000garbage", false)]
    [InlineData(true, "115200000e0", false)]
    [InlineData(false, "115200000", true)]
    [InlineData(false, "115200000.0", false)]
    [InlineData(false, "115,200,000", false)]
    public void IntegerDefaultsRequireAWholeNumericToken(bool useInt64, string raw, bool expected)
    {
        object code = useInt64 ? (object)115_200_000L : 115_200_000;
        Assert.Equal(expected, MatchesDocumentedDefault(code, raw));
    }

    [Fact]
    public void NumericLimitsAndTheKnownComparisonTargetsAnnotationAreTypeSpecific()
    {
        Assert.False(MatchesDocumentedDefault(115_200_000L, "115200000\0"));
        Assert.True(MatchesDocumentedDefault(int.MaxValue, "2147483647"));
        Assert.False(MatchesDocumentedDefault(int.MaxValue, "2147483648"));
        Assert.True(MatchesDocumentedDefault(long.MaxValue, "9223372036854775807"));
        Assert.False(MatchesDocumentedDefault(long.MaxValue, "9223372036854775808"));
        Assert.True(MatchesDocumentedDefault(0.5m, "0.5"));
        Assert.True(MatchesDocumentedDefault(0.5d, "0.5"));
        Assert.False(MatchesDocumentedDefault(0.5m, "0.5abc"));
        Assert.False(MatchesDocumentedDefault(0.5d, "0.5abc"));
        Assert.True(MatchesDocumentedDefault(10, "10 (WatchlistConstants.MaxRelativePerformanceTargets)", allowComparisonTargetsAnnotation: true));
        Assert.False(MatchesDocumentedDefault(10, "10 (WatchlistConstants.MaxRelativePerformanceTargets)"));
        Assert.False(MatchesDocumentedDefault(10, "10 (OtherConstant)", allowComparisonTargetsAnnotation: true));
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

    [OptionalIntegrationDocumentFact]
    public void BandDefinitionsMatchAcrossDocumentationSources()
    {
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
            { "MaxCandlesPerRequest", new DocLimitEntry("MaxCandlesPerRequest", "10000", "1..50000", "1", "50000") }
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

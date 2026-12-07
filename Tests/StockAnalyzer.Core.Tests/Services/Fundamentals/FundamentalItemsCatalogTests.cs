using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Fundamentals;

public sealed class FundamentalItemsCatalogTests
{
    [Fact]
    public void All_MatchesPythonFundamentalsItemsJsonExactly()
    {
        string jsonPath = Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Python", "fundamentals_items.json");
        Assert.True(File.Exists(jsonPath), $"Missing SSoT JSON: {jsonPath}");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        int schemaVersion = doc.RootElement.GetProperty("schemaVersion").GetInt32();
        Assert.Equal(FundamentalItemsCatalog.ExpectedSchemaVersion, schemaVersion);

        var expected = new List<FundamentalItemDefinition>();
        foreach (JsonElement elem in doc.RootElement.GetProperty("items").EnumerateArray())
        {
            string key = elem.GetProperty("key").GetString()!;
            FundamentalItemKind kind = elem.GetProperty("kind").GetString() switch
            {
                "instant" => FundamentalItemKind.Instant,
                "duration" => FundamentalItemKind.Duration,
                string other => throw new InvalidDataException($"Unknown kind '{other}'")
            };
            FundamentalUnitKind unitKind = elem.GetProperty("unitKind").GetString() switch
            {
                "money" => FundamentalUnitKind.Money,
                "shares" => FundamentalUnitKind.Shares,
                "perShare" => FundamentalUnitKind.PerShare,
                string other => throw new InvalidDataException($"Unknown unitKind '{other}'")
            };
            bool nonNegative = elem.GetProperty("nonNegative").GetBoolean();
            bool outflowPositive = elem.GetProperty("outflowPositive").GetBoolean();

            expected.Add(new FundamentalItemDefinition(key, kind, unitKind, nonNegative, outflowPositive));
        }

        Assert.Equal(40, expected.Count);
        Assert.Equal(expected, FundamentalItemsCatalog.All);

        foreach (var item in FundamentalItemsCatalog.All)
        {
            Assert.True(FundamentalItemsCatalog.TryGet(item.Key, out var lookedUp));
            Assert.Equal(item, lookedUp);
            if (item.OutflowPositive)
            {
                Assert.True(item.NonNegative, $"{item.Key}: outflowPositive must imply nonNegative");
            }
        }
    }
}

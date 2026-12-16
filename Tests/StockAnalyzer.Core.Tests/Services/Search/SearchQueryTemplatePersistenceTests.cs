#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Search.Query;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class SearchQueryTemplatePersistenceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "sa_sq_tpl_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void TemplateType_SearchQuery_HasExpectedOrdinal13()
    {
        Assert.Equal(13, (int)TemplateType.SearchQuery);
    }

    [Fact]
    public void EmbeddedRelationPresetCatalog_LoadsSystemPresetsWithValidIds()
    {
        var catalog = new EmbeddedRelationPresetCatalog();
        IReadOnlyList<SearchQueryTemplate> presets = catalog.GetPresets();

        Assert.NotEmpty(presets);
        foreach (SearchQueryTemplate preset in presets)
        {
            Assert.True(preset.IsSystem);
            Assert.Equal(TemplateType.SearchQuery, preset.TemplateType);
            Assert.Equal(SearchQueryTemplate.CurrentSchemaVersion, preset.SchemaVersion);
            Assert.NotNull(preset.PresetId);
            Assert.StartsWith("preset:", preset.PresetId, StringComparison.Ordinal);
            Assert.True(catalog.TryGetByPresetId(preset.PresetId!, out SearchQueryTemplate? lookedUp));
            Assert.Same(preset, lookedUp);
        }
    }

    [Fact]
    public async Task FileReadOnlyTemplateSource_ReadsSearchQueryTemplateAndSupportsConcurrentAtomicReplace()
    {
        string screenerDir = Path.Combine(_tempDir, "Screener");
        string searchQueryDir = Path.Combine(_tempDir, "SearchQuery");
        Directory.CreateDirectory(screenerDir);
        Directory.CreateDirectory(searchQueryDir);

        Guid id = Guid.NewGuid();
        string targetPath = Path.Combine(searchQueryDir, $"{id}.json");
        var options = FileReadOnlyTemplateSource.CreateJsonOptions();

        var initial = new SearchQueryTemplate
        {
            Id = id,
            Name = "Initial Query",
            QuerySyntax = "advanced",
            QueryText = "semiconductor NEAR/10 AI",
            SearchFields = new List<string> { "longBusinessSummary" },
            MatchMode = "All",
            SortBy = "relevance"
        };
        await File.WriteAllTextAsync(targetPath, System.Text.Json.JsonSerializer.Serialize(initial, options));

        var source = new FileReadOnlyTemplateSource(screenerDir, searchQueryDirectory: searchQueryDir);

        // Hold an open FileShare.ReadWrite | FileShare.Delete reader while replacing atomically
        using (var readerStream = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            string tempPath = targetPath + ".tmp." + Guid.NewGuid().ToString("N");
            var updated = new SearchQueryTemplate
            {
                Id = id,
                Name = "Updated Query",
                QuerySyntax = "plain",
                QueryText = "datacenter",
                SearchFields = new List<string> { "shortName", "longBusinessSummary" },
                MatchMode = "All",
                SortBy = "matchCount"
            };
            await File.WriteAllTextAsync(tempPath, System.Text.Json.JsonSerializer.Serialize(updated, options));
            File.Replace(tempPath, targetPath, null);
        }

        SearchQueryTemplate? loaded = await source.GetSearchQueryTemplateAsync(id);
        Assert.NotNull(loaded);
        Assert.Equal("Updated Query", loaded!.Name);
        Assert.Equal("datacenter", loaded.QueryText);

        SearchQueryTemplateListing listing = await source.ListSearchQueryTemplatesAsync();
        Assert.Equal(0, listing.UnreadableFileCount);
        Assert.Single(listing.Templates);
    }
}
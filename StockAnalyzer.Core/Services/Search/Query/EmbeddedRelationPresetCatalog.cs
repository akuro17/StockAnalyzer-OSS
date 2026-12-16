using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Models.Templates;

namespace StockAnalyzer.Core.Services.Search.Query;

public sealed class EmbeddedRelationPresetCatalog : IRelationPresetCatalog
{
    private const string PresetIdPrefix = "preset:";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IReadOnlyList<SearchQueryTemplate> _presets;
    private readonly Dictionary<string, SearchQueryTemplate> _byPresetId;

    public EmbeddedRelationPresetCatalog()
    {
        var loaded = new List<SearchQueryTemplate>();
        var byId = new Dictionary<string, SearchQueryTemplate>(StringComparer.Ordinal);
        Assembly assembly = typeof(EmbeddedRelationPresetCatalog).Assembly;

        foreach (string resourceName in assembly.GetManifestResourceNames()
            .Where(n => n.Contains("SearchQueryPresets", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.Ordinal))
        {
            using Stream? stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                continue;
            }

            List<PresetDto>? dtos = JsonSerializer.Deserialize<List<PresetDto>>(stream, JsonOptions);
            if (dtos is null)
            {
                continue;
            }

            foreach (PresetDto dto in dtos)
            {
                if (string.IsNullOrWhiteSpace(dto.Id) || !dto.Id.StartsWith(PresetIdPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var template = new SearchQueryTemplate
                {
                    Id = CreateDeterministicGuid(dto.Id),
                    PresetId = dto.Id,
                    Name = dto.Name ?? dto.Id,
                    Description = dto.Description,
                    SchemaVersion = dto.SchemaVersion > 0 ? dto.SchemaVersion : SearchQueryTemplate.CurrentSchemaVersion,
                    IsSystem = true,
                    IsFavorite = dto.IsFavorite,
                    QuerySyntax = string.IsNullOrWhiteSpace(dto.QuerySyntax) ? "plain" : dto.QuerySyntax,
                    QueryText = dto.QueryText ?? string.Empty,
                    SearchFields = dto.SearchFields ?? new List<string>(),
                    MatchMode = string.IsNullOrWhiteSpace(dto.MatchMode) ? "All" : dto.MatchMode,
                    SortBy = string.IsNullOrWhiteSpace(dto.SortBy) ? "matchCount" : dto.SortBy,
                    RelationFilter = dto.RelationFilter,
                    TagFilter = dto.TagFilter
                };

                if (byId.TryAdd(dto.Id, template))
                {
                    loaded.Add(template);
                }
            }
        }

        _presets = loaded.AsReadOnly();
        _byPresetId = byId;
    }

    public IReadOnlyList<SearchQueryTemplate> GetPresets() => _presets;

    public bool TryGetByPresetId(string presetId, out SearchQueryTemplate? template)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            template = null;
            return false;
        }

        return _byPresetId.TryGetValue(presetId, out template);
    }

    private static Guid CreateDeterministicGuid(string presetId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("StockAnalyzer.SearchQueryPreset:" + presetId));
        byte[] guidBytes = new byte[16];
        Array.Copy(hash, 0, guidBytes, 0, 16);
        return new Guid(guidBytes);
    }

    private sealed class PresetDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public int SchemaVersion { get; set; } = 1;
        public bool IsFavorite { get; set; }
        public string? QuerySyntax { get; set; }
        public string? QueryText { get; set; }
        public List<string>? SearchFields { get; set; }
        public string? MatchMode { get; set; }
        public string? SortBy { get; set; }
        public string? RelationFilter { get; set; }
        public string? TagFilter { get; set; }
    }
}
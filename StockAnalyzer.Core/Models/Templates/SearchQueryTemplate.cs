using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Models.Templates;

public sealed class SearchQueryExecutionCoverage
{
    public DateTime ExecutedAtUtc { get; set; }

    public int UniverseCount { get; set; }

    public int MatchedCount { get; set; }

    public DateTime? IndexBuiltAtUtc { get; set; }
}

public sealed class SearchQueryTemplate : TemplateBase
{
    public const int CurrentSchemaVersion = 1;

    public override TemplateType TemplateType => TemplateType.SearchQuery;

    public string QuerySyntax { get; set; } = "plain";

    public string QueryText { get; set; } = string.Empty;

    public List<string> SearchFields { get; set; } = new();

    public string MatchMode { get; set; } = "All";

    public string SortBy { get; set; } = "matchCount";

    public string? RelationFilter { get; set; }

    public string? TagFilter { get; set; }

    public SearchQueryExecutionCoverage? LastExecutionCoverage { get; set; }

    [JsonIgnore]
    public string? PresetId { get; set; }
}
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Indexing;

/// <summary>Human-maintenance import: empty input requires both explicit acknowledgements.</summary>
/// <param name="InputFormat">Exactly csv or jsonl; null selects CSV only for a .csv extension.</param>
public sealed record KnowledgeSafeImportRequest(
    string SearchDirectory,
    string Kind,
    string? InputPath,
    KnowledgeLayerScope Layer = KnowledgeLayerScope.Base,
    bool SeedCompanyMaster = false,
    int MinRows = 1,
    bool DryRun = false,
    bool AllowEmptyReplacement = false,
    string? InputFormat = null)
{
    public const string CsvFormat = "csv";
    public const string JsonlFormat = "jsonl";
}

/// <summary>Safe import result. A retained backup is reported by basename, never by full path.</summary>
public sealed class KnowledgeSafeImportResult
{
    private readonly KnowledgeImportResult _result;

    internal KnowledgeSafeImportResult(KnowledgeImportResult result) => _result = result;

    public bool IsSuccess => _result.IsSuccess;
    public string? ErrorMessage => _result.ErrorMessage;
    public IReadOnlyDictionary<string, int> ImportedRowCounts => _result.ImportedRowCounts;
    public bool DryRun => _result.DryRun;
    public bool IsBusy => _result.IsBusy;
    public string? BackupFileName { get; internal init; }
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

public sealed record StructuredTagQueryRequest(
    string? CanonicalSymbol = null,
    StructuredTagAxis? Axis = null,
    IReadOnlyCollection<string>? TagIds = null,
    sbyte? SensitivitySign = null,
    decimal? MinConfidence = null,
    DateOnly? AsOf = null,
    KnowledgeQueryLayerScope LayerScope = KnowledgeQueryLayerScope.Effective);

public sealed record StructuredTagQueryResult(
    KnowledgeStoreStatus StoreStatus,
    IReadOnlyList<StructuredTagRecord> Items);

public interface IStructuredTagQueryService
{
    Task<StructuredTagQueryResult> QueryAsync(StructuredTagQueryRequest request, CancellationToken cancellationToken = default);
}
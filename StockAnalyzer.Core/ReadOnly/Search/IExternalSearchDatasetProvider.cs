using System;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.ReadOnly.Search;

public enum ExternalDatasetLookupStatus
{
    Ok,
    NoStore,
    DataSourceUnreadable,
    NoDataAsOf,
    UnknownDatasetOrField
}

public enum ExternalDatasetValueKind
{
    None,
    Decimal,
    Bool,
    String,
    Date
}

public readonly record struct ExternalSearchDatasetLookupRequest(
    string DatasetName,
    string FieldName,
    string CanonicalSymbol,
    DateOnly AsOf);

public readonly record struct ExternalSearchDatasetLookupResult(
    ExternalDatasetLookupStatus Status,
    ExternalDatasetValueKind Kind,
    decimal? NumericValue = null,
    string? UnitOrCurrency = null,
    bool? BoolValue = null,
    string? TextValue = null,
    DateOnly? EffectiveAsOf = null);

/// <summary>
/// Loosely coupled read-only contract for DSL Phase B ext.&lt;dataset&gt;.* integration.
/// Zero dependency on DSL internal types.
/// </summary>
public interface IExternalSearchDatasetProvider
{
    ValueTask<ExternalSearchDatasetLookupResult> TryGetValueAsync(
        in ExternalSearchDatasetLookupRequest request,
        CancellationToken cancellationToken = default);
}
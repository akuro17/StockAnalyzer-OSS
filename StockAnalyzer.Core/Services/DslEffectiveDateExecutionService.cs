using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.ReadOnly.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.Services.UserSeries;

namespace StockAnalyzer.Core.Services;

public sealed partial class DslExecutionService
{
    public async Task<DslEffectiveDateExecutionResult> EvaluateWithEffectiveDateAsync(
        DslEffectiveDateExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request.Calculator);
        ArgumentNullException.ThrowIfNull(request.Bindings);
        cancellationToken.ThrowIfCancellationRequested();

        if (request.Purpose != DslEffectiveDatePurpose.StandaloneWorkbench)
        {
            throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.HistoricalUseNotSupported,
                DslEffectiveDateBindingMetadata.AvailabilityCaveat);
        }

        if (request.Bindings.Count == 0)
        {
            var unchanged = await EvaluateBatchAsync(request.Calculator, cancellationToken).ConfigureAwait(false);
            return new(unchanged, Array.Empty<DslEffectiveDateBindingMetadata>());
        }

        CalculatorLimits limits = ResolveEffectiveLimits(request.Calculator);
        PreparedBinding[] bindings = PrepareEffectiveDateBindings(request, limits, cancellationToken);
        if (_externalDatasetProvider is null || _registeredTickerSource is null)
        {
            throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.NoStore,
                "Effective-Date PIT sources are not configured for this local execution service.");
        }

        HashSet<string> registered = await ReadRegisteredExternalTickersAsync(cancellationToken).ConfigureAwait(false);
        foreach (PreparedBinding binding in bindings)
        {
            if (!registered.Contains(binding.Lookup.CanonicalSymbol))
            {
                throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.UnregisteredSymbol,
                    $"'{binding.Lookup.CanonicalSymbol}' is not a registered ticker.", binding.Name);
            }
        }

        var scalars = new Dictionary<string, decimal>(request.Calculator.ScalarVariables, StringComparer.Ordinal);
        var metadata = new DslEffectiveDateBindingMetadata[bindings.Length];
        var cache = new Dictionary<ExternalSearchDatasetLookupRequest, ExternalSearchDatasetLookupResult>();
        for (int i = 0; i < bindings.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreparedBinding binding = bindings[i];
            if (!cache.TryGetValue(binding.Lookup, out ExternalSearchDatasetLookupResult value))
            {
                value = await FetchEffectiveDateValueAsync(binding, registered, cancellationToken).ConfigureAwait(false);
                cache.Add(binding.Lookup, value);
            }

            // FetchEffectiveDateValueAsync accepts only a verified decimal and unit.
            decimal number = value.NumericValue!.Value;
            scalars.Add(binding.Name, number);
            metadata[i] = new DslEffectiveDateBindingMetadata(binding.Name, binding.Lookup.DatasetName,
                binding.Lookup.FieldName, binding.Lookup.CanonicalSymbol, number, value.UnitOrCurrency!,
                binding.Lookup.AsOf, value.EffectiveAsOf);
        }

        DslExecutionResult result = await EvaluateBatchAsync(
            request.Calculator with { ScalarVariables = scalars, OverrideLimits = limits }, cancellationToken).ConfigureAwait(false);
        return new(result, new ReadOnlyCollection<DslEffectiveDateBindingMetadata>(metadata));
    }

    private static PreparedBinding[] PrepareEffectiveDateBindings(
        DslEffectiveDateExecutionRequest request,
        CalculatorLimits effectiveLimits,
        CancellationToken cancellationToken)
    {
        DslExecutionRequest calculator = request.Calculator;
        if (request.MaxCalculatorVariables is < 1 or > CalculatorLimits.MaxAllowedInputVariables)
        {
            throw Invalid($"MaxCalculatorVariables must be within [1, {CalculatorLimits.MaxAllowedInputVariables}].");
        }

        long inputVariables = (long)calculator.ScalarVariables.Count + (calculator.ArrayVariables?.Count ?? 0)
            + (calculator.SymbolBindings?.Count ?? 0) + request.Bindings.Count;
        if (inputVariables > request.MaxCalculatorVariables)
        {
            throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.LimitExceeded,
                $"Combined input variables ({inputVariables}) exceed {request.MaxCalculatorVariables}.");
        }

        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in calculator.ScalarVariables.Keys)
        {
            AdmitIdentifier(name, identifiers);
        }

        if (calculator.ArrayVariables is not null)
        {
            foreach (var (name, values) in calculator.ArrayVariables)
            {
                AdmitIdentifier(name, identifiers);
                if (values is null || values.Count > effectiveLimits.MaxArrayLength)
                {
                    throw Invalid("Array variable is absent or exceeds the active array length.", name);
                }
            }
        }

        if (calculator.SymbolBindings is not null)
        {
            foreach (DslSymbolSeriesBinding binding in calculator.SymbolBindings)
            {
                if (binding is null)
                {
                    throw Invalid("A candle series binding is absent.");
                }

                AdmitIdentifier(binding.VariableName, identifiers);
                if (string.IsNullOrWhiteSpace(binding.Symbol) || binding.BarCount < 1
                    || binding.BarCount > effectiveLimits.MaxArrayLength || !Enum.IsDefined(binding.Field))
                {
                    throw Invalid("Invalid candle series binding.", binding.VariableName);
                }
            }
        }

        foreach (ExpressionCalculator.CalculatorBatchItem item in calculator.Expressions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item is null)
            {
                throw Invalid("A declared expression is absent.");
            }

            AdmitIdentifier(item.Name, identifiers);
        }

        var prepared = new PreparedBinding[request.Bindings.Count];
        for (int i = 0; i < prepared.Length; i++)
        {
            DslEffectiveDateScalarBinding binding = request.Bindings[i]
                ?? throw Invalid("An Effective-Date PIT binding is absent.");
            AdmitIdentifier(binding.VariableName, identifiers);
            if (!TryCanonicalExternalTicker(binding.Lookup.CanonicalSymbol, out string canonical))
            {
                throw Invalid("A binding requires a valid nonsynthetic ticker.", binding.VariableName);
            }

            if (!KnowledgeExternalDatasetProvider.TryDescribeField(binding.Lookup.DatasetName, binding.Lookup.FieldName, out var field))
            {
                throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.UnknownDatasetOrField,
                    "This dataset or field is not registered for Effective-Date PIT binding.", binding.VariableName);
            }

            if (field.UnitName is null)
            {
                throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.NonDecimalValue,
                    "Only decimal scalars can be bound; Boolean values are not converted to numbers.", binding.VariableName);
            }

            prepared[i] = new(binding.VariableName, binding.Lookup with { CanonicalSymbol = canonical }, field);
        }

        return prepared;
    }

    private static void AdmitIdentifier(string name, HashSet<string> identifiers)
    {
        if (!ExpressionCalculator.TryValidateDeclaredIdentifier(name, allowFunctionNameVariables: false, out var error))
        {
            throw Invalid($"Invalid declared calculator identifier: {error}.", name);
        }

        if (!identifiers.Add(name))
        {
            throw Invalid("Duplicate name among calculator variables or declared expressions.", name);
        }
    }

    private async Task<HashSet<string>> ReadRegisteredExternalTickersAsync(CancellationToken cancellationToken)
    {
        var registered = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (string raw in await _registeredTickerSource!.GetVerifiedRegisteredTickersAsync(cancellationToken).ConfigureAwait(false))
            {
                if (TryCanonicalExternalTicker(raw, out string canonical))
                {
                    registered.Add(canonical);
                }
            }
        }
        catch (DataUnavailableException)
        {
            throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.DataSourceUnreadable,
                "The registered ticker universe could not be read.");
        }

        return registered;
    }

    private async ValueTask<ExternalSearchDatasetLookupResult> FetchEffectiveDateValueAsync(
        PreparedBinding binding,
        IReadOnlySet<string> registeredSymbols,
        CancellationToken cancellationToken)
    {
        ExternalSearchDatasetLookupResult lookup;
        try
        {
            lookup = _externalDatasetProvider is KnowledgeExternalDatasetProvider knowledge
                ? await knowledge.TryGetValueWithRegistrationAsync(binding.Lookup, registeredSymbols, cancellationToken).ConfigureAwait(false)
                : await _externalDatasetProvider!.TryGetValueAsync(binding.Lookup, cancellationToken).ConfigureAwait(false);
        }
        catch (KnowledgeSnapshotLimitException)
        {
            throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.LimitExceeded,
                "The dataset lookup exceeded the knowledge admission limit.", binding.Name);
        }
        catch (DataUnavailableException)
        {
            throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.DataSourceUnreadable,
                "The dataset could not be read.", binding.Name);
        }

        if (lookup.Status != ExternalDatasetLookupStatus.Ok)
        {
            DslEffectiveDateBindingError code = lookup.Status switch
            {
                ExternalDatasetLookupStatus.NoStore => DslEffectiveDateBindingError.NoStore,
                ExternalDatasetLookupStatus.NoDataAsOf => DslEffectiveDateBindingError.NoDataAsOf,
                ExternalDatasetLookupStatus.DataSourceUnreadable => DslEffectiveDateBindingError.DataSourceUnreadable,
                ExternalDatasetLookupStatus.UnknownDatasetOrField => DslEffectiveDateBindingError.UnknownDatasetOrField,
                _ => DslEffectiveDateBindingError.InvalidSourceEvidence,
            };
            throw new DslEffectiveDateBindingException(code, $"Dataset lookup returned {lookup.Status}.", binding.Name);
        }

        if (lookup.Kind != ExternalDatasetValueKind.Decimal)
        {
            throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.NonDecimalValue,
                "Only decimal scalar evidence may be bound.", binding.Name);
        }

        if (lookup.NumericValue is not { } number || lookup.BoolValue.HasValue || lookup.TextValue is not null
            || !string.Equals(lookup.UnitOrCurrency, binding.Field.UnitName, StringComparison.Ordinal)
            || !IsValidScalarUnit(number, binding.Field.UnitName!)
            || (lookup.EffectiveAsOf is { } selected ? selected > binding.Lookup.AsOf
                : binding.Field.Operation != KnowledgeExternalDatasetProvider.FieldOperation.RelationCount || number != 0m))
        {
            throw new DslEffectiveDateBindingException(DslEffectiveDateBindingError.InvalidSourceEvidence,
                "Dataset evidence has an invalid numeric unit, value, or effective date.", binding.Name);
        }

        return lookup;
    }

    private static bool IsValidScalarUnit(decimal value, string unit) => unit switch
    {
        "ratio" => value is >= 0m and <= 1m,
        "count" => value >= 0m && decimal.Truncate(value) == value,
        "sign" => value is -1m or 0m or 1m,
        "jpy" or "usd" => true,
        _ => false,
    };

    private static bool TryCanonicalExternalTicker(string? raw, out string canonical) =>
        TickerSymbol.TryCanonicalizeNonSynthetic(raw, out canonical)
        && !canonical.StartsWith(UserSeriesSymbolPolicy.ReservedPrefix, StringComparison.Ordinal);

    private static DslEffectiveDateBindingException Invalid(string message, string? variable = null) =>
        new(DslEffectiveDateBindingError.InvalidArgument, message, variable);

    private readonly record struct PreparedBinding(
        string Name,
        ExternalSearchDatasetLookupRequest Lookup,
        KnowledgeExternalDatasetProvider.FieldSelector Field);
}

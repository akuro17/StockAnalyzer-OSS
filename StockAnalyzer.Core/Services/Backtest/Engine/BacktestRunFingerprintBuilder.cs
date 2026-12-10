using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Serialization;

namespace StockAnalyzer.Core.Services.Backtest.Engine;

/// <summary>
/// Builds the versioned canonical <see cref="BacktestRunFingerprint"/> (owner decision G5, A1 (Run fingerprint)):
/// <c>H = SHA256(Encode(domain tag, schema version, execution-semantics version, frozen input, frozen configuration, strategy manifest,
/// ordered full output, run status, diagnostic))</c>. Two steps so the identity of the INPUT is frozen before the run: <see cref="Freeze"/> copies
/// everything the run will read (bars, the foreign-frame map, configuration, the strategy's own settings) into bytes, and <see cref="Seal"/> adds the
/// output once it exists. The hash fields themselves are excluded; the legacy <c>ReproducibilityHash</c> is untouched.
/// The two hashes answer different questions: the fingerprint identifies the run INCLUDING how its configuration is represented (a legacy list and its
/// migrated tree have different strategy-manifest layouts, so the fingerprint differs), whereas <c>ReproducibilityHash</c> identifies the logical result
/// (a migrated legacy configuration reproduces the same result and therefore keeps its <c>ReproducibilityHash</c>).
/// Enums are encoded as their int value, except the catalog enums <see cref="IndicatorType"/> and <see cref="PriceType"/> (extended in the middle over
/// time), which are encoded by name.
/// </summary>
public sealed class BacktestRunFingerprintBuilder
{
    /// <summary>
    /// Version of the canonical byte layout below; bump on any layout change.
    /// 1 = the original layout (ten configuration properties). 2 = 1 plus ExecutionModel and the nine mode/limit properties added by TASK-BT-01..06,
    /// so every <see cref="BacktestConfiguration"/> property is encoded.
    /// </summary>
    public const int SchemaVersion = 2;

    /// <summary>Version of the strategy-manifest layout of the supported strategies.</summary>
    private const int StrategyManifestVersion = 2;

    /// <summary>Strategy-manifest layout of a condition-tree strategy (six roots in canonical order, then the risk block).</summary>
    private const int ConditionTreeManifestVersion = 3;

    /// <summary>Manifest layout for a list-based condition strategy when at least one side uses non-default alignment (<see cref="BacktestOffsetUnit"/>).</summary>
    private const int ConditionListAlignmentManifestVersion = 4;

    /// <summary>Manifest layout for a condition-tree strategy when at least one side uses non-default alignment (<see cref="BacktestOffsetUnit"/>).</summary>
    private const int ConditionTreeAlignmentManifestVersion = 5;

    /// <summary>Manifest layout for <see cref="NoOpBacktestStrategy"/> when at least one request uses non-default period offset or closure rule.</summary>
    private const int NoOpAlignmentManifestVersion = 3;

    private const string DomainTag = "StockAnalyzer.Core.Backtest.RunFingerprint";
    private const string YFinanceApproximateDomainTag = "StockAnalyzer.Core.Backtest.YFinanceApproximate.RunFingerprint";
    private const string ConditionBasedStrategyType = "ConditionBased";
    private const string NoOpStrategyType = "NoOp";

    private static readonly JsonSerializerOptions ParameterJsonOptions = new() { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };

    private readonly byte[]? _frozenPrefix;
    private readonly string? _unavailableReason;
    private readonly byte[] _frozenConfiguration;
    private readonly string _strategyName;
    private readonly ExecutionModel _executionModel;

    private BacktestRunFingerprintBuilder(byte[]? frozenPrefix, string? unavailableReason, byte[] frozenConfiguration, string strategyName, ExecutionModel executionModel)
    {
        _frozenPrefix = frozenPrefix;
        _unavailableReason = unavailableReason;
        _frozenConfiguration = frozenConfiguration;
        _strategyName = strategyName;
        _executionModel = executionModel;
    }

    /// <summary>
    /// Freezes the identity of the input, configuration and strategy by encoding them NOW. A strategy that is not a built-in with a known manifest
    /// (<see cref="ConditionBasedBacktestStrategy"/>, <see cref="NoOpBacktestStrategy"/>) cannot state its settings, so the result is an unavailable
    /// fingerprint with an explicit reason - its <see cref="IBacktestStrategy.Name"/> is never substituted and called complete.
    /// </summary>
    public static BacktestRunFingerprintBuilder Freeze(BacktestInput input, BacktestConfiguration configuration, IBacktestStrategy strategy)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(strategy);

        using var writer = new CanonicalWriter();
        writer.String(configuration.ExecutionModel == ExecutionModel.YFinanceApproximate
            ? YFinanceApproximateDomainTag
            : DomainTag);
        writer.Int32(SchemaVersion);
        writer.Int32(BacktestExecutionSemantics.Version);
        WriteInput(writer, input);
        WriteConfiguration(writer, configuration);

        // Kept beside the prefix so Seal can prove that a result was produced under this exact configuration and strategy.
        byte[] frozenConfiguration = EncodeConfiguration(configuration);
        string strategyName = strategy.Name;

        try
        {
            if (!TryWriteStrategyManifest(writer, strategy, out string? reason))
            {
                return new BacktestRunFingerprintBuilder(null, reason, frozenConfiguration, strategyName, configuration.ExecutionModel);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or JsonException)
        {
            return new BacktestRunFingerprintBuilder(null, $"the strategy manifest contains a value that has no canonical encoding: {ex.Message}", frozenConfiguration, strategyName, configuration.ExecutionModel);
        }

        return new BacktestRunFingerprintBuilder(writer.ToArray(), null, frozenConfiguration, strategyName, configuration.ExecutionModel);
    }

    /// <summary>
    /// Adds the full ordered output, status and diagnostic to the frozen identity and hashes the whole preimage.
    /// Throws <see cref="ArgumentException"/> when <paramref name="result"/> was not produced under the frozen configuration and strategy.
    /// </summary>
    public BacktestRunFingerprint Seal(BacktestResult result, BacktestRunDiagnostic? diagnostic = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        EnsureResultBelongsToFrozenRun(result);
        if (_frozenPrefix is not { } prefix)
        {
            // Invariant: a builder without a frozen prefix always carries the reason it is unavailable.
            return BacktestRunFingerprint.Unavailable(_unavailableReason ?? throw new InvalidOperationException("An unavailable fingerprint builder must state its reason."));
        }

        byte[] hash = SHA256.HashData(Encode(prefix, result, diagnostic));
        return new BacktestRunFingerprint(ImmutableArray.Create(hash), SchemaVersion, BacktestExecutionSemantics.Version);
    }

    /// <summary>The exact bytes that are hashed (tests compare preimages, not only digests). Null when the fingerprint is unavailable.</summary>
    internal byte[]? EncodePreimage(BacktestResult result, BacktestRunDiagnostic? diagnostic)
    {
        ArgumentNullException.ThrowIfNull(result);
        EnsureResultBelongsToFrozenRun(result);
        return _frozenPrefix is { } prefix ? Encode(prefix, result, diagnostic) : null;
    }

    /// <summary>
    /// The frozen input is committed before the run, so a result of another run must not be able to borrow it. The configuration is compared by its canonical
    /// bytes (an equal copy is accepted); the strategy by name. The zero-bar path (<see cref="BacktestResult.CreateEmpty"/>) records no strategy name, so
    /// there an empty name is the only accepted alternative.
    /// </summary>
    private void EnsureResultBelongsToFrozenRun(BacktestResult result)
    {
        if (result.Configuration.ExecutionModel != _executionModel)
        {
            throw new ArgumentException("The result execution model differs from the frozen run.", nameof(result));
        }
        if (!EncodeConfiguration(result.Configuration).AsSpan().SequenceEqual(_frozenConfiguration))
        {
            throw new ArgumentException("The result was produced under a different configuration than the one that was frozen.", nameof(result));
        }

        bool sameStrategy = string.Equals(result.StrategyName, _strategyName, StringComparison.Ordinal)
            || (result.IsInsufficientData && result.StrategyName.Length == 0);
        if (!sameStrategy)
        {
            throw new ArgumentException($"The result was produced by strategy '{result.StrategyName}', not by the frozen strategy '{_strategyName}'.", nameof(result));
        }
    }

    private static byte[] EncodeConfiguration(BacktestConfiguration configuration)
    {
        using var writer = new CanonicalWriter();
        WriteConfiguration(writer, configuration);
        return writer.ToArray();
    }

    private static byte[] Encode(byte[] prefix, BacktestResult result, BacktestRunDiagnostic? diagnostic)
    {
        using var writer = new CanonicalWriter();
        writer.Bytes(prefix);
        WriteOutput(writer, result, diagnostic);
        return writer.ToArray();
    }

    private static void WriteInput(CanonicalWriter writer, BacktestInput input)
    {
        writer.String(input.Symbol);
        writer.Enum(input.Frame);
        writer.Int32(input.DataVersion);
        writer.Timestamp(input.EvaluationStartUtc);
        writer.Timestamp(input.EvaluationEndUtc);
        writer.Int32(input.HistoryStartIndex);
        writer.Int32(input.TradingStartIndex);
        WriteBars(writer, input.Bars);
        WriteAdditionalTimeframeBars(writer, input.AdditionalTimeframeBars);

        // Appended only when present, so the preimage of a run without a comparison symbol is what it was before this section existed.
        if (input.ComparisonData is { } comparisonData)
        {
            WriteComparisonData(writer, comparisonData);
        }
    }

    private static void WriteAdditionalTimeframeBars(
        CanonicalWriter writer,
        ImmutableDictionary<TimeFrame, ImmutableArray<CandleData>>? additionalTimeframeBars)
    {
        if (additionalTimeframeBars is null)
        {
            writer.Bool(false);
            return;
        }

        writer.Bool(true);
        KeyValuePair<TimeFrame, ImmutableArray<CandleData>>[] frames = additionalTimeframeBars.OrderBy(pair => (int)pair.Key).ToArray();
        writer.Count(frames.Length);
        foreach (KeyValuePair<TimeFrame, ImmutableArray<CandleData>> frame in frames)
        {
            writer.Enum(frame.Key);
            WriteBars(writer, frame.Value);
        }
    }

    private static void WriteComparisonData(CanonicalWriter writer, BacktestComparisonData comparisonData)
    {
        writer.String("ComparisonData/1");
        writer.Int32(comparisonData.MaxGapBars);
        KeyValuePair<string, ImmutableArray<CandleData>>[] symbols = comparisonData.BarsBySymbol.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        writer.Count(symbols.Length);
        foreach (KeyValuePair<string, ImmutableArray<CandleData>> symbol in symbols)
        {
            writer.String(symbol.Key);
            WriteBars(writer, symbol.Value);
        }
    }

    private static void WriteBars(CanonicalWriter writer, ImmutableArray<CandleData> bars)
    {
        writer.Count(bars.Length);
        foreach (CandleData bar in bars)
        {
            writer.Timestamp(bar.Timestamp);
            writer.Decimal(bar.Open);
            writer.Decimal(bar.High);
            writer.Decimal(bar.Low);
            writer.Decimal(bar.Close);
            writer.Int64(bar.Volume);
        }
    }

    private static void WriteConfiguration(CanonicalWriter writer, BacktestConfiguration configuration)
    {
        writer.Decimal(configuration.InitialCapital);
        writer.Decimal(configuration.CommissionFlat);
        writer.Decimal(configuration.CommissionPerUnit);
        writer.Decimal(configuration.SlippageRatio);
        writer.Int32(configuration.TradingDaysPerYear);
        writer.Enum(configuration.SizingModel);
        writer.Decimal(configuration.SizingParameter);
        writer.Decimal(configuration.InitialMarginRatio);
        writer.Decimal(configuration.MaintenanceMarginRatio);
        writer.Decimal(configuration.LiquidationPenaltyRatio);
        writer.Enum(configuration.ExecutionModel);
        writer.Decimal(configuration.ShortBorrowAnnualRate);
        writer.Enum(configuration.BorrowFeeBasisMode);
        writer.Enum(configuration.VolumeConstraintMode);
        writer.NullableDecimal(configuration.MaxVolumeParticipationRatio);
        writer.Enum(configuration.CorporateActionHandlingMode);
        writer.Enum(configuration.PricePathConflictMode);
        writer.Enum(configuration.MarginLiquidationDeficitMode);
        writer.Enum(configuration.PriceLimitFillMode);
        writer.Enum(configuration.IntrabarPathMode);
    }

    private static bool TryWriteStrategyManifest(CanonicalWriter writer, IBacktestStrategy strategy, out string? unavailableReason)
    {
        unavailableReason = null;
        switch (strategy)
        {
            case ConditionBasedBacktestStrategy { Tree: { } tree } treeBased:
                // A tree-built strategy has its own manifest layout (version 3, or 5 when any side carries non-default alignment); the legacy layout is unchanged byte for byte.
                bool treeHasAlignment = HasNonDefaultAlignment(tree);
                writer.String(ConditionBasedStrategyType);
                writer.Int32(treeHasAlignment ? ConditionTreeAlignmentManifestVersion : ConditionTreeManifestVersion);
                writer.Count(BacktestConditionTree.CanonicalRoots.Length);
                foreach ((BacktestConditionSection section, TradeSide side) in BacktestConditionTree.CanonicalRoots)
                {
                    WriteConditionNode(writer, tree.Root(section, side), treeHasAlignment);
                }
                WriteRiskManagement(writer, treeBased.RiskManagement);
                return true;

            case ConditionBasedBacktestStrategy conditionBased:
                bool listHasAlignment = HasNonDefaultAlignment(conditionBased.Entries);
                writer.String(ConditionBasedStrategyType);
                writer.Int32(listHasAlignment ? ConditionListAlignmentManifestVersion : StrategyManifestVersion);
                writer.Count(conditionBased.Entries.Count);
                foreach (BacktestConditionEntry entry in conditionBased.Entries)
                {
                    WriteConditionEntry(writer, entry, listHasAlignment);
                }
                WriteRiskManagement(writer, conditionBased.RiskManagement);
                return true;

            case NoOpBacktestStrategy noOp:
                // The requested indicators are the whole of its configuration; read as data, never through the strategy call the engine makes once per run.
                IReadOnlyList<StrategyIndicatorRequest> requests = noOp.RequiredIndicators;
                bool noOpHasAlignment = HasNonDefaultAlignment(requests);
                writer.String(NoOpStrategyType);
                writer.Int32(noOpHasAlignment ? NoOpAlignmentManifestVersion : StrategyManifestVersion);
                writer.Count(requests.Count);
                foreach (StrategyIndicatorRequest request in requests)
                {
                    writer.String(request.Key);
                    writer.String(request.Type.ToString());
                    WriteParameters(writer, request.Parameters);
                    writer.NullableEnum(request.Frame);
                    writer.String(request.OutputName);
                    writer.String(request.PriceSource?.ToString());
                    writer.Bool(request.StrictOutputName);
                    if (noOpHasAlignment)
                    {
                        writer.Int32(request.ForeignPeriodOffset);
                        writer.Enum(request.ClosureRule);
                    }
                }
                return true;

            default:
                unavailableReason = $"strategy type '{strategy.GetType().FullName}' does not provide a stable manifest of its settings, so a complete fingerprint is not possible";
                return false;
        }
    }

    private static void WriteRiskManagement(CanonicalWriter writer, BacktestRiskManagementSettings? riskManagement)
    {
        writer.Bool(riskManagement is not null);
        if (riskManagement is { } risk)
        {
            writer.NullableDecimal(risk.StopLossPercent);
            writer.NullableDecimal(risk.TakeProfitPercent);
            WriteDynamicExits(writer, risk.DynamicExits);
        }
    }

    private static void WriteDynamicExits(CanonicalWriter writer, DynamicExitConfiguration? dynamicExits)
    {
        if (dynamicExits is not { IsEnabled: true }) return;

        writer.Bool(true);
        writer.NullableInt32(dynamicExits.MaxHoldingBars);
        if (dynamicExits.AtrStop is { } atrStop)
        {
            writer.Bool(true);
            writer.Int32(atrStop.Period);
            writer.Decimal(atrStop.Multiple);
        }
        else
        {
            writer.Bool(false);
        }

        if (dynamicExits.AtrTarget is { } atrTarget)
        {
            writer.Bool(true);
            writer.Int32(atrTarget.Period);
            writer.Decimal(atrTarget.Multiple);
        }
        else
        {
            writer.Bool(false);
        }

        if (dynamicExits.TrailingStop is { } trailing)
        {
            writer.Bool(true);
            writer.Enum(trailing.Mode);
            writer.NullableInt32(trailing.Period);
            writer.NullableDecimal(trailing.Multiple);
            writer.NullableDecimal(trailing.Ratio);
        }
        else
        {
            writer.Bool(false);
        }
    }

    /// <summary>Scans every root, group, leaf, and non-null Left/Right side that the tree manifest encodes (matches <see cref="WriteConditionNode"/>).</summary>
    private static bool HasNonDefaultAlignment(BacktestConditionTree tree)
    {
        foreach ((BacktestConditionSection section, TradeSide side) in BacktestConditionTree.CanonicalRoots)
        {
            if (HasNonDefaultAlignment(tree.Root(section, side)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasNonDefaultAlignment(IBacktestConditionNode node)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (node is BacktestConditionGroup group)
        {
            for (int i = 0; i < group.Children.Length; i++)
            {
                if (HasNonDefaultAlignment(group.Children[i]))
                {
                    return true;
                }
            }
            return false;
        }

        return HasNonDefaultAlignment(((BacktestConditionLeaf)node).Comparison);
    }

    private static bool HasNonDefaultAlignment(IReadOnlyList<BacktestConditionEntry> entries)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            if (HasNonDefaultAlignment(entries[i]))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasNonDefaultAlignment(BacktestConditionEntry entry)
        => HasNonDefaultAlignment(entry.Left) || (entry.Right is not null && HasNonDefaultAlignment(entry.Right));

    private static bool HasNonDefaultAlignment(BacktestConditionSide side)
        => side.OffsetUnit != BacktestOffsetUnit.BaseBar;

    private static bool HasNonDefaultAlignment(IReadOnlyList<StrategyIndicatorRequest> requests)
    {
        for (int i = 0; i < requests.Count; i++)
        {
            StrategyIndicatorRequest request = requests[i];
            if (request.ForeignPeriodOffset != 0 || request.ClosureRule != HigherTimeframeClosureRule.StrictNextPeriodStart)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Pre-order node encoding: a group flag, then a group's operator, child count and children, or a leaf's comparison. A leaf never writes Role/Position/LogicalOperator (its location and parent define them).</summary>
    private static void WriteConditionNode(CanonicalWriter writer, IBacktestConditionNode node, bool includeAlignment)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (node is BacktestConditionGroup group)
        {
            writer.Bool(true);
            writer.Enum(group.Operator);
            writer.Count(group.Children.Length);
            for (int i = 0; i < group.Children.Length; i++)
            {
                WriteConditionNode(writer, group.Children[i], includeAlignment);
            }
            return;
        }

        BacktestConditionEntry comparison = ((BacktestConditionLeaf)node).Comparison;
        writer.Bool(false);
        WriteConditionSide(writer, comparison.Left, includeAlignment);
        writer.Enum(comparison.Operator);
        writer.Enum(comparison.TargetMode);
        writer.Decimal(comparison.RightNumericValue);
        writer.Bool(comparison.Right is not null);
        if (comparison.Right is not null) WriteConditionSide(writer, comparison.Right, includeAlignment);
    }

    private static void WriteConditionEntry(CanonicalWriter writer, BacktestConditionEntry entry, bool includeAlignment)
    {
        WriteConditionSide(writer, entry.Left, includeAlignment);
        writer.Enum(entry.Operator);
        writer.Enum(entry.TargetMode);
        writer.Decimal(entry.RightNumericValue);
        writer.Bool(entry.Right is not null);
        if (entry.Right is not null) WriteConditionSide(writer, entry.Right, includeAlignment);
        writer.Enum(entry.LogicalOperator);
        writer.Enum(entry.Role);
        writer.Enum(entry.Position);
    }

    private static void WriteConditionSide(CanonicalWriter writer, BacktestConditionSide side, bool includeAlignment)
    {
        writer.String(side.IndicatorType.ToString());
        WriteParameters(writer, side.Parameters);
        writer.String(side.OutputName);
        writer.Int32(side.Offset);
        writer.NullableEnum(side.Frame);
        writer.String(side.PriceSource?.ToString());
        if (includeAlignment)
        {
            writer.Enum(side.OffsetUnit);
        }
    }

    /// <summary>Concrete parameter values with an explicit type discriminator ("$type"), properties in ordinal order so the bytes do not depend on declaration order.</summary>
    private static void WriteParameters(CanonicalWriter writer, CoreIndicatorParameterBase? parameters)
    {
        if (parameters is null)
        {
            writer.String(null);
            return;
        }

        string json = JsonSerializer.Serialize(parameters, typeof(CoreIndicatorParameterBase), ParameterJsonOptions);
        using JsonDocument document = JsonDocument.Parse(json);
        using var buffer = new MemoryStream();
        using (var jsonWriter = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalJson(document.RootElement, jsonWriter);
        }
        writer.String(Encoding.UTF8.GetString(buffer.ToArray()));
    }

    private static void WriteCanonicalJson(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonicalJson(property.Value, writer);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray()) WriteCanonicalJson(item, writer);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText());
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            default:
                throw new NotSupportedException($"JSON value kind '{element.ValueKind}' has no canonical encoding.");
        }
    }

    private static void WriteOutput(CanonicalWriter writer, BacktestResult result, BacktestRunDiagnostic? diagnostic)
    {
        writer.String(result.StrategyName);
        writer.Enum(result.Status);
        writer.Bool(result.IsInsufficientData);

        writer.Count(result.Orders.Length);
        foreach (BacktestOrder order in result.Orders)
        {
            writer.Int64(order.OrderId);
            writer.Enum(order.Side);
            writer.Enum(order.Type);
            writer.Decimal(order.Quantity);
            writer.NullableDecimal(order.LimitPrice);
            writer.NullableDecimal(order.StopPrice);
            writer.Enum(order.Status);
            writer.Bool(order.TimeInForce.IsGoodTilCancelled);
            writer.Int32(order.TimeInForce.ExpiryBar);
            writer.Int32(order.SubmittedBar);
            writer.Int32(order.EarliestFillBar);
            writer.Bool(order.StopActivated);
            writer.NullableEnum(order.ExpiredReason);
            writer.NullableEnum(order.RejectedReason);
        }

        writer.Count(result.Fills.Length);
        foreach (BacktestFill fill in result.Fills)
        {
            writer.Int64(fill.FillId);
            writer.Int64(fill.OrderId);
            writer.Int32(fill.BarIndex);
            writer.Timestamp(fill.FillTime);
            writer.Enum(fill.Side);
            writer.Decimal(fill.Price);
            writer.Decimal(fill.Quantity);
            writer.Decimal(fill.Commission);
            writer.Decimal(fill.SlippageAmount);
        }

        writer.Count(result.Trades.Length);
        foreach (BacktestTrade trade in result.Trades)
        {
            writer.Int64(trade.TradeId);
            writer.Enum(trade.Side);
            writer.Int32(trade.EntryBar);
            writer.Timestamp(trade.EntryTime);
            writer.Decimal(trade.EntryPrice);
            writer.Int32(trade.ExitBar);
            writer.Timestamp(trade.ExitTime);
            writer.Decimal(trade.ExitPrice);
            writer.Decimal(trade.Quantity);
            writer.Decimal(trade.ClosedGross);
            writer.Decimal(trade.ClosedNet);
            writer.Decimal(trade.EntryFee);
            writer.Decimal(trade.ExitFee);
            writer.Int32(trade.HoldingBars);
            writer.Bool(trade.IsForcedLiquidation);
        }

        writer.Count(result.EquityPoints.Length);
        foreach (EquityPoint point in result.EquityPoints)
        {
            writer.Int32(point.BarIndex);
            writer.Timestamp(point.Timestamp);
            writer.Decimal(point.Equity);
            writer.Decimal(point.Cash);
            writer.Decimal(point.MarketValue);
            writer.Decimal(point.HeldMargin);
        }

        writer.Count(result.Signals.Length);
        foreach (BacktestSignal signal in result.Signals)
        {
            writer.Enum(signal.Type);
            writer.Int32(signal.BarIndex);
            writer.Timestamp(signal.SignalTime);
            writer.String(signal.Reason);
        }

        // The diagnostic's Message is a localizable display string, so it is not part of the identity; its structured fields are.
        writer.Bool(diagnostic is not null);
        if (diagnostic is not null)
        {
            writer.Enum(diagnostic.Code);
            writer.Enum(diagnostic.Phase);
            writer.NullableInt32(diagnostic.BarIndex);
            writer.Enum(diagnostic.Operation);
        }
    }
}

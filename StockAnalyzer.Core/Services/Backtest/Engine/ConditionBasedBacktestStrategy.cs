using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;

namespace StockAnalyzer.Core.Services.Backtest.Engine;

/// <summary>
/// Real signal-generating strategy driven by a user-defined list of comparison conditions (see
/// docs/sa_implementation_plan_BacktestComparisonSignals section 4.3), reversing the P3 Gate G7
/// deferral that shipped as <see cref="NoOpBacktestStrategy"/> — that class is left completely
/// untouched; this is a new, separate strategy selected instead of it once at least one condition
/// entry exists (Task 5).
///
/// Each <see cref="BacktestConditionEntry"/> carries a <see cref="BacktestConditionEntry.Role"/>
/// (EntryOnly/ExitOnly/Both). The ordered entry list is filtered into independently left-to-right-chained
/// sub-sequences. While flat, a true entry chain returns LongEntry/ShortEntry; while holding a position,
/// a true exit chain returns LongExit/ShortExit matching the held side; otherwise null. At most one order
/// is ever returned per bar from <see cref="Evaluate"/>, matching
/// <see cref="IBacktestStrategy.Evaluate"/>'s single-nullable-return contract.
///
/// <see cref="BacktestConditionSide.OutputName"/> support (Task 6a, 2026-09-18, see
/// docs/sa_implementation_plan_BacktestOutputNameSupport): a side naming a non-Main series of a
/// multi-series indicator (e.g. MACD's "Signal" line) is honored end to end — <see cref="RegisterSide"/>
/// includes <see cref="BacktestConditionSide.OutputName"/> in its dedupe key and passes it through to the
/// <see cref="StrategyIndicatorRequest"/> it builds, and <c>BacktestEngine.PrepareIndicators</c> extracts
/// that named series instead of always Main. This corrects an earlier gap: this class originally shipped
/// (Task 3) without <c>OutputName</c> in the dedupe key, because <see cref="StrategyIndicatorRequest"/>
/// had no <c>OutputName</c> field to plumb through at the time.
///
/// <see cref="BacktestConditionEntry.Position"/> / same-bar reversal support (Task 2, 2026-09-19, corrected
/// 2026-09-19 per user direction, see
/// docs/sa_implementation_plan_BacktestPositionDirectionReversal sections 2.2/3.3): v1's long-only
/// entry resolution (always LongEntry) is retired in favor of resolving LongEntry/ShortEntry from each
/// EntryOnly/Both entry's own <see cref="BacktestConditionEntry.Position"/> — this is the "small, additive
/// follow-up" the class's original comment already anticipated. The reversal capability itself (Entry in
/// Position's direction + Exit of the opposite side, same bar) is NOT implemented by overloading
/// <see cref="BacktestConditionRole.Both"/> with a second, runtime-conditional meaning — an initial version
/// did this, but the user asked for the more maintainable alternative once the tradeoff was surfaced: a
/// dedicated <see cref="BacktestConditionRole.Reversal"/> role carries the reversal semantics exclusively,
/// so <see cref="BacktestConditionRole.Both"/> keeps its pre-existing side-agnostic generic exit-chain
/// membership completely unconditionally (no new branching on <c>PositionSide</c> at all), preserving
/// <c>ConditionBasedBacktestStrategyTests.BothRole_SingleConditionDrivesEntryThenImmediateExit</c> and every
/// already-saved config using Both for its original simple "enter/exit off one boolean" purpose exactly as
/// before (plan section 3.1/3.4, user's function-reuse policy section 3.0, preserving existing behavior). A
/// <see cref="BacktestConditionRole.Reversal"/> entry never joins the generic exit chain; while flat or
/// while already holding its own Position's side it behaves like <see cref="BacktestConditionRole.EntryOnly"/>
/// (entry contribution only); while holding the OPPOSITE side, it requests opening its own Position's
/// direction via <see cref="Evaluate"/> and, independently, closing the held opposite side via the new
/// <see cref="EvaluateExit"/> override — the "Both button, Position selected -> Entry=Position,
/// Exit=opposite" behavior the user originally requested (the UI's Both button now emits this role).
///
/// Entry-price-relative Stop-Loss/Take-Profit (Task 8b, 2026-09-19, see
/// docs/sa_implementation_plan_BacktestComparisonSignals sections 3.4/4.5): an optional
/// <see cref="BacktestRiskManagementSettings"/> constructor parameter, `null`/fully-disabled by default
/// (existing-behavior-preservation for every caller built before this feature). While holding a position,
/// <see cref="Evaluate"/> checks this bar's High/Low against the entry-relative threshold BEFORE the
/// reversal check and the generic exit chain — a risk-management breach takes priority over opening a
/// same-bar reversal or firing an ordinary condition-based exit, since it is the strategy's own capital-
/// protection mechanism, not just another source of the same signal. Per section 3.4.3's RESOLVED
/// decision, a same-bar double-breach (both thresholds touched by one volatile bar) always resolves as
/// Stop-Loss, never Take-Profit — the conservative, worst-case assumption. The returned request uses
/// `OrderType.Stop`/`.Limit` with the exact breached threshold price so the engine's existing gap-aware
/// worse-of/better-of-vs-Open fill rule applies unchanged (Task 8a's finding: no engine change needed).
/// </summary>
public sealed class ConditionBasedBacktestStrategy : IBacktestStrategy, IBacktestRiskTieDetector, IBacktestOrderCancellationStrategy
{
    private static readonly TimeInForce Gtc = new(true, -1);

    /// <summary>Every defined <see cref="PricePathConflictMode"/>, read once so the tie detector allocates nothing per bar.</summary>
    private static readonly PricePathConflictMode[] AllPricePathConflictModes = Enum.GetValues<PricePathConflictMode>();

    // Signal reasons: part of the run's reproducibility hash, so the list-built and tree-built paths share these single definitions.
    public const string EntryConflictReason = "Entry conflict: Long and Short entry conditions met simultaneously";
    private const string EntryChainReason = "Condition entry chain matched";
    private const string ExitChainReason = "Condition exit chain matched";
    private const string ReversalOpenShortReason = "Reversal: opening Short";
    private const string ReversalOpenLongReason = "Reversal: opening Long";
    private const string ReversalCloseLongReason = "Reversal: closing Long before opening Short";
    private const string ReversalCloseShortReason = "Reversal: closing Short before opening Long";

    private readonly IReadOnlyList<BacktestConditionEntry> _longEntryChain;
    private readonly IReadOnlyList<BacktestConditionEntry> _shortEntryChain;
    private readonly IReadOnlyList<BacktestConditionEntry> _exitChain;
    private readonly IReadOnlyList<BacktestConditionEntry> _reversalLongChain;
    private readonly IReadOnlyList<BacktestConditionEntry> _reversalShortChain;
    private readonly IReadOnlyList<StrategyIndicatorRequest> _requiredIndicators;
    private readonly IReadOnlyDictionary<BacktestConditionSide, string> _sideToIndicatorKey;
    private readonly BacktestRiskManagementSettings? _riskManagement;
    private readonly BacktestConditionEntry[] _entries;
    private readonly BacktestConditionTree? _tree;

    public ConditionBasedBacktestStrategy(IReadOnlyList<BacktestConditionEntry> entries, BacktestRiskManagementSettings? riskManagement = null)
    {
        ImmutableArray<BacktestConditionEntry> snapshot = BacktestConditionValidator.Snapshot(entries);
        BacktestConditionValidator.ValidateRiskManagement(riskManagement);

        BacktestConditionExecutionPaths paths = BacktestConditionExecutionPaths.Create(snapshot);
        _longEntryChain = paths.LongEntry;
        _shortEntryChain = paths.ShortEntry;
        _exitChain = paths.Exit;
        _reversalLongChain = paths.ReverseLong;
        _reversalShortChain = paths.ReverseShort;
        (IReadOnlyList<StrategyIndicatorRequest> baseRequests, _sideToIndicatorKey) = BuildIndicatorRequests(snapshot);
        _requiredIndicators = AppendDynamicExitIndicators(baseRequests, riskManagement?.DynamicExits);
        (_atrPeriods, _atrKeys) = BuildAtrKeys(riskManagement?.DynamicExits);
        _riskManagement = riskManagement is null ? null : new BacktestRiskManagementSettings
        {
            StopLossPercent = riskManagement.StopLossPercent,
            TakeProfitPercent = riskManagement.TakeProfitPercent,
            DynamicExits = riskManagement.DynamicExits is { IsEnabled: true } ? riskManagement.DynamicExits : null,
        };
        _entries = snapshot.ToArray();
    }

    /// <summary>Tree-built instance (see <see cref="FromTree"/>): the legacy chains stay empty and every decision reads the tree instead.</summary>
    private ConditionBasedBacktestStrategy(BacktestConditionTree tree, BacktestRiskManagementSettings? riskManagement)
    {
        _tree = BacktestConditionValidator.SnapshotTree(tree, maxOffset: null, maxDepth: null, maxNodes: null);
        BacktestConditionValidator.ValidateRiskManagement(riskManagement);

        _longEntryChain = _shortEntryChain = _exitChain = _reversalLongChain = _reversalShortChain = Array.Empty<BacktestConditionEntry>();
        (IReadOnlyList<StrategyIndicatorRequest> baseTreeRequests, _sideToIndicatorKey) = BuildIndicatorRequests(BacktestConditionValidator.ActiveSides(_tree));
        _requiredIndicators = AppendDynamicExitIndicators(baseTreeRequests, riskManagement?.DynamicExits);
        (_atrPeriods, _atrKeys) = BuildAtrKeys(riskManagement?.DynamicExits);
        _riskManagement = riskManagement is null ? null : new BacktestRiskManagementSettings
        {
            StopLossPercent = riskManagement.StopLossPercent,
            TakeProfitPercent = riskManagement.TakeProfitPercent,
            DynamicExits = riskManagement.DynamicExits is { IsEnabled: true } ? riskManagement.DynamicExits : null,
        };
        _entries = Array.Empty<BacktestConditionEntry>();
    }

    /// <summary>
    /// Builds a strategy driven by an AND/OR <see cref="BacktestConditionTree"/> instead of a flat entry list (a factory, not a constructor overload, so
    /// the existing <c>new ConditionBasedBacktestStrategy(entries)</c> call sites - including a null argument - keep binding to the list constructor).
    /// The tree is validated and deep-copied; the configured depth/node limits are enforced where a tree enters from a file or the UI, not here.
    /// Same <see cref="Name"/> and signal reasons as the list-built strategy, so a migrated legacy configuration reproduces the same run.
    /// </summary>
    public static ConditionBasedBacktestStrategy FromTree(BacktestConditionTree tree, BacktestRiskManagementSettings? riskManagement = null)
        => new(tree, riskManagement);

    /// <summary>The validated condition tree, or null for a list-built strategy.</summary>
    public BacktestConditionTree? Tree => _tree;

    public string Name => "ConditionBased";

    /// <summary>The configured condition entries in their original order (read-only view; consumed by the run fingerprint's strategy manifest).</summary>
    public IReadOnlyList<BacktestConditionEntry> Entries => _entries;

    /// <summary>The configured entry-price-relative stop-loss / take-profit settings, or null when none were supplied.</summary>
    public BacktestRiskManagementSettings? RiskManagement => _riskManagement;

    private readonly List<BacktestWarning> _warnings = new();
    private readonly HashSet<int> _atrWarnedEntryBars = new();
    private int _levelCheckedEntryBar = -1;

    // The ATR periods the dynamic exits read and their indicator keys, built once: the per-bar code allocates neither a set nor a key string.
    private readonly int[] _atrPeriods;
    private readonly string[] _atrKeys;
    private int? _trailingEntryBar;
    private decimal? _activeTrailingStopPrice;
    private decimal? _ratchetedTrailingStopPrice;
    private decimal? _trailingExtreme;
    private int _lastEvaluatedBar = -1;
    private int _lastSeenBarIndex = -1;

    // The breach order this strategy has just placed (Stop / Limit, GTC): the bar it was submitted at (-1 = none), its type, its level and the side
    // of the held position. Only an order that really entered the Exit slot is remembered (the slot was free at that Close).
    private int _breachBar = -1;
    private OrderType _breachType;
    private decimal _breachLevel;
    private bool _breachIsLong;

    private void CheckRunBoundary(int currentBarIndex)
    {
        if (currentBarIndex <= _lastSeenBarIndex)
        {
            _warnings.Clear();
            _atrWarnedEntryBars.Clear();
            _levelCheckedEntryBar = -1;
            ResetTrailingStop();
            _breachBar = -1;
        }
        _lastSeenBarIndex = currentBarIndex;
    }

    /// <summary>
    /// A breach order is submitted at the Close of bar t for bar t+1 and stays pending (GTC) until the price reaches it. When bar t+1 did NOT reach its
    /// price (the wick of bar t bounced), the order would occupy the single Exit slot for good and every later exit signal of this strategy (stop,
    /// take-profit, time stop, exit chain) would be dropped. So the order is cancelled at the Close of bar t+1; the engine applies the cancellation at
    /// Step 1 of bar t+2 and a replacement can be submitted from the Close of bar t+2. An order whose price WAS reached but whose fill was deferred
    /// (volume participation, price-limit lock) stays pending: that deferral is a documented engine behaviour.
    /// </summary>
    public OrderCancellationIntent EvaluateCancellations(StrategyContext context)
    {
        int breachBar = _breachBar;
        _breachBar = -1;
        if (breachBar < 0 || context.BarIndex != breachBar + 1) return OrderCancellationIntent.None;
        if (context.PositionSide is null || context.PendingExitOrderId is not { } pendingId) return OrderCancellationIntent.None;

        // Same touch rule the engine fills with (inclusive); whether a level is touched does not depend on the intrabar path.
        // Exit orders: Long exits are Sell orders (Stop touches downward, Limit upward), Short exits are Buy orders (the opposite).
        bool sell = _breachIsLong;
        TouchDirection direction = _breachType == OrderType.Stop
            ? (sell ? TouchDirection.Downward : TouchDirection.Upward)
            : (sell ? TouchDirection.Upward : TouchDirection.Downward);
        CandleData bar = context.Bar;
        bool reached = FillPathScanner.TryFindTouchPosition(bar.Open, bar.High, bar.Low, bar.Close, _breachLevel, direction) is not null;
        if (reached) return OrderCancellationIntent.None;

        _warnings.Add(new BacktestWarning(
            WarningCode.StaleBreachOrderCancelled,
            context.BarIndex,
            bar.Timestamp,
            FormattableString.Invariant($"Stale {(_breachType == OrderType.Stop ? "Stop" : "Limit")} breach order at level {_breachLevel} was not reached by bar {context.BarIndex} ({bar.Timestamp:yyyy-MM-dd}); it is cancelled at the close of this bar and the breach is evaluated again from the next bar.")));
        return new OrderCancellationIntent(pendingId, null);
    }

    private void RememberBreachOrder(StrategyContext context, StrategyOrderRequest order, bool isLong)
    {
        decimal? level = order.OrderType == OrderType.Stop ? order.StopPrice : order.LimitPrice;
        if (context.PendingExitOrderId is not null || level is not { } price)
        {
            _breachBar = -1; // the Exit slot is occupied at this Close: this request is dropped by the engine, nothing new is pending
            return;
        }

        _breachBar = context.BarIndex;
        _breachType = order.OrderType;
        _breachLevel = price;
        _breachIsLong = isLong;
    }

    private void ResetTrailingStop()
    {
        _trailingEntryBar = null;
        _activeTrailingStopPrice = null;
        _ratchetedTrailingStopPrice = null;
        _trailingExtreme = null;
        _lastEvaluatedBar = -1;
    }

    public IReadOnlyList<StrategyIndicatorRequest> GetRequiredIndicators() => _requiredIndicators;

    public IReadOnlyList<BacktestWarning> GetWarnings() => _warnings;

    public StrategyOrderRequest? Evaluate(StrategyContext context)
    {
        CheckRunBoundary(context.BarIndex);
        if (_tree is not null) return EvaluateTree(_tree, context);

        if (context.PositionSide is null)
        {
            ResetTrailingStop();
            bool longMatch = _longEntryChain.Count > 0 &&
                BacktestConditionEvaluator.Evaluate(_longEntryChain, _sideToIndicatorKey, context.Indicators, context.BarIndex);
            bool shortMatch = _shortEntryChain.Count > 0 &&
                BacktestConditionEvaluator.Evaluate(_shortEntryChain, _sideToIndicatorKey, context.Indicators, context.BarIndex);

            if (longMatch && shortMatch)
            {
                return new StrategyOrderRequest(SignalType.None, OrderType.Market, null, null, Gtc, EntryConflictReason);
            }
            if (longMatch)
            {
                return new StrategyOrderRequest(SignalType.LongEntry, OrderType.Market, null, null, Gtc, EntryChainReason);
            }
            if (shortMatch)
            {
                return new StrategyOrderRequest(SignalType.ShortEntry, OrderType.Market, null, null, Gtc, EntryChainReason);
            }
            return null;
        }

        // Risk management (Task 8b, section 4.5): a Stop-Loss/Take-Profit breach takes priority over both
        // the reversal check and the generic exit chain below - checked first, every bar, while holding.
        if (_riskManagement is { IsEnabled: true } && EvaluateRiskManagementBreach(context) is { } riskExit)
        {
            return riskExit;
        }

        if (_riskManagement?.DynamicExits?.MaxHoldingBars is { } maxHoldingBars && context.EntryBarIndex is { } entryBar)
        {
            int heldBars = context.BarIndex - entryBar;
            if (heldBars >= maxHoldingBars)
            {
                SignalType timeExitSignal = context.PositionSide == TradeSide.Long ? SignalType.LongExit : SignalType.ShortExit;
                return new StrategyOrderRequest(timeExitSignal, OrderType.Market, null, null, Gtc, BacktestExitReasons.TimeStop);
            }
        }

        // Reversal (plan section 2.2 third row): a Reversal entry whose own Position is the OPPOSITE of
        // the side currently held opens a new position this same bar; the matching close of the held side
        // is reported independently by EvaluateExit. A Reversal entry never contributes to the unchanged
        // generic exit chain below, regardless of which side is held.
        if (context.PositionSide == TradeSide.Long && _reversalShortChain.Count > 0 &&
            BacktestConditionEvaluator.Evaluate(_reversalShortChain, _sideToIndicatorKey, context.Indicators, context.BarIndex))
        {
            return new StrategyOrderRequest(SignalType.ShortEntry, OrderType.Market, null, null, Gtc, ReversalOpenShortReason);
        }
        if (context.PositionSide == TradeSide.Short && _reversalLongChain.Count > 0 &&
            BacktestConditionEvaluator.Evaluate(_reversalLongChain, _sideToIndicatorKey, context.Indicators, context.BarIndex))
        {
            return new StrategyOrderRequest(SignalType.LongEntry, OrderType.Market, null, null, Gtc, ReversalOpenLongReason);
        }

        if (_exitChain.Count > 0 &&
            BacktestConditionEvaluator.Evaluate(_exitChain, _sideToIndicatorKey, context.Indicators, context.BarIndex))
        {
            SignalType exitSignal = context.PositionSide == TradeSide.Long ? SignalType.LongExit : SignalType.ShortExit;
            return new StrategyOrderRequest(exitSignal, OrderType.Market, null, null, Gtc, ExitChainReason);
        }

        return null;
    }

    /// <summary>
    /// New override (plan section 3.3): reports the Exit-type request that accompanies a same-bar
    /// Reversal (see <see cref="Evaluate"/>'s two reversal branches above) — closing the currently-held
    /// side so the freed margin can back the new entry <see cref="Evaluate"/> just requested. Returns null
    /// whenever no reversal is in effect this bar (the ordinary, unchanged exit path — including Both's
    /// own exit contribution — stays entirely in <see cref="Evaluate"/>). Called every bar from
    /// <c>BacktestEngine</c>'s bar loop immediately after <see cref="Evaluate"/>, independently filling the
    /// engine's separate Exit-type pending-order slot (dual pending-order slots, see
    /// docs/sa_implementation_plan_BacktestPositionDirectionReversal section 2.3).
    /// </summary>
    public StrategyOrderRequest? EvaluateExit(StrategyContext context)
    {
        if (_tree is not null) return EvaluateTreeExit(_tree, context);

        if (context.PositionSide == TradeSide.Long && _reversalShortChain.Count > 0 &&
            BacktestConditionEvaluator.Evaluate(_reversalShortChain, _sideToIndicatorKey, context.Indicators, context.BarIndex))
        {
            return new StrategyOrderRequest(SignalType.LongExit, OrderType.Market, null, null, Gtc, ReversalCloseLongReason);
        }
        if (context.PositionSide == TradeSide.Short && _reversalLongChain.Count > 0 &&
            BacktestConditionEvaluator.Evaluate(_reversalLongChain, _sideToIndicatorKey, context.Indicators, context.BarIndex))
        {
            return new StrategyOrderRequest(SignalType.ShortExit, OrderType.Market, null, null, Gtc, ReversalCloseShortReason);
        }
        return null;
    }

    /// <summary>The tree-built counterpart of <see cref="Evaluate"/>: same decision order (flat: Long entry then Short entry; holding: risk breach, reversal, exit), roots read from the tree.</summary>
    private StrategyOrderRequest? EvaluateTree(BacktestConditionTree tree, StrategyContext context)
    {
        if (context.PositionSide is null)
        {
            ResetTrailingStop();
            bool longMatch = TreeRootMatches(tree.EntryLong, context);
            bool shortMatch = TreeRootMatches(tree.EntryShort, context);

            if (longMatch && shortMatch)
            {
                return new StrategyOrderRequest(SignalType.None, OrderType.Market, null, null, Gtc, EntryConflictReason);
            }
            if (longMatch)
            {
                return new StrategyOrderRequest(SignalType.LongEntry, OrderType.Market, null, null, Gtc, EntryChainReason);
            }
            if (shortMatch)
            {
                return new StrategyOrderRequest(SignalType.ShortEntry, OrderType.Market, null, null, Gtc, EntryChainReason);
            }
            return null;
        }

        if (_riskManagement is { IsEnabled: true } && EvaluateRiskManagementBreach(context) is { } riskExit)
        {
            return riskExit;
        }

        if (_riskManagement?.DynamicExits?.MaxHoldingBars is { } maxHoldingBars && context.EntryBarIndex is { } entryBar)
        {
            int heldBars = context.BarIndex - entryBar;
            if (heldBars >= maxHoldingBars)
            {
                SignalType timeExitSignal = context.PositionSide == TradeSide.Long ? SignalType.LongExit : SignalType.ShortExit;
                return new StrategyOrderRequest(timeExitSignal, OrderType.Market, null, null, Gtc, BacktestExitReasons.TimeStop);
            }
        }

        if (context.PositionSide == TradeSide.Long && TreeRootMatches(tree.ReverseShort, context))
        {
            return new StrategyOrderRequest(SignalType.ShortEntry, OrderType.Market, null, null, Gtc, ReversalOpenShortReason);
        }
        if (context.PositionSide == TradeSide.Short && TreeRootMatches(tree.ReverseLong, context))
        {
            return new StrategyOrderRequest(SignalType.LongEntry, OrderType.Market, null, null, Gtc, ReversalOpenLongReason);
        }

        // Exit is side-specific in a tree: ExitLong closes only a held Long, ExitShort only a held Short.
        if (context.PositionSide == TradeSide.Long && TreeRootMatches(tree.ExitLong, context))
        {
            return new StrategyOrderRequest(SignalType.LongExit, OrderType.Market, null, null, Gtc, ExitChainReason);
        }
        if (context.PositionSide == TradeSide.Short && TreeRootMatches(tree.ExitShort, context))
        {
            return new StrategyOrderRequest(SignalType.ShortExit, OrderType.Market, null, null, Gtc, ExitChainReason);
        }

        return null;
    }

    private StrategyOrderRequest? EvaluateTreeExit(BacktestConditionTree tree, StrategyContext context)
    {
        if (context.PositionSide == TradeSide.Long && TreeRootMatches(tree.ReverseShort, context))
        {
            return new StrategyOrderRequest(SignalType.LongExit, OrderType.Market, null, null, Gtc, ReversalCloseLongReason);
        }
        if (context.PositionSide == TradeSide.Short && TreeRootMatches(tree.ReverseLong, context))
        {
            return new StrategyOrderRequest(SignalType.ShortExit, OrderType.Market, null, null, Gtc, ReversalCloseShortReason);
        }
        return null;
    }

    /// <summary>An inactive root (no leaf) is never evaluated - the tree counterpart of the list path's <c>Count &gt; 0</c> guard.</summary>
    private bool TreeRootMatches(BacktestConditionGroup root, StrategyContext context)
        => root.HasLeaf && BacktestConditionTreeEvaluator.Evaluate(root, _sideToIndicatorKey, context.Indicators, context.BarIndex);

    /// <summary>
    /// Task 8b breach check (section 3.4.1's RESOLVED intrabar High/Low detection basis, section 3.4.3's
    /// RESOLVED Stop-Loss-first tie-break): only called while holding a position with a non-null
    /// <see cref="StrategyContext.EntryPrice"/>. Long Stop-Loss breaches on <c>Bar.Low</c>, Take-Profit on
    /// <c>Bar.High</c>; Short is the mirror image. Checking Stop-Loss first and returning immediately on a
    /// match is what gives Stop-Loss priority on a same-bar double-breach - Take-Profit is never even
    /// evaluated once Stop-Loss has already matched.
    /// </summary>
    private StrategyOrderRequest? EvaluateRiskManagementBreach(StrategyContext context)
    {
        if (context.EntryPrice is not { } entryPrice) return null;

        CandleData bar = context.Bar;
        bool isLong = context.PositionSide == TradeSide.Long;
        TradeSide side = isLong ? TradeSide.Long : TradeSide.Short;
        SignalType exitSignal = isLong ? SignalType.LongExit : SignalType.ShortExit;

        AdvanceDynamicExitStateForBar(context, entryPrice, isLong);
        (decimal? stopPrice, string? stopReason, decimal? limitPrice, string? limitReason) = ComputeRiskThresholds(context, entryPrice, isLong);

        StrategyOrderRequest? breachOrder = null;
        if (stopPrice.HasValue && limitPrice.HasValue)
        {
            SlTpWinner winner = ExitPrecedenceResolver.ResolveIntrabarSlTp(
                bar, side, stopPrice.Value, limitPrice.Value, context.PricePathConflictMode);

            breachOrder = winner switch
            {
                SlTpWinner.StopLoss => new StrategyOrderRequest(exitSignal, OrderType.Stop, null, stopPrice.Value, Gtc, stopReason ?? BacktestExitReasons.StopLoss),
                SlTpWinner.TakeProfit => new StrategyOrderRequest(exitSignal, OrderType.Limit, limitPrice.Value, null, Gtc, limitReason ?? BacktestExitReasons.TakeProfit),
                _ => null,
            };
        }
        else if (stopPrice.HasValue)
        {
            bool breached = isLong ? bar.Low <= stopPrice.Value : bar.High >= stopPrice.Value;
            if (breached)
            {
                breachOrder = new StrategyOrderRequest(exitSignal, OrderType.Stop, null, stopPrice.Value, Gtc, stopReason ?? BacktestExitReasons.StopLoss);
            }
        }
        else if (limitPrice.HasValue)
        {
            bool breached = isLong ? bar.High >= limitPrice.Value : bar.Low <= limitPrice.Value;
            if (breached)
            {
                breachOrder = new StrategyOrderRequest(exitSignal, OrderType.Limit, limitPrice.Value, null, Gtc, limitReason ?? BacktestExitReasons.TakeProfit);
            }
        }

        if (breachOrder is null)
        {
            PostEvaluateTrailingStopRatchet(context, isLong);
        }
        else
        {
            RememberBreachOrder(context, breachOrder.Value, isLong);
        }

        return breachOrder;
    }

    private void AdvanceDynamicExitStateForBar(StrategyContext context, decimal entryPrice, bool isLong)
    {
        if (context.EntryBarIndex is not { } entryBar) return;

        if (_riskManagement?.DynamicExits is { } dynamicExits)
        {
            int signalBar = entryBar - 1;
            foreach (string key in _atrKeys)
            {
                decimal? atr = signalBar >= 0 ? context.Indicators.ValueAt(key, signalBar) : null;
                if ((atr is null or <= 0m) && _atrWarnedEntryBars.Add(entryBar))
                {
                    _warnings.Add(new BacktestWarning(
                        WarningCode.DynamicExitAtrUnavailable,
                        context.BarIndex,
                        context.Bar.Timestamp,
                        FormattableString.Invariant($"Dynamic exit ATR unavailable at bar {context.BarIndex} ({context.Bar.Timestamp:yyyy-MM-dd}): insufficient warm-up or non-positive ATR value.")));
                    break;
                }
            }

            // The levels depend only on the entry price and the signal bar's ATR, so they are checked once per entry bar.
            if (_levelCheckedEntryBar != entryBar)
            {
                _levelCheckedEntryBar = entryBar;
                WarnWhenAtrLevelIsNotPositive(context, dynamicExits, entryBar, entryPrice, isLong);
            }
        }

        if (_riskManagement?.DynamicExits?.TrailingStop is { } trailingStop)
        {
            if (_trailingEntryBar != entryBar)
            {
                _trailingEntryBar = entryBar;
                _trailingExtreme = isLong
                    ? Math.Max(entryPrice, context.PositionHigh ?? context.Bar.High)
                    : Math.Min(entryPrice, context.PositionLow ?? context.Bar.Low);
                _activeTrailingStopPrice = null;

                decimal? offset = null;
                if (trailingStop.Mode == TrailingExitMode.AtrMultiple)
                {
                    int signalBar = entryBar - 1;
                    if (trailingStop.Period.HasValue && trailingStop.Multiple.HasValue)
                    {
                        string key = KeyOf(trailingStop.Period.Value);
                        decimal? atr = signalBar >= 0 ? context.Indicators.ValueAt(key, signalBar) : null;
                        if (atr is > 0m)
                        {
                            offset = trailingStop.Multiple.Value * atr.Value;
                        }
                    }
                }
                else if (trailingStop.Mode == TrailingExitMode.Ratio && trailingStop.Ratio.HasValue)
                {
                    offset = trailingStop.Ratio.Value * _trailingExtreme.Value;
                }

                if (offset.HasValue)
                {
                    decimal initialLevel = isLong ? entryPrice - offset.Value : entryPrice + offset.Value;
                    _ratchetedTrailingStopPrice = isLong
                        ? Math.Max(initialLevel, _trailingExtreme.Value - offset.Value)
                        : Math.Min(initialLevel, _trailingExtreme.Value + offset.Value);
                }
                else
                {
                    _ratchetedTrailingStopPrice = null;
                }
                _lastEvaluatedBar = context.BarIndex;
            }
            else if (context.BarIndex > _lastEvaluatedBar)
            {
                _activeTrailingStopPrice = _ratchetedTrailingStopPrice;
                _lastEvaluatedBar = context.BarIndex;
            }
        }
    }

    private void PostEvaluateTrailingStopRatchet(StrategyContext context, bool isLong)
    {
        if (_riskManagement?.DynamicExits?.TrailingStop is not { } trailing) return;
        if (!_ratchetedTrailingStopPrice.HasValue || context.EntryBarIndex is not { } eb) return;

        decimal currentBarExtreme = isLong
            ? Math.Max(context.Bar.High, context.PositionHigh ?? context.Bar.High)
            : Math.Min(context.Bar.Low, context.PositionLow ?? context.Bar.Low);

        _trailingExtreme = isLong
            ? Math.Max(_trailingExtreme ?? currentBarExtreme, currentBarExtreme)
            : Math.Min(_trailingExtreme ?? currentBarExtreme, currentBarExtreme);

        decimal? newOffset = null;
        if (trailing.Mode == TrailingExitMode.AtrMultiple)
        {
            int signalBar = eb - 1;
            if (trailing.Period.HasValue && trailing.Multiple.HasValue)
            {
                string key = KeyOf(trailing.Period.Value);
                decimal? atr = signalBar >= 0 ? context.Indicators.ValueAt(key, signalBar) : null;
                if (atr is > 0m)
                {
                    newOffset = trailing.Multiple.Value * atr.Value;
                }
            }
        }
        else if (trailing.Mode == TrailingExitMode.Ratio && trailing.Ratio.HasValue)
        {
            newOffset = trailing.Ratio.Value * _trailingExtreme.Value;
        }

        if (newOffset.HasValue)
        {
            if (isLong)
            {
                decimal candidate = _trailingExtreme.Value - newOffset.Value;
                if (candidate > _ratchetedTrailingStopPrice.Value)
                {
                    _ratchetedTrailingStopPrice = candidate;
                }
            }
            else
            {
                decimal candidate = _trailingExtreme.Value + newOffset.Value;
                if (candidate < _ratchetedTrailingStopPrice.Value)
                {
                    _ratchetedTrailingStopPrice = candidate;
                }
            }
        }
        _lastEvaluatedBar = context.BarIndex;
    }

    /// <summary>
    /// The entry-relative Stop-Loss, Take-Profit and dynamic ATR prices (null when that threshold is not configured). The single definition shared by
    /// <see cref="EvaluateRiskManagementBreach"/> and <see cref="TryDetectRiskTie"/>, so the detector can never disagree with the decision.
    /// </summary>
    private (decimal? Stop, string? StopReason, decimal? Limit, string? LimitReason) ComputeRiskThresholds(StrategyContext context, decimal entryPrice, bool isLong)
    {
        decimal? fixedStopPrice = null;
        string? stopReason = null;
        if (_riskManagement!.StopLossPercent is { } stopLossPercent)
        {
            fixedStopPrice = EnsurePositiveThreshold(
                isLong ? checked(entryPrice * (1m - stopLossPercent)) : checked(entryPrice * (1m + stopLossPercent)),
                "Stop-Loss");
            stopReason = BacktestExitReasons.StopLoss;
        }

        decimal? atrStopPrice = null;
        if (_riskManagement.DynamicExits?.AtrStop is { } atrStop)
        {
            int signalBar = context.EntryBarIndex.HasValue ? context.EntryBarIndex.Value - 1 : -1;
            string key = KeyOf(atrStop.Period);
            decimal? atr = signalBar >= 0 ? context.Indicators.ValueAt(key, signalBar) : null;
            if (atr is > 0m && atrStop.Multiple > 0m)
            {
                decimal rawStop = AtrLevel(entryPrice, atrStop.Multiple, atr.Value, below: isLong);
                if (rawStop > 0m)
                {
                    atrStopPrice = rawStop;
                }
            }
        }

        decimal? trailingStopPrice = null;
        if (_riskManagement.DynamicExits?.TrailingStop is not null && context.EntryBarIndex is { } entryBar)
        {
            if (context.BarIndex > entryBar && _activeTrailingStopPrice is { } active && active > 0m)
            {
                trailingStopPrice = active;
            }
        }

        decimal? finalStopPrice = null;
        if (fixedStopPrice.HasValue)
        {
            finalStopPrice = fixedStopPrice;
            stopReason = BacktestExitReasons.StopLoss;
        }

        if (atrStopPrice.HasValue)
        {
            if (!finalStopPrice.HasValue || (isLong ? atrStopPrice.Value > finalStopPrice.Value : atrStopPrice.Value < finalStopPrice.Value))
            {
                finalStopPrice = atrStopPrice;
                stopReason = BacktestExitReasons.AtrStop;
            }
        }

        if (trailingStopPrice.HasValue)
        {
            bool isTighter = !finalStopPrice.HasValue ||
                (isLong ? trailingStopPrice.Value > finalStopPrice.Value : trailingStopPrice.Value < finalStopPrice.Value);
            bool isDynamicTie = finalStopPrice.HasValue && trailingStopPrice.Value == finalStopPrice.Value && stopReason == BacktestExitReasons.AtrStop;

            if (isTighter || isDynamicTie)
            {
                finalStopPrice = trailingStopPrice;
                stopReason = BacktestExitReasons.TrailingStop;
            }
        }

        decimal? fixedLimitPrice = null;
        string? limitReason = null;
        if (_riskManagement.TakeProfitPercent is { } takeProfitPercent)
        {
            fixedLimitPrice = EnsurePositiveThreshold(
                isLong ? checked(entryPrice * (1m + takeProfitPercent)) : checked(entryPrice * (1m - takeProfitPercent)),
                "Take-Profit");
            limitReason = BacktestExitReasons.TakeProfit;
        }

        decimal? atrTargetPrice = null;
        if (_riskManagement.DynamicExits?.AtrTarget is { } atrTarget)
        {
            int signalBar = context.EntryBarIndex.HasValue ? context.EntryBarIndex.Value - 1 : -1;
            string key = KeyOf(atrTarget.Period);
            decimal? atr = signalBar >= 0 ? context.Indicators.ValueAt(key, signalBar) : null;
            if (atr is > 0m && atrTarget.Multiple > 0m)
            {
                decimal rawTarget = AtrLevel(entryPrice, atrTarget.Multiple, atr.Value, below: !isLong);
                if (rawTarget > 0m)
                {
                    atrTargetPrice = rawTarget;
                }
            }
        }

        decimal? finalLimitPrice = null;
        if (fixedLimitPrice.HasValue && atrTargetPrice.HasValue)
        {
            if (isLong)
            {
                if (atrTargetPrice.Value < fixedLimitPrice.Value)
                {
                    finalLimitPrice = atrTargetPrice;
                    limitReason = BacktestExitReasons.AtrTarget;
                }
                else
                {
                    finalLimitPrice = fixedLimitPrice;
                    limitReason = BacktestExitReasons.TakeProfit;
                }
            }
            else
            {
                if (atrTargetPrice.Value > fixedLimitPrice.Value)
                {
                    finalLimitPrice = atrTargetPrice;
                    limitReason = BacktestExitReasons.AtrTarget;
                }
                else
                {
                    finalLimitPrice = fixedLimitPrice;
                    limitReason = BacktestExitReasons.TakeProfit;
                }
            }
        }
        else if (atrTargetPrice.HasValue)
        {
            finalLimitPrice = atrTargetPrice;
            limitReason = BacktestExitReasons.AtrTarget;
        }
        else if (fixedLimitPrice.HasValue)
        {
            finalLimitPrice = fixedLimitPrice;
            limitReason = BacktestExitReasons.TakeProfit;
        }

        return (finalStopPrice, stopReason, finalLimitPrice, limitReason);
    }

    /// <summary>
    /// Order-dependent bar AB-1 (API_SPECIFICATION "Order-dependent bars"): the held position's bar reached BOTH its Stop-Loss and its Take-Profit. Uses the
    /// same thresholds and the same resolver as <see cref="EvaluateRiskManagementBreach"/>; a bar that reached only one threshold is not a tie.
    /// </summary>
    public bool TryDetectRiskTie(in StrategyContext context, out RiskTie tie)
    {
        tie = default;
        if (_riskManagement is not { IsEnabled: true }) return false;
        if (context.PositionSide is not { } side || context.EntryPrice is not { } entryPrice) return false;

        bool isLong = side == TradeSide.Long;
        (decimal? stopPrice, _, decimal? limitPrice, _) = ComputeRiskThresholds(context, entryPrice, isLong);
        if (stopPrice is not { } stop || limitPrice is not { } limit) return false;

        CandleData bar = context.Bar;
        bool slBreached = isLong ? bar.Low <= stop : bar.High >= stop;
        bool tpBreached = isLong ? bar.High >= limit : bar.Low <= limit;
        if (!slBreached || !tpBreached) return false;

        bool openDecided = isLong ? bar.Open <= stop || bar.Open >= limit : bar.Open >= stop || bar.Open <= limit;
        PricePathConflictMode mode = context.PricePathConflictMode;
        SlTpWinner outcome = ExitPrecedenceResolver.ResolveIntrabarSlTp(bar, side, stop, limit, mode);
        // "Differs" means: at least one OTHER defined convention resolves the same bar to the other threshold (exhaustive over the enum, so a new member is covered).
        bool differs = false;
        foreach (PricePathConflictMode otherMode in AllPricePathConflictModes)
        {
            if (otherMode != mode && ExitPrecedenceResolver.ResolveIntrabarSlTp(bar, side, stop, limit, otherMode) != outcome) differs = true;
        }

        tie = new RiskTie(side, outcome, openDecided, differs);
        return true;
    }

    private static IReadOnlyList<StrategyIndicatorRequest> AppendDynamicExitIndicators(
        IReadOnlyList<StrategyIndicatorRequest> baseRequests,
        DynamicExitConfiguration? dynamicExits)
    {
        int[] periods = DistinctAtrPeriods(dynamicExits);
        if (periods.Length == 0) return baseRequests;

        var list = new List<StrategyIndicatorRequest>(baseRequests);
        foreach (int p in periods)
        {
            list.Add(new StrategyIndicatorRequest(
                AtrKey(p),
                IndicatorType.ATR,
                new CoreAtrParameter { Period = p },
                Frame: null,
                OutputName: "Main",
                PriceSource: null,
                StrictOutputName: true));
        }

        return list;
    }

    public static string AtrKey(int period) => $"dynamic_exit_atr_{period}";

    /// <summary>The distinct ATR periods the dynamic exits read (ATR stop, ATR target, ATR-multiple trailing stop), in that order. The single definition for the indicator requests and the per-bar keys.</summary>
    private static int[] DistinctAtrPeriods(DynamicExitConfiguration? dynamicExits)
    {
        if (dynamicExits is null) return Array.Empty<int>();

        var periods = new List<int>(3);
        if (dynamicExits.AtrStop is { } stop) periods.Add(stop.Period);
        if (dynamicExits.AtrTarget is { } target && !periods.Contains(target.Period)) periods.Add(target.Period);
        if (dynamicExits.TrailingStop is { Mode: TrailingExitMode.AtrMultiple, Period: { } period } && !periods.Contains(period)) periods.Add(period);
        return periods.ToArray();
    }

    private static (int[] Periods, string[] Keys) BuildAtrKeys(DynamicExitConfiguration? dynamicExits)
    {
        int[] periods = DistinctAtrPeriods(dynamicExits);
        var keys = new string[periods.Length];
        for (int i = 0; i < periods.Length; i++)
        {
            keys[i] = AtrKey(periods[i]);
        }

        return (periods, keys);
    }

    /// <summary>The prebuilt indicator key of <paramref name="period"/> (every period the dynamic exits read is in the table; a period outside it falls back to building the key).</summary>
    private string KeyOf(int period)
    {
        for (int i = 0; i < _atrPeriods.Length; i++)
        {
            if (_atrPeriods[i] == period) return _atrKeys[i];
        }

        return AtrKey(period);
    }

    /// <summary>The raw price level of an ATR exit: <paramref name="multiple"/> x ATR below (<paramref name="below"/>) or above the entry price. The single formula for the thresholds and the warning.</summary>
    private static decimal AtrLevel(decimal entryPrice, decimal multiple, decimal atr, bool below)
        => below ? entryPrice - (multiple * atr) : entryPrice + (multiple * atr);

    /// <summary>
    /// An ATR stop or target whose ATR is positive but whose level is not above zero is dropped by <see cref="ComputeRiskThresholds"/> for the whole trade. This says so once
    /// per entry bar (<see cref="WarningCode.DynamicExitLevelNonPositive"/>); the ATR-unavailable case has its own code.
    /// </summary>
    private void WarnWhenAtrLevelIsNotPositive(StrategyContext context, DynamicExitConfiguration dynamicExits, int entryBar, decimal entryPrice, bool isLong)
    {
        int signalBar = entryBar - 1;
        if (signalBar < 0) return;

        string? what = null;
        if (dynamicExits.AtrStop is { } stop && stop.Multiple > 0m
            && context.Indicators.ValueAt(KeyOf(stop.Period), signalBar) is > 0m and { } stopAtr
            && AtrLevel(entryPrice, stop.Multiple, stopAtr, below: isLong) <= 0m)
        {
            what = "ATR stop";
        }

        if (dynamicExits.AtrTarget is { } target && target.Multiple > 0m
            && context.Indicators.ValueAt(KeyOf(target.Period), signalBar) is > 0m and { } targetAtr
            && AtrLevel(entryPrice, target.Multiple, targetAtr, below: !isLong) <= 0m)
        {
            // A long's stop and a short's target are the levels below the entry; the other one is above it and always positive, so at most one of the two is dropped.
            what ??= "ATR target";
        }

        if (what is null) return;

        _warnings.Add(new BacktestWarning(
            WarningCode.DynamicExitLevelNonPositive,
            context.BarIndex,
            context.Bar.Timestamp,
            FormattableString.Invariant($"Dynamic exit level not above zero at bar {context.BarIndex} ({context.Bar.Timestamp:yyyy-MM-dd}): the {what} of the trade entered at bar {entryBar} would be at or below zero, so it is switched off for that trade.")));
    }

    private static decimal EnsurePositiveThreshold(decimal value, string name)
        => value > 0m ? value : throw new OverflowException($"{name} threshold rounded to a non-positive decimal value.");

    /// <summary>Dedupe by content — not by entry — per plan section 4.3: two conditions referencing the
    /// same (IndicatorType, Parameters content, OutputName, Frame, PriceSource) share one
    /// <see cref="StrategyIndicatorRequest"/>, even when they come from distinct
    /// <see cref="BacktestConditionSide"/> object instances. <c>OutputName</c> is part of the key (Task
    /// 6a) so two sides differing only by which named series they read (e.g. MACD's "Main" vs "Signal")
    /// are never collapsed onto the same request. <c>PriceSource</c> is part of the key too
    /// (docs/sa_improvement_plan_BacktestPriceSourceConditionFix) so two "Price" catalog rows
    /// (e.g. "High" and "Low", both sharing <see cref="IndicatorType.Price"/>) never collapse onto the
    /// same request - without this they would silently compare a value against itself.</summary>
    private static (IReadOnlyList<StrategyIndicatorRequest>, IReadOnlyDictionary<BacktestConditionSide, string>) BuildIndicatorRequests(
        IReadOnlyList<BacktestConditionEntry> entries)
        => ConditionSeriesEvaluator.BuildIndicatorRequests(BacktestConditionValidator.ActiveSides(entries));

    private static (IReadOnlyList<StrategyIndicatorRequest>, IReadOnlyDictionary<BacktestConditionSide, string>) BuildIndicatorRequests(
        IEnumerable<BacktestConditionSide> activeSides)
        => ConditionSeriesEvaluator.BuildIndicatorRequests(activeSides);
}

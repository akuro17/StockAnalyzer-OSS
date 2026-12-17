#nullable enable

using System;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

internal sealed record PairBacktestBenchmarkInput(
    string? CanonicalSymbol,
    ImmutableArray<DualPriceBar> Bars,
    string? UnavailableReason);

/// <summary>Run-local observation sink. The engine never reads its monitor flags.</summary>
internal sealed class PairCausalDiagnosticsSession
{
    internal const string BenchmarkIdentityMismatch = "BENCHMARK_IDENTITY_UNCONFIRMED";
    internal const string BenchmarkFormationUnassessed = "BENCHMARK_FORMATION_UNASSESSED";

    private readonly PairRegimeMonitorSet _monitor;
    private readonly ImmutableArray<PairBacktestRegimeObservation>.Builder? _observations;

    internal PairCausalDiagnosticsSession(PairBacktestRequest request)
    {
        _monitor = new PairRegimeMonitorSet(request.RegimeMonitor);
        if (_monitor.HasAnyEnabledMonitor)
        {
            _observations = ImmutableArray.CreateBuilder<PairBacktestRegimeObservation>();
        }

        MarketBetaOnly = request.SpreadModel?.Neutralization == NeutralizationMode.MarketBetaNeutral;
        var value = MarketBetaOnly
            ? HonestValue<double?>.Unassessed(BenchmarkFormationUnassessed)
            : HonestValue<double?>.NotApplicable();
        Benchmark = new(null, null, MarketBetaOnly, !MarketBetaOnly, value, value,
            MarketBetaOnly ? BenchmarkFormationUnassessed : null);
    }

    internal bool MarketBetaOnly { get; }

    internal bool Observes => _observations is not null;

    internal PairBacktestBenchmarkDiagnostic Benchmark { get; private set; }

    internal void RecordBenchmark(string? symbol, DateOnly? cutoff, double? betaY, double? betaX, string? reason)
    {
        if (!MarketBetaOnly)
        {
            return;
        }

        bool usable = betaY.HasValue && betaX.HasValue && reason is null;
        string? why = usable ? null : reason ?? BenchmarkFormationUnassessed;
        Benchmark = new(symbol, cutoff, true, usable,
            usable ? HonestValue<double?>.Calculated(betaY!.Value) : HonestValue<double?>.Unassessed(why),
            usable ? HonestValue<double?>.Calculated(betaX!.Value) : HonestValue<double?>.Unassessed(why), why);
    }

    internal static bool CanInitiateExposure(NeutralizationMode mode, bool diagnosticPath, bool benchmarkUsable) =>
        !diagnosticPath || mode != NeutralizationMode.MarketBetaNeutral || benchmarkUsable;

    internal void Observe(DualPriceBar barY, DualPriceBar barX, bool hasDataFault,
        double? currentBeta, double? formationBeta, double? spread)
    {
        if (_observations is null)
        {
            return;
        }

        bool inputsObserved = !hasDataFault && barY.IsObserved && barX.IsObserved
            && barY.TradingDate == barX.TradingDate
            && double.IsFinite(barY.ForwardAdjustedClose) && barY.ForwardAdjustedClose > 0.0
            && double.IsFinite(barX.ForwardAdjustedClose) && barX.ForwardAdjustedClose > 0.0;
        RegimeMonitorEvaluation result = _monitor.ObserveBar(
            inputsObserved ? currentBeta : null,
            inputsObserved ? formationBeta : null,
            inputsObserved ? Math.Log(barY.ForwardAdjustedClose) : null,
            inputsObserved ? Math.Log(barX.ForwardAdjustedClose) : null,
            inputsObserved ? spread : null);

        _observations.Add(new(barY.TradingDate,
            new(result.BetaDriftStatus, result.BetaDriftTriggered, result.BetaDriftConsecutiveCount),
            new(result.RollingEgStatus, result.RollingEgTriggered, result.RollingEgConsecutiveCount),
            new(result.RollingOuStatus, result.RollingOuTriggered, result.RollingOuConsecutiveCount)));
    }

    internal PairBacktestCausalDiagnosticsResult Complete(PairBacktestResponse response) =>
        new(response, Benchmark, _observations?.ToImmutable() ?? ImmutableArray<PairBacktestRegimeObservation>.Empty);
}

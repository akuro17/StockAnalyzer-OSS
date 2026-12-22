#nullable enable

using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Read-only application service coordinating pair screening, spread diagnostics,
/// causal pair backtesting, and pair risk evaluation.
/// </summary>
public interface IPairTradingService
{
    /// <summary>
    /// Screens unordered candidate pairs among the requested symbols using bidirectional
    /// Engle-Granger cointegration testing, KPSS stationarity gating, and BH-FDR control.
    /// </summary>
    Task<PairScreenResponse> ScreenPairsAsync(
        PairScreenRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs full single-pair statistical diagnostics, cointegration gating, OU half-life,
    /// lagged Z-score, OLS-CUSUM stability, lot sizing, and FSM state evaluation.
    /// </summary>
    Task<PairSpreadAnalysisResponse> AnalyzePairSpreadAsync(
        PairSpreadAnalysisRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs a strictly causal two-leg pair-trading backtest with gross/net PnL separation
    /// and a 3x3 transaction-cost and borrow-rate sensitivity grid.
    /// </summary>
    Task<PairBacktestResponse> RunPairBacktestAsync(
        PairBacktestRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates pair risk metrics including market-beta neutrality against an optional benchmark,
    /// lot rounding error, short borrow fee estimate, and unacquired risk disclosures.
    /// </summary>
    Task<PairRiskEvaluationResponse> EvaluatePairRisksAsync(
        PairRiskEvaluationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs Phase 2B multivariate statistical arbitrage diagnostics (Johansen, PCA eigenportfolios,
    /// factor residual regression) or post-hoc multi-pair portfolio netting diagnostics.
    /// </summary>
    Task<MultivariateStatArbResponse> RunMultivariateStatArbAsync(
        MultivariateStatArbRequest request,
        CancellationToken cancellationToken = default) =>
        throw new System.NotSupportedException($"{GetType().Name} does not support multivariate stat-arb operations.");
}

namespace StockAnalyzer.Core.Models.Backtest.Engine;

/// <summary>How completely one comparison symbol covers a run's evaluation bars.</summary>
/// <param name="Symbol">The comparison symbol, upper case, in the first spelling the strategy uses.</param>
/// <param name="MissingBars">Evaluation bars on whose date the comparison symbol has no daily bar.</param>
/// <param name="EvaluationBars">Bars of the run's own symbol in the evaluation period (the warm-up bars before it are not counted).</param>
public sealed record BacktestComparisonCoverage(string Symbol, int MissingBars, int EvaluationBars);

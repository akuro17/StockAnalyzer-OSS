using System;

namespace StockAnalyzer.Core.Calculator;

public static partial class DslFunctionMetadataCatalog
{
    private static void AddV15Entries(Action<string, DslFunctionCategory, string, string> add)
    {
        add("mat_logdet", DslFunctionCategory.MatricesAndLinearAlgebra,
            "Cholesky natural log determinant of a symmetric positive-definite matrix.", "mat_logdet([4, 0, 0, 9], 2)");
        add("mat_geig_sym_vecs", DslFunctionCategory.MatricesAndLinearAlgebra,
            "Generalized symmetric eigenvectors (columns) in ascending eigenvalue order, flattened row-major.", "mat_geig_sym_vecs([1, 0, 0, 1], [1, 0, 0, 1], 2)");
        add("stat_log_sum_exp", DslFunctionCategory.StatisticsAndProbability,
            "Stabilized log-sum-exp; a singleton retains its decimal value.", "stat_log_sum_exp([1000, 1000])");
        add("stat_newey_west_se", DslFunctionCategory.StatisticsAndProbability,
            "Newey-West HAC standard error of the sample mean with Bartlett weights.", "stat_newey_west_se([1, 3], 0)");
        add("stat_arch_lm", DslFunctionCategory.StatisticsAndProbability,
            "Engle ARCH LM test returns [LM, lags, p, log_p].", "stat_arch_lm([1, 2, 3, 4], 1)");
        add("stat_shapiro_wilk", DslFunctionCategory.StatisticsAndProbability,
            "Shapiro-Wilk normality test (AS R94) returns [W, z, p, log_p].", "stat_shapiro_wilk([1, 2, 4])");
        add("stat_wilcoxon_signed", DslFunctionCategory.StatisticsAndProbability,
            "Paired Wilcoxon signed-rank test returns [W, z, two-sided p, log_p].", "stat_wilcoxon_signed([1], [0])");
        add("stat_dsr", DslFunctionCategory.FinanceAndRisk,
            "Deflated Sharpe ratio returns [probability, benchmark SR, sample SR, log complementary probability].", "stat_dsr([-1, 1, 2, 0], 1, 0)");
        add("ts_var_coef", DslFunctionCategory.StatisticsAndProbability,
            "Vector autoregression coefficients by equation: intercept then lag-major slopes.", "ts_var_coef([0,0,1,0,0,1,1,1,2,0,1,3], 6, 2, 1)");
        add("ts_var_ic", DslFunctionCategory.StatisticsAndProbability,
            "Vector autoregression information criteria and total log likelihood [AIC, BIC, HQIC, ll].", "ts_var_ic([0,0,1,0,0,1,1,1,2,0,1,3], 6, 2, 1)");
        add("ts_eg_coint", DslFunctionCategory.StatisticsAndProbability,
            "Engle-Granger cointegration on a common lag-selection sample: [ADF statistic, slope, intercept, 5% cutoff].", "ts_eg_coint([1,0,4,1,7,2,3,9], [0,1,2,3,4,5,6,7], 0)");
        add("ssm_kalman_1d_smooth", DslFunctionCategory.StatisticsAndProbability,
            "[non-causal] Rauch-Tung-Striebel Kalman smoother; future observations affect earlier estimates.", "ssm_kalman_1d_smooth([0, 2], 0, 1, 0, 1)");
        add("ssm_kf_loglik", DslFunctionCategory.StatisticsAndProbability,
            "Kalman filter total Gaussian log likelihood for scalar observations and an initial posterior at -1.", "ssm_kf_loglik([0], 1, [2], [1], [0], 1)");
        add("rob_scale_qn", DslFunctionCategory.StatisticsAndProbability,
            "Rousseeuw-Croux Qn robust scale with SaQnHybridCorrectionV1 finite-sample correction.", "rob_scale_qn([0, 1])");
        add("rob_scale_sn", DslFunctionCategory.StatisticsAndProbability,
            "Rousseeuw-Croux Sn robust scale using the self-distance in each inner rank.", "rob_scale_sn([0, 1, 10])");
        add("rob_quantile_reg", DslFunctionCategory.StatisticsAndProbability,
            "Reduced Barrodale-Roberts quantile regression returns intercept then slopes in input order.", "rob_quantile_reg([1, 3, 5], [0, 1, 2], 3, 1, 0.5)");
    }
}

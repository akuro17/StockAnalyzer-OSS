#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class CalculatorDslV15IntegrationTests
{
    // Independent reference values: rational least squares, direct moment/tail formulas and small rank fixtures.
    private static readonly (string Name, string Signature, int Arity, int Category, bool Array, double[] Expected)[] Cases =
    [
        ("mat_logdet", "mat_logdet(a, n)", 2, 6, false, [3.58351893845611]),
        ("mat_geig_sym_vecs", "mat_geig_sym_vecs(a, b, n)", 3, 6, true, [1, 0, 0, 1]),
        ("stat_log_sum_exp", "stat_log_sum_exp(values)", 1, 3, false, [1000.6931471805599]),
        ("stat_newey_west_se", "stat_newey_west_se(x, maxLag)", 2, 3, false, [0.7071067811865476]),
        ("stat_arch_lm", "stat_arch_lm(resid, lags)", 2, 3, true, [2.9932596891967798, 1, 0.08361170405658758, -2.4815717680137763]),
        ("stat_shapiro_wilk", "stat_shapiro_wilk(x)", 1, 3, true, [0.9642857142857142, -0.35014975821962047, 0.6368868450289692, -0.45116327650651045]),
        ("stat_wilcoxon_signed", "stat_wilcoxon_signed(x, y)", 2, 3, true, [0, 0, 1, 0]),
        ("stat_dsr", "stat_dsr(returns, numTrials, srVar)", 3, 8, true, [0.7456871010973499, 0, 0.3872983346207417, -1.3691898846683985]),
        ("ts_var_coef", "ts_var_coef(panel, rows, cols, lag)", 4, 3, true, [0.4666666666666667, 0.2, 0.9333333333333333, 0.3333333333333333, 1, -0.3333333333333333]),
        ("ts_var_ic", "ts_var_ic(panel, rows, cols, lag)", 4, 3, true, [28.661735226521948, 26.31836270112655, 22.372355170447275, -8.330867613260974]),
        ("ts_eg_coint", "ts_eg_coint(y, x, maxLag)", 3, 3, true, [-4.625378802644096, 0.8452380952380952, 0.4166666666666667, -4.348246326530613]),
        ("ssm_kalman_1d_smooth", "ssm_kalman_1d_smooth(series, q, r, initX, initP)", 5, 3, true, [0.6666666666666666, 0.6666666666666666]),
        ("ssm_kf_loglik", "ssm_kf_loglik(y, m, f, h, q, r)", 6, 3, false, [-1.723657489421723]),
        ("rob_scale_qn", "rob_scale_qn(x)", 1, 3, false, [0.88622687384]),
        ("rob_scale_sn", "rob_scale_sn(x)", 1, 3, false, [2.2075026]),
        ("rob_quantile_reg", "rob_quantile_reg(y, x, rows, cols, tau)", 5, 3, true, [1, 2]),
    ];

    private static ExpressionCalculator.CalculatorBatchResult Run(string expr, CalculatorLimits? limits = null) =>
        ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(), new Dictionary<string, IReadOnlyList<decimal>>(),
            [new ExpressionCalculator.CalculatorBatchItem("r", expr)], limits ?? CalculatorLimits.Default)[0];

    [Theory]
    [InlineData("en-US")]
    [InlineData("ja-JP")]
    public void AllSlotsExecuteTheirPublishedExampleAndRejectInvalidKinds(string culture)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var entries = ExpressionCalculator.Functions;
            Assert.Equal(1136, entries.Count);
            Assert.Equal(264, entries.Count(f => f.Name.StartsWith("ind_", StringComparison.Ordinal)));
            for (int i = 0; i < Cases.Length; i++)
            {
                var test = Cases[i];
                var fn = entries[1120 + i];
                var meta = DslFunctionMetadataCatalog.Entries[fn.Name];
                Assert.Equal((test.Name, test.Signature, test.Arity, test.Arity),
                    (fn.Name, fn.Signature, fn.MinArguments, fn.MaxArguments));
                Assert.Equal(test.Category, (int)meta.Category);
                Assert.Equal(test.Array ? DslFunctionReturnKind.Array : DslFunctionReturnKind.Scalar, fn.ReturnKind);
                Assert.Equal(test.Array, CalculatorArrayFunctions.ReturnsArray(fn.Name));
                var result = Run(meta.Example);
                Assert.True(result.IsOk, $"{fn.Name}: {result.Error}");
                Assert.Equal(test.Array, result.IsArray);
                var values = result.ArrayValues ?? [result.ScalarValue];
                Assert.Equal(test.Expected.Length, values.Count);
                for (int j = 0; j < values.Count; j++)
                    Assert.InRange(Math.Abs((double)values[j] - test.Expected[j]), 0, Math.Max(1e-8, 1e-6 * Math.Abs(test.Expected[j])));
                string scalars = string.Join(",", Enumerable.Repeat("1", test.Arity));
                Assert.Equal(CalculatorErrorCode.DomainError, Run($"{fn.Name}({scalars})").Error?.Code);
                Assert.Equal(CalculatorErrorCode.WrongArgumentCount, Run($"{fn.Name}({scalars},1/0)").Error?.Code);
                if (test.Array)
                    Assert.True(Run($"sum({meta.Example})").IsOk, fn.Name);
            }
            var smoother = "ssm_kalman_1d_smooth";
            Assert.Contains("[non-causal]", DslFunctionMetadataCatalog.Entries[smoother].Summary);
            var ja = LocalizedDslFunctionCatalog.Load("ja")[smoother].Summary;
            Assert.Contains("[non-causal]", ja);
            // Japanese text for "non-causal".
            Assert.Contains("\u975E\u56E0\u679C", ja);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void V14OrderedMetadataAndJapaneseSummariesRemainByteIdentical()
    {
        var ja = LocalizedDslFunctionCatalog.Load("ja");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Field(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            hash.AppendData(Encoding.ASCII.GetBytes(bytes.Length.ToString(CultureInfo.InvariantCulture) + ":"));
            hash.AppendData(bytes);
        }
        for (int i = 0; i < 1120; i++)
        {
            var fn = ExpressionCalculator.Functions[i];
            var m = DslFunctionMetadataCatalog.Entries[fn.Name];
            Field(i.ToString(CultureInfo.InvariantCulture)); Field(fn.Name);
            Field(fn.MinArguments.ToString(CultureInfo.InvariantCulture)); Field(fn.MaxArguments.ToString(CultureInfo.InvariantCulture));
            Field(fn.Signature); Field(((int)m.ReturnKind).ToString(CultureInfo.InvariantCulture));
            Field(((int)m.Category).ToString(CultureInfo.InvariantCulture)); Field(m.Summary); Field(m.Example); Field(ja[fn.Name].Summary);
        }
        Assert.Equal("1346D91511F9F897E5F3A6061F6B700267989727BE09F85D844D3101B1F157B4", Convert.ToHexString(hash.GetHashAndReset()));
    }

    [Theory]
    [InlineData("mat_logdet([1], 1/0)", CalculatorErrorCode.DivisionByZero)]
    [InlineData("mat_logdet([1], 0)", CalculatorErrorCode.DomainError)]
    [InlineData("mat_logdet([1], 2)", CalculatorErrorCode.DimensionMismatch)]
    [InlineData("stat_shapiro_wilk([1,2,3])", CalculatorErrorCode.DomainError)]
    [InlineData("ts_eg_coint([1,3,5,7],[0,1,2,3],0)", CalculatorErrorCode.DivisionByZero)]
    [InlineData("ssm_kf_loglik([0],1,[2],1,[0],1)", CalculatorErrorCode.DomainError)]
    public void PublicErrorsPreserveEvaluationOrder(string expression, CalculatorErrorCode code) =>
        Assert.Equal(code, Run(expression).Error?.Code);

    [Fact]
    public void CallerArenaAndExecutionBudgetHaveDifferentDiagnostics()
    {
        var arena = new DslArrayArena(DslArrayArena.DefaultMaxArenaElements);
        try
        {
            Assert.True(arena.TryAllocate(3, out var h, out var sample));
            sample[0]=1; sample[1]=2; sample[2]=4;
            while (arena.Cursor < arena.Capacity)
                Assert.True(arena.TryAllocate(Math.Min(512, arena.Capacity-arena.Cursor), out _, out _));
            var b = DslExecutionBudget.Create(10000);
            Assert.False(CalculatorArrayFunctions.TryEvaluateV15("unknown", 3, [], ref b, ref arena, out _));
            DslValue[] args = [DslValue.FromArray(h)];
            Assert.True(CalculatorArrayFunctions.TryEvaluateV15("stat_shapiro_wilk", 3, args, ref b, ref arena, out var exhausted));
            Assert.Contains("requested=4", exhausted.Error!.Message);
            Assert.Equal(3, exhausted.Error.Position);
            b = DslExecutionBudget.Create(1);
            Assert.True(CalculatorArrayFunctions.TryEvaluateV15("stat_shapiro_wilk", 3, args, ref b, ref arena, out var budget));
            Assert.Equal(CalculatorErrorCode.BudgetExceeded, budget.Error!.Code);
            Assert.DoesNotContain("arena", budget.Error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally { arena.Dispose(); }
    }
}

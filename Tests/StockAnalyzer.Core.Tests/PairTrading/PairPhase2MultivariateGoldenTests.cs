#nullable enable

using System;
using System.IO;
using System.Text.Json;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairPhase2MultivariateGoldenTests
{
    [Fact]
    public void GoldenReference_SmallDenseLinearAlgebra_MatchesPythonWithinTolerance()
    {
        using JsonDocument doc = LoadGoldenDocument();
        double tol = doc.RootElement.GetProperty("tolerances").GetProperty("linearAlgebra").GetDouble();
        JsonElement suite = doc.RootElement.GetProperty("smallDenseLinearAlgebra");

        foreach (JsonElement spdCase in suite.GetProperty("spdCases").EnumerateArray())
        {
            int n = spdCase.GetProperty("n").GetInt32();
            double[] matA = ReadFlatMatrix(spdCase.GetProperty("matrixA"), out int rowsA, out int colsA);
            double[] matB = ReadFlatMatrix(spdCase.GetProperty("matrixB"), out int rowsB, out int colsB);
            double[] expectedL = ReadFlatMatrix(spdCase.GetProperty("choleskyL"), out _, out _);
            double[] expectedInvA = ReadFlatMatrix(spdCase.GetProperty("inverseA"), out _, out _);
            double[] expectedEigs = ReadDoubleArray(spdCase.GetProperty("generalizedEigenvaluesDesc"));

            Assert.Equal(n, rowsA);
            Assert.Equal(n, colsA);
            Assert.Equal(n, rowsB);
            Assert.Equal(n, colsB);

            double[] actualL = new double[n * n];
            Assert.True(SmallDenseLinearAlgebra.TryCholesky(matA, n, actualL));
            AssertArrayClose(expectedL, actualL, tol);

            double[] actualInvA = new double[n * n];
            Assert.True(SmallDenseLinearAlgebra.TryInvertSymmetricPositiveDefinite(matA, n, actualInvA));
            AssertArrayClose(expectedInvA, actualInvA, tol);

            double[] actualEigs = new double[n];
            double[] actualVecs = new double[n * n];
            Assert.True(SmallDenseLinearAlgebra.TryGeneralizedSymmetricEigen(matA, matB, n, actualEigs, actualVecs));
            AssertArrayClose(expectedEigs, actualEigs, tol);

            int vecIndex = 0;
            foreach (JsonElement expectedVecElem in spdCase.GetProperty("generalizedEigenvectorsL1").EnumerateArray())
            {
                double[] expectedVec = ReadDoubleArray(expectedVecElem);
                double[] actualVec = new double[n];
                for (int row = 0; row < n; row++)
                {
                    actualVec[row] = actualVecs[(row * n) + vecIndex];
                }

                Assert.True(SmallDenseLinearAlgebra.TryNormalizeL1SignPositive(actualVec));
                AssertArrayClose(expectedVec, actualVec, tol);
                vecIndex++;
            }
        }

        // Boundary cases: non-SPD indefinite and singular rank-deficient.
        JsonElement boundaries = suite.GetProperty("boundaryCases");

        JsonElement indef = boundaries.GetProperty("nonSpdIndefinite");
        int indefN = indef.GetProperty("n").GetInt32();
        double[] indefMat = ReadFlatMatrix(indef.GetProperty("matrix"), out _, out _);
        Assert.False(SmallDenseLinearAlgebra.TryCholesky(indefMat, indefN, new double[indefN * indefN]));

        JsonElement singular = boundaries.GetProperty("singularRankDeficient");
        int singN = singular.GetProperty("n").GetInt32();
        double[] singMat = ReadFlatMatrix(singular.GetProperty("matrix"), out _, out _);
        Assert.False(SmallDenseLinearAlgebra.TryCholesky(singMat, singN, new double[singN * singN]));
        Assert.False(SmallDenseLinearAlgebra.TryInvertSymmetricPositiveDefinite(singMat, singN, new double[singN * singN]));
    }

    [Fact]
    public void GoldenReference_MultivariateJohansen_MatchesPythonWithinTolerance()
    {
        using JsonDocument doc = LoadGoldenDocument();
        double tol = doc.RootElement.GetProperty("tolerances").GetProperty("johansen").GetDouble();
        JsonElement suite = doc.RootElement.GetProperty("multivariateJohansen");

        // Verify Osterwald-Lenum (1992) Table 0/1/2 critical values match Python table verbatim.
        VerifyCriticalTable(suite.GetProperty("criticalValueTables").GetProperty("detOrderMinus1Trace"), detOrder: -1, isTrace: true);
        VerifyCriticalTable(suite.GetProperty("criticalValueTables").GetProperty("detOrder0Trace"), detOrder: 0, isTrace: true);
        VerifyCriticalTable(suite.GetProperty("criticalValueTables").GetProperty("detOrder1Trace"), detOrder: 1, isTrace: true);
        VerifyCriticalTable(suite.GetProperty("criticalValueTables").GetProperty("detOrderMinus1MaxEigen"), detOrder: -1, isTrace: false);
        VerifyCriticalTable(suite.GetProperty("criticalValueTables").GetProperty("detOrder0MaxEigen"), detOrder: 0, isTrace: false);
        VerifyCriticalTable(suite.GetProperty("criticalValueTables").GetProperty("detOrder1MaxEigen"), detOrder: 1, isTrace: false);

        foreach (JsonElement testCase in suite.GetProperty("cases").EnumerateArray())
        {
            double[] logPrices = ReadFlatMatrix(testCase.GetProperty("logPrices"), out int obsCount, out int assetCount);
            JsonElement expected = testCase.GetProperty("expected");
            int detOrder = expected.GetProperty("detOrder").GetInt32();
            int arDiffLags = expected.GetProperty("arDiffLags").GetInt32();
            string[] symbols = BuildSymbols(assetCount);

            MultivariateJohansenResult actual = MultivariateJohansenKernel.Run(
                symbols,
                logPrices,
                obsCount,
                assetCount,
                detOrder,
                arDiffLags);

            Assert.Equal(expected.GetProperty("effectiveSampleSize").GetInt32(), actual.EffectiveSampleSize);
            Assert.Equal(expected.GetProperty("minRequiredT").GetInt32(), actual.MinRequiredObservations);

            Assert.Equal(HonestValueStatus.Calculated, actual.TraceRank95.Status);
            Assert.Equal(expected.GetProperty("traceRank95").GetInt32(), actual.TraceRank95.Value);
            Assert.Equal(expected.GetProperty("maxEigenRank95").GetInt32(), actual.MaxEigenRank95.Value);
            Assert.Equal(expected.GetProperty("consensusRank95").GetInt32(), actual.ConsensusRank95.Value);

            double[] expectedEigs = ReadDoubleArray(expected.GetProperty("eigenvalues"));
            double[] expectedTrace = ReadDoubleArray(expected.GetProperty("traceStatistics"));
            double[] expectedMaxEig = ReadDoubleArray(expected.GetProperty("maxEigenStatistics"));
            double[] expectedTraceCrit95 = ReadDoubleArray(expected.GetProperty("traceCriticalValues95"));
            double[] expectedMaxEigCrit95 = ReadDoubleArray(expected.GetProperty("maxEigenCriticalValues95"));

            Assert.Equal(assetCount, actual.EigenResults.Length);
            for (int r = 0; r < assetCount; r++)
            {
                MultivariateJohansenEigenResult row = actual.EigenResults[r];
                Assert.Equal(r, row.RankHypothesis);
                Assert.True(row.Eigenvalue.Value.HasValue);
                Assert.True(row.TraceStatistic.Value.HasValue);
                Assert.True(row.MaxEigenStatistic.Value.HasValue);

                AssertClose(expectedEigs[r], row.Eigenvalue.Value!.Value, tol);
                AssertClose(expectedTrace[r], row.TraceStatistic.Value!.Value, tol);
                AssertClose(expectedMaxEig[r], row.MaxEigenStatistic.Value!.Value, tol);
                AssertClose(expectedTraceCrit95[r], row.TraceCriticalValue95, 1e-12);
                AssertClose(expectedMaxEigCrit95[r], row.MaxEigenCriticalValue95, 1e-12);

                double[] expectedBeta = ReadDoubleArray(expected.GetProperty("cointegratingVectorsL1")[r]);
                double[] expectedAlpha = ReadDoubleArray(expected.GetProperty("adjustmentSpeeds")[r]);
                AssertArrayClose(expectedBeta, row.CointegratingVectorL1.AsSpan(), tol);
                AssertArrayClose(expectedAlpha, row.AdjustmentSpeeds.AsSpan(), tol);
            }
        }

        // Boundary cases: insufficient DoF and collinear series.
        JsonElement boundaries = suite.GetProperty("boundaryCases");

        JsonElement dofCase = boundaries.GetProperty("insufficientDof");
        double[] shortPrices = ReadFlatMatrix(dofCase.GetProperty("logPrices"), out int shortObs, out int shortAssets);
        MultivariateJohansenResult dofRes = MultivariateJohansenKernel.Run(
            BuildSymbols(shortAssets),
            shortPrices,
            shortObs,
            shortAssets,
            dofCase.GetProperty("detOrder").GetInt32(),
            dofCase.GetProperty("arDiffLags").GetInt32());
        Assert.Equal(HonestValueStatus.Unassessed, dofRes.ConsensusRank95.Status);
        Assert.Equal(PairTradingReasonCodes.JohansenInsufficientDof, dofRes.ConsensusRank95.Reason);

        JsonElement colCase = boundaries.GetProperty("collinearSeries");
        double[] colPrices = ReadFlatMatrix(colCase.GetProperty("logPrices"), out int colObs, out int colAssets);
        MultivariateJohansenResult colRes = MultivariateJohansenKernel.Run(
            BuildSymbols(colAssets),
            colPrices,
            colObs,
            colAssets,
            colCase.GetProperty("detOrder").GetInt32(),
            colCase.GetProperty("arDiffLags").GetInt32());
        Assert.Equal(HonestValueStatus.Unassessed, colRes.ConsensusRank95.Status);
        Assert.True(
            colRes.ConsensusRank95.Reason == PairTradingReasonCodes.SingularCovarianceMatrix
            || colRes.ConsensusRank95.Reason == PairTradingReasonCodes.CollinearSeries);
    }

    [Fact]
    public void GoldenReference_PcaEigenportfolios_MatchesPythonWithinTolerance()
    {
        using JsonDocument doc = LoadGoldenDocument();
        double tol = doc.RootElement.GetProperty("tolerances").GetProperty("pca").GetDouble();
        JsonElement suite = doc.RootElement.GetProperty("pcaEigenportfolios");

        foreach (JsonElement testCase in suite.GetProperty("cases").EnumerateArray())
        {
            double[] returns = ReadFlatMatrix(testCase.GetProperty("returns"), out int obsCount, out int assetCount);
            PcaMatrixMode mode = Enum.Parse<PcaMatrixMode>(testCase.GetProperty("mode").GetString()!, ignoreCase: false);
            int topComponents = testCase.GetProperty("topComponents").GetInt32();
            JsonElement expected = testCase.GetProperty("expected");

            PcaEigenportfolioResult actual = PcaAndFactorResidualKernel.RunPcaEigenportfolios(
                BuildSymbols(assetCount),
                returns,
                obsCount,
                assetCount,
                mode,
                topComponents);

            Assert.Equal(HonestValueStatus.Calculated, actual.TotalVariance.Status);
            AssertArrayClose(ReadDoubleArray(expected.GetProperty("assetStds")), actual.AssetStdDevs.AsSpan(), tol);
            AssertArrayClose(ReadDoubleArray(expected.GetProperty("eigenvalues")), actual.AllEigenvalues.AsSpan(), tol);
            AssertArrayClose(ReadDoubleArray(expected.GetProperty("explainedVarianceRatios")), actual.AllExplainedVarianceRatios.AsSpan(), tol);

            bool expectedNearDeg = expected.GetProperty("nearDegenerateWarning").GetBoolean();
            Assert.Equal(expectedNearDeg, actual.HasNearDegenerateEigenvalue);

            if (expectedNearDeg)
            {
                Assert.Contains(PcaAndFactorResidualKernel.PcaNearDegenerateEigenvalueWarning, actual.Warnings);
                Assert.Equal(expected.GetProperty("nearDegeneratePairIndices").GetArrayLength(), actual.NearDegeneratePairIndices.Length);
                for (int i = 0; i < actual.NearDegeneratePairIndices.Length; i++)
                {
                    Assert.Equal(expected.GetProperty("nearDegeneratePairIndices")[i].GetInt32(), actual.NearDegeneratePairIndices[i]);
                }

                // Non-degenerate leading eigenvector (index 0) is uniquely determined up to sign convention.
                AssertArrayClose(
                    ReadDoubleArray(expected.GetProperty("rawEigenvectorsTopL2")[0]),
                    actual.Components[0].RawEigenvectorL2.AsSpan(),
                    tol);
                AssertArrayClose(
                    ReadDoubleArray(expected.GetProperty("portfolioWeightsTopL1")[0]),
                    actual.Components[0].PortfolioWeightsL1.AsSpan(),
                    tol);
            }
            else
            {
                Assert.Empty(actual.Warnings);
                Assert.Equal(topComponents, actual.Components.Length);
                for (int c = 0; c < topComponents; c++)
                {
                    AssertArrayClose(
                        ReadDoubleArray(expected.GetProperty("rawEigenvectorsTopL2")[c]),
                        actual.Components[c].RawEigenvectorL2.AsSpan(),
                        tol);
                    AssertArrayClose(
                        ReadDoubleArray(expected.GetProperty("portfolioWeightsTopL1")[c]),
                        actual.Components[c].PortfolioWeightsL1.AsSpan(),
                        tol);
                    for (int i = 0; i < assetCount; i++)
                    {
                        double rawVal = actual.Components[c].RawEigenvectorL2[i];
                        if (rawVal != 0.0)
                        {
                            Assert.Equal(Math.Sign(rawVal), Math.Sign(actual.Components[c].PortfolioWeightsL1[i]));
                        }
                    }
                }
            }
        }

        // Boundary case: zero-variance asset in Correlation mode.
        JsonElement zeroCase = suite.GetProperty("boundaryCases").GetProperty("zeroVarianceAsset");
        double[] zeroReturns = ReadFlatMatrix(zeroCase.GetProperty("returns"), out int zObs, out int zAssets);
        PcaEigenportfolioResult zeroRes = PcaAndFactorResidualKernel.RunPcaEigenportfolios(
            BuildSymbols(zAssets),
            zeroReturns,
            zObs,
            zAssets,
            PcaMatrixMode.Correlation,
            zeroCase.GetProperty("topComponents").GetInt32());
        Assert.Equal(HonestValueStatus.Unassessed, zeroRes.TotalVariance.Status);
        Assert.Equal(PairTradingReasonCodes.ZeroVarianceAsset, zeroRes.TotalVariance.Reason);
    }

    [Fact]
    public void GoldenReference_FactorResidualRegressionAndOu_MatchesPythonWithinTolerance()
    {
        using JsonDocument doc = LoadGoldenDocument();
        double tol = doc.RootElement.GetProperty("tolerances").GetProperty("etfFactorResidualOu").GetDouble();
        JsonElement suite = doc.RootElement.GetProperty("etfFactorResidualOu");

        foreach (JsonElement testCase in suite.GetProperty("cases").EnumerateArray())
        {
            double[] assetReturns = ReadDoubleArray(testCase.GetProperty("assetReturns"));
            double[] factorReturns = ReadFlatMatrix(testCase.GetProperty("factorReturns"), out int obsCount, out int factorCount);
            JsonElement expected = testCase.GetProperty("expected");

            Assert.Equal(obsCount, assetReturns.Length);

            FactorResidualAssetResult actual = PcaAndFactorResidualKernel.RunSingleAssetFactorResidual(
                "7203-T",
                assetReturns,
                factorReturns,
                obsCount,
                factorCount);

            Assert.Equal(HonestValueStatus.Calculated, actual.ConditionNumber.Status);
            Assert.Equal(HonestValueStatus.Calculated, actual.Alpha.Status);
            Assert.Equal(HonestValueStatus.Calculated, actual.ResidualStdDev.Status);
            Assert.Equal(HonestValueStatus.Calculated, actual.LastCumulativeSpread.Status);

            AssertClose(expected.GetProperty("conditionNumber").GetDouble(), actual.ConditionNumber.Value!.Value, tol);
            AssertClose(expected.GetProperty("alpha").GetDouble(), actual.Alpha.Value!.Value, tol);
            AssertArrayClose(ReadDoubleArray(expected.GetProperty("betas")), actual.FactorBetas.AsSpan(), tol);
            AssertClose(expected.GetProperty("residualStd").GetDouble(), actual.ResidualStdDev.Value!.Value, tol);

            double[] expectedFirst5 = ReadDoubleArray(expected.GetProperty("first5CumulativeSpread"));
            double[] expectedLast5 = ReadDoubleArray(expected.GetProperty("last5CumulativeSpread"));
            AssertArrayClose(expectedFirst5, actual.CumulativeSpreadSeries.AsSpan(0, 5), tol);
            AssertArrayClose(expectedLast5, actual.CumulativeSpreadSeries.AsSpan(obsCount - 5, 5), tol);

            JsonElement expectedOu = expected.GetProperty("ou");
            Assert.NotNull(actual.OuDiagnostics);
            OuHalfLifeResult ou = actual.OuDiagnostics!;
            Assert.True(ou.IsMeanReverting);
            AssertClose(expectedOu.GetProperty("phi").GetDouble(), ou.Phi.Value!.Value, tol);
            AssertClose(expectedOu.GetProperty("halfLifeDays").GetDouble(), ou.HalfLifeTradingDays.Value!.Value, tol);
            AssertClose(expectedOu.GetProperty("theta").GetDouble(), ou.Theta!.Value!.Value, tol);
            AssertClose(expectedOu.GetProperty("muOu").GetDouble(), ou.MuOu!.Value!.Value, tol);
            AssertClose(expectedOu.GetProperty("sigmaEq").GetDouble(), ou.SigmaEq!.Value!.Value, tol);
            AssertClose(expectedOu.GetProperty("ouSScore").GetDouble(), ou.OuSScore!.Value!.Value, tol);
        }

        // Boundary case: collinear factors -> Unassessed("COLLINEAR_FACTORS").
        JsonElement colCase = suite.GetProperty("boundaryCases").GetProperty("collinearFactors");
        double[] colAsset = ReadDoubleArray(colCase.GetProperty("assetReturns"));
        double[] colFactors = ReadFlatMatrix(colCase.GetProperty("factorReturns"), out int cObs, out int cFactors);
        FactorResidualAssetResult colRes = PcaAndFactorResidualKernel.RunSingleAssetFactorResidual(
            "7203-T",
            colAsset,
            colFactors,
            cObs,
            cFactors);
        Assert.Equal(HonestValueStatus.Unassessed, colRes.ConditionNumber.Status);
        Assert.Equal(PairTradingReasonCodes.CollinearFactors, colRes.ConditionNumber.Reason);
        Assert.Equal(HonestValueStatus.Unassessed, colRes.Alpha.Status);
        Assert.Equal(PairTradingReasonCodes.CollinearFactors, colRes.Alpha.Reason);
    }

    private static void VerifyCriticalTable(JsonElement tableElement, int detOrder, bool isTrace)
    {
        int dimMinusR = 1;
        foreach (JsonElement row in tableElement.EnumerateArray())
        {
            double exp90 = row[0].GetDouble();
            double exp95 = row[1].GetDouble();
            double exp99 = row[2].GetDouble();
            (double c90, double c95, double c99) = isTrace
                ? MultivariateJohansenKernel.GetTraceCriticalValues(detOrder, dimMinusR)
                : MultivariateJohansenKernel.GetMaxEigenCriticalValues(detOrder, dimMinusR);
            AssertClose(exp90, c90, 1e-12);
            AssertClose(exp95, c95, 1e-12);
            AssertClose(exp99, c99, 1e-12);
            dimMinusR++;
        }

        Assert.Equal(11, dimMinusR);
    }

    private static JsonDocument LoadGoldenDocument()
    {
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "Assets",
            "PairTrading",
            "phase2b_multivariate_golden.json");
        Assert.True(File.Exists(path), $"Golden JSON not found at '{path}'.");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    private static string[] BuildSymbols(int count)
    {
        string[] symbols = new string[count];
        for (int i = 0; i < count; i++)
        {
            symbols[i] = $"SYM{i + 1}";
        }

        return symbols;
    }

    private static double[] ReadDoubleArray(JsonElement arrayElem)
    {
        int len = arrayElem.GetArrayLength();
        double[] result = new double[len];
        int i = 0;
        foreach (JsonElement item in arrayElem.EnumerateArray())
        {
            result[i++] = item.GetDouble();
        }

        return result;
    }

    private static double[] ReadFlatMatrix(JsonElement matrixElem, out int rows, out int cols)
    {
        rows = matrixElem.GetArrayLength();
        cols = rows > 0 ? matrixElem[0].GetArrayLength() : 0;
        double[] flat = new double[rows * cols];
        int r = 0;
        foreach (JsonElement rowElem in matrixElem.EnumerateArray())
        {
            int c = 0;
            foreach (JsonElement cell in rowElem.EnumerateArray())
            {
                flat[(r * cols) + c] = cell.GetDouble();
                c++;
            }

            r++;
        }

        return flat;
    }

    private static void AssertClose(double expected, double actual, double tolerance)
    {
        double diff = Math.Abs(expected - actual);
        Assert.True(
            diff <= tolerance,
            $"Expected {expected:G17} but got {actual:G17} (|diff|={diff:E3} > tol={tolerance:E3}).");
    }

    private static void AssertArrayClose(ReadOnlySpan<double> expected, ReadOnlySpan<double> actual, double tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            double diff = Math.Abs(expected[i] - actual[i]);
            Assert.True(
                diff <= tolerance,
                $"Index {i}: expected {expected[i]:G17} but got {actual[i]:G17} (|diff|={diff:E3} > tol={tolerance:E3}).");
        }
    }
}

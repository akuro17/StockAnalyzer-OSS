#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using StockAnalyzer.Core.Models.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairTradingModelTests
{
    [Fact]
    public void HonestValueStatus_HasExactlySixClosedValues()
    {
        HonestValueStatus[] values = Enum.GetValues<HonestValueStatus>();

        Assert.Equal(6, values.Length);
        Assert.Equal(0, (int)HonestValueStatus.Calculated);
        Assert.Equal(1, (int)HonestValueStatus.Parameterized);
        Assert.Equal(2, (int)HonestValueStatus.Unacquired);
        Assert.Equal(3, (int)HonestValueStatus.Unassessed);
        Assert.Equal(4, (int)HonestValueStatus.ExcludedPretax);
        Assert.Equal(5, (int)HonestValueStatus.NotApplicable);
    }

    [Fact]
    public void HonestValue_DoubleNullable_EnforcesPresentAndMissingInvariants()
    {
        HonestValue<double?> calculated = HonestValue<double?>.Calculated(1.25, "ols");
        Assert.True(calculated.HasValue);
        Assert.Equal(HonestValueStatus.Calculated, calculated.Status);
        Assert.Equal(1.25, calculated.Value);
        Assert.Equal("ols", calculated.Reason);
        Assert.False(HonestValue<double?>.IsMissingStatus(calculated.Status));

        HonestValue<double?> parameterized = HonestValue<double?>.Parameterized(15.0, "default_bps");
        Assert.True(parameterized.HasValue);
        Assert.Equal(HonestValueStatus.Parameterized, parameterized.Status);
        Assert.Equal(15.0, parameterized.Value);
        Assert.False(HonestValue<double?>.IsMissingStatus(parameterized.Status));

        HonestValue<double?> normalizedCalcZero = HonestValue<double?>.Calculated(-0.0);
        Assert.True(normalizedCalcZero.Value.HasValue);
        Assert.Equal(0.0, normalizedCalcZero.Value.Value);
        Assert.False(double.IsNegative(normalizedCalcZero.Value.Value));

        HonestValue<double?> normalizedParamZero = HonestValue<double?>.Parameterized(-0.0);
        Assert.True(normalizedParamZero.Value.HasValue);
        Assert.Equal(0.0, normalizedParamZero.Value.Value);
        Assert.False(double.IsNegative(normalizedParamZero.Value.Value));

        Assert.Throws<ArgumentNullException>(() => HonestValue<double?>.Calculated(null));
        Assert.Throws<ArgumentNullException>(() => HonestValue<double?>.Parameterized(null));
        Assert.Throws<ArgumentOutOfRangeException>(() => HonestValue<double?>.Calculated(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => HonestValue<double?>.Calculated(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => HonestValue<double?>.Parameterized(double.NegativeInfinity));

        HonestValue<double?>[] missing =
        {
            HonestValue<double?>.Unacquired("no_borrow_feed"),
            HonestValue<double?>.Unassessed("insufficient_samples"),
            HonestValue<double?>.ExcludedPretax("tax_out_of_scope"),
            HonestValue<double?>.NotApplicable("zero_downside_deviation"),
        };

        foreach (HonestValue<double?> item in missing)
        {
            Assert.False(item.HasValue);
            Assert.Null(item.Value);
            Assert.True(HonestValue<double?>.IsMissingStatus(item.Status));
        }
    }

    [Fact]
    public void HonestValue_MissingFactories_RejectNonNullableValueTypes()
    {
        Assert.Throws<InvalidOperationException>(() => HonestValue<double>.Unacquired("missing"));
        Assert.Throws<InvalidOperationException>(() => HonestValue<double>.Unassessed("missing"));
        Assert.Throws<InvalidOperationException>(() => HonestValue<decimal>.ExcludedPretax("missing"));
        Assert.Throws<InvalidOperationException>(() => HonestValue<int>.NotApplicable("missing"));
    }

    [Fact]
    public void HonestValue_DecimalNullableAndStringNullable_EnforcePresentAndMissingInvariants()
    {
        HonestValue<decimal?> decCalc = HonestValue<decimal?>.Calculated(123.45m);
        Assert.True(decCalc.HasValue);
        Assert.Equal(123.45m, decCalc.Value);
        Assert.Throws<ArgumentNullException>(() => HonestValue<decimal?>.Calculated(null));
        Assert.Throws<ArgumentNullException>(() => HonestValue<decimal?>.Parameterized(null));

        HonestValue<decimal?> decMissing = HonestValue<decimal?>.Unacquired("missing_price");
        Assert.False(decMissing.HasValue);
        Assert.Null(decMissing.Value);

        HonestValue<string?> strParam = HonestValue<string?>.Parameterized("JPY");
        Assert.True(strParam.HasValue);
        Assert.Equal("JPY", strParam.Value);
        Assert.Throws<ArgumentNullException>(() => HonestValue<string?>.Calculated(null));
        Assert.Throws<ArgumentNullException>(() => HonestValue<string?>.Parameterized(null));

        HonestValue<string?> strMissing = HonestValue<string?>.Unassessed("not_evaluated");
        Assert.False(strMissing.HasValue);
        Assert.Null(strMissing.Value);
    }

    [Fact]
    public void PairTradingDefaults_ExposesExpectedProvisionalConstantsAndSensitivityGrids()
    {
        Assert.Equal(20, PairTradingDefaults.DefaultZScoreWindow);
        Assert.Equal(5, PairTradingDefaults.MinZScoreWindow);
        Assert.Equal(252, PairTradingDefaults.MaxZScoreWindow);
        Assert.Equal(2.0, PairTradingDefaults.DefaultEntryZ);
        Assert.Equal(0.5, PairTradingDefaults.DefaultExitZ);
        Assert.Equal(3.5, PairTradingDefaults.DefaultStopZ);
        Assert.Equal(1.0, PairTradingDefaults.DefaultBiasZ);
        Assert.Equal(5, PairTradingDefaults.DefaultCooldownTradingDays);
        Assert.Equal(0, PairTradingDefaults.MinCooldownTradingDays);
        Assert.Equal(60, PairTradingDefaults.MaxCooldownTradingDays);
        Assert.Equal(0.05, PairTradingDefaults.DefaultMaxLotErrorRatio);
        Assert.Equal(0.50, PairTradingDefaults.MaxAllowedLotErrorRatio);
        Assert.Equal(10, PairTradingDefaults.DefaultMaxLotStepDownSteps);
        Assert.Equal(0, PairTradingDefaults.MinLotStepDownSteps);
        Assert.Equal(50, PairTradingDefaults.MaxLotStepDownSteps);
        Assert.Equal(2_000_000m, PairTradingDefaults.DefaultAllocatedGrossCapital);
        Assert.Equal(15.0, PairTradingDefaults.DefaultOneWayCostBps);
        Assert.Equal(3.0, PairTradingDefaults.DefaultAnnualBorrowRatePercent);
        Assert.Equal(new[] { 5.0, 15.0, 35.0 }, PairTradingDefaults.SensitivityOneWayCostBps.ToArray());
        Assert.Equal(new[] { 1.0, 3.0, 10.0 }, PairTradingDefaults.SensitivityAnnualBorrowRatesPercent.ToArray());
        Assert.Equal(0.05, PairTradingDefaults.DefaultBhFdrAlpha);
        Assert.Equal(1500, PairTradingDefaults.DefaultEngleGrangerMaxSampleSize);
        Assert.Equal(30, PairTradingDefaults.MinEngleGrangerSampleSize);
        Assert.Equal(1500, PairTradingDefaults.MaxEngleGrangerSampleSize);
        Assert.Equal(24, PairTradingDefaults.DefaultEngleGrangerMaxLagCap);
        Assert.Equal(1, PairTradingDefaults.DefaultJohansenArDiffLags);
        Assert.Equal(1, PairTradingDefaults.MinJohansenArDiffLags);
        Assert.Equal(10, PairTradingDefaults.MaxJohansenArDiffLags);
        Assert.Equal(0, PairTradingDefaults.JohansenDeterministicOrder);
        Assert.Equal(252, PairTradingDefaults.DefaultFormationLookbackDays);
        Assert.Equal(63, PairTradingDefaults.DefaultTradingPeriodDays);
        Assert.Equal(40, PairTradingDefaults.DefaultMaxHoldingTradingDays);
    }

    [Fact]
    public void PairTradingDefaults_ValidationMethods_AcceptValidAndRejectBoundaryViolations()
    {
        PairTradingDefaults.ValidateZThresholds(2.0, 0.5, 3.5, 1.0);
        PairTradingDefaults.ValidateZThresholds(2.0, 0.8, 3.5, 0.5);
        PairTradingDefaults.ValidateZThresholds(2.0, 0.0, 3.5, 0.5);
        PairTradingDefaults.ValidateZScoreWindow(5);
        PairTradingDefaults.ValidateZScoreWindow(252);
        PairTradingDefaults.ValidateCooldownDays(0);
        PairTradingDefaults.ValidateCooldownDays(60);
        PairTradingDefaults.ValidateLotParameters(0.05, 10);
        PairTradingDefaults.ValidateLotParameters(0.50, 0);
        PairTradingDefaults.ValidateLotParameters(0.50, 50);
        PairTradingDefaults.ValidateCostParameters(0.0, 0.0);
        PairTradingDefaults.ValidateCostParameters(15.0, 3.0);
        PairTradingDefaults.ValidateBhFdrAlpha(0.05);
        PairTradingDefaults.ValidateEngleGrangerSampleSize(30);
        PairTradingDefaults.ValidateEngleGrangerSampleSize(1500);
        PairTradingDefaults.ValidateJohansenArDiffLags(1);
        PairTradingDefaults.ValidateJohansenArDiffLags(10);

        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZThresholds(double.NaN, 0.5, 3.5, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZThresholds(2.0, -0.1, 3.5, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZThresholds(2.0, 0.0, 3.5, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZThresholds(2.0, 0.5, 3.5, -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZThresholds(1.5, 1.5, 3.5, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZThresholds(1.0, 0.5, 3.5, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZThresholds(2.0, 0.5, 2.0, 1.0));

        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZScoreWindow(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateZScoreWindow(253));

        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateCooldownDays(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateCooldownDays(61));

        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateLotParameters(0.0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateLotParameters(0.51, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateLotParameters(double.PositiveInfinity, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateLotParameters(0.05, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateLotParameters(0.05, 51));

        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateCostParameters(-0.1, 3.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateCostParameters(15.0, -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateCostParameters(double.NaN, 3.0));

        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateBhFdrAlpha(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateBhFdrAlpha(1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateBhFdrAlpha(double.NaN));

        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateEngleGrangerSampleSize(29));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateEngleGrangerSampleSize(1501));

        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateJohansenArDiffLags(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairTradingDefaults.ValidateJohansenArDiffLags(11));
    }

    [Theory]
    [InlineData(30, 9)]
    [InlineData(31, 9)]
    [InlineData(50, 11)]
    [InlineData(100, 12)]
    [InlineData(252, 16)]
    [InlineData(1000, 22)]
    [InlineData(1500, 24)]
    public void ComputeEngleGrangerMaxLag_MatchesSchwertFormulaAndCaps(int sampleSize, int expectedLag)
    {
        int actual = PairTradingDefaults.ComputeEngleGrangerMaxLag(sampleSize);
        Assert.Equal(expectedLag, actual);
    }

    [Fact]
    public void PairCanonicalKey_NormalizesOrdersAndRejectsInvalidInputs()
    {
        PairCanonicalKey key1 = PairCanonicalKey.Create(" msft ", "aapl");
        PairCanonicalKey key2 = PairCanonicalKey.Create("AAPL", "MSFT");

        Assert.Equal("AAPL", key1.SymbolA);
        Assert.Equal("MSFT", key1.SymbolB);
        Assert.Equal("AAPL__MSFT", key1.PairId);
        Assert.Equal(key1, key2);

        Assert.Throws<ArgumentException>(() => PairCanonicalKey.Create("", "MSFT"));
        Assert.Throws<ArgumentException>(() => PairCanonicalKey.Create("MSFT", "   "));
        Assert.Throws<ArgumentException>(() => PairCanonicalKey.Create("7203-t", " 7203-T "));
        Assert.Throws<ArgumentException>(() => PairCanonicalKey.Create("A__B", "MSFT"));
        Assert.Throws<ArgumentException>(() => PairCanonicalKey.Create("AA PL", "MSFT"));
        Assert.Throws<ArgumentException>(() => PairCanonicalKey.Create("AAPL\n", "MSFT"));
        Assert.Throws<ArgumentException>(() => PairCanonicalKey.Create("AAPL", "MS\tFT"));
    }

    [Fact]
    public void PairFsmState_HasExactlyNineStates_AndPriorityEscalationIsMonotonic()
    {
        PairFsmState[] states = Enum.GetValues<PairFsmState>();
        Assert.Equal(9, states.Length);
        Assert.Equal(0, (int)PairFsmState.Disabled);
        Assert.Equal(8, (int)PairFsmState.FlatReady);

        PairPendingExitPriority[] priorities = Enum.GetValues<PairPendingExitPriority>();
        foreach (PairPendingExitPriority current in priorities)
        {
            foreach (PairPendingExitPriority candidate in priorities)
            {
                PairPendingExitPriority escalated = current.Escalate(candidate);
                Assert.True(escalated >= current);
                Assert.True(escalated >= candidate);
                Assert.Equal(candidate > current ? candidate : current, escalated);
            }
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => ((PairPendingExitPriority)99).Escalate(PairPendingExitPriority.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairPendingExitPriority.None.Escalate((PairPendingExitPriority)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => ((PairPendingExitPriority)(-1)).Escalate(PairPendingExitPriority.StopLossExit));
        Assert.Throws<ArgumentOutOfRangeException>(() => PairPendingExitPriority.StopLossExit.Escalate((PairPendingExitPriority)(-1)));

        Assert.True(typeof(PairRawBar).IsValueType);
        Assert.True(typeof(DualPriceBar).IsValueType);
        Assert.True(typeof(PairRuntimeOrthogonalState).IsValueType);

        PairRuntimeOrthogonalState initial = PairRuntimeOrthogonalState.Initial;
        Assert.Equal(PairPositionSide.Flat, initial.PositionSide);
        Assert.Null(initial.EntryDate);
        Assert.Equal(PairPendingExitPriority.None, initial.PendingExitPriority);
        Assert.Equal(0m, initial.CumulativeBorrowCost);
        Assert.Equal(0m, initial.CumulativeNetDividends);
    }

    [Fact]
    public void PairTradingModels_HaveZeroJsonSerializationAttributes_AndZeroOutOfScopeSymbols()
    {
        const string targetNamespace = "StockAnalyzer.Core.Models.PairTrading";

        Assembly coreAssembly = typeof(PairTradingDefaults).Assembly;
        Type[] modelTypes = coreAssembly.GetTypes()
            .Where(t => string.Equals(t.Namespace, targetNamespace, StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(modelTypes);

        foreach (Type type in modelTypes)
        {
            AssertNoJsonSerializationAttributes(type.GetCustomAttributesData(), type.FullName ?? type.Name);

            foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                AssertNoJsonSerializationAttributes(prop.GetCustomAttributesData(), $"{type.Name}.{prop.Name}");
            }

            foreach (ConstructorInfo ctor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                AssertNoJsonSerializationAttributes(ctor.GetCustomAttributesData(), $"{type.Name}..ctor");
            }
        }
    }

    private static void AssertNoJsonSerializationAttributes(IList<CustomAttributeData> attributes, string memberDescription)
    {
        foreach (CustomAttributeData attr in attributes)
        {
            string? ns = attr.AttributeType.Namespace;
            if (string.Equals(ns, "System.Text.Json.Serialization", StringComparison.Ordinal)
                && attr.AttributeType.Name == "JsonIgnoreAttribute"
                && (string.Equals(memberDescription, "PairScreenRequest.FrozenByDiagnostics", StringComparison.Ordinal)
                    || string.Equals(memberDescription, "PairScreenResponse.FrozenBy", StringComparison.Ordinal)))
            {
                continue;
            }

            Assert.False(
                string.Equals(ns, "System.Text.Json.Serialization", StringComparison.Ordinal),
                $"Unexpected System.Text.Json.Serialization attribute '{attr.AttributeType.Name}' on '{memberDescription}'.");
        }
    }
}

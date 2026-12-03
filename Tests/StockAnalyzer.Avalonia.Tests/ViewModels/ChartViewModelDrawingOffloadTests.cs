using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.ViewModels;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class ChartViewModelDrawingOffloadTests
{
    [Fact]
    public void SsaProjectionObject_ExceedingCostThreshold_TriggersOffloadBelowCandleThreshold()
    {
        var ssa = new SsaProjectionObject
        {
            EmbeddingDimension = 20
        };

        // 200 candles < 1,024 candle threshold, but 20^2 * 200 = 80,000 >= 1,024 => offloads asynchronously.
        Assert.Equal(80_000L, ssa.EstimateComputationalCost(200));
        Assert.True(ChartViewModel.ShouldOffloadDeferredObject(ssa, candleCount: 200, asyncThreshold: 1_024));

        // When threshold exceeds estimated computational cost, stays synchronous cleanly.
        Assert.False(ChartViewModel.ShouldOffloadDeferredObject(ssa, candleCount: 200, asyncThreshold: 100_000));

        // Zero candles never offloads.
        Assert.False(ChartViewModel.ShouldOffloadDeferredObject(ssa, candleCount: 0, asyncThreshold: 1_024));
    }

    [Fact]
    public void LightweightDrawingObject_BelowCandleThreshold_StaysSynchronous()
    {
        var line = new TrendLineObject(
            new ChartPoint(System.DateTime.UnixEpoch, 100m),
            new ChartPoint(System.DateTime.UnixEpoch.AddDays(1), 105m));
        Assert.False(ChartViewModel.ShouldOffloadDeferredObject(line, candleCount: 200, asyncThreshold: 1_024));
        Assert.True(ChartViewModel.ShouldOffloadDeferredObject(line, candleCount: 1_024, asyncThreshold: 1_024));
    }

    [Fact]
    public void HeavyIndicatorGate_EvaluatesFeatureFlagAndOpsThreshold()
    {
        Assert.False(ChartViewModel.ShouldTriggerHeavyProgressGate(featureEnabled: false, estimatedOps: 10_000_000L));
        Assert.False(ChartViewModel.ShouldTriggerHeavyProgressGate(featureEnabled: true, estimatedOps: 4_999_999L));
        Assert.True(ChartViewModel.ShouldTriggerHeavyProgressGate(featureEnabled: true, estimatedOps: 5_000_000L));
    }

    [Fact]
    public void DismissAndCancelCommands_ResetBannerPropertiesCleanly()
    {
        using var vm = new ChartViewModel();
        vm.IsHeavyIndicatorCalculating = true;
        vm.HeavyIndicatorProgressText = "Calculating...";
        vm.IndicatorSoftWarningText = "Soft warning";
        vm.HasIndicatorSoftWarning = true;

        vm.CancelIndicatorCalculationCommand.Execute(null);
        Assert.False(vm.IsHeavyIndicatorCalculating);
        Assert.Equal(string.Empty, vm.HeavyIndicatorProgressText);
        Assert.True(vm.HasIndicatorSoftWarning);

        vm.DismissIndicatorWarningCommand.Execute(null);
        Assert.False(vm.HasIndicatorSoftWarning);
        Assert.Equal(string.Empty, vm.IndicatorSoftWarningText);
    }
}

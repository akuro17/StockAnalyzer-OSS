#nullable enable
using System;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class SearchMemoryBudgetAndLohTests
{
    [Fact]
    public void NormalizeTextCopyOnDifference_ReturnsOriginalReferenceForAlreadyNormalizedText()
    {
        string ascii = "Semiconductor AI 2026";
        string normAscii = TickerSearchTextNormalizer.NormalizeTextCopyOnDifference(ascii, out bool modAscii);
        Assert.False(modAscii);
        Assert.Same(ascii, normAscii);

        string fullwidth = "\uFF21\uFF29";
        string normFw = TickerSearchTextNormalizer.NormalizeTextCopyOnDifference(fullwidth, out bool modFw);
        Assert.True(modFw);
        Assert.Equal("AI", normFw);
    }

    [Fact]
    public void SearchMemoryBudgetCoordinator_HostLinkedBudgetEvictsLongTextThenDemotesLargestKnowledgeStore()
    {
        // Host working budget = 100 MiB -> total = 35 MiB, longText = 17.5 MiB
        long hostBudget = 100L * 1024L * 1024L;
        var coordinator = new SearchMemoryBudgetCoordinator(hostBudget);

        Assert.Equal((long)(hostBudget * 0.35), coordinator.Budget.EffectiveTotalBudgetBytes);
        Assert.Equal(coordinator.Budget.EffectiveTotalBudgetBytes / 2L, coordinator.Budget.EffectiveLongTextThresholdBytes);

        coordinator.ReportUsage(SearchStoreKind.Metadata, 10L * 1024L * 1024L);
        coordinator.ReportUsage(SearchStoreKind.Relations, 20L * 1024L * 1024L);
        SearchBudgetDecision decision = coordinator.ReportUsage(SearchStoreKind.Entities, 10L * 1024L * 1024L);

        // Total 40 MiB > 35 MiB -> evict long text and demote largest knowledge store (Relations = 20 MiB)
        Assert.True(decision.EvictMetadataLongText);
        Assert.Contains(SearchStoreKind.Relations, decision.DemotedKnowledgeStores);
        Assert.DoesNotContain(SearchStoreKind.Entities, decision.DemotedKnowledgeStores);
    }

    [Fact]
    public void SnapshotAdmission_RejectsOverlappingReservationsAndOverflowBeforeClaimingCapacity()
    {
        var coordinator = new SearchMemoryBudgetCoordinator(hostEffectiveWorkingBudgetBytes: 100);
        coordinator.ReportUsage(SearchStoreKind.Metadata, 10);
        Assert.Equal(35, coordinator.Budget.EffectiveTotalBudgetBytes);

        using IDisposable first = coordinator.ReserveSnapshot(20);
        using IDisposable exact = coordinator.ReserveSnapshot(5);
        Assert.Throws<KnowledgeSnapshotLimitException>(() => coordinator.ReserveSnapshot(1));
        Assert.Throws<KnowledgeSnapshotLimitException>(() => coordinator.ReserveSnapshot(long.MaxValue));

        exact.Dispose();
        exact.Dispose();
        Assert.Throws<KnowledgeSnapshotLimitException>(() => coordinator.ReserveSnapshot(6));
        using IDisposable retry = coordinator.ReserveSnapshot(5);
    }
}
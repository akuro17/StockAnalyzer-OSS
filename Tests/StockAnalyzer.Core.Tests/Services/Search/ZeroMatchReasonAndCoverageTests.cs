#nullable enable
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class ZeroMatchReasonAndCoverageTests
{
    [Fact]
    public void ZeroMatchReasonEvaluator_Enforces5StepExclusivePriority()
    {
        // Step 1: scopeRestricted && universeCount == 0 -> OutOfScope (never DataInsufficient)
        var s1 = new ZeroMatchDiagnosticOptions(true, 0, true, "unavailable", false, null, MetadataSnapshotIndexStatus.UnavailableEmpty, 0, false, 0, false, 0);
        Assert.Equal(ZeroMatchReason.OutOfScope, ZeroMatchReasonEvaluator.Evaluate(0, in s1));

        // Step 2: UnavailableEmpty -> DataInsufficient
        var s2 = new ZeroMatchDiagnosticOptions(false, 10, true, "ok", false, null, MetadataSnapshotIndexStatus.UnavailableEmpty, 10, false, 0, true, 5);
        Assert.Equal(ZeroMatchReason.DataInsufficient, ZeroMatchReasonEvaluator.Evaluate(0, in s2));

        // Step 3: scopeRestricted && checkOutOfScope && fullRegisteredMatchCount > 0 -> OutOfScope
        var s3 = new ZeroMatchDiagnosticOptions(true, 10, true, "ok", false, null, MetadataSnapshotIndexStatus.DiskIndexHit, 10, true, 2, true, 5);
        Assert.Equal(ZeroMatchReason.OutOfScope, ZeroMatchReasonEvaluator.Evaluate(0, in s3));

        // Step 4: aliasDictionaryLoaded && totalUnregisteredCandidateCount > 0 -> Unregistered
        var s4 = new ZeroMatchDiagnosticOptions(false, 10, true, "ok", false, null, MetadataSnapshotIndexStatus.DiskIndexHit, 10, false, 0, true, 3);
        Assert.Equal(ZeroMatchReason.Unregistered, ZeroMatchReasonEvaluator.Evaluate(0, in s4));

        // Step 5: NotMentioned
        var s5 = new ZeroMatchDiagnosticOptions(false, 10, true, "ok", false, null, MetadataSnapshotIndexStatus.DiskIndexHit, 10, false, 0, true, 0);
        Assert.Equal(ZeroMatchReason.NotMentioned, ZeroMatchReasonEvaluator.Evaluate(0, in s5));

        // Notes-only and symbol-only evidence is independent of metadata index availability.
        var notesOnly = s2 with { NeedsMetadata = false, NeedsNotes = true, NotesStatus = "ok", AliasDictionaryLoaded = false };
        Assert.Equal(ZeroMatchReason.NotMentioned, ZeroMatchReasonEvaluator.Evaluate(0, in notesOnly));
        var incomplete = s3 with { HasIncompleteRequestedEvidence = true };
        Assert.Equal(ZeroMatchReason.DataInsufficient, ZeroMatchReasonEvaluator.Evaluate(0, in incomplete));
        var notChecked = s3 with { CheckOutOfScope = false, AliasDictionaryLoaded = false };
        Assert.Equal(ZeroMatchReason.NotMentioned, ZeroMatchReasonEvaluator.Evaluate(0, in notChecked));

        // Matches > 0 -> null
        Assert.Null(ZeroMatchReasonEvaluator.Evaluate(1, in s5));
    }

    [Fact]
    public void CompareByRelevance_Respects6TupleTotalOrderAndTfCap100()
    {
        var emptyFields = ImmutableArray.Create(TickerSearchField.LongBusinessSummary);
        var emptyCounts = new Dictionary<TickerSearchField, int>();
        var emptySnips = ImmutableArray<TickerSearchSnippet>.Empty;

        var mHighCount = new TickerSearchMatch("BBBB", null, null, null, null, emptyFields, 500, 10, emptyCounts, emptySnips, MatchTier: 2, MinProximityGap: 5);
        var mCap100 = new TickerSearchMatch("AAAA", null, null, null, null, emptyFields, 100, 10, emptyCounts, emptySnips, MatchTier: 2, MinProximityGap: 5);

        // Both cap to 100 -> tie-break by Symbol Ordinal ASC -> AAAA precedes BBBB
        Assert.True(TickerSearchEngine.CompareByRelevance(mCap100, mHighCount) < 0);
    }
}
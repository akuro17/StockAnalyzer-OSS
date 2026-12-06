using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Notes;

public sealed class NoteBulkPlannerTests
{
    private static readonly IReadOnlySet<string> NoClear = ImmutableHashSet<string>.Empty;
    private static readonly DateTime BaseTime = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Local);

    private static NoteBulkItem Item(
        Guid? id = null,
        string body = "body",
        string? ticker = null,
        DateTime? catalyst = null,
        DateTime? anchor = null,
        TimeFrame? timeframe = null,
        IReadOnlySet<string>? clear = null,
        string? expectedRevision = null)
        => new(id ?? Guid.NewGuid(), body, ticker, catalyst, anchor, timeframe, clear ?? NoClear, expectedRevision);

    private static Note Existing(Guid id, string body = "body", bool isDeleted = false, string? ticker = null)
        => NoteDerivedFields.Apply(new Note(id, body, BaseTime, BaseTime)
        {
            IsDeleted = isDeleted,
            RelatedTicker = ticker,
        });

    [Fact]
    public void Step1_MissingAndCreatedHere_ReturnsRetiredNoteIdConflict()
    {
        var decision = NoteBulkPlanner.Decide(null, createdHere: true, mayModify: true, Item(), allowOverwriteWithoutRevision: true);

        Assert.Equal(NoteBulkDecisionKind.Conflict, decision.Kind);
        Assert.Equal(NoteBulkWire.Reasons.RetiredNoteId, decision.Reason);
    }

    [Fact]
    public void Step2_MissingWithImageToken_ReturnsInvalidArgumentImageTokenViolation()
    {
        string token = NoteImageTokenExtractor.Build(Guid.NewGuid());
        var decision = NoteBulkPlanner.Decide(null, createdHere: false, mayModify: true, Item(body: $"new {token}"), allowOverwriteWithoutRevision: true);

        Assert.Equal(NoteBulkDecisionKind.InvalidArgument, decision.Kind);
        Assert.Equal(NoteBulkWire.Reasons.ImageTokenViolation, decision.Reason);
    }

    [Fact]
    public void Step3_MissingWithoutImageToken_ReturnsCreated()
    {
        var decision = NoteBulkPlanner.Decide(null, createdHere: false, mayModify: false, Item(body: "fresh"), allowOverwriteWithoutRevision: false);

        Assert.Equal(NoteBulkDecisionKind.Created, decision.Kind);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void Step4_TrashedNote_TakesPrecedenceOverForbiddenAndRevision()
    {
        var id = Guid.NewGuid();
        var trashed = Existing(id, isDeleted: true);

        var decision = NoteBulkPlanner.Decide(trashed, createdHere: false, mayModify: false, Item(id, body: "changed"), allowOverwriteWithoutRevision: false);

        Assert.Equal(NoteBulkDecisionKind.Conflict, decision.Kind);
        Assert.Equal(NoteBulkWire.Reasons.InTrash, decision.Reason);
    }

    [Fact]
    public void Step5_NotMayModify_TakesPrecedenceOverImageTokenAndUnchanged()
    {
        var id = Guid.NewGuid();
        var existing = Existing(id, body: "app text");

        var decision = NoteBulkPlanner.Decide(existing, createdHere: false, mayModify: false, Item(id, body: "app text"), allowOverwriteWithoutRevision: true);

        Assert.Equal(NoteBulkDecisionKind.Forbidden, decision.Kind);
    }

    [Fact]
    public void Step6_ExistingWithDifferentImageTokenSet_ReturnsImageTokenViolation_WhileSameTokenSetPassesStep6()
    {
        var id = Guid.NewGuid();
        var img1 = Guid.NewGuid();
        var img2 = Guid.NewGuid();
        string t1 = NoteImageTokenExtractor.Build(img1);
        string t2 = NoteImageTokenExtractor.Build(img2);
        var existing = Existing(id, body: $"original {t1}");

        var added = NoteBulkPlanner.Decide(existing, createdHere: true, mayModify: true, Item(id, body: $"edited {t1} {t2}", expectedRevision: NoteRevision.Of(existing)), allowOverwriteWithoutRevision: false);
        var removed = NoteBulkPlanner.Decide(existing, createdHere: true, mayModify: true, Item(id, body: "edited", expectedRevision: NoteRevision.Of(existing)), allowOverwriteWithoutRevision: false);
        var keptSame = NoteBulkPlanner.Decide(existing, createdHere: true, mayModify: true, Item(id, body: $"moved {t1}", expectedRevision: NoteRevision.Of(existing)), allowOverwriteWithoutRevision: false);

        Assert.Equal(NoteBulkDecisionKind.InvalidArgument, added.Kind);
        Assert.Equal(NoteBulkWire.Reasons.ImageTokenViolation, added.Reason);
        Assert.Equal(NoteBulkDecisionKind.InvalidArgument, removed.Kind);
        Assert.Equal(NoteBulkWire.Reasons.ImageTokenViolation, removed.Reason);
        Assert.Equal(NoteBulkDecisionKind.Updated, keptSame.Kind);
        Assert.Equal($"moved {t1}", keptSame.MergedNote!.Body);
    }

    [Fact]
    public void Step8_UnchangedValues_SucceedsEvenWithWrongOrOmittedRevision()
    {
        var id = Guid.NewGuid();
        var existing = Existing(id, body: "same #tag", ticker: "7203-T");

        var wrongRev = NoteBulkPlanner.Decide(existing, createdHere: true, mayModify: true, Item(id, body: "same #tag", expectedRevision: "stale"), allowOverwriteWithoutRevision: false);
        var omittedRev = NoteBulkPlanner.Decide(existing, createdHere: true, mayModify: true, Item(id, body: "same #tag", expectedRevision: null), allowOverwriteWithoutRevision: false);

        Assert.Equal(NoteBulkDecisionKind.Unchanged, wrongRev.Kind);
        Assert.Equal(NoteBulkDecisionKind.Unchanged, omittedRev.Kind);
    }

    [Fact]
    public void Step9And10_RevisionMismatchAndRevisionRequiredAndAllowOverwrite()
    {
        var id = Guid.NewGuid();
        var existing = Existing(id, body: "old");

        var mismatch = NoteBulkPlanner.Decide(existing, createdHere: true, mayModify: true, Item(id, body: "new", expectedRevision: "wrong"), allowOverwriteWithoutRevision: true);
        var required = NoteBulkPlanner.Decide(existing, createdHere: true, mayModify: true, Item(id, body: "new", expectedRevision: null), allowOverwriteWithoutRevision: false);
        var optedIn = NoteBulkPlanner.Decide(existing, createdHere: true, mayModify: true, Item(id, body: "new", expectedRevision: null), allowOverwriteWithoutRevision: true);

        Assert.Equal(NoteBulkDecisionKind.Conflict, mismatch.Kind);
        Assert.Equal(NoteBulkWire.Reasons.RevisionMismatch, mismatch.Reason);
        Assert.Equal(NoteBulkDecisionKind.Conflict, required.Kind);
        Assert.Equal(NoteBulkWire.Reasons.RevisionRequired, required.Reason);
        Assert.Equal(NoteBulkDecisionKind.Updated, optedIn.Kind);
        Assert.Equal("new", optedIn.MergedNote!.Body);
    }

    [Fact]
    public void Step7And11_MergeAndClearFieldsDeriveHashtagsAndLinks()
    {
        var id = Guid.NewGuid();
        var existing = NoteDerivedFields.Apply(new Note(id, "old", BaseTime, BaseTime)
        {
            RelatedTicker = "7203-T",
            CatalystDate = new DateTime(2026, 12, 18),
            ChartTimeframe = TimeFrame.D1,
        });

        var clear = new HashSet<string>(StringComparer.Ordinal) { NoteClearFields.CatalystDate };
        var decision = NoteBulkPlanner.Decide(
            existing,
            createdHere: true,
            mayModify: true,
            Item(id, body: "updated #AI https://example.com", clear: clear, expectedRevision: NoteRevision.Of(existing)),
            allowOverwriteWithoutRevision: false);

        Assert.Equal(NoteBulkDecisionKind.Updated, decision.Kind);
        Assert.Equal("7203-T", decision.MergedNote!.RelatedTicker);
        Assert.Null(decision.MergedNote.CatalystDate);
        Assert.Equal(TimeFrame.D1, decision.MergedNote.ChartTimeframe);
        Assert.Equal(new[] { "ai" }, decision.MergedNote.Hashtags);
        Assert.Equal(new[] { "https://example.com/" }, decision.MergedNote.LinkUrls);
    }
}

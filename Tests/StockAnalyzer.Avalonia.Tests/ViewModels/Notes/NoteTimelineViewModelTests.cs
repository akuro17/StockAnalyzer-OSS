using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.Notes;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using static StockAnalyzer.Avalonia.Tests.TestHelpers.NoteTimelineTestFixture;
using StockAnalyzer.Avalonia.Views.Notes;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels.Notes;

// FakeDialogService/FakeWatchlistManager/FakeMarketDataProvider/FakeTickerStateStore, and the
// NoteTimelineViewModel construction helper (CreateTimelineAsync) itself, live in
// StockAnalyzer.Avalonia.Tests.TestHelpers.NoteTestDoubles.cs (sa_constraint_check Phase 2: shared
// across this file, NoteTimelineView_UnifiedSearchTests.cs, NoteDetailViewTests.cs,
// NoteTimelineView_ComposePanelTests.cs and NoteTimelineView_ReplyConnectorLineTests.cs via the
// `using static` import below). IDispatcherService uses the project-wide
// StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService.
[Collection("LocalizationSharedState")]
public class NoteTimelineViewModelTests
{
    public NoteTimelineViewModelTests() => LocalizationManager.Instance.Initialize("en");

    private static string CreateIsolatedTempDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_timeline_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        return tempDir;
    }

    private static readonly Func<NoteTimelineItemViewModel, Task> NoOpAsyncCallback = _ => Task.CompletedTask;
    private static readonly Action<NoteTimelineItemViewModel> NoOpItemCallback = _ => { };
    private static readonly Action<string> NoOpUrlCallback = _ => { };

    private static Note MakeNote(string body, DateTime createdAt, string? ticker = null, bool isPinned = false, ImmutableArray<string>? hashtags = null, ImmutableArray<string>? linkUrls = null) =>
        new(Guid.NewGuid(), body, createdAt, createdAt)
        {
            RelatedTicker = ticker,
            IsPinned = isPinned,
            Hashtags = hashtags ?? ImmutableArray<string>.Empty,
            LinkUrls = linkUrls ?? ImmutableArray<string>.Empty,
        };

    [Fact]
    public async Task RefreshAsync_SortsPinnedNotesFirst_ThenByCreatedAtDescendingWithinEachGroup()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);

            var oldUnpinned = MakeNote("old unpinned", new DateTime(2026, 8, 1));
            var newUnpinned = MakeNote("new unpinned", new DateTime(2026, 8, 10));
            var oldPinned = MakeNote("old pinned", new DateTime(2026, 8, 2), isPinned: true);
            var newPinned = MakeNote("new pinned", new DateTime(2026, 8, 12), isPinned: true);

            await noteRepository.CreateAsync(oldUnpinned);
            await noteRepository.CreateAsync(newUnpinned);
            await noteRepository.CreateAsync(oldPinned);
            await noteRepository.CreateAsync(newPinned);

            await timeline.RefreshAsync();

            var orderedIds = timeline.DisplayedNotes.Select(i => i.Note.Id).ToList();
            Assert.Equal(new[] { newPinned.Id, oldPinned.Id, newUnpinned.Id, oldUnpinned.Id }, orderedIds);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RefreshAsync_AppliesFilterCriteria_ChangesDisplayedCount()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);

            await noteRepository.CreateAsync(MakeNote("a", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("b", DateTime.Now, "9984.T"));
            await noteRepository.CreateAsync(MakeNote("c", DateTime.Now));

            await timeline.RefreshAsync();
            Assert.Equal(3, timeline.DisplayedNotes.Count);

            timeline.FilterCriteria = new NoteFilterCriteria { SelectedTickers = ImmutableHashSet.Create("7203.T") };
            await timeline.RefreshAsync();

            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal("a", timeline.DisplayedNotes[0].Note.Body);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RefreshAsync_ExcludesLogicallyDeletedNotes()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var active = MakeNote("active", DateTime.Now);
            var deleted = MakeNote("deleted", DateTime.Now);
            await noteRepository.CreateAsync(active);
            await noteRepository.CreateAsync(deleted);
            await noteRepository.SoftDeleteAsync(deleted.Id);

            await timeline.RefreshAsync();

            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal(active.Id, timeline.DisplayedNotes[0].Note.Id);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task ToggleExpandedCommand_FlipsStateAndSurvivesNextRefresh()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var note = MakeNote("body", DateTime.Now);
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            Assert.False(timeline.DisplayedNotes[0].IsExpanded);

            timeline.DisplayedNotes[0].ToggleExpandedCommand.Execute(null);
            Assert.True(timeline.DisplayedNotes[0].IsExpanded);

            // A later refresh rebuilds DisplayedNotes from scratch; the in-memory dictionary
            // (spec section 5.3: session-only, never persisted to disk) must restore the state.
            await timeline.RefreshAsync();

            Assert.True(timeline.DisplayedNotes[0].IsExpanded);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task TogglePinnedCommand_FlipsIsPinnedAndPersists()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var note = MakeNote("body", DateTime.Now);
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            await timeline.DisplayedNotes[0].TogglePinnedCommand.ExecuteAsync(null);

            var stored = await noteRepository.GetByIdAsync(note.Id);
            Assert.True(stored!.IsPinned);
            Assert.True(timeline.DisplayedNotes[0].Note.IsPinned);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task DeleteCommand_SoftDeletesNote_RemovesFromTimelineAndUpdatesCache()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var ticker = $"NOTE_TIMELINE_TEST_{Guid.NewGuid():N}";
            var note = MakeNote("body", DateTime.Now, ticker);
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            await timeline.DisplayedNotes[0].DeleteCommand.ExecuteAsync(null);

            Assert.Empty(timeline.DisplayedNotes);
            var stored = await noteRepository.GetByIdAsync(note.Id);
            Assert.True(stored!.IsDeleted);
            Assert.Null(UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task EditCommand_OpensEditorPreloadedWithNoteBody()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var note = MakeNote("original body", DateTime.Now);
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            Assert.Null(timeline.EditingNote);
            timeline.DisplayedNotes[0].EditCommand.Execute(null);

            Assert.NotNull(timeline.EditingNote);
            Assert.Equal("original body", timeline.EditingNote!.Body);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task QuoteCommand_OpensFreshEditor_AndSaveProducesNoteWithQuotedNoteIdSet()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var original = MakeNote("the original post", DateTime.Now);
            await noteRepository.CreateAsync(original);
            await timeline.RefreshAsync();

            Assert.Null(timeline.EditingNote);
            timeline.DisplayedNotes[0].QuoteCommand.Execute(null);

            Assert.NotNull(timeline.EditingNote);
            Assert.False(timeline.EditingNote!.IsEditingExistingNote);
            Assert.Equal(string.Empty, timeline.EditingNote.Body);

            timeline.EditingNote.Body = "quoting the original";
            await timeline.SaveEditCommand.ExecuteAsync(null);

            var quoteNote = await noteRepository.GetByIdAsync(
                timeline.DisplayedNotes.Single(n => n.Note.Body == "quoting the original").Note.Id);
            Assert.Equal(original.Id, quoteNote!.QuotedNoteId);
            Assert.Null(quoteNote.ParentNoteId);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task ReplyCommand_OpensFreshEditor_AndSaveProducesNoteWithParentNoteIdSet()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var parent = MakeNote("the parent post", DateTime.Now);
            await noteRepository.CreateAsync(parent);
            await timeline.RefreshAsync();

            Assert.Null(timeline.EditingNote);
            timeline.DisplayedNotes[0].ReplyCommand.Execute(null);

            Assert.NotNull(timeline.EditingNote);
            Assert.False(timeline.EditingNote!.IsEditingExistingNote);

            timeline.EditingNote.Body = "replying to the parent";
            await timeline.SaveEditCommand.ExecuteAsync(null);

            var replies = await noteRepository.GetRepliesAsync(parent.Id);
            Assert.Single(replies);
            Assert.Equal("replying to the parent", replies[0].Body);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RefreshAsync_ResolvesQuotedNotePreview_ForNotesThatQuoteAnExistingNote()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var quoted = MakeNote("the original post being quoted", new DateTime(2026, 8, 1, 9, 0, 0));
            await noteRepository.CreateAsync(quoted);
            var quoting = MakeNote("my take on it", new DateTime(2026, 8, 2, 10, 0, 0)) with { QuotedNoteId = quoted.Id };
            await noteRepository.CreateAsync(quoting);

            await timeline.RefreshAsync();

            var quotingItem = timeline.DisplayedNotes.Single(n => n.Note.Id == quoting.Id);
            Assert.True(quotingItem.IsQuote);
            Assert.True(quotingItem.HasQuotedNotePreview);
            Assert.False(quotingItem.QuotedNoteWasDeleted);
            Assert.Equal(quoted.Id, quotingItem.QuotedNotePreview!.Id);
            Assert.Equal("the original post being quoted", quotingItem.QuotedNotePreviewExcerpt);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RefreshAsync_SetsQuotedNoteWasDeleted_WhenTheQuotedNoteWasPermanentlyDeleted()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var quoted = MakeNote("will be purged", DateTime.Now);
            await noteRepository.CreateAsync(quoted);
            var quoting = MakeNote("quoting something now gone", DateTime.Now) with { QuotedNoteId = quoted.Id };
            await noteRepository.CreateAsync(quoting);

            await noteRepository.SoftDeleteAsync(quoted.Id);
            await noteRepository.PermanentlyDeleteAsync(quoted.Id);
            await timeline.RefreshAsync();

            var quotingItem = timeline.DisplayedNotes.Single(n => n.Note.Id == quoting.Id);
            Assert.True(quotingItem.IsQuote);
            Assert.True(quotingItem.QuotedNoteWasDeleted);
            Assert.False(quotingItem.HasQuotedNotePreview);
            Assert.Null(quotingItem.QuotedNotePreview);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RefreshAsync_OrdinaryNote_IsQuoteIsFalse()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var note = MakeNote("just a regular note", DateTime.Now);
            await noteRepository.CreateAsync(note);

            await timeline.RefreshAsync();

            var item = timeline.DisplayedNotes.Single(n => n.Note.Id == note.Id);
            Assert.False(item.IsQuote);
            Assert.False(item.HasQuotedNotePreview);
            Assert.False(item.QuotedNoteWasDeleted);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (Quote/Reply Chain fix request #2, 2nd round): a reply must always be
    /// grouped directly under the Note it replies to - here the reply is chronologically the newest
    /// post, but it must still be displayed right after (below) its parent, with the parent flagged
    /// to draw the connector line down to it, not floating at the top as an unrelated post.</summary>
    [Fact]
    public async Task RefreshAsync_GroupsReplyDirectlyUnderItsParent()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var parent = MakeNote("parent post", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(parent);
            var reply = MakeNote("reply post", new DateTime(2026, 8, 2)) with { ParentNoteId = parent.Id };
            await noteRepository.CreateAsync(reply);

            await timeline.RefreshAsync();

            // The reply is newer, but it is grouped directly under its parent instead of sorting above it.
            Assert.Equal(new[] { parent.Id, reply.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.True(timeline.DisplayedNotes[0].ConnectsDownToReplyCard);
            Assert.False(timeline.DisplayedNotes[1].ConnectsDownToReplyCard);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Fix request #2 (2nd round): a reply must connect to its parent even when another,
    /// chronologically-interleaved post exists - the reply is still moved to sit directly under its
    /// parent rather than staying in its natural CreatedAt-descending slot at the top.</summary>
    [Fact]
    public async Task RefreshAsync_GroupsReplyUnderItsParent_EvenWhenAnotherPostWasCreatedBetweenThem()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var parent = MakeNote("parent post", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(parent);
            var unrelated = MakeNote("unrelated post", new DateTime(2026, 8, 2));
            await noteRepository.CreateAsync(unrelated);
            var reply = MakeNote("reply post", new DateTime(2026, 8, 3)) with { ParentNoteId = parent.Id };
            await noteRepository.CreateAsync(reply);

            await timeline.RefreshAsync();

            // Roots (unrelated, parent) keep their normal CreatedAt-descending order; the reply is
            // pulled out of its own chronological slot to sit directly after its parent.
            Assert.Equal(new[] { unrelated.Id, parent.Id, reply.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.True(timeline.DisplayedNotes.Single(n => n.Note.Id == parent.Id).ConnectsDownToReplyCard);
            Assert.False(timeline.DisplayedNotes.Single(n => n.Note.Id == reply.Id).ConnectsDownToReplyCard);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Notes-only Settings & Thread Collapsing Task 5, docs/sa_implementation_plan);
    /// updated by sa_minimal_fix (bug-list item #2): a 5-post reply chain (root + 4 nested replies)
    /// exceeds the production-default ThreadCollapseThreshold(3) and 1+TailVisibleCount(3), so only
    /// the thread-starting root plus the last 2 posts are shown - B and C are omitted and the root
    /// (A) itself, not a reply, carries the collapse indicator with the correct hidden count.</summary>
    [Fact]
    public async Task RefreshAsync_LongReplyChain_CollapsesMiddleAndFlagsRootCard()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: new FakeNotesSettingsManager());
            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);
            var c = MakeNote("C", new DateTime(2026, 8, 3)) with { ParentNoteId = b.Id };
            await noteRepository.CreateAsync(c);
            var d = MakeNote("D", new DateTime(2026, 8, 4)) with { ParentNoteId = c.Id };
            await noteRepository.CreateAsync(d);
            var e = MakeNote("E", new DateTime(2026, 8, 5)) with { ParentNoteId = d.Id };
            await noteRepository.CreateAsync(e);

            await timeline.RefreshAsync();

            // B and C are omitted; only the root (A) and the last 2 replies (D, E) remain.
            Assert.Equal(new[] { a.Id, d.Id, e.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));

            var aItem = timeline.DisplayedNotes.Single(n => n.Note.Id == a.Id);
            Assert.True(aItem.HasCollapsedRepliesBelow);
            Assert.Equal(2, aItem.CollapsedReplyCount);
            Assert.False(aItem.ConnectsDownToReplyCard);

            foreach (var otherId in new[] { d.Id, e.Id })
            {
                Assert.False(timeline.DisplayedNotes.Single(n => n.Note.Id == otherId).HasCollapsedRepliesBelow);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Reply-Leaf Restriction & Deletion Tombstone, Task 4): a soft-deleted
    /// middle Note (B, between live A and C) must still render as a tombstone card - not vanish and
    /// orphan-promote C to root - and the solid connector line must still visually bridge A through
    /// the tombstone to C (ConnectsDownToReplyCard is a positional fact, independent of deletion
    /// status).</summary>
    [Fact]
    public async Task RefreshAsync_MiddleNoteDeleted_ShowsTombstoneAndKeepsChainVisuallyConnected()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);
            var c = MakeNote("C", new DateTime(2026, 8, 3)) with { ParentNoteId = b.Id };
            await noteRepository.CreateAsync(c);
            await noteRepository.SoftDeleteAsync(b.Id);

            await timeline.RefreshAsync();

            Assert.Equal(new[] { a.Id, b.Id, c.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));

            var aItem = timeline.DisplayedNotes.Single(n => n.Note.Id == a.Id);
            var bItem = timeline.DisplayedNotes.Single(n => n.Note.Id == b.Id);
            var cItem = timeline.DisplayedNotes.Single(n => n.Note.Id == c.Id);

            Assert.False(aItem.IsTombstone);
            Assert.True(bItem.IsTombstone);
            Assert.False(cItem.IsTombstone);

            Assert.True(aItem.ConnectsDownToReplyCard, "The connector line must still bridge A down to the tombstone.");
            Assert.True(bItem.ConnectsDownToReplyCard, "The connector line must still bridge the tombstone down to C.");

            // A already has a (tombstoned) reply occupying its position, so it must stay non-repliable;
            // the tombstone itself must never be repliable/quotable; C is the actual leaf.
            Assert.False(aItem.ReplyCommand.CanExecute(null));
            Assert.False(bItem.ReplyCommand.CanExecute(null));
            Assert.False(bItem.QuoteCommand.CanExecute(null));
            Assert.True(cItem.ReplyCommand.CanExecute(null));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Regression guard for the cascading-removal + reply-restoration requirement together:
    /// deleting the actual tail of a chain must remove its tombstone entirely (nothing survives below
    /// it) and make its former parent repliable again (spec: deleting the replied-to Note makes its parent repliable again).</summary>
    [Fact]
    public async Task RefreshAsync_TrailingNoteDeleted_CascadesAwayEntirely_AndParentBecomesRepliableAgain()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);
            await noteRepository.SoftDeleteAsync(b.Id);

            await timeline.RefreshAsync();

            Assert.Equal(new[] { a.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));

            var aItem = timeline.DisplayedNotes.Single(n => n.Note.Id == a.Id);
            Assert.False(aItem.IsTombstone);
            Assert.False(aItem.ConnectsDownToReplyCard);
            Assert.True(aItem.ReplyCommand.CanExecute(null), "Deleting A's only reply must make A repliable again.");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>A soft-deleted root Note with a surviving child must itself render as a tombstone
    /// "thread" (not silently disappear) so the child's continuity is preserved.</summary>
    [Fact]
    public async Task RefreshAsync_DeletedRootWithSurvivingChild_ShowsRootAsTombstone()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var root = MakeNote("root", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(root);
            var child = MakeNote("child", new DateTime(2026, 8, 2)) with { ParentNoteId = root.Id };
            await noteRepository.CreateAsync(child);
            await noteRepository.SoftDeleteAsync(root.Id);

            await timeline.RefreshAsync();

            Assert.Equal(new[] { root.Id, child.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.True(timeline.DisplayedNotes.Single(n => n.Note.Id == root.Id).IsTombstone);
            Assert.False(timeline.DisplayedNotes.Single(n => n.Note.Id == child.Id).IsTombstone);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>A soft-deleted root whose only child is also soft-deleted preserves no continuity for
    /// anything - the whole "thread" must be omitted entirely rather than showing an isolated
    /// tombstone with nothing under it.</summary>
    [Fact]
    public async Task RefreshAsync_DeletedRootWithNoSurvivingDescendants_OmitsTheWholeThread()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var root = MakeNote("root", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(root);
            var child = MakeNote("child", new DateTime(2026, 8, 2)) with { ParentNoteId = root.Id };
            await noteRepository.CreateAsync(child);
            await noteRepository.SoftDeleteAsync(root.Id);
            await noteRepository.SoftDeleteAsync(child.Id);

            var unrelated = MakeNote("unrelated live post", new DateTime(2026, 8, 3));
            await noteRepository.CreateAsync(unrelated);

            await timeline.RefreshAsync();

            Assert.Equal(new[] { unrelated.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Sanity check for the ordinary (no-deletion) case: only the chain's actual leaf is
    /// repliable, matching the confirmed "branching must be disabled...only the leaf article may be replied to" intent.</summary>
    [Fact]
    public async Task RefreshAsync_LiveChainWithNoDeletions_OnlyTheLeafIsRepliable()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);

            await timeline.RefreshAsync();

            Assert.False(timeline.DisplayedNotes.Single(n => n.Note.Id == a.Id).ReplyCommand.CanExecute(null));
            Assert.True(timeline.DisplayedNotes.Single(n => n.Note.Id == b.Id).ReplyCommand.CanExecute(null));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Companion to the above: with a custom TailVisibleCount(3), a 4-post chain exceeding
    /// ThreadCollapseThreshold(1) alone still has its root+tail window (1+3=4) already cover every
    /// post, so nothing would actually be hidden - BuildThreadedDisplayOrder's second guard
    /// (hiddenCount &gt; 0) must skip collapsing here rather than showing a collapse indicator with a
    /// hidden count of 0.</summary>
    [Fact]
    public async Task RefreshAsync_ChainExactlyCoveredByRootPlusTailWindow_DoesNotCollapse()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetThreadCollapseThreshold(1);
            notesSettingsManager.SetTailVisibleCount(3);
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);
            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);
            var c = MakeNote("C", new DateTime(2026, 8, 3)) with { ParentNoteId = b.Id };
            await noteRepository.CreateAsync(c);
            var d = MakeNote("D", new DateTime(2026, 8, 4)) with { ParentNoteId = c.Id };
            await noteRepository.CreateAsync(d);

            await timeline.RefreshAsync();

            Assert.Equal(new[] { a.Id, b.Id, c.Id, d.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.All(timeline.DisplayedNotes, item => Assert.False(item.HasCollapsedRepliesBelow));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Custom (lower) ThreadCollapseThreshold/TailVisibleCount settings must drive the
    /// collapsing decision, not just the production defaults exercised above.</summary>
    [Fact]
    public async Task RefreshAsync_WithCustomThreadCollapseSettings_CollapsesAtConfiguredThreshold()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetThreadCollapseThreshold(1);
            notesSettingsManager.SetTailVisibleCount(1);
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);
            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);
            var c = MakeNote("C", new DateTime(2026, 8, 3)) with { ParentNoteId = b.Id };
            await noteRepository.CreateAsync(c);

            await timeline.RefreshAsync();

            // threshold=1 (3 > 1) and root+tail=1+1=2 (3 > 2): collapses to root[A] + tail[C], B hidden.
            Assert.Equal(new[] { a.Id, c.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            var aItem = timeline.DisplayedNotes.Single(n => n.Note.Id == a.Id);
            Assert.True(aItem.HasCollapsedRepliesBelow);
            Assert.Equal(1, aItem.CollapsedReplyCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Fix request #2: the detail thread's ancestor/reply lists never show the connector line
    /// (user requirement: no line between cards on the individual page), even though the ancestor
    /// chain there is inherently sequential.</summary>
    [Fact]
    public async Task LoadDetailThread_NeverFlagsAncestorOrReplyCardsAsConnected()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var root = MakeNote("root", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(root);
            var middle = MakeNote("middle", new DateTime(2026, 8, 2)) with { ParentNoteId = root.Id };
            await noteRepository.CreateAsync(middle);
            var leaf = MakeNote("leaf", new DateTime(2026, 8, 3)) with { ParentNoteId = middle.Id };
            await noteRepository.CreateAsync(leaf);
            await timeline.RefreshAsync();

            timeline.DisplayedNotes.Single(n => n.Note.Id == leaf.Id).OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;

            Assert.All(timeline.DetailAncestorChain, i => Assert.False(i.ConnectsDownToReplyCard));
            Assert.All(timeline.DetailReplies, i => Assert.False(i.ConnectsDownToReplyCard));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 5: the individual detail page must remain the "escape hatch" for
    /// a collapsed thread (confirmed design decision - no re-expand affordance in the timeline
    /// itself), so it must never apply thread collapsing to its own ancestor/reply lists even under
    /// an aggressive ThreadCollapseThreshold/TailVisibleCount that would collapse the same chain in
    /// the main timeline.</summary>
    [Fact]
    public async Task LoadDetailThread_NeverCollapsesAncestorOrReplyChain_EvenUnderAggressiveThreadSettings()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetThreadCollapseThreshold(1);
            notesSettingsManager.SetTailVisibleCount(1);
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);
            var root = MakeNote("root", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(root);
            var middle = MakeNote("middle", new DateTime(2026, 8, 2)) with { ParentNoteId = root.Id };
            await noteRepository.CreateAsync(middle);
            var leaf = MakeNote("leaf", new DateTime(2026, 8, 3)) with { ParentNoteId = middle.Id };
            await noteRepository.CreateAsync(leaf);
            await timeline.RefreshAsync();

            timeline.DisplayedNotes.Single(n => n.Note.Id == leaf.Id).OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;

            Assert.Equal(new[] { root.Id, middle.Id }, timeline.DetailAncestorChain.Select(i => i.Note.Id));
            Assert.All(timeline.DetailAncestorChain, i => Assert.False(i.HasCollapsedRepliesBelow));
            Assert.All(timeline.DetailReplies, i => Assert.False(i.HasCollapsedRepliesBelow));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task OpenDetailCommand_SetsSelectedDetailItemToTheClickedCard()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var note = MakeNote("detail target", DateTime.Now);
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            Assert.Null(timeline.SelectedDetailItem);
            timeline.DisplayedNotes[0].OpenDetailCommand.Execute(null);

            Assert.NotNull(timeline.SelectedDetailItem);
            Assert.Equal(note.Id, timeline.SelectedDetailItem!.Note.Id);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task BackToListCommand_ClearsSelectedDetailItem()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("detail target", DateTime.Now));
            await timeline.RefreshAsync();

            timeline.DisplayedNotes[0].OpenDetailCommand.Execute(null);
            Assert.NotNull(timeline.SelectedDetailItem);

            timeline.BackToListCommand.Execute(null);

            Assert.Null(timeline.SelectedDetailItem);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_improve (Note Tab Polish, Task 4): the posted-Notes timeline list must not be
    /// visible while either the inline compose/edit panel or the individual detail page is showing
    /// instead - IsTimelineListVisible is the single computed source of truth the View binds to.</summary>
    [Fact]
    public async Task IsTimelineListVisible_IsTrueByDefault()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, _, _) = await CreateTimelineAsync(tempDir);

            Assert.True(timeline.IsTimelineListVisible);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task IsTimelineListVisible_IsFalse_WhileComposing_AndTrueAgainAfterCancelEdit()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, _, _) = await CreateTimelineAsync(tempDir);

            timeline.BeginCreateCommand.Execute(null);
            Assert.False(timeline.IsTimelineListVisible);

            timeline.CancelEditCommand.Execute(null);
            Assert.True(timeline.IsTimelineListVisible);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task IsTimelineListVisible_IsFalse_WhileDetailPageOpen_AndTrueAgainAfterBackToList()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("detail target", DateTime.Now));
            await timeline.RefreshAsync();

            timeline.DisplayedNotes[0].OpenDetailCommand.Execute(null);
            Assert.False(timeline.IsTimelineListVisible);

            timeline.BackToListCommand.Execute(null);
            Assert.True(timeline.IsTimelineListVisible);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task OpenDetailCommand_PopulatesDetailAncestorChain_RootFirst_ForAThreeLevelReplyChain()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var root = MakeNote("root post", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(root);
            var middle = MakeNote("middle reply", new DateTime(2026, 8, 2)) with { ParentNoteId = root.Id };
            await noteRepository.CreateAsync(middle);
            var leaf = MakeNote("leaf reply", new DateTime(2026, 8, 3)) with { ParentNoteId = middle.Id };
            await noteRepository.CreateAsync(leaf);
            await timeline.RefreshAsync();

            var leafItem = timeline.DisplayedNotes.Single(n => n.Note.Id == leaf.Id);
            leafItem.OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;

            Assert.Equal(new[] { root.Id, middle.Id }, timeline.DetailAncestorChain.Select(i => i.Note.Id));
            Assert.Empty(timeline.DetailReplies);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task OpenDetailCommand_PopulatesDetailReplies_OldestFirst()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var parent = MakeNote("parent post", DateTime.Now);
            await noteRepository.CreateAsync(parent);
            var earlierReply = MakeNote("earlier reply", new DateTime(2026, 8, 1)) with { ParentNoteId = parent.Id };
            var laterReply = MakeNote("later reply", new DateTime(2026, 8, 10)) with { ParentNoteId = parent.Id };
            await noteRepository.CreateAsync(earlierReply);
            await noteRepository.CreateAsync(laterReply);
            await timeline.RefreshAsync();

            var parentItem = timeline.DisplayedNotes.Single(n => n.Note.Id == parent.Id);
            parentItem.OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;

            Assert.Equal(new[] { earlierReply.Id, laterReply.Id }, timeline.DetailReplies.Select(i => i.Note.Id));
            Assert.Empty(timeline.DetailAncestorChain);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (bug-list item #3a/#3b): NoteRepository.GetRepliesAsync only returns
    /// the direct (one level) replies to a Note, so opening the root's detail page used to show only
    /// "middle" and stop there - "leaf" was entirely invisible from the individual page even though
    /// it's part of the same connected thread. The whole descendant chain must now be reachable from
    /// a single detail page.</summary>
    [Fact]
    public async Task OpenDetailCommand_PopulatesDetailReplies_WithEntireNestedReplyChain_NotJustDirectChildren()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var root = MakeNote("root post", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(root);
            var middle = MakeNote("middle reply", new DateTime(2026, 8, 2)) with { ParentNoteId = root.Id };
            await noteRepository.CreateAsync(middle);
            var leaf = MakeNote("leaf reply", new DateTime(2026, 8, 3)) with { ParentNoteId = middle.Id };
            await noteRepository.CreateAsync(leaf);
            await timeline.RefreshAsync();

            var rootItem = timeline.DisplayedNotes.Single(n => n.Note.Id == root.Id);
            rootItem.OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;

            Assert.Equal(new[] { middle.Id, leaf.Id }, timeline.DetailReplies.Select(i => i.Note.Id));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Reply-Leaf Restriction & Deletion Tombstone, Task 5): a soft-deleted
    /// ancestor used to leak its real Body unfiltered into DetailAncestorChain (GetAncestorChainAsync
    /// never filtered IsDeleted) - it must now render as a tombstone (IsTombstone=true) instead, and
    /// - like every ancestor - never be repliable (it always has a child: the next ancestor, or the
    /// focal Note itself).</summary>
    [Fact]
    public async Task OpenDetailCommand_DeletedAncestor_RendersAsTombstone_NeverRepliable()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var root = MakeNote("root post", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(root);
            await noteRepository.SoftDeleteAsync(root.Id);
            var leaf = MakeNote("leaf reply", new DateTime(2026, 8, 2)) with { ParentNoteId = root.Id };
            await noteRepository.CreateAsync(leaf);
            await timeline.RefreshAsync();

            timeline.DisplayedNotes.Single(n => n.Note.Id == leaf.Id).OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;

            var rootAncestorItem = timeline.DetailAncestorChain.Single(i => i.Note.Id == root.Id);
            Assert.True(rootAncestorItem.IsTombstone);
            Assert.False(rootAncestorItem.ReplyCommand.CanExecute(null));
            Assert.False(rootAncestorItem.QuoteCommand.CanExecute(null));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>A soft-deleted reply in the middle of the detail page's own reply chain must still
    /// render (as a tombstone) so the deeper reply below it stays reachable, mirroring the main
    /// timeline's equivalent behavior (Task 4) but via GetRepliesIncludingDeletedAsync instead of
    /// GetRepliesAsync.</summary>
    [Fact]
    public async Task OpenDetailCommand_MiddleReplyDeleted_ShowsTombstoneAndKeepsDeeperReplyReachable()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var focal = MakeNote("focal", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(focal);
            var middle = MakeNote("middle", new DateTime(2026, 8, 2)) with { ParentNoteId = focal.Id };
            await noteRepository.CreateAsync(middle);
            var deep = MakeNote("deep", new DateTime(2026, 8, 3)) with { ParentNoteId = middle.Id };
            await noteRepository.CreateAsync(deep);
            await noteRepository.SoftDeleteAsync(middle.Id);
            await timeline.RefreshAsync();

            timeline.DisplayedNotes.Single(n => n.Note.Id == focal.Id).OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;

            Assert.Equal(new[] { middle.Id, deep.Id }, timeline.DetailReplies.Select(i => i.Note.Id));
            var middleItem = timeline.DetailReplies.Single(i => i.Note.Id == middle.Id);
            var deepItem = timeline.DetailReplies.Single(i => i.Note.Id == deep.Id);
            Assert.True(middleItem.IsTombstone);
            Assert.False(middleItem.ReplyCommand.CanExecute(null));
            Assert.False(deepItem.IsTombstone);
            Assert.True(deepItem.ReplyCommand.CanExecute(null));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Regression guard for the cascading-removal requirement applied to the detail page's own
    /// reply chain: a trailing deleted reply with nothing below it must vanish from DetailReplies
    /// entirely rather than showing an orphaned tombstone.</summary>
    [Fact]
    public async Task OpenDetailCommand_TrailingReplyDeleted_CascadesAwayFromDetailReplies()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var focal = MakeNote("focal", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(focal);
            var reply = MakeNote("reply", new DateTime(2026, 8, 2)) with { ParentNoteId = focal.Id };
            await noteRepository.CreateAsync(reply);
            await noteRepository.SoftDeleteAsync(reply.Id);
            await timeline.RefreshAsync();

            timeline.DisplayedNotes.Single(n => n.Note.Id == focal.Id).OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;

            Assert.Empty(timeline.DetailReplies);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (bug-list item #3c): SelectedDetailItem used to be assigned the exact
    /// same NoteTimelineItemViewModel instance rendered in the main list, so a card's
    /// ConnectsDownToReplyCard flag (true there because its reply sits directly below it) leaked into
    /// the detail page too, drawing a stray connector line under the focal card.</summary>
    [Fact]
    public async Task OpenDetailCommand_NeverCarriesOverConnectsDownToReplyCardFromTheMainListCard()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var parent = MakeNote("parent post", DateTime.Now);
            await noteRepository.CreateAsync(parent);
            var reply = MakeNote("a reply", DateTime.Now) with { ParentNoteId = parent.Id };
            await noteRepository.CreateAsync(reply);
            await timeline.RefreshAsync();

            var parentItem = timeline.DisplayedNotes.Single(n => n.Note.Id == parent.Id);
            Assert.True(parentItem.ConnectsDownToReplyCard);

            parentItem.OpenDetailCommand.Execute(null);

            Assert.NotNull(timeline.SelectedDetailItem);
            Assert.False(timeline.SelectedDetailItem!.ConnectsDownToReplyCard, "SelectedDetailItem must not carry over ConnectsDownToReplyCard from the main list's own card instance.");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (bug-list item #3c): same leak as above, but for the collapsed-thread
    /// dotted indicator - opening the detail page of the head card of a collapsed thread used to
    /// still show the collapse indicator there too, even though the detail page always renders a
    /// thread in full (no collapsing).</summary>
    [Fact]
    public async Task OpenDetailCommand_NeverCarriesOverHasCollapsedRepliesBelowFromTheMainListCard()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: new FakeNotesSettingsManager());
            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);
            var c = MakeNote("C", new DateTime(2026, 8, 3)) with { ParentNoteId = b.Id };
            await noteRepository.CreateAsync(c);
            var d = MakeNote("D", new DateTime(2026, 8, 4)) with { ParentNoteId = c.Id };
            await noteRepository.CreateAsync(d);
            var e = MakeNote("E", new DateTime(2026, 8, 5)) with { ParentNoteId = d.Id };
            await noteRepository.CreateAsync(e);
            await timeline.RefreshAsync();

            var aItem = timeline.DisplayedNotes.Single(n => n.Note.Id == a.Id);
            Assert.True(aItem.HasCollapsedRepliesBelow);

            aItem.OpenDetailCommand.Execute(null);

            Assert.NotNull(timeline.SelectedDetailItem);
            Assert.False(timeline.SelectedDetailItem!.HasCollapsedRepliesBelow, "SelectedDetailItem must not carry over HasCollapsedRepliesBelow from the main list's own card instance.");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task BackToListCommand_ClearsDetailAncestorChainAndReplies()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var parent = MakeNote("parent post", DateTime.Now);
            await noteRepository.CreateAsync(parent);
            var reply = MakeNote("a reply", DateTime.Now) with { ParentNoteId = parent.Id };
            await noteRepository.CreateAsync(reply);
            await timeline.RefreshAsync();

            timeline.DisplayedNotes.Single(n => n.Note.Id == parent.Id).OpenDetailCommand.Execute(null);
            await timeline.DetailThreadLoadTask!;
            Assert.NotEmpty(timeline.DetailReplies);

            timeline.BackToListCommand.Execute(null);

            Assert.Empty(timeline.DetailAncestorChain);
            Assert.Empty(timeline.DetailReplies);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task ViewChartCommand_ForNoteWithTickerAndExplicitAnchor_BroadcastsNoteChartJumpRequestedMessage()
    {
        var tempDir = CreateIsolatedTempDirectory();
        var probe = new object();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var anchorDate = new DateTime(2026, 8, 1);
            var note = new Note(Guid.NewGuid(), "body", DateTime.Now, DateTime.Now)
            {
                RelatedTicker = "7203.T",
                ChartAnchorDate = anchorDate,
                ChartTimeframe = TimeFrame.W1,
            };
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            NoteChartJumpRequestedMessage? received = null;
            WeakReferenceMessenger.Default.Register<NoteChartJumpRequestedMessage>(probe, (r, m) => received = m);

            timeline.DisplayedNotes[0].ViewChartCommand.Execute(null);

            Assert.NotNull(received);
            Assert.Equal("7203.T", received!.Ticker);
            Assert.Equal(anchorDate, received.AnchorDate);
            Assert.Equal(TimeFrame.W1, received.Timeframe);
        }
        finally
        {
            WeakReferenceMessenger.Default.Unregister<NoteChartJumpRequestedMessage>(probe);
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task ViewChartCommand_WithoutExplicitAnchorOrTimeframe_DefaultsToCreatedAtDateAndDaily()
    {
        var tempDir = CreateIsolatedTempDirectory();
        var probe = new object();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var createdAt = new DateTime(2026, 8, 12, 16, 32, 0);
            var note = new Note(Guid.NewGuid(), "body", createdAt, createdAt) { RelatedTicker = "9984.T" };
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            NoteChartJumpRequestedMessage? received = null;
            WeakReferenceMessenger.Default.Register<NoteChartJumpRequestedMessage>(probe, (r, m) => received = m);

            timeline.DisplayedNotes[0].ViewChartCommand.Execute(null);

            Assert.NotNull(received);
            Assert.Equal(createdAt.Date, received!.AnchorDate); // spec section 3: falls back to CreatedAt's date
            Assert.Equal(TimeFrame.D1, received.Timeframe);
        }
        finally
        {
            WeakReferenceMessenger.Default.Unregister<NoteChartJumpRequestedMessage>(probe);
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task ViewChartCommand_ForNoteWithoutRelatedTicker_CanExecuteIsFalse()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("body without a ticker", DateTime.Now));
            await timeline.RefreshAsync();

            Assert.False(timeline.DisplayedNotes[0].ViewChartCommand.CanExecute(null));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task BeginCreateThenSaveEdit_AddsNewNoteToTimeline()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, _, _) = await CreateTimelineAsync(tempDir);
            await timeline.RefreshAsync();
            Assert.Empty(timeline.DisplayedNotes);

            timeline.BeginCreateCommand.Execute(null);
            Assert.NotNull(timeline.EditingNote);
            timeline.EditingNote!.Body = "brand new note";

            await timeline.SaveEditCommand.ExecuteAsync(null);

            Assert.Null(timeline.EditingNote);
            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal("brand new note", timeline.DisplayedNotes[0].Note.Body);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Regression test for fix request #1/#4 (3rd round): RefreshAsync's ContinueWith(...,
    /// TaskScheduler.Default) starts RefreshCoreAsync off the UI thread, so mutating DisplayedNotes
    /// (bound to the timeline's ItemsControl) must be routed through IDispatcherService.PostAsync
    /// rather than done directly - a single Note appeared to double-post, and deleting either "copy"
    /// deleted the one real underlying Note, because Avalonia's CollectionChanged handling doesn't
    /// reliably reflect off-thread mutations. This asserts the dispatcher is actually used (not just
    /// that the end state happens to be correct, which the synchronous SynchronousDispatcherService
    /// would satisfy even without routing through it).</summary>
    [Fact]
    public async Task RefreshAsync_RoutesDisplayedNotesRebuildThroughDispatcher()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var dispatcherService = new SynchronousDispatcherService();
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, dispatcherService: dispatcherService);
            await noteRepository.CreateAsync(MakeNote("dispatcher regression check", DateTime.Now));

            var callCountBefore = dispatcherService.PostAsyncCallCount;
            await timeline.RefreshAsync();

            Assert.True(dispatcherService.PostAsyncCallCount > callCountBefore);
            Assert.Single(timeline.DisplayedNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task SaveEditCommand_WhenExecutedTwiceConcurrently_AddsOnlyOneNoteToTimeline()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, _, _) = await CreateTimelineAsync(tempDir);
            await timeline.RefreshAsync();
            timeline.BeginCreateCommand.Execute(null);
            timeline.EditingNote!.Body = "double-click regression check";

            // Simulates a rapid double-click on the compose panel's Save button.
            var firstCall = timeline.SaveEditCommand.ExecuteAsync(null);
            var secondCall = timeline.SaveEditCommand.ExecuteAsync(null);
            await Task.WhenAll(firstCall, secondCall);
            await timeline.RefreshAsync();

            Assert.Single(timeline.DisplayedNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task SaveEditCommand_WithBlankBody_KeepsEditorOpenAndDoesNotAddNote()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, _, _) = await CreateTimelineAsync(tempDir);
            timeline.BeginCreateCommand.Execute(null);
            timeline.EditingNote!.Body = "   ";

            await timeline.SaveEditCommand.ExecuteAsync(null);

            Assert.NotNull(timeline.EditingNote);
            Assert.Empty(timeline.DisplayedNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task NDB05_OuterSaveRequiresTheCurrentChildToBeEligible()
    {
        using var f = await Nt02Fixture.CreateAsync();
        Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));
        f.Timeline.EditingNote = f.Editor;
        int eligibilitySignals = 0;
        f.Timeline.SaveEditCommand.CanExecuteChanged += (_, _) => eligibilitySignals++;
        f.Editor.Body = null!;
        Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));
        f.Editor.Body = " ";
        Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.Null(f.Editor.SaveCommand.ExecutionTask);
        var maxUtf8 = new string('\u00e9', NoteEditorViewModel.BodyMaxUtf8Bytes / 2);
        f.Editor.Body = maxUtf8;
        Assert.True(f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.True(eligibilitySignals > 0);
        f.Editor.Body = maxUtf8 + "!";
        Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));

        var replacement = f.NewEditor();
        f.Timeline.EditingNote = replacement;
        int afterReplacement = eligibilitySignals;
        f.Editor.Body = "obsolete editor must not tell the toolbar about its state";
        Assert.Equal(afterReplacement, eligibilitySignals);
        replacement.Body = "replacement draft";
        Assert.True(f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.True(eligibilitySignals > afterReplacement);
        f.Timeline.Dispose();
        int afterDispose = eligibilitySignals;
        replacement.Body = "disposed view must not receive a signal";
        Assert.Equal(afterDispose, eligibilitySignals);
        Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));
    }

    [Fact]
    public async Task NDB05_ForcedInvalidSaveDoesNotRepublishOldSavedNoteOrCloseEditor()
    {
        var messenger = new WeakReferenceMessenger();
        using var f = await Nt02Fixture.CreateAsync(messenger: messenger);
        var received = new List<NotesChangedInAppMessage>();
        messenger.Register<NotesChangedInAppMessage>(received, static (recipient, message) => ((List<NotesChangedInAppMessage>)recipient).Add(message));
        f.Timeline.EditingNote = f.Editor;
        f.Editor.Body = "already committed on the child";
        await f.Editor.SaveCommand.ExecuteAsync(null);
        var prior = f.Editor.SavedNote;
        var priorExecution = f.Editor.SaveCommand.ExecutionTask;
        Assert.NotNull(prior);
        f.Editor.Body = " ";

        await f.Timeline.SaveEditCommand.ExecuteAsync(null);

        Assert.Same(f.Editor, f.Timeline.EditingNote);
        Assert.Same(prior, f.Editor.SavedNote);
        Assert.Same(priorExecution, f.Editor.SaveCommand.ExecutionTask);
        Assert.Empty(received);
        Assert.Equal(prior.Id, Assert.Single(await f.Repository.GetAllActiveAsync()).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NDB05_CommittedSavePublishesToPeerAfterSourceDisposal(bool failCache)
    {
        var messenger = new WeakReferenceMessenger();
        using var f = await Nt02Fixture.CreateAsync(messenger: messenger);
        using var peer = f.NewTimeline();
        await peer.RefreshAsync();
        var received = new List<NotesChangedInAppMessage>();
        messenger.Register<NotesChangedInAppMessage>(received, static (recipient, message) => ((List<NotesChangedInAppMessage>)recipient).Add(message));
        var peerUpdated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.DisplayedNotes.CollectionChanged += (_, _) =>
        {
            if (peer.DisplayedNotes.Any(card => card.Note.Body == "committed while tab was disposed")) peerUpdated.TrySetResult();
        };

        f.Timeline.EditingNote = f.Editor;
        f.Editor.Body = "committed while tab was disposed";
        f.Editor.RelatedTicker = "NT" + Guid.NewGuid().ToString("N");
        var enteredCache = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCache = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readLatest = f.Query.LatestBody;
        f.Query.LatestBody = async (ticker, ct) =>
        {
            enteredCache.TrySetResult();
            await releaseCache.Task.WaitAsync(ct);
            if (failCache) throw new IOException("synthetic cache failure after commit");
            return await readLatest(ticker, ct);
        };
        var save = f.Timeline.SaveEditCommand.ExecuteAsync(null);
        try
        {
            await enteredCache.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));
            Assert.False(f.Editor.SaveCommand.CanExecute(null));
            Assert.Empty(received);
            f.Timeline.Dispose();
            Assert.Null(f.Timeline.EditingNote);
        }
        finally { releaseCache.TrySetResult(); }
        if (failCache) await Assert.ThrowsAsync<IOException>(() => save);
        else await save;

        var stored = Assert.Single(await f.Repository.GetAllActiveAsync());
        Assert.Equal(stored.Id, Assert.Single(received).NoteId);
        await peerUpdated.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(stored.Id, Assert.Single(peer.DisplayedNotes).Note.Id);
        Assert.Empty(f.Timeline.DisplayedNotes);
        Assert.Null(f.Timeline.DetailThreadLoadTask);
        Assert.Null(f.Timeline.EditingNote);
    }

    [AvaloniaFact]
    public async Task NDB05_DirectDetailEntryOwnsOneCardAndDisposesItsQueuedThumbnailWhenClosed()
    {
        var dispatcher = new Ndb05ThumbnailDispatcher();
        using var f = await Nt02Fixture.CreateAsync(dispatcher: dispatcher);
        var attachments = new AttachmentRepository(f.Manager);
        var savedImage = await attachments.SaveAsync(CreateTestPngBytes(), "fixture.png");
        Assert.True(savedImage.Success);
        var note = MakeNote("synthetic detail", new DateTime(2026, 8, 12)) with { AttachmentIds = [savedImage.Attachment!.Id] };
        await f.Repository.CreateAsync(note);
        f.Timeline.EditingNote = f.Editor;
        f.Editor.Body = "abandoned draft";
        dispatcher.HoldNextPublication = true;

        f.Timeline.HandleOpenDetailForNote(note);
        var load = f.Timeline.DetailThreadLoadTask!;
        try
        {
            await dispatcher.PublicationQueued.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var onlyCard = f.Timeline.SelectedDetailItem!;
            await onlyCard.ThumbnailLoadTask!;
            var queued = Assert.Single(dispatcher.Thumbnails);
            Assert.Same(onlyCard, queued.Card);
            Assert.True(queued.Item.Bitmap.PixelSize.Width > 0);
            Assert.Null(f.Timeline.EditingNote);
            Assert.False(f.Editor.SaveCommand.CanExecute(null));

            f.Timeline.BackToListCommand.Execute(null);
            Assert.True(dispatcher.Thumbnails.TryDequeue(out queued));
            queued.Post();
            Assert.Empty(onlyCard.Thumbnails);
            // The pinned headless Bitmap makes the public accessor unusable when its backing
            // reference is released (11.3.10 throws NullReferenceException on that accessor).
            var afterRelease = Record.Exception(() => { _ = queued.Item.Bitmap.PixelSize; });
            Assert.True(afterRelease is ObjectDisposedException or NullReferenceException);
        }
        finally
        {
            f.Timeline.BackToListCommand.Execute(null);
            dispatcher.ReleasePublication.TrySetResult();
            await load;
            while (dispatcher.Thumbnails.TryDequeue(out var residual)) residual.Post();
        }
        Assert.Null(f.Timeline.SelectedDetailItem);
    }

    private sealed class Ndb05ThumbnailDispatcher : IDispatcherService
    {
        public ConcurrentQueue<(NoteTimelineItemViewModel Card, NoteThumbnailItem Item, Action Post)> Thumbnails { get; } = new();
        public bool HoldNextPublication { get; set; }
        public TaskCompletionSource PublicationQueued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePublication { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Post(Action action) => action();
        public void Post<T>(Action<T> action, T state)
        {
            if (state is ValueTuple<NoteTimelineItemViewModel, Guid, NoteThumbnailItem, global::Avalonia.Media.Imaging.Bitmap, bool> thumbnail)
                Thumbnails.Enqueue((thumbnail.Item1, thumbnail.Item3, () => action(state)));
            else action(state);
        }
        public Task PostAsync(Func<Task> action) => action();
        public async Task PostAsync<T>(Func<T, Task> action, T state)
        {
            if (HoldNextPublication)
            {
                HoldNextPublication = false;
                PublicationQueued.TrySetResult();
                await ReleasePublication.Task;
            }
            await action(state);
        }
        public bool CheckAccess() => false;
        public void VerifyAccess() { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveEditCommand_WhenEditorChangesDuringSave_PreservesCurrentEditorAndPublishesSavedNote(bool replaceEditor)
    {
        var messenger = new WeakReferenceMessenger();
        using var f = await Nt02Fixture.CreateAsync(messenger: messenger);
        var received = new List<NotesChangedInAppMessage>();
        messenger.Register<NotesChangedInAppMessage>(received, static (recipient, message) =>
            ((List<NotesChangedInAppMessage>)recipient).Add(message));

        f.Timeline.EditingNote = f.Editor;
        f.Editor.Body = "original saved draft";
        f.Editor.RelatedTicker = "NT" + Guid.NewGuid().ToString("N");
        var lookup = f.Query.LatestBody;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Query.LatestBody = async (ticker, ct) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return await lookup(ticker, ct);
        };

        NoteEditorViewModel? replacement = null;
        var save = f.Timeline.SaveEditCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(save.IsCompleted);
            f.Timeline.CancelEditCommand.Execute(null);
            if (replaceEditor)
            {
                f.Timeline.BeginCreateCommand.Execute(null);
                replacement = Assert.IsType<NoteEditorViewModel>(f.Timeline.EditingNote);
                replacement.Body = "replacement draft";
            }
        }
        finally
        {
            release.TrySetResult();
            await save;
        }

        Assert.Same(replacement, f.Timeline.EditingNote);
        if (replacement is not null)
        {
            Assert.Equal("replacement draft", replacement.Body);
            Assert.Null(replacement.SavedNote);
        }
        var saved = Assert.Single(await f.Repository.GetAllActiveAsync());
        Assert.Equal("original saved draft", saved.Body);
        Assert.Equal(saved.Id, Assert.Single(f.Timeline.DisplayedNotes).Note.Id);
        var notification = Assert.Single(received);
        Assert.Equal(saved.Id, notification.NoteId);
        Assert.Equal(NoteInAppChangeKind.Updated, notification.ChangeKind);
    }

    [Fact]
    public async Task OpenTrashCommand_ShowsTrashDialogThenRefreshesTimeline()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, dialogService) = await CreateTimelineAsync(tempDir);
            await timeline.RefreshAsync();
            Assert.Empty(timeline.DisplayedNotes);

            // Simulate a Note being created (e.g. restored from the trash dialog) while the trash
            // dialog is open - OpenTrashCommand must refresh the timeline after the dialog closes
            // to pick this up, since the timeline has no other way to learn about it.
            await noteRepository.CreateAsync(new Note(Guid.NewGuid(), "restored", DateTime.Now, DateTime.Now));

            await timeline.OpenTrashCommand.ExecuteAsync(null);

            Assert.Equal(1, dialogService.ShowNoteTrashDialogAsyncCallCount);
            Assert.Single(timeline.DisplayedNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task LoadAvailableFilterOptionsAsync_PopulatesRegisteredTags()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var portfolio = new WatchlistProfile(Guid.NewGuid(), "My Portfolio", IndicatorColor.FromRgb(255, 0, 0), isPortfolio: true,
                new[] { new WatchlistItem("9984.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { watchlist, portfolio });
            var marketDataProvider = new FakeMarketDataProvider(
                availableTickers: new[] { "7203.T", "9984.T" },
                tickerToTag: new Dictionary<string, string> { ["7203.T"] = "Automotive, Earnings" });

            var (timeline, _, _) = await CreateTimelineAsync(tempDir, watchlistManager, marketDataProvider);
            await timeline.LoadAvailableFilterOptionsAsync();

            Assert.Equal(new[] { "Automotive", "Earnings" }, timeline.AvailableRegisteredTags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 1 (unified Ticker/Watchlist/Portfolio/Filter/Tag search
    /// suggestions, sa_analysis_report.md §10): after loading, AvailableSearchSuggestions must
    /// contain one entry per Ticker, per Watchlist/Portfolio/Filter node and per registered tag,
    /// plus the always-present NoTicker sentinel (Task A, SAで実装 Note Tab Enhancements) - all
    /// six kinds represented, each carrying the right DisplayName.</summary>
    [Fact]
    public async Task LoadAvailableFilterOptionsAsync_PopulatesAvailableSearchSuggestions_WithAllSixKinds()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var portfolio = new WatchlistProfile(Guid.NewGuid(), "My Portfolio", IndicatorColor.FromRgb(255, 0, 0), isPortfolio: true,
                new[] { new WatchlistItem("9984.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { watchlist, portfolio });
            var marketDataProvider = new FakeMarketDataProvider(
                availableTickers: new[] { "7203.T", "9984.T" },
                tickerToTag: new Dictionary<string, string> { ["7203.T"] = "Earnings" });

            var tickerStateStore = FakeTickerStateStore.FromProfiles(watchlistManager.GetAllProfiles());
            tickerStateStore.Groups.Add(new FilterNode(new StockAnalyzer.Core.Models.Settings.FilterSettings { Name = "Surging" }));

            var (timeline, _, _) = await CreateTimelineAsync(tempDir, watchlistManager, marketDataProvider, tickerStateStore: tickerStateStore);
            await timeline.LoadAvailableFilterOptionsAsync();

            var kinds = timeline.AvailableSearchSuggestions.Select(s => s.Kind).ToHashSet();
            Assert.Equal(
                new HashSet<NoteScopeSuggestionKind>
                {
                    NoteScopeSuggestionKind.Ticker,
                    NoteScopeSuggestionKind.Watchlist,
                    NoteScopeSuggestionKind.Portfolio,
                    NoteScopeSuggestionKind.Filter,
                    NoteScopeSuggestionKind.Tag,
                    NoteScopeSuggestionKind.NoTicker,
                },
                kinds);

            Assert.Contains(timeline.AvailableSearchSuggestions, s => s.Kind == NoteScopeSuggestionKind.Ticker && s.DisplayName == "7203.T");
            Assert.Contains(timeline.AvailableSearchSuggestions, s => s.Kind == NoteScopeSuggestionKind.Watchlist && s.DisplayName == "Semiconductor");
            Assert.Contains(timeline.AvailableSearchSuggestions, s => s.Kind == NoteScopeSuggestionKind.Portfolio && s.DisplayName == "My Portfolio");
            Assert.Contains(timeline.AvailableSearchSuggestions, s => s.Kind == NoteScopeSuggestionKind.Filter && s.DisplayName == "Surging");
            Assert.Contains(timeline.AvailableSearchSuggestions, s => s.Kind == NoteScopeSuggestionKind.Tag && s.DisplayName == "Earnings");
            Assert.Contains(timeline.AvailableSearchSuggestions, s => s.Kind == NoteScopeSuggestionKind.NoTicker);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (5th round) fix request #1: Watchlist/Portfolio/Filter names are not
    /// required to be unique, so two Watchlists both named "List" must appear as a single suggestion
    /// entry, not two independent ones.</summary>
    [Fact]
    public async Task AvailableSearchSuggestions_TwoWatchlistsWithSameName_MergeIntoOneSuggestion()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var listA = new WatchlistProfile(Guid.NewGuid(), "List", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var listB = new WatchlistProfile(Guid.NewGuid(), "List", IndicatorColor.FromRgb(0, 255, 0), isPortfolio: false,
                new[] { new WatchlistItem("9984.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { listA, listB });

            var (timeline, _, _) = await CreateTimelineAsync(tempDir, watchlistManager);
            await timeline.LoadAvailableFilterOptionsAsync();

            var listSuggestions = timeline.AvailableSearchSuggestions.Where(s => s.Kind == NoteScopeSuggestionKind.Watchlist && s.DisplayName == "List").ToList();
            Assert.Single(listSuggestions);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (5th round) fix request #1: selecting the merged "List" suggestion
    /// must filter to the union of both same-named Watchlists' tickers, not just whichever profile
    /// happened to back the single suggestion entry.</summary>
    [Fact]
    public async Task SelectSuggestion_WatchlistWithDuplicateName_FiltersToUnionOfBothProfilesTickers()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var listA = new WatchlistProfile(Guid.NewGuid(), "List", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var listB = new WatchlistProfile(Guid.NewGuid(), "List", IndicatorColor.FromRgb(0, 255, 0), isPortfolio: false,
                new[] { new WatchlistItem("9984.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { listA, listB });

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, watchlistManager);
            await timeline.LoadAvailableFilterOptionsAsync();
            await noteRepository.CreateAsync(MakeNote("in list a", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("in list b", DateTime.Now, "9984.T"));
            await noteRepository.CreateAsync(MakeNote("in neither", DateTime.Now, "6758.T"));

            var listSuggestion = timeline.AvailableSearchSuggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Watchlist && s.DisplayName == "List");
            timeline.SelectSuggestion(listSuggestion);
            await timeline.RefreshAsync();

            var bodies = timeline.DisplayedNotes.Select(i => i.Note.Body).ToHashSet();
            Assert.Equal(new HashSet<string> { "in list a", "in list b" }, bodies);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (5th round) fix request #6: SearchSuggestionBox.Text is OneWay-bound,
    /// so manually deleting the box's typed text back to empty does not by itself notify the
    /// ViewModel - ClearActiveSuggestionFilter is the method the code-behind's TextChanged handler
    /// calls to actually restore "All Tickers" in that case.</summary>
    [Fact]
    public async Task ClearActiveSuggestionFilter_RestoresAllTickers_WithoutTouchingSearchTextOrPeriod()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { watchlist });

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, watchlistManager);
            await noteRepository.CreateAsync(MakeNote("in watchlist", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("not in watchlist", DateTime.Now, "9984.T"));
            timeline.SelectedScopeNode = timeline.AvailableScopeNodes.Single(n => n is WatchlistNode);
            await timeline.RefreshAsync();
            Assert.Single(timeline.DisplayedNotes);

            timeline.SearchText = "keep me";

            timeline.ClearActiveSuggestionFilter();
            await timeline.RefreshAsync();

            Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);
            Assert.Equal("keep me", timeline.SearchText); // ClearActiveSuggestionFilter must not touch SearchText.
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Regression test for sa_implement Task 3 (unified single-select scope menu):
    /// AvailableScopeNodes mirrors ITickerStateStore.Groups (Tickers-tab node tree, same order), and
    /// picking a WatchlistNode resolves via GetTickersForNode into ScopeTickers exactly like the old
    /// UpdateSelectedWatchlists multi-select did for a single selection.</summary>
    [Fact]
    public async Task SelectedScopeNode_SetToWatchlistNode_FiltersTimelineToTickersInThatWatchlist()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { watchlist });

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, watchlistManager);
            await noteRepository.CreateAsync(MakeNote("in watchlist", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("not in watchlist", DateTime.Now, "9984.T"));
            await timeline.RefreshAsync();
            Assert.Equal(2, timeline.DisplayedNotes.Count);

            var watchlistNode = Assert.IsType<WatchlistNode>(timeline.AvailableScopeNodes.Single(n => n is WatchlistNode));
            timeline.SelectedScopeNode = watchlistNode;
            await timeline.RefreshAsync();

            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal("in watchlist", timeline.DisplayedNotes[0].Note.Body);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Regression test for sa_implement Task 3: the default selection is "All Tickers"
    /// (fix request #2), which must impose no ticker-scope constraint at all.</summary>
    [Fact]
    public async Task Constructor_DefaultsSelectedScopeNodeToAllTickers_ImposingNoConstraint()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("has ticker", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("no ticker", DateTime.Now));

            Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);

            await timeline.RefreshAsync();

            Assert.Equal(2, timeline.DisplayedNotes.Count);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 2: picking a Ticker suggestion adds a chip to SelectedTickerCodes
    /// and clears a previously-active Tag selection, matching the "only one active dimension at a time" Converse
    /// requirement in sa_analysis_report.md §6.</summary>
    [Fact]
    public async Task SelectSuggestion_Ticker_AddsChipToSelectedTickerCodes_AndClearsPriorTagSelection()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var marketDataProvider = new FakeMarketDataProvider(
                availableTickers: new[] { "7203.T", "9984.T" },
                tickerToTag: new Dictionary<string, string> { ["7203.T"] = "Automotive" });

            var (timeline, _, _) = await CreateTimelineAsync(tempDir, marketDataProvider: marketDataProvider);
            await timeline.LoadAvailableFilterOptionsAsync();
            timeline.SelectSuggestion(NoteScopeSuggestion.ForTag("Automotive"));
            Assert.NotNull(timeline.FilterCriteria.RegisteredTagTickers);

            timeline.SelectSuggestion(NoteScopeSuggestion.ForTicker("9984.T"));

            Assert.Equal(new[] { "9984.T" }, timeline.SelectedTickerCodes);
            Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);
            Assert.Null(timeline.FilterCriteria.RegisteredTagTickers);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Task F (SAで実装, Note Tab Enhancements): picking multiple Ticker suggestions
    /// accumulates them as chips (OR filter) instead of replacing a single value.</summary>
    [Fact]
    public async Task SelectSuggestion_MultipleTickers_AccumulateAsChips()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var marketDataProvider = new FakeMarketDataProvider(availableTickers: new[] { "7203.T", "9984.T" });
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, marketDataProvider: marketDataProvider);
            await noteRepository.CreateAsync(MakeNote("a", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("b", DateTime.Now, "9984.T"));
            await noteRepository.CreateAsync(MakeNote("c", DateTime.Now, "6758.T"));

            timeline.SelectSuggestion(NoteScopeSuggestion.ForTicker("7203.T"));
            timeline.SelectSuggestion(NoteScopeSuggestion.ForTicker("9984.T"));
            await timeline.RefreshAsync();

            Assert.Equal(new[] { "7203.T", "9984.T" }, timeline.SelectedTickerCodes);
            Assert.Equal(2, timeline.DisplayedNotes.Count);

            timeline.RemoveTickerFilterCommand.Execute("7203.T");
            await timeline.RefreshAsync();

            Assert.Equal(new[] { "9984.T" }, timeline.SelectedTickerCodes);
            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal("b", timeline.DisplayedNotes[0].Note.Body);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 2: picking a Watchlist/Portfolio/Filter suggestion sets
    /// SelectedScopeNode and clears previously-active Ticker chips.</summary>
    [Fact]
    public async Task SelectSuggestion_WatchlistNode_SetsSelectedScopeNode_AndClearsPriorTickerSelection()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { watchlist });

            var (timeline, _, _) = await CreateTimelineAsync(tempDir, watchlistManager);
            timeline.SelectedTickerCodes.Add("9984.T");

            var watchlistNode = timeline.AvailableScopeNodes.Single(n => n is WatchlistNode);
            timeline.SelectSuggestion(NoteScopeSuggestion.ForNode(NoteScopeSuggestionKind.Watchlist, watchlistNode));

            Assert.Same(watchlistNode, timeline.SelectedScopeNode);
            Assert.Empty(timeline.SelectedTickerCodes);
            Assert.Null(timeline.FilterCriteria.RegisteredTagTickers);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 2: picking a Tag suggestion filters the timeline to tickers
    /// carrying that tag and resets the Ticker chips/scope selection.</summary>
    [Fact]
    public async Task SelectSuggestion_Tag_FiltersTimelineToTickersCarryingTheTag_AndClearsPriorTickerAndScopeSelections()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { watchlist });
            var marketDataProvider = new FakeMarketDataProvider(
                availableTickers: new[] { "7203.T", "9984.T" },
                tickerToTag: new Dictionary<string, string> { ["7203.T"] = "Automotive" });

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, watchlistManager, marketDataProvider);
            await timeline.LoadAvailableFilterOptionsAsync();
            await noteRepository.CreateAsync(MakeNote("tagged", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("untagged", DateTime.Now, "9984.T"));
            timeline.SelectedTickerCodes.Add("9984.T");
            timeline.SelectedScopeNode = timeline.AvailableScopeNodes.Single(n => n is WatchlistNode);
            await timeline.RefreshAsync();

            timeline.SelectSuggestion(NoteScopeSuggestion.ForTag("Automotive"));
            await timeline.RefreshAsync();

            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal("tagged", timeline.DisplayedNotes[0].Note.Body);
            Assert.Empty(timeline.SelectedTickerCodes);
            Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Task A (SAで実装, Note Tab Enhancements): picking the "未分類" (NoTicker) sentinel
    /// suggestion filters the timeline to Notes with no RelatedTicker and clears a previously-active
    /// Ticker selection, same "only one active dimension at a time" contract as the other Kinds.</summary>
    [Fact]
    public async Task SelectSuggestion_NoTicker_FiltersToNotesWithNoRelatedTicker_AndClearsPriorTickerSelection()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("tickered", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("untickered", DateTime.Now, null));
            timeline.SelectedTickerCodes.Add("7203.T");
            await timeline.RefreshAsync();

            timeline.SelectSuggestion(NoteScopeSuggestion.ForNoTickerSentinel());
            await timeline.RefreshAsync();

            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal("untickered", timeline.DisplayedNotes[0].Note.Body);
            Assert.Empty(timeline.SelectedTickerCodes);
            Assert.True(timeline.FilterCriteria.NoTickerOnly);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 2 (Note Hashtag Filtering): RefreshAsync must aggregate the
    /// distinct set of Note.Hashtags across every active Note into AvailableHashtags, and
    /// AvailableSearchSuggestions must expose one Hashtag-kind entry per distinct tag - sourced from
    /// the same activeNotes list RefreshCoreAsync already fetches for display, independent of
    /// LoadAvailableFilterOptionsAsync (which only covers Ticker/Watchlist/Portfolio/Filter/registered-Tag).</summary>
    [Fact]
    public async Task RefreshAsync_PopulatesAvailableHashtags_AndSearchSuggestions_FromActiveNotes()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("first", DateTime.Now, hashtags: ImmutableArray.Create("Earnings", "AI")));
            await noteRepository.CreateAsync(MakeNote("second", DateTime.Now, hashtags: ImmutableArray.Create("AI")));
            await noteRepository.CreateAsync(MakeNote("no hashtags", DateTime.Now));

            await timeline.RefreshAsync();

            Assert.Equal(new[] { "ai", "earnings" }, timeline.AvailableHashtags.OrderBy(t => t, StringComparer.Ordinal));
            Assert.Contains(timeline.AvailableSearchSuggestions,
                s => s.Kind == NoteScopeSuggestionKind.Hashtag && s.DisplayName == "#ai" && s.Value == "ai");
            Assert.Contains(timeline.AvailableSearchSuggestions,
                s => s.Kind == NoteScopeSuggestionKind.Hashtag && s.DisplayName == "#earnings" && s.Value == "earnings");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 2: picking a Hashtag suggestion filters the timeline to Notes
    /// whose Hashtags contain that tag, and resets the Ticker chips/scope selection - the same
    /// single-active-dimension contract the Ticker/Watchlist/Tag cases already prove.</summary>
    [Fact]
    public async Task SelectSuggestion_Hashtag_FiltersTimelineToNotesCarryingTheHashtag_AndClearsPriorTickerAndScopeSelections()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { watchlist });

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, watchlistManager);
            await noteRepository.CreateAsync(MakeNote("tagged", DateTime.Now, "7203.T", hashtags: ImmutableArray.Create("Earnings")));
            await noteRepository.CreateAsync(MakeNote("untagged", DateTime.Now, "9984.T"));
            timeline.SelectedTickerCodes.Add("9984.T");
            timeline.SelectedScopeNode = timeline.AvailableScopeNodes.Single(n => n is WatchlistNode);
            await timeline.RefreshAsync();

            var hashtagSuggestion = timeline.AvailableSearchSuggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Hashtag && s.Value == "earnings");
            timeline.SelectSuggestion(hashtagSuggestion);
            await timeline.RefreshAsync();

            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal("tagged", timeline.DisplayedNotes[0].Note.Body);
            Assert.Empty(timeline.SelectedTickerCodes);
            Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 2 (Converse/single-dimension requirement, sa_analysis_report.md
    /// §6): selecting a Hashtag must clear a previously-active registered Tag selection, and vice
    /// versa - the two "tag-like" dimensions are still mutually exclusive, not additive.</summary>
    [Fact]
    public async Task SelectSuggestion_HashtagAndRegisteredTag_AreMutuallyExclusive()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var marketDataProvider = new FakeMarketDataProvider(
                availableTickers: new[] { "7203.T" },
                tickerToTag: new Dictionary<string, string> { ["7203.T"] = "Automotive" });

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, marketDataProvider: marketDataProvider);
            await timeline.LoadAvailableFilterOptionsAsync();
            await noteRepository.CreateAsync(MakeNote("hashtagged", DateTime.Now, hashtags: ImmutableArray.Create("Earnings")));
            await timeline.RefreshAsync();

            timeline.SelectSuggestion(NoteScopeSuggestion.ForTag("Automotive"));
            Assert.NotNull(timeline.FilterCriteria.RegisteredTagTickers);
            Assert.Null(timeline.FilterCriteria.SelectedHashtag);

            var hashtagSuggestion = timeline.AvailableSearchSuggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Hashtag && s.Value == "earnings");
            timeline.SelectSuggestion(hashtagSuggestion);

            Assert.Equal("earnings", timeline.FilterCriteria.SelectedHashtag);
            Assert.Null(timeline.FilterCriteria.RegisteredTagTickers);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 2: ClearFiltersCommand must also restore the Hashtag dimension to
    /// inactive, matching the existing Scope/registered-Tag reset behavior.</summary>
    [Fact]
    public async Task ClearFiltersCommand_AlsoResetsHashtagSelection()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("tagged", DateTime.Now, hashtags: ImmutableArray.Create("Earnings")));
            await noteRepository.CreateAsync(MakeNote("untagged", DateTime.Now));
            await timeline.RefreshAsync();

            var hashtagSuggestion = timeline.AvailableSearchSuggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Hashtag && s.Value == "earnings");
            timeline.SelectSuggestion(hashtagSuggestion);
            await timeline.RefreshAsync();
            Assert.Single(timeline.DisplayedNotes);

            timeline.ClearFiltersCommand.Execute(null);
            await timeline.RefreshAsync();

            Assert.Null(timeline.FilterCriteria.SelectedHashtag);
            Assert.Equal(2, timeline.DisplayedNotes.Count);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task ClearFiltersCommand_ResetsScopeSelectionAndTagSelections()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
                new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
            var watchlistManager = new FakeWatchlistManager(new[] { watchlist });

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, watchlistManager);
            await noteRepository.CreateAsync(MakeNote("in watchlist", DateTime.Now, "7203.T"));
            await noteRepository.CreateAsync(MakeNote("not in watchlist", DateTime.Now, "9984.T"));
            timeline.SelectedScopeNode = timeline.AvailableScopeNodes.Single(n => n is WatchlistNode);
            await timeline.RefreshAsync();
            Assert.Single(timeline.DisplayedNotes);

            timeline.ClearFiltersCommand.Execute(null);
            await timeline.RefreshAsync();

            Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);
            Assert.Equal(2, timeline.DisplayedNotes.Count);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Note body hashtag click -&gt; Filter/Search selection popup) Task 1:
    /// BodySegments must mark a "#tag" occurrence clickable only when it's actually present in
    /// Note.Hashtags, and must leave a plain "#word" that never made it into Hashtags (e.g. it was
    /// truncated by the collapsed-preview cap, or lost the 30-tag extraction cap at save time) as
    /// non-clickable plain text.</summary>
    [Fact]
    public void BodySegments_MarksOnlyRealHashtagsClickable()
    {
        var note = MakeNote("見て #AI 良い #未保存", DateTime.Now) with { Hashtags = ImmutableArray.Create("ai") };
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        var segments = item.BodySegments;

        Assert.Contains(segments, s => s.Text == "#AI" && s.ClickableHashtag == "ai");
        Assert.Contains(segments, s => s.Text == "#未保存" && s.ClickableHashtag == null);
    }

    [Fact]
    public void QuotedNotePreviewExcerpt_TruncatesLongBodyWithEllipsis()
    {
        var note = MakeNote("quoting", DateTime.Now) with { QuotedNoteId = Guid.NewGuid() };
        var quoted = MakeNote(new string('x', 150), DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            quotedNotePreview: quoted);

        Assert.Equal(new string('x', 120) + "…", item.QuotedNotePreviewExcerpt);
    }

    [Fact]
    public void QuotedNotePreviewExcerpt_ShortBody_IsNotTruncated()
    {
        var note = MakeNote("quoting", DateTime.Now) with { QuotedNoteId = Guid.NewGuid() };
        var quoted = MakeNote("short body", DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            quotedNotePreview: quoted);

        Assert.Equal("short body", item.QuotedNotePreviewExcerpt);
    }

    /// <summary>sa_implement (Note body URL inline linking) Task 2: BodySegments must mark a URL
    /// occurrence clickable only when it's actually present in Note.LinkUrls, and render its display
    /// text through UrlDisplayConverter.FormatUrlForDisplay (scheme stripped) rather than the raw
    /// body substring - the same real-vs-truncated guard and display formatting the removed LinkUrls
    /// button row used to apply.</summary>
    [Fact]
    public void BodySegments_MarksOnlyRealUrlsClickable_AndFormatsDisplayText()
    {
        var note = MakeNote("見て https://example.com/a 良い https://example.com/not-recorded", DateTime.Now,
            linkUrls: ImmutableArray.Create("https://example.com/a"));
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        var segments = item.BodySegments;

        Assert.Contains(segments, s => s.Text == "example.com/a" && s.ClickableUrl == "https://example.com/a");
        Assert.DoesNotContain(segments, s => s.ClickableUrl == "https://example.com/not-recorded");
    }

    /// <summary>sa_implement (Note body URL inline linking) Task 2: a URL's own '#' fragment must
    /// stay part of the single clickable URL segment - hashtag tokenization must never see it and
    /// carve out a spurious second clickable "#section" hashtag segment.</summary>
    [Fact]
    public void BodySegments_UrlWithFragment_IsOneClickableUrlSegment_NotSplitIntoAHashtag()
    {
        var note = MakeNote("参照 https://example.com/page#section 続き", DateTime.Now,
            linkUrls: ImmutableArray.Create("https://example.com/page#section"));
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        var segments = item.BodySegments;

        Assert.Contains(segments, s => s.ClickableUrl == "https://example.com/page#section");
        Assert.DoesNotContain(segments, s => s.ClickableHashtag is not null);
    }

    /// <summary>sa_implement Task 2: a hashtag and a URL in the same body must both be recognized,
    /// each as its own independently-clickable segment.</summary>
    [Fact]
    public void BodySegments_HashtagAndUrlInSameBody_BothBecomeClickable()
    {
        var note = MakeNote("#earnings 決算資料 https://example.com/ir", DateTime.Now,
            hashtags: ImmutableArray.Create("earnings"),
            linkUrls: ImmutableArray.Create("https://example.com/ir"));
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        var segments = item.BodySegments;

        Assert.Contains(segments, s => s.ClickableHashtag == "earnings");
        Assert.Contains(segments, s => s.ClickableUrl == "https://example.com/ir");
    }

    /// <summary>Task E (SAで実装, Note Tab Enhancements): a [[note-image:{guid}]] placeholder token
    /// whose id is actually present in Note.AttachmentIds must become its own AttachedImageId
    /// segment, split out before URL/hashtag tokenization sees the surrounding text.</summary>
    [Fact]
    public void BodySegments_ImageTokenWithMatchingAttachmentId_YieldsAttachedImageIdSegment()
    {
        var attachmentId = Guid.NewGuid();
        var note = MakeNote($"見て{NoteImageTokenExtractor.Build(attachmentId)}良い", DateTime.Now)
            with { AttachmentIds = ImmutableArray.Create(attachmentId) };
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        var segments = item.BodySegments;

        Assert.Contains(segments, s => s.AttachedImageId == attachmentId);
        Assert.Contains(segments, s => s.Text == "見て" && s.AttachedImageId == null);
        Assert.Contains(segments, s => s.Text == "良い" && s.AttachedImageId == null);
    }

    /// <summary>Task E, FR-07 defensive path: an image token whose id never made it into
    /// Note.AttachmentIds (a Save-time failure token that somehow survived) must be dropped
    /// entirely, not rendered as a broken/empty segment.</summary>
    [Fact]
    public void BodySegments_ImageTokenWithoutMatchingAttachmentId_IsDroppedEntirely()
    {
        var unsavedId = Guid.NewGuid();
        var note = MakeNote($"見て{NoteImageTokenExtractor.Build(unsavedId)}良い", DateTime.Now);
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        var segments = item.BodySegments;

        Assert.DoesNotContain(segments, s => s.AttachedImageId != null);
        Assert.Equal("見て良い", string.Concat(segments.Select(s => s.Text)));
    }

    /// <summary>sa_implement Task 1: RequestHashtagFilter/RequestHashtagSearch on the item must relay
    /// to the owning NoteTimelineViewModel's ApplyHashtagToFilter/ApplyHashtagToSearch (the
    /// constructor-callback pattern shared with pin/delete/edit/openUrl/viewChart).</summary>
    [Fact]
    public async Task RequestHashtagFilter_FiltersTimelineToNotesCarryingTheHashtag()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("tagged #earnings", DateTime.Now, hashtags: ImmutableArray.Create("earnings")));
            await noteRepository.CreateAsync(MakeNote("untagged", DateTime.Now));
            await timeline.RefreshAsync();
            Assert.Equal(2, timeline.DisplayedNotes.Count);

            var taggedItem = timeline.DisplayedNotes.Single(i => i.Note.Body == "tagged #earnings");
            taggedItem.RequestHashtagFilter("earnings");
            await timeline.RefreshAsync();

            Assert.Single(timeline.DisplayedNotes);
            Assert.Equal("tagged #earnings", timeline.DisplayedNotes[0].Note.Body);
            Assert.Equal("earnings", timeline.FilterCriteria.SelectedHashtag);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RequestHashtagSearch_SetsSearchTextToHashHashtag()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            await noteRepository.CreateAsync(MakeNote("tagged #earnings", DateTime.Now, hashtags: ImmutableArray.Create("earnings")));
            await timeline.RefreshAsync();

            var taggedItem = timeline.DisplayedNotes.Single();
            taggedItem.RequestHashtagSearch("earnings");

            Assert.Equal("#earnings", timeline.SearchText);
            Assert.Equal("#earnings", timeline.FilterCriteria.SearchText);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Note tab UI polish Task 3, docs/sa_implementation_plan_note_ui_polish):
    /// RefreshAsync must populate DeletedNotesCount from a fresh CountDeletedAsync read and
    /// OrphanedFilesCount from the injected OrphanedAttachmentScanResultHolder's latest report,
    /// independent of the active FilterCriteria (deleted Notes are never part of DisplayedNotes).</summary>
    [Fact]
    public async Task RefreshAsync_PopulatesDeletedNotesCountAndOrphanedFilesCount()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var noteRepository = new NoteRepository(connectionManager, NullLogger<NoteRepository>.Instance);
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);
            var notesSettingsManager = new FakeNotesSettingsManager();
            var cacheSynchronizer = new TickerMetadataNotesCacheSynchronizer(
                noteRepository, UserStrategyMetadataRepository.Instance, NullLogger<TickerMetadataNotesCacheSynchronizer>.Instance);
            var dispatcherService = new SynchronousDispatcherService();
            NoteEditorViewModel EditorFactory() => new(noteRepository, attachmentRepository, cacheSynchronizer, new FakeMarketDataProvider(), dispatcherService, notesSettingsManager, NullLogger<NoteEditorViewModel>.Instance);

            var orphanedHolder = new OrphanedAttachmentScanResultHolder();
            orphanedHolder.SetLatestReport(new OrphanedAttachmentReport(new[] { "orphan1.png", "orphan2.png" }));

            var deletedNote = MakeNote("to be deleted", DateTime.Now);
            await noteRepository.CreateAsync(deletedNote);
            await noteRepository.SoftDeleteAsync(deletedNote.Id);

            var timeline = new NoteTimelineViewModel(
                noteRepository, schemaInitializer, cacheSynchronizer, EditorFactory, new FakeDialogService(),
                new FakeWatchlistManager(), new FakeMarketDataProvider(), attachmentRepository, dispatcherService,
                FakeTickerStateStore.FromProfiles(Enumerable.Empty<WatchlistProfile>()), orphanedHolder, new FakeNotesSettingsManager(),
                noteQueryService: new NoteQueryService(new StorageAwareNoteReadConnectionFactory(connectionManager, new NoteSchemaState())));

            await timeline.RefreshAsync();

            Assert.Equal(1, timeline.DeletedNotesCount);
            Assert.Equal(2, timeline.OrphanedFilesCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Note tab UI polish Task 3): the toolbar's "Trash"/"Orphaned Files" icon
    /// buttons must each request their own tab of the shared trash dialog.</summary>
    [Fact]
    public async Task OpenTrashCommand_And_OpenOrphanedFilesCommand_RequestTheirOwnDialogTab()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, _, dialogService) = await CreateTimelineAsync(tempDir);

            await timeline.OpenTrashCommand.ExecuteAsync(null);
            Assert.Equal(NoteTrashInitialTab.Deleted, dialogService.LastRequestedInitialTab);

            await timeline.OpenOrphanedFilesCommand.ExecuteAsync(null);
            Assert.Equal(NoteTrashInitialTab.Orphaned, dialogService.LastRequestedInitialTab);

            Assert.Equal(2, dialogService.ShowNoteTrashDialogAsyncCallCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public void Constructor_WithAttachmentsButNoAttachmentRepository_LeavesThumbnailsEmpty()
    {
        var note = MakeNote("body", DateTime.Now) with { AttachmentIds = ImmutableArray.Create(Guid.NewGuid()) };
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.Null(item.ThumbnailLoadTask);
        Assert.Empty(item.Thumbnails);
        Assert.Equal("\U0001F4CE 1", item.AttachmentCountText);
    }

    [Fact]
    public async Task Constructor_WithAttachmentIdThatDoesNotResolve_LeavesThumbnailsEmptyWithoutThrowing()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);

            var note = MakeNote("body", DateTime.Now) with { AttachmentIds = ImmutableArray.Create(Guid.NewGuid()) };
            var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback, attachmentRepository);

            Assert.NotNull(item.ThumbnailLoadTask);
            await item.ThumbnailLoadTask!;

            Assert.Empty(item.Thumbnails);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Note Thumbnail Limit): the constructor-snapshotted maxRenderedThumbnails
    /// value caps how many attachments LoadThumbnailsAsync actually decodes, not just the hardcoded
    /// default of 3 - here 5 attachments with a configured limit of 2 must load exactly 2.</summary>
    [AvaloniaFact]
    public async Task Constructor_WithCustomMaxRenderedThumbnails_CapsDecodedThumbnailCount()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);
            var attachmentIds = new List<Guid>();
            for (int i = 0; i < 5; i++)
            {
                var saveResult = await attachmentRepository.SaveAsync(CreateTestPngBytes(), $"chart{i}.png");
                Assert.True(saveResult.Success);
                attachmentIds.Add(saveResult.Attachment!.Id);
            }

            var note = MakeNote("body", DateTime.Now) with { AttachmentIds = attachmentIds.ToImmutableArray() };
            var item = new NoteTimelineItemViewModel(
                note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
                attachmentRepository, maxRenderedThumbnails: 2);

            await item.ThumbnailLoadTask!;

            Assert.Equal(2, item.Thumbnails.Count);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Note Thumbnail Limit, Task 2 - clicking "+N" reveals the rest): the
    /// command must decode and append every attachment beyond MaxRenderedThumbnails into Thumbnails,
    /// and ExtraAttachmentCountText must go empty once done (nothing left to report as overflow).</summary>
    [AvaloniaFact]
    public async Task ExpandRemainingThumbnailsCommand_LoadsTheRest_AndClearsExtraAttachmentCountText()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);
            var attachmentIds = new List<Guid>();
            for (int i = 0; i < 5; i++)
            {
                var saveResult = await attachmentRepository.SaveAsync(CreateTestPngBytes(), $"chart{i}.png");
                Assert.True(saveResult.Success);
                attachmentIds.Add(saveResult.Attachment!.Id);
            }

            var note = MakeNote("body", DateTime.Now) with { AttachmentIds = attachmentIds.ToImmutableArray() };
            var item = new NoteTimelineItemViewModel(
                note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
                attachmentRepository, maxRenderedThumbnails: 2);

            await item.ThumbnailLoadTask!;
            Assert.Equal(2, item.Thumbnails.Count);
            Assert.Equal("+3", item.ExtraAttachmentCountText);
            Assert.True(item.ExpandRemainingThumbnailsCommand.CanExecute(null));

            await item.ExpandRemainingThumbnailsCommand.ExecuteAsync(null);

            Assert.Equal(5, item.Thumbnails.Count);
            Assert.Equal(string.Empty, item.ExtraAttachmentCountText);
            Assert.False(item.ExpandRemainingThumbnailsCommand.CanExecute(null));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Note Thumbnail Limit, Task 2): with no overflow at all, the command must
    /// never become executable - there is nothing for it to reveal.</summary>
    [Fact]
    public void ExpandRemainingThumbnailsCommand_CannotExecute_WhenNoOverflowExists()
    {
        var note = MakeNote("body", DateTime.Now) with
        {
            AttachmentIds = ImmutableArray.Create(Guid.NewGuid(), Guid.NewGuid())
        };
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.False(item.ExpandRemainingThumbnailsCommand.CanExecute(null));
    }

    /// <summary>sa_improve (Inline Mode bottom thumbnail row sync): in Inline display mode,
    /// an attachment referenced by a [[note-image:{guid}]] token in Note.Body is rendered inline in the
    /// body and is excluded from the initial Bottom thumbnail row to prevent duplicate display.</summary>
    [AvaloniaFact]
    public async Task LoadThumbnailsAsync_InlineMode_AttachmentReferencedByInlineToken_IsExcludedFromThumbnailsInitially()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);
            var saveResult = await attachmentRepository.SaveAsync(CreateTestPngBytes(), "chart.png");
            Assert.True(saveResult.Success);
            var attachmentId = saveResult.Attachment!.Id;

            var note = MakeNote($"見て{NoteImageTokenExtractor.Build(attachmentId)}良い", DateTime.Now)
                with { AttachmentIds = ImmutableArray.Create(attachmentId) };
            var item = new NoteTimelineItemViewModel(
                note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
                attachmentRepository, imageDisplayMode: NoteImageDisplayMode.Inline);

            await item.ThumbnailLoadTask!;

            Assert.Empty(item.Thumbnails);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (Inline Mode "+N" expand bug - reported: clicking "+" in Inline
    /// display mode does not reveal the remaining images): ExpandRemainingThumbnailsCommand decodes
    /// the overflow attachments into ThumbnailsByAttachmentId, but NoteCardView's code-behind
    /// (RebuildBody) only re-renders the body's inline images in response to a
    /// PropertyChanged(BodySegments) notification. The command must raise that notification once the
    /// newly-decoded images are ready, or the View never learns it needs to redraw even though the
    /// underlying data is already there.</summary>
    [AvaloniaFact]
    public async Task ExpandRemainingThumbnailsCommand_InlineMode_RaisesBodySegmentsChanged_SoTheViewRedraws()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);
            var attachmentIds = new List<Guid>();
            for (int i = 0; i < 3; i++)
            {
                var saveResult = await attachmentRepository.SaveAsync(CreateTestPngBytes(), $"chart{i}.png");
                Assert.True(saveResult.Success);
                attachmentIds.Add(saveResult.Attachment!.Id);
            }

            var body = string.Concat(attachmentIds.Select(NoteImageTokenExtractor.Build));
            var note = MakeNote(body, DateTime.Now) with { AttachmentIds = attachmentIds.ToImmutableArray() };
            var item = new NoteTimelineItemViewModel(
                note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
                attachmentRepository, imageDisplayMode: NoteImageDisplayMode.Inline, maxRenderedThumbnails: 1);

            await item.ThumbnailLoadTask!;
            Assert.True(item.ExpandRemainingThumbnailsCommand.CanExecute(null));

            var raisedPropertyNames = new List<string?>();
            item.PropertyChanged += (_, e) => raisedPropertyNames.Add(e.PropertyName);

            await item.ExpandRemainingThumbnailsCommand.ExecuteAsync(null);

            Assert.Contains(nameof(NoteTimelineItemViewModel.BodySegments), raisedPropertyNames);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>The same attachment must still appear in the Bottom row when Image Display Mode =
    /// AttachmentList - the fix must only suppress the duplicate while it's actually being rendered
    /// inline, not unconditionally whenever a body happens to contain a token (e.g. a Note attached
    /// while Inline was the active setting, viewed after switching the setting back).</summary>
    [AvaloniaFact]
    public async Task LoadThumbnailsAsync_AttachmentListMode_AttachmentReferencedByInlineToken_StillAppearsInThumbnails()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);
            var saveResult = await attachmentRepository.SaveAsync(CreateTestPngBytes(), "chart.png");
            Assert.True(saveResult.Success);
            var attachmentId = saveResult.Attachment!.Id;

            var note = MakeNote($"見て{NoteImageTokenExtractor.Build(attachmentId)}良い", DateTime.Now)
                with { AttachmentIds = ImmutableArray.Create(attachmentId) };
            var item = new NoteTimelineItemViewModel(
                note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
                attachmentRepository, imageDisplayMode: NoteImageDisplayMode.AttachmentList);

            await item.ThumbnailLoadTask!;

            Assert.Single(item.Thumbnails);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_improve (Inline Mode bottom thumbnail row sync): in Inline display mode,
    /// initial inline-referenced attachments are excluded from Thumbnails (0 items), but clicking
    /// "+N" adds the overflow attachments into Thumbnails (1 item) so they render in the bottom row.</summary>
    [AvaloniaFact]
    public async Task LoadThumbnailsAsync_InlineMode_PopulatesThumbnailsAndExpandsRemaining()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);
            var attachmentIds = new List<Guid>();
            for (int i = 0; i < 3; i++)
            {
                var saveResult = await attachmentRepository.SaveAsync(CreateTestPngBytes(), $"chart{i}.png");
                Assert.True(saveResult.Success);
                attachmentIds.Add(saveResult.Attachment!.Id);
            }

            var body = string.Concat(attachmentIds.Select(NoteImageTokenExtractor.Build));
            var note = MakeNote(body, DateTime.Now) with { AttachmentIds = attachmentIds.ToImmutableArray() };
            var item = new NoteTimelineItemViewModel(
                note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
                attachmentRepository, imageDisplayMode: NoteImageDisplayMode.Inline, maxRenderedThumbnails: 2);

            await item.ThumbnailLoadTask!;

            Assert.Empty(item.Thumbnails);
            Assert.Equal("+1", item.ExtraAttachmentCountText);

            await item.ExpandRemainingThumbnailsCommand.ExecuteAsync(null);

            Assert.Single(item.Thumbnails);
            Assert.Equal(string.Empty, item.ExtraAttachmentCountText);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    private static byte[] CreateTestPngBytes(int width = 40, int height = 40)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    /// <summary>Task B (SAで実装, Note Tab Enhancements): clicking a decoded thumbnail's
    /// OpenAttachmentOriginalCommand relays that attachment's file path to the OS-open callback
    /// (fix request: confirm original upload size via the OS's own image viewer). AvaloniaFact
    /// (not plain Fact, unlike the rest of this file) - decoding a real Avalonia Bitmap requires
    /// the headless platform's bitmap loader, which only [AvaloniaFact] initializes.</summary>
    [AvaloniaFact]
    public async Task OpenAttachmentOriginal_InvokesCallback_WithTheAttachmentsFilePath()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await schemaInitializer.InitializeAsync();
            var attachmentRepository = new AttachmentRepository(connectionManager, NullLogger<AttachmentRepository>.Instance);
            var saveResult = await attachmentRepository.SaveAsync(CreateTestPngBytes(), "original.png");
            Assert.True(saveResult.Success);

            var note = MakeNote("body", DateTime.Now) with { AttachmentIds = ImmutableArray.Create(saveResult.Attachment!.Id) };
            string? openedPath = null;
            var item = new NoteTimelineItemViewModel(
                note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
                attachmentRepository, onOpenAttachmentRequested: path => openedPath = path);

            await item.ThumbnailLoadTask!;
            Assert.Single(item.Thumbnails);

            item.OpenAttachmentOriginalCommand.Execute(item.Thumbnails[0]);

            Assert.Equal(attachmentRepository.GetFilePath(saveResult.Attachment), openedPath);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (Note Tab Polish round, bug #5, 4th investigation pass): the previous
    /// fix (setting ProcessStartInfo.WorkingDirectory to the attachment's own folder) was disproven by
    /// the user's own JSON-structured diagnostic log - WorkingDirectory was confirmed correctly set,
    /// yet the identical System.ComponentModel.Win32Exception (error 1155, ERROR_NO_ASSOCIATION)
    private sealed class FakeExternalFileOpener : IExternalFileOpener
    {
        public List<string> OpenedFiles { get; } = new();
        public List<string> OpenedUrls { get; } = new();

        public bool OpenFile(string filePath)
        {
            OpenedFiles.Add(filePath);
            return true;
        }

        public bool OpenUrl(string url)
        {
            OpenedUrls.Add(url);
            return true;
        }
    }

    /// <summary>Tests that clicking an attachment thumbnail delegates to IExternalFileOpener to open the original file.</summary>
    [Fact]
    public void OpenAttachmentOriginal_DelegatesToExternalFileOpener()
    {
        var fakeOpener = new FakeExternalFileOpener();
        var item = new NoteTimelineItemViewModel(
            MakeNote("body", DateTime.Now),
            isExpanded: false,
            onTogglePinnedRequested: _ => Task.CompletedTask,
            onDeleteRequested: _ => Task.CompletedTask,
            onEditRequested: _ => { },
            onOpenUrlRequested: _ => { },
            onViewChartRequested: _ => { },
            onOpenDetailRequested: _ => { },
            onHashtagFilterRequested: _ => { },
            onHashtagSearchRequested: _ => { },
            attachmentRepository: null!,
            onOpenAttachmentRequested: path => fakeOpener.OpenFile(path));

        var thumbnail = new NoteThumbnailItem(null!, @"C:\test\img.png");
        item.OpenAttachmentOriginalCommand.Execute(thumbnail);

        Assert.Single(fakeOpener.OpenedFiles);
        Assert.Equal(@"C:\test\img.png", fakeOpener.OpenedFiles[0]);
    }

    /// <summary>Tests that clicking a URL in a note delegates to IExternalFileOpener to open the browser.</summary>
    [Fact]
    public void OpenUrl_DelegatesToExternalFileOpener()
    {
        var fakeOpener = new FakeExternalFileOpener();
        var item = new NoteTimelineItemViewModel(
            MakeNote("body", DateTime.Now),
            isExpanded: false,
            onTogglePinnedRequested: _ => Task.CompletedTask,
            onDeleteRequested: _ => Task.CompletedTask,
            onEditRequested: _ => { },
            onOpenUrlRequested: url => fakeOpener.OpenUrl(url),
            onViewChartRequested: _ => { },
            onOpenDetailRequested: _ => { },
            onHashtagFilterRequested: _ => { },
            onHashtagSearchRequested: _ => { },
            attachmentRepository: null!);

        item.OpenUrlCommand.Execute("https://example.com");

        Assert.Single(fakeOpener.OpenedUrls);
        Assert.Equal("https://example.com", fakeOpener.OpenedUrls[0]);
    }

    [Fact]
    public void ExtraAttachmentCountText_WithFourAttachments_ReportsOneExtra()
    {
        var note = MakeNote("body", DateTime.Now) with
        {
            AttachmentIds = ImmutableArray.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())
        };
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.Equal("+1", item.ExtraAttachmentCountText);
    }

    [Fact]
    public void ExtraAttachmentCountText_WithThreeOrFewerAttachments_IsEmpty()
    {
        var note = MakeNote("body", DateTime.Now) with
        {
            AttachmentIds = ImmutableArray.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())
        };
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.Equal(string.Empty, item.ExtraAttachmentCountText);
    }

    /// <summary>sa_implement (Note Thumbnail Limit): MaxRenderedThumbnails is now a ctor-snapshotted
    /// value (Settings &gt; Notes, defaulting to 3) rather than a hardcoded constant -
    /// ExtraAttachmentCountText must reflect whatever value was actually passed in.</summary>
    [Fact]
    public void ExtraAttachmentCountText_WithCustomMaxRenderedThumbnails_ReflectsTheConfiguredLimit()
    {
        var note = MakeNote("body", DateTime.Now) with
        {
            AttachmentIds = ImmutableArray.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())
        };
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            maxRenderedThumbnails: 5);

        Assert.Equal(string.Empty, item.ExtraAttachmentCountText);
    }

    [Fact]
    public void RequiresCollapseToggle_TrueWhenBodyExceedsDefaultMaxCharacters()
    {
        var note = MakeNote(new string('a', 151), DateTime.Now);
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.True(item.RequiresCollapseToggle);
    }

    /// <summary>sa_minimal_fix (Notes-only Settings, ReadMoreThreshold fix request #1): kept at 10/11
    /// newlines regardless of the production default (150/5 as of the latest fix request) so this
    /// test still isolates the newline-counting logic (CountNewlines) from whatever that default
    /// happens to be -
    /// explicitly passing readMoreMaxLines rather than relying on NoteTimelineItemViewModel's own
    /// default parameter value.</summary>
    [Fact]
    public void RequiresCollapseToggle_TrueWhenMoreThanConfiguredMaxLines()
    {
        var body = string.Join("\n", Enumerable.Repeat("line", 12)); // 11 newlines
        var note = MakeNote(body, DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            readMoreMaxCharacters: 200, readMoreMaxLines: 10);

        Assert.True(item.RequiresCollapseToggle);
    }

    [Fact]
    public void RequiresCollapseToggle_FalseForShortSingleLineBody()
    {
        var note = MakeNote("short note", DateTime.Now);
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.False(item.RequiresCollapseToggle);
    }

    [Fact]
    public void DisplayBody_WhenCollapsedAndTooLong_IsTruncatedToDefaultMaxCharacters()
    {
        var note = MakeNote(new string('a', 400), DateTime.Now);
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.Equal(150, item.DisplayBody.Length);
    }

    [Fact]
    public void DisplayBody_WhenExpanded_ReturnsFullBody()
    {
        var note = MakeNote(new string('a', 400), DateTime.Now);
        var item = new NoteTimelineItemViewModel(note, true, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.Equal(400, item.DisplayBody.Length);
    }

    /// <summary>sa_implement (Notes-only Settings & Thread Collapsing Task 2, docs/sa_implementation_plan):
    /// the "Read more" character-count threshold must be driven by the caller-supplied
    /// readMoreMaxCharacters/readMoreMaxLines constructor values (sourced from
    /// INotesSettingsManager in production) rather than a fixed 300, so Settings &gt; Notes changes
    /// actually take effect on the next-created card.</summary>
    [Fact]
    public void DisplayBody_WithCustomReadMoreMaxCharacters_TruncatesAtConfiguredThreshold()
    {
        var note = MakeNote(new string('a', 400), DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            readMoreMaxCharacters: 50, readMoreMaxLines: 10);

        Assert.True(item.RequiresCollapseToggle);
        Assert.Equal(50, item.DisplayBody.Length);
    }

    /// <summary>Companion to the above for the newline-count threshold: a body with 6 newlines must
    /// collapse when readMoreMaxLines is configured to 5, even though it is far under the default
    /// 300-character limit.</summary>
    [Fact]
    public void RequiresCollapseToggle_WithCustomReadMoreMaxLines_CollapsesAtConfiguredThreshold()
    {
        var body = string.Join("\n", Enumerable.Repeat("line", 7)); // 6 newlines
        var note = MakeNote(body, DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            readMoreMaxCharacters: 300, readMoreMaxLines: 5);

        Assert.True(item.RequiresCollapseToggle);
    }

    /// <summary>sa_implement (Reply-Leaf Restriction & Deletion Tombstone, Task 3): the default
    /// construction (canReply=true, isTombstone=false) represents an ordinary, repliable leaf Note -
    /// ReplyCommand must be executable.</summary>
    [Fact]
    public void ReplyCommand_CanExecute_TrueForOrdinaryLeafNote()
    {
        var note = MakeNote("leaf", DateTime.Now);
        var item = new NoteTimelineItemViewModel(note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback);

        Assert.True(item.ReplyCommand.CanExecute(null));
    }

    /// <summary>canReply=false represents a Note that already has a live (or surviving-tombstone)
    /// reply of its own - not the current end of its branch, so Reply must be disabled (spec: only
    /// the last article of the thread may be replied to).</summary>
    [Fact]
    public void ReplyCommand_CanExecute_FalseWhenCanReplyIsFalse()
    {
        var note = MakeNote("has a reply already", DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            canReply: false);

        Assert.False(item.ReplyCommand.CanExecute(null));
    }

    /// <summary>Regression guard: a tombstone must never be repliable even if its raw leaf status
    /// (canReply) happens to be true - CanExecuteReply must combine both, not just gate on CanReply
    /// alone.</summary>
    [Fact]
    public void ReplyCommand_CanExecute_FalseWhenIsTombstone_EvenIfCanReplyIsTrue()
    {
        var note = MakeNote("deleted", DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            isTombstone: true, canReply: true);

        Assert.False(item.ReplyCommand.CanExecute(null));
    }

    /// <summary>Quote, unlike Reply, is not restricted to the thread's leaf - only a tombstone
    /// disables it.</summary>
    [Fact]
    public void QuoteCommand_CanExecute_TrueForNonLeafLiveNote_RegardlessOfCanReply()
    {
        var note = MakeNote("has a reply already", DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            canReply: false);

        Assert.True(item.QuoteCommand.CanExecute(null));
    }

    /// <summary>Quoting a deletion tombstone has no product meaning (spec: reply/quote on a deletion
    /// trace is always disallowed).</summary>
    [Fact]
    public void QuoteCommand_CanExecute_FalseWhenIsTombstone()
    {
        var note = MakeNote("deleted", DateTime.Now);
        var item = new NoteTimelineItemViewModel(
            note, false, NoOpAsyncCallback, NoOpAsyncCallback, NoOpItemCallback, NoOpUrlCallback, NoOpItemCallback, NoOpItemCallback, NoOpUrlCallback, NoOpUrlCallback,
            isTombstone: true);

        Assert.False(item.QuoteCommand.CanExecute(null));
    }

    /// <summary>sa_minimal_fix (Notes-only Settings, ReadMoreThreshold fix request #1): reproduces the
    /// reported bug - changing a Settings &gt; Notes value while the Notes tab is already open must
    /// update the already-rendered cards WITHOUT any other action (switching tabs, editing a Note,
    /// etc.) forcing a RefreshAsync. Root cause was that NoteTimelineViewModel never subscribed to
    /// INotesSettingsManager.PropertyChanged, so a value change only reached CreateItemViewModel on
    /// some unrelated next refresh. Deliberately does NOT call timeline.RefreshAsync() itself -
    /// doing so would trivially pass even without the constructor subscription fix, since
    /// CreateItemViewModel always re-reads current settings on any refresh regardless of what
    /// triggered it.</summary>
    [Fact]
    public async Task ChangingNotesSettingsManagerProperty_AutomaticallyRefreshesAlreadyDisplayedCards()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);
            var note = MakeNote(new string('a', 250), DateTime.Now);
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            Assert.True(timeline.DisplayedNotes.Single().RequiresCollapseToggle);

            var refreshedTcs = new TaskCompletionSource();
            void OnDisplayedNotesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => refreshedTcs.TrySetResult();
            timeline.DisplayedNotes.CollectionChanged += OnDisplayedNotesChanged;
            try
            {
                notesSettingsManager.SetReadMoreMaxCharacters(500);
                await refreshedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                timeline.DisplayedNotes.CollectionChanged -= OnDisplayedNotesChanged;
            }

            Assert.False(timeline.DisplayedNotes.Single().RequiresCollapseToggle);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Notes専用「外観」設定, docs/sa_implementation_plan_notes_appearance
    /// Task 3): when Settings &gt; Notes has a custom BodyFontSize/BodyTextColor/BodyBackgroundColor
    /// configured, cards produced by RefreshAsync must carry the matching values so NoteCardView
    /// renders independently of Settings &gt; Theme/Fonts.</summary>
    [Fact]
    public async Task RefreshAsync_WithCustomBodyFontSizeAndColor_ProducesItemsCarryingMatchingValues()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var bodyTextColor = IndicatorColor.FromRgb(0x77, 0x88, 0x99);
            var bodyBackgroundColor = IndicatorColor.FromRgb(0x10, 0x20, 0x30);
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetBodyFontSize(20.0);
            notesSettingsManager.SetBodyTextColor(bodyTextColor);
            notesSettingsManager.SetBodyBackgroundColor(bodyBackgroundColor);

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);

            var note = MakeNote("plain note body", DateTime.Now);
            await noteRepository.CreateAsync(note);

            await timeline.RefreshAsync();

            var item = Assert.Single(timeline.DisplayedNotes);
            Assert.Equal(20.0, item.BodyFontSize);
            Assert.Equal(bodyTextColor, item.BodyTextColor);
            Assert.Equal(bodyBackgroundColor, item.BodyBackgroundColor);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (Notes専用「外観」設定の再構成, docs/sa_fix_plan_notes_appearance_restructure):
    /// when Settings &gt; Notes has a custom UrlColor/HashtagColor configured, cards produced by
    /// RefreshAsync must carry the matching Color on UrlColor/HashtagColor so NoteCardView's
    /// code-behind can turn it into a Brush when actually rendering (on the UI thread) - the default
    /// (unconfigured) case is covered implicitly by every other test in this file leaving both null
    /// and relying on the style's own foreground (itself bound to BodyTextColor). Asserts the plain
    /// Color value (not a SolidColorBrush) deliberately: constructing an Avalonia Brush off the UI
    /// thread throws "Call from invalid thread", which is exactly why NoteTimelineItemViewModel
    /// exposes Color instead of IBrush in the first place.</summary>
    [Fact]
    public async Task RefreshAsync_WithCustomUrlAndHashtagColors_ProducesItemsCarryingMatchingColors()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var urlColor = IndicatorColor.FromRgb(0x11, 0x22, 0x33);
            var hashtagColor = IndicatorColor.FromRgb(0x44, 0x55, 0x66);
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetUrlColor(urlColor);
            notesSettingsManager.SetHashtagColor(hashtagColor);

            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);

            var note = MakeNote("#earnings https://example.com/ir", DateTime.Now,
                hashtags: ImmutableArray.Create("earnings"), linkUrls: ImmutableArray.Create("https://example.com/ir"));
            await noteRepository.CreateAsync(note);

            await timeline.RefreshAsync();

            var item = Assert.Single(timeline.DisplayedNotes);
            Assert.Equal(urlColor, item.UrlColor);
            Assert.Equal(hashtagColor, item.HashtagColor);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Notes メインタイムライン インフィニットスクロール Task 4,
    /// docs/sa_implementation_plan): with 5 unrelated root Notes and Settings &gt; Notes'
    /// TimelinePageSize set to 2, RefreshAsync must only materialize the first 2 (pinned-first/CreatedAt-
    /// descending, same order as before pagination existed) into DisplayedNotes and report that more
    /// remain via HasMoreVisibleNotes.</summary>
    [Fact]
    public async Task RefreshAsync_WithSmallTimelinePageSize_OnlyLoadsFirstPage()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetTimelinePageSize(2);
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);

            var notes = Enumerable.Range(1, 5).Select(day => MakeNote($"Note {day}", new DateTime(2026, 8, day))).ToList();
            foreach (var note in notes)
            {
                await noteRepository.CreateAsync(note);
            }

            await timeline.RefreshAsync();

            // CreatedAt-descending: day 5, day 4 are the newest two.
            Assert.Equal(new[] { notes[4].Id, notes[3].Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.True(timeline.HasMoreVisibleNotes);
            Assert.False(timeline.IsLoadingMoreNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Notes メインタイムライン インフィニットスクロール Task 4):
    /// LoadMoreVisibleNotesAsync must append the next page onto the end of DisplayedNotes - via
    /// BulkObservableCollection.AddRange, not a ReplaceRange - so the already-displayed first-page
    /// card instances are left untouched (a scroll-position-preserving requirement no reference-equality
    /// check on the underlying data alone would catch). A second call once every visible Note is
    /// already displayed must be a no-op (Inverse: ¬P ⇒ ¬Q from the implementation plan's Formal
    /// Methods section) rather than duplicating cards or throwing.</summary>
    [Fact]
    public async Task LoadMoreVisibleNotesAsync_AppendsNextPage_PreservesExistingInstances_AndNoOpsOnceExhausted()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetTimelinePageSize(2);
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);

            var notes = Enumerable.Range(1, 5).Select(day => MakeNote($"Note {day}", new DateTime(2026, 8, day))).ToList();
            foreach (var note in notes)
            {
                await noteRepository.CreateAsync(note);
            }

            await timeline.RefreshAsync();
            var firstPageInstances = timeline.DisplayedNotes.ToList();

            await timeline.LoadMoreVisibleNotesAsync();

            Assert.Equal(4, timeline.DisplayedNotes.Count);
            Assert.Equal(new[] { notes[4].Id, notes[3].Id, notes[2].Id, notes[1].Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.Same(firstPageInstances[0], timeline.DisplayedNotes[0]);
            Assert.Same(firstPageInstances[1], timeline.DisplayedNotes[1]);
            Assert.True(timeline.HasMoreVisibleNotes);

            await timeline.LoadMoreVisibleNotesAsync();
            Assert.Equal(5, timeline.DisplayedNotes.Count);
            Assert.False(timeline.HasMoreVisibleNotes);

            // Every visible Note is already displayed - a further call must not duplicate anything.
            await timeline.LoadMoreVisibleNotesAsync();
            Assert.Equal(5, timeline.DisplayedNotes.Count);
            Assert.False(timeline.IsLoadingMoreNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Notes メインタイムライン インフィニットスクロール Task 4): with
    /// TimelinePageSize set to 1 but a 2-post reply chain (root + 1 reply, below the collapse
    /// threshold so both stay visible), a naive flat-index page cut after the first post would reveal
    /// the root with its connector line drawn toward a reply that isn't displayed yet. RefreshAsync
    /// must instead extend the first page to keep the whole chain together.</summary>
    [Fact]
    public async Task RefreshAsync_PageSizeWouldSplitAReplyChain_ExtendsThePageToKeepItTogether()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetTimelinePageSize(1);
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);

            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);

            await timeline.RefreshAsync();

            Assert.Equal(new[] { a.Id, b.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.False(timeline.HasMoreVisibleNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Notes メインタイムライン インフィニットスクロール Task 4): reuses the
    /// same 5-post collapsing thread as RefreshAsync_LongReplyChain_CollapsesMiddleAndFlagsRootCard
    /// (only A/D/E survive collapse; B/C are hidden) with TimelinePageSize=1, to prove the
    /// collapse-hidden posts never count toward the page size or an infinite-scroll load: the visible
    /// universe is 3 (not 5), the first page is exactly [A] (D doesn't directly follow A once B/C are
    /// collapsed out, so there is nothing to extend across), and D/E - which do connect to each other -
    /// load together as one inseparable page rather than being split further.</summary>
    [Fact]
    public async Task RefreshAsync_CollapsedThread_HiddenRepliesNeverCountTowardPagingOrLoadMore()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetTimelinePageSize(1);
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);

            var a = MakeNote("A", new DateTime(2026, 8, 1));
            await noteRepository.CreateAsync(a);
            var b = MakeNote("B", new DateTime(2026, 8, 2)) with { ParentNoteId = a.Id };
            await noteRepository.CreateAsync(b);
            var c = MakeNote("C", new DateTime(2026, 8, 3)) with { ParentNoteId = b.Id };
            await noteRepository.CreateAsync(c);
            var d = MakeNote("D", new DateTime(2026, 8, 4)) with { ParentNoteId = c.Id };
            await noteRepository.CreateAsync(d);
            var e = MakeNote("E", new DateTime(2026, 8, 5)) with { ParentNoteId = d.Id };
            await noteRepository.CreateAsync(e);

            await timeline.RefreshAsync();

            Assert.Equal(new[] { a.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.True(timeline.HasMoreVisibleNotes);

            await timeline.LoadMoreVisibleNotesAsync();

            Assert.Equal(new[] { a.Id, d.Id, e.Id }, timeline.DisplayedNotes.Select(n => n.Note.Id));
            Assert.False(timeline.HasMoreVisibleNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Notes メインタイムライン インフィニットスクロール Task 4, Converse
    /// check from the implementation plan's Formal Methods section): a fresh RefreshAsync call - the
    /// same one every filter/search-box keystroke already triggers - must reset the infinite-scroll
    /// cursor back down to a single page, not keep whatever expanded count LoadMoreVisibleNotesAsync
    /// had previously reached. Otherwise, changing the filter after scrolling deep into the old result
    /// set would silently carry the old page count into the unrelated new one.</summary>
    [Fact]
    public async Task RefreshAsync_CalledAgainAfterLoadMore_ResetsBackToASinglePage()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetTimelinePageSize(2);
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);

            var notes = Enumerable.Range(1, 5).Select(day => MakeNote($"Note {day}", new DateTime(2026, 8, day))).ToList();
            foreach (var note in notes)
            {
                await noteRepository.CreateAsync(note);
            }

            await timeline.RefreshAsync();
            await timeline.LoadMoreVisibleNotesAsync();
            Assert.Equal(4, timeline.DisplayedNotes.Count);

            await timeline.RefreshAsync();

            Assert.Equal(2, timeline.DisplayedNotes.Count);
            Assert.True(timeline.HasMoreVisibleNotes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task SaveEdit_FromDetailView_UpdatesSelectedDetailItemCatalystDateAndPreservesOnReEdit()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir);
            var initialDate = DateTime.Today.AddDays(5);
            var note = MakeNote("test catalyst note", DateTime.Now) with { CatalystDate = initialDate };
            await noteRepository.CreateAsync(note);
            await timeline.RefreshAsync();

            // Open detail view
            timeline.DisplayedNotes[0].OpenDetailCommand.Execute(null);
            Assert.NotNull(timeline.SelectedDetailItem);
            Assert.Equal(initialDate, timeline.SelectedDetailItem!.Note.CatalystDate);
            Assert.True(timeline.IsDetailVisible);

            // Edit from detail view
            timeline.SelectedDetailItem.EditCommand.Execute(null);
            Assert.NotNull(timeline.EditingNote);
            Assert.False(timeline.IsDetailVisible);
            Assert.Equal(initialDate, timeline.EditingNote!.CatalystDate);

            // Change catalyst date and save
            var updatedDate = DateTime.Today.AddDays(10);
            timeline.EditingNote.CatalystDate = updatedDate;
            await timeline.SaveEditCommand.ExecuteAsync(null);

            // SelectedDetailItem must reflect updated catalyst date
            Assert.Null(timeline.EditingNote);
            Assert.True(timeline.IsDetailVisible);
            Assert.NotNull(timeline.SelectedDetailItem);
            Assert.Equal(updatedDate, timeline.SelectedDetailItem!.Note.CatalystDate);

            // Re-open edit from detail view: must retain updated date and not revert
            timeline.SelectedDetailItem.EditCommand.Execute(null);
            Assert.NotNull(timeline.EditingNote);
            Assert.Equal(updatedDate, timeline.EditingNote!.CatalystDate);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task UpcomingCatalysts_FiltersByRetentionDaysAndLimitsCount()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            var (timeline, noteRepository, _) = await CreateTimelineAsync(tempDir, notesSettingsManager: notesSettingsManager);

            var today = DateTime.Today;
            // Create notes from -2 days ago to +8 days ahead
            var past2 = MakeNote("Past 2", DateTime.Now.AddDays(-5)) with { CatalystDate = today.AddDays(-2) };
            var past1 = MakeNote("Past 1", DateTime.Now.AddDays(-4)) with { CatalystDate = today.AddDays(-1) };
            var todayNote = MakeNote("Today", DateTime.Now.AddDays(-3)) with { CatalystDate = today };
            await noteRepository.CreateAsync(past2);
            await noteRepository.CreateAsync(past1);
            await noteRepository.CreateAsync(todayNote);

            for (int i = 1; i <= 8; i++)
            {
                var futureNote = MakeNote($"Future {i}", DateTime.Now.AddDays(-2)) with { CatalystDate = today.AddDays(i) };
                await noteRepository.CreateAsync(futureNote);
            }

            // Repository writes bypass GUI notifications; explicitly refresh metadata after seeding.
            await timeline.OpenTrashCommand.ExecuteAsync(null);

            // Default: retention = -1 (past 1 day included, past 2 excluded), limit = 7
            Assert.Equal(7, timeline.UpcomingCatalysts.Count);
            Assert.Equal(today.AddDays(-1), timeline.UpcomingCatalysts[0].CatalystDate);
            Assert.DoesNotContain(timeline.UpcomingCatalysts, c => c.Note.Id == past2.Id);

            // Change limit to 3: should take only 3
            notesSettingsManager.SetUpcomingCatalystsLimit(3);
            await timeline.RefreshAsync();
            Assert.Equal(3, timeline.UpcomingCatalysts.Count);

            // Change retention to 0 (only today and future): past 1 excluded
            notesSettingsManager.SetUpcomingCatalystsPastDaysRetention(0);
            await timeline.RefreshAsync();
            Assert.Equal(today, timeline.UpcomingCatalysts[0].CatalystDate);
            Assert.DoesNotContain(timeline.UpcomingCatalysts, c => c.Note.Id == past1.Id);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task LoadAvailableFilterOptionsAsync_HeadlessWithSynchronousDispatcher_UsesSnapshotProviderWithoutPerTickerMetadataReads()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var tagToSymbols = ImmutableDictionary.CreateBuilder<string, ImmutableHashSet<string>>(StringComparer.OrdinalIgnoreCase);
            tagToSymbols["AI"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "NVDA");
            tagToSymbols["Cloud"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "MSFT");

            var snapshot = new MetadataSearchSnapshot(
                recordsBySymbol: new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase),
                registeredTags: ImmutableArray.Create("Cloud", "AI"),
                tagToSymbols: tagToSymbols.ToImmutable(),
                symbolToTags: ImmutableDictionary<string, ImmutableArray<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
                unreadableSymbols: ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase),
                diagnostics: new MetadataSnapshotDiagnostics("fp", 2, 0, DateTime.UtcNow, DateTime.UtcNow, MetadataSnapshotIndexStatus.MemoryHit, MetadataLongTextMode.Full, 1));

            var snapshotProvider = new StubNoteSnapshotProvider(snapshot);
            var strictMarket = new Moq.Mock<IMarketDataProvider>(Moq.MockBehavior.Strict);
            strictMarket.Setup(m => m.GetAvailableTickersAsync()).Returns(Task.FromResult<IReadOnlyList<string>>(new[] { "MSFT", "NVDA" }));

            var (timeline, noteRepository, _) = await CreateTimelineAsync(
                tempDir,
                marketDataProvider: strictMarket.Object,
                dispatcherService: new SynchronousDispatcherService(),
                snapshotProvider: snapshotProvider);
            using (timeline)
            {
                await noteRepository.CreateAsync(MakeNote("NVDA GPU thesis", DateTime.UtcNow) with { RelatedTicker = "NVDA" });
                await noteRepository.CreateAsync(MakeNote("MSFT Azure thesis", DateTime.UtcNow.AddMinutes(-1)) with { RelatedTicker = "MSFT" });

                await timeline.LoadAvailableFilterOptionsAsync();

                Assert.Equal(new[] { "AI", "Cloud" }, timeline.AvailableRegisteredTags.ToArray());
                Assert.True(snapshotProvider.CallCount >= 1);
                strictMarket.Verify(m => m.GetMetadataAsync(Moq.It.IsAny<string>()), Moq.Times.Never);

                // Select the "AI" registered tag suggestion and verify filtering resolves via snapshot TagToSymbols
                timeline.SelectSuggestion(NoteScopeSuggestion.ForTag("AI"));
                await timeline.RefreshAsync();
                Assert.Single(timeline.DisplayedNotes);
                Assert.Equal("NVDA", timeline.DisplayedNotes[0].Note.RelatedTicker);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public void NoteTimelineItemViewModel_Dispose_IsIdempotentAndClearsThumbnails()
    {
        var note = MakeNote("dispose test", new DateTime(2026, 8, 1));
        var item = new NoteTimelineItemViewModel(
            note,
            isExpanded: false,
            NoOpAsyncCallback,
            NoOpAsyncCallback,
            NoOpItemCallback,
            NoOpUrlCallback,
            NoOpItemCallback,
            NoOpItemCallback,
            _ => { },
            _ => { },
            dispatcherService: new SynchronousDispatcherService());

        item.Dispose();
        item.Dispose();

        Assert.Empty(item.Thumbnails);
    }

    [Fact]
    public void NoteTimelineItemViewModel_DegradedSchema_DisablesWriteCommandsAndUsesReadOnlyBanner()
    {
        var schemaState = new StockAnalyzer.Core.Services.Notes.NoteSchemaState();
        schemaState.MarkDegradedReadOnly("future schema v99");
        var note = MakeNote("readonly card", new DateTime(2026, 8, 1));
        var item = new NoteTimelineItemViewModel(
            note,
            isExpanded: false,
            NoOpAsyncCallback,
            NoOpAsyncCallback,
            NoOpItemCallback,
            NoOpUrlCallback,
            NoOpItemCallback,
            NoOpItemCallback,
            _ => { },
            _ => { },
            dispatcherService: new SynchronousDispatcherService(),
            schemaState: schemaState);

        Assert.False(item.IsStorageWritable);
        Assert.False(item.TogglePinnedCommand.CanExecute(null));
        Assert.False(item.DeleteCommand.CanExecute(null));
        Assert.False(item.EditCommand.CanExecute(null));
        Assert.False(item.QuoteCommand.CanExecute(null));
        Assert.False(item.ReplyCommand.CanExecute(null));
        Assert.Equal(LocalizationManager.Instance["Note_ReadOnlyBanner"], item.StorageDisabledToolTip);
    }

    [Fact]
    public async Task NoteTimelineViewModel_CrossTabSync_ReloadsOtherTabAndIgnoresSelf()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var messenger = new StrongReferenceMessenger();
            var (tab1, repo, _) = await CreateTimelineAsync(tempDir, messenger: messenger);
            var (tab2, _, _) = await CreateTimelineAsync(tempDir, messenger: messenger);
            try
            {
                await tab1.RefreshAsync();
                await tab2.RefreshAsync();

                Assert.NotEqual(tab1.TabInstanceId, tab2.TabInstanceId);

                var created = MakeNote("from tab1", new DateTime(2026, 8, 5));
                await repo.CreateAsync(created);

                messenger.Send(new NotesChangedInAppMessage(tab1.TabInstanceId, NoteInAppChangeKind.Created, created.Id));

                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < deadline && tab2.DisplayedNotes.All(n => n.Note.Id != created.Id))
                {
                    await Task.Delay(25);
                }

                Assert.Contains(tab2.DisplayedNotes, n => n.Note.Id == created.Id);
                Assert.DoesNotContain(tab1.DisplayedNotes, n => n.Note.Id == created.Id);
            }
            finally
            {
                tab1.Dispose();
                tab2.Dispose();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task NoteTimelineViewModel_TriggerImmediateSearch_MatchesWithoutWaitingForDebounce()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (timeline, repo, _) = await CreateTimelineAsync(tempDir);
            try
            {
                await repo.CreateAsync(MakeNote("alpha signal", new DateTime(2026, 8, 5)));
                await repo.CreateAsync(MakeNote("beta noise", new DateTime(2026, 8, 6)));
                await timeline.RefreshAsync();

                timeline.SearchText = "alpha";
                await timeline.TriggerImmediateSearchAsync();

                Assert.Single(timeline.DisplayedNotes);
                Assert.Contains("alpha", timeline.DisplayedNotes[0].Note.Body, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                timeline.Dispose();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NDB02_TimelineForcedMutation_LeavesStoredNoteCacheAndMessagesUntouched(bool degraded, bool delete)
    {
        var messenger = new WeakReferenceMessenger();
        using var f = await Nt02Fixture.CreateAsync(readOnly: !degraded, messenger: messenger);
        var note = MakeNote("unchanged note", new DateTime(2026, 8, 12), "7203.T");
        await f.Repository.CreateAsync(note);
        await f.Timeline.RefreshAsync();
        var card = Assert.Single(f.Timeline.DisplayedNotes);
        int messages = 0;
        var recipient = new object();
        messenger.Register<NotesChangedInAppMessage>(recipient, (_, _) => messages++);
        if (degraded) f.Schema.MarkDegradedReadOnly("synthetic degradation before activation");
        var command = delete ? card.DeleteCommand : card.TogglePinnedCommand;
        Assert.False(command.CanExecute(null));
        await command.ExecuteAsync(null);
        var stored = await f.Repository.GetByIdAsync(note.Id);
        Assert.NotNull(stored);
        Assert.False(stored.IsPinned);
        Assert.False(stored.IsDeleted);
        Assert.Equal("unchanged note", stored.Body);
        Assert.Equal(0, f.MetadataChanges);
        Assert.Equal(0, messages);
    }

    [Fact]
    public async Task NDB02_GuiComposition_GivesWritableManagerTheSharedSchemaState()
    {
        using var fixture = global::StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create(readOnly: false);
        using var baseDirectory = fixture.UseAsBaseDirectory();
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MarketData:DailyDataPath"] = Path.Combine(fixture.Root, MarketDataSettings.DefaultDailyDataPath),
            ["MarketData:MetadataPath"] = Path.Combine(fixture.Root, MarketDataSettings.DefaultMetadataDataPath),
        }).Build());
        using var provider = services.BuildServiceProvider();
        var schema = provider.GetRequiredService<INoteSchemaState>();
        schema.MarkDegradedReadOnly("synthetic shared GUI state");
        var manager = provider.GetRequiredService<NoteDatabaseConnectionManager>();
        Assert.False(manager.IsAvailable);
        await Assert.ThrowsAsync<NoteDatabaseDegradedReadOnlyException>(() => manager.OpenConnectionAsync());
    }

    [Fact]
    public async Task P06_HealthyMissingDetailDatabaseDoesNotAcquireWriterOrCreateFile()
    {
        string directory = CreateIsolatedTempDirectory();
        try
        {
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: directory, pooling: false);
            INoteQueryService service = new NoteQueryService(new StorageAwareNoteReadConnectionFactory(manager, new NoteSchemaState()));
            Guid id = Guid.NewGuid();
            Assert.Null(await service.ForDetailReads.GetByIdAsync(id));
            Assert.Empty(await service.ForDetailReads.GetByIdsAsync([id]));
            Assert.Equal(NoteTraversalFlags.None, (await service.GetDescendantsAsync(id, true)).Flags);
            Assert.Equal(NoteTraversalFlags.None, (await service.GetAncestorsWithStatusAsync(id)).Flags);
            Assert.Empty(Directory.GetFileSystemEntries(directory));
        }
        finally { Directory.Delete(directory); }
    }

    [Theory]
    [InlineData("no provider")]
    [InlineData("missing seed")]
    [InlineData("unsupported")]
    [InlineData("cancel")]
    public async Task P06_UnavailableOrCancelledDetailNeverFallsBackOrShowsCachedBody(string kind)
    {
        using var f = await Nt02Fixture.CreateAsync(useQueryService: kind != "no provider");
        var seed = MakeNote("stale card", DateTime.UtcNow);
        if (kind != "missing seed") await f.Repository.CreateAsync(seed);
        if (kind == "unsupported") f.Query.Descendants = (_, _, _) => Task.FromResult(NoteTraversalResult.Unsupported);
        if (kind == "cancel") f.Query.Seed = (_, _) => throw new OperationCanceledException();
        f.Timeline.HandleOpenDetailForNote(seed);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.False(f.Timeline.IsDetailThreadLoading);
        Assert.False(f.Timeline.HasDetailContent);
        Assert.Equal(kind != "cancel", f.Timeline.IsDetailThreadUnavailable);
        Assert.Empty(f.Timeline.DetailReplies);
        Assert.Empty(f.Timeline.DetailAncestorChain);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task P06_CompleteDetailRestoresOnlyOriginalEntryReplyEligibility(bool entryAllowsReply)
    {
        var messenger = new WeakReferenceMessenger();
        using var f = await Nt02Fixture.CreateAsync(messenger: messenger);
        var leaf = MakeNote("verified leaf", DateTime.UtcNow);
        await f.Repository.CreateAsync(leaf);
        await f.Timeline.RefreshAsync();

        void Open(bool allow)
        {
            if (allow)
            {
                var card = Assert.Single(f.Timeline.DisplayedNotes);
                Assert.True(card.ReplyCommand.CanExecute(null));
                card.OpenDetailCommand.Execute(null);
            }
            else f.Timeline.HandleOpenDetailForNote(leaf);
        }
        async Task AssertReady(bool expected)
        {
            await f.Timeline.DetailThreadLoadTask!;
            Assert.True(f.Timeline.HasDetailContent);
            Assert.False(f.Timeline.IsDetailDepthExceeded);
            Assert.Equal(leaf.Id, f.Timeline.SelectedDetailItem!.Note.Id);
            Assert.Equal(expected, f.Timeline.SelectedDetailItem.ReplyCommand.CanExecute(null));
        }

        var original = f.Query.Descendants;
        Open(entryAllowsReply);
        await AssertReady(entryAllowsReply);
        var firstLoad = f.Timeline.DetailThreadLoadTask;

        // Test the read-status transition independently of graph construction; the complete reply
        // result remains the real read-only SQLite result. Refresh via the production message entry.
        f.Query.Descendants = async (id, includeDeleted, ct) =>
            (await original(id, includeDeleted, ct)) with { Flags = NoteTraversalFlags.DepthExceeded };
        messenger.Send(new NotesChangedInAppMessage(Guid.NewGuid(), NoteInAppChangeKind.Updated, leaf.Id));
        Assert.NotSame(firstLoad, f.Timeline.DetailThreadLoadTask);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.True(f.Timeline.IsDetailDepthExceeded);
        Assert.True(f.Timeline.HasDetailContent);
        Assert.Equal(leaf.Id, f.Timeline.SelectedDetailItem!.Note.Id);
        Assert.False(f.Timeline.SelectedDetailItem.ReplyCommand.CanExecute(null));

        f.Query.Descendants = original;
        messenger.Send(new NotesChangedInAppMessage(Guid.NewGuid(), NoteInAppChangeKind.Updated, leaf.Id));
        await AssertReady(entryAllowsReply);

        f.Timeline.BackToListCommand.Execute(null);
        Assert.Null(f.Timeline.SelectedDetailItem);
        await f.Timeline.RefreshAsync();
        Open(!entryAllowsReply);
        await AssertReady(!entryAllowsReply);
    }

    [Fact]
    public async Task P06_DepthBoundaryCannotReplyAndCompleteLeafKeepsExistingEligibility()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 8);
        var stamp = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var root = MakeNote("root", stamp);
        var branch = MakeNote("independent leaf", stamp.AddMinutes(1)) with { ParentNoteId = root.Id };
        var separate = MakeNote("complete separate root", stamp);
        var leaf = MakeNote("complete leaf", stamp.AddMinutes(1)) with { ParentNoteId = separate.Id };
        foreach (var n in new[] { root, branch, separate, leaf }) await f.Repository.CreateAsync(n);
        var chain = new List<Note>();
        var parent = root;
        for (int depth = 1; depth <= 65; depth++)
        {
            var next = MakeNote($"depth {depth}", stamp.AddMinutes(depth + 1)) with { ParentNoteId = parent.Id };
            await f.Repository.CreateAsync(next);
            chain.Add(next);
            parent = next;
        }

        f.Timeline.HandleOpenDetailForNote(root);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.True(f.Timeline.IsDetailDepthExceeded);
        Assert.False(f.Timeline.IsDetailCycle);
        Assert.True(f.Timeline.HasDetailContent);
        Assert.Equal(65, f.Timeline.DetailReplies.Count); // 64 chain rows and independent child.
        Assert.DoesNotContain(f.Timeline.DetailReplies, i => i.Note.Id == chain[64].Id);
        Assert.Contains(f.Timeline.DetailReplies, i => i.Note.Id == chain[63].Id && !i.ReplyCommand.CanExecute(null));
        Assert.Contains(f.Timeline.DetailReplies, i => i.Note.Id == branch.Id);
        Assert.False(f.Timeline.SelectedDetailItem!.ReplyCommand.CanExecute(null));
        Assert.All(f.Timeline.DetailReplies, i => Assert.False(i.ReplyCommand.CanExecute(null)));

        f.Timeline.HandleOpenDetailForNote(separate);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.True(f.Timeline.HasDetailContent);
        Assert.False(f.Timeline.IsDetailDepthExceeded);
        var completeLeaf = Assert.Single(f.Timeline.DetailReplies);
        Assert.Equal(leaf.Id, completeLeaf.Note.Id);
        Assert.True(completeLeaf.ReplyCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P06_CycleAncestorPrecedenceEmitsEachIdOnceWithoutDroppingSurvivingBranches(bool deletedAncestor)
    {
        using var f = await Nt02Fixture.CreateAsync();
        var stamp = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var a = MakeNote("A", stamp);
        var b = MakeNote("B body", stamp) with { ParentNoteId = a.Id, IsDeleted = deletedAncestor };
        a = a with { ParentNoteId = b.Id };
        var branch = MakeNote("reachable below B", stamp.AddMinutes(1)) with { ParentNoteId = b.Id };
        foreach (var n in new[] { a, b, branch }) await f.Repository.CreateAsync(n);
        f.Timeline.HandleOpenDetailForNote(a);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.True(f.Timeline.HasDetailContent);
        Assert.True(f.Timeline.IsDetailCycle);
        Assert.False(f.Timeline.IsDetailDepthExceeded);
        var displayedAncestor = Assert.Single(f.Timeline.DetailAncestorChain);
        Assert.Equal(b.Id, displayedAncestor.Note.Id);
        Assert.Equal(deletedAncestor, displayedAncestor.IsTombstone);
        var displayedReply = Assert.Single(f.Timeline.DetailReplies);
        Assert.Equal(branch.Id, displayedReply.Note.Id);
        Assert.Equal(a.Id, f.Timeline.SelectedDetailItem!.Note.Id);
        Assert.False(f.Timeline.SelectedDetailItem.ReplyCommand.CanExecute(null));
        Assert.False(displayedAncestor.ReplyCommand.CanExecute(null));
        Assert.False(displayedReply.ReplyCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P06_InTabDeleteRefreshesCurrentDetailWithoutRetainingDeletedBody(bool focal)
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 8);
        var root = MakeNote("parent body", DateTime.UtcNow);
        var child = MakeNote("reply body", root.CreatedAt.AddMinutes(1)) with { ParentNoteId = root.Id };
        await f.Repository.CreateAsync(root);
        await f.Repository.CreateAsync(child);
        f.Timeline.HandleOpenDetailForNote(root);
        await f.Timeline.DetailThreadLoadTask!;
        var priorDetail = f.Timeline.DetailThreadLoadTask;
        var target = focal ? f.Timeline.SelectedDetailItem! : Assert.Single(f.Timeline.DetailReplies);
        Assert.True(target.DeleteCommand.CanExecute(null));
        await target.DeleteCommand.ExecuteAsync(null);
        Assert.NotSame(priorDetail, f.Timeline.DetailThreadLoadTask);
        await f.Timeline.DetailThreadLoadTask!;

        Assert.True(f.Timeline.HasDetailContent);
        Assert.Equal(root.Id, f.Timeline.SelectedDetailItem!.Note.Id);
        Assert.Equal(focal, f.Timeline.SelectedDetailItem.IsTombstone);
        Assert.True((await f.Repository.GetByIdAsync(target.Note.Id))!.IsDeleted);
        if (focal)
        {
            Assert.Equal(child.Id, Assert.Single(f.Timeline.DetailReplies).Note.Id);
            Assert.False(f.Timeline.SelectedDetailItem.ReplyCommand.CanExecute(null));
        }
        else Assert.Empty(f.Timeline.DetailReplies);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P06_InTabDeletePublicationCannotReopenClosedOrSwitchedDetail(bool switchPage)
    {
        var dispatcher = new Nt02PublicationDispatcher();
        using var f = await Nt02Fixture.CreateAsync(dispatcher: dispatcher);
        var a = MakeNote("delete target", DateTime.UtcNow);
        var b = MakeNote("other detail", a.CreatedAt);
        await f.Repository.CreateAsync(a);
        await f.Repository.CreateAsync(b);
        f.Timeline.HandleOpenDetailForNote(a);
        await f.Timeline.DetailThreadLoadTask!;
        var target = f.Timeline.SelectedDetailItem!;
        dispatcher.HoldNextPublication = true;
        var delete = target.DeleteCommand.ExecuteAsync(null);
        try
        {
            await dispatcher.Queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (switchPage)
            {
                f.Timeline.HandleOpenDetailForNote(b);
                await f.Timeline.DetailThreadLoadTask!;
            }
            else f.Timeline.BackToListCommand.Execute(null);
        }
        finally { dispatcher.Release.TrySetResult(); }
        await delete;
        if (switchPage)
        {
            await f.Timeline.DetailThreadLoadTask!;
            Assert.Equal(b.Id, f.Timeline.SelectedDetailItem!.Note.Id);
            Assert.True(f.Timeline.HasDetailContent);
        }
        else
        {
            Assert.Null(f.Timeline.SelectedDetailItem);
            Assert.False(f.Timeline.IsDetailThreadLoading);
            Assert.False(f.Timeline.HasDetailContent);
        }
        Assert.True((await f.Repository.GetByIdAsync(a.Id))!.IsDeleted);
    }

    [Fact]
    public async Task P06_BothIncompleteReasonsSurvivePruningAndDeletedQuoteDoesNotLeak()
    {
        using var f = await Nt02Fixture.CreateAsync();
        var hidden = MakeNote("deleted quote body", DateTime.UtcNow);
        var focal = MakeNote("focal", hidden.CreatedAt) with { QuotedNoteId = hidden.Id };
        var reply = MakeNote("deleted leaf", hidden.CreatedAt) with { ParentNoteId = focal.Id, IsDeleted = true };
        await f.Repository.CreateAsync(hidden);
        await f.Repository.CreateAsync(focal);
        await f.Repository.SoftDeleteAsync(hidden.Id);
        f.Query.Descendants = (id, deleted, _) =>
        {
            Assert.Equal(focal.Id, id);
            Assert.True(deleted);
            return Task.FromResult(new NoteTraversalResult([reply], NoteTraversalFlags.DepthExceeded | NoteTraversalFlags.Cycle));
        };
        f.Timeline.HandleOpenDetailForNote(focal with { Body = "obsolete" });
        await f.Timeline.DetailThreadLoadTask!;
        Assert.Equal("focal", f.Timeline.SelectedDetailItem!.Note.Body);
        Assert.True(f.Timeline.HasDetailContent);
        Assert.True(f.Timeline.IsDetailDepthExceeded);
        Assert.True(f.Timeline.IsDetailCycle);
        Assert.Empty(f.Timeline.DetailReplies);
        Assert.True(f.Timeline.SelectedDetailItem.QuotedNoteWasDeleted);
        Assert.Empty(f.Timeline.SelectedDetailItem.QuotedNotePreviewExcerpt);
    }

    [Fact]
    public async Task P06_ABARejectsOlderPublicationAndCancelsOlderReader()
    {
        var dispatcher = new Nt02PublicationDispatcher();
        using var f = await Nt02Fixture.CreateAsync(dispatcher: dispatcher);
        var a = MakeNote("A", DateTime.UtcNow);
        var b = MakeNote("B", a.CreatedAt);
        await f.Repository.CreateAsync(a);
        await f.Repository.CreateAsync(b);
        var seedRead = f.Query.Seed;
        var tokenReceived = new TaskCompletionSource<System.Threading.CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Query.Seed = (id, ct) => { tokenReceived.TrySetResult(ct); return seedRead(id, ct); };
        f.Query.Descendants = (_, _, _) => Task.FromResult(new NoteTraversalResult([], NoteTraversalFlags.Cycle));
        dispatcher.HoldNextPublication = true;
        f.Timeline.HandleOpenDetailForNote(a);
        var stale = f.Timeline.DetailThreadLoadTask!;
        try
        {
            await dispatcher.Queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(f.Timeline.IsDetailThreadLoading);
            Assert.False(f.Timeline.HasDetailContent);
            f.Query.Descendants = (_, _, _) => Task.FromResult(NoteTraversalResult.Empty);
            f.Timeline.HandleOpenDetailForNote(b);
            await f.Timeline.DetailThreadLoadTask!;
            Assert.Equal(b.Id, f.Timeline.SelectedDetailItem!.Note.Id);
            Assert.True((await tokenReceived.Task).IsCancellationRequested);
            f.Timeline.HandleOpenDetailForNote(a);
            await f.Timeline.DetailThreadLoadTask!;
        }
        finally { dispatcher.Release.TrySetResult(); }
        await stale;
        Assert.Equal(a.Id, f.Timeline.SelectedDetailItem!.Note.Id);
        Assert.True(f.Timeline.HasDetailContent);
        Assert.False(f.Timeline.IsDetailCycle);
        Assert.False(f.Timeline.IsDetailThreadLoading);
    }

    [Fact]
    public async Task P06_ReadableDegradedDetailRetainsHealthyRowsWithoutWriter()
    {
        using var f = await Nt02Fixture.CreateAsync(managerChecksSchema: true);
        var root = MakeNote("parent", DateTime.UtcNow);
        var quote = MakeNote("fresh quote", root.CreatedAt);
        var reply = MakeNote("reply", root.CreatedAt) with { ParentNoteId = root.Id, QuotedNoteId = quote.Id };
        await f.Repository.CreateAsync(root);
        await f.Repository.CreateAsync(quote);
        await f.Repository.CreateAsync(reply);
        f.Timeline.HandleOpenDetailForNote(root);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.Equal(quote.Id, Assert.Single(f.Timeline.DetailReplies).QuotedNotePreview?.Id);
        f.Schema.MarkDegradedReadOnly("test read-only route");
        Assert.False(f.Manager.IsAvailable);
        f.Timeline.HandleOpenDetailForNote(root);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.False(f.Timeline.IsDetailThreadUnavailable);
        Assert.Equal(quote.Id, Assert.Single(f.Timeline.DetailReplies).QuotedNotePreview?.Id);
        Assert.False(f.Timeline.IsStorageWritable);
    }

    [Fact]
    public async Task NDB02_DetailQueryFailureInDegradedMode_ReportsUnavailableWithoutChangingReadRoute()
    {
        var warnings = new List<string>();
        var dispatcher = new Nt02PublicationDispatcher();
        using var f = await Nt02Fixture.CreateAsync(pageSize: 8, managerChecksSchema: true, dispatcher: dispatcher,
            timelineLogger: new Ndb02DelegateLogger<NoteTimelineViewModel>(warnings.Add));
        var parent = MakeNote("parent still present", new DateTime(2026, 8, 12));
        var reply = MakeNote("reply still present", new DateTime(2026, 8, 13)) with { ParentNoteId = parent.Id };
        await f.Repository.CreateAsync(parent);
        await f.Repository.CreateAsync(reply);
        await f.Timeline.RefreshAsync();
        var card = f.Timeline.DisplayedNotes.Single(item => item.Note.Id == parent.Id);
        card.OpenDetailCommand.Execute(null);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.Equal(reply.Id, Assert.Single(f.Timeline.DetailReplies).Note.Id);
        Assert.False(f.Timeline.IsDetailThreadUnavailable);
        f.Timeline.BackToListCommand.Execute(null);

        int notifications = 0;
        f.Timeline.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(f.Timeline.IsStorageWritable)) notifications++; };
        f.Schema.MarkDegradedReadOnly("synthetic known degraded state before detail query failure");
        f.Query.Seed = (_, _) => throw new IOException("isolated read failure");
        Assert.False(f.Manager.IsAvailable);
        card.OpenDetailCommand.Execute(null);
        await f.Timeline.DetailThreadLoadTask!;
        Assert.True(f.Timeline.DetailThreadLoadTask!.IsCompletedSuccessfully);
        Assert.Equal(parent.Id, f.Timeline.SelectedDetailItem!.Note.Id);
        Assert.Empty(f.Timeline.DetailReplies);
        Assert.True(f.Timeline.IsDetailThreadUnavailable);
        Assert.False(f.Timeline.IsStorageWritable);
        Assert.Equal(LocalizationManager.Instance["Note_ReadOnlyBanner"], f.Timeline.StorageDisabledToolTip);
        Assert.Equal(1, notifications);
        Assert.Contains(warnings, message => message.Contains("detail thread could not be read", StringComparison.Ordinal));

        dispatcher.HoldNextPublication = true;
        var replyCard = f.Timeline.DisplayedNotes.Single(item => item.Note.Id == reply.Id);
        replyCard.OpenDetailCommand.Execute(null);
        await dispatcher.Queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(reply.Id, f.Timeline.SelectedDetailItem!.Note.Id);
        Assert.False(f.Timeline.IsDetailThreadUnavailable);
        dispatcher.Release.SetResult();
        await f.Timeline.DetailThreadLoadTask!;
        Assert.True(f.Timeline.IsDetailThreadUnavailable);
        f.Timeline.BackToListCommand.Execute(null);
        Assert.False(f.Timeline.IsDetailThreadUnavailable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NDB02_QueuedDetailRefusal_CannotPublishForClosedOrReopenedSameDetail(bool reopen)
    {
        var dispatcher = new Nt02PublicationDispatcher();
        var warnings = new List<string>();
        using var f = await Nt02Fixture.CreateAsync(dispatcher: dispatcher, managerChecksSchema: true,
            timelineLogger: new Ndb02DelegateLogger<NoteTimelineViewModel>(warnings.Add));
        await f.Repository.CreateAsync(MakeNote("one row", new DateTime(2026, 8, 12)));
        await f.Timeline.RefreshAsync();
        var card = Assert.Single(f.Timeline.DisplayedNotes);
        f.Schema.MarkDegradedReadOnly("synthetic known degraded state");
        f.Query.Seed = (_, _) => throw new IOException("isolated queued failure");
        dispatcher.HoldNextPublication = true;
        card.OpenDetailCommand.Execute(null);
        var stale = f.Timeline.DetailThreadLoadTask!;
        await dispatcher.Queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Timeline.BackToListCommand.Execute(null);
        Assert.False(f.Timeline.IsDetailThreadUnavailable);
        if (reopen)
        {
            card.OpenDetailCommand.Execute(null);
            await f.Timeline.DetailThreadLoadTask!;
            Assert.True(f.Timeline.IsDetailThreadUnavailable);
        }
        dispatcher.Release.SetResult();
        await stale;
        Assert.Equal(reopen, f.Timeline.IsDetailThreadUnavailable);
        Assert.Equal(reopen ? 1 : 0, warnings.Count(message => message.Contains("detail thread could not be read", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NT02_SaveEdit_BlockedStorageOrSchema_NeverInvokesEditor(bool degraded)
    {
        using var f = await Nt02Fixture.CreateAsync(readOnly: !degraded);
        f.Timeline.EditingNote = f.Editor;
        f.Editor.Body = "preserved draft";
        var pending = new PendingImageAttachment(new byte[] { 1, 2, 3 }, "pending.png", Guid.NewGuid(), null);
        f.Editor.PendingAttachments.Add(pending);
        if (degraded) f.Schema.MarkDegradedReadOnly("synthetic future schema");
        Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));
        await f.Timeline.SaveEditCommand.ExecuteAsync(null);
        Assert.Null(f.Editor.SaveCommand.ExecutionTask);
        Assert.Same(f.Editor, f.Timeline.EditingNote);
        Assert.Equal("preserved draft", f.Editor.Body);
        Assert.Same(pending, Assert.Single(f.Editor.PendingAttachments));
        Assert.Empty(await f.Repository.GetAllActiveAsync());
        Assert.Empty(Directory.GetFiles(Path.Combine(f.Root, PathDiscovery.AttachmentsFolderName)));
        Assert.Equal(0, f.MetadataChanges);
    }

    [Fact]
    public async Task NT02_SaveEdit_RealSchemaFailureDuringRefresh_NotifiesOuterInnerAndTooltip()
    {
        using var f = await Nt02Fixture.CreateAsync();
        f.Timeline.EditingNote = f.Editor;
        f.Editor.Body = "keep typed text";
        int outer = 0, inner = 0, tooltip = 0;
        f.Timeline.SaveEditCommand.CanExecuteChanged += (_, _) => outer++;
        f.Editor.SaveCommand.CanExecuteChanged += (_, _) => inner++;
        f.Editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(f.Editor.StorageDisabledToolTip)) tooltip++; };
        Assert.True(f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.True(f.Editor.SaveCommand.CanExecute(null));
        await using (var connection = await f.Manager.OpenConnectionAsync())
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA user_version = {NoteSchemaInitializer.CurrentSchemaVersion + 1};";
            await command.ExecuteNonQueryAsync();
        }
        // A timeline that has already initialized does not discover external version changes.
        // Deliver the real initializer's error to the existing refresh failure path.
        f.Query.Page = async (_, ct) =>
        {
            await f.Initializer.InitializeAsync(ct);
            throw new InvalidOperationException("The synthetic future schema must be rejected.");
        };
        await f.Timeline.RefreshAsync();
        Assert.True(f.Schema.IsDegradedReadOnly);
        Assert.True(outer > 0);
        Assert.True(inner > 0);
        Assert.True(tooltip > 0);
        Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.False(f.Editor.SaveCommand.CanExecute(null));
        Assert.Equal(LocalizationManager.Instance["Note_ReadOnlyBanner"], f.Editor.StorageDisabledToolTip);
        await f.Timeline.SaveEditCommand.ExecuteAsync(null);
        Assert.Null(f.Editor.SaveCommand.ExecutionTask);
        Assert.Same(f.Editor, f.Timeline.EditingNote);
        Assert.Equal("keep typed text", f.Editor.Body);
    }

    [Fact]
    public async Task NT02_SaveEdit_NullBlankOversizeConflictAndHealthySave_PreserveExistingBehavior()
    {
        using var f = await Nt02Fixture.CreateAsync();
        await f.Timeline.SaveEditCommand.ExecuteAsync(null);
        Assert.Empty(await f.Repository.GetAllActiveAsync());
        f.Timeline.EditingNote = f.Editor;
        foreach (var body in new[] { " ", new string('x', NoteEditorViewModel.BodyMaxUtf8Bytes + 1) })
        {
            f.Editor.Body = body;
            Assert.False(f.Editor.SaveCommand.CanExecute(null));
            await f.Timeline.SaveEditCommand.ExecuteAsync(null);
            Assert.Same(f.Editor, f.Timeline.EditingNote);
            Assert.Equal(body, f.Editor.Body);
            Assert.Empty(await f.Repository.GetAllActiveAsync());
        }
        f.Editor.Body = "one healthy save";
        await Task.WhenAll(f.Timeline.SaveEditCommand.ExecuteAsync(null), f.Timeline.SaveEditCommand.ExecuteAsync(null));
        var saved = Assert.Single(await f.Repository.GetAllActiveAsync());
        Assert.Equal("one healthy save", saved.Body);
        Assert.Null(f.Timeline.EditingNote);
        await f.Repository.UpdateAsync(saved with { Body = "external change" });
        var conflictEditor = f.NewEditor();
        conflictEditor.LoadForEdit(saved);
        conflictEditor.Body = "local conflicting draft";
        f.Timeline.EditingNote = conflictEditor;
        await f.Timeline.SaveEditCommand.ExecuteAsync(null);
        Assert.Same(conflictEditor, f.Timeline.EditingNote);
        Assert.NotNull(conflictEditor.SaveConflictMessage);
        Assert.Equal("local conflicting draft", conflictEditor.Body);
        Assert.Equal("external change", (await f.Repository.GetByIdAsync(saved.Id))!.Body);
    }

    private const string Ndb06Ten = "a b c d e f g h i j";
    private const string Ndb06Eleven = Ndb06Ten + " k";

    [Theory]
    [InlineData("", false)]
    [InlineData("#literal", false)]
    [InlineData(Ndb06Ten + " ａ", false)]
    [InlineData(Ndb06Eleven, true)]
    [InlineData("#a #b #c #d #e #f #g #h #i #j #k", true)]
    [InlineData("#a b c d e f g h i j #k", true)]
    public async Task NDB06_AcceptedSearch_UsesExistingPreprocessingAndBrowsingVisibility(string input, bool omitted)
    {
        using var f = await Nt02Fixture.CreateAsync();
        Note result = MakeNote("accepted", DateTime.UtcNow);
        f.Query.Page = (criteria, _) =>
        {
            Assert.Null(criteria.NormalizedHashtag);
            if (input.StartsWith('#')) Assert.Equal("#" + (input == "#literal" ? "literal" : "a"), criteria.NormalizedSearchTerms[0]);
            return Task.FromResult(Nt02Page(result, true, false));
        };
        f.Timeline.SearchText = input;
        await f.Timeline.TriggerImmediateSearchAsync();
        Assert.Equal(omitted, f.Timeline.IsSearchTermsOmittedVisible);
        Assert.True(f.Timeline.IsSearchTruncatedVisible);
        f.Timeline.EditingNote = f.Editor;
        Assert.False(f.Timeline.IsSearchTermsOmittedVisible);
        f.Timeline.EditingNote = null;
        f.Timeline.SelectedDetailItem = Assert.Single(f.Timeline.DisplayedNotes);
        Assert.False(f.Timeline.IsSearchTermsOmittedVisible);
        f.Timeline.SelectedDetailItem = null;
        Assert.Equal(omitted, f.Timeline.IsSearchTermsOmittedVisible);
        f.Timeline.SearchText = Ndb06Ten;
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(result, false, false));
        await f.Timeline.TriggerImmediateSearchAsync();
        Assert.False(f.Timeline.IsSearchTermsOmittedVisible);
    }

    [Fact]
    public async Task NDB06_PendingFailedCancelledAndPageRefresh_DoNotReplaceAcceptedTermFlag()
    {
        using var f = await Nt02Fixture.CreateAsync();
        Note first = MakeNote("first", DateTime.UtcNow);
        Note second = MakeNote("second", first.CreatedAt.AddSeconds(-1));
        Note third = MakeNote("third", first.CreatedAt.AddSeconds(-2));
        f.Query.Page = (_, _) => Task.FromResult(new NotePageResult(new[] { first, second }, Array.Empty<Note>(),
            new NoteQueryCursor(false, second.CreatedAt.Ticks, second.Id.ToString()), true, null, true));
        f.Timeline.SearchText = Ndb06Eleven;
        await f.Timeline.TriggerImmediateSearchAsync();
        Assert.True(f.Timeline.IsSearchTermsOmitted);
        await f.Timeline.LoadMoreVisibleNotesAsync(); // In-memory reveal.
        Assert.Equal(2, f.Timeline.DisplayedNotes.Count);
        Assert.True(f.Timeline.IsSearchTermsOmitted);
        f.Query.Page = (criteria, _) =>
        {
            Assert.NotNull(criteria.Cursor);
            return Task.FromResult(Nt02Page(third, false, false));
        };
        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.True(f.Timeline.IsSearchTermsOmitted);
        Assert.True(f.Timeline.IsSearchTruncated);
        f.Timeline.SearchText = Ndb06Ten;
        f.Query.Page = (_, _) => Task.FromException<NotePageResult>(new IOException("synthetic search failure"));
        await Assert.ThrowsAsync<IOException>(() => f.Timeline.TriggerImmediateSearchAsync());
        Assert.True(f.Timeline.IsSearchTermsOmitted);
        f.Query.Page = (_, _) => Task.FromException<NotePageResult>(new OperationCanceledException());
        await f.Timeline.TriggerImmediateSearchAsync();
        Assert.True(f.Timeline.IsSearchTermsOmitted);
        Assert.True(f.Timeline.IsSearchTruncated);
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("clear")]
    [InlineData("dispose")]
    public async Task NDB06_StaleResponseCannotReenableTermWarning(string transition)
    {
        using var f = await Nt02Fixture.CreateAsync();
        Note row = MakeNote("result", DateTime.UtcNow);
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(row, false, false));
        f.Timeline.SearchText = Ndb06Eleven;
        await f.Timeline.TriggerImmediateSearchAsync();
        Assert.True(f.Timeline.IsSearchTermsOmitted);
        if (transition == "dispose")
        {
            f.Timeline.SearchText = Ndb06Ten;
        }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<NotePageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Query.Page = (_, _) => { entered.TrySetResult(); return release.Task; };
        var stale = f.Timeline.TriggerImmediateSearchAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(row, false, false));
        if (transition == "dispose") f.Timeline.Dispose();
        else if (transition == "replace")
        {
            f.Timeline.SearchText = Ndb06Ten;
            await f.Timeline.TriggerImmediateSearchAsync();
        }
        else
        {
            f.Timeline.ClearFiltersCommand.Execute(null);
            Assert.False(f.Timeline.IsSearchTermsOmitted); // Immediate, not contingent on refresh success.
        }
        release.SetResult(Nt02Page(row, true, false));
        await stale;
        Assert.Equal(transition == "dispose", f.Timeline.IsSearchTermsOmitted);
        Assert.False(f.Timeline.IsSearchTruncated);
    }

    [Fact]
    public async Task NT02_SearchTruncation_RefreshReplacePageOrAndBrowsingVisibility()
    {
        using var f = await Nt02Fixture.CreateAsync();
        AssertNt02State(f.Timeline, false, false);
        var first = MakeNote("first", DateTime.Now);
        var second = MakeNote("second", DateTime.Now.AddDays(-1));
        var third = MakeNote("third", DateTime.Now.AddDays(-2));
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(first, true, true));
        await f.Timeline.RefreshAsync();
        AssertNt02State(f.Timeline, true, true);
        var notifications = new List<string?>();
        f.Timeline.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        f.Timeline.EditingNote = f.Editor;
        AssertNt02State(f.Timeline, true, false);
        f.Timeline.EditingNote = null;
        AssertNt02State(f.Timeline, true, true);
        f.Timeline.SelectedDetailItem = Assert.Single(f.Timeline.DisplayedNotes);
        AssertNt02State(f.Timeline, true, false);
        f.Timeline.SelectedDetailItem = null;
        AssertNt02State(f.Timeline, true, true);
        Assert.Contains("IsSearchTruncatedVisible", notifications);
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(first, false, true));
        await f.Timeline.RefreshAsync();
        AssertNt02State(f.Timeline, false, false);
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(second, true, true));
        await f.Timeline.LoadMoreVisibleNotesAsync();
        AssertNt02State(f.Timeline, true, true);
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(third, false, false));
        await f.Timeline.LoadMoreVisibleNotesAsync();
        AssertNt02State(f.Timeline, true, true);
        Assert.Equal(new[] { first.Id, second.Id, third.Id }, f.Timeline.DisplayedNotes.Select(i => i.Note.Id));
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(first, false, false));
        await f.Timeline.RefreshAsync();
        AssertNt02State(f.Timeline, false, false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NT02_SearchTruncation_StaleRefreshOrPage_CannotReplaceAcceptedState(bool page)
    {
        using var f = await Nt02Fixture.CreateAsync();
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(MakeNote("first", DateTime.Now), false, true));
        await f.Timeline.RefreshAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<NotePageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Query.Page = (_, _) => { entered.TrySetResult(); return release.Task; };
        var stale = page ? f.Timeline.LoadMoreVisibleNotesAsync() : f.Timeline.RefreshAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var replacement = MakeNote("accepted replacement", DateTime.Now);
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(replacement, false, false));
        await f.Timeline.RefreshAsync();
        release.SetResult(Nt02Page(MakeNote("stale", DateTime.Now), true, false));
        await stale;
        AssertNt02State(f.Timeline, false, false);
        Assert.Equal(replacement.Id, Assert.Single(f.Timeline.DisplayedNotes).Note.Id);
    }

    [Fact]
    public async Task NT02_SearchTruncation_PageStartedWhileRefreshPending_CannotUseStaleCursorOnNewResult()
    {
        using var f = await Nt02Fixture.CreateAsync();
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(MakeNote("first", DateTime.Now), false, true));
        await f.Timeline.RefreshAsync();
        var refreshEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pageEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRefresh = new TaskCompletionSource<NotePageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePage = new TaskCompletionSource<NotePageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Query.Page = (criteria, _) =>
        {
            if (criteria.Cursor is null)
            {
                refreshEntered.TrySetResult();
                return releaseRefresh.Task;
            }
            pageEntered.TrySetResult();
            return releasePage.Task;
        };
        var refresh = f.Timeline.RefreshAsync();
        await refreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var page = f.Timeline.LoadMoreVisibleNotesAsync();
        await pageEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var replacement = MakeNote("accepted replacement", DateTime.Now);
        releaseRefresh.SetResult(Nt02Page(replacement, false, false));
        await refresh;
        releasePage.SetResult(Nt02Page(MakeNote("old cursor only", DateTime.Now), true, false));
        await page;
        AssertNt02State(f.Timeline, false, false);
        Assert.Equal(replacement.Id, Assert.Single(f.Timeline.DisplayedNotes).Note.Id);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NT02_SearchTruncation_FailedOrCancelledResponse_PreservesKnownState(bool page, bool cancelled)
    {
        using var f = await Nt02Fixture.CreateAsync();
        var note = MakeNote("accepted", DateTime.Now);
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(note, true, true));
        await f.Timeline.RefreshAsync();
        f.Query.Page = (_, _) => Task.FromException<NotePageResult>(cancelled
            ? new OperationCanceledException() : new IOException("synthetic query failure"));
        if (!page && cancelled) await f.Timeline.RefreshAsync();
        else if (cancelled) await Assert.ThrowsAsync<OperationCanceledException>(() => f.Timeline.LoadMoreVisibleNotesAsync());
        else await Assert.ThrowsAsync<IOException>(() => page ? f.Timeline.LoadMoreVisibleNotesAsync() : f.Timeline.RefreshAsync());
        AssertNt02State(f.Timeline, true, true);
        Assert.Equal(note.Id, Assert.Single(f.Timeline.DisplayedNotes).Note.Id);
    }

    [Fact]
    public async Task NT02_SearchTruncation_DisposeAndInMemoryReveal_DoNotOverwriteState()
    {
        using var f = await Nt02Fixture.CreateAsync();
        var notes = new[] { MakeNote("first", DateTime.Now), MakeNote("second", DateTime.Now.AddDays(-1)) };
        f.Query.Page = (_, _) => Task.FromResult(new NotePageResult(notes, Array.Empty<Note>(), null, false, null, true));
        await f.Timeline.RefreshAsync();
        Assert.Single(f.Timeline.DisplayedNotes);
        f.Query.Page = (_, _) => throw new InvalidOperationException("in-memory reveal must not query");
        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(2, f.Timeline.DisplayedNotes.Count);
        AssertNt02State(f.Timeline, true, true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<NotePageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Query.Page = (_, _) => { entered.TrySetResult(); return release.Task; };
        var refresh = f.Timeline.RefreshAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Timeline.Dispose();
        release.SetResult(Nt02Page(notes[0], false, false));
        await refresh;
        AssertNt02State(f.Timeline, true, true);
    }

    private static NotePageResult Nt02Page(Note note, bool truncated, bool more) => new(
        new[] { note }, Array.Empty<Note>(), more ? new NoteQueryCursor(note.IsPinned, note.CreatedAt.ToUniversalTime().Ticks, note.Id.ToString()) : null,
        more, null, truncated);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NT02_Degradation_RealInitializerFailureUpdatesActivePeerOnce(bool futureSchema, bool page)
    {
        var messenger = new WeakReferenceMessenger();
        using var f = await Nt02Fixture.CreateAsync(messenger: messenger);
        using var unrelated = await Nt02Fixture.CreateAsync(messenger: messenger);
        using var initiating = f.NewTimeline();
        using var disposed = f.NewTimeline();
        await disposed.RefreshAsync();
        var disposedNotifications = CountChanges(disposed, null);
        disposed.Dispose();

        var note = MakeNote("synthetic migration row", DateTime.Now);
        await f.Repository.CreateAsync(note);
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(note, false, true));
        await initiating.RefreshAsync();
        Assert.True(initiating.HasMoreVisibleNotes);

        f.Timeline.EditingNote = f.Editor;
        f.Editor.Body = "active peer draft";
        var initiatingEditor = f.NewEditor();
        initiating.EditingNote = initiatingEditor;
        initiatingEditor.Body = "initiating draft";
        unrelated.Timeline.EditingNote = unrelated.Editor;
        unrelated.Editor.Body = "unrelated draft";
        var peerNotifications = CountChanges(f.Timeline, f.Editor);
        var initiatingNotifications = CountChanges(initiating, initiatingEditor);
        var unrelatedNotifications = CountChanges(unrelated.Timeline, unrelated.Editor);
        Assert.True(f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.True(f.Editor.SaveCommand.CanExecute(null));

        f.Query.Page = (_, _) => Task.FromException<NotePageResult>(new IOException("does not degrade schema"));
        await Assert.ThrowsAsync<IOException>(() => page ? initiating.LoadMoreVisibleNotesAsync() : initiating.RefreshAsync());
        Assert.False(f.Schema.IsDegradedReadOnly);
        Assert.Equal(new int[3], peerNotifications);
        Assert.Equal(new int[3], initiatingNotifications);

        await using (var connection = await f.Manager.OpenConnectionAsync())
        {
            await using var command = connection.CreateCommand();
            // Invalid legacy timestamp fails during the real v4-to-v5 backfill; the verified backup is retained.
            command.CommandText = futureSchema
                ? $"PRAGMA user_version = {NoteSchemaInitializer.CurrentSchemaVersion + 1};"
                : "UPDATE Notes SET CreatedAt = 'not-a-timestamp'; PRAGMA user_version = 4;";
            await command.ExecuteNonQueryAsync();
        }
        // Deliver the real initializer failure to the Timeline entry without reinitializing production queries.
        f.Query.Page = async (_, ct) =>
        {
            await f.Initializer.InitializeAsync(ct);
            throw new InvalidOperationException("The synthetic initializer must fail.");
        };
        Task TriggerAsync() => page ? initiating.LoadMoreVisibleNotesAsync() : initiating.RefreshAsync();
        if (futureSchema) await TriggerAsync();
        else
        {
            var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(TriggerAsync);
            Assert.Contains("category=InvalidData", error.Message);
            Assert.Null(error.InnerException);
        }

        Assert.True(f.Schema.IsDegradedReadOnly);
        Assert.Equal(new[] { 1, 1, 1 }, peerNotifications);
        Assert.Equal(new[] { 1, 1, 1 }, initiatingNotifications);
        Assert.False(f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.False(f.Editor.SaveCommand.CanExecute(null));
        Assert.Equal(LocalizationManager.Instance["Note_ReadOnlyBanner"], f.Editor.StorageDisabledToolTip);
        Assert.Equal("active peer draft", f.Editor.Body);
        Assert.True(unrelated.Timeline.SaveEditCommand.CanExecute(null));
        Assert.Equal(new int[3], unrelatedNotifications);
        Assert.Equal(new int[3], disposedNotifications);

        // Re-observing the same degraded state at both entries must not notify either tab again.
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(note, false, true));
        await initiating.RefreshAsync();
        await f.Timeline.RefreshAsync();
        Assert.Equal(new[] { 1, 1, 1 }, peerNotifications);
        Assert.Equal(new[] { 1, 1, 1 }, initiatingNotifications);

        static int[] CountChanges(NoteTimelineViewModel timeline, NoteEditorViewModel? editor)
        {
            int[] counts = new int[3];
            timeline.SaveEditCommand.CanExecuteChanged += (_, _) => counts[0]++;
            if (editor is not null)
            {
                editor.SaveCommand.CanExecuteChanged += (_, _) => counts[1]++;
                editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(editor.StorageDisabledToolTip)) counts[2]++; };
            }
            return counts;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NT02_StartupSchemaNotification_RealInitializerUpdatesIdleEditor(bool? futureSchema)
    {
        var messenger = new WeakReferenceMessenger();
        using var f = await Nt02Fixture.CreateAsync(messenger: messenger);
        using var unrelated = await Nt02Fixture.CreateAsync(messenger: messenger);
        using var disposed = f.NewTimeline();
        await disposed.RefreshAsync();
        var disposedEditor = f.NewEditor();
        disposed.EditingNote = disposedEditor;
        var disposedChanges = ObserveSaveNotifications(disposed, disposedEditor);
        disposed.Dispose();

        f.Timeline.EditingNote = f.Editor;
        f.Editor.Body = "idle startup draft";
        var pending = new PendingImageAttachment(new byte[] { 1, 2, 3 }, "pending.png", Guid.NewGuid(), null);
        f.Editor.PendingAttachments.Add(pending);
        unrelated.Timeline.EditingNote = unrelated.Editor;
        unrelated.Editor.Body = "unrelated draft";
        var changes = ObserveSaveNotifications(f.Timeline, f.Editor);
        var unrelatedChanges = ObserveSaveNotifications(unrelated.Timeline, unrelated.Editor);
        Assert.True(f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.True(f.Editor.SaveCommand.CanExecute(null));

        if (futureSchema.HasValue)
        {
            await f.Repository.CreateAsync(MakeNote("synthetic migration row", DateTime.Now));
            await using var connection = await f.Manager.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = futureSchema.Value
                ? $"PRAGMA user_version = {NoteSchemaInitializer.CurrentSchemaVersion + 1};"
                : "UPDATE Notes SET CreatedAt = 'not-a-timestamp'; PRAGMA user_version = 4;";
            await command.ExecuteNonQueryAsync();
        }

        Task StartupAsync() => global::StockAnalyzer.Avalonia.App.InitializeNotesSchemaForStartupAsync(f.Initializer, f.Schema, messenger);
        if (futureSchema is true)
        {
            var error = await Assert.ThrowsAsync<NoteSchemaUnsupportedException>(StartupAsync);
            Assert.Equal(NoteSchemaInitializer.CurrentSchemaVersion + 1, error.DetectedVersion);
        }
        else if (futureSchema is false)
        {
            var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(StartupAsync);
            Assert.Contains("category=InvalidData", error.Message);
            Assert.Null(error.InnerException);
        }
        else await StartupAsync();

        // The only operation since changing schema is the same bridge used by startup.
        Assert.Equal(futureSchema.HasValue, f.Schema.IsDegradedReadOnly);
        Assert.Equal(futureSchema.HasValue ? new[] { 1, 1, 1 } : new int[3], changes);
        Assert.Equal(!futureSchema.HasValue, f.Timeline.SaveEditCommand.CanExecute(null));
        Assert.Equal(!futureSchema.HasValue, f.Editor.SaveCommand.CanExecute(null));
        Assert.Equal(futureSchema.HasValue ? LocalizationManager.Instance["Note_ReadOnlyBanner"] : null, f.Editor.StorageDisabledToolTip);
        Assert.Equal(new int[3], unrelatedChanges);
        Assert.Equal(new int[3], disposedChanges);

        if (futureSchema.HasValue)
        {
            // A later Timeline observation of the same state must not republish UI changes.
            f.Query.Page = (_, _) => Task.FromResult(new NotePageResult(Array.Empty<Note>(), Array.Empty<Note>(), null, false, null, false));
            await f.Timeline.RefreshAsync();
            Assert.Equal(new[] { 1, 1, 1 }, changes);
            var databaseSnapshot = ReadDatabaseBytes(f.Manager.DatabasePath);
            Assert.NotNull(databaseSnapshot);
            var walSnapshot = ReadDatabaseBytes(f.Manager.DatabasePath + "-wal");
            await f.Timeline.SaveEditCommand.ExecuteAsync(null);
            Assert.Equal(databaseSnapshot, ReadDatabaseBytes(f.Manager.DatabasePath));
            Assert.Equal(walSnapshot, ReadDatabaseBytes(f.Manager.DatabasePath + "-wal"));
            Assert.Null(f.Editor.SaveCommand.ExecutionTask);
            Assert.Empty(Directory.GetFiles(Path.Combine(f.Root, StockAnalyzer.Core.Common.PathDiscovery.AttachmentsFolderName)));
            Assert.Equal(0, f.MetadataChanges);
        }
        Assert.Same(f.Editor, f.Timeline.EditingNote);
        Assert.Equal("idle startup draft", f.Editor.Body);
        Assert.Same(pending, Assert.Single(f.Editor.PendingAttachments));

        static byte[]? ReadDatabaseBytes(string path)
        {
            if (!File.Exists(path)) return null;
            // Match SQLite's sharing while checking the isolated database, including uncheckpointed writes.
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var snapshot = new MemoryStream();
            stream.CopyTo(snapshot);
            return snapshot.ToArray();
        }

        static int[] ObserveSaveNotifications(NoteTimelineViewModel timeline, NoteEditorViewModel editor)
        {
            int[] changes = new int[3];
            timeline.SaveEditCommand.CanExecuteChanged += (_, _) => changes[0]++;
            editor.SaveCommand.CanExecuteChanged += (_, _) => changes[1]++;
            editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(editor.StorageDisabledToolTip)) changes[2]++; };
            return changes;
        }
    }

    [Fact]
    public async Task NT02_SearchTruncation_CancelAfterDispatchQueued_PreservesAcceptedResult()
    {
        var dispatcher = new Nt02PublicationDispatcher();
        using var f = await Nt02Fixture.CreateAsync(dispatcher: dispatcher);
        var accepted = MakeNote("accepted", DateTime.Now);
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(accepted, true, false));
        await f.Timeline.RefreshAsync();
        f.Query.Page = (_, _) => Task.FromResult(Nt02Page(MakeNote("cancelled", DateTime.Now), false, false));
        using var cancellation = new System.Threading.CancellationTokenSource();
        dispatcher.HoldNextPublication = true;
        var refresh = f.Timeline.RefreshAsync(cancellation.Token);
        await dispatcher.Queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        dispatcher.Release.SetResult();
        await refresh;
        AssertNt02State(f.Timeline, true, true);
        Assert.Equal(accepted.Id, Assert.Single(f.Timeline.DisplayedNotes).Note.Id);
    }

    internal sealed class Nt02PublicationDispatcher : IDispatcherService
    {
        private readonly SynchronousDispatcherService _inner = new();
        public bool HoldNextPublication { get; set; }
        public TaskCompletionSource Queued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Post(Action action) => _inner.Post(action);
        public bool HoldNextStatefulPost { get; set; }
        private Action? _heldPost;
        public void Post<T>(Action<T> action, T state)
        {
            if (HoldNextStatefulPost)
            {
                HoldNextStatefulPost = false;
                _heldPost = () => _inner.Post(action, state);
                return;
            }
            _inner.Post(action, state);
        }
        public void ReleaseHeldPost() => System.Threading.Interlocked.Exchange(ref _heldPost, null)!();
        public Task PostAsync(Func<Task> action) => _inner.PostAsync(action);
        public async Task PostAsync<T>(Func<T, Task> action, T state)
        {
            if (HoldNextPublication)
            {
                HoldNextPublication = false;
                Queued.SetResult();
                await Release.Task;
            }
            await _inner.PostAsync(action, state);
        }
        public bool CheckAccess() => _inner.CheckAccess();
        public void VerifyAccess() => _inner.VerifyAccess();
    }

    private static void AssertNt02State(NoteTimelineViewModel timeline, bool truncated, bool visible)
    {
        // Public-property reflection allows this test to run red before the binding exists.
        var flag = typeof(NoteTimelineViewModel).GetProperty("IsSearchTruncated");
        var visibility = typeof(NoteTimelineViewModel).GetProperty("IsSearchTruncatedVisible");
        Assert.NotNull(flag);
        Assert.NotNull(visibility);
        Assert.Equal(truncated, Assert.IsType<bool>(flag.GetValue(timeline)));
        Assert.Equal(visible, Assert.IsType<bool>(visibility.GetValue(timeline)));
    }

    // Controlled page completion only; every other operation retains the real query/factory path.
    internal sealed class Nt02PageQuery(INoteQueryService inner) : INoteQueryService
    {
        public Func<NoteQueryCriteria, System.Threading.CancellationToken, Task<NotePageResult>> Page { get; set; } = inner.QueryPageAsync;
        public Func<string, System.Threading.CancellationToken, Task<NoteLatestBodyProjection?>> LatestBody { get; set; } = inner.GetLatestBodyForTickerAsync;
        public Task<NotePageResult> QueryPageAsync(NoteQueryCriteria c, System.Threading.CancellationToken ct = default) => Page(c, ct);
        public Task<NotePageResult> QueryRealPageAsync(NoteQueryCriteria c, System.Threading.CancellationToken ct = default) => inner.QueryPageAsync(c, ct);
        public Func<System.Threading.CancellationToken, Task<IReadOnlyList<Note>>> DeletedParents { get; set; } = inner.GetDeletedNotesReferencedAsParentAsync;
        public Func<Guid, System.Threading.CancellationToken, Task<Note?>> Seed { get; set; } = inner.ForDetailReads.GetByIdAsync;
        public Func<Guid, bool, System.Threading.CancellationToken, Task<NoteTraversalResult>> Descendants { get; set; } = inner.ForDetailReads.GetDescendantsAsync;
        public Task<Note?> GetByIdAsync(Guid id, System.Threading.CancellationToken ct = default) => Seed(id, ct);
        public Task<NoteTraversalResult> GetDescendantsAsync(Guid id, bool includeDeleted, System.Threading.CancellationToken ct = default) => Descendants(id, includeDeleted, ct);
        public Task<NoteTraversalResult> GetAncestorsWithStatusAsync(Guid id, System.Threading.CancellationToken ct = default) => inner.ForDetailReads.GetAncestorsWithStatusAsync(id, ct);
        public Task<IReadOnlyList<Note>> GetByIdsAsync(IEnumerable<Guid> ids, System.Threading.CancellationToken ct = default) => inner.ForDetailReads.GetByIdsAsync(ids, ct);
        public Task<int> CountDeletedAsync(System.Threading.CancellationToken ct = default) => inner.CountDeletedAsync(ct);
        public Task<IReadOnlyList<Note>> GetAncestorChainAsync(Guid id, System.Threading.CancellationToken ct = default) => inner.GetAncestorChainAsync(id, ct);
        public Task<IReadOnlyList<Note>> GetDeletedNotesReferencedAsParentAsync(System.Threading.CancellationToken ct = default) => DeletedParents(ct);
        public Task<IReadOnlyList<string>> GetAllUsedHashtagsAsync(System.Threading.CancellationToken ct = default) => inner.GetAllUsedHashtagsAsync(ct);
        public Func<CatalystQueryCriteria, System.Threading.CancellationToken, Task<IReadOnlyList<Note>>> Catalysts { get; set; } = inner.GetUpcomingCatalystsAsync;
        public int CatalystReads { get; private set; }
        public Task<IReadOnlyList<Note>> GetUpcomingCatalystsAsync(CatalystQueryCriteria c, System.Threading.CancellationToken ct = default)
        {
            CatalystReads++;
            return Catalysts(c, ct);
        }
        public Task<NoteLatestBodyProjection?> GetLatestBodyForTickerAsync(string ticker, System.Threading.CancellationToken ct = default) => LatestBody(ticker, ct);
        public Task<IReadOnlyDictionary<string, NoteLatestBodyProjection>> GetLatestBodiesByTickerAsync(IReadOnlyCollection<string> tickers, System.Threading.CancellationToken ct = default) => inner.GetLatestBodiesByTickerAsync(tickers, ct);
    }

    internal sealed class Nt02Fixture : IDisposable
    {
        public string Root { get; } = CreateIsolatedTempDirectory();
        public NoteDatabaseConnectionManager Manager { get; private set; } = null!;
        public NoteSchemaInitializer Initializer { get; private set; } = null!;
        public NoteRepository Repository { get; private set; } = null!;
        public NoteSchemaState Schema { get; } = new();
        public Nt02PageQuery Query { get; private set; } = null!;
        public NoteTimelineViewModel Timeline { get; private set; } = null!;
        public NoteEditorViewModel Editor { get; private set; } = null!;
        public Func<NoteEditorViewModel> NewEditor { get; private set; } = null!;
        public Func<NoteTimelineViewModel> NewTimeline { get; private set; } = null!;
        public int MetadataChanges { get; private set; }
        public FakeNotesSettingsManager Settings { get; } = new();

        public static async Task<Nt02Fixture> CreateAsync(bool readOnly = false, IDispatcherService? dispatcher = null, IMessenger? messenger = null,
            int pageSize = 1, int collapseThreshold = 3, bool useQueryService = true, bool managerChecksSchema = false,
            ILogger<NoteTimelineViewModel>? timelineLogger = null, Action<Nt02PageQuery>? configureQuery = null,
            bool awaitInitialRefresh = true)
        {
            var f = new Nt02Fixture();
            f.Manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: f.Root, pooling: false, schemaState: managerChecksSchema ? f.Schema : null);
            f.Initializer = new NoteSchemaInitializer(f.Manager, schemaState: f.Schema);
            await f.Initializer.InitializeAsync();
            f.Repository = new NoteRepository(f.Manager);
            var attachments = new AttachmentRepository(f.Manager);
            var metadata = new UserStrategyMetadataRepository();
            metadata.StrategyChanged += _ => f.MetadataChanges++;
            var market = new StockAnalyzer.Avalonia.Tests.TestHelpers.FakeMarketDataProvider();
            dispatcher ??= new SynchronousDispatcherService();
            messenger ??= new WeakReferenceMessenger();
            var settings = f.Settings;
            settings.SetTimelinePageSize(pageSize);
            settings.SetThreadCollapseThreshold(collapseThreshold);
            var storage = new StockAnalyzer.Core.Common.DataStorageState(new(
                !readOnly, readOnly ? StockAnalyzer.Core.Common.DataStorageReadOnlyReason.DataRootNotWritable : StockAnalyzer.Core.Common.DataStorageReadOnlyReason.None, f.Root, null));
            var query = new NoteQueryService(new StorageAwareNoteReadConnectionFactory(f.Manager, f.Schema, storage), f.Schema);
            f.Query = new Nt02PageQuery(query);
            configureQuery?.Invoke(f.Query);
            var cache = new TickerMetadataNotesCacheSynchronizer(f.Repository, metadata, noteQueryService: f.Query);
            f.NewEditor = () => new NoteEditorViewModel(f.Repository, attachments, cache, market, dispatcher, settings, dataStorageState: storage, schemaState: f.Schema);
            f.Editor = f.NewEditor();
            f.NewTimeline = () => new NoteTimelineViewModel(f.Repository, f.Initializer, cache, f.NewEditor,
                new FakeDialogService(), new FakeWatchlistManager(), market, attachments, dispatcher,
                FakeTickerStateStore.FromProfiles(Array.Empty<WatchlistProfile>()), new OrphanedAttachmentScanResultHolder(), settings,
                logger: timelineLogger, dataStorageState: storage, messenger: messenger, noteQueryService: useQueryService ? f.Query : null, schemaState: f.Schema);
            f.Timeline = f.NewTimeline();
            if (awaitInitialRefresh) await f.Timeline.RefreshAsync();
            return f;
        }

        public void Dispose()
        {
            Timeline?.Dispose();
            // Temporary SQLite handles may outlive cancellation; never mask the test's assertion.
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* The OS temporary-directory cleaner removes retained fixtures. */ }
        }
    }

    private static readonly DateTime Nt04Time = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Nt04P = Guid.Parse("04000000-0000-0000-0000-000000000001");
    private static readonly Guid Nt04R = Guid.Parse("04000000-0000-0000-0000-000000000002");
    private static readonly Guid Nt04A = Guid.Parse("04000000-0000-0000-0000-000000000003");
    private static readonly Guid Nt04B = Guid.Parse("04000000-0000-0000-0000-000000000004");
    private static readonly Guid Nt04C = Guid.Parse("04000000-0000-0000-0000-000000000005");
    private static readonly Guid Nt04D = Guid.Parse("04000000-0000-0000-0000-000000000006");
    private static readonly Guid Nt04E = Guid.Parse("04000000-0000-0000-0000-000000000007");
    private static readonly Lazy<string?> Nt04EvidenceDirectory = new(() =>
    {
        var root = Environment.GetEnvironmentVariable("SA_NT04_EVIDENCE_DIR");
        return string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, $"NT04-{Guid.NewGuid():N}");
    });

    private static Note Nt04Note(Guid id, int day, Guid? parent = null, bool pinned = false, string body = "xy earnings") =>
        new(id, body, Nt04Time.AddDays(day), Nt04Time.AddDays(day)) { ParentNoteId = parent, IsPinned = pinned };

    [Theory]
    [InlineData("xy")]
    [InlineData("earnings")]
    public async Task NT04_SearchBothHit_FirstPage(string term)
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 8, collapseThreshold: 10);
        var parent = Nt04Note(Nt04P, 1);
        var reply = Nt04Note(Nt04R, 2, Nt04P);
        await f.Repository.CreateAsync(parent);
        await f.Repository.CreateAsync(reply);
        var requests = ObserveNt04Pages(f.Query);
        await SearchNt04Async(f.Timeline, term);

        var first = Assert.Single(requests);
        Assert.Null(first.Criteria.Cursor);
        AssertNt04Page(first.Result, [Nt04R, Nt04P], [Nt04R], null);
        Assert.Equal(2, first.Result.TotalMatchedCount);
        AssertNt04Page((await AssertNt04ExactCountAsync(f.Query, first.Criteria, 2)), [Nt04R, Nt04P], [Nt04R], null);
        Assert.Equal(new[] { Nt04P, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.False(f.Timeline.HasMoreVisibleNotes);
        var displayedParent = f.Timeline.DisplayedNotes[0];
        var displayedReply = f.Timeline.DisplayedNotes[1];
        Assert.Same(first.Result.Items[1], displayedParent.Note);
        Assert.Same(first.Result.Items[0], displayedReply.Note);
        AssertNt04Connectors(displayedParent, displayedReply);
        Assert.False(displayedParent.ReplyCommand.CanExecute(null));
        Assert.True(displayedReply.ReplyCommand.CanExecute(null));
        await WriteNt04EvidenceAsync(nameof(NT04_SearchBothHit_FirstPage) + "_" + term, Nt04PageEvidence(f.Timeline, requests, 2));
    }

    [Fact]
    public async Task NT04_SearchBothHit_LaterPage()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 2, collapseThreshold: 10);
        foreach (var row in new[] { Nt04Note(Nt04A, 5), Nt04Note(Nt04B, 4), Nt04Note(Nt04P, 1), Nt04Note(Nt04R, 2, Nt04P), Nt04Note(Nt04C, 0) })
            await f.Repository.CreateAsync(row);
        var requests = ObserveNt04Pages(f.Query);
        await SearchNt04Async(f.Timeline, "xy");
        var first = Assert.Single(requests);
        Assert.Null(first.Criteria.Cursor);
        AssertNt04Page(first.Result, [Nt04A, Nt04B], [], Nt04B);
        AssertNt04Page((await AssertNt04ExactCountAsync(f.Query, first.Criteria, 5)), [Nt04A, Nt04B], [], Nt04B);
        Assert.Equal(new[] { Nt04A, Nt04B }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        var initial = f.Timeline.DisplayedNotes.ToArray();
        Assert.True(f.Timeline.HasMoreVisibleNotes);

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(2, requests.Count);
        Assert.Equal(first.Result.NextCursor, requests[1].Criteria.Cursor);
        AssertNt04Page(requests[1].Result, [Nt04R, Nt04P], [Nt04R], Nt04P);
        Assert.Equal(new[] { Nt04A, Nt04B, Nt04P, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        AssertNt04Connectors(f.Timeline.DisplayedNotes[2], f.Timeline.DisplayedNotes[3]);
        Assert.True(f.Timeline.HasMoreVisibleNotes);

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(3, requests.Count);
        Assert.Equal(requests[1].Result.NextCursor, requests[2].Criteria.Cursor);
        AssertNt04Page(requests[2].Result, [Nt04C], [], null);
        Assert.Equal(new[] { Nt04A, Nt04B, Nt04P, Nt04R, Nt04C }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Same(initial[0], f.Timeline.DisplayedNotes[0]);
        Assert.Same(initial[1], f.Timeline.DisplayedNotes[1]);
        Assert.False(f.Timeline.HasMoreVisibleNotes);
        await WriteNt04EvidenceAsync(nameof(NT04_SearchBothHit_LaterPage), Nt04PageEvidence(f.Timeline, requests, 5));
    }

    [Fact]
    public async Task NT04_CrossPageDescendantThenMatch()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 1, collapseThreshold: 10);
        foreach (var row in new[] { Nt04Note(Nt04P, 1, pinned: true), Nt04Note(Nt04R, 2, Nt04P), Nt04Note(Nt04C, 0) })
            await f.Repository.CreateAsync(row);
        var requests = ObserveNt04Pages(f.Query);
        await SearchNt04Async(f.Timeline, "xy");
        var first = Assert.Single(requests);
        Assert.Null(first.Criteria.Cursor);
        AssertNt04Page(first.Result, [Nt04P], [Nt04R], Nt04P);
        Assert.Equal(new[] { Nt04P, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        var initial = f.Timeline.DisplayedNotes.ToArray();
        Assert.True(f.Timeline.HasMoreVisibleNotes);

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(2, requests.Count);
        Assert.Equal(first.Result.NextCursor, requests[1].Criteria.Cursor);
        AssertNt04Page(requests[1].Result, [Nt04R], [], Nt04R);
        Assert.Equal(new[] { Nt04P, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Same(initial[0], f.Timeline.DisplayedNotes[0]);
        Assert.Same(initial[1], f.Timeline.DisplayedNotes[1]);
        Assert.True(f.Timeline.HasMoreVisibleNotes);

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(3, requests.Count);
        Assert.Equal(requests[1].Result.NextCursor, requests[2].Criteria.Cursor);
        AssertNt04Page(requests[2].Result, [Nt04C], [], null);
        Assert.Equal(new[] { Nt04P, Nt04R, Nt04C }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Same(initial[0], f.Timeline.DisplayedNotes[0]);
        Assert.Same(initial[1], f.Timeline.DisplayedNotes[1]);
        AssertNt04Connectors(f.Timeline.DisplayedNotes[0], f.Timeline.DisplayedNotes[1]);
        Assert.False(f.Timeline.HasMoreVisibleNotes);
        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(3, requests.Count);
        Assert.Equal(new[] { Nt04P, Nt04R, Nt04C }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        await WriteNt04EvidenceAsync(nameof(NT04_CrossPageDescendantThenMatch), Nt04PageEvidence(f.Timeline, requests, null));
    }

    [Fact]
    public async Task NT05_ReplyBeforeParent_ReordersAcceptedPagesAndPreservesUnaffectedCards()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 1, collapseThreshold: 10);
        var parent = Nt04Note(Nt04P, 1);
        var reply = Nt04Note(Nt04R, 3, Nt04P, body: "xy descendantonly") with { QuotedNoteId = Nt04P };
        foreach (var row in new[] { parent, reply, Nt04Note(Nt04A, 2), Nt04Note(Nt04C, 0, body: "xy descendantonly") })
            await f.Repository.CreateAsync(row);
        var requests = ObserveNt04Pages(f.Query);
        await SearchNt04Async(f.Timeline, "xy");

        AssertNt04Page(Assert.Single(requests).Result, [Nt04R], [], Nt04R);
        var originalReply = Assert.Single(f.Timeline.DisplayedNotes);
        Assert.False(originalReply.ConnectsUpToParentCard);
        Assert.Equal(Nt04P, originalReply.QuotedNotePreview?.Id);
        originalReply.IsExpanded = true;
        var changes = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        f.Timeline.DisplayedNotes.CollectionChanged += (_, e) => changes.Add(e.Action);

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(requests[0].Result.NextCursor, requests[1].Criteria.Cursor);
        AssertNt04Page(requests[1].Result, [Nt04A], [], Nt04A);
        Assert.Equal(new[] { Nt04R, Nt04A }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Same(originalReply, f.Timeline.DisplayedNotes[0]);
        var unrelated = f.Timeline.DisplayedNotes[1];
        Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Add, Assert.Single(changes));
        changes.Clear();

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(requests[1].Result.NextCursor, requests[2].Criteria.Cursor);
        AssertNt04Page(requests[2].Result, [Nt04P], [Nt04R], Nt04P);
        Assert.Equal(new[] { Nt04A, Nt04P, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Same(unrelated, f.Timeline.DisplayedNotes[0]);
        var displayedReply = f.Timeline.DisplayedNotes[2];
        Assert.Same(originalReply.Note, displayedReply.Note);
        Assert.Same(originalReply.QuotedNotePreview, displayedReply.QuotedNotePreview);
        Assert.True(displayedReply.IsExpanded);
        AssertNt04Connectors(f.Timeline.DisplayedNotes[1], displayedReply);
        Assert.False(f.Timeline.DisplayedNotes[1].ReplyCommand.CanExecute(null));
        Assert.True(displayedReply.ReplyCommand.CanExecute(null));
        Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, changes);

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(requests[2].Result.NextCursor, requests[3].Criteria.Cursor);
        AssertNt04Page(requests[3].Result, [Nt04C], [], null);
        Assert.Equal(new[] { Nt04A, Nt04P, Nt04R, Nt04C }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Same(displayedReply, f.Timeline.DisplayedNotes[2]);
        Assert.False(f.Timeline.HasMoreVisibleNotes);

        // A replacement search must start with only its accepted inputs; an unmatched live parent
        // must not be carried over from the previous search when the next page arrives.
        requests.Clear();
        await SearchNt04Async(f.Timeline, "descendantonly");
        Assert.Equal(Nt04R, Assert.Single(f.Timeline.DisplayedNotes).Note.Id);
        AssertNt04Page(Assert.Single(requests).Result, [Nt04R], [], Nt04R);
        await f.Timeline.LoadMoreVisibleNotesAsync();
        AssertNt04Page(requests[1].Result, [Nt04C], [], null);
        Assert.Equal(new[] { Nt04R, Nt04C }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.False(f.Timeline.DisplayedNotes[0].ConnectsUpToParentCard);
        Assert.False(f.Timeline.HasMoreVisibleNotes);
    }

    [Fact]
    public async Task NT05_LateAncestor_ReparentsDeletedContextAndRetainsLiveLeaf()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 1, collapseThreshold: 10);
        foreach (var row in new[] { Nt04Note(Nt04P, 1), Nt04Note(Nt04D, 2, Nt04P), Nt04Note(Nt04R, 3, Nt04D) })
            await f.Repository.CreateAsync(row);
        await f.Repository.SoftDeleteAsync(Nt04D);
        var requests = ObserveNt04Pages(f.Query);
        await SearchNt04Async(f.Timeline, "xy");

        AssertNt04Page(Assert.Single(requests).Result, [Nt04R], [], Nt04R);
        Assert.Equal(new[] { Nt04D, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        var originalReply = f.Timeline.DisplayedNotes[1];
        Assert.True(f.Timeline.DisplayedNotes[0].IsTombstone);

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(requests[0].Result.NextCursor, requests[1].Criteria.Cursor);
        Assert.Equal(Nt04P, Assert.Single(requests[1].Result.Items).Id);
        Assert.True(new[] { Nt04D, Nt04R }.ToHashSet().SetEquals(requests[1].Result.Descendants.Select(n => n.Id)));
        Assert.Equal(new[] { Nt04P, Nt04D, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.True(f.Timeline.DisplayedNotes[0].ConnectsDownToReplyCard);
        var tombstone = f.Timeline.DisplayedNotes[1];
        Assert.True(tombstone.IsTombstone);
        Assert.True(tombstone.ConnectsUpToParentCard);
        Assert.True(tombstone.ConnectsDownToReplyCard);
        Assert.False(tombstone.ReplyCommand.CanExecute(null));
        Assert.False(tombstone.QuoteCommand.CanExecute(null));
        Assert.Same(originalReply, f.Timeline.DisplayedNotes[2]);
        Assert.True(originalReply.ReplyCommand.CanExecute(null));
        Assert.False(f.Timeline.HasMoreVisibleNotes);
    }

    [Fact]
    public async Task NT05_CollapsedDescendantsMatchingLaterPages_RemainHiddenAndAdvanceCursor()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 1, collapseThreshold: 3);
        foreach (var row in new[] { Nt04Note(Nt04P, 1, pinned: true), Nt04Note(Nt04A, 2, Nt04P),
                     Nt04Note(Nt04B, 3, Nt04A), Nt04Note(Nt04D, 4, Nt04B), Nt04Note(Nt04R, 5, Nt04D), Nt04Note(Nt04C, 0) })
            await f.Repository.CreateAsync(row);
        var requests = ObserveNt04Pages(f.Query);
        await SearchNt04Async(f.Timeline, "xy");

        Assert.Equal(Nt04P, Assert.Single(f.Timeline.DisplayedNotes).Note.Id);
        Assert.Equal(2, f.Timeline.DisplayedNotes[0].CollapsedReplyCount);
        Assert.Single(requests);
        await f.Timeline.LoadMoreVisibleNotesAsync(); // Reveal the already fetched tail, without querying.
        Assert.Single(requests);
        var initial = f.Timeline.DisplayedNotes.ToArray();
        Assert.Equal(new[] { Nt04P, Nt04D, Nt04R }, initial.Select(item => item.Note.Id));

        foreach (var id in new[] { Nt04R, Nt04D, Nt04B, Nt04A })
        {
            await f.Timeline.LoadMoreVisibleNotesAsync();
            Assert.Equal(requests[^2].Result.NextCursor, requests[^1].Criteria.Cursor);
            Assert.Equal(id, Assert.Single(requests[^1].Result.Items).Id);
            Assert.Equal(id.ToString("D"), requests[^1].Result.NextCursor?.Id);
            Assert.Equal(initial, f.Timeline.DisplayedNotes);
            Assert.Equal(2, f.Timeline.DisplayedNotes[0].CollapsedReplyCount);
            Assert.True(f.Timeline.HasMoreVisibleNotes);
        }
        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(requests[^2].Result.NextCursor, requests[^1].Criteria.Cursor);
        AssertNt04Page(requests[^1].Result, [Nt04C], [], null);
        Assert.Equal(new[] { Nt04P, Nt04D, Nt04R, Nt04C }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Equal(initial, f.Timeline.DisplayedNotes.Take(initial.Length));
        Assert.False(f.Timeline.HasMoreVisibleNotes);
    }

    [Fact]
    public async Task NT05_LateRoot_RecomputesWholeThreadCollapseFromUnprunedInputs()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 1, collapseThreshold: 3);
        foreach (var row in new[] { Nt04Note(Nt04P, 1), Nt04Note(Nt04A, 2, Nt04P),
                     Nt04Note(Nt04B, 3, Nt04A), Nt04Note(Nt04D, 4, Nt04B), Nt04Note(Nt04R, 5, Nt04D) })
            await f.Repository.CreateAsync(row);
        var requests = ObserveNt04Pages(f.Query);
        await SearchNt04Async(f.Timeline, "xy");

        Assert.Equal(Nt04R, Assert.Single(f.Timeline.DisplayedNotes).Note.Id);
        foreach (var id in new[] { Nt04D, Nt04B, Nt04A })
        {
            await f.Timeline.LoadMoreVisibleNotesAsync();
            Assert.Equal(requests[^2].Result.NextCursor, requests[^1].Criteria.Cursor);
            Assert.Equal(id, Assert.Single(requests[^1].Result.Items).Id);
        }
        Assert.Equal(new[] { Nt04A, Nt04D, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Equal(1, f.Timeline.DisplayedNotes[0].CollapsedReplyCount);
        var tail = f.Timeline.DisplayedNotes.Skip(1).ToArray();

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(requests[^2].Result.NextCursor, requests[^1].Criteria.Cursor);
        Assert.Equal(Nt04P, Assert.Single(requests[^1].Result.Items).Id);
        Assert.Equal(new[] { Nt04P, Nt04D, Nt04R }, f.Timeline.DisplayedNotes.Select(item => item.Note.Id));
        Assert.Equal(2, f.Timeline.DisplayedNotes[0].CollapsedReplyCount);
        Assert.True(f.Timeline.DisplayedNotes[0].HasCollapsedRepliesBelow);
        Assert.False(f.Timeline.DisplayedNotes[0].ConnectsDownToReplyCard);
        Assert.Equal(tail, f.Timeline.DisplayedNotes.Skip(1));
        AssertNt04Connectors(tail[0], tail[1]);
        Assert.False(tail[0].ReplyCommand.CanExecute(null));
        Assert.True(tail[1].ReplyCommand.CanExecute(null));
        Assert.False(f.Timeline.HasMoreVisibleNotes);
    }

    [Fact]
    public async Task NT04_InputPrecedence_PreservesCompleteWinner()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 10, collapseThreshold: 10);
        var p = Nt04Note(Nt04P, 1, pinned: true, body: "first item");
        var r = Nt04Note(Nt04R, 2, Nt04P, body: "first descendant") with
        {
            UpdatedAt = Nt04Time.AddDays(3),
            ChartAnchorDate = Nt04Time,
            ChartTimeframe = TimeFrame.D1,
            RelatedTicker = "7203.T",
            Hashtags = ["earnings"],
            AttachmentIds = [Nt04B],
            LinkUrls = ["https://example.com/earnings"],
            QuotedNoteId = Nt04P,
            CatalystDate = Nt04Time.AddDays(30)
        };
        var d = Nt04Note(Nt04D, 3, Nt04R, body: "deleted descendant") with { IsDeleted = true };
        var c = Nt04Note(Nt04C, 4, Nt04D);
        var e = Nt04Note(Nt04E, 0, body: "first deleted context") with { IsDeleted = true };
        var a = Nt04Note(Nt04A, 5, Nt04E);
        Note[] items = [p, p with { Body = "later item", UpdatedAt = Nt04Time.AddDays(10), IsPinned = false }, a];
        Note[] descendants = [r, r with { Body = "later descendant", UpdatedAt = Nt04Time.AddDays(10), ParentNoteId = null },
            p with { Body = "descendant loses to item" }, d, c];
        Note[] deleted = [e, e with { Body = "later context" }, r with { Body = "context loses to descendant", IsDeleted = true },
            d with { Body = "context loses to deleted descendant" }, p with { Body = "context loses to item", IsDeleted = true }];
        var itemsBefore = items.ToArray();
        var descendantsBefore = descendants.ToArray();
        var deletedBefore = deleted.ToArray();
        var cursor = new NoteQueryCursor(false, a.CreatedAt.Ticks, a.Id.ToString("D"));
        var original = new NotePageResult(items, descendants, cursor, true, 7, true);
        f.Query.Page = (_, _) => Task.FromResult(original);
        f.Query.DeletedParents = _ => Task.FromResult<IReadOnlyList<Note>>(deleted);
        await f.Timeline.RefreshAsync();

        Note[] expected = [p, r, d, c, e, a];
        var actual = f.Timeline.DisplayedNotes.Select(item => item.Note).ToArray();
        Assert.Equal(expected.Select(n => n.Id), actual.Select(n => n.Id));
        for (var i = 0; i < expected.Length; i++) Assert.Same(expected[i], actual[i]);
        Assert.Equal(itemsBefore, items);
        Assert.Equal(descendantsBefore, descendants);
        Assert.Equal(deletedBefore, deleted);
        Assert.Same(items, original.Items);
        Assert.Same(descendants, original.Descendants);
        Assert.Same(cursor, original.NextCursor);
        Assert.Equal(7, original.TotalMatchedCount);
        Assert.True(original.HasMore);
        Assert.True(original.IsSearchTruncated);
        Assert.True(f.Timeline.HasMoreVisibleNotes);
        Assert.True(f.Timeline.IsSearchTruncated);
        Assert.True(f.Timeline.DisplayedNotes[2].IsTombstone);
        Assert.True(f.Timeline.DisplayedNotes[4].IsTombstone);
        await WriteNt04EvidenceAsync(nameof(NT04_InputPrecedence_PreservesCompleteWinner),
            new { displayed = actual.Select(n => n.Id).ToArray(), cursor, original.HasMore, original.TotalMatchedCount, original.IsSearchTruncated });
    }

    [Fact]
    public async Task NT04_RepositoryFallback_UniqueInputsUnchanged()
    {
        using var f = await Nt02Fixture.CreateAsync(pageSize: 10, collapseThreshold: 10, useQueryService: false);
        foreach (var row in new[] { Nt04Note(Nt04P, 1, pinned: true), Nt04Note(Nt04R, 2, Nt04P), Nt04Note(Nt04D, 3, Nt04R),
                     Nt04Note(Nt04E, 4, Nt04D), Nt04Note(Nt04C, 5, Nt04E), Nt04Note(Nt04A, 6) })
            await f.Repository.CreateAsync(row);
        await f.Repository.SoftDeleteAsync(Nt04D);
        await f.Timeline.RefreshAsync();
        var expanded = f.Timeline.DisplayedNotes.Select(item => item.Note.Id).ToArray();
        Assert.Equal(new[] { Nt04P, Nt04R, Nt04D, Nt04E, Nt04C, Nt04A }, expanded);
        Assert.True(f.Timeline.DisplayedNotes[2].IsTombstone);
        Assert.True(f.Timeline.DisplayedNotes[0].ConnectsDownToReplyCard);
        Assert.True(f.Timeline.DisplayedNotes[1].ConnectsUpToParentCard);
        Assert.True(f.Timeline.DisplayedNotes[1].ConnectsDownToReplyCard);
        Assert.True(f.Timeline.DisplayedNotes[2].ConnectsUpToParentCard);
        Assert.True(f.Timeline.DisplayedNotes[2].ConnectsDownToReplyCard);

        f.Settings.SetThreadCollapseThreshold(3);
        await f.Timeline.RefreshAsync();
        var collapsed = f.Timeline.DisplayedNotes.Select(item => item.Note.Id).ToArray();
        Assert.Equal(new[] { Nt04P, Nt04E, Nt04C, Nt04A }, collapsed);
        Assert.True(f.Timeline.DisplayedNotes[0].HasCollapsedRepliesBelow);
        Assert.Equal(2, f.Timeline.DisplayedNotes[0].CollapsedReplyCount);
        Assert.False(f.Timeline.DisplayedNotes[0].ConnectsDownToReplyCard);
        await WriteNt04EvidenceAsync(nameof(NT04_RepositoryFallback_UniqueInputsUnchanged), new { expanded, collapsed });
    }

    [AvaloniaFact]
    public async Task NT04V_OriginalBothHitRenderedRegression()
    {
        // Scope the Skia backend (FontManager + TextShaper) to this one rendered regression so HeadlessGlyphRunStub cannot leak into Skia rendering.
        using var renderScope = StockAnalyzer.Avalonia.Tests.TestHelpers.SkiaHeadlessRenderScope.Enter();
        using var fixture = global::StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create(readOnly: false);
        using var baseDirectory = fixture.UseAsBaseDirectory();
        var notesPath = Path.Combine(fixture.DataRoot, PathDiscovery.NotesFolderName);
        var metadataPath = Path.Combine(fixture.Root, MarketDataSettings.DefaultMetadataDataPath);
        Directory.CreateDirectory(metadataPath);
        var oldBundles = UserStrategyMetadataRepository.SignalBundlesDirectory;
        var oldProvider = UserStrategyMetadataRepository.MarketDataProvider;
        UserStrategyMetadataRepository.SignalBundlesDirectory = metadataPath;
        UserStrategyMetadataRepository.MarketDataProvider = null;
        try
        {
            var services = new ServiceCollection();
            services.AddCommonServices(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MarketData:DailyDataPath"] = Path.Combine(fixture.Root, MarketDataSettings.DefaultDailyDataPath),
                ["MarketData:MetadataPath"] = metadataPath,
            }).Build());
            services.AddViewModels();
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: notesPath, pooling: false);
            services.Replace(ServiceDescriptor.Singleton(manager));
            services.Replace(ServiceDescriptor.Singleton<IDataStorageState>(new DataStorageState(
                new DataStorageStatus(true, DataStorageReadOnlyReason.None, fixture.DataRoot, null))));
            services.Replace(ServiceDescriptor.Singleton<IMessenger>(new WeakReferenceMessenger()));
            // Only the ancillary market/workspace services are substituted; the Notes stack uses production DI.
            services.Replace(ServiceDescriptor.Singleton<IMarketDataProvider>(new FakeMarketDataProvider()));
            services.Replace(ServiceDescriptor.Singleton<IWatchlistManager>(new FakeWatchlistManager()));
            services.Replace(ServiceDescriptor.Singleton<ITickerStateStore>(FakeTickerStateStore.FromProfiles(Array.Empty<WatchlistProfile>())));
            services.RemoveAll<IMetadataSearchSnapshotProvider>();
            await using var provider = services.BuildServiceProvider();
            var initializer = provider.GetRequiredService<NoteSchemaInitializer>();
            var query = Assert.IsType<NoteQueryService>(provider.GetRequiredService<INoteQueryService>());
            Assert.IsType<StorageAwareNoteReadConnectionFactory>(provider.GetRequiredService<INoteReadConnectionFactory>());
            Assert.Equal(Path.Combine(notesPath, NoteDatabaseConnectionManager.DatabaseFileName), manager.DatabasePath);
            _ = provider.GetRequiredService<AttachmentRepository>();
            var settings = provider.GetRequiredService<INotesSettingsManager>();
            settings.SetTimelinePageSize(20);
            await initializer.InitializeAsync();
            const int limit = NoteQueryService.DefaultShortKeywordScanRowLimit;
            var parent = Nt04Note(Nt04P, 1, body: "xy parent");
            var reply = Nt04Note(Nt04R, 2, Nt04P, body: "xy reply");
            await using (var connection = await manager.OpenConnectionAsync())
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                for (var i = 0; i < limit - 2; i++)
                    await NoteRepository.InsertNoteAsync(connection, transaction, MakeNote("xy synthetic row", Nt04Time.AddSeconds(i)), default);
                await NoteRepository.InsertNoteAsync(connection, transaction, parent, default);
                await NoteRepository.InsertNoteAsync(connection, transaction, reply, default);
                transaction.Commit();
            }

            using var timeline = provider.GetRequiredService<NoteTimelineViewModel>();
            await timeline.RefreshAsync();
            var view = new NoteTimelineView { DataContext = timeline };
            var window = new Window { Width = 1120, Height = 780, Content = view };
            try
            {
                window.Show();
                RenderNt04();
                Assert.NotNull(view.FindControl<AutoCompleteBox>("SearchSuggestionBox"));
                await SearchNt04Async(timeline, "xy");
                Assert.False(timeline.IsSearchTruncated);
                var raw = await query.QueryPageAsync(new NoteQueryCriteria
                {
                    PageSize = settings.TimelinePageSize, NormalizedSearchTerms = ["xy"],
                    ContextMode = NoteContextMode.TimelineRootsWithDescendants, ShortKeywordScanRowLimit = limit
                });
                Assert.Equal(new[] { Nt04R, Nt04P }, raw.Items.Take(2).Select(note => note.Id));
                Assert.Equal(Nt04R, Assert.Single(raw.Descendants).Id);
                Assert.False(raw.IsSearchTruncated);

                RenderNt04();
                var displayed = timeline.DisplayedNotes.Select(item => item.Note.Id).ToArray();
                var expected = new[] { Nt04P, Nt04R };
                Assert.Equal(expected, displayed.Where(id => id == Nt04P || id == Nt04R));
                var viewport = Assert.IsType<ScrollViewer>(view.FindControl<ScrollViewer>("TimelineScrollViewer"));
                var cardGeometry = expected.Select(id =>
                {
                    var card = Assert.Single(view.GetVisualDescendants().OfType<NoteCardView>()
                        .Where(card => card.IsEffectivelyVisible && card.DataContext is NoteTimelineItemViewModel item && item.Note.Id == id));
                    var item = Assert.IsType<NoteTimelineItemViewModel>(card.DataContext);
                    var at = Assert.IsType<global::Avalonia.Point>(card.TranslatePoint(default, viewport));
                    Assert.True(card.Bounds.Width > 0 && card.Bounds.Height > 0);
                    Assert.True(at.Y >= 0 && at.Y + card.Bounds.Height <= viewport.Bounds.Height);
                    return new { id, at.X, at.Y, card.Bounds.Width, card.Bounds.Height, item.ConnectsUpToParentCard, item.ConnectsDownToReplyCard };
                }).ToArray();
                Assert.True(cardGeometry[0].Y < cardGeometry[1].Y);
                AssertNt04Connectors(timeline.DisplayedNotes.Single(item => item.Note.Id == Nt04P), timeline.DisplayedNotes.Single(item => item.Note.Id == Nt04R));

                using var image = new global::Avalonia.Media.Imaging.RenderTargetBitmap(
                    new PixelSize((int)view.Bounds.Width, (int)view.Bounds.Height), new Vector(96, 96));
                image.Render(view);
                using var pixels = new MemoryStream();
                image.Save(pixels);
                var png = pixels.ToArray();
                using var raster = SKBitmap.Decode(png);
                Assert.NotNull(raster);
                Assert.True(raster.Width > 0 && raster.Height > 0);
                Assert.True(raster.Pixels.Distinct().Take(2).Count() == 2, "The rendered PNG must not be a uniform frame.");
                await WriteNt04EvidenceFileAsync("NT04V-render.png", png);
                await WriteNt04EvidenceAsync(nameof(NT04V_OriginalBothHitRenderedRegression), new
                {
                    displayed, cardGeometry,
                    rawItems = raw.Items.Select(note => note.Id).ToArray(),
                    rawDescendants = raw.Descendants.Select(note => note.Id).ToArray(),
                    raw.IsSearchTruncated, imageWidth = raster.Width, imageHeight = raster.Height,
                    assemblies = new[] { typeof(NoteTimelineView).Assembly, typeof(NoteQueryService).Assembly, GetType().Assembly }
                        .Select(assembly => new { path = assembly.Location, sha256 = Convert.ToHexString(
                            System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly.Location))) }).ToArray()
                });
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            UserStrategyMetadataRepository.SignalBundlesDirectory = oldBundles;
            UserStrategyMetadataRepository.MarketDataProvider = oldProvider;
        }
    }

    private static void RenderNt04()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task SearchNt04Async(NoteTimelineViewModel timeline, string term)
    {
        timeline.SearchText = term;
        await timeline.TriggerImmediateSearchAsync();
    }

    private static List<(NoteQueryCriteria Criteria, NotePageResult Result)> ObserveNt04Pages(Nt02PageQuery query)
    {
        var requests = new List<(NoteQueryCriteria Criteria, NotePageResult Result)>();
        query.Page = async (criteria, ct) =>
        {
            var result = await query.QueryRealPageAsync(criteria, ct);
            if (criteria.Cursor is null)
            {
                Assert.Equal(NoteCountMode.ExactTotal, criteria.CountMode);
                Assert.NotNull(result.TotalMatchedCount);
            }
            else
            {
                Assert.Equal(NoteCountMode.None, criteria.CountMode);
                Assert.Null(result.TotalMatchedCount);
            }
            requests.Add((criteria, result));
            return result;
        };
        return requests;
    }

    private static async Task<NotePageResult> AssertNt04ExactCountAsync(Nt02PageQuery query, NoteQueryCriteria criteria, int count)
    {
        var result = await query.QueryRealPageAsync(criteria with { CountMode = NoteCountMode.ExactTotal });
        Assert.Equal(count, result.TotalMatchedCount);
        return result;
    }

    private static void AssertNt04Page(NotePageResult result, Guid[] items, Guid[] descendants, Guid? cursorId)
    {
        Assert.Equal(items, result.Items.Select(note => note.Id));
        Assert.Equal(descendants, result.Descendants.Select(note => note.Id));
        Assert.Equal(cursorId is not null, result.HasMore);
        Assert.Equal(cursorId?.ToString("D"), result.NextCursor?.Id);
        if (result.NextCursor is { } cursor)
        {
            var last = result.Items[^1];
            Assert.Equal(last.IsPinned, cursor.IsPinned);
            Assert.Equal(last.CreatedAt.Ticks, cursor.CreatedAtUtcTicks);
        }
        Assert.False(result.IsSearchTruncated);
    }

    private static void AssertNt04Connectors(NoteTimelineItemViewModel parent, NoteTimelineItemViewModel reply)
    {
        Assert.False(parent.ConnectsUpToParentCard);
        Assert.True(parent.ConnectsDownToReplyCard);
        Assert.True(reply.ConnectsUpToParentCard);
        Assert.False(reply.ConnectsDownToReplyCard);
    }

    private static object Nt04PageEvidence(NoteTimelineViewModel timeline,
        List<(NoteQueryCriteria Criteria, NotePageResult Result)> requests, int? exactCount) => new
    {
        exactCount,
        displayed = timeline.DisplayedNotes.Select(item => item.Note.Id).ToArray(),
        timeline.HasMoreVisibleNotes,
        pages = requests.Select(page => new
        {
            inputCursor = page.Criteria.Cursor,
            items = page.Result.Items.Select(note => note.Id).ToArray(),
            descendants = page.Result.Descendants.Select(note => note.Id).ToArray(),
            page.Result.NextCursor, page.Result.HasMore, page.Result.TotalMatchedCount, page.Result.IsSearchTruncated
        }).ToArray()
    };

    private static Task WriteNt04EvidenceAsync(string name, object data)
    {
        if (Nt04EvidenceDirectory.Value is null) return Task.CompletedTask;
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(data,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        return WriteNt04EvidenceFileAsync(name + ".json", bytes);
    }

    private static async Task WriteNt04EvidenceFileAsync(string name, byte[] content)
    {
        if (Nt04EvidenceDirectory.Value is not { } output) return;
        var path = Path.Combine(output, name);
        Assert.True(await AtomicFileWriter.WriteAllBytesIfNotExistsAsync(path, content),
            $"Evidence already exists: {path}");
    }


    private sealed class StubNoteSnapshotProvider : IMetadataSearchSnapshotProvider
    {
        private readonly MetadataSearchSnapshot _snapshot;
        public StubNoteSnapshotProvider(MetadataSearchSnapshot snapshot) => _snapshot = snapshot;
        public int CallCount { get; private set; }
        public Task<MetadataSearchSnapshot> GetSnapshotAsync(System.Threading.CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(_snapshot);
        }
        public Task StreamLongTextChunksAsync(
            IReadOnlyCollection<string> canonicalSymbols,
            Func<IReadOnlyDictionary<string, TickerLongTextProjection>, System.Threading.CancellationToken, Task> onChunkAsync,
            System.Threading.CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}


using System;
using System.IO;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Notes;

/// <summary>The per-canonical-ticker cache check and write that the external-change applier relies on.</summary>
[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public class NotesCacheForKeyTests
{
    [Fact]
    public async Task NDB03_EmptyWinnerClearsTheCacheRatherThanFallingBackToAnotherNote()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        string stem = NotesCacheFixture.UniqueTicker();
        var instant = new DateTime(2026, 8, 19, 12, 0, 0, DateTimeKind.Utc);
        var first = new Note(Guid.Parse("00000000-0000-0000-0000-000000000001"), "older preview", instant, instant) { RelatedTicker = stem + ".T" };
        var winner = new Note(Guid.Parse("00000000-0000-0000-0000-000000000002"), " #tag ", instant, instant) { RelatedTicker = stem + "-T" };
        await fixture.Notes.CreateAsync(first);
        await fixture.Synchronizer.RecalculateNotesCacheForKeyAsync(stem + "-T");
        Assert.True(await fixture.WaitForStoredNotesAsync(stem + "-T", "older preview"));
        await fixture.Notes.CreateAsync(winner);
        Assert.Equal((winner.Id, " #tag "), await TickerMetadataNotesCacheSynchronizerTests.Ndb03SqlWinnerAsync(fixture.Connections, stem + "-T"));
        Assert.False(await fixture.Synchronizer.IsNotesCacheCurrentForKeyAsync(stem + "-T"));
        var result = await fixture.Synchronizer.RecalculateAllNotesCachesAsync();
        Assert.Equal((1, 1, 0), (result.Total, result.Rewritten, result.Failed));
        Assert.True(await fixture.WaitForStoredNotesAsync(stem + "-T", expected: null));
        Assert.True(await fixture.Synchronizer.IsNotesCacheCurrentForKeyAsync(stem + "-T"));
    }
    // C-12: a ticker that has never had a metadata file must still end up with a verified cache, otherwise its journal row never completes.
    [Fact]
    public async Task TickerWithoutMetadataFile_RecalculationCreatesTheFile_AndTheStoredNotesEqualTheDesiredText()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var ticker = NotesCacheFixture.UniqueTicker();
        await fixture.AddNoteAsync("決算メモ\n二行目 #tag", ticker);
        Assert.False(File.Exists(fixture.MetadataFilePath(ticker)));
        Assert.False(await fixture.Synchronizer.IsNotesCacheCurrentForKeyAsync(ticker));

        await fixture.Synchronizer.RecalculateNotesCacheForKeyAsync(ticker);

        Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "決算メモ\n二行目"), "the metadata file was not created with the Notes cache");
        Assert.True(await fixture.Synchronizer.IsNotesCacheCurrentForKeyAsync(ticker));
    }

    // L-1: every path picks the latest note of the ticker, whatever spelling the notes use.
    [Theory]
    [InlineData(".T")]
    [InlineData("-T")]
    public async Task RecalculationFromTheApplication_PicksTheLatestNoteOfEitherSpelling(string eventSpelling)
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var stem = NotesCacheFixture.UniqueTicker();
        var older = DateTime.Now.AddMinutes(-2);
        await fixture.AddNoteAsync("older", stem + ".T", older);
        await fixture.AddNoteAsync("newer", stem + "-T", older.AddMinutes(1));

        await fixture.Synchronizer.RecalculateNotesCacheAsync(stem + eventSpelling);

        Assert.True(await fixture.WaitForStoredNotesAsync(stem + "-T", "newer"));
        Assert.True(await fixture.Synchronizer.IsNotesCacheCurrentForKeyAsync(stem + "-T"));
    }

    [Fact]
    public async Task TheConversionOfAllCaches_TreatsBothSpellingsAsOneTicker()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var stem = NotesCacheFixture.UniqueTicker();
        var older = DateTime.Now.AddMinutes(-2);
        await fixture.AddNoteAsync("newer", stem + "-T", older.AddMinutes(1));
        await fixture.AddNoteAsync("older", stem + ".T", older);

        var result = await fixture.Synchronizer.RecalculateAllNotesCachesAsync();

        Assert.Equal((1, 1, 0), (result.Total, result.Rewritten, result.Failed));
        Assert.True(await fixture.WaitForStoredNotesAsync(stem + "-T", "newer"));
    }

    // C-12: nothing to cache and no file means "already current", so no file has to be created.
    [Fact]
    public async Task TickerWithoutMetadataFileAndWithoutNotes_IsCurrent_AndCreatesNoFile()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var ticker = NotesCacheFixture.UniqueTicker();

        Assert.True(await fixture.Synchronizer.IsNotesCacheCurrentForKeyAsync(ticker));
        Assert.False(File.Exists(fixture.MetadataFilePath(ticker)));
    }
}

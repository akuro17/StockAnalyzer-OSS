using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services.Notes;

public sealed class NoteRevisionTests : IDisposable
{
    private static readonly IReadOnlySet<string> NoClear = ImmutableHashSet<string>.Empty;
    private static readonly Regex LowercaseSha256HexRegex = new("^[0-9a-f]{64}$", RegexOptions.Compiled);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_note_revision_tests_" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;

    public NoteRevisionTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    [Fact]
    public void Of_WithEqualUpdatedAtAndDifferentBody_ReturnsDifferentLowercaseSha256Tokens()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var timestamp = new DateTime(2026, 12, 7, 10, 20, 30, 123, DateTimeKind.Local);
        var left = new Note(id, "first body", timestamp, timestamp);
        var right = left with { Body = "second body" };

        string leftToken = NoteRevision.Of(left);
        string rightToken = NoteRevision.Of(right);

        Assert.Matches(LowercaseSha256HexRegex, leftToken);
        Assert.Matches(LowercaseSha256HexRegex, rightToken);
        Assert.NotEqual(leftToken, rightToken);
    }

    [Fact]
    public void Of_MatchesCanonicalJsonArraySha256_AcrossProcesses()
    {
        var id = Guid.Parse("3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b");
        var quoteId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var parentId = Guid.Parse("ffffffff-1111-2222-3333-444444444444");
        var timestamp = new DateTime(2026, 12, 7, 9, 15, 30, DateTimeKind.Unspecified);
        var anchor = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var catalyst = new DateTime(2026, 12, 18, 14, 30, 0, DateTimeKind.Unspecified);

        var note = new Note(id, "\u6C7A\u7B97\u30E1\u30E2 #earnings", timestamp, timestamp)
        {
            RelatedTicker = "7203-T",
            CatalystDate = catalyst,
            ChartAnchorDate = anchor,
            ChartTimeframe = TimeFrame.D1,
            IsPinned = true,
            IsDeleted = false,
            QuotedNoteId = quoteId,
            ParentNoteId = parentId,
        };

        const string expectedCanonicalJson =
            "[\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"2026-12-07T09:15:30.0000000\",\"\\u6C7A\\u7B97\\u30E1\\u30E2 #earnings\",\"7203-T\",\"2026-12-18\",\"2026-12-01T00:00:00.0000000\",6,true,false,\"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\",\"ffffffff-1111-2222-3333-444444444444\"]";
        string expectedToken = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expectedCanonicalJson))).ToLowerInvariant();

        string actualToken = NoteRevision.Of(note);

        Assert.Matches(LowercaseSha256HexRegex, actualToken);
        Assert.Equal(expectedToken, actualToken);
        Assert.Equal(actualToken, NoteRevision.Of(note));
    }

    [Fact]
    public void Of_PinToggleAndEveryTrackedFieldChangeToken_WhileCatalystTimeOfDayIsIgnored()
    {
        var timestamp = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Local);
        var baseline = new Note(Guid.Parse("11111111-2222-3333-4444-555555555555"), "body", timestamp, timestamp)
        {
            CatalystDate = new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Local),
        };
        string baseToken = NoteRevision.Of(baseline);

        // CatalystDate truncates to .Date per contract
        var sameCatalystDate = baseline with { CatalystDate = new DateTime(2026, 12, 18, 17, 45, 0, DateTimeKind.Local) };
        Assert.Equal(baseToken, NoteRevision.Of(sameCatalystDate));

        foreach (var variant in new[]
        {
            baseline with { Id = Guid.Parse("22222222-2222-3333-4444-555555555555") },
            baseline with { UpdatedAt = timestamp.AddTicks(1) },
            baseline with { Body = "body!" },
            baseline with { RelatedTicker = "MSFT" },
            baseline with { CatalystDate = new DateTime(2026, 12, 19) },
            baseline with { ChartAnchorDate = timestamp.Date },
            baseline with { ChartTimeframe = TimeFrame.W1 },
            baseline with { IsPinned = true },
            baseline with { IsDeleted = true },
            baseline with { QuotedNoteId = Guid.NewGuid() },
            baseline with { ParentNoteId = Guid.NewGuid() },
        })
        {
            string token = NoteRevision.Of(variant);
            Assert.Matches(LowercaseSha256HexRegex, token);
            Assert.NotEqual(baseToken, token);
        }
    }

    [Fact]
    public async Task Of_IsStableAcrossRepositoryRoundTrip()
    {
        var connections = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _directory, pooling: false);
        await new NoteSchemaInitializer(connections).InitializeAsync();
        var repository = new NoteRepository(connections);
        var writer = new NoteExternalWriteService(NotesDatabaseLocation.FromDirectory(_directory), new NoteWriteSettings());

        var created = await writer.CreateAsync(new NoteCreateRequest(null, "stable #tag", "7203-T", new DateTime(2026, 12, 18), null, TimeFrame.D1), "test");
        Assert.Equal(NoteWriteStatus.Created, created.Status);

        var reloaded = (await repository.GetByIdAsync(created.Note!.Id))!;
        Assert.Equal(NoteRevision.Of(created.Note), NoteRevision.Of(reloaded));
    }

    [Fact]
    [Trait(TestTraits.CategoryKey, TestTraits.Slow)]
    public async Task Probe_SequentialUpdatePairs_CountsEqualUpdatedAtWithDifferentBody()
    {
        var connections = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _directory, pooling: false);
        await new NoteSchemaInitializer(connections).InitializeAsync();
        var writer = new NoteExternalWriteService(NotesDatabaseLocation.FromDirectory(_directory), new NoteWriteSettings());

        var created = await writer.CreateAsync(new NoteCreateRequest(null, "seed", null, null, null, null), "probe");
        Assert.Equal(NoteWriteStatus.Created, created.Status);
        var current = created.Note!;

        const int pairCount = 2000;
        int equalUpdatedAtCount = 0;
        int equalRevisionCount = 0;

        for (int i = 0; i < pairCount; i++)
        {
            var first = await writer.UpdateAsync(
                new NoteUpdateRequest(current.Id, NoteRevision.Of(current), $"probe-a-{i}", null, null, null, null, NoClear),
                "probe");
            Assert.Equal(NoteWriteStatus.Updated, first.Status);

            var second = await writer.UpdateAsync(
                new NoteUpdateRequest(current.Id, NoteRevision.Of(first.Note!), $"probe-b-{i}", null, null, null, null, NoClear),
                "probe");
            Assert.Equal(NoteWriteStatus.Updated, second.Status);

            string tsA = first.Note!.UpdatedAt.ToString("o", CultureInfo.InvariantCulture);
            string tsB = second.Note!.UpdatedAt.ToString("o", CultureInfo.InvariantCulture);
            if (!string.Equals(first.Note.Body, second.Note.Body, StringComparison.Ordinal)
                && string.Equals(tsA, tsB, StringComparison.Ordinal))
            {
                equalUpdatedAtCount++;
            }

            if (string.Equals(NoteRevision.Of(first.Note), NoteRevision.Of(second.Note), StringComparison.Ordinal))
            {
                equalRevisionCount++;
            }

            current = second.Note;
        }

        _output.WriteLine($"Probe K={pairCount}: equalUpdatedAtCount={equalUpdatedAtCount}, equalRevisionCount={equalRevisionCount}");
        Assert.Equal(0, equalRevisionCount);
    }

    [Fact]
    public async Task Of_ProducesIdenticalTokenForV4AndV5Rows()
    {
        var connections = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _directory, pooling: false);
        await new NoteSchemaInitializer(connections).InitializeAsync();
        var repository = new NoteRepository(connections);

        var timestamp = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Local);
        var note = new Note(Guid.NewGuid(), "Revision parity #v5", timestamp, timestamp)
        {
            RelatedTicker = "7203.T",
            CatalystDate = new DateTime(2026, 12, 20),
            ChartAnchorDate = timestamp,
            ChartTimeframe = TimeFrame.D1,
            IsPinned = true,
        };

        await repository.CreateAsync(note);
        var reloaded = (await repository.GetByIdAsync(note.Id))!;

        Assert.Equal(NoteRevision.Of(note), NoteRevision.Of(reloaded));
    }
}

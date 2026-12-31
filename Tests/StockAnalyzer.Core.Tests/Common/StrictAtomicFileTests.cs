#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using Xunit;

namespace StockAnalyzer.Core.Tests.Common;

/// <summary>M01 acceptance T-AT-01..T-AT-04: delay schedule, cancellation and temp ownership, backup/degraded outcomes, corrupt-copy idempotence.</summary>
public sealed class StrictAtomicFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_strict_atomic_" + Guid.NewGuid().ToString("N"));
    private string Target => Path.Combine(_directory, "bundles.signals.json");
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("[{\"Name\":\"new\"}]");

    public StrictAtomicFileTests() => Directory.CreateDirectory(_directory);
    public void Dispose() { try { Directory.Delete(_directory, recursive: true); } catch (IOException) { } }

    private static IOException Lock(int hresult = unchecked((int)0x80070020)) => new("locked", hresult);

    private string[] Temps() => Directory.GetFiles(_directory, "*" + AtomicJsonFile.TemporarySuffix);

    private sealed class Waits
    {
        public readonly List<TimeSpan> Requested = new();
        public Task Delay(TimeSpan wait, CancellationToken ct) { Requested.Add(wait); return Task.CompletedTask; }
    }

    // ---- T-AT-01
    [Theory]
    [InlineData(0.8, new[] { 16, 32, 64, 128 })]
    [InlineData(1.0, new[] { 20, 40, 80, 160 })]
    [InlineData(1.2, new[] { 24, 48, 96, 192 })]
    public void DelayScheduleMatchesD10Extrema(double factor, int[] expected)
    {
        Assert.Equal(expected, Enumerable.Range(1, 4).Select(k => StrictAtomicFile.DelayMilliseconds(k, factor)).ToArray());
        Assert.InRange(expected.Sum(), 240, 360);
    }

    [Fact]
    public void DelayRoundsTiesAwayFromZeroAndClampsJitter()
    {
        Assert.Equal(23, StrictAtomicFile.DelayMilliseconds(1, 1.125));   // exactly 22.5 -> 23 (banker's rounding would give 22)
        Assert.Equal(16, StrictAtomicFile.DelayMilliseconds(1, 0.1));
        Assert.Equal(24, StrictAtomicFile.DelayMilliseconds(1, 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => StrictAtomicFile.DelayMilliseconds(5, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => StrictAtomicFile.DelayMilliseconds(0, 1.0));
    }

    [Fact]
    public async Task FiveFailedAttemptsWaitFourTimesAndNeverAfterTheLastAttempt()
    {
        File.WriteAllText(Target, "[]");
        var waits = new Waits();
        int calls = 0;
        var options = new StrictWriteOptions { JitterFactor = () => 1.0, DelayAsync = waits.Delay, ReplaceFile = (_, _, _) => { calls++; throw Lock(); } };

        var ex = await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options));

        Assert.Equal(StrictWriteFailure.LockedAfterRetries, ex.Failure);
        Assert.Equal(5, calls);
        Assert.Equal(5, ex.Attempts);
        Assert.Equal(new[] { 20.0, 40, 80, 160 }, waits.Requested.Select(w => w.TotalMilliseconds).ToArray());
        Assert.Equal("[]", File.ReadAllText(Target));
        Assert.Empty(Temps());
    }

    [Theory]
    [InlineData(0x80070020)]
    [InlineData(0x80070021)]
    public async Task ASharingOrLockViolationIsRetriedUntilTheCommitSucceeds(uint code)
    {
        File.WriteAllText(Target, "[]");
        var waits = new Waits();
        int calls = 0;
        var options = new StrictWriteOptions
        {
            JitterFactor = () => 1.0,
            DelayAsync = waits.Delay,
            ReplaceFile = (source, destination, backup) => { if (++calls < 3) throw Lock(unchecked((int)code)); File.Replace(source, destination, backup); },
        };

        var result = await StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options);

        Assert.Equal(new StrictWriteResult(StrictWriteOutcome.Published, 3), result);
        Assert.Equal(2, waits.Requested.Count);
        Assert.Equal(Payload, File.ReadAllBytes(Target));
        Assert.Empty(Temps());
    }

    [Theory]
    [MemberData(nameof(NonRetriedErrors))]
    public async Task OtherFailuresAreNotRetried(Exception error, StrictWriteFailure expected)
    {
        File.WriteAllText(Target, "[]");
        var waits = new Waits();
        int calls = 0;
        var options = new StrictWriteOptions { DelayAsync = waits.Delay, ReplaceFile = (_, _, _) => { calls++; throw error; } };

        var ex = await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options));

        Assert.Equal(expected, ex.Failure);
        Assert.Equal(1, calls);
        Assert.Empty(waits.Requested);
        Assert.Empty(Temps());
    }

    public static IEnumerable<object[]> NonRetriedErrors()
    {
        yield return new object[] { new UnauthorizedAccessException("denied"), StrictWriteFailure.AccessDenied };
        yield return new object[] { new IOException("disk full", unchecked((int)0x80070070)), StrictWriteFailure.Io };
        yield return new object[] { new DirectoryNotFoundException("parent"), StrictWriteFailure.Io };
        yield return new object[] { new IOException("sharing, legacy access denied code", unchecked((int)0x80070005)), StrictWriteFailure.Io };
        yield return new object[] { new PlatformNotSupportedException("replace"), StrictWriteFailure.Io };
    }

    [Fact]
    public async Task ARemainingDeadlineNoGreaterThanTheNextWaitRefusesTheWait()
    {
        File.WriteAllText(Target, "[]");
        var waits = new Waits();
        var options = new StrictWriteOptions
        {
            JitterFactor = () => 1.0,
            DelayAsync = waits.Delay,
            Deadline = TimeSpan.FromMilliseconds(20),   // remaining 20 ms is not greater than the first 20 ms wait
            ReplaceFile = (_, _, _) => throw Lock(),
        };

        var ex = await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options));

        Assert.Equal(StrictWriteFailure.LockedAfterRetries, ex.Failure);
        Assert.Equal(1, ex.Attempts);
        Assert.Empty(waits.Requested);
    }

    // ---- T-AT-02
    [Fact]
    public async Task CancellationBeforeTheCommitPropagatesAndLeavesNoOwnedTempAndNoChange()
    {
        File.WriteAllText(Target, "[]");
        using var cts = new CancellationTokenSource();
        var options = new StrictWriteOptions { JitterFactor = () => 1.0, DelayAsync = (_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }, ReplaceFile = (_, _, _) => throw Lock() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options, cts.Token));

        Assert.Equal("[]", File.ReadAllText(Target));
        Assert.Empty(Temps());
    }

    [Fact]
    public async Task AnAlreadyCancelledTokenStopsBeforeAnyFileIsCreated()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, ct: cts.Token));

        Assert.False(File.Exists(Target));
        Assert.Empty(Temps());
    }

    [Fact]
    public async Task ACommitThatSucceededIsReportedPublishedEvenIfTheTokenIsCancelledMeanwhile()
    {
        File.WriteAllText(Target, "[]");
        using var cts = new CancellationTokenSource();
        var options = new StrictWriteOptions { ReplaceFile = (source, destination, backup) => { File.Replace(source, destination, backup); cts.Cancel(); } };

        var result = await StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options, cts.Token);

        Assert.Equal(StrictWriteOutcome.Published, result.Outcome);
        Assert.Equal(Payload, File.ReadAllBytes(Target));
    }

    [Fact]
    public async Task OnlyTheTempFileOwnedByTheCallIsDeleted()
    {
        File.WriteAllText(Target, "[]");
        string foreign = Path.Combine(_directory, "bundles.signals.json." + Guid.NewGuid().ToString("N") + AtomicJsonFile.TemporarySuffix);
        File.WriteAllText(foreign, "someone else's staging file");
        var options = new StrictWriteOptions { ReplaceFile = (_, _, _) => throw new IOException("boom") };

        await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options));

        Assert.Equal(new[] { foreign }, Temps());
    }

    [Fact]
    public async Task ATempFileThatCannotBeCreatedFailsWithoutDeletingTheForeignFile()
    {
        // The parent path is a file: staging cannot start, nothing is owned, nothing is deleted.
        string blocker = Path.Combine(_directory, "blocker");
        File.WriteAllText(blocker, "x");
        var ex = await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Path.Combine(blocker, "a.signals.json"), Payload));
        Assert.Equal(StrictWriteFailure.Io, ex.Failure);
        Assert.Equal("x", File.ReadAllText(blocker));
    }

    [Fact]
    public async Task AnAmbiguousCommitIsVerifiedAndNeverReplayed()
    {
        File.WriteAllText(Target, "[]");
        int calls = 0;
        // The call "fails" after the replacement really happened: the verification proves publication, no second commit.
        var published = new StrictWriteOptions { ReplaceFile = (s, d, b) => { calls++; File.Replace(s, d, b); throw new IOException("lost reply"); } };
        var result = await StrictAtomicFile.WriteAllBytesAsync(Target, Payload, published);
        Assert.Equal(StrictWriteOutcome.PublishedAfterVerification, result.Outcome);
        Assert.Equal(1, calls);

        // The temp file is gone but the target does not hold the new bytes: ambiguous, not retried even for a lock code.
        calls = 0;
        var lost = new StrictWriteOptions { ReplaceFile = (s, d, b) => { calls++; File.Delete(s); File.WriteAllText(d, "[1]"); throw Lock(); } };
        var ex = await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Encoding.UTF8.GetBytes("[2]"), lost));
        Assert.Equal(StrictWriteFailure.AmbiguousCommit, ex.Failure);
        Assert.Equal(1, calls);
    }

    // ---- T-AT-03
    [Fact]
    public async Task NoBackupIsDefaultAndARequiredBackupKeepsThePreviousFile()
    {
        File.WriteAllText(Target, "[\"old\"]");
        await StrictAtomicFile.WriteAllBytesAsync(Target, Payload);
        Assert.False(File.Exists(Target + AtomicJsonFile.BackupSuffix));

        File.WriteAllText(Target, "[\"old\"]");
        await StrictAtomicFile.WriteAllBytesAsync(Target, Payload, new StrictWriteOptions { RequireBackup = true });
        Assert.Equal("[\"old\"]", File.ReadAllText(Target + AtomicJsonFile.BackupSuffix));
        Assert.Equal(Payload, File.ReadAllBytes(Target));
    }

    [Fact]
    public async Task ARequiredBackupNeverFallsBackToAMove()
    {
        File.WriteAllText(Target, "[\"old\"]");
        int moves = 0;
        var options = new StrictWriteOptions
        {
            RequireBackup = true,
            AllowDegradedReplace = true,
            ReplaceFile = (_, _, _) => throw new PlatformNotSupportedException("replace"),
            MoveFile = (_, _, _) => moves++,
        };

        var ex = await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options));

        Assert.Equal(0, moves);
        Assert.Equal(StrictWriteFailure.Io, ex.Failure);
        Assert.Equal("[\"old\"]", File.ReadAllText(Target));
    }

    [Fact]
    public async Task UnsupportedReplaceFailsClosedUnlessDegradedModeIsAllowedWithoutBackup()
    {
        File.WriteAllText(Target, "[\"old\"]");
        var closed = new StrictWriteOptions { ReplaceFile = (_, _, _) => throw new PlatformNotSupportedException("replace") };
        await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, closed));
        Assert.Equal("[\"old\"]", File.ReadAllText(Target));

        var degraded = new StrictWriteOptions { AllowDegradedReplace = true, ReplaceFile = (_, _, _) => throw new PlatformNotSupportedException("replace") };
        var result = await StrictAtomicFile.WriteAllBytesAsync(Target, Payload, degraded);
        Assert.Equal(StrictWriteOutcome.PublishedDegraded, result.Outcome);
        Assert.Equal(Payload, File.ReadAllBytes(Target));
        Assert.Empty(Temps());
    }

    [Fact]
    public async Task AMissingTargetIsInitialisedWithANoOverwriteMove()
    {
        var result = await StrictAtomicFile.WriteAllBytesAsync(Path.Combine(_directory, "sub", "new.signals.json"), Payload);
        Assert.Equal(StrictWriteOutcome.Published, result.Outcome);
        Assert.Equal(Payload, File.ReadAllBytes(Path.Combine(_directory, "sub", "new.signals.json")));

        // A file that appears between the check and the move is never overwritten.
        string raced = Path.Combine(_directory, "raced.signals.json");
        var options = new StrictWriteOptions { MoveFile = (from, to, overwrite) => { File.WriteAllText(to, "[\"other\"]"); File.Move(from, to, overwrite); } };
        await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(raced, Payload, options));
        Assert.Equal("[\"other\"]", File.ReadAllText(raced));
        Assert.Empty(Temps());
    }

    // ---- T-AT-04
    [Theory]
    [InlineData(new byte[0], StrictTargetState.Empty)]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF }, StrictTargetState.BomOnly)]
    [InlineData(new byte[] { 0x20, 0x0D, 0x0A, 0x09 }, StrictTargetState.Whitespace)]
    [InlineData(new byte[] { (byte)'n', (byte)'u', (byte)'l', (byte)'l' }, StrictTargetState.JsonNull)]
    [InlineData(new byte[] { (byte)'[', (byte)'{', (byte)'"', (byte)'N' }, StrictTargetState.Truncated)]
    public async Task ADamagedTargetBlocksTheOverwriteAndIsPreservedOnceNoMatterHowOftenItIsRetried(byte[] damaged, StrictTargetState expected)
    {
        File.WriteAllBytes(Target, damaged);

        for (int i = 0; i < 3; i++)
        {
            var ex = await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload));
            Assert.Equal(StrictWriteFailure.TargetUnreadable, ex.Failure);
            Assert.Equal(expected, ex.TargetState);
        }

        Assert.Equal(damaged, File.ReadAllBytes(Target));
        Assert.Empty(Temps());
        Assert.Single(Directory.GetFiles(_directory, "bundles.signals.json.corrupt.*"));
    }

    [Fact]
    public void InspectClassifiesValidAndMissingTargets()
    {
        Assert.Equal(StrictTargetState.Missing, StrictAtomicFile.InspectTarget(Target));
        File.WriteAllBytes(Target, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("[]")).ToArray());
        Assert.Equal(StrictTargetState.Valid, StrictAtomicFile.InspectTarget(Target));
    }

    [Fact]
    public async Task TheFailureMessageCarriesNeitherPathNorInnerText()
    {
        File.WriteAllText(Target, "[]");
        var options = new StrictWriteOptions { ReplaceFile = (_, _, _) => throw new IOException("secret " + Target) };
        var ex = await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(Target, Payload, options));
        Assert.DoesNotContain(_directory, ex.Message);
        Assert.DoesNotContain("secret", ex.Message);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Services.Notes;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services.Notes;

[Collection("ChildProcess")]
[Trait(StockAnalyzer.TestSupport.TestTraits.CategoryKey, StockAnalyzer.TestSupport.TestTraits.Slow)]
public sealed class NoteMigrationSafetyTests
{
    private readonly ITestOutputHelper _output;
    public NoteMigrationSafetyTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task ProviderSnapshot_IncludesWalCommit_AndReleasesBothWindowsHandles()
    {
        using var fixture = new Fixture();
        using var source = await fixture.SeedAsync();
        await ExecuteAsync(source, "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA wal_autocheckpoint=0;");
        using var reader = await fixture.Manager.OpenConnectionAsync();
        using var pinned = reader.BeginTransaction(deferred: true);
        Assert.Equal(1L, await ScalarAsync(reader, "SELECT COUNT(*) FROM Notes;", pinned));
        await ExecuteAsync(source, "INSERT INTO Notes SELECT 'wal-row', 'wal-value', CreatedAt, UpdatedAt, NULL, NULL, NULL, '[]', '[]', '[]', 0, 0, NULL, NULL, NULL FROM Notes LIMIT 1;");
        Assert.True(new FileInfo(fixture.Manager.DatabasePath + "-wal").Length > 0);
        string temp = Path.Combine(fixture.Root, "provider.bak.tmp");
        using (var destination = Open(temp, SqliteOpenMode.ReadWriteCreate))
        {
            source.BackupDatabase(destination);
            await ExecuteAsync(destination, "PRAGMA journal_mode=DELETE;");
        }
        using (var verifier = Open(temp, SqliteOpenMode.ReadOnly))
        {
            Assert.Equal("ok", await ScalarAsync(verifier, "PRAGMA quick_check;"));
            Assert.Equal(4L, await ScalarAsync(verifier, "PRAGMA user_version;"));
            Assert.Equal("wal-value", await ScalarAsync(verifier, "SELECT Body FROM Notes WHERE Id='wal-row';"));
            Assert.Equal(2L, await ScalarAsync(verifier, "SELECT COUNT(*) FROM Notes;"));
        }
        File.Move(temp, temp + ".published", overwrite: false);
        using (new FileStream(temp + ".published", FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        File.Delete(temp + ".published");
        Assert.False(File.Exists(temp + "-wal"));
        Assert.False(File.Exists(temp + "-shm"));
        _output.WriteLine($"Provider={typeof(SqliteConnection).Assembly.GetName().Version}; native={await ScalarAsync(source, "SELECT sqlite_version();")}; exact WAL row/count/version/quick_check and move/delete PASS");
    }

    [Fact]
    public async Task MigrationFailure_DoesNotExposePrivateProviderMessage()
    {
        using var fixture = new Fixture();
        using (var source = await fixture.SeedAsync())
            await ExecuteAsync(source, "UPDATE Notes SET CreatedAt='C:\\private-sentinel\\private-note-marker';");
        var logger = new CaptureLogger();
        var state = new NoteSchemaState();
        var exception = await Record.ExceptionAsync(() => new NoteSchemaInitializer(fixture.Manager, logger, state).InitializeAsync());
        Assert.NotNull(exception);
        Assert.DoesNotContain("private-sentinel", exception.ToString() + state.DegradedReason + string.Join("\n", logger.Messages));
        Assert.Single(Directory.GetFiles(fixture.Root, "notes.db.v4.*.bak"));
    }

    [Fact]
    public async Task MigrationSnapshot_PreservesWalOnlyRowsAttachmentsJournal_AndStandaloneHandles()
    {
        using var fixture = new Fixture();
        using var writer = await fixture.SeedAsync();
        await ExecuteAsync(writer, "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA wal_autocheckpoint=0;");
        using var reader = await fixture.Manager.OpenConnectionAsync();
        using var pinned = reader.BeginTransaction(deferred: true);
        Assert.Equal(1L, await ScalarAsync(reader, "SELECT COUNT(*) FROM Notes;", pinned));
        await ExecuteAsync(writer, "UPDATE Notes SET Body='wal-only-value', AttachmentIdsJson='[\"attachment\"]';");
        var initializer = new NoteSchemaInitializer(fixture.Manager) { PostCommitVacuumOverride = (_, _) => Task.CompletedTask };
        await initializer.InitializeAsync();
        string backup = Assert.Single(Directory.GetFiles(fixture.Root, "notes.db.v4.*.bak"));
        using (var snapshot = Open(backup, SqliteOpenMode.ReadOnly))
        {
            Assert.Equal("ok", await ScalarAsync(snapshot, "PRAGMA quick_check;"));
            Assert.Equal(4L, await ScalarAsync(snapshot, "PRAGMA user_version;"));
            Assert.Equal("wal-only-value", await ScalarAsync(snapshot, "SELECT Body FROM Notes;"));
            Assert.Equal("[\"attachment\"]", await ScalarAsync(snapshot, "SELECT AttachmentIdsJson FROM Notes;"));
            Assert.Equal("stored|original|image/png|1|1|1", await ScalarAsync(snapshot, "SELECT StoredFileName||'|'||OriginalFileName||'|'||MimeType||'|'||Width||'|'||Height||'|'||FileSizeBytes FROM Attachments;"));
            Assert.Equal("1|seed|create|synthetic|0", await ScalarAsync(snapshot, "SELECT Seq||'|'||NoteId||'|'||Operation||'|'||ClientName||'|'||IsApplied FROM NoteExternalChanges;"));
        }
        Assert.Equal(5L, await ScalarAsync(writer, "PRAGMA user_version;"));
        Assert.Equal("wal-only-value", await ScalarAsync(writer, "SELECT Body FROM Notes;"));
        Assert.Equal("stored", await ScalarAsync(writer, "SELECT StoredFileName FROM Attachments;"));
        Assert.Equal("create", await ScalarAsync(writer, "SELECT Operation FROM NoteExternalChanges;"));
        using (new FileStream(backup, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.bak.tmp*"));
        Assert.False(File.Exists(backup + "-wal"));
        Assert.False(File.Exists(backup + "-shm"));
        _output.WriteLine("Real initializer snapshot exact WAL-only body/attachment/journal equality; source v5, backup v4; standalone handle PASS.");
    }

    [Theory]
    [InlineData("BeforeBackup", "IO")]
    [InlineData("Backup", "Busy")]
    [InlineData("BeforeBackupVerification", "AccessDenied")]
    [InlineData("BeforeBackupPublish", "IO")]
    [InlineData("BeforeCommit", "InvalidData")]
    public async Task InjectedFailure_PreservesSchemaAndSafePrimaryMetadata(string stage, string category)
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var logger = new CaptureLogger();
        var schema = new NoteSchemaState();
        var id = Guid.NewGuid();
        var initializer = new NoteSchemaInitializer(fixture.Manager, logger, schema)
        {
            MigrationAttemptIdFactory = () => id,
            MigrationCheckpointAsync = (at, _, _) => at == stage ? throw Failure(category, fixture.Root) : Task.CompletedTask
        };
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Contains("stage=" + stage, error.Message);
        Assert.Contains("category=" + category, error.Message);
        Assert.Contains("source=4; target=5", error.Message);
        Assert.Contains("attempt=" + id.ToString("N"), error.Message);
        Assert.Contains("backup=notes.db.v4." + id.ToString("N") + ".bak", error.Message);
        Assert.Null(error.InnerException);
        string emitted = error + schema.DegradedReason + string.Join("\n", logger.Messages);
        Assert.DoesNotContain(fixture.Root, emitted);
        Assert.DoesNotContain("private-note-marker", emitted);
        Assert.DoesNotContain("Data Source=", emitted);
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(4L, await ScalarAsync(live, "PRAGMA user_version;"));
        Assert.Equal(0L, await ScalarAsync(live, "SELECT COUNT(*) FROM pragma_table_info('Notes') WHERE name='NormalizedBody';"));
        Assert.Equal("seed-value", await ScalarAsync(live, "SELECT Body FROM Notes;"));
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.bak.tmp*"));
        Assert.Equal(stage == "BeforeCommit" ? 1 : 0, Directory.GetFiles(fixture.Root, "*.bak").Length);
        _output.WriteLine($"Injected {stage}/{category}: exact v4/no-DDL/data/safe metadata PASS.");
    }

    [Theory]
    [InlineData("BeforeBackup")]
    [InlineData("Backup")]
    [InlineData("BeforeBackupVerification")]
    [InlineData("BeforeMigration")]
    [InlineData("BeforeCommit")]
    public async Task Cancellation_RetainsPublishedBackupAndRollsBack(string stage)
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        using var cancel = new CancellationTokenSource();
        var initializer = new NoteSchemaInitializer(fixture.Manager)
        {
            MigrationCheckpointAsync = (at, _, _) => { if (at == stage) cancel.Cancel(); return Task.CompletedTask; }
        };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initializer.InitializeAsync(cancel.Token));
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Null(error.InnerException);
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(4L, await ScalarAsync(live, "PRAGMA user_version;"));
        Assert.Equal(0L, await ScalarAsync(live, "SELECT COUNT(*) FROM pragma_table_info('Notes') WHERE name='NormalizedBody';"));
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.bak.tmp*"));
        Assert.Equal(stage is "BeforeMigration" or "BeforeCommit" ? 1 : 0, Directory.GetFiles(fixture.Root, "*.bak").Length);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("missing-table")]
    [InlineData("corrupt")]
    public async Task InvalidSnapshot_IsRejectedBeforeAnyMigration(string damage)
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var initializer = new NoteSchemaInitializer(fixture.Manager)
        {
            MigrationCheckpointAsync = async (at, _, _) =>
            {
                if (at != "BeforeBackupVerification") return;
                string temp = Assert.Single(Directory.GetFiles(fixture.Root, "*.bak.tmp"));
                // Opening exclusively proves the backup destination's Windows handle is already released.
                using (new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                if (damage == "corrupt") File.WriteAllText(temp, "synthetic invalid SQLite");
                else
                {
                    using var snapshot = Open(temp, SqliteOpenMode.ReadWrite);
                    await ExecuteAsync(snapshot, damage == "version" ? "PRAGMA user_version=3;" : "DROP TABLE Attachments;");
                }
            }
        };
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.bak*"));
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(4L, await ScalarAsync(live, "PRAGMA user_version;"));
        Assert.Equal(0L, await ScalarAsync(live, "SELECT COUNT(*) FROM pragma_table_info('Notes') WHERE name='NormalizedBody';"));
    }

    [Theory]
    [InlineData(".bak")]
    [InlineData(".bak.tmp")]
    [InlineData(".bak.tmp-wal")]
    public async Task Collision_NeverOverwritesOrDeletesOtherArtifacts(string suffix)
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var id = Guid.NewGuid();
        string prior = Path.Combine(fixture.Root, "notes.db.v4." + id.ToString("N") + suffix);
        File.WriteAllText(prior, "other-attempt-evidence");
        string legacy = fixture.Manager.DatabasePath + ".v4.bak";
        File.WriteAllText(legacy, "legacy-evidence");
        var initializer = new NoteSchemaInitializer(fixture.Manager) { MigrationAttemptIdFactory = () => id };
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Equal("other-attempt-evidence", File.ReadAllText(prior));
        Assert.Equal("legacy-evidence", File.ReadAllText(legacy));
        Assert.Equal(2, Directory.GetFiles(fixture.Root, "*.bak*").Length);
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(4L, await ScalarAsync(live, "PRAGMA user_version;"));
    }

    [Fact]
    public async Task RepeatedFailedMigrations_PreserveEveryPublishedSnapshotAndFirstReason()
    {
        using var fixture = new Fixture();
        using (var source = await fixture.SeedAsync()) await ExecuteAsync(source, "UPDATE Notes SET CreatedAt='invalid';");
        var schema = new NoteSchemaState();
        schema.MarkDegradedReadOnly("first-known-reason");
        var initializer = new NoteSchemaInitializer(fixture.Manager, schemaState: schema);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        string first = Assert.Single(Directory.GetFiles(fixture.Root, "*.bak"));
        byte[] bytes = File.ReadAllBytes(first);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Equal(2, Directory.GetFiles(fixture.Root, "*.bak").Length);
        Assert.Equal(bytes, File.ReadAllBytes(first));
        Assert.Equal("first-known-reason", schema.DegradedReason);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task VersionChangedAfterBackup_DoesNotApplyStaleMigration(int changed)
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var initializer = new NoteSchemaInitializer(fixture.Manager)
        {
            PostCommitVacuumOverride = (_, _) => Task.CompletedTask,
            MigrationCheckpointAsync = async (at, source, _) =>
            {
                if (at == "BeforeMigration") await ExecuteAsync(source, "PRAGMA user_version=" + changed + ";");
            }
        };
        if (changed == 5) await initializer.InitializeAsync();
        else if (changed == 6) await Assert.ThrowsAsync<NoteSchemaUnsupportedException>(() => initializer.InitializeAsync());
        else await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal((long)changed, await ScalarAsync(live, "PRAGMA user_version;"));
        Assert.Equal(0L, await ScalarAsync(live, "SELECT COUNT(*) FROM pragma_table_info('Notes') WHERE name='NormalizedBody';"));
        Assert.Single(Directory.GetFiles(fixture.Root, "*.bak"));
    }

    [Theory]
    [InlineData("BeforeBackup", 3)]
    [InlineData("BeforeBackup", 5)]
    [InlineData("BeforeBackup", 6)]
    [InlineData("Backup", 3)]
    [InlineData("Backup", 5)]
    [InlineData("Backup", 6)]
    public async Task VersionChangedBeforeSnapshot_IsClassifiedUnderImmediateTransaction(string boundary, int changed)
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var state = new NoteSchemaState();
        bool reachedRecheck = false;
        var initializer = new NoteSchemaInitializer(fixture.Manager, schemaState: state)
        {
            PostCommitVacuumOverride = (_, _) => Task.CompletedTask,
            MigrationCheckpointAsync = async (at, _, _) =>
            {
                if (at == boundary)
                {
                    // A separate unpooled connection commits before the real BackupDatabase call.
                    using var writer = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadWrite);
                    await ExecuteAsync(writer, changed == 3 ? "DROP TABLE NoteExternalChanges; PRAGMA user_version=3;" : $"PRAGMA user_version={changed};");
                }
                reachedRecheck |= at == "BeforeMigration";
            }
        };
        if (changed == 5)
        {
            await initializer.InitializeAsync();
            Assert.False(state.IsDegradedReadOnly);
        }
        else if (changed == 6)
        {
            var error = await Assert.ThrowsAsync<NoteSchemaUnsupportedException>(() => initializer.InitializeAsync());
            Assert.Equal(6L, error.DetectedVersion);
            Assert.True(state.IsDegradedReadOnly);
        }
        else
        {
            var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
            Assert.Contains("stage=RecheckVersion; category=Validation", error.Message);
            Assert.True(state.IsDegradedReadOnly);
        }
        Assert.True(reachedRecheck);
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.bak*"));
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal((long)changed, await ScalarAsync(live, "PRAGMA user_version;"));
        Assert.Equal(0L, await ScalarAsync(live, "SELECT COUNT(*) FROM pragma_table_info('Notes') WHERE name='NormalizedBody';"));
        Assert.Equal("seed-value", await ScalarAsync(live, "SELECT Body FROM Notes;"));
        _output.WriteLine($"{boundary}: source v4, valid snapshot/live version {changed} classified; no backup published or migration DDL.");
    }

    [Fact]
    public async Task CorruptSnapshot_DoesNotBecomeSuccessEvenWhenLiveVersionAlreadyAdvanced()
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var state = new NoteSchemaState();
        bool reachedMigration = false;
        var initializer = new NoteSchemaInitializer(fixture.Manager, schemaState: state)
        {
            MigrationCheckpointAsync = async (at, _, _) =>
            {
                if (at == "Backup")
                {
                    using var writer = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadWrite);
                    await ExecuteAsync(writer, "PRAGMA user_version=5;");
                }
                if (at == "BeforeBackupVerification") File.WriteAllText(Assert.Single(Directory.GetFiles(fixture.Root, "*.bak.tmp")), "synthetic bad SQLite file");
                reachedMigration |= at == "BeforeMigration";
            }
        };
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Contains("stage=BackupVerification", error.Message);
        Assert.False(reachedMigration);
        Assert.True(state.IsDegradedReadOnly);
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.bak*"));
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(5L, await ScalarAsync(live, "PRAGMA user_version;"));
        Assert.Equal("seed-value", await ScalarAsync(live, "SELECT Body FROM Notes;"));
    }

    [Theory]
    [InlineData("-wal", false)]
    [InlineData("-shm", false)]
    [InlineData("-journal", false)]
    [InlineData("-wal", true)]
    [InlineData("-shm", true)]
    [InlineData("-journal", true)]
    public async Task FinalSnapshotCompanionCollision_PreservesExistingArtifact(string suffix, bool beforePublish)
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var id = Guid.NewGuid();
        string companion = Path.Combine(fixture.Root, "notes.db.v4." + id.ToString("N") + ".bak" + suffix);
        if (!beforePublish) File.WriteAllText(companion, "unowned-final-companion");
        var initializer = new NoteSchemaInitializer(fixture.Manager)
        {
            MigrationAttemptIdFactory = () => id,
            MigrationCheckpointAsync = (at, _, _) =>
            {
                if (beforePublish && at == "BeforeBackupPublish") File.WriteAllText(companion, "unowned-final-companion");
                return Task.CompletedTask;
            }
        };
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Contains((beforePublish ? "stage=BeforeBackupPublish" : "stage=BeforeBackup") + "; category=IO", error.Message);
        Assert.Equal("unowned-final-companion", File.ReadAllText(companion));
        Assert.Equal(companion, Assert.Single(Directory.GetFiles(fixture.Root, "*.bak*")));
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(4L, await ScalarAsync(live, "PRAGMA user_version;"));
        Assert.Equal(0L, await ScalarAsync(live, "SELECT COUNT(*) FROM pragma_table_info('Notes') WHERE name='NormalizedBody';"));
    }

    [Fact]
    public async Task ThrowingMigrationLogger_CannotReplacePrimaryOrPreventLaterInitialization()
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var state = new NoteSchemaState();
        var calls = new List<string>();
        var log = new CaptureLogger(throwOnLog: true);
        var initializer = new NoteSchemaInitializer(fixture.Manager, log, state)
        {
            MigrationCheckpointAsync = (at, _, _) => at == "BeforeCommit" ? throw Failure("InvalidData", fixture.Root) : Task.CompletedTask,
            MigrationCleanupCompleted = at =>
            {
                calls.Add(at);
                if (at is "Rollback" or "TransactionDispose" or "ConnectionClose") throw Failure("IO", fixture.Root);
            }
        };
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Contains("stage=BeforeCommit; category=InvalidData", error.Message);
        Assert.Equal(error.Message, state.DegradedReason);
        Assert.Null(error.InnerException);
        Assert.Contains("Rollback", calls);
        Assert.Contains("TransactionDispose", calls);
        Assert.Contains("ConnectionClose", calls);
        Assert.Contains("ConnectionDispose", calls);
        Assert.Equal(3, log.Messages.Count(m => m.Contains("cleanup:")));
        Assert.Contains(log.Messages, m => m.Contains("stage=BeforeCommit; category=InvalidData"));
        Assert.DoesNotContain("private-note-marker", error + string.Join("\n", log.Messages));
        using (var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly))
            Assert.Equal(4L, await ScalarAsync(live, "PRAGMA user_version;"));
        await new NoteSchemaInitializer(fixture.Manager, log).InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, Directory.GetFiles(fixture.Root, "*.bak").Length);
        using var final = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(5L, await ScalarAsync(final, "PRAGMA user_version;"));
        _output.WriteLine("Throwing migration logger: original stage/category retained; all cleanup attempted and a subsequent initializer reached v5.");
    }

    [Fact]
    public async Task RollbackAndCloseErrors_DoNotReplacePrimaryOrLaterOtherProcessCommit()
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var log = new CaptureLogger();
        var state = new NoteSchemaState();
        var calls = new List<string>();
        var initializer = new NoteSchemaInitializer(fixture.Manager, log, state)
        {
            MigrationCheckpointAsync = (at, _, _) => at == "BeforeCommit" ? throw Failure("InvalidData", fixture.Root) : Task.CompletedTask,
            MigrationCleanupCompleted = stage =>
            {
                calls.Add(stage);
                if (stage == "Rollback") RunOtherProcessCommit(fixture.Manager.DatabasePath);
                if (stage is "Rollback" or "TransactionDispose" or "ConnectionClose") throw Failure("IO", fixture.Root);
            }
        };
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Contains("stage=BeforeCommit; category=InvalidData", error.Message);
        Assert.Equal(error.Message, state.DegradedReason);
        Assert.Contains("Rollback", calls);
        Assert.Contains("TransactionDispose", calls);
        Assert.Contains("ConnectionClose", calls);
        Assert.Contains("ConnectionDispose", calls);
        Assert.Equal(3, log.Messages.Count(m => m.Contains("cleanup:")));
        Assert.DoesNotContain(fixture.Root, error + string.Join("\n", log.Messages));
        Assert.Single(Directory.GetFiles(fixture.Root, "*.bak"));
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(4L, await ScalarAsync(live, "PRAGMA user_version;"));
        Assert.Equal("later-process-value", await ScalarAsync(live, "SELECT Body FROM Notes WHERE Id='later-process';"));
        _output.WriteLine("Separate pwsh process committed after actual rollback; later row survives transaction dispose/connection close injected errors; original InvalidData retained.");
    }

    private static Exception Failure(string category, string path)
    {
        string secret = "Data Source=" + path + "; private-note-marker";
        return category switch
        {
            "IO" => new IOException(secret),
            "AccessDenied" => new UnauthorizedAccessException(secret),
            "Busy" => new SqliteException(secret, 5),
            _ => new FormatException(secret)
        };
    }

    [Fact]
    public async Task V1Snapshot_AndMigrationPreserveLogicalRows()
    {
        using var fixture = new Fixture();
        using (var source = await fixture.SeedAsync())
            await ExecuteAsync(source, "ALTER TABLE Notes DROP COLUMN QuotedNoteId; ALTER TABLE Notes DROP COLUMN ParentNoteId; ALTER TABLE Notes DROP COLUMN CatalystDate; DROP TABLE NoteExternalChanges; PRAGMA user_version=1;");
        await new NoteSchemaInitializer(fixture.Manager).InitializeAsync();
        using var snapshot = Open(Assert.Single(Directory.GetFiles(fixture.Root, "notes.db.v1.*.bak")), SqliteOpenMode.ReadOnly);
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(1L, await ScalarAsync(snapshot, "PRAGMA user_version;"));
        Assert.Equal(5L, await ScalarAsync(live, "PRAGMA user_version;"));
        foreach (string sql in new[] { "SELECT Id||'|'||Body||'|'||CreatedAt||'|'||UpdatedAt FROM Notes;", "SELECT Id||'|'||StoredFileName FROM Attachments;" })
            Assert.Equal(await ScalarAsync(snapshot, sql), await ScalarAsync(live, sql));
    }

    [Fact]
    public async Task RealBusyImmediateTransaction_PreservesSnapshotAndNoDdl()
    {
        using var fixture = new Fixture();
        using var source = await fixture.SeedAsync();
        using var writer = source.BeginTransaction(deferred: false);
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => new NoteSchemaInitializer(fixture.Manager).InitializeAsync());
        Assert.Contains("category=Busy", error.Message);
        Assert.Contains("stage=BeforeMigration", error.Message);
        Assert.Single(Directory.GetFiles(fixture.Root, "*.bak"));
        Assert.Equal(4L, await ScalarAsync(source, "PRAGMA user_version;", writer));
        Assert.Equal(0L, await ScalarAsync(source, "SELECT COUNT(*) FROM pragma_table_info('Notes') WHERE name='NormalizedBody';", writer));
    }

    [Fact]
    public async Task CleanupSharingViolation_RetainsOwnedArtifactAndPrimary()
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var logger = new CaptureLogger();
        FileStream? hold = null;
        try
        {
            var initializer = new NoteSchemaInitializer(fixture.Manager, logger)
            {
                MigrationCheckpointAsync = (at, _, _) =>
                {
                    if (at == "BeforeBackupPublish")
                    {
                        hold = new FileStream(Assert.Single(Directory.GetFiles(fixture.Root, "*.bak.tmp")), FileMode.Open, FileAccess.Read, FileShare.Read);
                        throw new FormatException("private-note-marker");
                    }
                    return Task.CompletedTask;
                }
            };
            var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
            Assert.Contains("stage=BeforeBackupPublish; category=InvalidData", error.Message);
            Assert.Single(Directory.GetFiles(fixture.Root, "*.bak.tmp"));
            Assert.Contains(logger.Messages, message => message.Contains("stage=UnpublishedCleanup; category=IO"));
            Assert.DoesNotContain("private-note-marker", error + string.Join("\n", logger.Messages));
        }
        finally { hold?.Dispose(); }
    }

    [Theory]
    [InlineData("DestinationClose")]
    [InlineData("VerifierDispose")]
    public async Task UncertainTemporaryClose_LeavesSnapshotUnpublished(string failingStage)
    {
        using var fixture = new Fixture();
        using (await fixture.SeedAsync()) { }
        var initializer = new NoteSchemaInitializer(fixture.Manager)
        {
            MigrationCleanupCompleted = stage => { if (stage == failingStage) throw new IOException("private-note-marker"); }
        };
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
        Assert.Contains("stage=" + failingStage, error.Message);
        Assert.Single(Directory.GetFiles(fixture.Root, "*.bak.tmp"));
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.bak"));
        using var live = Open(fixture.Manager.DatabasePath, SqliteOpenMode.ReadOnly);
        Assert.Equal(4L, await ScalarAsync(live, "PRAGMA user_version;"));
    }

    private static void RunOtherProcessCommit(string database)
    {
        string directory = AppContext.BaseDirectory.Replace("'", "''");
        string script = $$"""
            $ErrorActionPreference='Stop'
            $env:PATH='{{directory}}runtimes\win-x64\native;'+$env:PATH
            foreach($name in @('SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll','SQLitePCLRaw.batteries_v2.dll','Microsoft.Data.Sqlite.dll')) { Add-Type -Path ('{{directory}}'+$name) }
            [SQLitePCL.Batteries_V2]::Init()
            $c=[Microsoft.Data.Sqlite.SqliteConnection]::new('Data Source={{database.Replace("'", "''")}};Mode=ReadWrite;Pooling=False')
            try { $c.Open(); $q=$c.CreateCommand(); $q.CommandText="INSERT INTO Notes(Id,Body,CreatedAt,UpdatedAt) VALUES('later-process','later-process-value','2026-01-01T00:00:00Z','2026-01-01T00:00:00Z');"; [void]$q.ExecuteNonQuery(); $q.Dispose(); 'COMMIT_OK' } finally { $c.Dispose() }
            """;
        var start = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(20_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("Synthetic writer deadline"); }
        Assert.True(process.ExitCode == 0, "Isolated writer failed: " + errors.GetAwaiter().GetResult());
        Assert.Contains("COMMIT_OK", output.GetAwaiter().GetResult());
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private sealed class CaptureLogger(bool throwOnLog = false) : ILogger<NoteSchemaInitializer>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception) + exception);
            if (throwOnLog) throw new InvalidOperationException("private-note-marker in throwing log sink");
        }
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "StockAnalyzer_NDB01_" + Guid.NewGuid().ToString("N"));
        public NoteDatabaseConnectionManager Manager { get; }
        public Fixture() => Manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: Root, pooling: false, defaultTimeoutSeconds: 1);
        public async Task<SqliteConnection> SeedAsync()
        {
            var source = await Manager.OpenConnectionAsync();
            await ExecuteAsync(source, """
                CREATE TABLE Notes(Id TEXT PRIMARY KEY, Body TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL,
                    ChartAnchorDate TEXT, ChartTimeframe INTEGER, RelatedTicker TEXT, HashtagsJson TEXT NOT NULL DEFAULT '[]',
                    AttachmentIdsJson TEXT NOT NULL DEFAULT '[]', LinkUrlsJson TEXT NOT NULL DEFAULT '[]', IsPinned INTEGER NOT NULL DEFAULT 0,
                    IsDeleted INTEGER NOT NULL DEFAULT 0, QuotedNoteId TEXT, ParentNoteId TEXT, CatalystDate TEXT);
                CREATE TABLE Attachments(Id TEXT PRIMARY KEY, StoredFileName TEXT, OriginalFileName TEXT, MimeType TEXT, Width INTEGER, Height INTEGER, FileSizeBytes INTEGER, CreatedAt TEXT);
                CREATE TABLE NoteExternalChanges(Seq INTEGER PRIMARY KEY, NoteId TEXT, Operation TEXT, ClientName TEXT, ChangedAt TEXT, TickerBefore TEXT, TickerAfter TEXT, RowBeforeJson TEXT, IsApplied INTEGER);
                INSERT INTO Notes(Id,Body,CreatedAt,UpdatedAt) VALUES('seed','seed-value','2026-01-01T00:00:00Z','2026-01-01T00:00:00Z');
                INSERT INTO Attachments VALUES('attachment','stored','original','image/png',1,1,1,'2026-01-01T00:00:00Z');
                INSERT INTO NoteExternalChanges VALUES(1,'seed','create','synthetic','2026-01-01T00:00:00Z',NULL,NULL,NULL,0);
                PRAGMA user_version=4;
                """);
            return source;
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}

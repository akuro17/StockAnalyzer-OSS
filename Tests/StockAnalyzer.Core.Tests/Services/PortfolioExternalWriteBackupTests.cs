using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class PortfolioExternalWriteBackupTests : IDisposable
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, 123, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_portfolio_backup_" + Guid.NewGuid().ToString("N"));
    private readonly DuckDBConnectionManager _dbManager = new();
    private string PortfolioDir => Path.Combine(_root, "Portfolios");
    private string CustomPath => Path.Combine(_root, "portfolio.json");
    private string BackupsDir => Path.Combine(_root, PortfolioBackupManager.BackupsFolderName);

    public PortfolioExternalWriteBackupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        _dbManager.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private sealed class StubMarketDataSource : IReadOnlyMarketDataSource
    {
        public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "AAPL", "MSFT" });
        public Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<TickerMetadata?>(null);
        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<DateTimeOffset?>(null);
    }

    private async Task InitializeMarkerAsync()
    {
        using var repo = new UserPortfolioRepository(CustomPath);
        await repo.LoadPortfolioAsync();
    }

    private PortfolioExternalWriteService CreateWriter(Func<string, CancellationToken, Task>? beforeSwap = null)
        => new(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            new PortfolioWriteSettings(),
            new StubMarketDataSource(),
            _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
            BeforeSwapAsync = beforeSwap,
        };

    private static PortfolioAddRequest Deposit(decimal amount, int dayOffset = -1) => new(
        null, TransactionType.Deposit, FixedNowUtc.AddDays(dayOffset), null, CurrencyCode.USD,
        null, null, null, amount, null, null, null, null);

    [Fact]
    public async Task FirstWrite_WithNoCoreFiles_SucceedsWithoutCreatingBackupsFolder()
    {
        await InitializeMarkerAsync();
        var writer = CreateWriter();

        var result = await writer.AddAsync(Deposit(1_000m), "c");

        Assert.Equal(PortfolioWriteStatus.Added, result.Status);
        Assert.False(Directory.Exists(BackupsDir));
    }

    [Fact]
    public async Task Backup_LegacyStoreWithoutCashBalances_AndJournalIncludedWhenPresent()
    {
        await InitializeMarkerAsync();
        Directory.CreateDirectory(PortfolioDir);
        using (var connection = new DuckDBConnection("DataSource=:memory:"))
        {
            connection.Open();
            void Run(string sql) { using var cmd = connection.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
            string Target(string name) => Path.Combine(PortfolioDir, name + ".parquet").Replace('\\', '/');

            Run("CREATE TABLE cash (CashBalance DOUBLE); INSERT INTO cash VALUES (500.0);");
            Run("CREATE TABLE positions (Ticker VARCHAR, Quantity DOUBLE, AverageCostPerUnit DOUBLE, IsShort BOOLEAN);");
            Run("CREATE TABLE transactions (ExecutedAt TIMESTAMP, Type INTEGER, Ticker VARCHAR, Quantity DOUBLE, PricePerUnit DOUBLE, CashAmount DOUBLE, Fee DOUBLE, Notes VARCHAR, " +
                "TargetPrice DOUBLE, StopLoss DOUBLE, Id VARCHAR, RelatedTransactionId VARCHAR);");
            Run($"INSERT INTO transactions VALUES (TIMESTAMP '2026-06-01 00:00:00', {(int)TransactionType.Deposit}, NULL, 0, 0, 500, 0, NULL, NULL, NULL, '{Guid.NewGuid()}', NULL);");
            foreach (string table in new[] { "cash", "positions", "transactions" }) Run($"COPY {table} TO '{Target(table)}' (FORMAT PARQUET);");
        }
        Assert.False(File.Exists(Path.Combine(PortfolioDir, UserPortfolioRepository.CashBalancesFileName)));
        Assert.False(File.Exists(Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesFileName)));

        var writer = CreateWriter();
        var first = await writer.AddAsync(Deposit(200m, -2), "c");
        Assert.Equal(PortfolioWriteStatus.Added, first.Status);

        var firstBackup = Assert.Single(Directory.GetDirectories(BackupsDir));
        Assert.StartsWith("00000001_", Path.GetFileName(firstBackup));
        var firstFiles = Directory.GetFiles(firstBackup).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "cash.parquet", "positions.parquet", "transactions.parquet" }, firstFiles);

        // Second write: now cash_balances.parquet and external_changes.json exist and must be backed up.
        var second = await writer.AddAsync(Deposit(300m, -1), "c");
        Assert.Equal(PortfolioWriteStatus.Added, second.Status);

        var backups = Directory.GetDirectories(BackupsDir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, backups.Length);
        Assert.StartsWith("00000002_", backups[1]);
        var secondFiles = Directory.GetFiles(Path.Combine(BackupsDir, backups[1]!)).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[]
        {
            "cash.parquet", "cash_balances.parquet", "external_changes.json", "positions.parquet", "transactions.parquet",
        }, secondFiles);
    }

    [Fact]
    public async Task Backup_NumericOrder9To10AndRetention20_PreservesUnrelatedFolders()
    {
        await InitializeMarkerAsync();
        var writer = CreateWriter();
        await writer.AddAsync(Deposit(1_000m, -3), "c"); // creates core files (no backup yet)

        Directory.CreateDirectory(BackupsDir);
        string unrelated = Path.Combine(BackupsDir, "manual_notes");
        Directory.CreateDirectory(unrelated);
        File.WriteAllText(Path.Combine(unrelated, "keep.txt"), "keep");

        // Create backups 1..25 (including 9 and 10 boundary, plus a decoy folder with journal-like timestamp)
        for (int i = 1; i <= 25; i++)
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"{i:D8}_20260601T000000000Z");
            Directory.CreateDirectory(Path.Combine(BackupsDir, name));
        }

        // Next write creates 00000026 and prunes down to 20 largest numeric folders (7..26), leaving manual_notes untouched.
        var res = await writer.AddAsync(Deposit(100m, -1), "c");
        Assert.Equal(PortfolioWriteStatus.Added, res.Status);

        Assert.True(File.Exists(Path.Combine(unrelated, "keep.txt")));
        var keptNumeric = Directory.GetDirectories(BackupsDir)
            .Select(Path.GetFileName)
            .Where(name => name != "manual_notes")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(20, keptNumeric.Length);
        Assert.StartsWith("00000007_", keptNumeric[0]);
        Assert.StartsWith("00000026_", keptNumeric[^1]);

        // Verify 9 -> 10 ordering specifically when starting at 9
        foreach (var dir in Directory.GetDirectories(BackupsDir).Where(d => Path.GetFileName(d) != "manual_notes"))
        {
            Directory.Delete(dir, recursive: true);
        }
        Directory.CreateDirectory(Path.Combine(BackupsDir, "00000009_20260601T000000000Z"));
        await writer.AddAsync(Deposit(50m, -1), "c");
        var afterNine = Directory.GetDirectories(BackupsDir).Select(Path.GetFileName).Where(n => n != "manual_notes").OrderBy(n => n).ToArray();
        Assert.Equal(2, afterNine.Length);
        Assert.StartsWith("00000010_", afterNine[1]);
    }

    [Fact]
    public async Task Backup_CopyFailure_RefusesWrite_AndRemovesPartialBackupFolder()
    {
        await InitializeMarkerAsync();
        var writer = CreateWriter();
        await writer.AddAsync(Deposit(1_000m, -2), "c");
        var beforeTx = await File.ReadAllBytesAsync(Path.Combine(PortfolioDir, UserPortfolioRepository.TransactionsFileName));

        // Inject copy failure on the 2nd file copied to verify partial folder cleanup and refusal.
        int copied = 0;
        var failingWriter = new PortfolioExternalWriteService(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            new PortfolioWriteSettings(),
            new StubMarketDataSource(),
            _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
            BackupCopyFileOverride = (src, dst) =>
            {
                if (++copied == 2) throw new IOException("disk full");
                File.Copy(src, dst, overwrite: false);
            },
        };

        var result = await failingWriter.AddAsync(Deposit(500m, -1), "c");

        Assert.Equal(PortfolioWriteStatus.Unavailable, result.Status);
        Assert.Equal(beforeTx, await File.ReadAllBytesAsync(Path.Combine(PortfolioDir, UserPortfolioRepository.TransactionsFileName)));
        Assert.True(!Directory.Exists(BackupsDir) || Directory.GetDirectories(BackupsDir).Length == 0);
    }

    [Fact]
    public async Task PostBackupWriteFailure_RemovesCreatedBackupFolder_AndPreservesPreviousState()
    {
        await InitializeMarkerAsync();
        var writer = CreateWriter();
        await writer.AddAsync(Deposit(1_000m, -2), "c");
        var beforeTx = await File.ReadAllBytesAsync(Path.Combine(PortfolioDir, UserPortfolioRepository.TransactionsFileName));

        // BeforeSwapAsync runs inside WriteAndSwapPortfolioInDirectoryAsync right after backup or before swap:
        // Use a fault after backup has already been created!
        var failingWriter = new PortfolioExternalWriteService(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            new PortfolioWriteSettings(),
            new StubMarketDataSource(),
            _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
            BeforeSwapAsync = (_, _) => throw new IOException("simulated swap fault"),
        };

        var result = await failingWriter.AddAsync(Deposit(500m, -1), "c");

        Assert.Equal(PortfolioWriteStatus.Unavailable, result.Status);
        Assert.Equal(beforeTx, await File.ReadAllBytesAsync(Path.Combine(PortfolioDir, UserPortfolioRepository.TransactionsFileName)));
        Assert.True(!Directory.Exists(BackupsDir) || Directory.GetDirectories(BackupsDir).Length == 0);
    }

    [Fact]
    public async Task SwapFailure_AfterEnteringSwap_PreservesCreatedBackupFolder_AndDisposeBlocksFurtherWrites()
    {
        await InitializeMarkerAsync();
        using var writer = CreateWriter();
        await writer.AddAsync(Deposit(1_000m, -2), "c");

        if (OperatingSystem.IsWindows())
        {
            string cashPath = Path.Combine(PortfolioDir, UserPortfolioRepository.CashFileName);
            FileStream? heldLock = null;
            using var swapFailingWriter = new PortfolioExternalWriteService(
                PortfoliosLocation.FromDirectory(PortfolioDir),
                new PortfolioWriteSettings(),
                new StubMarketDataSource(),
                _dbManager)
            {
                UtcNowProvider = () => FixedNowUtc,
                OnEnteringSwap = () => heldLock = new FileStream(cashPath, FileMode.Open, FileAccess.Read, FileShare.Read),
            };

            try
            {
                var result = await swapFailingWriter.AddAsync(Deposit(500m, -1), "c");
                Assert.Equal(PortfolioWriteStatus.Unavailable, result.Status);
                Assert.Single(Directory.GetDirectories(BackupsDir));
            }
            finally
            {
                heldLock?.Dispose();
            }
        }

        writer.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => writer.AddAsync(Deposit(100m, -1), "c"));
    }

    [Fact]
    public async Task JournalRetention_WarnMode_LogsWarningAndKeepsAllEntriesWithoutArchive()
    {
        await InitializeMarkerAsync();
        var logger = new CapturingLogger<PortfolioExternalWriteService>();
        using var writer = new PortfolioExternalWriteService(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            new PortfolioWriteSettings(MaxJournalEntries: 2, JournalOverflowAction: PortfolioJournalOverflowAction.Warn),
            new StubMarketDataSource(),
            _dbManager,
            logger)
        {
            UtcNowProvider = () => FixedNowUtc,
        };

        for (int i = 0; i < 3; i++)
        {
            var r = await writer.AddAsync(Deposit(100m + i, -3 + i), "c");
            Assert.Equal(PortfolioWriteStatus.Added, r.Status);
        }

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.False(File.Exists(Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesArchiveFileName)));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesFileName)));
        Assert.Equal(3, doc.RootElement.GetProperty("entries").GetArrayLength());
    }

    [Fact]
    public async Task JournalRetention_ArchiveMode_PreservesCumulativeOwnershipAndRetiredIds_AndExcludesArchiveFromBackups()
    {
        await InitializeMarkerAsync();
        using var writer = new PortfolioExternalWriteService(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            new PortfolioWriteSettings(MaxJournalEntries: 2, JournalOverflowAction: PortfolioJournalOverflowAction.Archive),
            new StubMarketDataSource(),
            _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
        };

        Guid tx1 = Guid.NewGuid();
        Guid tx2 = Guid.NewGuid();
        Guid tx3 = Guid.NewGuid();

        // tx1: add -> delete (must remain retired and AlreadyDeleted after archiving)
        var add1 = await writer.AddAsync(new PortfolioAddRequest(
            tx1, TransactionType.Deposit, FixedNowUtc.AddDays(-5), null, CurrencyCode.USD,
            null, null, null, 1_000m, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Added, add1.Status);
        var del1 = await writer.DeleteAsync(tx1, add1.Revision!, "c");
        Assert.Equal(PortfolioWriteStatus.Deleted, del1.Status);

        // tx2: add -> update (its 'add' is archived while its latest archived op is 'update'; CreatedExternally must remain true!)
        var add2 = await writer.AddAsync(new PortfolioAddRequest(
            tx2, TransactionType.Deposit, FixedNowUtc.AddDays(-4), null, CurrencyCode.USD,
            null, null, null, 500m, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Added, add2.Status);
        var upd2 = await writer.UpdateAsync(new PortfolioUpdateRequest(
            tx2, add2.Revision!, null, null, null, null, null, 600m, null, null, null, null, new HashSet<string>()), "c");
        Assert.Equal(PortfolioWriteStatus.Updated, upd2.Status);

        // tx3: add -> triggers archiving of oldest entries down to MaxJournalEntries=2
        var add3 = await writer.AddAsync(new PortfolioAddRequest(
            tx3, TransactionType.Deposit, FixedNowUtc.AddDays(-3), null, CurrencyCode.USD,
            null, null, null, 200m, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Added, add3.Status);

        string journalPath = Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesFileName);
        string archivePath = Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesArchiveFileName);
        Assert.True(File.Exists(archivePath));

        using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath)))
        {
            Assert.Equal(2, doc.RootElement.GetProperty("entries").GetArrayLength());
            Assert.True(doc.RootElement.TryGetProperty("highWaterSeq", out var hw));
            Assert.True(hw.GetInt64() >= 3);
        }

        // Archive must be BOM-free UTF-8 LF JSONL and excluded from all 20-gen PortfolioBackups folders.
        byte[] archiveBytes = await File.ReadAllBytesAsync(archivePath);
        Assert.False(archiveBytes.Length >= 3 && archiveBytes[0] == 0xEF && archiveBytes[1] == 0xBB && archiveBytes[2] == 0xBF);
        string[] lines = Encoding.UTF8.GetString(archiveBytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);

        foreach (string backupDir in Directory.GetDirectories(BackupsDir))
        {
            Assert.False(File.Exists(Path.Combine(backupDir, UserPortfolioRepository.ExternalChangesArchiveFileName)));
        }

        // Verify ownership and retired-ID invariants survive pruning:
        var reuseDeleted = await writer.AddAsync(new PortfolioAddRequest(
            tx1, TransactionType.Deposit, FixedNowUtc.AddDays(-2), null, CurrencyCode.USD,
            null, null, null, 1_000m, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Conflict, reuseDeleted.Status);

        var redelete = await writer.DeleteAsync(tx1, add1.Revision!, "c");
        Assert.Equal(PortfolioWriteStatus.AlreadyDeleted, redelete.Status);

        var getTx2 = await writer.GetAsync(tx2);
        Assert.Equal(PortfolioWriteStatus.Found, getTx2.Status);
        Assert.True(getTx2.Item!.CreatedExternally);

        var repeatTx2 = await writer.AddAsync(new PortfolioAddRequest(
            tx2, TransactionType.Deposit, FixedNowUtc.AddDays(-4), null, CurrencyCode.USD,
            null, null, null, 600m, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.AlreadyExists, repeatTx2.Status);
    }

    [Fact]
    public async Task JournalRetention_SoftByteLimit_SuppressesWarningAndEmptyArchiveWhenAtSingleEntry()
    {
        await InitializeMarkerAsync();
        var logger = new CapturingLogger<PortfolioExternalWriteService>();
        using var writer = new PortfolioExternalWriteService(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            new PortfolioWriteSettings(
                MaxJournalBytes: PortfolioJournalLimits.MinMaxJournalBytes,
                JournalOverflowAction: PortfolioJournalOverflowAction.Archive),
            new StubMarketDataSource(),
            _dbManager,
            logger)
        {
            UtcNowProvider = () => FixedNowUtc,
        };

        // Add enough distinct transactions so ownershipSummary alone exceeds 4096 bytes.
        for (int i = 0; i < 60; i++)
        {
            var r = await writer.AddAsync(Deposit(10m + i, -65 + i), "c");
            Assert.Equal(PortfolioWriteStatus.Added, r.Status);
        }

        string journalPath = Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesFileName);
        string archivePath = Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesArchiveFileName);

        // Next write starts with 1 entry -> WithEntry makes 2 -> prunes 1 down to 1 -> still > 4096 bytes.
        // Because the journal was already at 1 entry and > 4096 bytes, repeated warnings must be suppressed.
        using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath)))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("entries").GetArrayLength());
        }
        Assert.True(new FileInfo(journalPath).Length > PortfolioJournalLimits.MinMaxJournalBytes);

        logger.Entries.Clear();
        for (int i = 0; i < 3; i++)
        {
            var next = await writer.AddAsync(Deposit(99m + i, -3 + i), "c");
            Assert.Equal(PortfolioWriteStatus.Added, next.Status);
        }

        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Debug);

        // Verify direct ApplyRetention on a 1-entry over-limit document also suppresses archive and warning loop.
        var loaded = await PortfolioExternalChangeJournal.LoadAsync(journalPath, CancellationToken.None);
        Assert.Single(loaded.Entries);
        var outcome = PortfolioExternalChangeJournal.ApplyRetention(loaded, new PortfolioWriteSettings(
            MaxJournalBytes: PortfolioJournalLimits.MinMaxJournalBytes,
            JournalOverflowAction: PortfolioJournalOverflowAction.Archive),
            priorAtMinimumOverSoftLimit: true);
        Assert.True(outcome.ThresholdExceeded);
        Assert.True(outcome.CannotShrinkFurther);
        Assert.Empty(outcome.ArchivedEntries);
        Assert.True(File.Exists(archivePath));
    }

    [Fact]
    public async Task JournalRetention_PreSwapFailure_DoesNotDuplicateArchiveOnRetry()
    {
        await InitializeMarkerAsync();
        var settings = new PortfolioWriteSettings(MaxJournalEntries: 1, JournalOverflowAction: PortfolioJournalOverflowAction.Archive);

        using (var writer = new PortfolioExternalWriteService(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            settings,
            new StubMarketDataSource(),
            _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
        })
        {
            Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(Deposit(1_000m, -3), "c")).Status);
        }

        string archivePath = Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesArchiveFileName);
        Assert.False(File.Exists(archivePath));

        // Simulate BeforeSwapAsync fault during a write that triggers archiving.
        using (var failingWriter = new PortfolioExternalWriteService(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            settings,
            new StubMarketDataSource(),
            _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
            BeforeSwapAsync = (_, _) => throw new IOException("simulated pre-swap failure"),
        })
        {
            var failed = await failingWriter.AddAsync(Deposit(500m, -2), "c");
            Assert.Equal(PortfolioWriteStatus.Unavailable, failed.Status);
        }

        // Archive must not have been written before swap commitment.
        Assert.False(File.Exists(archivePath));

        // Retry succeeds and archives seq=1 exactly once.
        using (var retryWriter = new PortfolioExternalWriteService(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            settings,
            new StubMarketDataSource(),
            _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
        })
        {
            var succeeded = await retryWriter.AddAsync(Deposit(500m, -2), "c");
            Assert.Equal(PortfolioWriteStatus.Added, succeeded.Status);
        }

        string[] lines = File.ReadAllLines(archivePath);
        Assert.Single(lines);
    }

    [Theory]
    [InlineData(0, null, PortfolioJournalOverflowAction.Warn, nameof(PortfolioWriteSettings.MaxJournalEntries))]
    [InlineData(1_000_001, null, PortfolioJournalOverflowAction.Warn, nameof(PortfolioWriteSettings.MaxJournalEntries))]
    [InlineData(null, 4095L, PortfolioJournalOverflowAction.Warn, nameof(PortfolioWriteSettings.MaxJournalBytes))]
    [InlineData(null, 1_073_741_825L, PortfolioJournalOverflowAction.Warn, nameof(PortfolioWriteSettings.MaxJournalBytes))]
    [InlineData(null, null, (PortfolioJournalOverflowAction)99, nameof(PortfolioWriteSettings.JournalOverflowAction))]
    public void PortfolioJournalLimits_Validate_RejectsOutOfRangeValues(
        int? maxEntries,
        long? maxBytes,
        PortfolioJournalOverflowAction action,
        string expectedParam)
    {
        var settings = new PortfolioWriteSettings(false, maxEntries, maxBytes, action);
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => PortfolioJournalLimits.Validate(settings));
        Assert.Equal(expectedParam, ex.ParamName);
    }
}

#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Services.UserSeries;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.StorageBroker;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("ChildProcess")]
public sealed class HistoryCorrectionH03ContractTests : IDisposable
{
    private readonly string _root;

    public HistoryCorrectionH03ContractTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sa_h03_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch { }
    }

    private sealed class FixedSecurityAdapter : IBrokerPipeSecurityAdapter
    {
        private readonly BrokerCallerContext _context;
        public FixedSecurityAdapter(BrokerCallerContext context) => _context = context;
        public BrokerCallerContext InspectClient(NamedPipeServerStream pipeServer) => _context;
    }

    private sealed class DirectIpcConsentGateway : IHistoryCorrectionConsentGateway
    {
        private readonly IStorageBrokerClient _client;
        public DirectIpcConsentGateway(IStorageBrokerClient client) => _client = client;

        public Task<StorageBrokerTransactionResult> RequestConsentAndCommitAsync(
            StorageBrokerOptions options,
            string previewId,
            string planDigest,
            string transactionId,
            CancellationToken cancellationToken = default) =>
            _client.CommitHistoryCorrectionAsync(new StorageBrokerCommitRequest(previewId, planDigest, transactionId), cancellationToken);
    }

    private static MarketDataSettings CreateSettings(string dataRoot) =>
        new()
        {
            DailyDataPath = Path.Combine(dataRoot, "Daily"),
            WeeklyDataPath = Path.Combine(dataRoot, "Weekly"),
            MonthlyDataPath = Path.Combine(dataRoot, "Monthly"),
            MetadataPath = Path.Combine(dataRoot, "Metadata"),
            TickerListPath = Path.Combine(dataRoot, "tickers.json"),
        };

    [Fact]
    public void Binary32Codec_MatchesIndependentBitFixtures_TiesToEven_AndExactExpansion()
    {
        Assert.True(HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(11.3m, out _, out uint b11_3, out _));
        Assert.Equal(0x4134CCCDu, b11_3);

        Assert.True(HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(1234.56m, out _, out uint b1234_56, out _));
        Assert.Equal(0x449A51ECu, b1234_56);

        Assert.True(HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(3869.333m, out _, out uint b3869, out _));
        Assert.Equal(0x4571D554u, b3869);

        // Exact tie-to-even at 2^24 boundary: 16777217 ties to 16777216; 16777219 rounds to 16777220.
        Assert.True(HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(16777216m, out _, out uint bEven16M, out _));
        Assert.True(HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(16777217m, out _, out uint bOddTie16M, out _));
        Assert.Equal(bEven16M, bOddTie16M);
        Assert.Equal("16777216", HistoryBinary32Codec.FormatExactBinary32Decimal(bOddTie16M));

        Assert.True(HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(16777219m, out _, out uint bRoundUp, out _));
        Assert.Equal("16777220", HistoryBinary32Codec.FormatExactBinary32Decimal(bRoundUp));

        // 0x47F12064 exact decimal expansion is 123456.78125 (never 7-digit "123456.8").
        Assert.True(HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(123456.78m, out _, out uint b123456, out _));
        Assert.Equal(0x47F12064u, b123456);
        Assert.Equal("123456.78125", HistoryBinary32Codec.FormatExactBinary32Decimal(0x47F12064u));

        // Minimum decimal (1e-28m) encodes cleanly as non-zero finite normal binary32; exact lexical precision loss caught.
        Assert.True(HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(1e-28m, out _, out uint minDecBits, out _));
        Assert.NotEqual(0u, minDecBits);
        Assert.True(decimal.TryParse("1.0000000000000000000000000000001", out decimal lossyDec));
        Assert.False(HistoryBinary32Codec.HasNoLexicalDecimalLoss("1.0000000000000000000000000000001", lossyDec));
        Assert.True(HistoryBinary32Codec.HasNoLexicalDecimalLoss("+0012.3400", 12.34m));
    }

    [Fact]
    public void PatchFileParser_EnforcesEncodingsAliasesBoundsAndAtomicRejection()
    {
        var parser = new HistoryPatchFileParser();

        // 1. UTF-16 BE BOM + TSV + aliased columns + extra ignored column + fractional zero volume.
        string tsvText = "Ticker\tDate\tC\tO\tH\tL\tV\tadj_close\n"
            + "7203.T\t2024/01/05\t11.300\t10\t12\t9\t100.0\t99.9\n";
        byte[] utf16Be = new byte[] { 0xFE, 0xFF }.Concat(new UnicodeEncoding(true, false).GetBytes(tsvText)).ToArray();
        HistoryParsedImportResult okTsv = parser.ParseBytes(utf16Be, '\t', "7203-T");
        Assert.True(okTsv.Succeeded, okTsv.Errors.FirstOrDefault()?.Detail);
        Assert.Single(okTsv.Patches);
        Assert.Equal(new DateOnly(2024, 1, 5), okTsv.Patches[0].Day);
        Assert.Equal(11.3m, okTsv.Patches[0].Close);
        Assert.Equal(100L, okTsv.Patches[0].Volume);
        Assert.Equal(new[] { "adj_close" }, okTsv.IgnoredExtraColumns);

        // 2. Rejects time part, duplicate dates, alias collision, symbol mismatch, exponent, negative volume without partial output.
        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
        Assert.False(parser.ParseBytes(Utf8("Date,Close\n2024-01-02T09:00:00,10\n"), ',', "AAPL").Succeeded);
        Assert.False(parser.ParseBytes(Utf8("Date,Close\n2024-01-02,10\n2024-01-02,11\n"), ',', "AAPL").Succeeded);
        Assert.False(parser.ParseBytes(Utf8("Date,Open,O\n2024-01-02,10,10\n"), ',', "AAPL").Succeeded);
        Assert.False(parser.ParseBytes(Utf8("Date,Symbol,Close\n2024-01-02,MSFT,10\n"), ',', "AAPL").Succeeded);
        Assert.False(parser.ParseBytes(Utf8("Date,Close\n2024-01-02,1e2\n"), ',', "AAPL").Succeeded);
        Assert.False(parser.ParseBytes(Utf8("Date,Close\n1899-12-31,10\n"), ',', "AAPL").Succeeded);
        Assert.False(parser.ParseBytes(Utf8("Date,Volume\n2024-01-02,-1\n"), ',', "AAPL").Succeeded);
        Assert.False(parser.ParseBytes(Utf8("Date,Close\n"), ',', "AAPL").Succeeded);

        // File extension check on disk.
        string badExtPath = Path.Combine(_root, "bad.txt");
        File.WriteAllText(badExtPath, "Date,Close\n2024-01-02,10\n");
        Assert.False(parser.ParseFile(badExtPath, "AAPL").Succeeded);
    }

    [Fact]
    public void DraftSession_HandlesU4AllOrNothing_IndexVolumeMissing_Futures_CollapsedComparison_AndExtensions()
    {
        // 1. Single-day snapshot extended earlier + later, plus collapsed comparison detection (16777216 vs 16777217).
        var rowJan8 = new HistorySourceRow(
            0,
            new DateOnly(2024, 1, 8),
            new DateTime(2024, 1, 8, 0, 0, 0, DateTimeKind.Utc),
            false,
            new HistoryPriceCell(HistoryCellState.Valid, 100m),
            new HistoryPriceCell(HistoryCellState.Valid, 105m),
            new HistoryPriceCell(HistoryCellState.Valid, 95m),
            new HistoryPriceCell(HistoryCellState.Valid, 102m),
            new HistoryVolumeCell(HistoryCellState.Valid, 1000L),
            false, false, false, Array.Empty<string>());
        var singleSnap = new HistorySourceSnapshot(
            "root", "AAPL", "Daily/AAPL.parquet", 64, 1, "sha", "schema", 1,
            new[] { "date", "open", "high", "low", "close", "volume" },
            new[] { rowJan8 }, 0, 0, 0, 0, 0, Array.Empty<string>());

        var session = new HistoryCorrectionDraftSession("root", "AAPL", "sha", "schema", 1, HistoryOwnershipClass.Vendor);
        session.UpsertManualPatch(new HistoryPatch(
            new DateOnly(2024, 1, 5),
            HistoryFieldMask.Open | HistoryFieldMask.High | HistoryFieldMask.Low | HistoryFieldMask.Close | HistoryFieldMask.Volume,
            16777215m, 16777217m, 16777214m, 16777216m, 500L, HistoryPatchOrigin.ManualInsert));
        session.UpsertManualPatch(new HistoryPatch(
            new DateOnly(2024, 1, 9),
            HistoryFieldMask.Open | HistoryFieldMask.High | HistoryFieldMask.Low | HistoryFieldMask.Close | HistoryFieldMask.Volume,
            101m, 106m, 100m, 104m, 600L, HistoryPatchOrigin.ManualInsert));

        HistoryCorrectionPlan extPlan = session.BuildPlan(singleSnap);
        Assert.True(extPlan.CanCommit);
        Assert.Equal(2, extPlan.InsertedCount);
        Assert.All(extPlan.Rows, r => Assert.True(r.IsDateExtension));
        Assert.True(extPlan.Rows[0].HasCollapsedComparison); // High 16777217 -> 16777216 == Close 16777216!
        Assert.Contains(extPlan.RequiredWarnings, w => w.Contains("overlapping download", StringComparison.OrdinalIgnoreCase));

        // 2. Overlapping second import is rejected cleanly without losing draft.
        var parser = new HistoryPatchFileParser();
        HistoryParsedImportResult overlapImport = parser.ParseBytes(Encoding.UTF8.GetBytes("Date,Close\n2024-01-05,99\n"), ',', "AAPL");
        Assert.False(session.ApplyImportResult(overlapImport).Accepted);

        // 3. U4-A: 5 invalid days; fixing 2 keeps CanCommit=false with 3 remaining issues; fixing all 5 unlocks Commit.
        HistorySourceRow[] fiveBad = Enumerable.Range(1, 5).Select(i =>
        {
            var d = new DateOnly(2024, 2, i);
            return new HistorySourceRow(
                i - 1, d, d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), false,
                new HistoryPriceCell(HistoryCellState.Valid, 10m),
                new HistoryPriceCell(HistoryCellState.Valid, 12m),
                new HistoryPriceCell(HistoryCellState.Valid, 8m),
                new HistoryPriceCell(HistoryCellState.Missing, null),
                new HistoryVolumeCell(HistoryCellState.Valid, 100L),
                true, false, false, new[] { "NonFiniteOrMissing" });
        }).ToArray();
        var badSnap = new HistorySourceSnapshot(
            "root", "7203-T", "Daily/7203-T.parquet", 64, 1, "sha5", "schema", 1,
            new[] { "date", "open", "high", "low", "close", "volume", "adj_close", "dividends", "stock_splits" },
            fiveBad, 5, 0, 0, 0, 5, new[] { "NonFiniteOrMissing" });

        var u4Session = new HistoryCorrectionDraftSession("root", "7203-T", "sha5", "schema", 1, HistoryOwnershipClass.Vendor);
        u4Session.UpsertManualPatch(new HistoryPatch(new DateOnly(2024, 2, 1), HistoryFieldMask.Close, null, null, null, 11m, null, HistoryPatchOrigin.ManualEdit));
        u4Session.UpsertManualPatch(new HistoryPatch(new DateOnly(2024, 2, 2), HistoryFieldMask.Close, null, null, null, 11m, null, HistoryPatchOrigin.ManualEdit));

        HistoryCorrectionPlan partialU4 = u4Session.BuildPlan(badSnap);
        Assert.False(partialU4.CanCommit);
        Assert.Equal(3, partialU4.UnresolvedIssues.Count);

        for (int i = 3; i <= 5; i++)
        {
            u4Session.UpsertManualPatch(new HistoryPatch(new DateOnly(2024, 2, i), HistoryFieldMask.Close, null, null, null, 11m, null, HistoryPatchOrigin.ManualEdit));
        }
        HistoryCorrectionPlan cleanU4 = u4Session.BuildPlan(badSnap);
        Assert.True(cleanU4.CanCommit);
        Assert.Equal(5, cleanU4.UpdatedCount);

        // 4. Index (^N225) omits volume on insert -> IndexVolumeMissing fallback, UserOwned omits vendor overwrite warning.
        var idxSnap = new HistorySourceSnapshot(
            "root", "^N225", "Daily/^N225.parquet", 64, 1, "shaIdx", "schema", 1,
            new[] { "date", "open", "high", "low", "close", "volume", "adj_close", "dividends", "stock_splits" },
            Array.Empty<HistorySourceRow>(), 0, 0, 0, 0, 0, Array.Empty<string>());
        var idxSession = new HistoryCorrectionDraftSession("root", "^N225", "shaIdx", "schema", 1, HistoryOwnershipClass.UserOwned);
        idxSession.UpsertManualPatch(new HistoryPatch(
            new DateOnly(2024, 3, 1),
            HistoryFieldMask.Open | HistoryFieldMask.High | HistoryFieldMask.Low | HistoryFieldMask.Close,
            39000m, 39500m, 38900m, 39400m, null, HistoryPatchOrigin.ManualInsert));
        HistoryCorrectionPlan idxPlan = idxSession.BuildPlan(idxSnap);
        Assert.True(idxPlan.CanCommit);
        Assert.True(idxPlan.Rows[0].UsesIndexMissingVolumeFallback);
        Assert.Equal(HistoryPatchOrigin.IndexVolumeMissing, idxPlan.EffectivePatches[0].Origin);
        Assert.DoesNotContain(idxPlan.RequiredWarnings, w => w.Contains("overlapping download", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(idxPlan.RequiredWarnings, w => w.Contains("market capitalization", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(idxPlan.DiagnosticDetails, d => d.Contains("SPLIT_ADJUSTMENT_REQUIRED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BrokerSave_PreservesUntouchedRawFloat32Bits_NineColNulls_UserSeriesProtection_AndIndexAuditProvenance()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string dataRoot = Path.Combine(_root, "Managed");
        string brokerRoot = Path.Combine(_root, "Broker");
        string dailyDir = Path.Combine(dataRoot, "Daily");
        string configDir = Path.Combine(dataRoot, PathDiscovery.ConfigFolderName);
        Directory.CreateDirectory(dailyDir);
        Directory.CreateDirectory(configDir);

        // Seed 9-column stock 7203-T with untouched 123456.78 (0x47F12064) on day 1 and invalid Close on day 2.
        string p7203 = Path.Combine(dailyDir, "7203-T.parquet").Replace("\\", "/");
        using (var conn = new DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using DbCommand cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                COPY (
                    SELECT * FROM (VALUES
                        (DATE '2024-01-02', 123456.78::FLOAT, 123500.0::FLOAT, 123400.0::FLOAT, 123456.78::FLOAT, 1000::BIGINT, 123456.78::DOUBLE, 1.5::DOUBLE, 1.0::DOUBLE),
                        (DATE '2024-01-03', 100.0::FLOAT, 105.0::FLOAT, 95.0::FLOAT, -5.0::FLOAT, 200::BIGINT, 99.0::DOUBLE, 0.0::DOUBLE, 1.0::DOUBLE)
                    ) AS t(date, open, high, low, close, volume, adj_close, dividends, stock_splits)
                ) TO '{p7203}' (FORMAT PARQUET);";
            cmd.ExecuteNonQuery();
        }

        // Seed index ^N225 (explicit 6 cols) and UserOwned USR-SAFE.
        ParquetFixtureBuilder.SeedDailyOhlcvBars(dailyDir, "^N225", (new DateTime(2024, 1, 2), 38000m, 38500m, 37900m, 38400m, 5000L));
        ParquetFixtureBuilder.SeedDailyOhlcvBars(dailyDir, "USR-SAFE", (new DateTime(2024, 1, 2), 50m, 55m, 48m, -2m, 100L));

        var registry = new UserSeriesRegistry(Path.Combine(configDir, UserSeriesRegistry.FileName));
        await registry.SaveEntriesAsync(new[]
        {
            new UserSeriesRegistryEntry("USR-SAFE", DateTime.UtcNow, DateTime.UtcNow, 1, new DateOnly(2024, 1, 2), new DateOnly(2024, 1, 2)),
        });

        var opts = new StorageBrokerOptions
        {
            Enabled = true,
            EndpointName = $"sa_h03_broker_{Guid.NewGuid():N}",
            ManagedDataRoot = dataRoot,
            BrokerStorageRoot = brokerRoot,
            LogicalRootId = "h03-root",
        };
        using var engine = new StorageBrokerEngine(opts);
        await engine.InitializeAndRecoverAsync();

        var highCaller = new BrokerCallerContext(true, true, "S-1-5-21-1-1001", "admin", 9001);
        using var server = new StorageBrokerIpcServer(engine, opts.EndpointName, new FixedSecurityAdapter(highCaller));
        server.Start();

        try
        {
            MarketDataSettings settings = CreateSettings(dataRoot);
            using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
            var reader = new HistorySourceReader(Options.Create(settings), dbManager: dbManager);
            var detector = new StorageAuthorityDetector();
            var roState = new DataStorageState(new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, dataRoot, "ro"));
            var client = new LocalIpcStorageBrokerClient(Options.Create(opts));
            var txService = new HistoryCorrectionTransactionService(
                Options.Create(settings), Options.Create(opts), detector, client, new DirectIpcConsentGateway(client), roState);

            // 1. Save edit on 2024-01-03 + insert 2024-01-04 for 9-col 7203-T; untouched 2024-01-02 MUST stay 0x47F12064!
            HistorySourceLoadResult load7203 = await reader.LoadDailySnapshotAsync("7203-T");
            Assert.Equal(HistorySourceLoadStatus.Loaded, load7203.Status);
            var s1 = new HistoryCorrectionDraftSession(opts.LogicalRootId, "7203-T", load7203.Snapshot!.Sha256Digest, load7203.Snapshot.SchemaDigest, engine.GetSnapshotInfo().Generation, HistoryOwnershipClass.Vendor);
            s1.UpsertManualPatch(new HistoryPatch(new DateOnly(2024, 1, 3), HistoryFieldMask.Close, null, null, null, 102.5m, null, HistoryPatchOrigin.ManualEdit));
            s1.UpsertManualPatch(new HistoryPatch(new DateOnly(2024, 1, 4), HistoryFieldMask.Open | HistoryFieldMask.High | HistoryFieldMask.Low | HistoryFieldMask.Close | HistoryFieldMask.Volume, 103m, 106m, 101m, 105m, 300L, HistoryPatchOrigin.ManualInsert));
            HistoryCorrectionPlan plan7203 = s1.BuildPlan(load7203.Snapshot);
            Assert.True(plan7203.CanCommit);

            HistoryCorrectionSaveResult res7203 = await txService.SaveAsync(plan7203);
            Assert.True(res7203.Succeeded, res7203.Message);

            // Re-open with a fresh reader & inspect untouched binary32 bits, 9-col preservation/NULLs, and W1/MN1.
            var freshReader = new HistorySourceReader(Options.Create(settings), dbManager: dbManager);
            HistorySourceLoadResult after7203 = await freshReader.LoadDailySnapshotAsync("7203-T");
            Assert.Equal(3, after7203.Snapshot!.Rows.Count);
            Assert.Equal(0, after7203.Snapshot.AbnormalRowCount);
            Assert.Equal(0x47F12064u, after7203.Snapshot.Rows[0].Open.RawFloat32Bits);
            Assert.Equal(0x47F12064u, after7203.Snapshot.Rows[0].Close.RawFloat32Bits);
            Assert.True(File.Exists(Path.Combine(dataRoot, "Weekly", "7203-T.parquet")));
            Assert.True(File.Exists(Path.Combine(dataRoot, "Monthly", "7203-T.parquet")));

            using (var verifyConn = new DuckDBConnection("DataSource=:memory:"))
            {
                verifyConn.Open();
                using DbCommand q = verifyConn.CreateCommand();
                q.CommandText = $"SELECT date, adj_close, dividends, stock_splits FROM read_parquet('{p7203}') ORDER BY date ASC";
                using DbDataReader dr = q.ExecuteReader();
                Assert.True(dr.Read()); // 2024-01-02 untouched actions
                Assert.Equal(123456.78d, dr.GetDouble(1), 2);
                Assert.Equal(1.5d, dr.GetDouble(2));
                Assert.Equal(1.0d, dr.GetDouble(3));
                Assert.True(dr.Read()); // 2024-01-03 edited close keeps original adj_close 99.0
                Assert.Equal(99.0d, dr.GetDouble(1));
                Assert.True(dr.Read()); // 2024-01-04 inserted row carries NULL action values
                Assert.True(dr.IsDBNull(1));
                Assert.True(dr.IsDBNull(2));
                Assert.True(dr.IsDBNull(3));
            }

            // 2. Index (^N225) missing volume insert writes physical 0 + external IndexVolumeMissing provenance audit record.
            HistorySourceLoadResult loadIdx = await reader.LoadDailySnapshotAsync("^N225");
            var sIdx = new HistoryCorrectionDraftSession(opts.LogicalRootId, "^N225", loadIdx.Snapshot!.Sha256Digest, loadIdx.Snapshot.SchemaDigest, engine.GetSnapshotInfo().Generation, HistoryOwnershipClass.Vendor);
            sIdx.UpsertManualPatch(new HistoryPatch(new DateOnly(2024, 1, 3), HistoryFieldMask.Open | HistoryFieldMask.High | HistoryFieldMask.Low | HistoryFieldMask.Close, 38400m, 38700m, 38300m, 38600m, null, HistoryPatchOrigin.ManualInsert));
            HistoryCorrectionSaveResult resIdx = await txService.SaveAsync(sIdx.BuildPlan(loadIdx.Snapshot));
            Assert.True(resIdx.Succeeded, resIdx.Message);

            string auditAll = string.Join("\n", Directory.GetFiles(Path.Combine(brokerRoot, "audit"), "audit_*.jsonl").Select(File.ReadAllText));
            Assert.Contains("IndexVolumeMissing", auditAll, StringComparison.Ordinal);

            // 3. UserOwned (USR-SAFE) correction commits and preserves user-series guard protection.
            HistorySourceLoadResult loadUser = await reader.LoadDailySnapshotAsync("USR-SAFE");
            var sUser = new HistoryCorrectionDraftSession(opts.LogicalRootId, "USR-SAFE", loadUser.Snapshot!.Sha256Digest, loadUser.Snapshot.SchemaDigest, engine.GetSnapshotInfo().Generation, HistoryOwnershipClass.UserOwned);
            sUser.UpsertManualPatch(new HistoryPatch(new DateOnly(2024, 1, 2), HistoryFieldMask.Close, null, null, null, 51m, null, HistoryPatchOrigin.ManualEdit));
            HistoryCorrectionSaveResult resUser = await txService.SaveAsync(sUser.BuildPlan(loadUser.Snapshot));
            Assert.True(resUser.Succeeded, resUser.Message);
            Assert.Contains("USR-SAFE", await registry.GetSymbolsAsync());

            await server.StopAsync();
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task LocalInlineSaveAndRestore_AllowsUserDecidedValuesWithoutBlocking_AndRestoresPreSaveSnapshot()
    {
        string dataRoot = Path.Combine(_root, "LocalDesktop");
        string dailyDir = Path.Combine(dataRoot, "Daily");
        Directory.CreateDirectory(dailyDir);

        // Two rows: first is valid, second intentionally stays invalid (-5 close) — partial user edits MUST still save!
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "6758-T",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, 102m, 1000L),
            (new DateTime(2024, 1, 3), 102m, 106m, 101m, -5m, 1200L));

        string dailyPath = Path.Combine(dailyDir, "6758-T.parquet");
        byte[] originalDailyBytes = File.ReadAllBytes(dailyPath);

        MarketDataSettings settings = CreateSettings(dataRoot);
        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var reader = new HistorySourceReader(Options.Create(settings), dbManager: dbManager);
        var qStore = new OhlcQuarantineStore(dbManager, Options.Create(settings));
        var tfGen = new TimeFrameParquetGenerator(dbManager, Options.Create(settings), NullLogger<TimeFrameParquetGenerator>.Instance, qStore);
        var txService = new HistoryCorrectionTransactionService(
            Options.Create(settings),
            Options.Create(new StorageBrokerOptions()),
            new StorageAuthorityDetector(),
            new LocalIpcStorageBrokerClient(Options.Create(new StorageBrokerOptions())),
            new DirectIpcConsentGateway(new LocalIpcStorageBrokerClient(Options.Create(new StorageBrokerOptions()))),
            dataStorageState: null,
            dbManager: dbManager,
            sourceReader: reader,
            quarantineStore: qStore,
            timeFrameGenerator: tfGen);

        Assert.True(txService.CanSaveLocallyOrManaged());
        Assert.False(txService.HasUndoBackup("6758-T"));

        // Edit day 1 close + insert day 3, even while day 2 still has -5 close!
        HistoryCorrectionSaveResult saveRes = await txService.SaveInlineEditsAsync(
            "6758-T",
            new[]
            {
                new HistoryInlineRowEdit(new DateOnly(2024, 1, 2), HistoryFieldMask.Close, null, null, null, 110m, null, IsInsert: false),
                new HistoryInlineRowEdit(new DateOnly(2024, 1, 4), HistoryFieldMask.Open | HistoryFieldMask.High | HistoryFieldMask.Low | HistoryFieldMask.Close | HistoryFieldMask.Volume, 103m, 107m, 101m, 106m, 1500L, IsInsert: true),
            });

        Assert.True(saveRes.Succeeded, saveRes.Message);
        Assert.True(txService.HasUndoBackup("6758-T"));
        Assert.Empty(Directory.GetFiles(dailyDir, "*.tmp"));

        // Managed / read-only authority modes must report HasUndoBackup=false even while .sa_undo.json exists on disk.
        var roTxService = new HistoryCorrectionTransactionService(
            Options.Create(settings),
            Options.Create(new StorageBrokerOptions()),
            new StorageAuthorityDetector(),
            new LocalIpcStorageBrokerClient(Options.Create(new StorageBrokerOptions())),
            new DirectIpcConsentGateway(new LocalIpcStorageBrokerClient(Options.Create(new StorageBrokerOptions()))),
            dataStorageState: new DataStorageState(new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, dataRoot, "ro")),
            dbManager: dbManager,
            sourceReader: reader);
        Assert.False(roTxService.HasUndoBackup("6758-T"));

        var managedTxService = new HistoryCorrectionTransactionService(
            Options.Create(settings),
            Options.Create(new StorageBrokerOptions { Enabled = true, EndpointName = "ep" }),
            new StorageAuthorityDetector(),
            new LocalIpcStorageBrokerClient(Options.Create(new StorageBrokerOptions { Enabled = true, EndpointName = "ep" })),
            new DirectIpcConsentGateway(new LocalIpcStorageBrokerClient(Options.Create(new StorageBrokerOptions { Enabled = true, EndpointName = "ep" }))),
            dbManager: dbManager,
            sourceReader: reader);
        Assert.False(managedTxService.HasUndoBackup("6758-T"));

        HistorySourceLoadResult updatedLoad = await reader.LoadDailySnapshotAsync("6758-T");
        Assert.Equal(3, updatedLoad.Snapshot!.Rows.Count);
        Assert.Equal(110m, updatedLoad.Snapshot.Rows[0].Close.DecimalValue);
        Assert.Equal(-5m, updatedLoad.Snapshot.Rows[1].Close.DecimalValue);
        Assert.Equal(106m, updatedLoad.Snapshot.Rows[2].Close.DecimalValue);

        // Restore brings back exact original D1 bytes and removes undo backup.
        HistoryCorrectionSaveResult restoreRes = await txService.RestoreBackupAsync("6758-T");
        Assert.True(restoreRes.Succeeded, restoreRes.Message);
        Assert.False(txService.HasUndoBackup("6758-T"));
        Assert.Empty(Directory.GetFiles(dailyDir, "*.tmp"));
        Assert.Equal(originalDailyBytes, File.ReadAllBytes(dailyPath));

        // Corrupt .sa_undo.json manifest must return ValidationFailed cleanly without throwing JsonException.
        string corruptMeta = Path.Combine(dailyDir, "6758-T.sa_undo.json");
        File.WriteAllText(corruptMeta, "{corrupt json");
        HistoryCorrectionSaveResult corruptRes = await txService.RestoreBackupAsync("6758-T");
        Assert.False(corruptRes.Succeeded);
        Assert.Equal(StorageBrokerErrorCode.ValidationFailed, corruptRes.ErrorCode);
    }
}

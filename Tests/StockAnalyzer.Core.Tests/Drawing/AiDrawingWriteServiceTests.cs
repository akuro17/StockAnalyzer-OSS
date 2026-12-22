using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services.Drawing;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

public sealed class AiDrawingWriteServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_ai_drawings_test_" + Guid.NewGuid().ToString("N"));
    private readonly string _aiDir;
    private readonly string _userDir;

    public AiDrawingWriteServiceTests()
    {
        _aiDir = Path.Combine(_root, "Data", "Drawings", "AI");
        _userDir = Path.Combine(_root, "Data", "Drawings");
        Directory.CreateDirectory(_aiDir);
        Directory.CreateDirectory(_userDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static AiEvidenceMetadata MakeEvidence(DateOnly? asOf = null)
        => new("ai-test", "Support level test", new[] { "ref-1" }, asOf, false, DateTime.UtcNow, DateTime.UtcNow);

    [Fact]
    public async Task CreateUpdateDelete_EnforcesExpectedRevisionCasAndLeavesUserDrawingsUntouched()
    {
        string userFile = Path.Combine(_userDir, "MSFT.Daily.json");
        byte[] userBytesBefore = System.Text.Encoding.UTF8.GetBytes("{\"version\":2,\"user\":\"untouched\"}");
        await File.WriteAllBytesAsync(userFile, userBytesBefore);

        using var service = new AiDrawingWriteService(_aiDir);
        Guid id1 = Guid.NewGuid();

        var createOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            id1,
            DrawingValueCatalog.HorizontalLineName,
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 420.5m) },
            new Dictionary<string, object?> { ["color"] = "#FF00AA" },
            MakeEvidence());

        AiDrawingWriteResult created = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { createOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, created.Status);
        Assert.Equal(1, created.CurrentRevision);
        Assert.Equal(new[] { id1 }, created.AffectedObjectIds);

        // Stale revision fails with Conflict
        var updateOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Update,
            id1,
            Points: new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 425.0m) },
            Evidence: MakeEvidence());

        AiDrawingWriteResult stale = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { updateOp });
        Assert.Equal(AiDrawingWriteStatus.Conflict, stale.Status);
        Assert.Equal(1, stale.CurrentRevision);

        // Correct revision succeeds
        AiDrawingWriteResult updated = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 1, "Mcp", new[] { updateOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, updated.Status);
        Assert.Equal(2, updated.CurrentRevision);

        // Delete succeeds
        var deleteOp = new AiDrawingWriteOperation(AiDrawingOperationKind.Delete, id1, Evidence: MakeEvidence());
        AiDrawingWriteResult deleted = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 2, "Mcp", new[] { deleteOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, deleted.Status);
        Assert.Equal(3, deleted.CurrentRevision);

        AiDrawingDocumentState? doc = await service.ReadDocumentAsync("MSFT", TimeFrame.D1);
        Assert.NotNull(doc);
        Assert.Empty(doc!.Contexts[0].Objects);

        IReadOnlyList<AiDrawingAuditEntry> audit = await service.ReadAuditAsync("MSFT", TimeFrame.D1);
        Assert.Equal(3, audit.Count);
        Assert.Equal(new[] { "Create", "Update", "Delete" }, new[] { audit[0].Operation, audit[1].Operation, audit[2].Operation });

        // Exact byte-for-byte proof user drawings untouched
        byte[] userBytesAfter = await File.ReadAllBytesAsync(userFile);
        Assert.Equal(userBytesBefore, userBytesAfter);
    }

    [Fact]
    public async Task RejectsUserOwnerClaim_SyntheticSymbols_AndCorruptFilesWithoutOverwriting()
    {
        using var service = new AiDrawingWriteService(_aiDir);
        Guid id = Guid.NewGuid();

        var userClaim = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            id,
            DrawingValueCatalog.HorizontalLineName,
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 100m) },
            null,
            MakeEvidence(),
            RequestedOwner: DrawingOwnerKind.User);

        AiDrawingWriteResult denied = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { userClaim });
        Assert.Equal(AiDrawingWriteStatus.PermissionDenied, denied.Status);

        var validOp = userClaim with { RequestedOwner = null };
        AiDrawingWriteResult syntheticDenied = await service.ApplyBatchAsync("7203-T - 7267-T", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { validOp });
        Assert.Equal(AiDrawingWriteStatus.PermissionDenied, syntheticDenied.Status);

        // Corrupt file must fail with Unavailable and keep exact corrupt bytes
        string aiFile = Path.Combine(_aiDir, "MSFT.Daily.ai.json");
        byte[] corruptBytes = System.Text.Encoding.UTF8.GetBytes("{corrupt json");
        await File.WriteAllBytesAsync(aiFile, corruptBytes);

        AiDrawingWriteResult unavailable = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { validOp });
        Assert.Equal(AiDrawingWriteStatus.Unavailable, unavailable.Status);
        Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(aiFile));
    }

    [Fact]
    public async Task MarksRetrospectiveWhenAfterAsOf_AndGuardsConcurrentContentionAndCancellation()
    {
        using var shortTimeoutService = new AiDrawingWriteService(_aiDir) { LockTimeoutMs = 150 };
        string lockPath = Path.Combine(_aiDir, "MSFT.Daily.ai.json.lock");
        using (var heldLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var op = new AiDrawingWriteOperation(
                AiDrawingOperationKind.Create,
                Guid.NewGuid(),
                DrawingValueCatalog.HorizontalLineName,
                PanelKey.Main,
                DrawingCoordinateKind.UtcTime,
                new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 200m) },
                null,
                MakeEvidence(new DateOnly(2026, 1, 15)));

            AiDrawingWriteResult busy = await shortTimeoutService.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { op });
            Assert.Equal(AiDrawingWriteStatus.Busy, busy.Status);
        }

        // Retrospective AsOf detection
        using var service = new AiDrawingWriteService(_aiDir);
        var retroOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            Guid.NewGuid(),
            DrawingValueCatalog.HorizontalLineName,
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 200m) },
            null,
            MakeEvidence(new DateOnly(2026, 1, 15)));

        AiDrawingWriteResult retroResult = await service.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { retroOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, retroResult.Status);
        Assert.True(retroResult.IsRetrospective);

        // Pre-swap cancellation leaves existing document byte-identical
        string aiFile = Path.Combine(_aiDir, "MSFT.Daily.ai.json");
        byte[] beforeCancel = await File.ReadAllBytesAsync(aiFile);
        using var cts = new CancellationTokenSource();
        using var cancellingService = new AiDrawingWriteService(_aiDir)
        {
            BeforeAtomicSwap = () => cts.Cancel(),
        };

        var op2 = retroOp with { ObjectId = Guid.NewGuid() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancellingService.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 1, "Mcp", new[] { op2 }, cancellationToken: cts.Token));
        Assert.Equal(beforeCancel, await File.ReadAllBytesAsync(aiFile));
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class AiDrawingAdoptionServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_ai_adopt_test_" + Guid.NewGuid().ToString("N"));
    private readonly string _aiDir;

    public AiDrawingAdoptionServiceTests()
    {
        _aiDir = Path.Combine(_root, "AI");
        Directory.CreateDirectory(_aiDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task AdoptToUserLayer_CreatesIndependentUserCopyAndBlocksSubsequentAiMutation()
    {
        using var writeService = new AiDrawingWriteService(_aiDir);
        var adoptionService = new AiDrawingAdoptionService(writeService);
        var manager = new ChartObjectManager();

        Guid aiId = Guid.NewGuid();
        var evidence = new AiEvidenceMetadata("ai", "Support zone", Array.Empty<string>(), null, false, DateTime.UtcNow, DateTime.UtcNow);
        var createOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            aiId,
            nameof(HorizontalLineObject),
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 250m) },
            null,
            evidence);

        AiDrawingWriteResult created = await writeService.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { createOp });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, created.Status);

        AiDrawingAdoptionOutcome outcome = await adoptionService.AdoptToUserLayerAsync(
            "MSFT",
            TimeFrame.D1,
            DrawingContextNames.Standard,
            aiId,
            manager);

        Assert.True(outcome.IsSuccess);
        Assert.NotNull(outcome.AdoptedUserObjectId);
        Assert.NotEqual(aiId, outcome.AdoptedUserObjectId!.Value);
        Assert.Equal(aiId, outcome.Lineage!.SourceAiObjectId);
        Assert.Equal(1, outcome.Lineage.SourceAiRevision);

        IChartObject copiedObj = Assert.Single(manager.GetSnapshot()[ChartDrawingContextType.Standard]);
        Assert.Equal(outcome.AdoptedUserObjectId.Value, copiedObj.Id);
        Assert.Equal(250m, copiedObj.Points[0].Price);

        // AI cannot mutate adopted source or user copy
        var mutateAdopted = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Update,
            aiId,
            Points: new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 300m) },
            Evidence: evidence);

        AiDrawingWriteResult blocked = await writeService.ApplyBatchAsync(
            "MSFT",
            TimeFrame.D1,
            DrawingContextNames.Standard,
            outcome.AiDocumentRevision,
            "Mcp",
            new[] { mutateAdopted });
        Assert.Equal(AiDrawingWriteStatus.AlreadyDecided, blocked.Status);
        Assert.Equal(250m, copiedObj.Points[0].Price);
    }

    [Fact]
    public async Task RejectProposal_RecordsRejectionAndPreventsAiMutation()
    {
        using var writeService = new AiDrawingWriteService(_aiDir);
        var adoptionService = new AiDrawingAdoptionService(writeService);

        Guid aiId = Guid.NewGuid();
        var evidence = new AiEvidenceMetadata("ai", "Trend", Array.Empty<string>(), null, false, DateTime.UtcNow, DateTime.UtcNow);
        var createOp = new AiDrawingWriteOperation(
            AiDrawingOperationKind.Create,
            aiId,
            nameof(HorizontalLineObject),
            PanelKey.Main,
            DrawingCoordinateKind.UtcTime,
            new[] { DrawingStoredPoint.CreateUtc(new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 100m) },
            null,
            evidence);

        await writeService.ApplyBatchAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, 0, "Mcp", new[] { createOp });

        AiDrawingAdoptionOutcome rejected = await adoptionService.RejectProposalAsync("MSFT", TimeFrame.D1, DrawingContextNames.Standard, aiId);
        Assert.True(rejected.IsSuccess);

        var deleteRejected = new AiDrawingWriteOperation(AiDrawingOperationKind.Delete, aiId, Evidence: evidence);
        AiDrawingWriteResult blocked = await writeService.ApplyBatchAsync(
            "MSFT",
            TimeFrame.D1,
            DrawingContextNames.Standard,
            rejected.AiDocumentRevision,
            "Mcp",
            new[] { deleteRejected });
        Assert.Equal(AiDrawingWriteStatus.AlreadyDecided, blocked.Status);
    }
}

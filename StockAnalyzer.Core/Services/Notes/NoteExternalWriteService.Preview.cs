using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>The single-operation projection; contains no Note payload, revision or generated identifier.</summary>
public sealed record NoteWritePreview(NoteWriteStatus Status, IReadOnlyList<string> ChangedFields);

/// <summary>Previews from one read-only snapshot. The later writer must recheck its own transaction.</summary>
public interface INoteSinglePreviewService
{
    Task<NoteWritePreview> PreviewCreateAsync(NoteCreateRequest request, CancellationToken ct = default);
    Task<NoteWritePreview> PreviewUpdateAsync(NoteUpdateRequest request, CancellationToken ct = default);
    Task<NoteWritePreview> PreviewDeleteAsync(Guid id, string expectedRevision, CancellationToken ct = default);
}

public sealed partial class NoteExternalWriteService
{
    private static NoteWritePreview NoChanges(NoteWriteStatus status) => new(status, Array.Empty<string>());

    public Task<NoteWritePreview> PreviewCreateAsync(NoteCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Encoding.UTF8.GetByteCount(request.Body) > NoteRepository.BodyHardLimitUtf8Bytes)
            return Task.FromResult(NoChanges(NoteWriteStatus.InvalidArgument));
        return RunReadOnlyAsync(async (connection, snapshot) =>
        {
            var decision = await PlanCreateAsync(connection, snapshot, request, request.NoteId, ct).ConfigureAwait(false);
            if (decision.Status != NoteWriteStatus.Created) return NoChanges(decision.Status);
            await VerifyMutationStorageAsync(connection, snapshot, softDeleteOnly: false, ct).ConfigureAwait(false);
            // Keep wire names in ordinal order.
            var fields = new List<string>(5) { "body" };
            if (request.CatalystDate is not null) fields.Add(NoteClearFields.CatalystDate);
            if (request.ChartAnchorDate is not null) fields.Add(NoteClearFields.ChartAnchorDate);
            if (request.ChartTimeframe is not null) fields.Add(NoteClearFields.ChartTimeFrame);
            if (request.RelatedTicker is not null) fields.Add(NoteClearFields.RelatedTicker);
            return new NoteWritePreview(decision.Status, fields);
        }, NoChanges, ct);
    }

    // Bind the projected mutation's columns in the same snapshot without reading rows, generating
    // an ID, preparing DML or taking a writer slot. Do not probe storage for idempotent/rejected decisions.
    private static async Task VerifyMutationStorageAsync(SqliteConnection connection, SqliteTransaction snapshot, bool softDeleteOnly, CancellationToken ct)
    {
        const string journal = "j.NoteId,j.Operation,j.ClientName,j.ChangedAt,j.TickerBefore,j.TickerAfter,j.RowBeforeJson";
        using var shape = connection.CreateCommand();
        shape.Transaction = snapshot;
        shape.CommandText = softDeleteOnly
            ? "SELECT n.Id,n.IsDeleted," + journal + " FROM Notes n CROSS JOIN NoteExternalChanges j LIMIT 0;"
            : """
                SELECT n.Id,n.Body,n.CreatedAt,n.UpdatedAt,n.ChartAnchorDate,n.ChartTimeframe,
                       n.RelatedTicker,n.HashtagsJson,n.AttachmentIdsJson,n.LinkUrlsJson,n.IsPinned,n.IsDeleted,
                       n.QuotedNoteId,n.ParentNoteId,n.CatalystDate,n.NormalizedBody,n.CanonicalTicker,
                       n.CreatedAtUtcTicks,n.UpdatedAtUtcTicks,h.NoteId,h.NormalizedTag,f.NormalizedBody,
                """ + journal + " FROM Notes n CROSS JOIN NoteHashtags h CROSS JOIN NotesFts f CROSS JOIN NoteExternalChanges j LIMIT 0;";
        await shape.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    private static async Task<NoteWriteResult> PlanCreateAsync(SqliteConnection connection, SqliteTransaction tx,
        NoteCreateRequest request, Guid? id, CancellationToken ct)
    {
        if (id is not { } key) return new(NoteWriteStatus.Created, null); // No generated ID during preview.
        var old = await NoteRepository.ReadByIdAsync(connection, tx, key, ct).ConfigureAwait(false);
        bool createdHere = old?.IsDeleted != true && (old is not null || request.NoteId.HasValue)
            && await IsCreatedHereAsync(connection, tx, key, ct).ConfigureAwait(false);
        return DecideCreate(old, createdHere, request);
    }

    private static NoteWriteResult DecideCreate(Note? old, bool createdHere, NoteCreateRequest request)
    {
        if (old is null) return createdHere ? Failed(NoteWriteStatus.Conflict) : new(NoteWriteStatus.Created, null);
        return !old.IsDeleted && createdHere && Matches(old, request)
            ? new(NoteWriteStatus.AlreadyExists, old) : Failed(NoteWriteStatus.Conflict);
    }

    public Task<NoteWritePreview> PreviewUpdateAsync(NoteUpdateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Body is not null && Encoding.UTF8.GetByteCount(request.Body) > NoteRepository.BodyHardLimitUtf8Bytes)
            return Task.FromResult(NoChanges(NoteWriteStatus.InvalidArgument));
        return RunReadOnlyAsync(async (connection, snapshot) =>
        {
            var (decision, previous) = await PlanUpdateAsync(connection, snapshot, request, ct).ConfigureAwait(false);
            if (decision.Status != NoteWriteStatus.Updated) return NoChanges(decision.Status);
            await VerifyMutationStorageAsync(connection, snapshot, softDeleteOnly: false, ct).ConfigureAwait(false);
            var old = previous!;
            var next = decision.Note!;
            var fields = new List<string>(5);
            if (old.Body != next.Body) fields.Add("body");
            if (old.CatalystDate?.Date != next.CatalystDate?.Date) fields.Add(NoteClearFields.CatalystDate);
            if (old.ChartAnchorDate != next.ChartAnchorDate) fields.Add(NoteClearFields.ChartAnchorDate);
            if (old.ChartTimeframe != next.ChartTimeframe) fields.Add(NoteClearFields.ChartTimeFrame);
            if (old.RelatedTicker != next.RelatedTicker) fields.Add(NoteClearFields.RelatedTicker);
            return new NoteWritePreview(decision.Status, fields);
        }, NoChanges, ct);
    }

    private async Task<(NoteWriteResult Decision, Note? Previous)> PlanUpdateAsync(SqliteConnection connection,
        SqliteTransaction tx, NoteUpdateRequest request, CancellationToken ct)
    {
        var old = await NoteRepository.ReadByIdAsync(connection, tx, request.NoteId, ct).ConfigureAwait(false);
        bool allowed = old is { IsDeleted: false } && await MayModifyAsync(connection, tx, old.Id, ct).ConfigureAwait(false);
        return (DecideUpdate(old, allowed, request), old);
    }

    private static NoteWriteResult DecideUpdate(Note? old, bool allowed, NoteUpdateRequest request)
    {
        if (old is null) return Failed(NoteWriteStatus.NotFound);
        if (old.IsDeleted) return Failed(NoteWriteStatus.InTrash);
        if (!allowed) return Failed(NoteWriteStatus.Forbidden);
        if (request.Body is not null && !ImageTokenIds(request.Body).SetEquals(ImageTokenIds(old.Body))) return Failed(NoteWriteStatus.ImageTokenViolation);
        var updated = NoteDerivedFields.Apply(old with
        {
            Body = request.Body ?? old.Body,
            RelatedTicker = Merge(request.ClearFields, NoteClearFields.RelatedTicker, request.RelatedTicker, old.RelatedTicker),
            CatalystDate = Merge(request.ClearFields, NoteClearFields.CatalystDate, request.CatalystDate, old.CatalystDate),
            ChartAnchorDate = Merge(request.ClearFields, NoteClearFields.ChartAnchorDate, request.ChartAnchorDate, old.ChartAnchorDate),
            ChartTimeframe = Merge(request.ClearFields, NoteClearFields.ChartTimeFrame, request.ChartTimeframe, old.ChartTimeframe),
        });

        if (SameEditableValues(updated, old)) return new(NoteWriteStatus.Unchanged, old);
        return string.Equals(request.ExpectedRevision, NoteRevision.Of(old), StringComparison.Ordinal)
            ? new(NoteWriteStatus.Updated, updated) : Failed(NoteWriteStatus.Conflict);
    }

    public Task<NoteWritePreview> PreviewDeleteAsync(Guid id, string expectedRevision, CancellationToken ct = default)
        => RunReadOnlyAsync(async (connection, snapshot) =>
        {
            var decision = await PlanDeleteAsync(connection, snapshot, id, expectedRevision, ct).ConfigureAwait(false);
            if (decision.Status != NoteWriteStatus.Deleted) return NoChanges(decision.Status);
            await VerifyMutationStorageAsync(connection, snapshot, softDeleteOnly: true, ct).ConfigureAwait(false);
            return new NoteWritePreview(decision.Status, new[] { "isDeleted" });
        }, NoChanges, ct);

    private async Task<NoteWriteResult> PlanDeleteAsync(SqliteConnection connection, SqliteTransaction tx,
        Guid id, string revision, CancellationToken ct)
    {
        var old = await NoteRepository.ReadByIdAsync(connection, tx, id, ct).ConfigureAwait(false);
        bool allowed = old is not null && await MayModifyAsync(connection, tx, id, ct).ConfigureAwait(false);
        return DecideDelete(old, allowed, revision);
    }

    private static NoteWriteResult DecideDelete(Note? old, bool allowed, string revision)
    {
        if (old is null) return Failed(NoteWriteStatus.NotFound);
        if (!allowed) return Failed(NoteWriteStatus.Forbidden);
        if (old.IsDeleted) return new(NoteWriteStatus.AlreadyDeleted, old);
        return string.Equals(revision, NoteRevision.Of(old), StringComparison.Ordinal)
            ? new(NoteWriteStatus.Deleted, old) : Failed(NoteWriteStatus.Conflict);
    }
}

using System;
using System.Linq;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Pure 11-step per-item decision function for <c>sa_upsert_notes_bulk</c>.
/// Shared by both real execution and <c>dryRun</c> so the two can never diverge.
/// </summary>
public static class NoteBulkPlanner
{
    public static NoteBulkDecision Decide(
        Note? existing,
        bool createdHere,
        bool mayModify,
        NoteBulkItem item,
        bool allowOverwriteWithoutRevision)
    {
        ArgumentNullException.ThrowIfNull(item);

        // 1. Retired id (permanently deleted note created through MCP)
        if (existing is null && createdHere)
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.Conflict, NoteBulkWire.Reasons.RetiredNoteId);
        }

        // 2. New note cannot carry [[note-image:...]] tokens (parity with sa_create_note)
        if (existing is null && NoteImageTokenExtractor.Tokenize(item.Body).Any(token => token.AttachmentId.HasValue))
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.InvalidArgument, NoteBulkWire.Reasons.ImageTokenViolation);
        }

        // 3. Create
        if (existing is null)
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.Created);
        }

        // 4. Trashed note cannot be updated
        if (existing.IsDeleted)
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.Conflict, NoteBulkWire.Reasons.InTrash);
        }

        // 5. Permission gate (app note without AllowModifyAppNotes)
        if (!mayModify)
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.Forbidden);
        }

        // 6. Existing note image-token set cannot change (parity with sa_update_note)
        if (!NoteExternalWriteService.ImageTokenIds(item.Body).SetEquals(NoteExternalWriteService.ImageTokenIds(existing.Body)))
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.InvalidArgument, NoteBulkWire.Reasons.ImageTokenViolation);
        }

        // 7. Compute merged target note (same merge + derived fields as UpdateAsync)
        var merged = NoteDerivedFields.Apply(existing with
        {
            Body = item.Body,
            RelatedTicker = NoteExternalWriteService.Merge(item.ClearFields, NoteClearFields.RelatedTicker, item.RelatedTicker, existing.RelatedTicker),
            CatalystDate = NoteExternalWriteService.Merge(item.ClearFields, NoteClearFields.CatalystDate, item.CatalystDate, existing.CatalystDate),
            ChartAnchorDate = NoteExternalWriteService.Merge(item.ClearFields, NoteClearFields.ChartAnchorDate, item.ChartAnchorDate, existing.ChartAnchorDate),
            ChartTimeframe = NoteExternalWriteService.Merge(item.ClearFields, NoteClearFields.ChartTimeFrame, item.ChartTimeframe, existing.ChartTimeframe),
        });

        // 8. No editable change -> unchanged regardless of expectedRevision
        if (NoteExternalWriteService.SameEditableValues(merged, existing))
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.Unchanged, MergedNote: existing);
        }

        // 9. Explicit revision mismatch
        if (item.ExpectedRevision is not null
            && !string.Equals(item.ExpectedRevision, NoteRevision.Of(existing), StringComparison.Ordinal))
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.Conflict, NoteBulkWire.Reasons.RevisionMismatch);
        }

        // 10. Omitted revision requires explicit allowOverwriteWithoutRevision opt-in
        if (item.ExpectedRevision is null && !allowOverwriteWithoutRevision)
        {
            return new NoteBulkDecision(NoteBulkDecisionKind.Conflict, NoteBulkWire.Reasons.RevisionRequired);
        }

        // 11. Update
        return new NoteBulkDecision(NoteBulkDecisionKind.Updated, MergedNote: merged);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services;

internal sealed record PortfolioJournalRow(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("executedAtUtc")] string ExecutedAtUtc,
    [property: JsonPropertyName("type")] int Type,
    [property: JsonPropertyName("ticker")] string? Ticker,
    [property: JsonPropertyName("quantity")] decimal Quantity,
    [property: JsonPropertyName("pricePerUnit")] decimal PricePerUnit,
    [property: JsonPropertyName("cashAmount")] decimal CashAmount,
    [property: JsonPropertyName("fee")] decimal Fee,
    [property: JsonPropertyName("notes")] string? Notes,
    [property: JsonPropertyName("targetPrice")] decimal? TargetPrice,
    [property: JsonPropertyName("stopLoss")] decimal? StopLoss,
    [property: JsonPropertyName("relatedTransactionId")] Guid? RelatedTransactionId,
    [property: JsonPropertyName("priceAmount")] decimal PriceAmount,
    [property: JsonPropertyName("priceCurrency")] string PriceCurrency,
    [property: JsonPropertyName("commissionAmount")] decimal CommissionAmount,
    [property: JsonPropertyName("commissionCurrency")] string CommissionCurrency,
    [property: JsonPropertyName("rate")] decimal? Rate,
    [property: JsonPropertyName("rateBase")] string? RateBase,
    [property: JsonPropertyName("rateQuote")] string? RateQuote)
{
    public static PortfolioJournalRow FromTransaction(Transaction tx) => new(
        Id: tx.Id,
        ExecutedAtUtc: PortfolioTransactionRules.TruncateToMicrosecondsUtc(tx.ExecutedAt).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture),
        Type: (int)tx.Type,
        Ticker: tx.Ticker,
        Quantity: UserPortfolioRepository.ToStoredDecimal(tx.Quantity),
        PricePerUnit: UserPortfolioRepository.ToStoredDecimal(tx.PricePerUnit),
        CashAmount: UserPortfolioRepository.ToStoredDecimal(tx.CashAmount),
        Fee: UserPortfolioRepository.ToStoredDecimal(tx.Fee),
        Notes: tx.Notes,
        TargetPrice: tx.TargetPrice.HasValue ? UserPortfolioRepository.ToStoredDecimal(tx.TargetPrice.Value) : null,
        StopLoss: tx.StopLoss.HasValue ? UserPortfolioRepository.ToStoredDecimal(tx.StopLoss.Value) : null,
        RelatedTransactionId: tx.RelatedTransactionId,
        PriceAmount: UserPortfolioRepository.ToStoredDecimal(tx.Price.Amount),
        PriceCurrency: tx.Price.Currency.Value,
        CommissionAmount: UserPortfolioRepository.ToStoredDecimal(tx.Commission.Amount),
        CommissionCurrency: tx.Commission.Currency.Value,
        Rate: tx.AppliedRate.HasValue ? UserPortfolioRepository.ToStoredDecimal(tx.AppliedRate.Value.Rate) : null,
        RateBase: tx.AppliedRate?.BaseCurrency.Value,
        RateQuote: tx.AppliedRate?.QuoteCurrency.Value);
}

internal sealed record PortfolioExternalChangeEntry(
    [property: JsonPropertyName("seq")] long Seq,
    [property: JsonPropertyName("transactionId")] Guid TransactionId,
    [property: JsonPropertyName("operation")] string Operation,
    [property: JsonPropertyName("clientName")] string? ClientName,
    [property: JsonPropertyName("changedAtUtc")] string ChangedAtUtc,
    [property: JsonPropertyName("before")] PortfolioJournalRow? Before);

internal sealed record PortfolioJournalOwnershipSummary(
    [property: JsonPropertyName("transactionId")] Guid TransactionId,
    [property: JsonPropertyName("createdExternally")] bool CreatedExternally,
    [property: JsonPropertyName("deletedExternally")] bool DeletedExternally,
    [property: JsonPropertyName("lastSeq")] long LastSeq);

internal sealed record PortfolioExternalChangeJournalDocument(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("entries")] List<PortfolioExternalChangeEntry> Entries,
    [property: JsonPropertyName("highWaterSeq")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? HighWaterSeq = null,
    [property: JsonPropertyName("ownershipSummary")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<PortfolioJournalOwnershipSummary>? OwnershipSummary = null);

internal sealed record PortfolioJournalRetentionOutcome(
    PortfolioExternalChangeJournalDocument Document,
    IReadOnlyList<PortfolioExternalChangeEntry> ArchivedEntries,
    bool ThresholdExceeded,
    bool ExceededAfterPrune,
    bool CannotShrinkFurther,
    int EntryCount,
    int SerializedBytes);

internal static class PortfolioExternalChangeJournal
{
    internal const int CurrentVersion = 1;
    internal const string AddOperation = "add";
    internal const string UpdateOperation = "update";
    internal const string DeleteOperation = "delete";

    private static readonly UTF8Encoding BomFreeUtf8 = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task<PortfolioExternalChangeJournalDocument> LoadAsync(string journalPath, CancellationToken ct)
    {
        if (!File.Exists(journalPath))
        {
            return new PortfolioExternalChangeJournalDocument(CurrentVersion, new List<PortfolioExternalChangeEntry>());
        }

        try
        {
            await using var stream = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read, AtomicJsonFile.StreamBufferSize, useAsync: true);
            var doc = await JsonSerializer.DeserializeAsync<PortfolioExternalChangeJournalDocument>(stream, JsonOptions, ct).ConfigureAwait(false);
            if (doc is null || doc.Version != CurrentVersion || doc.Entries is null || doc.HighWaterSeq is < 0)
            {
                throw new DataUnavailableException("The external portfolio change journal has an unsupported version or structure.");
            }

            foreach (var entry in doc.Entries)
            {
                if (entry is null || entry.Seq <= 0 || entry.TransactionId == Guid.Empty || string.IsNullOrEmpty(entry.Operation))
                {
                    throw new DataUnavailableException("The external portfolio change journal contains an invalid entry.");
                }
            }

            if (doc.OwnershipSummary is not null)
            {
                foreach (var summary in doc.OwnershipSummary)
                {
                    if (summary is null || summary.TransactionId == Guid.Empty || summary.LastSeq <= 0)
                    {
                        throw new DataUnavailableException("The external portfolio change journal contains an invalid ownership summary.");
                    }
                }
            }

            return doc;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DataUnavailableException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw new DataUnavailableException("The external portfolio change journal cannot be read.", ex);
        }
    }

    public static PortfolioExternalChangeJournalDocument WithEntry(
        PortfolioExternalChangeJournalDocument current,
        Guid transactionId,
        string operation,
        string? clientName,
        DateTimeOffset changedAtUtc,
        Transaction? before)
    {
        long nextSeq = Math.Max(current.HighWaterSeq ?? 0L, 0L);
        foreach (var entry in current.Entries)
        {
            if (entry.Seq > nextSeq)
            {
                nextSeq = entry.Seq;
            }
        }

        if (current.OwnershipSummary is not null)
        {
            foreach (var summary in current.OwnershipSummary)
            {
                if (summary.LastSeq > nextSeq)
                {
                    nextSeq = summary.LastSeq;
                }
            }
        }

        nextSeq += 1;

        var nextEntries = new List<PortfolioExternalChangeEntry>(current.Entries.Count + 1);
        nextEntries.AddRange(current.Entries);
        nextEntries.Add(new PortfolioExternalChangeEntry(
            Seq: nextSeq,
            TransactionId: transactionId,
            Operation: operation,
            ClientName: clientName,
            ChangedAtUtc: PortfolioTransactionRules.TruncateToMicrosecondsUtc(changedAtUtc).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture),
            Before: before is null ? null : PortfolioJournalRow.FromTransaction(before)));

        return new PortfolioExternalChangeJournalDocument(CurrentVersion, nextEntries, current.HighWaterSeq, current.OwnershipSummary);
    }

    public static bool IsAtMinimumOverSoftLimit(
        PortfolioExternalChangeJournalDocument document,
        PortfolioWriteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);

        return settings.MaxJournalBytes.HasValue
            && settings.JournalOverflowAction == PortfolioJournalOverflowAction.Archive
            && document.Entries.Count <= 1
            && MeasureUtf8Bytes(document) > settings.MaxJournalBytes.Value;
    }

    public static PortfolioJournalRetentionOutcome ApplyRetention(
        PortfolioExternalChangeJournalDocument document,
        PortfolioWriteSettings settings,
        bool priorAtMinimumOverSoftLimit = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.MaxJournalEntries.HasValue && !settings.MaxJournalBytes.HasValue)
        {
            return new PortfolioJournalRetentionOutcome(
                document, Array.Empty<PortfolioExternalChangeEntry>(), false, false, false, document.Entries.Count, 0);
        }

        int initialBytes = settings.MaxJournalBytes.HasValue ? MeasureUtf8Bytes(document) : 0;
        bool overEntries = settings.MaxJournalEntries.HasValue && document.Entries.Count > settings.MaxJournalEntries.Value;
        bool overBytes = settings.MaxJournalBytes.HasValue && initialBytes > settings.MaxJournalBytes.Value;

        if (!overEntries && !overBytes)
        {
            return new PortfolioJournalRetentionOutcome(
                document, Array.Empty<PortfolioExternalChangeEntry>(), false, false, false, document.Entries.Count, initialBytes);
        }

        if (settings.JournalOverflowAction == PortfolioJournalOverflowAction.Warn)
        {
            return new PortfolioJournalRetentionOutcome(
                document, Array.Empty<PortfolioExternalChangeEntry>(), true, true, false, document.Entries.Count, initialBytes);
        }

        if (document.Entries.Count <= 1)
        {
            // Cannot prune below the newest entry; suppress repeated archive writes and warning loops.
            return new PortfolioJournalRetentionOutcome(
                document, Array.Empty<PortfolioExternalChangeEntry>(), true, overBytes, true, document.Entries.Count, initialBytes);
        }

        List<PortfolioExternalChangeEntry> ordered = IsAscendingBySeq(document.Entries)
            ? new List<PortfolioExternalChangeEntry>(document.Entries)
            : document.Entries.OrderBy(e => e.Seq).ToList();

        var baseOwnership = new Dictionary<Guid, PortfolioJournalOwnershipSummary>();
        if (document.OwnershipSummary is not null)
        {
            foreach (var summary in document.OwnershipSummary)
            {
                baseOwnership[summary.TransactionId] = summary;
            }
        }

        long baseHighWater = document.HighWaterSeq ?? 0L;
        int minPopForEntries = settings.MaxJournalEntries.HasValue
            ? Math.Max(0, ordered.Count - Math.Max(1, settings.MaxJournalEntries.Value))
            : 0;
        int maxPop = ordered.Count - 1;
        int popCount = Math.Min(minPopForEntries, maxPop);

        if (settings.MaxJournalBytes.HasValue)
        {
            long maxBytes = settings.MaxJournalBytes.Value;
            var candidateAtMin = BuildPrunedDocument(ordered, popCount, baseHighWater, baseOwnership);
            if (MeasureUtf8Bytes(candidateAtMin) > maxBytes)
            {
                if (popCount >= maxPop)
                {
                    popCount = maxPop;
                }
                else
                {
                    var candidateAtMax = BuildPrunedDocument(ordered, maxPop, baseHighWater, baseOwnership);
                    if (MeasureUtf8Bytes(candidateAtMax) > maxBytes)
                    {
                        popCount = maxPop;
                    }
                    else
                    {
                        int lo = popCount + 1;
                        int hi = maxPop;
                        while (lo < hi)
                        {
                            int mid = lo + (hi - lo) / 2;
                            var probe = BuildPrunedDocument(ordered, mid, baseHighWater, baseOwnership);
                            if (MeasureUtf8Bytes(probe) <= maxBytes)
                            {
                                hi = mid;
                            }
                            else
                            {
                                lo = mid + 1;
                            }
                        }

                        popCount = lo;
                    }
                }
            }
        }

        if (popCount <= 0)
        {
            return new PortfolioJournalRetentionOutcome(
                document, Array.Empty<PortfolioExternalChangeEntry>(), true, overBytes, true, document.Entries.Count, initialBytes);
        }

        var archived = ordered.GetRange(0, popCount);
        var nextDoc = BuildPrunedDocument(ordered, popCount, baseHighWater, baseOwnership);
        int finalBytes = settings.MaxJournalBytes.HasValue ? MeasureUtf8Bytes(nextDoc) : 0;
        bool exceededAfterPrune = settings.MaxJournalBytes.HasValue && finalBytes > settings.MaxJournalBytes.Value;
        bool suppressWarning = exceededAfterPrune && priorAtMinimumOverSoftLimit && nextDoc.Entries.Count <= 1;

        return new PortfolioJournalRetentionOutcome(
            nextDoc, archived, true, exceededAfterPrune, suppressWarning, nextDoc.Entries.Count, finalBytes);
    }

    public static async Task<Action?> AppendArchiveWithRollbackAsync(
        string archivePath,
        IReadOnlyList<PortfolioExternalChangeEntry> entries,
        CancellationToken ct)
    {
        if (entries.Count == 0)
        {
            return null;
        }

        string? dir = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        bool existedBefore = File.Exists(archivePath);
        long preAppendLength = existedBefore ? new FileInfo(archivePath).Length : 0L;

        try
        {
            await using var stream = new FileStream(
                archivePath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read,
                AtomicJsonFile.StreamBufferSize,
                useAsync: true);
            await using var writer = new StreamWriter(stream, BomFreeUtf8, AtomicJsonFile.StreamBufferSize, leaveOpen: true);

            for (int i = 0; i < entries.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string line = JsonSerializer.Serialize(entries[i], JsonOptions);
                await writer.WriteAsync(line).ConfigureAwait(false);
                await writer.WriteAsync('\n').ConfigureAwait(false);
            }

            await writer.FlushAsync(ct).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            RollbackArchiveBestEffort(archivePath, existedBefore, preAppendLength);
            throw;
        }

        return () => RollbackArchiveBestEffort(archivePath, existedBefore, preAppendLength);
    }

    private static void RollbackArchiveBestEffort(string archivePath, bool existedBefore, long preAppendLength)
    {
        try
        {
            if (!existedBefore)
            {
                if (File.Exists(archivePath))
                {
                    File.Delete(archivePath);
                }
                return;
            }

            if (File.Exists(archivePath))
            {
                using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Write, FileShare.None);
                if (stream.Length > preAppendLength)
                {
                    stream.SetLength(preAppendLength);
                    stream.Flush(flushToDisk: true);
                }
            }
        }
        catch
        {
            // Best-effort rollback on pre-swap/swap failure.
        }
    }

    public static async Task WriteTempAsync(string tempPath, PortfolioExternalChangeJournalDocument document, CancellationToken ct)
    {
        string? dir = Path.GetDirectoryName(tempPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, AtomicJsonFile.StreamBufferSize, useAsync: true);
        await JsonSerializer.SerializeAsync(stream, document, JsonOptions, ct).ConfigureAwait(false);
    }

    private static bool IsAscendingBySeq(List<PortfolioExternalChangeEntry> entries)
    {
        for (int i = 1; i < entries.Count; i++)
        {
            if (entries[i].Seq < entries[i - 1].Seq)
            {
                return false;
            }
        }

        return true;
    }

    private static int MeasureUtf8Bytes(PortfolioExternalChangeJournalDocument doc)
        => JsonSerializer.SerializeToUtf8Bytes(doc, JsonOptions).Length;

    private static PortfolioExternalChangeJournalDocument BuildPrunedDocument(
        List<PortfolioExternalChangeEntry> ordered,
        int popCount,
        long baseHighWater,
        Dictionary<Guid, PortfolioJournalOwnershipSummary> baseOwnership)
    {
        var map = new Dictionary<Guid, PortfolioJournalOwnershipSummary>(baseOwnership);
        long highWater = baseHighWater;
        for (int i = 0; i < popCount; i++)
        {
            PortfolioExternalChangeEntry entry = ordered[i];
            if (entry.Seq > highWater)
            {
                highWater = entry.Seq;
            }

            bool isAdd = string.Equals(entry.Operation, AddOperation, StringComparison.Ordinal);
            bool isDelete = string.Equals(entry.Operation, DeleteOperation, StringComparison.Ordinal);

            if (map.TryGetValue(entry.TransactionId, out var existing))
            {
                map[entry.TransactionId] = new PortfolioJournalOwnershipSummary(
                    entry.TransactionId,
                    existing.CreatedExternally || isAdd,
                    existing.DeletedExternally || isDelete,
                    Math.Max(existing.LastSeq, entry.Seq));
            }
            else
            {
                map[entry.TransactionId] = new PortfolioJournalOwnershipSummary(
                    entry.TransactionId,
                    isAdd,
                    isDelete,
                    entry.Seq);
            }
        }

        var remaining = ordered.GetRange(popCount, ordered.Count - popCount);
        var summaryList = map.Count == 0
            ? null
            : map.Values.OrderBy(s => s.LastSeq).ThenBy(s => s.TransactionId).ToList();

        return new PortfolioExternalChangeJournalDocument(
            CurrentVersion,
            remaining,
            highWater > 0 ? highWater : null,
            summaryList);
    }
}

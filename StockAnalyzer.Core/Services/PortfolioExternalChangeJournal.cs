using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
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

internal sealed record PortfolioExternalChangeJournalDocument(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("entries")] List<PortfolioExternalChangeEntry> Entries);

internal static class PortfolioExternalChangeJournal
{
    internal const int CurrentVersion = 1;
    internal const string AddOperation = "add";
    internal const string UpdateOperation = "update";
    internal const string DeleteOperation = "delete";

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
            if (doc is null || doc.Version != CurrentVersion || doc.Entries is null)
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
        long nextSeq = 1;
        foreach (var entry in current.Entries)
        {
            if (entry.Seq >= nextSeq)
            {
                nextSeq = entry.Seq + 1;
            }
        }

        var nextEntries = new List<PortfolioExternalChangeEntry>(current.Entries.Count + 1);
        nextEntries.AddRange(current.Entries);
        nextEntries.Add(new PortfolioExternalChangeEntry(
            Seq: nextSeq,
            TransactionId: transactionId,
            Operation: operation,
            ClientName: clientName,
            ChangedAtUtc: PortfolioTransactionRules.TruncateToMicrosecondsUtc(changedAtUtc).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture),
            Before: before is null ? null : PortfolioJournalRow.FromTransaction(before)));

        return new PortfolioExternalChangeJournalDocument(CurrentVersion, nextEntries);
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
}

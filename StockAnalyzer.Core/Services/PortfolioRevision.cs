using System;
using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Deterministic SHA-256 revision token and same-value comparison for stored <see cref="Transaction"/> rows.
/// </summary>
public static class PortfolioRevision
{
    public static string Of(Transaction row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalArray(writer, row, includeIdentity: true);
        }

        byte[] hash = SHA256.HashData(buffer.WrittenSpan);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool HasSameValues(Transaction left, Transaction right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        var leftBuffer = new ArrayBufferWriter<byte>(256);
        using (var leftWriter = new Utf8JsonWriter(leftBuffer))
        {
            WriteCanonicalArray(leftWriter, left, includeIdentity: false);
        }

        var rightBuffer = new ArrayBufferWriter<byte>(256);
        using (var rightWriter = new Utf8JsonWriter(rightBuffer))
        {
            WriteCanonicalArray(rightWriter, right, includeIdentity: false);
        }

        return leftBuffer.WrittenSpan.SequenceEqual(rightBuffer.WrittenSpan);
    }

    private static void WriteCanonicalArray(Utf8JsonWriter writer, Transaction row, bool includeIdentity)
    {
        writer.WriteStartArray();
        if (includeIdentity)
        {
            writer.WriteStringValue(row.Id.ToString("D"));
        }

        DateTimeOffset executedAtUtc = PortfolioTransactionRules.TruncateToMicrosecondsUtc(row.ExecutedAt);
        writer.WriteStringValue(executedAtUtc.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture));
        writer.WriteNumberValue((int)row.Type);
        WriteNullableString(writer, row.Ticker);
        writer.WriteStringValue(FormatDecimal(row.Quantity));
        writer.WriteStringValue(FormatDecimal(row.PricePerUnit));
        writer.WriteStringValue(FormatDecimal(row.CashAmount));
        writer.WriteStringValue(FormatDecimal(row.Fee));
        WriteNullableString(writer, row.Notes);
        WriteNullableDecimal(writer, row.TargetPrice);
        WriteNullableDecimal(writer, row.StopLoss);

        if (includeIdentity)
        {
            WriteNullableString(writer, row.RelatedTransactionId?.ToString("D"));
        }

        writer.WriteStringValue(FormatDecimal(row.Price.Amount));
        writer.WriteStringValue(row.Price.Currency.Value);
        writer.WriteStringValue(FormatDecimal(row.Commission.Amount));
        writer.WriteStringValue(row.Commission.Currency.Value);
        WriteNullableDecimal(writer, row.AppliedRate?.Rate);
        WriteNullableString(writer, row.AppliedRate?.BaseCurrency.Value);
        WriteNullableString(writer, row.AppliedRate?.QuoteCurrency.Value);
        writer.WriteEndArray();
    }

    private static string FormatDecimal(decimal value)
        => UserPortfolioRepository.ToStoredDecimal(value).ToString("0.##########", CultureInfo.InvariantCulture);

    private static void WriteNullableString(Utf8JsonWriter writer, string? value)
    {
        if (value is null) writer.WriteNullValue();
        else writer.WriteStringValue(value);
    }

    private static void WriteNullableDecimal(Utf8JsonWriter writer, decimal? value)
    {
        if (value.HasValue) writer.WriteStringValue(FormatDecimal(value.Value));
        else writer.WriteNullValue();
    }
}

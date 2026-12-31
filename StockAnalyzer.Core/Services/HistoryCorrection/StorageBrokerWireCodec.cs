using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Bounded framing, duplicate-JSON-key rejection, and canonical SHA-256 digest helpers for storage broker IPC.
/// </summary>
public static class StorageBrokerWireCodec
{
    public const int MaxFrameBytes = 1_048_576;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        WriteIndented = false,
    };

    public static async Task WriteFrameAsync(Stream stream, byte[] utf8Payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(utf8Payload);
        if (utf8Payload.Length == 0 || utf8Payload.Length > MaxFrameBytes)
        {
            throw new InvalidDataException($"Broker IPC payload size {utf8Payload.Length} is out of bounds.");
        }

        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, utf8Payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(utf8Payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] header = new byte[4];
        int readHeader = await ReadExactOrEofAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (readHeader == 0)
        {
            return null;
        }

        if (readHeader < 4)
        {
            throw new EndOfStreamException("Truncated IPC frame header.");
        }

        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
        {
            throw new InvalidDataException($"Rejected IPC frame length {length}.");
        }

        byte[] payload = new byte[length];
        int readBody = await ReadExactOrEofAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        if (readBody != length)
        {
            throw new EndOfStreamException("Truncated IPC frame body.");
        }

        EnsureNoDuplicateJsonKeys(payload);
        return payload;
    }

    public static T DeserializeStrict<T>(byte[] utf8Json)
    {
        EnsureNoDuplicateJsonKeys(utf8Json);
        T? value = JsonSerializer.Deserialize<T>(utf8Json, JsonOptions);
        return value ?? throw new InvalidDataException($"Deserialized '{typeof(T).Name}' was null.");
    }

    public static T DeserializeStrict<T>(string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        return DeserializeStrict<T>(bytes);
    }

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);

    public static string ComputePlanDigest<T>(T canonicalPlan)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(canonicalPlan, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static void EnsureNoDuplicateJsonKeys(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 32,
        });

        var objectKeyStacks = new Stack<HashSet<string>>();
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    objectKeyStacks.Push(new HashSet<string>(StringComparer.Ordinal));
                    break;
                case JsonTokenType.EndObject:
                    if (objectKeyStacks.Count > 0) objectKeyStacks.Pop();
                    break;
                case JsonTokenType.PropertyName:
                    if (objectKeyStacks.Count > 0)
                    {
                        string name = reader.GetString() ?? string.Empty;
                        if (!objectKeyStacks.Peek().Add(name))
                        {
                            throw new InvalidDataException($"Duplicate JSON property '{name}' is prohibited.");
                        }
                    }
                    break;
            }
        }
    }

    private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                return total;
            }
            total += n;
        }
        return total;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.LiveChartIpc;

/// <summary>
/// Categorizes wire-level framing and JSON validation failures.
/// </summary>
public enum LiveChartWireProblem
{
    TooLong,
    Truncated,
    Malformed,
    DuplicateKey,
    VersionMismatch,
}

/// <summary>
/// Thrown when an incoming or outgoing IPC frame violates the strict Live Chart wire contract.
/// </summary>
public sealed class LiveChartWireException : Exception
{
    public LiveChartWireException(LiveChartWireProblem problem, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Problem = problem;
    }

    public LiveChartWireProblem Problem { get; }
}

/// <summary>
/// Strict UTF-8 (no BOM, LF-only, throw on invalid bytes) JSON line codec for the Live Chart IPC Bridge.
/// Rejects duplicate keys, comments, trailing commas, unmapped members, integer enums, and excessive depth.
/// </summary>
public static class LiveChartIpcWire
{
    public const byte LineFeed = (byte)'\n';
    public const byte CarriageReturn = (byte)'\r';

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonReaderOptions StrictReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = LiveChartIpcLimits.MaxJsonDepth,
    };

    /// <summary>Shared strict serializer options used across IPC requests, responses, and payloads.</summary>
    public static JsonSerializerOptions SerializerOptions { get; } = CreateSerializerOptions();

    public static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = LiveChartIpcLimits.MaxJsonDepth,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }

    /// <summary>Encodes a request envelope as strict UTF-8 JSON terminated by a single LF byte.</summary>
    public static byte[] EncodeRequest(LiveChartCommandRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PayloadJson is not null)
        {
            byte[] payloadBytes = StrictUtf8.GetBytes(request.PayloadJson);
            ValidatePayloadBytes(payloadBytes);
        }

        return EncodeFrame(request);
    }

    /// <summary>Encodes a response envelope as strict UTF-8 JSON terminated by a single LF byte.</summary>
    public static byte[] EncodeResponse(LiveChartCommandResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return EncodeFrame(response);
    }

    /// <summary>
    /// Reads a single LF-terminated frame up to <paramref name="maxBytes"/> (excluding LF).
    /// Returns null on a clean 0-byte EOF (probe close).
    /// Rejects CR bytes anywhere in the line and lines exceeding <paramref name="maxBytes"/>.
    /// </summary>
    public static async Task<byte[]?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var line = new MemoryStream();
        byte[] chunk = new byte[LiveChartIpcLimits.ReadChunkBytes];

        while (true)
        {
            int read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return line.Length == 0
                    ? null
                    : throw new LiveChartWireException(LiveChartWireProblem.Truncated, "The pipe ended before a line feed was received.");
            }

            int lfIndex = Array.IndexOf(chunk, LineFeed, 0, read);
            int take = lfIndex >= 0 ? lfIndex : read;

            if (Array.IndexOf(chunk, CarriageReturn, 0, take) >= 0)
            {
                throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Carriage return (CR) bytes are forbidden; frames must use LF only.");
            }

            if (line.Length + take > maxBytes)
            {
                throw new LiveChartWireException(LiveChartWireProblem.TooLong, $"Frame exceeds maximum length of {maxBytes} bytes.");
            }

            line.Write(chunk, 0, take);
            if (lfIndex >= 0)
            {
                return line.ToArray();
            }
        }
    }

    /// <summary>Strictly parses and validates an incoming request frame.</summary>
    public static LiveChartCommandRequest ParseRequest(ReadOnlySpan<byte> line)
    {
        ValidateFrameAndWireVersion(line);

        LiveChartCommandRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<LiveChartCommandRequest>(line, SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, $"Request JSON is invalid: {ex.Message}", ex);
        }

        if (request is null)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Request JSON deserialized to null.");
        }

        if (request.PayloadJson is not null)
        {
            byte[] payloadBytes = StrictUtf8.GetBytes(request.PayloadJson);
            ValidatePayloadBytes(payloadBytes);
        }

        return request;
    }

    /// <summary>Strictly parses and validates an incoming response frame.</summary>
    public static LiveChartCommandResponse ParseResponse(ReadOnlySpan<byte> line)
    {
        ValidateFrameAndWireVersion(line);

        LiveChartCommandResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<LiveChartCommandResponse>(line, SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, $"Response JSON is invalid: {ex.Message}", ex);
        }

        if (response is null)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Response JSON deserialized to null.");
        }

        return response;
    }

    /// <summary>Strictly deserializes a JSON object payload string with duplicate-key and unmapped-member rejection.</summary>
    public static T DeserializePayload<T>(string payloadJson) where T : class
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Payload JSON must not be empty.");
        }

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(payloadJson);
        }
        catch (EncoderFallbackException ex)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Payload JSON contains invalid UTF-8 characters.", ex);
        }

        ValidatePayloadBytes(bytes);

        try
        {
            T? value = JsonSerializer.Deserialize<T>(bytes, SerializerOptions);
            return value ?? throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Payload JSON deserialized to null.");
        }
        catch (JsonException ex)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, $"Payload JSON is invalid: {ex.Message}", ex);
        }
    }

    /// <summary>Serializes a payload object using the strict IPC serializer options.</summary>
    public static string SerializePayload<T>(T payload) where T : class
    {
        ArgumentNullException.ThrowIfNull(payload);
        return JsonSerializer.Serialize(payload, SerializerOptions);
    }

    /// <summary>
    /// Validates that <paramref name="utf8Json"/> contains no duplicate property names in any JSON object
    /// and conforms to strict JSON reader limits.
    /// </summary>
    public static void ValidateNoDuplicateKeys(ReadOnlySpan<byte> utf8Json)
        => ValidateStructureAndOptionalWireVersion(utf8Json, checkWireVersion: false);

    private static void ValidateStructureAndOptionalWireVersion(ReadOnlySpan<byte> utf8Json, bool checkWireVersion)
    {
        var reader = new Utf8JsonReader(utf8Json, StrictReaderOptions);
        var keyStack = new Stack<HashSet<string>>();
        bool sawFirstToken = false;
        bool sawRootObject = false;
        bool sawWire = false;
        int wireVersion = 0;
        bool wireIsInteger = false;
        bool expectRootWireValue = false;

        try
        {
            while (reader.Read())
            {
                if (!sawFirstToken)
                {
                    sawFirstToken = true;
                    sawRootObject = reader.TokenType == JsonTokenType.StartObject;
                }

                if (expectRootWireValue)
                {
                    expectRootWireValue = false;
                    wireIsInteger = reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out wireVersion);
                }

                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        keyStack.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;
                    case JsonTokenType.EndObject:
                        if (keyStack.Count > 0)
                        {
                            keyStack.Pop();
                        }
                        break;
                    case JsonTokenType.PropertyName:
                        if (keyStack.Count > 0)
                        {
                            string propertyName = reader.GetString() ?? string.Empty;
                            if (!keyStack.Peek().Add(propertyName))
                            {
                                throw new LiveChartWireException(
                                    LiveChartWireProblem.DuplicateKey,
                                    $"Duplicate JSON property '{propertyName}' is not allowed.");
                            }

                            if (checkWireVersion && keyStack.Count == 1 && string.Equals(propertyName, "wire", StringComparison.Ordinal))
                            {
                                sawWire = true;
                                expectRootWireValue = true;
                            }
                        }
                        break;
                }
            }
        }
        catch (JsonException ex)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, $"Invalid JSON structure: {ex.Message}", ex);
        }

        if (checkWireVersion)
        {
            if (!sawRootObject)
            {
                throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Wire frame must be a JSON object.");
            }

            if (!sawWire || !wireIsInteger)
            {
                throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Missing or non-integer 'wire' field.");
            }

            if (wireVersion != LiveChartIpcLimits.WireVersion)
            {
                throw new LiveChartWireException(
                    LiveChartWireProblem.VersionMismatch,
                    $"Wire version {wireVersion} is unsupported; expected {LiveChartIpcLimits.WireVersion}.");
            }
        }
    }

    /// <summary>Reads a decimal value strictly via <see cref="JsonElement.TryGetDecimal"/> (never via double).</summary>
    public static bool TryGetStrictDecimal(JsonElement element, out decimal value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out value))
        {
            return true;
        }

        value = 0m;
        return false;
    }

    private static byte[] EncodeFrame<T>(T value)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);
        if (json.Length > LiveChartIpcLimits.MaxLineBytes)
        {
            throw new LiveChartWireException(
                LiveChartWireProblem.TooLong,
                $"Serialized frame length {json.Length} exceeds limit {LiveChartIpcLimits.MaxLineBytes}.");
        }

        ValidateNoDuplicateKeys(json);

        byte[] framed = new byte[json.Length + 1];
        Buffer.BlockCopy(json, 0, framed, 0, json.Length);
        framed[json.Length] = LineFeed;
        return framed;
    }

    private static void ValidateFrameAndWireVersion(ReadOnlySpan<byte> line)
    {
        if (line.Length == 0)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Frame must not be empty.");
        }

        if (line.Length > LiveChartIpcLimits.MaxLineBytes)
        {
            throw new LiveChartWireException(LiveChartWireProblem.TooLong, $"Frame exceeds maximum length of {LiveChartIpcLimits.MaxLineBytes} bytes.");
        }

        if (HasUtf8Bom(line))
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "UTF-8 BOM is forbidden on the wire.");
        }

        if (line.IndexOf(CarriageReturn) >= 0)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Carriage return (CR) bytes are forbidden; frames must use LF only.");
        }

        if (line.IndexOf(LineFeed) >= 0)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Embedded line feed (LF) bytes are forbidden inside a frame.");
        }

        ValidateStrictUtf8(line);
        ValidateStructureAndOptionalWireVersion(line, checkWireVersion: true);
    }

    private static void ValidatePayloadBytes(ReadOnlySpan<byte> payloadBytes)
    {
        if (HasUtf8Bom(payloadBytes))
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "UTF-8 BOM is forbidden in payload JSON.");
        }

        ValidateStrictUtf8(payloadBytes);
        ValidateNoDuplicateKeys(payloadBytes);

        var reader = new Utf8JsonReader(payloadBytes, StrictReaderOptions);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Payload JSON must be a JSON object.");
            }
        }
        catch (JsonException ex)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, $"Payload JSON is invalid: {ex.Message}", ex);
        }
    }

    private static bool HasUtf8Bom(ReadOnlySpan<byte> bytes)
        => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static void ValidateStrictUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            _ = StrictUtf8.GetCharCount(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new LiveChartWireException(LiveChartWireProblem.Malformed, "Frame contains invalid UTF-8 byte sequences.", ex);
        }
    }
}

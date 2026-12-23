using System.Text.Json;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Reads <c>Data/Drawings/{ticker}.{Daily|Weekly|Monthly}.json</c> the way the chart's repository does (same file name rule, same schema check, same JSON options) but opened with
/// <see cref="FileShare.ReadWrite"/> | <see cref="FileShare.Delete"/> so the application can keep saving. Unlike the repository, a damaged file is never copied to a <c>.corrupted</c> file:
/// it is <see cref="DataUnavailableException"/>. A legacy file (no "version") is reported, never converted. A file larger than the byte limit is not read into memory
/// (<see cref="DataUnavailableException"/>); the limit is a safety bound the host passes (the MCP server passes McpLimits.MaxDrawingFileBytes).
/// </summary>
public sealed class FileReadOnlyDrawingDocumentSource : IReadOnlyDrawingDocumentSource
{
    private const string VersionProperty = "version";

    /// <summary>
    /// The byte limit a source has when its host names none: 1 MiB. Measured on 2026-11-17: the largest saved drawing file of the application's own data folder was about 17 KB (the 291 files of the
    /// development folder are at most 2.6 KB), so the limit is about 60 times the largest file seen and stops only a file that is not a drawing document.
    /// </summary>
    public const int DefaultMaxFileBytes = 1024 * 1024;

    private readonly string _drawingsDirectory;
    private readonly int _maxFileBytes;
    private readonly ISymbolLookupSnapshotProvider? _snapshotProvider;

    public FileReadOnlyDrawingDocumentSource(
        string drawingsDirectory,
        int maxFileBytes = DefaultMaxFileBytes,
        ISymbolLookupSnapshotProvider? snapshotProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);
        _drawingsDirectory = drawingsDirectory ?? throw new ArgumentNullException(nameof(drawingsDirectory));
        _maxFileBytes = maxFileBytes;
        _snapshotProvider = snapshotProvider;
    }

    /// <summary>The source of the application's own drawing folder (resolved without creating it), with the given byte limit.</summary>
    public static FileReadOnlyDrawingDocumentSource ForApplicationData(
        int maxFileBytes = DefaultMaxFileBytes,
        ISymbolLookupSnapshotProvider? snapshotProvider = null)
        => new(PathDiscovery.ResolveDataPathWithoutCreating(null, DrawingFileNames.FolderName), maxFileBytes, snapshotProvider);

    public Task<DrawingDocumentReadResult> ReadAsync(string symbol, TimeFrame timeFrame, CancellationToken cancellationToken = default)
        => ReadCoreAsync(symbol, timeFrame, validateSavedStylesArrays: false, cancellationToken);

    internal Task<DrawingDocumentReadResult> ReadSavedStylesV2Async(string symbol, TimeFrame timeFrame, CancellationToken cancellationToken = default)
        => ReadCoreAsync(symbol, timeFrame, validateSavedStylesArrays: true, cancellationToken);

    private async Task<DrawingDocumentReadResult> ReadCoreAsync(
        string symbol, TimeFrame timeFrame, bool validateSavedStylesArrays, CancellationToken cancellationToken)
    {
        if (!MonitoringTimeframes.TryFrom(timeFrame, out TimeframeType timeframeType))
        {
            throw new ArgumentOutOfRangeException(nameof(timeFrame), timeFrame, "Drawings are stored per daily, weekly and monthly chart only.");
        }

        SymbolLookupSnapshot? snapshot = SymbolLookupSnapshotScope.Current;
        if (snapshot is null && _snapshotProvider is not null && SymbolLookupSnapshot.IsAmbiguousHyphenatedCandidate(symbol))
        {
            snapshot = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        }

        if (DrawingFileNames.TryCreate(symbol, timeframeType, snapshot, out string normalizedTicker, out string fileName) != DrawingFileNameRefusal.None)
        {
            return new DrawingDocumentReadResult(DrawingDocumentReadStatus.NotFound);
        }

        string path = Path.Combine(_drawingsDirectory, fileName);
        try
        {
            var guard=GroupAdoptionFileTransaction.FromUserPath(path);
            var captured=await Task.Run(()=>guard.Guard(()=>
            {
                guard.EnsureOrdinary(requireStablePair:true);
                return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete,4096,useAsync:true);
            },cancellationToken),cancellationToken).ConfigureAwait(false);
            string json;
            await using (var stream = captured)
            {
                // The size is read from the opened file, so the file that is measured is the file that is read.
                if (stream.Length > _maxFileBytes)
                {
                    throw new DataUnavailableException($"The drawing file is larger than the limit of {_maxFileBytes} bytes.");
                }

                using var reader = new StreamReader(stream);
                json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                throw new DataUnavailableException("The drawing file is empty.");
            }

            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(VersionProperty, out JsonElement versionElement))
                {
                    return new DrawingDocumentReadResult(DrawingDocumentReadStatus.LegacyFormat);
                }

                int version = versionElement.GetInt32();
                if (version != DrawingDocumentState.CurrentSchemaVersion)
                {
                    throw new DataUnavailableException($"The drawing file has schema version {version}; this reader supports version {DrawingDocumentState.CurrentSchemaVersion}.");
                }

                if (validateSavedStylesArrays)
                {
                    ValidateSavedStylesArrays(root);
                }
            }

            DrawingDocumentState state = JsonSerializer.Deserialize<DrawingDocumentState>(json, DrawingDocumentJsonOptions.Create());
            if (state.Key != new DrawingDocumentKey(normalizedTicker, timeframeType))
            {
                throw new DataUnavailableException("The drawing file belongs to another symbol or time frame.");
            }

            return new DrawingDocumentReadResult(DrawingDocumentReadStatus.Read, state);
        }
        catch (FileNotFoundException)
        {
            return new DrawingDocumentReadResult(DrawingDocumentReadStatus.NotFound); // replaced between the check and the open
        }
        catch (DirectoryNotFoundException)
        {
            return new DrawingDocumentReadResult(DrawingDocumentReadStatus.NotFound);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
        {
            throw new DataUnavailableException("The drawing file cannot be read.", error);
        }
    }

    private static void ValidateSavedStylesArrays(JsonElement root)
    {
        JsonElement contexts = GetRequiredArray(root, "contexts");
        bool foundStandard = false;
        foreach (JsonElement context in contexts.EnumerateArray())
        {
            if (context.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // Do not let JsonElement's last-member choice hide an ambiguous
            // Standard selection before the DTO normalizes its collections.
            bool foundName = false;
            bool duplicateName = false;
            bool isStandard = false;
            foreach (JsonProperty property in context.EnumerateObject())
            {
                if (!property.NameEquals("contextName"))
                {
                    continue;
                }

                duplicateName |= foundName;
                foundName = true;
                isStandard |= property.Value.ValueKind == JsonValueKind.String
                    && property.Value.ValueEquals(DrawingContextNames.Standard);
            }

            if (!isStandard)
            {
                continue;
            }

            if (duplicateName || foundStandard)
            {
                throw new DataUnavailableException("The drawing file contains an ambiguous Standard context.");
            }

            foundStandard = true;
            _ = GetRequiredArray(context, "layers");
            _ = GetRequiredArray(context, "objects");
        }
    }

    private static JsonElement GetRequiredArray(JsonElement parent, string propertyName)
    {
        JsonElement array = default;
        foreach (JsonProperty property in parent.EnumerateObject())
        {
            if (!property.NameEquals(propertyName))
            {
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.Array || array.ValueKind != JsonValueKind.Undefined)
            {
                throw new DataUnavailableException($"The drawing file requires exactly one array named '{propertyName}'.");
            }

            array = property.Value;
        }

        if (array.ValueKind == JsonValueKind.Undefined)
        {
            throw new DataUnavailableException($"The drawing file requires exactly one array named '{propertyName}'.");
        }

        return array;
    }
}

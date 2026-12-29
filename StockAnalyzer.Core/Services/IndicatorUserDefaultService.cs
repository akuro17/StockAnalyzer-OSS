using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Service responsible for managing, persisting, and resetting user-customized indicator defaults.
/// Persists defaults to Data/IndicatorDefaults/user_indicator_defaults.json.
/// </summary>
public class IndicatorUserDefaultService : IIndicatorUserDefaultService, IDisposable
{
    private const string DefaultsFileName = "user_indicator_defaults.json";
    private readonly ILogger<IndicatorUserDefaultService> _logger;
    private readonly JsonSerializerOptions _jsonOptions;
    private bool _isDisposed;

    public IndicatorUserDefaultService() : this(null)
    {
    }

    public IndicatorUserDefaultService(ILogger<IndicatorUserDefaultService>? logger)
    {
        _logger = logger ?? NullLogger<IndicatorUserDefaultService>.Instance;
        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver(),
            IncludeFields = true,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            Converters = { new IndicatorColorJsonConverter() }
        };
    }

    private static string GetFilePath() =>
        Path.GetFullPath(PathDiscovery.ResolveIndicatorDefaultsPathWithoutCreating(DefaultsFileName));

    // File.Exists also returns false for unreadable paths. Only the open can prove absence.
    private static FileStream? OpenSnapshot(string path)
    {
        try { return AtomicJsonFile.OpenForRead(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static Dictionary<IndicatorType, CoreIndicatorSettings> ToDefaults(List<CoreIndicatorSettings>? list)
    {
        var result = new Dictionary<IndicatorType, CoreIndicatorSettings>();
        if (list == null) return result;
        foreach (var item in list)
        {
            if (item == null) throw new JsonException("An indicator default cannot be null.");
            if (item.TypeEnum is not { } type) continue;
            DefaultCoreIndicatorSettings.AutoHeal(item);
            IndicatorTimeframePolicy.ForceSameAsChart(item);
            result[type] = item;
        }
        return result;
    }

    /// <inheritdoc />
    public async Task<Dictionary<IndicatorType, CoreIndicatorSettings>> LoadUserDefaultsAsync()
    {
        var path = GetFilePath();
        try { return await ReadSnapshotAsync(path, forMutation: false, recoverMalformed: false).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load indicator user defaults from {FilePath}", path);
            if (DefaultCoreIndicatorSettings.IsLegacyTypeConflict(ex)) throw;
            return new();
        }
    }

    /// <inheritdoc />
    public Dictionary<IndicatorType, CoreIndicatorSettings> LoadUserDefaults()
    {
        var path = GetFilePath();
        try
        {
            using var stream = OpenSnapshot(path);
            if (stream == null || stream.Length == 0) return new();
            return ToDefaults(JsonSerializer.Deserialize<List<CoreIndicatorSettings>>(stream, _jsonOptions));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load indicator user defaults from {FilePath}", path);
            if (DefaultCoreIndicatorSettings.IsLegacyTypeConflict(ex)) throw;
            return new();
        }
    }

    private async Task<Dictionary<IndicatorType, CoreIndicatorSettings>> ReadSnapshotAsync(
        string path, bool forMutation, bool recoverMalformed)
    {
        using var stream = OpenSnapshot(path);
        if (stream == null || stream.Length == 0) return new();
        List<CoreIndicatorSettings>? list;
        try
        {
            list = await JsonSerializer.DeserializeAsync<List<CoreIndicatorSettings>>(stream, _jsonOptions).ConfigureAwait(false);
        }
        catch (JsonException) when (forMutation)
        {
            // The typed reader uses JsonException for both syntax and conversion errors.
            // Recheck only a failed read, on the very same handle; its model-depth limit is not a syntax error.
            stream.Position = 0;
            try
            {
                using var validJson = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = int.MaxValue }).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                if (recoverMalformed) await PreserveMalformedAsync(stream, path).ConfigureAwait(false);
                return new();
            }
            throw;
        }
        // Legacy conflicts and other model conversion errors are never malformed-file recovery cases.
        return ToDefaults(list);
    }

    private static async Task PreserveMalformedAsync(FileStream source, string path)
    {
        string copyPath = $"{path}.corrupt.{Guid.NewGuid():N}";
        source.Position = 0;
        await using (var output = new FileStream(copyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            AtomicJsonFile.StreamBufferSize, useAsync: true))
        {
            await source.CopyToAsync(output).ConfigureAwait(false);
        }

        using var copy = AtomicJsonFile.OpenForRead(copyPath);
        if (copy.Length != source.Length) throw new IOException("The recovery copy length does not match.");
        source.Position = 0;
        var expected = new byte[AtomicJsonFile.StreamBufferSize];
        var actual = new byte[expected.Length];
        int count;
        while ((count = await source.ReadAsync(expected).ConfigureAwait(false)) != 0)
        {
            await copy.ReadExactlyAsync(actual.AsMemory(0, count)).ConfigureAwait(false);
            if (!expected.AsSpan(0, count).SequenceEqual(actual.AsSpan(0, count)))
                throw new IOException("The recovery copy does not match the original.");
        }
    }

    /// <inheritdoc />
    public Task SaveUserDefaultAsync(CoreIndicatorSettings settings) => SaveIfKnownAsync(settings);

    // The dialog must distinguish a no-op from a commit without changing the public Task contract.
    internal async Task<bool> SaveIfKnownAsync(CoreIndicatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed), this);
        if (settings.TypeEnum is not { } type || !Enum.IsDefined(type)) return false;

        var path = GetFilePath();
        using var lease = await SerializedPathGate.AcquireAsync(path).ConfigureAwait(false);
        var defaults = await ReadSnapshotAsync(path, forMutation: true, recoverMalformed: true).ConfigureAwait(false);
        var clone = settings.Clone();
        clone.IsEnabled = true;
        IndicatorTimeframePolicy.ForceSameAsChart(clone);
        defaults[type] = clone;
        await AtomicJsonFile.SaveAsync(path, defaults.Values.ToList(), _jsonOptions, preserveBackup: true).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public Task ResetToSystemDefaultAsync(IndicatorType type) => ResetIfPresentAsync(type);

    internal async Task<bool> ResetIfPresentAsync(IndicatorType type)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed), this);
        var path = GetFilePath();
        using var lease = await SerializedPathGate.AcquireAsync(path).ConfigureAwait(false);
        var defaults = await ReadSnapshotAsync(path, forMutation: true, recoverMalformed: false).ConfigureAwait(false);
        if (!defaults.Remove(type)) return false;
        await AtomicJsonFile.SaveAsync(path, defaults.Values.ToList(), _jsonOptions, preserveBackup: true).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async Task ResetAllToSystemDefaultAsync()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed), this);
        var path = GetFilePath();
        using var lease = await SerializedPathGate.AcquireAsync(path).ConfigureAwait(false);
        // File.Delete is a no-op for a missing file and does not touch an existing backup.
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
    }

    public void Dispose()
    {
        // Each admitted call owns its path lease, never a disposable instance semaphore.
        Volatile.Write(ref _isDisposed, true);
        GC.SuppressFinalize(this);
    }
}

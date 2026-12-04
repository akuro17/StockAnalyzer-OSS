using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// Single shared pre-DI and service-layer reader for <c>Data/Config/performance_profiles.json</c>
/// and pre-DI Skia GPU resource budget resolution. Ensures startup (<c>Program.cs</c>) and runtime
/// (<c>PerformanceProfileService</c>) use identical deserialization, built-in catalog resolution,
/// and <c>builtin:auto</c> calculations without duplicating logic.
/// </summary>
public static class PerformanceProfileStartupReader
{
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static long s_startupGpuResourceSizeBytes = RenderingLimits.DefaultMaxGpuResourceSizeBytes;
    private static int s_startupGpuRecorded;
    private static HardwareCapabilitySnapshot? s_startupCapabilitySnapshot;

    /// <summary>
    /// Gets the GPU cache limit resolved for the current process at Avalonia startup.
    /// </summary>
    public static long StartupGpuResourceSizeBytes => Volatile.Read(ref s_startupGpuResourceSizeBytes);

    /// <summary>
    /// Gets the hardware capability snapshot captured at Avalonia startup, or null before startup recording.
    /// </summary>
    public static HardwareCapabilitySnapshot? StartupCapabilitySnapshot => Volatile.Read(ref s_startupCapabilitySnapshot);

    /// <summary>
    /// Records the startup GPU cache size decided during <c>BuildAvaloniaApp</c>.
    /// </summary>
    public static void RecordStartupGpuResourceSizeBytes(long bytes)
    {
        Volatile.Write(ref s_startupGpuResourceSizeBytes, bytes);
        Interlocked.Exchange(ref s_startupGpuRecorded, 1);
    }

    /// <summary>
    /// Records the startup <see cref="HardwareCapabilitySnapshot"/> so pre-DI startup and DI runtime use identical bounds.
    /// </summary>
    public static void RecordStartupCapabilitySnapshot(HardwareCapabilitySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Volatile.Write(ref s_startupCapabilitySnapshot, snapshot);
    }

    /// <summary>
    /// Returns true once <see cref="RecordStartupGpuResourceSizeBytes"/> has been called in this process.
    /// </summary>
    public static bool HasRecordedStartupGpuResourceSize => Volatile.Read(ref s_startupGpuRecorded) == 1;

    /// <summary>
    /// Attempts to load custom profiles and active profile selection from <paramref name="profileConfigPath"/>.
    /// Defensively strips any built-in identifiers from <c>customProfiles</c> and falls back cleanly on
    /// missing or malformed JSON.
    /// </summary>
    /// <param name="backUpCorruptFile">False for a read-only host: an empty or corrupt file is then not copied beside itself (a write).</param>
    public static bool TryLoadStore(
        string profileConfigPath,
        out PerformanceProfileStoreDto store,
        out string? loadError,
        bool backUpCorruptFile = true)
    {
        store = new PerformanceProfileStoreDto();
        loadError = null;

        if (string.IsNullOrWhiteSpace(profileConfigPath) || !File.Exists(profileConfigPath))
        {
            return false;
        }

        try
        {
            string json = AtomicJsonFile.ReadAllText(profileConfigPath);
            if (string.IsNullOrWhiteSpace(json))
            {
                string? backupPath = backUpCorruptFile ? TryBackupCorruptFile(profileConfigPath) : null;
                loadError = backupPath is not null
                    ? $"Performance profile file is empty; backed up to '{backupPath}' and reverted to default preset."
                    : "Performance profile file is empty; reverted to default preset.";
                return false;
            }

            var deserialized = JsonSerializer.Deserialize<PerformanceProfileStoreDto>(json, SerializerOptions);
            if (deserialized is null)
            {
                string? backupPath = backUpCorruptFile ? TryBackupCorruptFile(profileConfigPath) : null;
                loadError = backupPath is not null
                    ? $"Performance profile file deserialized as null; backed up to '{backupPath}' and reverted to default preset."
                    : "Performance profile file deserialized as null; reverted to default preset.";
                return false;
            }

            var sanitizedCustom = (deserialized.CustomProfiles ?? new List<PerformanceProfile>())
                .Where(p => p is not null
                            && !p.IsBuiltIn
                            && !PerformanceProfile.IsBuiltInId(p.Id)
                            && !string.IsNullOrWhiteSpace(p.Id))
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First() with { Tier = PerformancePresetTier.Custom, IsBuiltIn = false })
                .ToList();

            string activeId = string.IsNullOrWhiteSpace(deserialized.ActiveProfileId)
                ? PerformanceProfile.BuiltInStandardId
                : deserialized.ActiveProfileId;

            store = new PerformanceProfileStoreDto
            {
                SchemaVersion = deserialized.SchemaVersion > 0 ? deserialized.SchemaVersion : PerformanceProfileStoreDto.CurrentSchemaVersion,
                ActiveProfileId = activeId,
                CustomProfiles = sanitizedCustom
            };
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            string? backupPath = backUpCorruptFile && ex is JsonException ? TryBackupCorruptFile(profileConfigPath) : null;
            loadError = backupPath is not null
                ? $"Failed to load performance profile settings ({ex.Message}); backed up corrupt file to '{backupPath}'."
                : $"Failed to load performance profile settings: {ex.Message}";
            return false;
        }
    }

    private static string? TryBackupCorruptFile(string profileConfigPath)
    {
        try
        {
            string backupPath = $"{profileConfigPath}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            File.Copy(profileConfigPath, backupPath, overwrite: true);
            return backupPath;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves the effective <see cref="PerformanceProfile"/> from a built-in catalog and store DTO.
    /// Falls back to <see cref="PerformanceProfile.BuiltInStandardId"/> if the active identifier is missing or deleted.
    /// </summary>
    public static PerformanceProfile ResolveActiveProfile(
        PerformanceProfileStoreDto store,
        FrozenDictionary<string, PerformanceProfile> builtInCatalog,
        DynamicResourceBoundsSet bounds)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(builtInCatalog);
        ArgumentNullException.ThrowIfNull(bounds);

        if (builtInCatalog.TryGetValue(store.ActiveProfileId, out var builtIn))
        {
            return builtIn;
        }

        var custom = store.CustomProfiles.FirstOrDefault(
            p => string.Equals(p.Id, store.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        if (custom is not null)
        {
            return custom with
            {
                Parameters = DynamicResourceBoundsCalculator.ClampParameters(custom.Parameters, bounds)
            };
        }

        return builtInCatalog[PerformanceProfile.BuiltInStandardId];
    }

    /// <summary>
    /// Shared Skia startup resolution invoked by <c>Program.ResolveMaxGpuResourceSizeBytes</c>.
    /// Tier order:
    /// 1) Explicit performance profile config (<paramref name="profileConfigPath"/>, or default location when
    ///    neither <paramref name="appsettingsPath"/> nor <paramref name="profileConfigPath"/> is overridden),
    /// 2) <c>appsettings.json</c> <c>Rendering:MaxGpuResourceSizeBytes</c> validated via <see cref="RenderingSettingsValidator"/>,
    /// 3) <see cref="RenderingLimits.DefaultMaxGpuResourceSizeBytes"/> (128 MiB).
    /// </summary>
    public static long ResolveGpuResourceSizeBytes(
        string? appsettingsPath = null,
        bool isDesignMode = false,
        string? profileConfigPath = null,
        HardwareCapabilitySnapshot? snapshot = null)
    {
        if (isDesignMode)
        {
            return RenderingLimits.DefaultMaxGpuResourceSizeBytes;
        }

        // Preserve isolated appsettings.json test behavior: when tests supply only an appsettingsPath,
        // do not implicitly read the developer workspace's Data/Config/performance_profiles.json.
        string? effectiveProfilePath = !string.IsNullOrWhiteSpace(profileConfigPath)
            ? profileConfigPath
            : string.IsNullOrWhiteSpace(appsettingsPath)
                ? PathDiscovery.ResolveConfigPathWithoutCreating(PerformanceProfile.ConfigFileName)
                : null;

        if (!string.IsNullOrWhiteSpace(effectiveProfilePath)
            && File.Exists(effectiveProfilePath)
            && TryLoadStore(effectiveProfilePath, out var store, out _))
        {
            var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);
            var catalog = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(bounds.Snapshot);
            var active = ResolveActiveProfile(store, catalog, bounds);
            long clampedBytes = Math.Clamp(
                active.Parameters.MaxGpuResourceSizeBytes,
                bounds.GpuResourceBytesBand.HardMin,
                bounds.GpuResourceBytesBand.HardMax);
            return clampedBytes;
        }

        string effectiveAppSettings = string.IsNullOrWhiteSpace(appsettingsPath)
            ? Path.Combine(AppContext.BaseDirectory, "appsettings.json")
            : appsettingsPath;

        if (!File.Exists(effectiveAppSettings))
        {
            return RenderingLimits.DefaultMaxGpuResourceSizeBytes;
        }

        try
        {
            using var stream = File.OpenRead(effectiveAppSettings);
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(RenderingSettings.SectionName, out var renderingSection)
                && renderingSection.ValueKind == JsonValueKind.Object
                && renderingSection.TryGetProperty(nameof(RenderingSettings.MaxGpuResourceSizeBytes), out var bytesElement)
                && bytesElement.ValueKind == JsonValueKind.Number
                && bytesElement.TryGetInt64(out long configuredBytes))
            {
                // Preserve exact DI/appsettings hard-band rejection contract.
                _ = RenderingSettingsValidator.Validate(configuredBytes);
                return configuredBytes;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            throw;
        }
        catch (Exception)
        {
            // Never fail app startup or visual designer on malformed pre-DI settings JSON.
        }

        return RenderingLimits.DefaultMaxGpuResourceSizeBytes;
    }
}

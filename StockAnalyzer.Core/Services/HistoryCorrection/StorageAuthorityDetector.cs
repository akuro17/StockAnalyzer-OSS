using System;
using System.IO;
using System.Text.Json;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.HistoryCorrection;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Auto-detects whether a data root is managed by the dedicated storage broker without relying solely
/// on a mutable client boolean flag. Managed roots fail closed (<see cref="StorageAuthorityMode.ManagedUnavailable"/>)
/// and never silently downgrade to unmigrated direct writes.
/// </summary>
public sealed class StorageAuthorityDetector
{
    public const int MarkerSchemaVersion = 1;
    public const string MarkerFileName = "storage_authority.json";

    public static string ResolveMarkerPath(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        return Path.Combine(Path.GetFullPath(dataRoot), PathDiscovery.ConfigFolderName, MarkerFileName);
    }

    public StorageAuthorityDetection Detect(
        string? dataRoot,
        StorageBrokerOptions options,
        IDataStorageState? storageState = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        bool markerPresent = false;
        string? markerRootId = null;
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            string markerPath = ResolveMarkerPath(dataRoot);
            if (Directory.Exists(markerPath))
            {
                return new StorageAuthorityDetection(
                    StorageAuthorityMode.ManagedUnavailable,
                    MarkerPresent: true,
                    LogicalRootId: null,
                    Reason: "Managed authority marker path is a directory.");
            }

            if (File.Exists(markerPath))
            {
                markerPresent = true;
                try
                {
                    byte[] bytes = File.ReadAllBytes(markerPath);
                    StorageAuthorityMarker marker = StorageBrokerWireCodec.DeserializeStrict<StorageAuthorityMarker>(bytes);
                    if (marker.SchemaVersion != MarkerSchemaVersion || string.IsNullOrWhiteSpace(marker.LogicalRootId))
                    {
                        return new StorageAuthorityDetection(
                            StorageAuthorityMode.ManagedUnavailable,
                            MarkerPresent: true,
                            LogicalRootId: null,
                            Reason: "Managed authority marker schema is invalid.");
                    }

                    markerRootId = marker.LogicalRootId;
                    if (!marker.ManagedMode)
                    {
                        return new StorageAuthorityDetection(
                            StorageAuthorityMode.ManagedUnavailable,
                            MarkerPresent: true,
                            LogicalRootId: markerRootId,
                            Reason: "Managed authority marker prohibits unmigrated downgrade.");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    return new StorageAuthorityDetection(
                        StorageAuthorityMode.ManagedUnavailable,
                        MarkerPresent: true,
                        LogicalRootId: null,
                        Reason: "Managed authority marker is unreadable or corrupt.");
                }
            }
        }

        bool readOnlyHintWithBrokerConfig = storageState is { Current.IsWritable: false }
            && !string.IsNullOrWhiteSpace(options.BrokerStorageRoot);

        bool isManagedTarget = options.Enabled || markerPresent || readOnlyHintWithBrokerConfig;
        if (!isManagedTarget)
        {
            return new StorageAuthorityDetection(
                StorageAuthorityMode.Unmigrated,
                MarkerPresent: false,
                LogicalRootId: null,
                Reason: null);
        }

        if (!OperatingSystem.IsWindows())
        {
            return new StorageAuthorityDetection(
                StorageAuthorityMode.ManagedUnavailable,
                MarkerPresent: markerPresent,
                LogicalRootId: markerRootId ?? options.LogicalRootId,
                Reason: "Managed storage broker requires Windows OS authority support.");
        }

        if (string.IsNullOrWhiteSpace(options.EndpointName))
        {
            return new StorageAuthorityDetection(
                StorageAuthorityMode.ManagedUnavailable,
                MarkerPresent: markerPresent,
                LogicalRootId: markerRootId ?? options.LogicalRootId,
                Reason: "Broker IPC endpoint is not configured.");
        }

        return new StorageAuthorityDetection(
            StorageAuthorityMode.ManagedAvailable,
            MarkerPresent: markerPresent,
            LogicalRootId: markerRootId ?? options.LogicalRootId,
            Reason: null);
    }

    /// <summary>
    /// Strict check for managed Class A broker-enforced History Correction saves (<see cref="StorageAuthorityMode.ManagedAvailable"/>).
    /// Unmigrated writable local desktop inline edits and backup restores are routed separately by <see cref="HistoryCorrectionTransactionService"/>.
    /// </summary>
    public static bool CanUseOnlineHistoryCorrectionSave(StorageAuthorityDetection detection) =>
        detection.Mode == StorageAuthorityMode.ManagedAvailable && OperatingSystem.IsWindows();
}

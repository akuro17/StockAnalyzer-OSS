#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services.PairTrading;

public enum PairWalkForwardSettingsState
{
    Missing,
    Ready,
    Unavailable
}

public sealed record PairWalkForwardSettingsSnapshot(
    PairWalkForwardSettingsState State, PairWalkForwardPreferenceOverrides? Preferences, string? Reason = null);

/// <summary>A desktop preferences file, not an MCP configuration or a market-data source.</summary>
public sealed class PairWalkForwardSettingsStore
{
    private const string FileName = "user_pair_research_settings.json";
    private const int SchemaVersion = 1;
    private const string SchemaProperty = "schema_version";
    private const string PreferencesProperty = "preferences";

    public const string InvalidFormat = "INVALID_SETTINGS_FORMAT";
    public const string UnsupportedVersion = "UNSUPPORTED_SETTINGS_VERSION";
    public const string Unreadable = "SETTINGS_UNREADABLE";
    public const string Changed = "SETTINGS_CHANGED";
    public const string WriteFailed = "SETTINGS_WRITE_FAILED";

    private static readonly JsonSerializerOptions s_options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };
    private static readonly HashSet<string> s_rootKeys = new(StringComparer.Ordinal) { SchemaProperty, PreferencesProperty };
    private static readonly HashSet<string> s_preferencesKeys = new(StringComparer.Ordinal)
    {
        JsonNamingPolicy.SnakeCaseLower.ConvertName(nameof(PairWalkForwardPreferenceOverrides.OosSessionBudget)),
        JsonNamingPolicy.SnakeCaseLower.ConvertName(nameof(PairWalkForwardPreferenceOverrides.SimulationPassBudget)),
        JsonNamingPolicy.SnakeCaseLower.ConvertName(nameof(PairWalkForwardPreferenceOverrides.PairDateVisitBudget)),
        JsonNamingPolicy.SnakeCaseLower.ConvertName(nameof(PairWalkForwardPreferenceOverrides.DefaultWindows)),
        JsonNamingPolicy.SnakeCaseLower.ConvertName(nameof(PairWalkForwardPreferenceOverrides.MinimumPsrSessions)),
    };
    private readonly string _path;

    public PairWalkForwardSettingsStore(string? path = null) =>
        _path = path ?? PathDiscovery.ResolveConfigPathWithoutCreating(FileName);

    public async Task<PairWalkForwardSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        using var gate = await SerializedPathGate.AcquireAsync(_path, cancellationToken).ConfigureAwait(false);
        return await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<PairWalkForwardSettingsSnapshot> SaveAsync(
        PairWalkForwardPreferenceOverrides preferences, PairWalkForwardSettingsSnapshot expected,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        if (PairWalkForwardResearchSettings.Resolve(preferences, null, null, out string? reason) is null)
        {
            return Failed(reason!);
        }

        using var gate = await SerializedPathGate.AcquireAsync(_path, cancellationToken).ConfigureAwait(false);
        PairWalkForwardSettingsSnapshot current = await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
        if (current.State == PairWalkForwardSettingsState.Unavailable)
        {
            return current;
        }

        if (current != expected)
        {
            return Failed(Changed);
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await AtomicJsonFile.SaveAsync(_path, new SettingsFile(SchemaVersion, preferences), s_options)
                .ConfigureAwait(false);
            return new(PairWalkForwardSettingsState.Ready, preferences);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(WriteFailed);
        }
    }

    private async Task<PairWalkForwardSettingsSnapshot> LoadCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using FileStream stream = AtomicJsonFile.OpenForRead(_path);
            using JsonDocument json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            JsonElement root = json.RootElement;
            if (!HasUniqueKnownKeys(root, s_rootKeys) || !root.TryGetProperty(SchemaProperty, out JsonElement schema)
                || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version))
            {
                return Failed(InvalidFormat);
            }

            if (version != SchemaVersion)
            {
                return Failed(UnsupportedVersion);
            }

            if (!root.TryGetProperty(PreferencesProperty, out JsonElement values)
                || !HasUniqueKnownKeys(values, s_preferencesKeys))
            {
                return Failed(InvalidFormat);
            }

            PairWalkForwardPreferenceOverrides? preferences = values.Deserialize<PairWalkForwardPreferenceOverrides>(s_options);
            if (preferences is null)
            {
                return Failed(InvalidFormat);
            }

            return PairWalkForwardResearchSettings.Resolve(preferences, null, null, out string? reason) is null
                ? Failed(reason!)
                : new(PairWalkForwardSettingsState.Ready, preferences);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(PairWalkForwardSettingsState.Missing, null);
        }
        catch (JsonException)
        {
            return Failed(InvalidFormat);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(Unreadable);
        }
    }

    private static bool HasUniqueKnownKeys(JsonElement element, HashSet<string> allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name) || !found.Add(property.Name))
            {
                return false;
            }
        }

        return true;
    }

    private static PairWalkForwardSettingsSnapshot Failed(string reason) =>
        new(PairWalkForwardSettingsState.Unavailable, null, reason);

    private sealed record SettingsFile(int SchemaVersion, PairWalkForwardPreferenceOverrides Preferences);
}

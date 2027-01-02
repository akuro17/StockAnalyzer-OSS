using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Discussion;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>
/// Manages user settings for StockAnalyzer.McpServer launch options and discussion parameters.
/// Persists to Data/Config/user_mcpserver_settings.json using AtomicJsonFile and SerializedPathGate.
/// </summary>
public class McpServerSettingsManager : IMcpServerSettingsManager
{
    private readonly string _settingsFilePath;
    private readonly ILogger<McpServerSettingsManager> _logger;
    private McpServerSettings _currentSettings;

    public event PropertyChangedEventHandler? PropertyChanged;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public McpServerSettings CurrentSettings
    {
        get => _currentSettings;
        private set
        {
            if (!ReferenceEquals(_currentSettings, value))
            {
                _currentSettings = value;
                OnPropertyChanged();
            }
        }
    }

    public McpServerSettingsManager(
        string? settingsFilePath = null,
        ILogger<McpServerSettingsManager>? logger = null)
    {
        _settingsFilePath = settingsFilePath ?? PathDiscovery.ResolveConfigPath(McpServerSettings.UserConfigFileName);
        _logger = logger ?? NullLogger<McpServerSettingsManager>.Instance;
        _currentSettings = new McpServerSettings();
    }

    public async Task<McpServerSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(_settingsFilePath) && !Directory.Exists(_settingsFilePath))
            {
                _logger.LogDebug("McpServer user settings not found at {Path}; using managed defaults.", _settingsFilePath);
                CurrentSettings = McpServerSettings.CreateManagedDefault();
                return CurrentSettings.Clone();
            }

            using (await SerializedPathGate.AcquireAsync(_settingsFilePath, cancellationToken).ConfigureAwait(false))
            {
                var dto = await AtomicJsonFile.LoadAsync<UserMcpServerConfigDto?>(_settingsFilePath, s_jsonOptions).ConfigureAwait(false);
                if (dto is null)
                {
                    CurrentSettings = new McpServerSettings();
                }
                else
                {
                    CurrentSettings = new McpServerSettings
                    {
                        EnableDiscussion = dto.McpServer?.EnableDiscussion ?? false,
                        EnableChartExport = dto.McpServer?.EnableChartExport ?? false,
                        EnableLiveChartControl = dto.McpServer?.EnableLiveChartControl ?? false,
                        Toolset = McpToolsetProfiles.NormalizeText(dto.McpServer?.Toolset),
                        UseTextOnlyResponse = dto.McpServer?.UseTextOnlyResponse ?? false,
                        CompactDefaults = dto.McpServer?.CompactDefaults ?? false,
                        // Preserve false when an existing user config omits ProgressiveDiscovery (legacy compatibility).
                        ProgressiveDiscovery = dto.McpServer?.ProgressiveDiscovery ?? false,
                        MaxResponseTokens = dto.AiIntegration?.MaxResponseTokens ?? McpResponseTokenLimits.Default,
                        Discussion = dto.AiIntegration?.Discussion is not null
                            ? McpServerSettings.CloneDiscussion(dto.AiIntegration.Discussion)
                            : new DiscussionSettings()
                    };
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load McpServer settings from {Path}; reverting to defaults.", _settingsFilePath);
            CurrentSettings = new McpServerSettings();
        }

        return CurrentSettings.Clone();
    }

    public async Task SaveAsync(McpServerSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            var dto = new UserMcpServerConfigDto
            {
                McpServer = new McpServerSectionDto
                {
                    EnableDiscussion = settings.EnableDiscussion,
                    EnableChartExport = settings.EnableChartExport,
                    EnableLiveChartControl = settings.EnableLiveChartControl,
                    Toolset = McpToolsetProfiles.NormalizeText(settings.Toolset),
                    UseTextOnlyResponse = settings.UseTextOnlyResponse,
                    CompactDefaults = settings.CompactDefaults,
                    ProgressiveDiscovery = settings.ProgressiveDiscovery
                },
                AiIntegration = new AiIntegrationSectionDto
                {
                    MaxResponseTokens = settings.MaxResponseTokens,
                    Discussion = McpServerSettings.CloneDiscussion(settings.Discussion)
                }
            };

            var fresh = JsonSerializer.SerializeToNode(dto, s_jsonOptions)?.AsObject()
                ?? throw new InvalidOperationException("Failed to serialize McpServer settings.");

            using (await SerializedPathGate.AcquireAsync(_settingsFilePath, cancellationToken).ConfigureAwait(false))
            {
                var merged = await MergeWithExistingAsync(fresh, cancellationToken).ConfigureAwait(false);
                await AtomicJsonFile.SaveAsync(_settingsFilePath, merged, s_jsonOptions).ConfigureAwait(false);
            }

            CurrentSettings = settings.Clone();
            _logger.LogInformation("McpServer settings saved successfully to {Path}.", _settingsFilePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save McpServer settings to {Path}.", _settingsFilePath);
            throw;
        }
    }

    public void ResetToDefault()
    {
        CurrentSettings = McpServerSettings.CreateManagedDefault();
    }

    private async Task<JsonObject> MergeWithExistingAsync(JsonObject fresh, CancellationToken cancellationToken)
    {
        if (!File.Exists(_settingsFilePath))
        {
            return fresh;
        }

        JsonNode? parsed;
        try
        {
            using var stream = new FileStream(
                _settingsFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                useAsync: true);
            parsed = await JsonNode.ParseAsync(
                stream,
                new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to read existing McpServer settings from {Path}; overwriting with current settings.", _settingsFilePath);
            return fresh;
        }

        if (parsed is not JsonObject existing)
        {
            _logger.LogWarning("Existing McpServer settings at {Path} is not a JSON object; overwriting with current settings.", _settingsFilePath);
            return fresh;
        }

        MergeOwnedProperties(existing, fresh);
        return existing;
    }

    private static void MergeOwnedProperties(JsonObject target, JsonObject source)
    {
        foreach (var (key, sourceValue) in source)
        {
            if (sourceValue is JsonObject sourceChild && target[key] is JsonObject targetChild)
            {
                MergeOwnedProperties(targetChild, sourceChild);
                continue;
            }

            target[key] = sourceValue?.DeepClone();
        }
    }

    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    internal sealed class UserMcpServerConfigDto
    {
        public McpServerSectionDto McpServer { get; set; } = new();
        public AiIntegrationSectionDto AiIntegration { get; set; } = new();
    }

    internal sealed class McpServerSectionDto
    {
        public bool EnableDiscussion { get; set; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool EnableChartExport { get; set; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool EnableLiveChartControl { get; set; }

        public string? Toolset { get; set; }
        public bool UseTextOnlyResponse { get; set; }
        public bool CompactDefaults { get; set; }
        public bool? ProgressiveDiscovery { get; set; }
    }

    internal sealed class AiIntegrationSectionDto
    {
        public int? MaxResponseTokens { get; set; }
        public DiscussionSettings Discussion { get; set; } = new();
    }
}

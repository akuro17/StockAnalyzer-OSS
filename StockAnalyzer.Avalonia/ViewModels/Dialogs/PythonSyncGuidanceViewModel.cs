using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>
/// Platform-agnostic ViewModel for the Python sync setup guidance sub-window shown when
/// pre-sync environment validation fails.
/// </summary>
public partial class PythonSyncGuidanceViewModel : ViewModelBase
{
    private readonly IClipboardService? _clipboardService;

    public const string DefaultVenvSetupCommands =
        "cd StockAnalyzer.Python\n" +
        "python3 -m venv .venv\n" +
        "source .venv/bin/activate\n" +
        "python -m pip install -r requirements.txt";

    public const string WindowsVenvSetupCommands =
        "cd StockAnalyzer.Python\n" +
        "py -3 -m venv .venv\n" +
        ".venv\\Scripts\\Activate.ps1\n" +
        "python -m pip install -r requirements.txt";

    public const string DefaultAppSettingsSnippet =
        "\"Python\": {\n" +
        "  \"PythonPath\": \"/absolute/path/to/StockAnalyzer.Python/.venv/bin/python3\"\n" +
        "}";

    public const string WindowsAppSettingsSnippet =
        "\"Python\": {\n" +
        "  \"PythonPath\": null\n" +
        "}";

    public PythonSyncGuidanceViewModel(
        PythonSyncEnvironmentStatus status,
        bool tickerAlreadyRegistered = false,
        IClipboardService? clipboardService = null,
        bool? isWindows = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        _clipboardService = clipboardService;

        bool windows = isWindows ?? OperatingSystem.IsWindows();
        IsTickerAlreadyRegistered = tickerAlreadyRegistered;
        ReasonMessage = BuildReasonMessage(status);
        DiagnosticDetail = status.DiagnosticMessage;
        HasDiagnosticDetail = !string.IsNullOrWhiteSpace(status.DiagnosticMessage);
        SetupCommandsText = windows ? WindowsVenvSetupCommands : DefaultVenvSetupCommands;
        AppSettingsSnippetText = windows ? WindowsAppSettingsSnippet : DefaultAppSettingsSnippet;
        AppSettingsHeaderText = windows
            ? (LocalizationManager.Instance["PythonSyncGuide_AppSettingsHeader_Windows"] ??
               "2. Set Python:PythonPath to null (to use embedded Python) or a valid python.exe path in appsettings.json, then restart StockAnalyzer:")
            : (LocalizationManager.Instance["PythonSyncGuide_AppSettingsHeader"] ??
               "2. Set Python:PythonPath in appsettings.json and restart StockAnalyzer:");
    }

    /// <summary>Designer / parameterless fallback.</summary>
    public PythonSyncGuidanceViewModel()
        : this(new PythonSyncEnvironmentStatus(
            PythonSyncEnvironmentState.MissingRequiredPackages,
            null,
            null,
            PythonPackageSets.Update,
            "Missing required Python packages (yfinance, polars, pyarrow)."))
    {
    }

    public bool IsTickerAlreadyRegistered { get; }
    public string ReasonMessage { get; }
    public string DiagnosticDetail { get; }
    public bool HasDiagnosticDetail { get; }

    public string SetupCommandsText { get; }
    public string AppSettingsSnippetText { get; }
    public string AppSettingsHeaderText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCopyFeedback))]
    private string? _copyFeedbackMessage;

    public bool HasCopyFeedback => !string.IsNullOrWhiteSpace(CopyFeedbackMessage);

    [RelayCommand]
    private async Task CopyCommandsAsync()
    {
        if (_clipboardService == null)
        {
            return;
        }

        try
        {
            await _clipboardService.SetTextAsync(SetupCommandsText);
            CopyFeedbackMessage = LocalizationManager.Instance["PythonSyncGuide_Copied"] ?? "Commands copied.";
        }
        catch
        {
            // Best-effort clipboard write.
        }
    }

    private static string BuildReasonMessage(PythonSyncEnvironmentStatus status)
    {
        var loc = LocalizationManager.Instance;
        return status.State switch
        {
            PythonSyncEnvironmentState.ConfiguredPythonPathInvalid => string.Format(
                loc["PythonSyncGuide_Reason_ConfiguredPathInvalid"] ??
                "The configured Python:PythonPath in appsettings.json could not be found or is invalid: {0}",
                status.ConfiguredPythonPath ?? string.Empty),

            PythonSyncEnvironmentState.PythonExecutableMissing =>
                loc["PythonSyncGuide_Reason_ExecutableMissing"] ??
                "No Python 3 interpreter was found in PATH or VIRTUAL_ENV.",

            PythonSyncEnvironmentState.MissingRequiredPackages => string.Format(
                loc["PythonSyncGuide_Reason_MissingPackages"] ??
                "Required Python packages for market data sync are missing: {0}",
                string.Join(", ", status.MissingPackages)),

            PythonSyncEnvironmentState.ProbeTimedOut =>
                loc["PythonSyncGuide_Reason_ProbeTimedOut"] ??
                "Checking the Python environment timed out before completion.",

            PythonSyncEnvironmentState.ProbeFailed =>
                loc["PythonSyncGuide_Reason_ProbeFailed"] ??
                "Inspecting the configured Python environment failed.",

            _ => status.DiagnosticMessage
        };
    }
}

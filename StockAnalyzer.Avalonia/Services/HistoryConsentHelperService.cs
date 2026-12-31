using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Services.HistoryCorrection;

namespace StockAnalyzer.Avalonia.Services;

public interface IHistoryConsentLauncher
{
    Task<StorageBrokerTransactionResult> LaunchElevatedConsentAndCommitAsync(
        StorageBrokerOptions options,
        string previewId,
        string planDigest,
        string transactionId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Launches an isolated UAC-elevated (<c>High-IL</c>) confirmation helper route using the existing
/// application executable (<c>--confirm-history-transaction</c>) and verifies the resulting transaction
/// directly against the storage broker.
/// </summary>
public sealed class HistoryConsentHelperService : IHistoryConsentLauncher, IHistoryCorrectionConsentGateway
{
    public const string ConsentHelperFlag = "--confirm-history-transaction";

    private readonly IStorageBrokerClient _brokerClient;

    public HistoryConsentHelperService(IStorageBrokerClient brokerClient)
    {
        _brokerClient = brokerClient ?? throw new ArgumentNullException(nameof(brokerClient));
    }

    public Task<StorageBrokerTransactionResult> RequestConsentAndCommitAsync(
        StorageBrokerOptions options,
        string previewId,
        string planDigest,
        string transactionId,
        CancellationToken cancellationToken = default) =>
        LaunchElevatedConsentAndCommitAsync(options, previewId, planDigest, transactionId, cancellationToken);

    public static bool IsConsentHelperInvocation(string[] args) =>
        args is not null && args.Any(a => string.Equals(a, ConsentHelperFlag, StringComparison.OrdinalIgnoreCase));

    public async Task<StorageBrokerTransactionResult> LaunchElevatedConsentAndCommitAsync(
        StorageBrokerOptions options,
        string previewId,
        string planDigest,
        string transactionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!OperatingSystem.IsWindows())
        {
            return new StorageBrokerTransactionResult(
                false, StorageBrokerErrorCode.AuthorityUnavailable, "Elevated OS consent helper requires Windows.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return new StorageBrokerTransactionResult(
                false, StorageBrokerErrorCode.AuthorityUnavailable, "Unable to locate application executable for UAC consent helper.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = true,
            Verb = "runas",
        };
        psi.ArgumentList.Add(ConsentHelperFlag);
        psi.ArgumentList.Add("--endpoint");
        psi.ArgumentList.Add(options.EndpointName);
        psi.ArgumentList.Add("--preview-id");
        psi.ArgumentList.Add(previewId);
        psi.ArgumentList.Add("--plan-digest");
        psi.ArgumentList.Add(planDigest);
        psi.ArgumentList.Add("--transaction-id");
        psi.ArgumentList.Add(transactionId);
        if (!string.IsNullOrWhiteSpace(options.ExpectedServiceIdentity))
        {
            psi.ArgumentList.Add("--expected-server");
            psi.ArgumentList.Add(options.ExpectedServiceIdentity);
        }

        Process? proc;
        try
        {
            proc = Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
        {
            return new StorageBrokerTransactionResult(
                false, StorageBrokerErrorCode.ConsentRequired, "UAC elevation canceled by user.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
        }

        if (proc is null)
        {
            return new StorageBrokerTransactionResult(
                false, StorageBrokerErrorCode.AuthorityUnavailable, "Failed to launch UAC consent helper.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
        }

        using (proc)
        {
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (proc.ExitCode == 2)
            {
                return new StorageBrokerTransactionResult(
                    false, StorageBrokerErrorCode.ConsentRequired, "History correction confirmation canceled.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
            }
        }

        return await _brokerClient.GetTransactionStatusAsync(transactionId, cancellationToken).ConfigureAwait(false);
    }

    public static int RunConsentHelperProcess(string[] args)
    {
        string endpoint = GetArg(args, "--endpoint") ?? StorageBrokerOptions.DefaultEndpointName;
        string previewId = GetArg(args, "--preview-id") ?? string.Empty;
        string planDigest = GetArg(args, "--plan-digest") ?? string.Empty;
        string transactionId = GetArg(args, "--transaction-id") ?? string.Empty;
        string? expectedServer = GetArg(args, "--expected-server");

        var options = new StorageBrokerOptions
        {
            Enabled = true,
            EndpointName = endpoint,
            ExpectedServiceIdentity = expectedServer,
        };
        var client = new LocalIpcStorageBrokerClient(Options.Create(options));
        StorageBrokerConsentSummary summary = client.FetchConsentSummaryAsync(previewId).GetAwaiter().GetResult();
        if (!summary.Success || !string.Equals(summary.PlanDigest, planDigest, StringComparison.Ordinal))
        {
            return 3;
        }

        ConsentHelperApp.ActiveState = new ConsentUiState(client, summary, transactionId, planDigest);
        AppBuilder.Configure<ConsentHelperApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(Array.Empty<string>());

        return ConsentHelperApp.ResultExitCode;
    }

    private static string? GetArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private sealed record ConsentUiState(
        LocalIpcStorageBrokerClient Client,
        StorageBrokerConsentSummary Summary,
        string TransactionId,
        string PlanDigest);

    private sealed class ConsentHelperApp : Application
    {
        public static ConsentUiState? ActiveState { get; set; }
        public static int ResultExitCode { get; set; } = 2;

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && ActiveState is { } state)
            {
                var confirmBtn = new Button
                {
                    Content = "Confirm & Commit",
                    MinWidth = 130,
                    MinHeight = 36,
                    IsDefault = true,
                };
                var cancelBtn = new Button
                {
                    Content = "Cancel",
                    MinWidth = 100,
                    MinHeight = 36,
                    IsCancel = true,
                };

                string warnings = state.Summary.OrderedWarnings.Count == 0
                    ? "(none)"
                    : string.Join(Environment.NewLine, state.Summary.OrderedWarnings);

                var infoText = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"Symbol: {state.Summary.CanonicalSymbol}\n" +
                           $"Inserted: {state.Summary.InsertedCount}, Updated: {state.Summary.UpdatedCount}\n" +
                           $"Plan Digest: {state.PlanDigest}\n" +
                           $"Expires (UTC): {state.Summary.ConsentExpiresUtc:u}\n\n" +
                           $"Warnings:\n{warnings}",
                };

                var statusText = new TextBlock
                {
                    Foreground = Brushes.OrangeRed,
                    TextWrapping = TextWrapping.Wrap,
                    IsVisible = false,
                };

                var buttonRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 12,
                    Children = { confirmBtn, cancelBtn },
                };

                var root = new StackPanel
                {
                    Margin = new Thickness(20),
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = "Confirm History Correction (Elevated Authority)", FontWeight = FontWeight.Bold, FontSize = 16 },
                        infoText,
                        statusText,
                        buttonRow,
                    },
                };

                var window = new Window
                {
                    Title = "StockAnalyzer History Correction Consent",
                    Width = 540,
                    SizeToContent = SizeToContent.Height,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    CanResize = false,
                    Content = root,
                };

                cancelBtn.Click += (_, _) =>
                {
                    ResultExitCode = 2;
                    window.Close();
                };

                confirmBtn.Click += async (_, _) =>
                {
                    confirmBtn.IsEnabled = false;
                    cancelBtn.IsEnabled = false;
                    StorageBrokerTransactionResult result = await state.Client.CommitHistoryCorrectionAsync(
                        new StorageBrokerCommitRequest(state.Summary.PreviewId!, state.PlanDigest, state.TransactionId));
                    if (result.Success)
                    {
                        ResultExitCode = 0;
                        window.Close();
                    }
                    else
                    {
                        statusText.Text = $"{result.ErrorCode}: {result.Message}";
                        statusText.IsVisible = true;
                        cancelBtn.IsEnabled = true;
                    }
                };

                desktop.MainWindow = window;
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}

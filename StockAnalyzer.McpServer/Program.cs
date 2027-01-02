using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Discussion;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;

// The arguments are read before stdout is redirected: --version and a usage error never start a session.
McpCommandLineResult commandLine = McpCommandLine.Parse(args);
if (commandLine.Command is McpCommand.Invalid invalid)
{
    Console.Error.WriteLine(invalid.Message);
    return McpCommandLine.ExitInvalidUsage;
}

// stdout carries protocol messages only: keep the real stream for the transport and send every other
// Console.Out write (including stray ones from library code) to stderr.
Stream protocolOutput = Console.OpenStandardOutput();
Console.SetOut(Console.Error);

if (commandLine.Command is McpCommand.Version)
{
    WriteText(protocolOutput, McpHelpText.Version());
    return McpCommandLine.ExitOk;
}

if (commandLine.Command is McpCommand.ValidateLaunchArgs validate)
{
    WriteText(protocolOutput, FormatValidatedLaunchArgs(validate.Resolved) + "\n");
    return McpCommandLine.ExitOk;
}

if (commandLine.Command is McpCommand.InitPortfolio)
{
    // Human-run, before any server composition: creates the marker of the data folder this executable resolves (never an AI tool).
    PortfoliosLocation location = PortfoliosLocation.Default();
    string dataRoot = PortfolioLedgerInitializer.GetDataRoot(location);
    PortfolioInitializeStatus status = await PortfolioLedgerInitializer.InitializeAsync(location);
    int exitCode = McpCommandLine.InitPortfolioExitCode(status);
    string message = McpCommandLine.InitPortfolioMessage(status, dataRoot);
    if (exitCode == McpCommandLine.ExitOk)
    {
        WriteText(protocolOutput, message);
    }
    else
    {
        Console.Error.Write(message);
    }

    return exitCode;
}

if (commandLine.Command is McpCommand.ExportCharts exportCharts)
{
    using var exportCts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        exportCts.Cancel();
    };

    using var stdoutWriter = new StreamWriter(
        protocolOutput,
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        bufferSize: 4096,
        leaveOpen: true)
    {
        NewLine = "\n",
    };

    return await ChartExportCliRunner.RunAsync(
        exportCharts.Options,
        AppContext.BaseDirectory,
        stdoutWriter,
        Console.Error,
        exportCts.Token);
}

if (commandLine.Command is McpCommand.ImportSearchKnowledge importKnowledge)
{
    return await SearchMaintenanceCliRunner.RunWithConsoleCancellationAsync(
        protocolOutput,
        Console.Error,
        (stdout, stderr, token) => SearchMaintenanceCliRunner.RunImportAsync(importKnowledge.Options, stdout, stderr, token));
}

if (commandLine.Command is McpCommand.RebuildSearchIndex rebuildIndex)
{
    return await SearchMaintenanceCliRunner.RunWithConsoleCancellationAsync(
        protocolOutput,
        Console.Error,
        (stdout, stderr, token) => SearchMaintenanceCliRunner.RunRebuildAsync(rebuildIndex.Options, stdout, stderr, token));
}

if (commandLine.Command is McpCommand.VerifyBackupPackage verifyBackup)
{
    return await SearchMaintenanceCliRunner.RunWithConsoleCancellationAsync(
        protocolOutput,
        Console.Error,
        (stdout, stderr, token) => BackupVerificationCliRunner.RunAsync(verifyBackup.Options, stdout, stderr, token));
}

// The help builds the tool registry like a session does, but stays silent (its stdout is the help text, its stderr empty).
var log = new LogSink(Console.Error, quiet: commandLine.Command is McpCommand.Help);
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

McpServerRuntime runtime;
try
{
    runtime = McpServerComposition.Create(
        McpServerComposition.LoadConfiguration(AppContext.BaseDirectory, dataDirOverride: commandLine.DataDir, log: log),
        log,
        enableExecution: commandLine.EnableExecution,
        allowUnisolatedExecution: commandLine.AllowUnisolatedExecution,
        enableDiscussion: commandLine.EnableDiscussion,
        enableNotesWrite: commandLine.EnableNotesWrite,
        enablePortfolioWrite: commandLine.EnablePortfolioWrite,
        enableChartExport: commandLine.EnableChartExport,
        enableWatchlistWrite: commandLine.EnableWatchlistWrite,
        enableDrawingsWrite: commandLine.EnableDrawingsWrite,
        enableLiveChartControl: commandLine.EnableLiveChartControl,
        toolsets: commandLine.Toolsets,
        responseFormat: commandLine.ResponseFormat,
        compactDefaults: commandLine.CompactDefaults,
        progressiveDiscovery: commandLine.ProgressiveDiscovery,
        trainingLimitSource: commandLine.EnableExecution ? StockAnalyzer.Core.Services.ReadOnlyFileTrainingLimitSource.ForApplicationData() : null);
}
catch (Exception error) when (error is McpLimitsException or ExecutionLimitsException or DiscussionLimitsException or NotesWriteSettingsException or PortfolioWriteSettingsException or PortfolioMarketRateSettingsException)
{
    log.Error($"Invalid configuration: {error.Message}");
    return McpCommandLine.ExitInvalidConfiguration;
}

using (runtime)
{
    if (commandLine.Command is McpCommand.Help help)
    {
        if (help.ToolName is null)
        {
            WriteText(protocolOutput, McpHelpText.Overview(runtime.Tools, commandLine.EnableExecution));
            return McpCommandLine.ExitOk;
        }

        if (!McpHelpText.TryTool(runtime.Tools, commandLine.EnableExecution, help.ToolName, out string detail, out string toolError))
        {
            Console.Error.WriteLine(toolError);
            return McpCommandLine.ExitInvalidUsage;
        }

        WriteText(protocolOutput, detail);
        return McpCommandLine.ExitOk;
    }

    // The execution gateway (and its start-up clean-up) is built before the first request, never for the help.
    try
    {
        if (commandLine.EnableExecution)
        {
            log.Info("Execution tools enabled: jobs isolate artifacts to OS temporary folders under current user privileges without OS/network sandboxing.");
        }

        runtime.PrepareExecution();
    }
    catch (Exception error)
    {
        // The server keeps serving the read-only tools; each execution call then ends as an unexpected error.
        log.Error($"The execution gateway could not start: {error.GetType().Name}");
    }

    return await McpServerHost.RunAsync(
        Console.OpenStandardInput(),
        protocolOutput,
        runtime.Dispatcher,
        runtime.Limits.MaxRequestBytes,
        log,
        cancellation.Token,
        runtime.DegradedShutdownToken,
        () => runtime.IsDegradedDraining);
}

static void WriteText(Stream destination, string text)
{
    byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
    destination.Write(bytes, 0, bytes.Length);
    destination.Flush();
}

static string FormatValidatedLaunchArgs(McpCommandLineResult resolved)
{
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream))
    {
        writer.WriteStartObject();
        writer.WriteBoolean("valid", true);
        writer.WriteBoolean("progressiveDiscovery", resolved.ProgressiveDiscovery);
        writer.WriteStartArray("toolsets");
        if (resolved.Toolsets is null)
        {
            writer.WriteStringValue(McpToolsetProfiles.All);
        }
        else
        {
            foreach (string profile in resolved.Toolsets)
            {
                writer.WriteStringValue(profile);
            }
        }

        writer.WriteEndArray();
        writer.WriteBoolean("enableExecution", resolved.EnableExecution);
        writer.WriteBoolean("allowUnisolatedExecution", resolved.AllowUnisolatedExecution);
        writer.WriteBoolean("enableDiscussion", resolved.EnableDiscussion);
        writer.WriteBoolean("enableNotesWrite", resolved.EnableNotesWrite);
        writer.WriteBoolean("enablePortfolioWrite", resolved.EnablePortfolioWrite);
        writer.WriteBoolean("enableChartExport", resolved.EnableChartExport);
        writer.WriteBoolean("enableWatchlistWrite", resolved.EnableWatchlistWrite);
        writer.WriteBoolean("enableDrawingsWrite", resolved.EnableDrawingsWrite);
        writer.WriteBoolean("enableLiveChartControl", resolved.EnableLiveChartControl);
        writer.WriteString("responseFormat", resolved.ResponseFormat == McpResponseFormat.TextOnly
            ? McpToolsetProfiles.TextOnlyResponseFormat
            : McpToolsetProfiles.DualResponseFormat);
        writer.WriteBoolean("compactDefaults", resolved.CompactDefaults);
        if (resolved.DataDir is not null)
        {
            writer.WriteString("dataDir", resolved.DataDir);
        }
        writer.WriteEndObject();
    }

    return Encoding.UTF8.GetString(stream.ToArray());
}

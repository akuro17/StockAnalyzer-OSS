using System;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.Training;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>What the execution tools share: the mapping of the gateway's exceptions to tool error codes, and the names of the job arguments.</summary>
internal static class ExecutionToolSupport
{
    public const string JobIdArgument = "jobId";
    public const string ArtifactIdArgument = "artifactId";

    public const string SupervisedKind = "supervised";
    public const string ReinforcementLearningKind = "reinforcement_learning";
    public const string PortfolioReinforcementLearningKind = "portfolio_reinforcement_learning";

    private const string Ellipsis = "...";

    private static readonly Regex RestOfRemovedPath = new(
        Regex.Escape(ErrorMessageSanitizer.Placeholder) + @"[\\/][^\s""']*", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string KindName(TrainingJobKind kind) => kind switch
    {
        TrainingJobKind.ReinforcementLearning => ReinforcementLearningKind,
        TrainingJobKind.PortfolioReinforcementLearning => PortfolioReinforcementLearningKind,
        _ => SupervisedKind,
    };

    public static string Clean(ErrorMessageSanitizer sanitizer, string text, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(sanitizer);
        string clean = RestOfRemovedPath.Replace(sanitizer.Sanitize(text), ErrorMessageSanitizer.Placeholder);
        return clean.Length > maxChars ? clean[..(maxChars - Ellipsis.Length)] + Ellipsis : clean;
    }

    /// <summary>PYTHON_ENV_MISSING on Windows with no configured interpreter. No hint of this code names a path: a manual command would carry one.</summary>
    public const string PythonEnvironmentHint = "Start StockAnalyzer once to install the embedded Python.";

    /// <summary>PYTHON_ENV_MISSING when the configured interpreter cannot be used.</summary>
    public const string ConfiguredPythonHint = "The interpreter set in Python:PythonPath of appsettings.json cannot be used. Set the full path of an existing file without surrounding spaces or quotes, or clear it, then restart the server.";

    /// <summary>PYTHON_ENV_MISSING outside Windows with no configured interpreter (no embedded Python is installed there).</summary>
    public const string NonWindowsPythonHint = "Set Python:PythonPath in appsettings.json to a Python 3.13 interpreter that has the training packages, then restart the server.";

    /// <summary>The only hint of PYTHON_ENV_MISSING for reinforcement learning: it uses the application's managed training environment, not the embedded Python, and a command would carry a path.</summary>
    public const string RlEnvironmentHint = "Set up the application's training Python environment (the one the RL window uses), then retry.";

    /// <summary>The only hint of PYTHON_ENV_MISSING for missing trainer scripts, on every platform and for every kind of training. It names no path.</summary>
    public const string TrainerFilesHint = "This installation lacks the trainer files. Install a release that contains them, or add the training scripts of the same version, then retry.";

    /// <summary>The only hint of SANDBOX_PATH_TOO_LONG: the cause is the temporary folder of the server process, which only the client's launch settings change (no path is named).</summary>
    public const string PathTooLongHint = "Set the TEMP and TMP environment variables of the server process to a short folder, then restart the server.";

    /// <summary>The argument of a call that names no member of the request (the second kind of rule failure names none).</summary>
    private const string WholeRequestParameter = "request";

    /// <summary>The tool error for an exception the gateway documents; false for any other exception (it stays an unexpected error).</summary>
    public static bool TryMap(Exception error, out ToolException mapped)
    {
        mapped = error switch
        {
            ExecutionAdmissionDeniedException denied => new ToolException(
                ToolErrorCodes.ForbiddenOperation, denied.Message),
            ExecutionRequestInvalidException invalid => new ToolException(
                ToolErrorCodes.InvalidArgument, invalid.Message, invalid.ParameterName is null ? WholeRequestParameter : CamelCase(invalid.ParameterName)),
            ExecutionBusyException => new ToolException(
                ToolErrorCodes.ExecutionBusy, "The allowed number of training jobs is already running.", hint: "Poll sa_get_training_status until a job ends, or stop one with sa_cancel_training."),
            JobNotFoundException => new ToolException(
                ToolErrorCodes.JobNotFound, "No training job has this id.", JobIdArgument, "The jobs of a previous session are gone; start a new job with sa_start_training."),
            ArtifactNotFoundException => new ToolException(
                ToolErrorCodes.ArtifactNotFound, "No such model: the job has not succeeded, or its files were removed.", ArtifactIdArgument,
                "Use the artifactId of a succeeded job from sa_get_training_status, or 'latest'."),
            PythonEnvironmentMissingException { ConfiguredPath: true } => new ToolException(
                ToolErrorCodes.PythonEnvMissing, "The configured Python interpreter cannot be used.", hint: ConfiguredPythonHint),
            PythonEnvironmentMissingException when OperatingSystem.IsWindows() => new ToolException(
                ToolErrorCodes.PythonEnvMissing, "The embedded Python interpreter is not installed.", hint: PythonEnvironmentHint),
            PythonEnvironmentMissingException => new ToolException(
                ToolErrorCodes.PythonEnvMissing, "No Python interpreter is configured.", hint: NonWindowsPythonHint),
            TrainingScriptsMissingException missing => new ToolException(
                ToolErrorCodes.PythonEnvMissing, missing.Message, hint: TrainerFilesHint),
            RlEnvironmentMissingException rl => new ToolException(
                ToolErrorCodes.PythonEnvMissing,
                rl.MissingModule is null
                    ? "The managed Python environment for reinforcement learning is not installed."
                    : $"The managed Python environment for reinforcement learning cannot import the Python module '{rl.MissingModule}'.",
                hint: RlEnvironmentHint),
            ExecutionPathTooLongException tooLong => new ToolException(
                ToolErrorCodes.SandboxPathTooLong,
                $"The temporary folder of the server is too deep: the files of a job would need paths of {tooLong.RequiredChars} characters, and the trainer cannot open paths of {ExecutionLimits.PathCharsLimit} characters or more.",
                hint: PathTooLongHint),
            InsufficientStoredDataException insufficient => new ToolException(
                ToolErrorCodes.InsufficientMarketData,
                insufficient.AvailableBars == 0
                    ? "The symbol has no usable stored daily bars (a stored equity with its metadata is required)."
                    : $"The stored daily data of the symbol is not enough: {insufficient.RequiredBars} bars are required, {insufficient.AvailableBars} are stored.",
                "symbol",
                "Update the stored data of the symbol, or choose another symbol."),
            _ => null!,
        };
        return mapped is not null;
    }

    /// <summary>Runs <paramref name="action"/>; a documented gateway exception becomes the matching <see cref="ToolException"/>.</summary>
    public static T Guard<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception error) when (TryMap(error, out ToolException mapped))
        {
            throw mapped;
        }
    }

    /// <summary>A job id must have the shape the gateway makes (<see cref="TrainingRunId"/>); anything else is a malformed argument, not an unknown job.</summary>
    public static string JobId(JsonElement arguments)
    {
        string jobId = ToolArgs.String(arguments, JobIdArgument)!;
        if (!TrainingRunId.IsValid(jobId))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{JobIdArgument}' is not a job id.", JobIdArgument, "Use the jobId returned by sa_start_training, sa_start_rl_training, or sa_start_portfolio_rl_training (format: yyyyMMdd-HHmmssfff-{8 hex}).");
        }

        return jobId;
    }

    public static string CamelCase(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>Shared schema for execution tools accepting only a required <c>jobId</c>.</summary>
    public static string BuildJobIdOnlySchema(string description)
        => ToolSchema.Object().String(JobIdArgument, description, required: true).Build();

    /// <summary>Shared schema prefix for execution tools targeting a registered model, symbol, and optional <c>asOfDate</c>.</summary>
    public static ToolSchema BuildRegisteredModelSymbolSchema(
        string modelIdArgument,
        string symbolArgument,
        string asOfDateArgument,
        string modelDescription,
        string symbolDescription,
        string asOfDescription,
        bool symbolRequired = true)
        => ToolSchema.Object()
            .String(modelIdArgument, modelDescription, required: true)
            .String(symbolArgument, symbolDescription, required: symbolRequired)
            .String(asOfDateArgument, asOfDescription);
}

using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Execution;

namespace StockAnalyzer.McpServer.CommandLine;

/// <summary>What the process was asked to do.</summary>
internal abstract record McpCommand
{
    private McpCommand()
    {
    }

    /// <summary>The stdio session (no arguments, or only option tokens such as <see cref="McpCommandLine.EnableExecutionToken"/> and <see cref="McpCommandLine.EnableDiscussionToken"/>).</summary>
    public sealed record Run : McpCommand;

    /// <summary>Print the help and exit; <paramref name="ToolName"/> is null for the overview.</summary>
    public sealed record Help(string? ToolName) : McpCommand;

    public sealed record Version : McpCommand;

    /// <summary>Create the portfolio protocol marker of the data folder and exit (human-run; never offered as a tool).</summary>
    public sealed record InitPortfolio : McpCommand;

    /// <summary>The arguments are wrong; <paramref name="Message"/> is the one line for standard error.</summary>
    public sealed record Invalid(string Message) : McpCommand;
}

internal sealed record McpCommandLineResult(
    McpCommand Command,
    bool EnableExecution,
    bool EnableDiscussion = false,
    IReadOnlyList<string>? Toolsets = null,
    McpResponseFormat ResponseFormat = McpResponseFormat.Dual,
    bool CompactDefaults = false,
    bool ProgressiveDiscovery = false,
    bool EnableNotesWrite = false,
    bool EnablePortfolioWrite = false);

/// <summary>
/// Reads the command-line arguments. A pure function: it touches no stream and starts nothing, so it can run before the
/// process redirects standard output for the protocol.
/// </summary>
internal static class McpCommandLine
{
    public const string HelpToken = "--help";
    public const string VersionToken = "--version";
    public const string InitPortfolioToken = "--init-portfolio";
    public const string EnableExecutionToken = "--enable-execution";
    public const string EnableDiscussionToken = McpToolsetProfiles.EnableDiscussionToken;
    public const string EnableNotesWriteToken = "--enable-notes-write";
    public const string EnablePortfolioWriteToken = "--enable-portfolio-write";
    public const string ToolsetToken = McpToolsetProfiles.ToolsetToken;
    public const string ResponseFormatToken = McpToolsetProfiles.ResponseFormatToken;
    public const string DualFormat = McpToolsetProfiles.DualResponseFormat;
    public const string TextOnlyFormat = McpToolsetProfiles.TextOnlyResponseFormat;
    public const string CompactDefaultsToken = McpToolsetProfiles.CompactDefaultsToken;
    public const string ProgressiveDiscoveryToken = McpToolsetProfiles.ProgressiveDiscoveryToken;

    /// <summary>Exit code of a normal end.</summary>
    public const int ExitOk = 0;

    /// <summary>Exit code of a portfolio initialization that did not complete (see <see cref="InitPortfolioToken"/>).</summary>
    public const int ExitInitializationFailed = 1;

    /// <summary>Exit code of a configured limit outside its hard band.</summary>
    public const int ExitInvalidConfiguration = 2;

    /// <summary>Exit code of wrong command-line arguments (EX_USAGE).</summary>
    public const int ExitInvalidUsage = 64;

    /// <summary>The tokens that ask for the help; the first is the canonical one.</summary>
    public static IReadOnlyList<string> HelpTokens { get; } = new[] { HelpToken, "-h", "-?", "/?" };

    private const int MaxEchoedTokenChars = 100;
    private const string EchoEllipsis = "...";

    /// <summary>Tokens are case-sensitive and processed left to right; a token after a help token that starts with neither '-' nor '/' is a tool name.</summary>
    public static McpCommandLineResult Parse(string[] args)
    {
        bool help = false;
        bool version = false;
        bool initPortfolio = false;
        bool enableExecution = false;
        bool enableDiscussion = false;
        bool enableNotesWrite = false;
        bool enablePortfolioWrite = false;
        bool compactDefaults = false;
        bool progressiveDiscovery = false;
        string? toolName = null;
        IReadOnlyList<string>? toolsets = null;
        McpResponseFormat? responseFormat = null;
        int processed = 0;

        for (int index = 0; index < args.Length; index++)
        {
            string token = args[index];
            if (version || initPortfolio)
            {
                return Invalid(token);
            }

            if (HelpTokens.Contains(token, StringComparer.Ordinal))
            {
                if (help)
                {
                    return Invalid(token);
                }

                help = true;
                if (index + 1 < args.Length && !StartsLikeOption(args[index + 1]))
                {
                    toolName = args[++index];
                    processed++;
                }
            }
            else if (string.Equals(token, VersionToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                version = true;
            }
            else if (string.Equals(token, InitPortfolioToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                initPortfolio = true;
            }
            else if (string.Equals(token, EnableExecutionToken, StringComparison.Ordinal))
            {
                enableExecution = true;
            }
            else if (string.Equals(token, EnableDiscussionToken, StringComparison.Ordinal))
            {
                enableDiscussion = true;
            }
            else if (string.Equals(token, EnableNotesWriteToken, StringComparison.Ordinal))
            {
                enableNotesWrite = true;
            }
            else if (string.Equals(token, EnablePortfolioWriteToken, StringComparison.Ordinal))
            {
                enablePortfolioWrite = true;
            }
            else if (string.Equals(token, CompactDefaultsToken, StringComparison.Ordinal))
            {
                if (compactDefaults)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                compactDefaults = true;
            }
            else if (string.Equals(token, ProgressiveDiscoveryToken, StringComparison.Ordinal))
            {
                if (progressiveDiscovery)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                progressiveDiscovery = true;
            }
            else if (string.Equals(token, ToolsetToken, StringComparison.Ordinal))
            {
                if (toolsets is not null)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                if (index + 1 >= args.Length)
                {
                    return InvalidMessage(InvalidToolsetMessage(string.Empty));
                }

                string rawToolsets = args[++index];
                processed++;
                if (!McpToolsetCatalog.TryParse(rawToolsets, out IReadOnlyList<string> parsedToolsets))
                {
                    return InvalidMessage(InvalidToolsetMessage(rawToolsets));
                }

                toolsets = parsedToolsets;
            }
            else if (string.Equals(token, ResponseFormatToken, StringComparison.Ordinal))
            {
                if (responseFormat is not null)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                if (index + 1 >= args.Length)
                {
                    return InvalidMessage(InvalidResponseFormatMessage(string.Empty));
                }

                string rawFormat = args[++index];
                processed++;
                if (string.Equals(rawFormat, DualFormat, StringComparison.Ordinal))
                {
                    responseFormat = McpResponseFormat.Dual;
                }
                else if (string.Equals(rawFormat, TextOnlyFormat, StringComparison.Ordinal))
                {
                    responseFormat = McpResponseFormat.TextOnly;
                }
                else
                {
                    return InvalidMessage(InvalidResponseFormatMessage(rawFormat));
                }
            }
            else
            {
                return Invalid(token);
            }

            processed++;
        }

        McpCommand command = version ? new McpCommand.Version() : initPortfolio ? new McpCommand.InitPortfolio() : help ? new McpCommand.Help(toolName) : new McpCommand.Run();
        return new McpCommandLineResult(command, enableExecution, enableDiscussion, toolsets, responseFormat ?? McpResponseFormat.Dual, compactDefaults, progressiveDiscovery, enableNotesWrite, enablePortfolioWrite);
    }

    /// <summary>The one-line message for an argument that is not accepted; an over-long token is cut so the line stays short.</summary>
    public static string UnknownArgumentMessage(string token)
        => $"Unknown argument '{TruncateForEcho(token)}'. Run with {HelpToken}.";

    public static string DuplicateArgumentMessage(string token)
        => $"Duplicate argument '{TruncateForEcho(token)}'. Run with {HelpToken}.";

    public static string UnknownToolMessage(string name)
        => $"Unknown tool '{TruncateForEcho(name)}'. Run with {HelpToken}.";

    public static string InvalidToolsetMessage(string value)
        => $"Invalid {ToolsetToken} value '{TruncateForEcho(value)}'. Allowed: {string.Join(", ", McpToolsetCatalog.AllowedProfiles)}. Run with {HelpToken}.";

    public static string InvalidResponseFormatMessage(string value)
        => $"Invalid {ResponseFormatToken} value '{TruncateForEcho(value)}'. Allowed: {DualFormat}, {TextOnlyFormat}. Run with {HelpToken}.";

    /// <summary>The line (LF-terminated) that <see cref="InitPortfolioToken"/> prints for <paramref name="status"/>; <paramref name="dataRoot"/> is the full data folder path.</summary>
    public static string InitPortfolioMessage(PortfolioInitializeStatus status, string dataRoot) => status switch
    {
        PortfolioInitializeStatus.Initialized => $"Initialized the portfolio protocol marker in {dataRoot}.\n",
        PortfolioInitializeStatus.AlreadyInitialized => $"The portfolio protocol marker already exists in {dataRoot}.\n",
        PortfolioInitializeStatus.DataRootMissing => $"The data folder does not exist: {dataRoot}\n",
        PortfolioInitializeStatus.LedgerExists => "Portfolio files already exist. Start the StockAnalyzer application once instead.\n",
        PortfolioInitializeStatus.MarkerUnsupported => "The existing portfolio protocol marker is not supported and was not changed.\n",
        PortfolioInitializeStatus.Busy => "The portfolio ledger is locked by another process. Retry later.\n",
        _ => "The portfolio ledger cannot be read or written.\n",
    };

    /// <summary>The exit code of <see cref="InitPortfolioToken"/>: 0 when the marker exists afterwards, else <see cref="ExitInitializationFailed"/>.</summary>
    public static int InitPortfolioExitCode(PortfolioInitializeStatus status)
        => status is PortfolioInitializeStatus.Initialized or PortfolioInitializeStatus.AlreadyInitialized ? ExitOk : ExitInitializationFailed;

    private static string TruncateForEcho(string token)
        => token.Length > MaxEchoedTokenChars ? token[..MaxEchoedTokenChars] + EchoEllipsis : token;

    private static bool StartsLikeOption(string token) => token.StartsWith('-') || token.StartsWith('/');

    private static McpCommandLineResult Invalid(string token)
        => InvalidMessage(UnknownArgumentMessage(token));

    private static McpCommandLineResult InvalidMessage(string message)
        => new(new McpCommand.Invalid(message), EnableExecution: false);
}

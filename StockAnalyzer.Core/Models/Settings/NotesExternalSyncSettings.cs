namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// How the application looks for Notes written by another process, bound from the "NotesExternalSync" section of appsettings.json.
/// The values are read once at application start: a change needs a restart.
/// </summary>
public sealed record NotesExternalSyncSettings
{
    public const string SectionName = "NotesExternalSync";
    public const int DefaultPollSeconds = 5;
    public const int MinPollSeconds = 1;
    public const int MaxPollSeconds = 3600;

    /// <summary>Seconds between two looks. A value that is not an integer, or outside <see cref="MinPollSeconds"/>..<see cref="MaxPollSeconds"/>, is reported and replaced by the default.</summary>
    public int PollSeconds { get; set; } = DefaultPollSeconds;
}

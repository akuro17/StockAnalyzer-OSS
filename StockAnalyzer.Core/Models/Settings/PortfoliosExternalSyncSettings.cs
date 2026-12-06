namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// How the application polls for portfolio transactions written by another process, bound from the
/// <c>PortfoliosExternalSync</c> section of <c>appsettings.json</c>. Bounds share <see cref="NotesExternalSyncSettings"/>.
/// </summary>
public sealed record PortfoliosExternalSyncSettings
{
    public const string SectionName = "PortfoliosExternalSync";
    public const int DefaultPollSeconds = NotesExternalSyncSettings.DefaultPollSeconds;
    public const int MinPollSeconds = NotesExternalSyncSettings.MinPollSeconds;
    public const int MaxPollSeconds = NotesExternalSyncSettings.MaxPollSeconds;

    /// <summary>Seconds between polls. Values that are not integers or outside <see cref="MinPollSeconds"/>..<see cref="MaxPollSeconds"/> warn and fall back to <see cref="DefaultPollSeconds"/>.</summary>
    public int PollSeconds { get; set; } = DefaultPollSeconds;
}

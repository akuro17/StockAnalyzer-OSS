namespace StockAnalyzer.Core.Models.HistoryCorrection;

public enum HistoryRegenerationStatus
{
    Succeeded = 0,
    InvalidSymbol = 1,
    BlockedOwnership = 2,
    AuthorityUnavailable = 3,
    EmptyOrInvalidSource = 4,
    SourceChanged = 5,
    QuarantineBlocked = 6,
    GenerationFailed = 7,
    Busy = 8,
}

public sealed record HistoryRegenerationResult(
    bool Succeeded,
    HistoryRegenerationStatus Status,
    string CanonicalSymbol,
    string? ErrorMessage,
    string? SourceSha256,
    long? ResultingGeneration = null);

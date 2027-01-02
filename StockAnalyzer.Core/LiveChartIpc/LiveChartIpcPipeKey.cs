using System;
using StockAnalyzer.Core.Discussion;

namespace StockAnalyzer.Core.LiveChartIpc;

/// <summary>
/// Builds the per-user, per-data-directory named pipe identifier for the Live Chart IPC Bridge.
/// Reuses <see cref="DiscussionSharingKey.Normalize"/> and <see cref="DiscussionSharingKey.Hash8"/>.
/// </summary>
public static class LiveChartIpcPipeKey
{
    /// <summary>
    /// Builds a deterministic pipe name scoped to the OS user and normalized daily data directory.
    /// A non-empty <paramref name="testSuffix"/> isolates test instances and must match <c>^[A-Za-z0-9_-]{1,32}$</c>.
    /// </summary>
    public static string BuildPipeName(string userName, string resolvedDailyDataPath, string? testSuffix = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(resolvedDailyDataPath);

        string userHash8 = DiscussionSharingKey.Hash8(userName);
        string dataHash8 = DiscussionSharingKey.Hash8(DiscussionSharingKey.Normalize(resolvedDailyDataPath));
        string baseName = $"{LiveChartIpcLimits.PipeNamePrefix}.{userHash8}.{dataHash8}";

        if (string.IsNullOrEmpty(testSuffix))
        {
            return baseName;
        }

        if (!IsValidTestSuffix(testSuffix))
        {
            throw new ArgumentException(
                $"Invalid testSuffix. Expected 1..{LiveChartIpcLimits.MaxTestSuffixLength} characters matching [A-Za-z0-9_-].",
                nameof(testSuffix));
        }

        return $"{baseName}.{testSuffix}";
    }

    /// <summary>
    /// Returns true when <paramref name="testSuffix"/> matches <c>^[A-Za-z0-9_-]{1,32}$</c>.
    /// </summary>
    public static bool IsValidTestSuffix(string testSuffix)
    {
        if (string.IsNullOrEmpty(testSuffix) || testSuffix.Length > LiveChartIpcLimits.MaxTestSuffixLength)
        {
            return false;
        }

        foreach (char c in testSuffix)
        {
            bool isAsciiLetter = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
            bool isAsciiDigit = c >= '0' && c <= '9';
            if (!isAsciiLetter && !isAsciiDigit && c != '_' && c != '-')
            {
                return false;
            }
        }

        return true;
    }
}

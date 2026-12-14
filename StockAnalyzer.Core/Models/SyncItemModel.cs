using System;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Models
{
    /// <summary>
    /// Model representing an individual ticker's synchronization state.
    /// </summary>
    public class SyncItemModel
    {
        public const int MaxErrorSummaryLength = 180;
        public const int MaxErrorTooltipLength = 600;

        public SyncItemModel() { }

        public SyncItemModel(string symbol, string period)
        {
            Symbol = symbol;
            Period = period;
            Status = SyncStatus.Waiting;
        }

        /// <summary>
        /// The stock ticker symbol.
        /// </summary>
        public string Symbol { get; set; } = string.Empty;

        /// <summary>
        /// The time series period (e.g., Daily, Weekly).
        /// </summary>
        public string Period { get; set; } = string.Empty;

        /// <summary>
        /// Progress percentage (0 to 100).
        /// </summary>
        public double Progress { get; set; }

        /// <summary>
        /// Numerical progress representation (e.g., "10,500 / 12,345").
        /// </summary>
        public string ProgressText { get; set; } = string.Empty;

        /// <summary>
        /// Current synchronization status.
        /// </summary>
        public SyncStatus Status { get; set; }

        /// <summary>
        /// Sanitized error message if status is Error.
        /// </summary>
        public string? ErrorMessage { get; set; }

        /// <summary>
        /// Concise single-line error summary suitable for grid row display.
        /// </summary>
        public string? ErrorSummary { get; private set; }

        /// <summary>
        /// Bounded error text suitable for hover tooltips.
        /// </summary>
        public string? ErrorTooltip { get; private set; }

        /// <summary>
        /// The last time high-level progress was reported.
        /// </summary>
        public DateTime? LastUpdated { get; set; }

        public void UpdateProgress(double progress, string text)
        {
            Progress = progress;
            ProgressText = text;
            LastUpdated = DateTime.Now;
        }

        public void MarkWaiting()
        {
            Status = SyncStatus.Waiting;
            Progress = 0;
            ProgressText = "Waiting";
            ErrorMessage = null;
            ErrorSummary = null;
            ErrorTooltip = null;
            LastUpdated = DateTime.Now;
        }

        public void MarkSyncing()
        {
            Status = SyncStatus.Syncing;
            ErrorMessage = null;
            ErrorSummary = null;
            ErrorTooltip = null;
            LastUpdated = DateTime.Now;
        }

        public void MarkComplete()
        {
            Status = SyncStatus.Completed;
            Progress = 100;
            ProgressText = "Complete";
            ErrorMessage = null;
            ErrorSummary = null;
            ErrorTooltip = null;
            LastUpdated = DateTime.Now;
        }

        public void MarkError(string error)
        {
            string normalized = string.IsNullOrWhiteSpace(error) ? "Unknown error" : error;
            Status = SyncStatus.Error;
            ErrorMessage = ExceptionSanitizer.Sanitize(normalized);
            ErrorSummary = FormatErrorSummary(ErrorMessage);
            ErrorTooltip = FormatErrorTooltip(ErrorMessage);
            ProgressText = ErrorSummary ?? "Error";
            LastUpdated = DateTime.Now;
        }

        public void MarkCanceled()
        {
            Status = SyncStatus.Canceled;
            ErrorMessage = "Canceled";
            ErrorSummary = null;
            ErrorTooltip = null;
            LastUpdated = DateTime.Now;
        }

        /// <summary>
        /// Extracts a concise single-line summary from a sanitized error message, prioritizing
        /// Python <c>ModuleNotFoundError</c> / <c>ImportError</c> lines when present.
        /// </summary>
        public static string? FormatErrorSummary(string? sanitizedError)
        {
            if (string.IsNullOrWhiteSpace(sanitizedError))
            {
                return null;
            }

            string? firstLine = null;
            string? importErrorLine = null;

            var lines = sanitizedError.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            foreach (var rawLine in lines)
            {
                var line = rawLine.Replace('\t', ' ').Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (firstLine == null)
                {
                    if (string.Equals(line, "Logs:", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    firstLine = line;
                }

                if (importErrorLine == null &&
                    (line.Contains("ModuleNotFoundError:", StringComparison.Ordinal) ||
                     line.Contains("ImportError:", StringComparison.Ordinal)))
                {
                    importErrorLine = line;
                }
            }

            if (firstLine == null)
            {
                return null;
            }

            string summary = importErrorLine != null && !string.Equals(importErrorLine, firstLine, StringComparison.Ordinal)
                ? $"{firstLine} — {importErrorLine}"
                : firstLine;

            return summary.Length <= MaxErrorSummaryLength
                ? summary
                : summary[..(MaxErrorSummaryLength - 3)] + "...";
        }

        /// <summary>
        /// Bounds a sanitized error string for tooltip display so large logs cannot cover the screen.
        /// </summary>
        public static string? FormatErrorTooltip(string? sanitizedError)
        {
            if (string.IsNullOrWhiteSpace(sanitizedError))
            {
                return null;
            }

            string trimmed = sanitizedError.Trim();
            return trimmed.Length <= MaxErrorTooltipLength
                ? trimmed
                : trimmed[..(MaxErrorTooltipLength - 3)] + "...";
        }
    }
}

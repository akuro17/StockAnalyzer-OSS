using System;
using System.Collections.Generic;
using System.Globalization;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Models
{
    /// <summary>
    /// Model representing an individual ticker's synchronization state.
    /// </summary>
    public class SyncItemModel
    {
        public const int MaxErrorSummaryLength = 180;
        public const int MaxErrorTooltipLength = 600;
        public const string DefaultQuarantineUnknownDateText = "unknown date";
        public const string DefaultQuarantineSymbolReasonsPrefix = "symbol reasons: ";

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
        /// Confirmed single-symbol OHLCV quarantine diagnostic captured alongside a generation failure.
        /// </summary>
        public OhlcQuarantineEntry? QuarantinedEntry { get; private set; }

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
            QuarantinedEntry = null;
            LastUpdated = DateTime.Now;
        }

        public void MarkSyncing()
        {
            Status = SyncStatus.Syncing;
            ErrorMessage = null;
            ErrorSummary = null;
            ErrorTooltip = null;
            QuarantinedEntry = null;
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
            QuarantinedEntry = null;
            LastUpdated = DateTime.Now;
        }

        public void MarkError(string error) => MarkError(error, null);

        public void MarkError(string error, OhlcQuarantineEntry? quarantine)
        {
            string normalized = string.IsNullOrWhiteSpace(error) ? "Unknown error" : error;
            Status = SyncStatus.Error;
            ErrorMessage = ExceptionSanitizer.Sanitize(normalized);
            OhlcQuarantineEntry? matched = IsMatchingQuarantine(quarantine) && !HasImportErrorLine(ErrorMessage)
                ? quarantine
                : null;
            QuarantinedEntry = matched;
            ErrorSummary = matched is not null
                ? FormatQuarantineSummary(matched, Symbol) ?? FormatErrorSummary(ErrorMessage)
                : FormatErrorSummary(ErrorMessage);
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
            QuarantinedEntry = null;
            LastUpdated = DateTime.Now;
        }

        private bool IsMatchingQuarantine(OhlcQuarantineEntry? quarantine)
        {
            if (quarantine is null || (quarantine.InvalidBarCount <= 0 && quarantine.NonMonotonicBarCount <= 0))
            {
                return false;
            }

            if (quarantine.ReasonCodes is null || quarantine.ReasonCodes.Count == 0)
            {
                return false;
            }

            string canonicalModel = TickerHelper.NormalizeTicker(Symbol);
            string canonicalEntry = TickerHelper.NormalizeTicker(quarantine.Symbol);
            return !string.IsNullOrEmpty(canonicalModel)
                && string.Equals(canonicalModel, canonicalEntry, StringComparison.Ordinal);
        }

        private static bool HasImportErrorLine(string? sanitizedError)
        {
            ExtractSummaryLines(sanitizedError, out _, out string? importErrorLine);
            return importErrorLine != null;
        }

        /// <summary>
        /// Formats a compact, bounded single-line quarantine summary prioritizing first invalid date,
        /// contract-ordered reason information, counts, and symbol at the end.
        /// </summary>
        public static string? FormatQuarantineSummary(
            OhlcQuarantineEntry? entry,
            string? displaySymbol = null,
            string? unknownDateText = null,
            string? symbolReasonsPrefix = null)
        {
            if (entry is null || entry.ReasonCodes is null)
            {
                return null;
            }

            var codes = new List<string>(entry.ReasonCodes.Count);
            foreach (string rawCode in entry.ReasonCodes)
            {
                if (!string.IsNullOrWhiteSpace(rawCode))
                {
                    codes.Add(rawCode.Trim());
                }
            }

            if (codes.Count == 0)
            {
                return null;
            }

            string dateText = string.IsNullOrWhiteSpace(entry.FirstInvalidDate)
                ? (string.IsNullOrWhiteSpace(unknownDateText) ? DefaultQuarantineUnknownDateText : unknownDateText.Trim())
                : entry.FirstInvalidDate.Trim();

            string reasonsPrefix = string.IsNullOrEmpty(symbolReasonsPrefix)
                ? DefaultQuarantineSymbolReasonsPrefix
                : symbolReasonsPrefix;

            string reasonFull = codes.Count == 1
                ? codes[0]
                : reasonsPrefix + string.Join(", ", codes);
            string reasonCompact = codes.Count == 1
                ? codes[0]
                : FormattableString.Invariant($"{reasonsPrefix}{codes[0]} (+{codes.Count - 1})");

            string countText = (entry.InvalidBarCount, entry.NonMonotonicBarCount) switch
            {
                ( > 0, > 0) => FormattableString.Invariant($"{entry.InvalidBarCount}+{entry.NonMonotonicBarCount}"),
                ( > 0, <= 0) => entry.InvalidBarCount.ToString(CultureInfo.InvariantCulture),
                _ => entry.NonMonotonicBarCount.ToString(CultureInfo.InvariantCulture),
            };

            string symbolText = !string.IsNullOrWhiteSpace(displaySymbol)
                ? displaySymbol.Trim()
                : entry.Symbol;

            string full = ExceptionSanitizer.Sanitize($"{dateText} | {reasonFull} | {countText} | {symbolText}");
            if (full.Length <= MaxErrorSummaryLength)
            {
                return full;
            }

            if (codes.Count > 1)
            {
                string compacted = ExceptionSanitizer.Sanitize($"{dateText} | {reasonCompact} | {countText} | {symbolText}");
                if (compacted.Length <= MaxErrorSummaryLength)
                {
                    return compacted;
                }
            }

            string lead = ExceptionSanitizer.Sanitize($"{dateText} | {reasonCompact} | {countText} | ");
            if (lead.Length + 4 <= MaxErrorSummaryLength)
            {
                string sanitizedSymbol = ExceptionSanitizer.Sanitize(symbolText);
                int maxSymbolChars = MaxErrorSummaryLength - lead.Length - 3;
                if (sanitizedSymbol.Length > maxSymbolChars)
                {
                    return lead + sanitizedSymbol[..maxSymbolChars] + "...";
                }

                string combined = lead + sanitizedSymbol;
                if (combined.Length <= MaxErrorSummaryLength)
                {
                    return combined;
                }
            }

            return lead.Length <= MaxErrorSummaryLength
                ? lead.TrimEnd()
                : lead[..(MaxErrorSummaryLength - 3)] + "...";
        }

        private static void ExtractSummaryLines(string? sanitizedError, out string? firstLine, out string? importErrorLine)
        {
            firstLine = null;
            importErrorLine = null;
            if (string.IsNullOrWhiteSpace(sanitizedError))
            {
                return;
            }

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

            ExtractSummaryLines(sanitizedError, out string? firstLine, out string? importErrorLine);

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

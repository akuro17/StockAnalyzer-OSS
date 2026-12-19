using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services;

/// <summary>A terminal refusal is not retryable: another symbol may already have been published.</summary>
public sealed class PythonSyncRejectedException : Exception
{
    public IReadOnlyList<string> RejectedSymbols { get; }
    public IReadOnlyList<string> GenerationFailures { get; }

    internal PythonSyncRejectedException(IReadOnlyList<PythonSyncEntry> rejected, IReadOnlyList<string> generationFailures)
        : base("Invalid vendor data refused: " + string.Join("; ", rejected.Select(r =>
            $"{r.Symbol} ({r.InvalidCount} bar(s): {string.Join(", ", r.Reasons)})"))
            + (generationFailures.Count == 0 ? string.Empty : " Generation failures: " + string.Join("; ", generationFailures)))
    {
        RejectedSymbols = rejected.Select(r => r.Symbol).ToArray();
        GenerationFailures = generationFailures;
    }
}

/// <summary>An uncertain terminal result must not trigger derivation or automatic replay.</summary>
public sealed class PythonSyncOutcomeException : Exception
{
    public PythonSyncOutcomeException(string message, Exception? inner = null) : base(message, inner) { }
}

internal sealed record PythonSyncEntry(string Symbol, string Status, long InvalidCount, IReadOnlyList<string> Reasons);

internal sealed record PythonSyncReport(IReadOnlyList<PythonSyncEntry> Results)
{
    internal bool HasRejections => Results.Any(r => r.Status == PythonSyncOutcome.Rejected);
}

/// <summary>Strict consumer of the invocation-owned Python terminal report, never of stdout/logs.</summary>
internal static class PythonSyncOutcome
{
    internal const string Rejected = "RejectedInvalidVendorData";
    private const string Schema = "stockanalyzer.daily-sync";
    private static readonly string[] Statuses = { "Published", "NoUpdate", Rejected, "Protected", "MetadataOnly", "NothingToDo" };
    private static readonly string[] Reasons = { "HighBelowLow", "HighBelowOpen", "HighBelowClose", "LowAboveOpen", "LowAboveClose",
        "NegativeVolume", "NonPositivePrice", "NonFiniteOrMissing", "MalformedColumns", "NormalizationFailed" };

    internal static string? CanonicalSymbol(string? raw)
    {
        if (!TickerSymbol.IsWellFormed(raw) || !AttestedFileNames.IsPlain(raw!.Trim())) return null;
        string canonical = TickerHelper.NormalizeTicker(raw);
        return TickerSymbol.IsWellFormed(canonical) && AttestedFileNames.IsPlain(canonical) ? canonical : null;
    }

    internal static string[] SnapshotTargets(string? symbol, string scriptDirectory)
    {
        IEnumerable<string?> raw;
        if (!string.IsNullOrEmpty(symbol))
        {
            raw = symbol.Split(',').Where(t => !string.IsNullOrWhiteSpace(t));
        }
        else
        {
            // Match update_daily.load_tickers' historical fallback without starting a provider.
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(scriptDirectory, "tickers.json")));
                raw = document.RootElement.ValueKind == JsonValueKind.Array
                    ? document.RootElement.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).ToArray()
                    : new[] { "^GSPC" };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                raw = new[] { "^GSPC" };
            }
        }
        return raw.Select(CanonicalSymbol).Where(t => t != null).Cast<string>().Distinct(StringComparer.Ordinal).ToArray();
    }

    internal const string StageReservation = "stage.pending";
    internal const string StageComplete = "stage.complete";
    internal const string StageProcessId = "stage.pid";
    internal const string StageChildProcessId = "stage.child.pid";
    private const string StageClosed = "stage.closed";

    internal static string[] OwnedStagePaths(string workingDirectory, string? dailyOverride, string invocation)
    {
        // Mirror sync_outcome.owned_stage_path. No path is taken from a producer result.
        if (!Guid.TryParseExact(invocation, "N", out _)) throw new ArgumentException("Invalid sync invocation.", nameof(invocation));
        string daily = dailyOverride is null
            ? Path.GetFullPath(Path.Combine(workingDirectory, "..", MarketDataSettings.DefaultDailyDataPath))
            : Path.GetFullPath(dailyOverride.Length == 0 ? "." : dailyOverride, workingDirectory);
        string metadata = Path.GetFullPath(Path.Combine(daily, "..", Path.GetFileName(MarketDataSettings.DefaultMetadataDataPath)));
        string defaultMetadata = Path.GetFullPath(Path.Combine(workingDirectory, "..", MarketDataSettings.DefaultMetadataDataPath));
        return new[] { Path.Combine(daily, $".sa-sync-{invocation}-daily.tmp"), Path.Combine(metadata, $".sa-sync-{invocation}-range.tmp"),
            Path.Combine(defaultMetadata, $".sa-sync-{invocation}-forced.tmp") };
    }

    internal static async Task<bool> TryCloseOwnedStagesAsync(string artifactDirectory, TimeSpan childExitWait)
    {
        string pending = Path.Combine(artifactDirectory, StageReservation);
        try
        {
            // Atomic fence: if cleanup wins, a delayed child can no longer claim permission to write.
            File.Move(pending, Path.Combine(artifactDirectory, StageClosed));
        }
        catch (FileNotFoundException) { /* A child has consumed the reservation. */ }

        string launchedPid = Path.Combine(artifactDirectory, StageChildProcessId);
        string writerPid = Path.Combine(artifactDirectory, StageProcessId);
        if (!File.Exists(launchedPid) && !File.Exists(writerPid))
            return File.Exists(Path.Combine(artifactDirectory, StageClosed));

        // The parent and the claimant can record independent evidence. Never kill a PID from this evidence.
        foreach (string path in new[] { launchedPid, writerPid })
        {
            if (!File.Exists(path)) continue;
            string raw = File.ReadAllText(path);
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
                return false;
            Process child;
            try { child = Process.GetProcessById(pid); }
            catch (ArgumentException) { continue; } // This recorded PID no longer exists.
            using (child)
            using (var deadline = new System.Threading.CancellationTokenSource(childExitWait))
            {
                try { await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return false; }
            }
        }
        return File.Exists(Path.Combine(artifactDirectory, StageClosed))
            || File.Exists(Path.Combine(artifactDirectory, StageComplete))
            || File.Exists(writerPid); // A killed claimant is stopped, even if it could not finalize its marker.
    }

    internal static void DeleteOwnedArtifacts(DirectoryInfo invocationDirectory, IReadOnlyList<string> exactStages,
        Action<Exception> onStageCleanupFailure)
    {
        foreach (string stage in exactStages)
        {
            try { File.Delete(stage); }
            catch (DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onStageCleanupFailure(e); }
        }
        invocationDirectory.Delete(recursive: true);
    }

    internal static PythonSyncReport Read(string path, string invocation, IReadOnlyList<string> targets, int exitCode, bool dailyEnabled)
    {
        try
        {
            // Same grammar bound as sync_outcome.py; scales with the actual validated target cardinality.
            long bound = checked(256L + targets.Count * (512L + 12L * TickerSymbolLimits.FileSafetyMaxLength + Reasons.Sum(r => r.Length + 3)));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > bound) throw new FormatException("Oversized report");
            using var document = JsonDocument.Parse(stream);
            return Validate(document.RootElement, invocation, targets, exitCode, dailyEnabled);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            throw new PythonSyncOutcomeException("Update pipeline terminal result is missing or invalid; no derived files were generated and the attempt will not be replayed.", e);
        }
    }

    private static void Properties(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new FormatException("Expected object");
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!found.Add(property.Name) || !names.Contains(property.Name, StringComparer.Ordinal)) throw new FormatException("Unexpected/duplicate property");
        if (found.Count != names.Length) throw new FormatException("Missing property");
    }

    private static string[] Strings(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) throw new FormatException("Expected array");
        return value.EnumerateArray().Select(v => v.GetString() ?? throw new FormatException("Null string")).ToArray();
    }

    internal static PythonSyncReport Validate(JsonElement root, string invocation, IReadOnlyList<string> targets, int exitCode, bool dailyEnabled)
    {
        Properties(root, "schema", "version", "invocation", "complete", "targets", "results");
        if (root.GetProperty("schema").GetString() != Schema || root.GetProperty("version").GetInt32() != 1
            || string.IsNullOrEmpty(invocation) || root.GetProperty("invocation").GetString() != invocation
            || root.GetProperty("complete").ValueKind != JsonValueKind.True
            || !Strings(root.GetProperty("targets")).SequenceEqual(targets, StringComparer.Ordinal)
            || targets.Distinct(StringComparer.Ordinal).Count() != targets.Count
            || targets.Any(t => CanonicalSymbol(t) != t)) throw new FormatException("Invalid terminal envelope");
        var array = root.GetProperty("results");
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != targets.Count) throw new FormatException("Incomplete outcomes");
        var results = new List<PythonSyncEntry>(targets.Count);
        int index = 0;
        foreach (var item in array.EnumerateArray())
        {
            Properties(item, "symbol", "status", "invalidCount", "reasons");
            string symbol = item.GetProperty("symbol").GetString() ?? string.Empty;
            string status = item.GetProperty("status").GetString() ?? string.Empty;
            long count = item.GetProperty("invalidCount").GetInt64();
            string[] reasons = Strings(item.GetProperty("reasons"));
            bool rejected = status == Rejected;
            if (symbol != targets[index++] || !Statuses.Contains(status, StringComparer.Ordinal) || count < 0
                || rejected != (count > 0) || rejected != (reasons.Length > 0)
                || reasons.Any(r => !Reasons.Contains(r, StringComparer.Ordinal)) || reasons.Distinct(StringComparer.Ordinal).Count() != reasons.Length
                || (dailyEnabled ? status is "MetadataOnly" or "NothingToDo" : status is "Published" or "NoUpdate" || rejected))
                throw new FormatException("Impossible symbol outcome");
            results.Add(new PythonSyncEntry(symbol, status, count, reasons));
        }
        var report = new PythonSyncReport(results);
        if (exitCode != (report.HasRejections ? 1 : 0)) throw new FormatException("Exit/outcome mismatch");
        return report;
    }
}

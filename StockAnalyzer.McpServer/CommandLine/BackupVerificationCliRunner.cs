using System.Text.Json;
using StockAnalyzer.Core.Services.Backup;

namespace StockAnalyzer.McpServer.CommandLine;

/// <summary>
/// Thin human-only CLI runner for <c>--verify-backup-package</c>.
/// Delegates all filesystem checks and hashing strictly to <see cref="BackupPackageVerifier"/>
/// in StockAnalyzer.Core and emits only redacted status output (zero host paths).
/// </summary>
internal static class BackupVerificationCliRunner
{
    public static async Task<int> RunAsync(
        VerifyBackupPackageCliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        BackupPackageVerificationResult result = await BackupPackageVerifier.VerifyPackageAsync(
            new BackupPackageVerifyRequest(
                PackageDirectory: options.PackageDirectory,
                ManifestPath: options.ManifestPath,
                DestinationDirectory: options.DestinationDirectory),
            cancellationToken).ConfigureAwait(false);

        if (options.Json)
        {
            string payload = JsonSerializer.Serialize(new
            {
                status = result.Status,
                structuralVerified = result.IsStructurallyValid,
                completenessCertified = result.CompletenessCertified,
                restoreEligible = result.RestoreEligible,
                writerQuiescenceCertified = result.WriterQuiescenceCertified,
                consistencyMode = result.ConsistencyMode,
                storeCount = result.StoreCount,
                fileCount = result.FileCount,
                totalVerifiedBytes = result.TotalVerifiedBytes,
                failureCode = result.FailureCode,
                message = result.Message,
            });
            await stdout.WriteLineAsync(payload).ConfigureAwait(false);
        }
        else if (result.IsStructurallyValid)
        {
            await stdout.WriteLineAsync(
                $"Backup package check: {result.Status} (stores={result.StoreCount}, files={result.FileCount}, bytes={result.TotalVerifiedBytes}, completenessCertified=false, restoreEligible=false).").ConfigureAwait(false);
        }
        else
        {
            await stderr.WriteLineAsync($"{result.FailureCode ?? "INVALID"}: {result.Message}").ConfigureAwait(false);
        }

        return result.IsStructurallyValid ? McpCommandLine.ExitOk : McpCommandLine.ExitInitializationFailed;
    }
}

namespace StockAnalyzer.Core.ReadOnly.SharedData;

public readonly record struct SharedDataPathResult(
    bool IsSuccess,
    string? FullPath,
    string? ErrorCode,
    string? ErrorMessage);

public sealed class SharedDataPathResolver
{
    private readonly SharedDataOptions _options;
    private readonly Func<string, string?> _getEnvironmentVariable;

    public SharedDataPathResolver(
        SharedDataOptions options,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
    }

    public SharedDataPathResult ResolveExistingFile(string relativePath)
    {
        var root = _options.ResolveRoot(_getEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            return new SharedDataPathResult(
                false,
                null,
                SharedDataErrorCodes.SharedDataRootUnset,
                $"SharedDataRoot is not configured ({SharedDataOptions.ConfigSectionKey} / {SharedDataOptions.EnvironmentVariableName}).");
        }

        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            return new SharedDataPathResult(
                false,
                null,
                string.IsNullOrWhiteSpace(relativePath)
                    ? SharedDataErrorCodes.InvalidArgument
                    : SharedDataErrorCodes.InvalidPathOutOfRoot,
                string.IsNullOrWhiteSpace(relativePath)
                    ? "Relative path must not be empty."
                    : $"Path escapes SharedDataRoot: {relativePath}");
        }

        var normalizedRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        var combined = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!combined.StartsWith(normalizedRoot, comparison))
        {
            return new SharedDataPathResult(
                false,
                null,
                SharedDataErrorCodes.InvalidPathOutOfRoot,
                $"Path escapes SharedDataRoot: {relativePath}");
        }

        var normalizedRootTrimmed = normalizedRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var dir = Path.GetDirectoryName(combined);
             !string.IsNullOrEmpty(dir) && dir.Length >= normalizedRootTrimmed.Length;
             dir = Path.GetDirectoryName(dir))
        {
            if (string.Equals(
                    dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    normalizedRootTrimmed,
                    comparison))
            {
                break;
            }

            if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
            {
                return new SharedDataPathResult(
                    false,
                    null,
                    SharedDataErrorCodes.InvalidPathOutOfRoot,
                    $"Reparse points are not permitted under SharedDataRoot: {relativePath}");
            }
        }

        if (!File.Exists(combined))
        {
            return new SharedDataPathResult(
                false,
                combined,
                SharedDataErrorCodes.SharedDataFileNotFound,
                $"Shared data file not found: {relativePath}");
        }

        if ((File.GetAttributes(combined) & FileAttributes.ReparsePoint) != 0)
        {
            return new SharedDataPathResult(
                false,
                null,
                SharedDataErrorCodes.InvalidPathOutOfRoot,
                $"Reparse points are not permitted under SharedDataRoot: {relativePath}");
        }

        return new SharedDataPathResult(true, combined, null, null);
    }

    public static FileStream OpenReadShared(string fullPath)
    {
        return new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            options: FileOptions.SequentialScan);
    }
}

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Core-isolated loader for CLI <c>--overlays-file</c> JSON files.
/// Enforces full-ancestor reparse-point rejection, 4 MiB size cap, UTF-8 BOM stripping, and non-null JSON array validation.
/// </summary>
public static class ChartExportOverlayFileLoader
{
    public const int MaxOverlayFileBytes = 4 * 1024 * 1024;

    private const int ReadChunkSize = 16 * 1024;
    private static readonly UTF8Encoding Utf8NoBomStrict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Reads and validates an overlay JSON array file and returns its BOM-free, LF-normalized JSON text.
    /// </summary>
    public static async Task<string> LoadNormalizedJsonAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);

        // Validate all ancestor directories (skipping known non-Windows OS system links) and target before File.Exists.
        ValidateAncestorsNoReparsePoint(fullPath);
        ValidateTargetFileNoReparsePointOrDirectory(fullPath);

        byte[] rawBytes = await ReadFileBytesWithCapAsync(fullPath, ct).ConfigureAwait(false);
        return ValidateAndNormalizeOverlayJson(rawBytes);
    }

    private static async Task<byte[]> ReadFileBytesWithCapAsync(string fullPath, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                useAsync: true);

            if (stream.CanSeek && stream.Length > MaxOverlayFileBytes)
            {
                throw new InvalidDataException($"Overlay file exceeds the maximum allowed size of {MaxOverlayFileBytes} bytes.");
            }

            using var memory = new MemoryStream(stream.CanSeek ? (int)Math.Min(stream.Length, MaxOverlayFileBytes) : 4096);
            byte[] buffer = new byte[ReadChunkSize];
            long totalRead = 0;
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > MaxOverlayFileBytes)
                {
                    throw new InvalidDataException($"Overlay file exceeds the maximum allowed size of {MaxOverlayFileBytes} bytes.");
                }

                memory.Write(buffer, 0, bytesRead);
            }

            return memory.ToArray();
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (FileNotFoundException)
        {
            throw new FileNotFoundException("Overlay file was not found.");
        }
        catch (DirectoryNotFoundException)
        {
            throw new FileNotFoundException("Overlay file was not found.");
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException("Access denied while reading overlay file.", ex);
        }
        catch (IOException ex)
        {
            throw new IOException("I/O error occurred while reading overlay file.", ex);
        }
    }

    private static string ValidateAndNormalizeOverlayJson(byte[] rawBytes)
    {
        // Keep ReadOnlySpan<byte> strictly inside this synchronous helper (C# 12 async compatibility).
        int bomOffset = HasUtf8Bom(rawBytes) ? 3 : 0;
        ReadOnlySpan<byte> payload = rawBytes.AsSpan(bomOffset);
        if (payload.IsEmpty)
        {
            throw new InvalidDataException("Overlay file is empty.");
        }

        string text;
        try
        {
            text = Utf8NoBomStrict.GetString(payload);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Overlay file contains invalid UTF-8 bytes.", ex);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException("Overlay file is empty.");
        }

        // Zero-copy ReadOnlyMemory slice over rawBytes (avoids duplicating up to 4 MiB).
        using JsonDocument doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(rawBytes, bomOffset, rawBytes.Length - bomOffset));
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Overlay file root must be a JSON array.");
        }

        int index = 0;
        foreach (JsonElement element in doc.RootElement.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.Null)
            {
                throw new InvalidDataException($"Overlay file contains a null element at index {index}.");
            }

            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Overlay file element at index {index} must be a JSON object.");
            }

            index++;
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static bool HasUtf8Bom(byte[] bytes)
        => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static void ValidateAncestorsNoReparsePoint(string fullFilePath)
    {
        string? parentPath = Path.GetDirectoryName(fullFilePath);
        if (string.IsNullOrEmpty(parentPath))
        {
            return;
        }

        string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        string? current = Path.TrimEndingDirectorySeparator(parentPath);

        while (!string.IsNullOrEmpty(current))
        {
            // Stop before OS-managed root ancestors of Path.GetTempPath() or standard non-Windows system symlinks
            // (e.g. macOS /var -> /private/var, /tmp -> /private/tmp, /etc -> /private/etc).
            if (IsKnownOsManagedAncestor(current, tempRoot))
            {
                break;
            }

            ThrowIfDirectoryIsReparsePoint(current);

            DirectoryInfo? parent = Directory.GetParent(current);
            if (parent is null)
            {
                break;
            }

            string next = Path.TrimEndingDirectorySeparator(parent.FullName);
            if (string.Equals(next, current, PathDiscovery.PathComparison))
            {
                break;
            }

            current = next;
        }
    }

    private static bool IsKnownOsManagedAncestor(string directoryPath, string normalizedTempRoot)
    {
        if (string.Equals(directoryPath, normalizedTempRoot, PathDiscovery.PathComparison))
        {
            return true;
        }

        if (!OperatingSystem.IsWindows())
        {
            if (string.Equals(directoryPath, "/var", StringComparison.Ordinal)
                || string.Equals(directoryPath, "/tmp", StringComparison.Ordinal)
                || string.Equals(directoryPath, "/etc", StringComparison.Ordinal))
            {
                return true;
            }

            // If directoryPath is an ancestor of Path.GetTempPath() (e.g. /var on macOS), do not reject OS symlinks there.
            if (ChartExportPathValidator.IsStrictlyContainedInRoot(directoryPath, normalizedTempRoot))
            {
                return true;
            }
        }

        return false;
    }

    private static void ThrowIfDirectoryIsReparsePoint(string directoryPath)
    {
        var dirInfo = new DirectoryInfo(directoryPath);
        if (dirInfo.LinkTarget is not null)
        {
            throw new InvalidOperationException("Overlay file directory must not be a symbolic link or reparse point.");
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(directoryPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("Overlay file directory must not be a symbolic link or reparse point.");
            }
        }
        catch (FileNotFoundException)
        {
            // Non-existent ancestor will be surfaced cleanly as FileNotFoundException on file open.
        }
        catch (DirectoryNotFoundException)
        {
            // Non-existent ancestor will be surfaced cleanly as FileNotFoundException on file open.
        }
    }

    private static void ValidateTargetFileNoReparsePointOrDirectory(string fullFilePath)
    {
        var fileInfo = new FileInfo(fullFilePath);
        if (fileInfo.LinkTarget is not null)
        {
            throw new InvalidOperationException("Overlay file path must not be a symbolic link or reparse point.");
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(fullFilePath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("Overlay file path must not be a symbolic link or reparse point.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                throw new IOException("Overlay file path points to a directory, not a file.");
            }
        }
        catch (FileNotFoundException)
        {
            throw new FileNotFoundException("Overlay file was not found.");
        }
        catch (DirectoryNotFoundException)
        {
            throw new FileNotFoundException("Overlay file was not found.");
        }
    }
}

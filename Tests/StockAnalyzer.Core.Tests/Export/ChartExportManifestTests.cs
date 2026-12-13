#nullable enable

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class ChartExportManifestTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _exportRoot;

    public ChartExportManifestTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "StockAnalyzer_ManifestTests_" + Guid.NewGuid().ToString("N"));
        _exportRoot = Path.Combine(_tempRoot, "Charts");
        Directory.CreateDirectory(_exportRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task WriteManifestAsync_UniqueMode_WritesBomFreeLfJsonWithDistinctNames()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var timestamp = new DateTimeOffset(2026, 12, 12, 12, 34, 56, TimeSpan.Zero);

        var request = new ChartExportManifestWriteRequest
        {
            Subdir = "batch",
            Mode = ChartExportManifestMode.Unique,
            GeneratedAtUtc = timestamp,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "batch/7203.png",
                    Symbol = "7203",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 1234,
                },
            },
        };

        ChartExportManifestWriteResult first = await gateway.WriteManifestAsync(request);
        ChartExportManifestWriteResult second = await gateway.WriteManifestAsync(request);

        Assert.True(first.ManifestWritten);
        Assert.True(second.ManifestWritten);
        Assert.NotEqual(first.RelativeKey, second.RelativeKey);
        Assert.StartsWith("batch/manifest_20261212T123456Z_", first.RelativeKey, StringComparison.Ordinal);
        Assert.EndsWith(".json", first.RelativeKey, StringComparison.Ordinal);

        string fullPath = Path.Combine(_exportRoot, first.RelativeKey.Replace('/', Path.DirectorySeparatorChar));
        byte[] raw = await File.ReadAllBytesAsync(fullPath);

        // Verify BOM-free UTF-8 and LF-only line endings.
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);
        string text = Encoding.UTF8.GetString(raw);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteManifestAsync_UniqueModeExplicitNameCollision_ThrowsIOExceptionWithoutOverwriting()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        var request = new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Unique,
            ManifestFileName = "custom_manifest.json",
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "7203.png",
                    Symbol = "7203",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 100,
                },
            },
        };

        await gateway.WriteManifestAsync(request);

        IOException ex = await Assert.ThrowsAsync<IOException>(() => gateway.WriteManifestAsync(request));
        Assert.DoesNotContain(_tempRoot, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("custom_manifest.json", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteManifestAsync_CliSingleMode_WritesManifestJsonDirectly()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        ChartExportManifestWriteResult result = await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Subdir = "cli/run1",
            Mode = ChartExportManifestMode.CliSingle,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "cli/run1/9984.png",
                    Symbol = "9984",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 2048,
                },
            },
        });

        Assert.True(result.ManifestWritten);
        Assert.Equal("cli/run1/manifest.json", result.RelativeKey);
        Assert.Equal(1, result.EntryCount);
        Assert.True(File.Exists(Path.Combine(_exportRoot, "cli", "run1", "manifest.json")));
    }

    [Fact]
    public async Task WriteManifestAsync_MergeMode_PreservesExistingSucceededWhenIncomingSkipped()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Merge,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "7203.png",
                    Symbol = "7203",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    Style = "Dark",
                    BytesWritten = 4096,
                },
            },
        });

        ChartExportManifestWriteResult merged = await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Merge,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "7203.png",
                    Symbol = "7203",
                    Status = FileChartExportWriteGateway.StatusSkipped,
                    Reason = FileChartExportWriteGateway.FileAlreadyExistsReason,
                    BytesWritten = 0,
                },
                new ChartExportManifestEntry
                {
                    RelativeKey = "6758.png",
                    Symbol = "6758",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 3000,
                },
            },
        });

        Assert.True(merged.ManifestWritten);
        Assert.Equal(2, merged.EntryCount);

        string json = await File.ReadAllTextAsync(Path.Combine(_exportRoot, "manifest.json"), Encoding.UTF8);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement entries = doc.RootElement.GetProperty("entries");
        Assert.Equal(2, entries.GetArrayLength());

        // Sorted deterministically by relativeKey: 6758.png then 7203.png.
        Assert.Equal("6758.png", entries[0].GetProperty("relativeKey").GetString());
        Assert.Equal("succeeded", entries[0].GetProperty("status").GetString());

        Assert.Equal("7203.png", entries[1].GetProperty("relativeKey").GetString());
        Assert.Equal("succeeded", entries[1].GetProperty("status").GetString());
        Assert.Equal(4096, entries[1].GetProperty("bytesWritten").GetInt64());
    }

    [Fact]
    public async Task WriteManifestAsync_MergeMode_StripsUtf8BomFromExistingManifest()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string manifestPath = Path.Combine(_exportRoot, "manifest.json");
        string existingJson = "{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[{\"relativeKey\":\"7203.png\",\"symbol\":\"7203\",\"status\":\"succeeded\",\"bytesWritten\":512}]}";
        await File.WriteAllBytesAsync(manifestPath, new UTF8Encoding(true).GetBytes(existingJson));

        ChartExportManifestWriteResult merged = await gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
        {
            Mode = ChartExportManifestMode.Merge,
            Entries = new[]
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = "9984.png",
                    Symbol = "9984",
                    Status = FileChartExportWriteGateway.StatusSucceeded,
                    BytesWritten = 1024,
                },
            },
        });

        Assert.True(merged.ManifestWritten);
        Assert.Equal(2, merged.EntryCount);
    }

    [Fact]
    public async Task WriteManifestAsync_MergeMode_CorruptExistingManifest_FailsFastWithoutOverwriting()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string manifestPath = Path.Combine(_exportRoot, "manifest.json");
        const string corruptPayload = "{ invalid json";
        await File.WriteAllTextAsync(manifestPath, corruptPayload, new UTF8Encoding(false));

        ChartExportManifestCorruptException ex = await Assert.ThrowsAsync<ChartExportManifestCorruptException>(() =>
            gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.Merge,
                Entries = new[]
                {
                    new ChartExportManifestEntry
                    {
                        RelativeKey = "7203.png",
                        Symbol = "7203",
                        Status = FileChartExportWriteGateway.StatusSucceeded,
                        BytesWritten = 100,
                    },
                },
            }));

        Assert.Equal("DATA_UNAVAILABLE", ex.ErrorCode);
        Assert.DoesNotContain(_exportRoot, ex.Message, StringComparison.OrdinalIgnoreCase);

        // Corrupt file must remain untouched (never silently overwritten).
        Assert.Equal(corruptPayload, await File.ReadAllTextAsync(manifestPath, Encoding.UTF8));
    }

    [Theory]
    [InlineData("{\"schemaVersion\":2,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[null]}")]
    [InlineData("{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[{\"relativeKey\":\"../escape.png\",\"symbol\":\"7203\",\"status\":\"succeeded\"}]}")]
    [InlineData("{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-12-12T00:00:00Z\",\"aborted\":false,\"entries\":[{\"relativeKey\":\"7203.png\",\"symbol\":\"\",\"status\":\"succeeded\"}]}")]
    public async Task WriteManifestAsync_MergeMode_InvalidSchemaOrEntries_FailsFast(string badManifestJson)
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string manifestPath = Path.Combine(_exportRoot, "manifest.json");
        await File.WriteAllTextAsync(manifestPath, badManifestJson, new UTF8Encoding(false));

        await Assert.ThrowsAsync<ChartExportManifestCorruptException>(() =>
            gateway.WriteManifestAsync(new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.Merge,
                Entries = Array.Empty<ChartExportManifestEntry>(),
            }));
    }

    [Fact]
    public async Task TryWriteAbortedManifestAsync_CleansOnlyOwnedTmpFilesAndWritesAbortedFlag()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string ownedTmp = Path.Combine(_exportRoot, "7203.png.abc.tmp");
        string realPng = Path.Combine(_exportRoot, "7203.png");
        string outsideTmp = Path.Combine(_tempRoot, "outside.tmp");

        await File.WriteAllBytesAsync(ownedTmp, new byte[] { 1, 2, 3 });
        await File.WriteAllBytesAsync(realPng, new byte[] { 4, 5, 6 });
        await File.WriteAllBytesAsync(outsideTmp, new byte[] { 7, 8, 9 });

        ChartExportManifestWriteResult result = await gateway.TryWriteAbortedManifestAsync(
            new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.CliSingle,
                AbortReason = "DISK_FULL",
                Entries = new[]
                {
                    new ChartExportManifestEntry
                    {
                        RelativeKey = "7203.png",
                        Symbol = "7203",
                        Status = FileChartExportWriteGateway.StatusFailed,
                        BytesWritten = 0,
                    },
                },
            },
            tempFilesToCleanup: new[] { ownedTmp, realPng, outsideTmp, "relative.tmp" });

        Assert.True(result.ManifestWritten);
        Assert.True(result.Aborted);
        Assert.False(File.Exists(ownedTmp));
        Assert.True(File.Exists(realPng));
        Assert.True(File.Exists(outsideTmp));

        string json = await File.ReadAllTextAsync(Path.Combine(_exportRoot, "manifest.json"), Encoding.UTF8);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("aborted").GetBoolean());
        Assert.Equal("DISK_FULL", doc.RootElement.GetProperty("abortReason").GetString());
    }

    [Fact]
    public async Task TryWriteAbortedManifestAsync_DoesNotDeleteTmpUnderSymlinkedParent()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        string outsideDir = Path.Combine(_tempRoot, "OutsideTarget");
        Directory.CreateDirectory(outsideDir);
        string targetTmp = Path.Combine(outsideDir, "victim.tmp");
        await File.WriteAllBytesAsync(targetTmp, new byte[] { 9, 9 });

        string symlinkSubdir = Path.Combine(_exportRoot, "linked_sub");
        try
        {
            Directory.CreateSymbolicLink(symlinkSubdir, outsideDir);
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
        catch (IOException)
        {
            return;
        }

        string candidateThroughSymlink = Path.Combine(symlinkSubdir, "victim.tmp");

        await gateway.TryWriteAbortedManifestAsync(
            new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.CliSingle,
                AbortReason = "ABORTED",
                Entries = Array.Empty<ChartExportManifestEntry>(),
            },
            tempFilesToCleanup: new[] { candidateThroughSymlink });

        Assert.True(File.Exists(targetTmp));
    }

    [Fact]
    public async Task TryWriteAbortedManifestAsync_WhitespaceManifestNameAndBadTempPaths_NeverThrows()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);

        ChartExportManifestWriteResult result = await gateway.TryWriteAbortedManifestAsync(
            new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.CliSingle,
                ManifestFileName = "   ",
                AbortReason = "ABORTED",
                Entries = Array.Empty<ChartExportManifestEntry>(),
            },
            tempFilesToCleanup: new[] { "   ", "relative\\file.tmp", "bad\0path.tmp" });

        Assert.False(result.ManifestWritten);
        Assert.True(result.Aborted);
        Assert.Equal(FileChartExportWriteGateway.DefaultManifestFileName, result.RelativeKey);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.DoesNotContain(_tempRoot, result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TryWriteAbortedManifestAsync_WhenWriteFails_ReturnsManifestWrittenFalseWithoutHostPath()
    {
        var gateway = new FileChartExportWriteGateway(_exportRoot);
        // Block manifest.json with a directory so writing fails.
        Directory.CreateDirectory(Path.Combine(_exportRoot, "manifest.json"));

        ChartExportManifestWriteResult result = await gateway.TryWriteAbortedManifestAsync(
            new ChartExportManifestWriteRequest
            {
                Mode = ChartExportManifestMode.CliSingle,
                AbortReason = "IO_ERROR",
                Entries = Array.Empty<ChartExportManifestEntry>(),
            });

        Assert.False(result.ManifestWritten);
        Assert.True(result.Aborted);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.DoesNotContain(_tempRoot, result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }
}

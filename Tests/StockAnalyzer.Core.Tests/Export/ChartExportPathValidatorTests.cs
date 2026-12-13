#nullable enable

using System;
using System.IO;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class ChartExportPathValidatorTests : IDisposable
{
    private readonly string _tempRoot;

    public ChartExportPathValidatorTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "StockAnalyzer_PathValidatorTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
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

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("2026", 1)]
    [InlineData("2026/daily", 2)]
    [InlineData("batch_01/jp-equities", 2)]
    public void TryValidateSubdir_ValidInputs_ReturnsExpectedSegments(string? subdir, int expectedCount)
    {
        bool ok = ChartExportPathValidator.TryValidateSubdir(subdir, out string[] segments, out string? error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(expectedCount, segments.Length);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("/leading")]
    [InlineData("trailing/")]
    [InlineData("a//b")]
    [InlineData("a\\b")]
    [InlineData("a/b/c")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/..")]
    [InlineData("CON")]
    [InlineData("NUL/daily")]
    [InlineData("dir.")]
    [InlineData("dir ")]
    [InlineData("bad:name")]
    public void TryValidateSubdir_InvalidInputs_ReturnsFalse(string subdir)
    {
        bool ok = ChartExportPathValidator.TryValidateSubdir(subdir, out string[] segments, out string? error);

        Assert.False(ok);
        Assert.Empty(segments);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryValidateSubdir_Enforces64CharSegmentLimit()
    {
        string ok64 = new string('a', 64);
        string tooLong65 = new string('a', 65);

        Assert.True(ChartExportPathValidator.TryValidateSubdir(ok64, out string[] validSegments, out string? validErr));
        Assert.Null(validErr);
        Assert.Single(validSegments);

        Assert.False(ChartExportPathValidator.TryValidateSubdir(tooLong65, out string[] invalidSegments, out string? invalidErr));
        Assert.Empty(invalidSegments);
        Assert.False(string.IsNullOrWhiteSpace(invalidErr));
        Assert.False(ChartExportPathValidator.TryValidateRelativeKey($"{tooLong65}/7203_D1.png"));
    }

    [Theory]
    [InlineData("7203_Daily.png")]
    [InlineData("AAPL_20261212.png")]
    public void TryValidatePngFileName_ValidLowercasePng_ReturnsTrue(string fileName)
    {
        bool ok = ChartExportPathValidator.TryValidatePngFileName(fileName, out string? error);

        Assert.True(ok);
        Assert.Null(error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".png")]
    [InlineData("7203.PNG")]
    [InlineData("7203.Png")]
    [InlineData("7203.jpg")]
    [InlineData("sub/7203.png")]
    [InlineData("sub\\7203.png")]
    [InlineData("CON.png")]
    public void TryValidatePngFileName_InvalidInputs_ReturnsFalse(string? fileName)
    {
        bool ok = ChartExportPathValidator.TryValidatePngFileName(fileName, out string? error);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("manifest.json", true)]
    [InlineData("manifest_20261212T120000Z_abcd1234.json", true)]
    [InlineData("manifest.JSON", false)]
    [InlineData(".json", false)]
    [InlineData("NUL.json", false)]
    [InlineData("sub/manifest.json", false)]
    public void TryValidateManifestFileName_EnforcesStrictLowercaseJson(string fileName, bool expected)
    {
        bool ok = ChartExportPathValidator.TryValidateManifestFileName(fileName, out string? error);

        Assert.Equal(expected, ok);
        if (expected)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
    }

    [Fact]
    public void BuildChartPngFileName_WithAndWithoutEndDate_ProducesValidLowercasePng()
    {
        string withoutDate = ChartExportPathValidator.BuildChartPngFileName("7203.T", "Daily");
        string withDate = ChartExportPathValidator.BuildChartPngFileName("BRK/B", "Weekly", new DateOnly(2026, 12, 12));

        Assert.Equal("7203.T_Daily.png", withoutDate);
        Assert.Equal("BRK_B_Weekly_20261212.png", withDate);
        Assert.True(ChartExportPathValidator.TryValidatePngFileName(withoutDate, out _));
        Assert.True(ChartExportPathValidator.TryValidatePngFileName(withDate, out _));
    }

    [Theory]
    [InlineData(@"\\server\share\Charts")]
    [InlineData("//server/share/Charts")]
    public void NormalizeExportRoot_UncPath_ThrowsArgumentException(string uncPath)
    {
        Assert.Throws<ArgumentException>(() => ChartExportPathValidator.NormalizeExportRoot(uncPath));
    }

    [Fact]
    public void IsStrictlyContainedInRoot_RejectsSiblingPrefixCollision()
    {
        string chartsRoot = Path.Combine(_tempRoot, "Charts");
        string siblingFile = Path.Combine(_tempRoot, "ChartsEvil", "7203.png");
        string nestedFile = Path.Combine(chartsRoot, "2026", "7203.png");

        Assert.False(ChartExportPathValidator.IsStrictlyContainedInRoot(chartsRoot, siblingFile));
        Assert.False(ChartExportPathValidator.IsStrictlyContainedInRoot(chartsRoot, chartsRoot));
        Assert.True(ChartExportPathValidator.IsStrictlyContainedInRoot(chartsRoot, nestedFile));
    }

    [Fact]
    public void ResolveAndValidateTargetPath_ValidSubdirAndPng_ReturnsNormalizedKey()
    {
        string exportRoot = Path.Combine(_tempRoot, "Charts");

        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(
            exportRoot,
            "2026/daily",
            "7203.png");

        Assert.Equal("2026/daily/7203.png", resolved.RelativeKey);
        Assert.Equal(2, resolved.SubdirSegments.Length);
        Assert.True(ChartExportPathValidator.IsStrictlyContainedInRoot(resolved.NormalizedRoot, resolved.FullPath));
    }

    [Fact]
    public void ResolveAndValidateTargetPath_TargetIsExistingDirectory_ThrowsIOException()
    {
        string exportRoot = Path.Combine(_tempRoot, "Charts");
        string conflictingDir = Path.Combine(exportRoot, "2026", "7203.png");
        Directory.CreateDirectory(conflictingDir);

        IOException ex = Assert.Throws<IOException>(() =>
            ChartExportPathValidator.ResolveAndValidateTargetPath(exportRoot, "2026", "7203.png"));

        Assert.Contains("2026/7203.png", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_tempRoot, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolveAndValidateTargetPath_DanglingSymlinkTarget_ThrowsInvalidOperationException()
    {
        string exportRoot = Path.Combine(_tempRoot, "Charts");
        Directory.CreateDirectory(exportRoot);
        string symlinkPath = Path.Combine(exportRoot, "7203.png");
        string missingTarget = Path.Combine(_tempRoot, "does_not_exist.png");

        try
        {
            File.CreateSymbolicLink(symlinkPath, missingTarget);
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
        catch (IOException)
        {
            return;
        }

        Assert.Throws<InvalidOperationException>(() =>
            ChartExportPathValidator.ResolveAndValidateTargetPath(exportRoot, null, "7203.png"));
    }

    [Fact]
    public void ResolveAndValidateTargetPath_SymlinkSubdirectory_ThrowsInvalidOperationException()
    {
        string exportRoot = Path.Combine(_tempRoot, "Charts");
        string outsideDir = Path.Combine(_tempRoot, "Outside");
        Directory.CreateDirectory(exportRoot);
        Directory.CreateDirectory(outsideDir);
        string symlinkSubdir = Path.Combine(exportRoot, "linked");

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

        Assert.Throws<InvalidOperationException>(() =>
            ChartExportPathValidator.ResolveAndValidateTargetPath(exportRoot, "linked", "7203.png"));
    }
}

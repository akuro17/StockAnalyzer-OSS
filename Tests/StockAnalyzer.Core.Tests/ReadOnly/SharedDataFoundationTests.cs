#nullable enable
using System;
using System.IO;
using System.Linq;
using StockAnalyzer.Core.ReadOnly.SharedData;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

[Collection("ChildProcess")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class SharedDataFoundationTests : IDisposable
{
    private readonly string _tempRoot;

    public SharedDataFoundationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_shared_data_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ResolveExistingFile_WhenRootUnset_ReturnsSharedDataRootUnset()
    {
        var resolver = new SharedDataPathResolver(new SharedDataOptions(), _ => null);
        var result = resolver.ResolveExistingFile("04_jpx-and-other/company-master.csv");

        Assert.False(result.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.SharedDataRootUnset, result.ErrorCode);
    }

    [Fact]
    public void ResolveExistingFile_WhenPathTraversal_ReturnsInvalidPathOutOfRoot()
    {
        var resolver = new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot });
        var result = resolver.ResolveExistingFile("../secret.csv");

        Assert.False(result.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.InvalidPathOutOfRoot, result.ErrorCode);
    }

    [Fact]
    public void ResolveExistingFile_WhenFileMissing_ReturnsSharedDataFileNotFound()
    {
        var resolver = new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot });
        var result = resolver.ResolveExistingFile("04_jpx-and-other/missing.csv");

        Assert.False(result.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.SharedDataFileNotFound, result.ErrorCode);
    }

    [Fact]
    public void ParseNullableValues_EmptyAndNullLiteral_NeverFallbackToZero()
    {
        Assert.Null(SharedDataTextParser.ParseNullableDecimal("".AsSpan()));
        Assert.Null(SharedDataTextParser.ParseNullableDecimal("null".AsSpan()));
        Assert.Null(SharedDataTextParser.ParseNullableDecimal("NULL".AsSpan()));
        Assert.Null(SharedDataTextParser.ParseNullableInt("".AsSpan()));
        Assert.Null(SharedDataTextParser.ParseNullableInt("null".AsSpan()));
        Assert.Equal(123.45m, SharedDataTextParser.ParseNullableDecimal("123.45".AsSpan()));
    }

    [Fact]
    public void SplitCsvLine_HandlesLfAndCrlfAndNullFields()
    {
        Span<Range> ranges = stackalloc Range[8];
        var line = "7203,Toyota,,null,3\r";
        var count = SharedDataTextParser.SplitCsvLine(line.AsSpan(), ranges);

        Assert.Equal(5, count);
        Assert.Equal("7203", line[ranges[0]]);
        Assert.Equal("Toyota", line[ranges[1]]);
        Assert.Null(SharedDataTextParser.ParseNullableString(line.AsSpan()[ranges[2]]));
        Assert.Null(SharedDataTextParser.ParseNullableDecimal(line.AsSpan()[ranges[3]]));
        Assert.Equal(3, SharedDataTextParser.ParseNullableInt(line.AsSpan()[ranges[4]]));
    }

    [Theory]
    [InlineData("7203")]
    [InlineData("72030")]
    [InlineData("7203.T")]
    [InlineData("7203-T")]
    public void NormalizeToCanonical_AllJapanCodeFormats_ResolveIdentically(string input)
    {
        Assert.True(SharedDataSymbolNormalizer.TryNormalizeToCanonical(input, out var canonical));
        Assert.Equal("7203-T", canonical);
    }

    [Theory]
    [InlineData("../MSFT")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("MSFT\u0000")]
    [InlineData("   ")]
    public void TryNormalizeToCanonical_RejectsTraversalAndMalformedSymbols(string input)
    {
        Assert.False(SharedDataSymbolNormalizer.TryNormalizeToCanonical(input, out var canonical));
        Assert.Equal(string.Empty, canonical);
    }

    [Fact]
    public void SplitCsvLineWithFallback_HandlesMoreThan32ColumnsAndDoubledQuotes()
    {
        var columns = Enumerable.Range(1, 36).Select(i => i == 2 ? "\"Foo \"\"Bar\"\"\"" : $"col{i}").ToArray();
        var line = string.Join(",", columns);
        Span<Range> stackRanges = stackalloc Range[8];
        var ranges = SharedDataTextParser.SplitCsvLineWithFallback(line.AsSpan(), stackRanges, out var rented, out var count);
        try
        {
            Assert.NotNull(rented);
            Assert.Equal(36, count);
            Assert.Equal("Foo \"Bar\"", SharedDataTextParser.ParseNullableCsvString(line.AsSpan()[ranges[1]]));
            Assert.Equal("col36", SharedDataTextParser.ParseNullableCsvString(line.AsSpan()[ranges[35]]));
        }
        finally
        {
            if (rented is not null)
            {
                System.Buffers.ArrayPool<Range>.Shared.Return(rented);
            }
        }
    }

    [Fact]
    public void ResolveRoot_PrefersConfigOverEnvVar_AndFallsBackToEnvVar()
    {
        var withConfig = new SharedDataOptions { SharedDataRoot = " /cfg/root " };
        Assert.Equal("/cfg/root", withConfig.ResolveRoot(_ => "/env/root"));

        var withoutConfig = new SharedDataOptions();
        Assert.Equal("/env/root", withoutConfig.ResolveRoot(_ => " /env/root "));
    }

    [Fact]
    public void ResolveExistingFile_AllowsJunctionAsRoot_ButRejectsJunctionSubdirectoryUnderRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var physicalTarget = Path.Combine(Path.GetTempPath(), "sa_shared_junc_target_" + Guid.NewGuid().ToString("N"));
        var rootJunction = Path.Combine(Path.GetTempPath(), "sa_shared_junc_root_" + Guid.NewGuid().ToString("N"));
        var subJunction = Path.Combine(_tempRoot, "sub_junction");
        try
        {
            Directory.CreateDirectory(Path.Combine(physicalTarget, "04_jpx-and-other"));
            File.WriteAllText(Path.Combine(physicalTarget, "04_jpx-and-other", "company-master.csv"), "code,name,market\n");

            if (!TryCreateJunction(rootJunction, physicalTarget) || !TryCreateJunction(subJunction, physicalTarget))
            {
                return;
            }

            var rootResolver = new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = rootJunction });
            var rootOk = rootResolver.ResolveExistingFile("04_jpx-and-other/company-master.csv");
            Assert.True(rootOk.IsSuccess);

            var subResolver = new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot });
            var subBlocked = subResolver.ResolveExistingFile("sub_junction/04_jpx-and-other/company-master.csv");
            Assert.False(subBlocked.IsSuccess);
            Assert.Equal(SharedDataErrorCodes.InvalidPathOutOfRoot, subBlocked.ErrorCode);
        }
        finally
        {
            if (Directory.Exists(subJunction)) Directory.Delete(subJunction, recursive: false);
            if (Directory.Exists(rootJunction)) Directory.Delete(rootJunction, recursive: false);
            if (Directory.Exists(physicalTarget)) Directory.Delete(physicalTarget, recursive: true);
        }
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        proc?.WaitForExit(5000);
        return proc is { ExitCode: 0 } && Directory.Exists(linkPath);
    }
}

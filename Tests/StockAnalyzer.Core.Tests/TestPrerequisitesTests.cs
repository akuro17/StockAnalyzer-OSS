#nullable enable
using System;
using System.IO;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Sdk;

namespace StockAnalyzer.Core.Tests;

public sealed class TestPrerequisitesTests
{
    [Fact]
    public void EnsurePrivateRepositoryFileOrSkip_MissingFile_SkipsByDefaultAndFailsInStrictMode()
    {
        WithTempRoot(root =>
        {
            var segments = new[] { ".agent", "skills", "missing.ps1" };
            var skip = Assert.Throws<SkipException>(() => TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
                segments,
                _ => null,
                () => root.FullName,
                File.GetAttributes));
            Assert.Contains(".agent/skills/missing.ps1", skip.Message, StringComparison.Ordinal);

            var strict = Assert.Throws<XunitException>(() => TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
                segments,
                name => name == TestPrerequisites.RequirePrivateAssetsEnvVar ? "1" : null,
                () => root.FullName,
                File.GetAttributes));
            Assert.Contains(TestPrerequisites.RequirePrivateAssetsEnvVar, strict.Message, StringComparison.Ordinal);
            Assert.Contains(".agent/skills/missing.ps1", strict.Message, StringComparison.Ordinal);

            // External tool strictness must NOT fail a missing private asset.
            Assert.Throws<SkipException>(() => TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
                segments,
                name => name == TestPrerequisites.RequireExternalToolsEnvVar ? "1" : null,
                () => root.FullName,
                File.GetAttributes));
        });
    }

    [Fact]
    public void EnsurePrivateRepositoryFileOrSkip_ObstructedOrIoError_NeverSkipsAndLetsReadFailClosed()
    {
        WithTempRoot(root =>
        {
            // File blocking directory ancestor
            string agentFile = Path.Combine(root.FullName, ".agent");
            File.WriteAllText(agentFile, "obstruction");
            string obstructed = TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
                new[] { ".agent", "skills", "script.ps1" },
                _ => null,
                () => root.FullName,
                File.GetAttributes);
            Assert.Equal(Path.Combine(root.FullName, ".agent", "skills", "script.ps1"), obstructed);
            Assert.ThrowsAny<IOException>(() => File.ReadAllText(obstructed));

            // Directory at file path
            File.Delete(agentFile);
            string dirAtTarget = Path.Combine(root.FullName, "dir_as_file");
            Directory.CreateDirectory(dirAtTarget);
            string returnedDir = TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
                new[] { "dir_as_file" },
                _ => null,
                () => root.FullName,
                File.GetAttributes);
            Assert.Equal(dirAtTarget, returnedDir);
            Assert.ThrowsAny<Exception>(() => File.ReadAllText(returnedDir));

            // UnauthorizedAccessException / IOException during probe must not skip
            string returnedOnAccessError = TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
                new[] { "locked.ps1" },
                _ => null,
                () => root.FullName,
                _ => throw new UnauthorizedAccessException("denied"));
            Assert.Equal(Path.Combine(root.FullName, "locked.ps1"), returnedOnAccessError);
        });
    }

    [Fact]
    public void EnsureExecutableOnPathOrSkip_ResolvesExecutableOrSkipsOrFailsByEnv()
    {
        string expectedWin = Path.Combine(@"C:\Tools\pwsh7", "pwsh.exe");
        string resolved = TestPrerequisites.EnsureExecutableOnPathOrSkip(
            "pwsh",
            "PowerShell 7",
            name => name == "PATH" ? $"  \"C:\\Missing\" {Path.PathSeparator} \"C:\\Tools\\pwsh7\"  " : null,
            path => string.Equals(path, expectedWin, StringComparison.OrdinalIgnoreCase),
            isWindows: true);
        Assert.Equal(expectedWin, resolved);

        var skip = Assert.Throws<SkipException>(() => TestPrerequisites.EnsureExecutableOnPathOrSkip(
            "pwsh",
            "PowerShell 7",
            name => name == TestPrerequisites.RequirePrivateAssetsEnvVar ? "1" : string.Empty,
            _ => false,
            isWindows: false));
        Assert.Contains("PowerShell 7 (pwsh) not found on PATH", skip.Message, StringComparison.Ordinal);

        var strict = Assert.Throws<XunitException>(() => TestPrerequisites.EnsureExecutableOnPathOrSkip(
            "pwsh",
            "PowerShell 7",
            name => name == TestPrerequisites.RequireExternalToolsEnvVar ? "1" : string.Empty,
            _ => false,
            isWindows: false));
        Assert.Contains(TestPrerequisites.RequireExternalToolsEnvVar, strict.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SkipHostCapability_IsDecoupledFromExternalToolsEnvVar()
    {
        var skip = Assert.Throws<SkipException>(() => TestPrerequisites.SkipHostCapability(
            "No fonts available.",
            name => name == TestPrerequisites.RequireExternalToolsEnvVar ? "1" : null));
        Assert.Contains("No fonts available.", skip.Message, StringComparison.Ordinal);

        var strict = Assert.Throws<XunitException>(() => TestPrerequisites.SkipHostCapability(
            "No fonts available.",
            name => name == TestPrerequisites.RequireHostCapabilitiesEnvVar ? "1" : null));
        Assert.Contains(TestPrerequisites.RequireHostCapabilitiesEnvVar, strict.Message, StringComparison.Ordinal);
        Assert.Contains("No fonts available.", strict.Message, StringComparison.Ordinal);
    }

    [PrerequisiteFact]
    public void PrerequisiteFact_ConvertsSkipExceptionToSkippedResultAtRuntime()
    {
        TestPrerequisites.SkipHostCapability("Verified dynamic skip conversion for PrerequisiteFact.", _ => null);
    }

    [PrerequisiteTheory]
    [InlineData("a")]
    public void PrerequisiteTheory_ConvertsSkipExceptionToSkippedResultAtRuntime(string _)
    {
        TestPrerequisites.SkipHostCapability("Verified dynamic skip conversion for PrerequisiteTheory.", _ => null);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData(@"C:\Windows")]
    public void EnsurePrivateRepositoryFileOrSkip_RejectsTraversalOrRootedSegments(string badSegment)
    {
        Assert.Throws<ArgumentException>(() => TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
            new[] { ".agent", badSegment },
            _ => null,
            () => Path.GetTempPath(),
            File.GetAttributes));
    }

    private static void WithTempRoot(Action<DirectoryInfo> action)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("sa_prereq_");
        try
        {
            action(root);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
